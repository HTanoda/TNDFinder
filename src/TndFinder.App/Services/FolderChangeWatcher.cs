using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;

namespace TndFinder.App.Services;

/// <summary>
/// 表示中のタブのフォルダーの変更を <see cref="FileSystemWatcher"/> で見張り、まとめて <see cref="FolderChanged"/> を出す (設計書 §6.2 / §6.9
/// 「一覧は常に実体を映す」)。<see cref="AppServices"/> が持つ。
/// <para>
/// <b>どのタブを「表示中」とするか</b>: <see cref="ViewModels.MainViewModel"/> が一覧の表示状態を決めたあと (<c>ReconcileActivations</c> の最後) に
/// <see cref="SetVisible"/> へ渡す組。中身は Activate 済みのタブ (<c>_activated</c> = アクティブなグループの各ペインのアクティブなタブ) と、
/// その一覧の <see cref="ViewModels.FileListViewModel.FolderParsingName"/> (特別な場所はワーカーで解決できてから)。
/// 隠れたタブ・別のグループのタブ・閉じたタブ・別のフォルダーへ移ったタブは組から外れるので、その時点で見張りを外す。
/// したがって同時に生きている見張りは、表示中のペインの数 (同じフォルダーは 1 つにまとめる) を超えない。
/// </para>
/// <para>
/// <b>見張る対象</b>: <see cref="WatchPolicy.Decide"/>。ローカルの固定ドライブは常に。ネットワーク (割り当て済みドライブ・UNC) は
/// 設定 <c>Network.WatchRemoteFolders</c> がオンで、その根が <see cref="DriveHealthMonitor"/> で「接続」と分かっている間だけ (Task 5 / F17)。
/// 判定にはドライブの種類 (GetDriveType) を引くのでワーカーで行う。同じフォルダーを複数のタブが見ているときは watcher 1 つを共有する
/// (参照カウントは UI スレッドで数える)。
/// </para>
/// <para>
/// <b>スレッド</b>: ローカルの <see cref="FileSystemWatcher"/> を作る・始める・捨てるのはワーカー (<see cref="AppServices.Post"/>、投入順に 1 つずつ)。
/// ネットワーク先の見張りは、作る (コンストラクターがフォルダーの有無を見に行く) ・始める (<c>EnableRaisingEvents</c> がフォルダーを開く) ・
/// 捨てる (ハンドルを閉じる) のどれもが応答しない共有で止まりうるので、ワーカーを塞がないよう <b>根ごとの直列の列</b> (スレッドプール) で行う。
/// 1 つの根で作成が止まっても、止まるのはその根の列だけ (一覧の読み込みも、他の根の見張りも進む)。作成が終わる前に外された
/// (タブが移った・切断した・設定を切った) 見張りは、作成の完了時に捨てる。列で順番を待つ間に要らなくなったものは、共有に触れずに飛ばす。
/// UI スレッドは参照カウントと、ワーカーへの依頼だけ。
/// </para>
/// <para>
/// <b>切断と復帰</b>: 根が切断 (<see cref="DriveHealthMonitor.StateChanged"/> の <see cref="DriveState.Disconnected"/>) になったら、その根の見張り
/// (作成中のものも) をすべて捨てる。根の接続を確かめるたびに (<see cref="DriveHealthMonitor.Confirmed"/>。Connected → Connected も)、その根の下の
/// 表示中のフォルダーのうち見張っていないものを 1 回ずつ付け直す。止まった見張りを付け直すかは <see cref="RemoteWatchRetry"/> が決める
/// (切断が原因の停止は数えない。すぐ止まる停止が 10 分に 2 回で、数えが消えるまで付け直さない)。
/// </para>
/// <para>
/// <b>通知</b> (Changed / Created / Deleted / Renamed) はスレッドプールで届き、フォルダーごとに最初の通知から <see cref="CoalesceDelay"/> (500 ms)
/// 待って 1 回だけ UI スレッドへ渡す (連続コピー中に毎回読み直さない。待っている間の通知は同じ 1 回に入る)。
/// <c>Error</c> も同じ 1 回の読み直しにし、WARN を 1 行 (パスなし) 残す。内部バッファのあふれは見張りを残す。それ以外 (フォルダーが消えた・
/// 共有が切れた・共有が通知に応じない) は見張りを捨てる。ネットワーク先なら、監視役にその根を今すぐ確かめるよう頼む
/// (<see cref="DriveHealthMonitor.RequestProbe"/>。エラーのコードだけで根を切断にはしない: 見張っているフォルダーの削除・改名でも切断系のコードが来うるため)。
/// プローブが「接続」なら付け直し、「切断」ならその根は切断の扱いになる。
/// <c>EnableRaisingEvents</c> の中で同期的に上がった <c>Error</c> (最初の ReadDirectoryChangesW の失敗) は「始められなかった」として扱い、登録しない。
/// フォルダーが消えて watcher が止まっても例外はアプリへ出さない (読み直しの結果が「見つかりません」になる)。
/// </para>
/// </summary>
public sealed class FolderChangeWatcher : IDisposable
{
    private const string Module = "watch";
    private const int BufferSize = 64 * 1024;

    private readonly Action<Action> _post;
    private readonly AppLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly DriveHealthMonitor _drives;

    // UI スレッドだけが触る: タブ → 見ているフォルダー (正規形)、フォルダー → 参照の数
    private readonly Dictionary<Guid, string> _byTab = new();
    private readonly Dictionary<string, int> _refs = new(StringComparer.OrdinalIgnoreCase);

    // ワーカー (Post) だけが触る: 動いている見張り、作成中のネットワーク先の見張り、止まったネットワーク先の見張りの付け直しの判定
    private readonly Dictionary<string, Entry> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Ticket> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly RemoteWatchRetry _retry = new();

    // _watchers の鍵の写し (どのスレッドからでも読める。ワーカーが _watchers と一緒に書く。Task 5 F6: 貼り付けのあとに見張りがあるかを UI スレッドで見る)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _live = new(StringComparer.OrdinalIgnoreCase);

    // 根ごとの直列の列 (ネットワーク先の作成・破棄)。_rootGate を握って触る。
    private readonly object _rootGate = new();
    private readonly Dictionary<string, Task> _rootTails = new(StringComparer.OrdinalIgnoreCase);

    // 「見張りを始めました」のログを根ごとに 1 回にする印。切断で外れたら下ろす (自前のロックだけ。どのスレッドからでもよい)
    private readonly OncePerEpisode<string> _announced = new(StringComparer.OrdinalIgnoreCase);

    private int _instances;
    private int _raised;
    private volatile bool _watchRemote;
    private volatile bool _disposed;

    public FolderChangeWatcher(Action<Action> post, AppLog log, Dispatcher dispatcher, DriveHealthMonitor drives, bool watchRemoteFolders)
    {
        _post = post ?? throw new ArgumentNullException(nameof(post));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _drives = drives ?? throw new ArgumentNullException(nameof(drives));
        _watchRemote = watchRemoteFolders;
        _drives.StateChanged += OnRootStateChanged;
        _drives.Confirmed += OnRootConfirmed;
    }

    /// <summary>フォルダーの中身が変わった (正規形のパス)。UI スレッドで、フォルダーごとに 500 ms に 1 回まで。</summary>
    public event Action<string>? FolderChanged;

    /// <summary>ドライブのルート (<c>C:\</c>) の種類。ワーカーで呼ぶ。確認用ハーネスが差し替える。</summary>
    public Func<string, DriveType?> DriveTypeOf { get; set; } = DefaultDriveTypeOf;

    /// <summary>
    /// 作った見張りを始める (既定は <c>EnableRaisingEvents = true</c>)。ネットワーク先なら根ごとの列で、ローカルならワーカーで呼ぶ。
    /// 確認用ハーネスが差し替える (止まる作成・見に行けなかった作成・始める中で上がるエラーを作るため)。
    /// </summary>
    public Action<FileSystemWatcher> StartWatcher { get; set; } = static w => w.EnableRaisingEvents = true;

    /// <summary>止まった見張りの時間の判定に使う時計 (既定はシステムの時計)。確認用ハーネスが監視役と同じ時計に差し替える。</summary>
    public IClock Clock { get; set; } = SystemClock.Instance;

    /// <summary>通知をまとめる時間 (既定 500 ms)。</summary>
    public TimeSpan CoalesceDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>いま生きている (始められて、まだ捨てていない) <see cref="FileSystemWatcher"/> の数 (確認用)。</summary>
    public int WatcherCount => Volatile.Read(ref _instances);

    /// <summary>これまでに出した <see cref="FolderChanged"/> の数 (確認用)。</summary>
    public int RaisedCount => Volatile.Read(ref _raised);

    /// <summary>参照されているフォルダー (見張りを頼んだもの。方針で見張らないものも含む)。UI スレッドで読む (確認用)。</summary>
    public IReadOnlyCollection<string> RequestedFolders => _refs.Keys.ToArray();

    /// <summary>
    /// <paramref name="folder"/> に、いま生きた見張り (始められて、止まっていない) があるか。どのスレッドから呼んでもよい。
    /// 作っている途中・方針で見張らない (ネットワークの見張りを切っている・付け直しを止めている)・止まった見張りは false。
    /// </summary>
    public bool IsWatching(string folder) =>
        !_disposed && !string.IsNullOrWhiteSpace(folder) && _live.ContainsKey(PathNormalizer.Normalize(folder, null));

    /// <summary>
    /// 表示中のタブとそのフォルダーの組で、見張りを合わせ直す。UI スレッドで呼ぶ。フォルダーが null・空のタブは見張らない。
    /// 増えたフォルダーは見張りを作り、どのタブも見なくなったフォルダーは外す (どちらもワーカーで)。
    /// </summary>
    public void SetVisible(IEnumerable<(Guid TabId, string? Folder)> visible)
    {
        ArgumentNullException.ThrowIfNull(visible);
        if (_disposed)
        {
            return;
        }
        var next = new Dictionary<Guid, string>();
        foreach (var (id, folder) in visible)
        {
            if (!string.IsNullOrWhiteSpace(folder))
            {
                next[id] = PathNormalizer.Normalize(folder, null);
            }
        }
        foreach (var (id, key) in _byTab.ToList())
        {
            if (!next.TryGetValue(id, out var now) || !string.Equals(now, key, StringComparison.OrdinalIgnoreCase))
            {
                _byTab.Remove(id);
                Release(key);
            }
        }
        foreach (var (id, key) in next)
        {
            if (!_byTab.ContainsKey(id))
            {
                _byTab[id] = key;
                AddRef(key);
            }
        }
    }

    /// <summary>
    /// 設定 <c>Network.WatchRemoteFolders</c> を反映する (<see cref="SettingsApplier"/> から、UI スレッドで)。
    /// 切ったらネットワーク先の見張りをすべて捨て、入れたら表示中のフォルダーについて付け直す。
    /// </summary>
    public void SetWatchRemoteFolders(bool on)
    {
        if (_disposed || _watchRemote == on)
        {
            return;
        }
        _watchRemote = on;
        if (!on)
        {
            _post(() => DropRemote(root: null, reason: "設定"));
            return;
        }
        foreach (var key in _refs.Keys.ToList())
        {
            _post(() => Create(key, reattach: false));
        }
    }

    /// <summary>すべての見張りを外す (終了時)。UI スレッドで呼ぶ。捨てるのはワーカー (ネットワーク先は根ごとの列)。</summary>
    public void DetachAll()
    {
        foreach (var key in _refs.Keys.ToList())
        {
            _refs.Remove(key);
            _post(() => Remove(key));
        }
        _byTab.Clear();
    }

    /// <summary>以後の通知を出さない。残っている watcher は <see cref="DetachAll"/> でワーカーが捨てる (ここでは触らない)。</summary>
    public void Dispose()
    {
        _disposed = true;
        _drives.StateChanged -= OnRootStateChanged;
        _drives.Confirmed -= OnRootConfirmed;
    }

    private void AddRef(string key)
    {
        _refs.TryGetValue(key, out var n);
        _refs[key] = n + 1;
        if (n == 0)
        {
            _post(() => Create(key, reattach: false));
        }
    }

    private void Release(string key)
    {
        if (!_refs.TryGetValue(key, out var n))
        {
            return;
        }
        if (n > 1)
        {
            _refs[key] = n - 1;
            return;
        }
        _refs.Remove(key);
        _post(() => Remove(key));
    }

    // 監視役のスレッド (プローブの完了・ReportFailure を呼んだスレッド) で上がる。ここから例外を出さない。
    private void OnRootStateChanged(DriveRoot root)
    {
        try
        {
            if (!_disposed && root.IsNetwork && root.State == DriveState.Disconnected)
            {
                _announced.Reset(root.Root);
                _post(() => DropRemote(root.Root, reason: "切断"));
            }
            // Connected は Confirmed で扱う (状態が変わらない確認でも上がるため)。Reconnecting は何もしない: 見張りは切断のときに捨ててある
        }
        catch (Exception ex)
        {
            Debug.WriteLine("FolderChangeWatcher drive state handler failed: " + ex.GetType().Name);
        }
    }

    // 監視役のスレッドで、プローブが「接続」と確かめるたびに上がる。ここから例外を出さない。
    private void OnRootConfirmed(DriveRoot root)
    {
        try
        {
            if (!_disposed && root.IsNetwork)
            {
                // 表示中のフォルダー (参照の数) は UI スレッドが持つ。そこで拾ってワーカーへ渡す
                _dispatcher.BeginInvoke(DispatcherPriority.Background, () => ReattachRoot(root.Root));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("FolderChangeWatcher drive confirmed handler failed: " + ex.GetType().Name);
        }
    }

    // UI スレッド。根の下の表示中のフォルダーを 1 回ずつ付け直す (見張り済み・作成中はワーカーの Create が飛ばす)。
    private void ReattachRoot(string root)
    {
        if (_disposed)
        {
            return;
        }
        foreach (var key in _refs.Keys.ToList())
        {
            if (string.Equals(PathNormalizer.RootOf(key), root, StringComparison.OrdinalIgnoreCase))
            {
                _post(() => Create(key, reattach: true));
            }
        }
    }

    // ---- ワーカー ----

    private void Create(string key, bool reattach)
    {
        if (_disposed || _watchers.ContainsKey(key) || _pending.ContainsKey(key))
        {
            return;
        }
        switch (WatchPolicy.Decide(key, DriveTypeOf, _drives.StateOf, _watchRemote))
        {
            case WatchKind.Local:
                if (TryStart(key, remote: false) is { } entry)
                {
                    _watchers[key] = entry;
                    _live[key] = 0;
                }
                return;
            case WatchKind.Remote:
                if (reattach)
                {
                    // 接続を確かめた: 止まっていたなら、付け直すか (続けて失敗していないか) を判定に聞く
                    var decision = _retry.Confirmed(key, Clock.UtcNow);
                    if (decision == ReattachDecision.HoldStarted)
                    {
                        // 止めるのはこのフォルダー 1 つだけ (RemoteWatchRetry の数えはフォルダーごと)。括弧の中は根だけ (フォルダー名は書かない)
                        _log.Info(Module, $"ネットワーク上のフォルダー 1 つの見張りが続けて失敗したため、そのフォルダーはしばらく付け直しません ({PerfKeys.ForPath(key)})");
                    }
                    if (decision != ReattachDecision.Attach)
                    {
                        return;
                    }
                }
                var ticket = new Ticket(key, PathNormalizer.RootOf(key) ?? key);
                _pending[key] = ticket;
                OnRootQueue(ticket.Root, () => RunRemoteCreate(ticket));
                return;
            default:
                return;
        }
    }

    // 根ごとの列 (スレッドプール)。ここで共有に触れる (止まるのはこの根の列だけ)。
    private void RunRemoteCreate(Ticket ticket)
    {
        Entry? entry = null;
        var attempted = false;
        try
        {
            if (ticket.Cancelled || _disposed || !_watchRemote || _drives.StateOf(ticket.Root) != DriveState.Connected)
            {
                // 列で待つ間に要らなくなった・切れた: 共有に触れずに飛ばす
                return;
            }
            attempted = true;
            entry = TryStart(ticket.Key, remote: true);
        }
        finally
        {
            // 想定外の例外で抜けても、作成中の印は必ず下ろす (残すと、このフォルダーは表示し直すまで付け直せない)
            _post(() => CompleteRemote(ticket, entry, attempted));
        }
    }

    private void CompleteRemote(Ticket ticket, Entry? entry, bool attempted)
    {
        var current = _pending.TryGetValue(ticket.Key, out var t) && ReferenceEquals(t, ticket);
        if (current)
        {
            _pending.Remove(ticket.Key);
        }
        if (entry is not null && entry.Failed)
        {
            // 始めたあと、登録する前にエラーで止まった: 始められなかったのと同じ
            CloseEntry(entry);
            entry = null;
        }
        if (entry is null)
        {
            if (current && attempted && !ticket.Cancelled)
            {
                // 始められなかった: 次に接続を確かめたときに判定する (今すぐ確かめてもらう。切断だったならその停止は数えない)
                _retry.Stopped(ticket.Key, null, Clock.UtcNow);
                _drives.RequestProbe(ticket.Key);
            }
            return;
        }
        var keep = current && !ticket.Cancelled && !_disposed && _watchRemote && _drives.StateOf(ticket.Root) == DriveState.Connected;
        if (!keep)
        {
            // 作っている間に外された (タブが移った・切断した・設定を切った)
            CloseEntry(entry);
            return;
        }
        _watchers[ticket.Key] = entry;
        _live[ticket.Key] = 0;
        // ここで初めて「見張っている」: 始められて、エラーで止まっておらず、まだ要る見張りを登録できた
        // 根 (K: / unc) ごとに、切断から戻って最初に付いた 1 本だけ書く (タブを切り替えるたびの行と、フォルダー名は書かない)
        if (_announced.TryAnnounce(ticket.Root))
        {
            _log.Info(Module, $"ネットワーク上のフォルダーの見張りを始めました ({PerfKeys.ForPath(ticket.Root)})");
        }
    }

    // 作って始める。始められたら数え、失敗したら null。ローカルはワーカーで、ネットワーク先は根ごとの列で呼ぶ。
    private Entry? TryStart(string key, bool remote)
    {
        FileSystemWatcher? w = null;
        Entry? entry = null;
        try
        {
            w = new FileSystemWatcher(key)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
                InternalBufferSize = BufferSize,
            };
            entry = new Entry(this, key, w, remote);
            w.Changed += entry.OnChanged;
            w.Created += entry.OnChanged;
            w.Deleted += entry.OnChanged;
            w.Renamed += entry.OnRenamed;
            w.Error += entry.OnError;
            entry.MarkStarted(Clock.UtcNow);
            StartWatcher(w);
            if (entry.Failed)
            {
                // EnableRaisingEvents の中で Error が上がった (最初の ReadDirectoryChangesW の失敗。通知に応じない共有など)。例外にはならない
                entry.MarkClosed();
                _log.Info(Module, remote
                    ? "ネットワーク上のフォルダーの変更を見張れませんでした (始めてすぐ止まりました)"
                    : "フォルダーの変更を見張れませんでした (始めてすぐ止まりました)");
                return null;
            }
            Interlocked.Increment(ref _instances);
            w = null;
            return entry;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or PlatformNotSupportedException
            or Win32Exception)
        {
            // フォルダーが無い・開けない・共有が通知に応じない。見張らずに続ける (読み直しは F5 で)。
            entry?.MarkClosed();
            // 理由の確認 (File.GetAttributes) は届かない共有で長く止まりうる。TryStart はローカルなら _post のワーカー、
            // ネットワーク先なら根ごとの列で動くので UI スレッドは止まらない。Describe は probe の例外をすべて文にするので投げない。
            var reason = WatchFailureReason.Describe(() => File.GetAttributes(key));
            _log.Info(Module, remote
                ? $"ネットワーク上のフォルダーの変更を見張れませんでした ({ex.GetType().Name}、{reason})"
                : $"フォルダーの変更を見張れませんでした ({ex.GetType().Name}、{reason})");
            return null;
        }
        finally
        {
            w?.Dispose();
        }
    }

    private void Remove(string key)
    {
        // タブが見なくなった: 止まった記録も消す (次に表示されたら新しく試す)
        _retry.Forget(key);
        if (_pending.Remove(key, out var ticket))
        {
            ticket.Cancelled = true;
        }
        if (_watchers.Remove(key, out var entry))
        {
            _live.TryRemove(key, out _);
            CloseEntry(entry);
        }
    }

    // ネットワーク先の見張りを捨てる (root が null ならすべての根)。作成中のものは取り消す。参照の数はそのまま (付け直しは接続の確認・設定で)。
    private void DropRemote(string? root, string reason)
    {
        // 作成中のチケットはどれもネットワーク先。動いている見張りは Remote の印で見分ける
        bool Match(string key) => root is null || string.Equals(PathNormalizer.RootOf(key), root, StringComparison.OrdinalIgnoreCase);

        foreach (var (key, ticket) in _pending.Where(p => Match(p.Key)).ToList())
        {
            ticket.Cancelled = true;
            _pending.Remove(key);
        }
        var dropped = 0;
        foreach (var (key, entry) in _watchers.Where(p => p.Value.Remote && Match(p.Key)).ToList())
        {
            _watchers.Remove(key);
            _live.TryRemove(key, out _);
            CloseEntry(entry);
            dropped++;
        }
        if (root is null)
        {
            _retry.Clear();
        }
        else
        {
            // 切断: この根の下で止まっていた見張りの停止は、切断が原因として数えない
            _retry.RootWentDown(root);
        }
        if (dropped > 0)
        {
            _log.Info(Module, $"ネットワーク上のフォルダーの見張りを外しました ({reason}、{dropped} 件)");
        }
    }

    // 働かなくなった見張りを捨てる (参照の数はそのまま: タブが外れたときの Remove は何もしない。もう一度表示されたら作り直す)
    private void Drop(string key, Entry entry)
    {
        if (!_watchers.TryGetValue(key, out var current) || !ReferenceEquals(current, entry))
        {
            return;
        }
        _watchers.Remove(key);
        _live.TryRemove(key, out _);
        CloseEntry(entry);
        if (entry.Remote)
        {
            // 次に接続を確かめたときに付け直すかを決める (監視役への確認の依頼はエラーの通知の中で出してある)
            var now = Clock.UtcNow;
            _retry.Stopped(key, entry.RanFor(now), now);
        }
    }

    // ワーカーで呼ぶ。以後の通知はすぐ止め、閉じる (ハンドルを閉じる) のはローカルならここで、ネットワーク先は根ごとの列で。
    private void CloseEntry(Entry entry)
    {
        entry.MarkClosed();
        if (entry.Remote)
        {
            OnRootQueue(PathNormalizer.RootOf(entry.Key) ?? entry.Key, () => DisposeEntry(entry));
        }
        else
        {
            DisposeEntry(entry);
        }
    }

    private void DisposeEntry(Entry entry)
    {
        entry.Close();
        Interlocked.Decrement(ref _instances);
    }

    private void OnRootQueue(string root, Action work)
    {
        lock (_rootGate)
        {
            _rootTails.TryGetValue(root, out var tail);
            _rootTails[root] = (tail ?? Task.CompletedTask).ContinueWith(_ =>
            {
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    _log.Error(Module, "ネットワーク上のフォルダーの見張りの準備に失敗しました", ex);
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    // スレッドプールから。UI スレッドへは 1 回だけ渡す。
    /// <summary>
    /// 確認用: true の間、届いた通知を捨て、まとめの予約もしない (予約済みの物は、届いた時点で捨てる)。既定 false。製品のコードは設定しない。
    /// ハーネスの場面が、場面の頼んだ読み直しだけで数を数えるために使う (戻したあとに予約は残らない)。
    /// </summary>
    internal bool SuppressNotificationsForHarness
    {
        get => Volatile.Read(ref _suppressForHarness);
        set => Volatile.Write(ref _suppressForHarness, value);
    }

    private bool _suppressForHarness;

    private void Raise(string key)
    {
        if (_disposed || SuppressNotificationsForHarness)
        {
            return;
        }
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            // 待っている間に外した (タブが移った・閉じた) フォルダーは読み直さない
            if (_disposed || !_refs.ContainsKey(key) || SuppressNotificationsForHarness)
            {
                return;
            }
            Interlocked.Increment(ref _raised);
            try
            {
                FolderChanged?.Invoke(key);
            }
            catch (Exception ex)
            {
                _log.Error(Module, "フォルダーの変更を一覧へ反映できませんでした", ex);
            }
        });
    }

    private static DriveType? DefaultDriveTypeOf(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>作成中のネットワーク先の見張り 1 つ。<see cref="Cancelled"/> はワーカーが立て、根ごとの列が読む。</summary>
    private sealed class Ticket
    {
        private volatile bool _cancelled;

        public Ticket(string key, string root)
        {
            Key = key;
            Root = root;
        }

        public string Key { get; }

        public string Root { get; }

        public bool Cancelled
        {
            get => _cancelled;
            set => _cancelled = value;
        }
    }

    /// <summary>1 つのフォルダーの見張り。通知はスレッドプールで来る (始める中の Error は始めたスレッドで)。ここから例外を出さない。</summary>
    private sealed class Entry
    {
        private readonly FolderChangeWatcher _owner;
        private readonly FileSystemWatcher _watcher;
        private DateTimeOffset _startedAt;
        private int _scheduled;
        private int _errorLogged;
        private volatile bool _closed;
        private volatile bool _failed;

        public Entry(FolderChangeWatcher owner, string key, FileSystemWatcher watcher, bool remote)
        {
            _owner = owner;
            Key = key;
            _watcher = watcher;
            Remote = remote;
        }

        public string Key { get; }

        /// <summary>ネットワーク先 (閉じるのは根ごとの列。切断で捨てる)。</summary>
        public bool Remote { get; }

        /// <summary>あふれ以外のエラーで止まった (以後この見張りは働かない)。</summary>
        public bool Failed => _failed;

        /// <summary>始めてから <paramref name="now"/> までの時間。</summary>
        public TimeSpan RanFor(DateTimeOffset now) => now - _startedAt;

        public void MarkStarted(DateTimeOffset now) => _startedAt = now;

        public void MarkClosed() => _closed = true;

        public void OnChanged(object sender, FileSystemEventArgs e) => Schedule();

        public void OnRenamed(object sender, RenamedEventArgs e) => Schedule();

        public void OnError(object sender, ErrorEventArgs e)
        {
            if (_closed)
            {
                return;
            }
            // あふれ (InternalBufferOverflowException) は続けて来ることがある: 読み直し 1 回につき WARN は 1 行
            var error = e.GetException();
            var overflow = error is InternalBufferOverflowException;
            if (!overflow)
            {
                // 先に印を立てる: 始める中 (EnableRaisingEvents) で上がったなら、始めた側がこれを見て登録しない
                _failed = true;
            }
            if (Interlocked.Exchange(ref _errorLogged, 1) == 0)
            {
                try
                {
                    var what = overflow ? "フォルダーの変更の通知を取りこぼしました" : "見張っているフォルダーを開けなくなりました (見張りを外します)";
                    _owner._log.Warn(Module, $"{what}。一覧を読み直します ({error?.GetType().Name ?? "unknown"})");
                }
                catch (Exception)
                {
                    // ログの失敗で通知のスレッドを落とさない。
                }
            }
            // 先に読み直しを予約する (このあと捨てても、予約した 1 回は出す)
            Schedule();
            if (overflow)
            {
                return;
            }
            // あふれ以外 (見張っているフォルダーが消えた・開けなくなった・共有が切れた) は、この見張りはもう働かない。ワーカーで捨てる
            // (フォルダーへの開いたハンドルを残すと、削除が保留のままになり読み直しが「見つからない」にならない)。
            // 登録前 (始める中・登録待ち) なら Drop は何もせず、始めた側 (TryStart / CompleteRemote) が扱う。
            _owner._post(() => _owner.Drop(Key, this));
            if (Remote)
            {
                try
                {
                    // エラーのコードだけで根を切断にしない: 今すぐ確かめてもらい、結果で決める
                    // (「接続」なら次の確認で付け直す。「切断」ならこの停止は切断が原因として数えない)
                    _owner._drives.RequestProbe(Key);
                }
                catch (Exception)
                {
                    // 監視役の失敗で通知のスレッドを落とさない。
                }
            }
        }

        /// <summary>見張りを止めて捨てる。ローカルはワーカーで、ネットワーク先は根ごとの列で呼ぶ。</summary>
        public void Close()
        {
            _closed = true;
            try
            {
                _watcher.EnableRaisingEvents = false;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // フォルダーが消えた後など。捨てるだけ。
            }
            _watcher.Dispose();
        }

        private void Schedule()
        {
            if (_closed || _owner.SuppressNotificationsForHarness || Interlocked.Exchange(ref _scheduled, 1) == 1)
            {
                return;
            }
            _ = Task.Delay(_owner.CoalesceDelay).ContinueWith(_ =>
            {
                // 先に印を下ろしてから渡す: 渡したあとに来た通知は次の 1 回に入る (最後の変更を取りこぼさない)。
                // 予約したあとに見張りを捨てても (Error で捨てた・タブが外れた) ここでは止めない: 外れたフォルダーは UI スレッドの
                // Raise が参照の数で捨てる。Error で捨てたフォルダーは、まだ見ているタブがあるので読み直す。
                Volatile.Write(ref _scheduled, 0);
                Volatile.Write(ref _errorLogged, 0);
                _owner.Raise(Key);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}
