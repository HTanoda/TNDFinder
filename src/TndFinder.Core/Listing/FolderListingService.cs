using System.ComponentModel;
using System.Diagnostics;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;

namespace TndFinder.Core.Listing;

/// <summary>
/// タブの一覧を読む。目標は「タブを押して待たされない」「回線が落ちてもタブがパスを失わない」。
/// <para>Activate の発行順:</para>
/// <list type="number">
/// <item>今の IntendedPath と同じパスで取ったキャッシュがあれば <see cref="ListingStatus.Stale"/> (キャッシュの Items) を
/// Activate の中で即発行。無ければ (別のパスのキャッシュも無いのと同じ) <see cref="ListingStatus.Loading"/> (Items 空)。</item>
/// <item>root が切断中 (<see cref="DriveState.Disconnected"/> / <see cref="DriveState.Reconnecting"/>) なら
/// <see cref="ListingStatus.Disconnected"/> (Items はそのまま) を発行して終わる。列挙しない。
/// <see cref="DriveState.Unknown"/> は切断として扱わない。</item>
/// <item>それ以外はワーカーで列挙する。firstBatchDelay までに終われば <see cref="ListingStatus.Live"/> を 1 回。
/// 超えたら firstBatchDelay の時点と、以後 batchInterval ごとに、増えた分を含む途中の一覧を
/// <see cref="ListingStatus.Loading"/> で出し、最後に Live。Live のときだけキャッシュに書く。</item>
/// <item>失敗: 切断系のコード → <see cref="ListingStatus.Disconnected"/> (Items は読めた分。この回で途中の一覧を
/// まだ出しておらず直前の Items があれば直前の Items) を発行してから <see cref="DriveHealthMonitor.ReportFailure"/>。
/// 不在のコード → <see cref="ListingStatus.NotFound"/> (Items 空)。その他 → <see cref="ListingStatus.Error"/>
/// (Message は例外の型名だけ、Items はそのまま)。</item>
/// </list>
/// <para>どの経路でも <see cref="TabModel.IntendedPath"/> は読むだけで書き換えない。</para>
/// <para>
/// 回の区別: タブごとに Activate / Refresh / Deactivate のたびに番号 (Seq) を進める。発行は番号が今の回と同じときだけ
/// 受け付け、<see cref="Updated"/> を上げる直前にもう一度確かめる。古い回の途中の一覧が新しい回に出ることは無い。
/// </para>
/// <para>
/// スレッド: 公開メンバーはどのスレッドから呼んでもよい。ロックは 1 つで、待ち (await) や列挙・キャッシュの I/O の間は握らない。
/// <see cref="Updated"/> はロックの外で、発行を受け付けた順に上がる (上げる役のスレッドは 1 つずつ。呼んだスレッドとは
/// 限らない)。UI スレッドへの marshaling は購読側で行う。購読側の例外は握りつぶす。
/// </para>
/// </summary>
public sealed class FolderListingService : IDisposable
{
    public const string NotFoundMessage = "このフォルダが見つかりません";

    private static readonly TimeSpan DefaultFirstBatchDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan DefaultBatchInterval = TimeSpan.FromMilliseconds(300);

    private readonly IFolderEnumerator _enumerator;
    private readonly IListingCache _cache;
    private readonly DriveHealthMonitor _drives;
    private readonly IClock _clock;
    private readonly PerfLog _perf;
    // プロセスの開始からの経過 (ms)。enumerate.start の値。null なら enumerate.start は書かない
    private readonly Func<double>? _sinceProcessStartMs;
    private readonly TimeSpan _firstBatchDelay;
    private readonly TimeSpan _batchInterval;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, TabState> _tabs = new();
    private readonly Queue<Pending> _pending = new();
    private bool _draining;
    private bool _disposed;

    // キャッシュをこのサービスの中で同時に触らないための門。_lock とは別 (I/O の間 _lock を握らない)。
    // Storage の実装は WorkspaceDb.SyncRoot で他の利用者とも直列にしている。これは実装を問わない保険。
    private readonly object _cacheGate = new();

    // 計測 (drive.reconnect): 切断を見た root と、Connected に戻って読み直しを始めた時刻 (Stopwatch)。_lock を握って触る。
    private readonly HashSet<string> _downRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _reconnectStarted = new(StringComparer.OrdinalIgnoreCase);

    public FolderListingService(
        IFolderEnumerator enumerator,
        IListingCache cache,
        DriveHealthMonitor drives,
        IClock clock,
        PerfLog perf,
        TimeSpan? firstBatchDelay = null,
        TimeSpan? batchInterval = null,
        Func<double>? sinceProcessStartMs = null)
    {
        _sinceProcessStartMs = sinceProcessStartMs;
        _enumerator = enumerator ?? throw new ArgumentNullException(nameof(enumerator));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _perf = perf ?? throw new ArgumentNullException(nameof(perf));
        _firstBatchDelay = Positive(firstBatchDelay ?? DefaultFirstBatchDelay);
        _batchInterval = Positive(batchInterval ?? DefaultBatchInterval);
        _drives.StateChanged += OnDriveStateChanged;
    }

    /// <summary>一覧が変わった (新しい写し)。ロックの外で上がる。</summary>
    public event Action<TabListing>? Updated;

    /// <summary>タブの最新の一覧。Activate されたことが無ければ <see cref="ListingStatus.Empty"/>。</summary>
    public TabListing Current(Guid tabId)
    {
        lock (_lock)
        {
            return _tabs.TryGetValue(tabId, out var st) ? st.Current : TabListing.EmptyFor(tabId);
        }
    }

    /// <summary>
    /// タブを表示した。キャッシュを即出し、root が届くなら読み直す。
    /// <paramref name="fresh"/> = 表示していない間にこのフォルダーが変わったと分かっている (自分のファイル操作のあと):
    /// キャッシュは読まず、今の一覧 (同じパスで前に出したもの。無ければ空) を <see cref="ListingStatus.Loading"/> で出してから読み直す
    /// (古い行を Stale / Live と見せない)。今の Items があれば途中の一覧では置き換えない (<see cref="Refresh"/> と同じ)。
    /// </summary>
    public void Activate(TabModel tab, bool fresh = false)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var tabId = tab.Id;
        var path = tab.IntendedPath ?? "";
        var cached = fresh ? null : TryGetCache(tabId, path);

        long seq;
        var incremental = true;
        CancellationTokenSource? previous;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            var st = GetOrAdd(tab);
            var shown = fresh && SamePath(st.Current.Path, path) ? st.Current.Items : Array.Empty<ListingEntry>();
            seq = BeginRun(st, tab, out previous);
            TabListing first;
            if (cached is { } c)
            {
                first = new TabListing(tabId, path, ListingStatus.Stale, c.Items.ToArray(), c.At, c.Truncated, null);
            }
            else
            {
                first = new TabListing(tabId, path, ListingStatus.Loading, shown, null, false, null);
                incremental = shown.Count == 0;
            }
            Accept(st, seq, first);
        }
        Cancel(previous);
        Drain();

        Start(tabId, path, seq, incremental);
    }

    /// <summary>
    /// 今の一覧を見せたまま読み直す。途中の一覧では置き換えない (今の Items が空のときだけ途中の一覧を出す)。
    /// </summary>
    public void Refresh(TabModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        var tabId = tab.Id;
        var path = tab.IntendedPath ?? "";

        long seq;
        bool incremental;
        CancellationTokenSource? previous;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            var st = GetOrAdd(tab);
            seq = BeginRun(st, tab, out previous);
            incremental = st.Current.Items.Count == 0;
            if (st.Current.Status == ListingStatus.Empty)
            {
                Accept(st, seq, new TabListing(tabId, path, ListingStatus.Loading, Array.Empty<ListingEntry>(), null, false, null));
            }
        }
        Cancel(previous);
        Drain();

        Start(tabId, path, seq, incremental);
    }

    /// <summary>タブを隠した。読みかけの列挙をキャンセルし、以後その回の結果は出さない。今の一覧は残す。</summary>
    public void Deactivate(Guid tabId)
    {
        CancellationTokenSource? running;
        lock (_lock)
        {
            if (!_tabs.TryGetValue(tabId, out var st))
            {
                return;
            }
            st.Active = false;
            st.Seq++;
            running = DetachRun(st);
        }
        Cancel(running);
    }

    public void Dispose()
    {
        var running = new List<CancellationTokenSource?>();
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            foreach (var st in _tabs.Values)
            {
                st.Active = false;
                st.Seq++;
                running.Add(DetachRun(st));
            }
            _pending.Clear();
        }
        _drives.StateChanged -= OnDriveStateChanged;
        foreach (var cts in running)
        {
            Cancel(cts);
        }
    }

    // root が Connected に戻ったら、その root 配下でアクティブかつ Disconnected のタブだけ読み直す。
    // 監視役のスレッドで上がる。ここから例外を出さない (監視役の回を止めない)。
    // 計測: 切断 (Disconnected / Reconnecting) を見た root が Connected に戻り、読み直すタブがあれば、その時刻を控える
    // (最初の Live で drive.reconnect を書く。<see cref="NoteReconnectLive"/>)。
    private void OnDriveStateChanged(DriveRoot root)
    {
        try
        {
            if (IsDown(root.State))
            {
                lock (_lock)
                {
                    if (!_disposed)
                    {
                        _downRoots.Add(root.Root);
                        _reconnectStarted.Remove(root.Root);
                    }
                }
                return;
            }
            if (root.State != DriveState.Connected)
            {
                return;
            }

            List<TabModel> targets;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                var wasDown = _downRoots.Remove(root.Root);
                targets = _tabs.Values
                    .Where(st => st.Active
                        && st.Current.Status == ListingStatus.Disconnected
                        && string.Equals(PathNormalizer.RootOf(st.Tab.IntendedPath ?? ""), root.Root, StringComparison.OrdinalIgnoreCase))
                    .Select(st => st.Tab)
                    .ToList();
                if (wasDown && targets.Count > 0)
                {
                    _reconnectStarted[root.Root] = Stopwatch.GetTimestamp();
                }
            }

            foreach (var tab in targets)
            {
                try
                {
                    Refresh(tab);
                }
                catch (Exception e)
                {
                    Debug.WriteLine("FolderListingService refresh on reconnect failed: " + e.GetType().Name);
                }
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine("FolderListingService drive state handler failed: " + e.GetType().Name);
        }
    }

    // 2 段目以降: root の状態を見て、届くならワーカーで列挙を始める。
    private void Start(Guid tabId, string path, long seq, bool incremental)
    {
        _drives.Track(path);
        if (IsDown(_drives.StateOf(path)))
        {
            if (!PublishDisconnected(tabId, seq, path, partial: null, partialShown: false))
            {
                return;
            }
            // 見てから発行するまでの間に Connected に戻っていたら、戻った通知はこのタブを見つけられなかった。
            // 今もう一度見て、戻っていればこのまま読む。
            if (IsDown(_drives.StateOf(path)))
            {
                return;
            }
        }

        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            if (!_tabs.TryGetValue(tabId, out var st) || st.Seq != seq)
            {
                cts.Dispose();
                return;
            }
            st.Cts = cts;
        }

        _ = Task.Run(() => RunAsync(tabId, path, seq, incremental, cts));
    }

    private async Task RunAsync(Guid tabId, string path, long seq, bool incremental, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        var buffer = new Batch();
        Exception? failure = null;
        var canceled = false;

        try
        {
            using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var flusher = incremental ? FlushLoopAsync(tabId, path, seq, buffer, flushCts.Token) : Task.CompletedTask;
            try
            {
                if (_perf.Enabled && _sinceProcessStartMs is { } sinceStart)
                {
                    // 開始の時刻 (起動からの経過)。待ちが列挙の中 (OS の呼び出し) か、その前かを見分けるための 1 行
                    _perf.Record(PerfOps.EnumerateStart, PerfKeys.ForPath(path), sinceStart());
                }
                using (_perf.Measure(PerfOps.Enumerate, PerfKeys.ForPath(path)))
                {
                    await foreach (var entry in _enumerator.EnumerateAsync(path, ct).WithCancellation(ct).ConfigureAwait(false))
                    {
                        ct.ThrowIfCancellationRequested();
                        buffer.Add(entry);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                canceled = true;
            }
            catch (Exception e)
            {
                failure = e;
            }
            finally
            {
                // 途中の一覧の発行を止めてから最後の発行をする (Live のあとに Loading が出ないように)。
                flushCts.Cancel();
                try
                {
                    await flusher.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 止めたことによるキャンセル。
                }
            }

            if (canceled)
            {
                return;
            }

            var (items, shown) = buffer.Snapshot();
            if (failure == null)
            {
                var at = _clock.UtcNow;
                if (Publish(tabId, seq, _ => new TabListing(tabId, path, ListingStatus.Live, items, at, false, null)))
                {
                    PutCache(tabId, path, at, items);
                    NoteReconnectLive(path);
                }
                return;
            }

            var code = Win32ErrorClassifier.CodeOf(failure);
            if (code is int c1 && Win32ErrorClassifier.IsDisconnect(c1))
            {
                // 先に Disconnected を出してから報告する。逆だと、報告から Connected に戻るまでが速いとき
                // 戻った通知がこのタブを Disconnected として見つけられない。
                PublishDisconnected(tabId, seq, path, items, shown);
                _drives.ReportFailure(path, c1);            }
            else if (code is int c2 && Win32ErrorClassifier.IsNotFound(c2))
            {
                Publish(tabId, seq, _ => new TabListing(tabId, path, ListingStatus.NotFound, Array.Empty<ListingEntry>(), null, false, NotFoundMessage));
            }
            else
            {
                var typeName = failure.GetType().Name;
                var errorCode = ListingFailureCode.Of(failure);
                Publish(tabId, seq, cur => new TabListing(tabId, path, ListingStatus.Error, cur.Items, cur.CapturedAt, cur.Truncated, typeName) { ErrorCode = errorCode });
            }
        }
        catch (Exception e)
        {
            // ワーカーから例外を出さない (観測されない例外にしない)。
            Debug.WriteLine("FolderListingService worker failed: " + e.GetType().Name);
        }
        finally
        {
            lock (_lock)
            {
                if (_tabs.TryGetValue(tabId, out var st) && ReferenceEquals(st.Cts, cts))
                {
                    st.Cts = null;
                }
            }
            cts.Dispose();
        }
    }

    private async Task FlushLoopAsync(Guid tabId, string path, long seq, Batch buffer, CancellationToken ct)
    {
        await Task.Delay(_firstBatchDelay, ct).ConfigureAwait(false);
        while (true)
        {
            var items = buffer.TakeIfGrown();
            if (items != null)
            {
                Publish(tabId, seq, _ => new TabListing(tabId, path, ListingStatus.Loading, items, null, false, null));
            }
            await Task.Delay(_batchInterval, ct).ConfigureAwait(false);
        }
    }

    // partial: この回で読めた分 (null なら列挙前)。partialShown: この回で途中の一覧をもう出したか。
    private bool PublishDisconnected(Guid tabId, long seq, string path, IReadOnlyList<ListingEntry>? partial, bool partialShown)
    {
        var message = DriveLabel(path) + " が切断されています。接続が戻ると自動で再読み込みします";
        return Publish(tabId, seq, cur =>
        {
            // 途中の一覧を出していれば画面は読めた分を見せている → 読めた分。
            // まだ出していなければ画面は直前の一覧 (キャッシュ・前回) → それが空のときだけ読めた分。
            var usePartial = partial != null && (partialShown || cur.Items.Count == 0);
            return usePartial
                ? new TabListing(tabId, path, ListingStatus.Disconnected, partial!, null, false, message)
                : new TabListing(tabId, path, ListingStatus.Disconnected, cur.Items, cur.CapturedAt, cur.Truncated, message);
        });
    }

    // 今の回の発行なら受け付けて上げる。古い回なら捨てて false。
    private bool Publish(Guid tabId, long seq, Func<TabListing, TabListing> next)
    {
        lock (_lock)
        {
            if (_disposed || !_tabs.TryGetValue(tabId, out var st) || st.Seq != seq)
            {
                return false;
            }
            Accept(st, seq, next(st.Current));
        }
        Drain();
        return true;
    }

    // _lock を握って呼ぶ。
    private void Accept(TabState st, long seq, TabListing listing)
    {
        st.Current = listing;
        _pending.Enqueue(new Pending(listing, seq));
    }

    // _lock の外で呼ぶ。上げる役は同時に 1 つだけ。受け付けた順に上げ、上げる直前に回が古くなっていれば捨てる。
    private void Drain()
    {
        lock (_lock)
        {
            if (_draining)
            {
                return;
            }
            _draining = true;
        }

        try
        {
            while (true)
            {
                TabListing? next = null;
                lock (_lock)
                {
                    while (_pending.Count > 0)
                    {
                        var p = _pending.Dequeue();
                        if (_tabs.TryGetValue(p.Listing.TabId, out var st) && st.Seq == p.Seq)
                        {
                            next = p.Listing;
                            break;
                        }
                    }
                    if (next == null)
                    {
                        _draining = false;
                        return;
                    }
                }

                try
                {
                    Updated?.Invoke(next);
                }
                catch (Exception e)
                {
                    Debug.WriteLine("FolderListingService Updated handler failed: " + e.GetType().Name);
                }
            }
        }
        catch
        {
            lock (_lock)
            {
                _draining = false;
            }
            throw;
        }
    }

    // _lock を握って呼ぶ。
    private TabState GetOrAdd(TabModel tab)
    {
        if (!_tabs.TryGetValue(tab.Id, out var st))
        {
            st = new TabState(tab, TabListing.EmptyFor(tab.Id));
            _tabs.Add(tab.Id, st);
        }
        return st;
    }

    // _lock を握って呼ぶ。前の回を切り離して新しい回の番号を返す。切り離した回は呼び出し側がロックの外で Cancel する。
    private static long BeginRun(TabState st, TabModel tab, out CancellationTokenSource? previous)
    {
        st.Tab = tab;
        st.Active = true;
        previous = DetachRun(st);
        return ++st.Seq;
    }

    // _lock を握って呼ぶ。Cts の Dispose はワーカーが行う。
    private static CancellationTokenSource? DetachRun(TabState st)
    {
        var cts = st.Cts;
        st.Cts = null;
        return cts;
    }

    // _lock の外で呼ぶ (Cancel は登録された継続をその場で走らせることがある。ロックを握ったまま走らせない)。
    private static void Cancel(CancellationTokenSource? cts)
    {
        if (cts == null)
        {
            return;
        }
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // ワーカーがもう終わって片付けた。止めるものは無い (回の番号は進めてあるので結果も出ない)。
        }
        catch (AggregateException e)
        {
            Debug.WriteLine("FolderListingService cancel callback failed: " + e.GetType().Name);
        }
    }

    // 別のパスで取ったキャッシュ (タブがフォルダを移ったあと、パスを持たない古い行) は無いのと同じ。
    private (DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)? TryGetCache(Guid tabId, string path)
    {
        try
        {
            (string Path, DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)? hit;
            lock (_cacheGate)
            {
                hit = _cache.Get(tabId);
            }
            if (hit is not { } h || !SamePath(h.Path, path))
            {
                return null;
            }
            return (h.At, h.Items, h.Truncated);
        }
        catch (Exception e)
        {
            // 読めないキャッシュは無いのと同じ (列挙で取り直す)。
            Debug.WriteLine("FolderListingService cache get failed: " + e.GetType().Name);
            return null;
        }
    }

    private void PutCache(Guid tabId, string path, DateTimeOffset at, IReadOnlyList<ListingEntry> items)
    {
        try
        {
            lock (_cacheGate)
            {
                _cache.Put(tabId, path, at, items);
            }
        }
        catch (Exception e)
        {
            // 書けなくても一覧は出ている。次の起動でキャッシュが古いだけ。
            Debug.WriteLine("FolderListingService cache put failed: " + e.GetType().Name);
        }
    }

    // Live を出した。この root が戻った直後の読み直し待ちなら、戻ってからの時間を drive.reconnect に書く (1 回だけ)。
    private void NoteReconnectLive(string path)
    {
        var root = PathNormalizer.RootOf(path);
        if (root is null)
        {
            return;
        }
        long started;
        lock (_lock)
        {
            if (!_reconnectStarted.Remove(root, out started))
            {
                return;
            }
        }
        _perf.Record(PerfOps.DriveReconnect, PerfKeys.ForPath(path), Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static bool IsDown(DriveState s) => s is DriveState.Disconnected or DriveState.Reconnecting;

    /// <summary>利用者向けのドライブの呼び名: <c>K:</c> か <c>\\server\share</c>。root を求められなければ「このドライブ」。</summary>
    private static string DriveLabel(string path)
    {
        var root = PathNormalizer.RootOf(path);
        if (root == null)
        {
            return "このドライブ";
        }
        return root.EndsWith('\\') ? root.TrimEnd('\\') : root;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(PathNormalizer.Normalize(a, null), PathNormalizer.Normalize(b, null), StringComparison.OrdinalIgnoreCase);

    private static TimeSpan Positive(TimeSpan t) => t > TimeSpan.Zero ? t : TimeSpan.FromMilliseconds(1);

    private sealed class TabState
    {
        public TabState(TabModel tab, TabListing current)
        {
            Tab = tab;
            Current = current;
        }

        public TabModel Tab { get; set; }

        public TabListing Current { get; set; }

        public bool Active { get; set; }

        /// <summary>Activate / Refresh / Deactivate のたびに進める回の番号。</summary>
        public long Seq { get; set; }

        public CancellationTokenSource? Cts { get; set; }
    }

    private readonly record struct Pending(TabListing Listing, long Seq);

    /// <summary>列挙が積み、途中の一覧の発行役が取り出す。どちらもワーカー側のスレッド。</summary>
    private sealed class Batch
    {
        private readonly object _gate = new();
        private readonly List<ListingEntry> _items = new();
        private int _shownCount;

        public void Add(ListingEntry e)
        {
            lock (_gate)
            {
                _items.Add(e);
            }
        }

        /// <summary>前回取り出してから増えていれば、今までの全件の写し。増えていなければ null。</summary>
        public IReadOnlyList<ListingEntry>? TakeIfGrown()
        {
            lock (_gate)
            {
                if (_items.Count == _shownCount)
                {
                    return null;
                }
                _shownCount = _items.Count;
                return _items.ToArray();
            }
        }

        /// <summary>全件の写しと、途中の一覧をもう出したか。</summary>
        public (IReadOnlyList<ListingEntry> Items, bool Shown) Snapshot()
        {
            lock (_gate)
            {
                return (_items.ToArray(), _shownCount > 0);
            }
        }
    }
}
