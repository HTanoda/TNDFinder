using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;

namespace TndFinder.Shell;

/// <summary>書いてある綴りのままの、触る場所 1 つ。Parent = 親のフォルダー、Name = 最後の段、Created = できる物。</summary>
public sealed record FileOpTouch(string Parent, string Name, bool Created)
{
    /// <summary>フルパスを、親と最後の段に分ける (末尾の \ は落とす)。分けられない (根そのもの・空) なら、Parent が空の値 (読みが「分からない」にする)。</summary>
    public static FileOpTouch Of(string path, bool created = false)
    {
        var trimmed = path.TrimEnd('\\');
        var root = Path.GetPathRoot(path) ?? string.Empty;
        var at = trimmed.LastIndexOf('\\');
        if (trimmed.Length <= root.TrimEnd('\\').Length || at < 0)
        {
            return new FileOpTouch(string.Empty, trimmed, created);
        }
        var parent = trimmed[..at];
        if (parent.Length == 2 && parent[1] == ':')
        {
            parent += @"\";
        }
        return new FileOpTouch(parent, trimmed[(at + 1)..], created);
    }
}

/// <summary>
/// 終わっていない ファイル操作と、その触る場所を控える帳簿 (R08。設計書 5.2)。操作は載った順に並び、自分より先に載った、まだ外れていない操作のうち、
/// 関わりの在る物 (<see cref="FileOpRelation.Related"/>) が外れるまで待つ。読み・比べ・待ちは UI スレッドの外で進み、UI スレッドを待たない。
/// 状態の切り替え (待つ → 明けた → 渡した、待つ → 取り消し、外れた) は、どれも <see cref="_gate"/> の中で 1 か所ずつ決める。
/// </summary>
public sealed class FileOpGate
{
    /// <summary>
    /// 読みの口。テストは差し替える。既定は <see cref="Default"/>。SelfAddresses = この PC の口に今付いているアドレスを聞く口 (比べる時に、読みのスレッドの上で呼ぶ。
    /// null・null を返す・投げる = 聞けなかった。アドレスで書いたサーバーを、いつも「この PC かもしれない」と見る)。
    /// </summary>
    public sealed record Probe(Func<string, string?> FinalPath, Func<string, DriveKind> DriveKindOf, IReadOnlySet<string> SelfNames, TimeSpan ReadLimit,
        Func<IReadOnlyCollection<IPAddress>?>? SelfAddresses = null)
    {
        private static readonly Lazy<Probe> s_default = new(() => new Probe(SafeFinalPath, DriveKindOfPath, CollectSelfNames(), DeleteRecheck.TimeLimit, CurrentAddresses));

        /// <summary>UndoStat.FinalPath、GetDriveType、この PC を指す名前 (設計書 5.4。作る時に 1 回集める。ネットワークへは出ない)、DeleteRecheck.TimeLimit、
        /// この PC の口のアドレス (比べるたびに OS に聞く。ネットワークへは出ない。U01)。</summary>
        public static Probe Default => s_default.Value;

        // 起動のあとに付いたアドレスも拾うため、起動の時に集めず、比べるたびに聞く (外部の点検 (実装) の B5。U01)。OS の表を読むだけ。
        // 1 つも無い (ループバックの口すら無い) のは、FileOpRelation が、聞けなかったと見る
        private static IReadOnlyCollection<IPAddress>? CurrentAddresses()
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(u => u.Address)
                .ToArray();
            return addresses;
        }

        private static string? SafeFinalPath(string folder)
        {
            try
            {
                return UndoStat.FinalPath(folder);
            }
            catch (Exception)
            {
                return null; // 見に行けなかった = 「分からない」
            }
        }

        private static DriveKind DriveKindOfPath(string path)
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(path)!).DriveType switch
                {
                    DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom => DriveKind.Local,
                    DriveType.Network => DriveKind.Network,
                    _ => DriveKind.Unknown,
                };
            }
            catch (Exception)
            {
                return DriveKind.Unknown;
            }
        }

        // OS に聞くだけの口 (名前の解決はしない。本番機はオフラインで、帳簿を作る時に待たされてもいけない)。集められなかった物は飛ばす
        private static IReadOnlySet<string> CollectSelfNames()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(Func<string?> read)
            {
                try
                {
                    var name = read();
                    if (!string.IsNullOrEmpty(name))
                    {
                        names.Add(name);
                    }
                }
                catch (Exception)
                {
                }
            }

            Add(() => Environment.MachineName);
            Add(() => IPGlobalProperties.GetIPGlobalProperties().HostName);
            Add(() =>
            {
                var p = IPGlobalProperties.GetIPGlobalProperties();
                return string.IsNullOrEmpty(p.DomainName) ? null : p.HostName + "." + p.DomainName;
            });
            // アドレスは、ここで集めない: 比べるたびに CurrentAddresses で聞く (あとから付くアドレスを取りこぼさない)
            return names;
        }
    }

    public const int MaxParents = 16;
    public const int MaxStuckReads = 4;

    /// <summary>先に載った操作の触る場所が決まるのを、知らせなしで待つ長さ。過ぎたら、待つ知らせを出す (読みは、ふつう数 ms で終わる)。</summary>
    private static readonly TimeSpan SlowEarlierRead = TimeSpan.FromMilliseconds(500);

    private readonly Probe _probe;
    private readonly object _gate = new();
    private readonly List<Entry> _entries = new(); // 載った順。外れた物は除く
    private readonly List<ShellStaWorker> _workers = new();
    private bool _closed;
    private int _stuckReads;
    private int _stuckAsks;

    public FileOpGate(Probe? probe = null)
    {
        _probe = probe ?? Probe.Default;
    }

    /// <summary>
    /// 載せる (同期。呼んだスレッドの上で)。門が閉じていれば、onCancelled をその場で呼び、Ready が取り消しの Entry を返す。
    /// 呼ぶ側は、どの出口でも <see cref="Entry.Dispose"/> する (外し忘れると、関わりの在る後ろの操作がずっと待つ)。
    /// </summary>
    public Entry Enter(FileOpKind kind, IReadOnlyList<FileOpTouch> touches, Action? onCancelled = null)
    {
        ArgumentNullException.ThrowIfNull(touches);
        // 並びは、載せる前に写して調べる: 載せたあとに並びの読みが投げると、外れない Entry が残り、あとの全部の操作がずっと待つ (外部の点検 (実装) の B2)
        touches = touches.ToArray();
        var parents = touches.Select(t => t.Parent).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var skipRead = parents > MaxParents
            || touches.Any(t => t.Parent.Length == 0)
            || Volatile.Read(ref _stuckReads) > MaxStuckReads;
        var entry = new Entry(this, kind, onCancelled);
        Entry[] earlier;
        bool refused;
        lock (_gate)
        {
            refused = _closed;
            if (refused)
            {
                entry.State = EntryState.Cancelled;
                earlier = [];
            }
            else
            {
                earlier = _entries.ToArray();
                _entries.Add(entry);
            }
        }
        // 鍵の中で決めた値で分ける (State を鍵の外で読み直すと、載せた直後の Close の取り消しを、ここでもう 1 回数える)
        if (refused)
        {
            entry.CancelReady();
            onCancelled?.Invoke();
            return entry;
        }

        // 読み・比べ・待ちは、呼んだスレッド (UI) の外で進める
        _ = Task.Run(() => entry.RunAsync(earlier, touches, skipRead));
        return entry;
    }

    /// <summary>
    /// 門を閉じる (何度呼んでもよい): まだ渡していない Entry (待っている物と、待ちが明けた物) の onCancelled を、この呼び出しの中で 1 回ずつ呼び、
    /// Ready を取り消す。覚えているスレッドの CancelQueued を呼ぶ。この呼び出しが戻った時、帳簿の側の取り消しの数えは確定している
    /// (終了時の WARN が、遅れて届く数えを待たずに読まれないように。外部の点検 (実装) の B4)。そのあとの <see cref="Entry.TryDispatch"/> は false (呼ぶ側は、もう数えない)。
    /// </summary>
    public void Close()
    {
        Entry[] cancelled;
        ShellStaWorker[] workers;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }
            _closed = true;
            cancelled = _entries.Where(e => e.State is EntryState.Waiting or EntryState.Readied).ToArray();
            foreach (var e in cancelled)
            {
                e.State = EntryState.Cancelled;
            }
            workers = _workers.ToArray();
        }
        foreach (var e in cancelled)
        {
            e.CancelReady();
            e.OnCancelled?.Invoke();
        }
        foreach (var w in workers)
        {
            w.CancelQueued();
        }
    }

    public bool Closed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    /// <summary>覚えているスレッドの全部の終わりを、合わせて budget まで待つ (1 つの締め切り)。全部終わったら true。</summary>
    public bool JoinWorkers(TimeSpan budget)
    {
        ShellStaWorker[] workers;
        lock (_gate)
        {
            workers = _workers.ToArray();
        }
        var watch = Stopwatch.StartNew();
        var all = true;
        foreach (var w in workers)
        {
            var left = budget - watch.Elapsed;
            all &= w.Shutdown(left > TimeSpan.Zero ? left : TimeSpan.Zero, cancelQueued: false);
        }
        return all;
    }

    /// <summary>上限を過ぎて、まだ戻っていない読みの数 (テスト用)。</summary>
    internal int StuckReadsForTest => Volatile.Read(ref _stuckReads);

    private async Task<FileOpFootprint> ReadAsync(FileOpKind kind, IReadOnlyList<FileOpTouch> touches)
    {
        var read = Task.Run(() => Read(kind, touches));
        if (await Task.WhenAny(read, Task.Delay(_probe.ReadLimit)).ConfigureAwait(false) == read)
        {
            return await read.ConfigureAwait(false);
        }
        // 上限を過ぎた: 「分からない」で決め、遅れて届いた読みは捨てる。戻るまで、止まった読みとして数える
        Interlocked.Increment(ref _stuckReads);
        _ = read.ContinueWith(_ => Interlocked.Decrement(ref _stuckReads), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return FileOpFootprint.UnknownOf(kind);
    }

    private FileOpFootprint Read(FileOpKind kind, IReadOnlyList<FileOpTouch> touches)
    {
        try
        {
            var finals = new Dictionary<string, (string? Final, DriveKind? Drive)>(StringComparer.OrdinalIgnoreCase);
            var paths = new List<TouchPath>(touches.Count);
            foreach (var t in touches)
            {
                if (!finals.TryGetValue(t.Parent, out var read))
                {
                    DriveKind? drive = t.Parent.Length >= 2 && t.Parent[1] == ':' ? _probe.DriveKindOf(t.Parent) : null;
                    read = (_probe.FinalPath(t.Parent), drive);
                    finals[t.Parent] = read;
                }
                var resolved = FileOpRelation.Resolve(t.Parent, t.Name, t.Created, read.Final, read.Drive);
                if (resolved is null || (t.Created && IsAliasOfExisting(t)))
                {
                    return FileOpFootprint.UnknownOf(kind);
                }
                paths.Add(resolved.Value);
            }
            return new FileOpFootprint(kind, paths, false);
        }
        catch (Exception)
        {
            return FileOpFootprint.UnknownOf(kind);
        }
    }

    // 聞けなかった (口が無い・投げた・読みの上限を過ぎた) = null = アドレスで書いたサーバーを、この PC かもしれないと見る (待つ向き。外部の点検 (U01) の 2)。
    // 上限を過ぎて戻らない問い合わせは、戻るまで数え、MaxStuckReads を超えたら、もう聞かない (スレッドを積み増さない。外部の点検 (U01) の 2 回目の 3)
    private async Task<IReadOnlyCollection<IPAddress>?> AskSelfAddressesAsync()
    {
        if (Volatile.Read(ref _stuckAsks) > MaxStuckReads)
        {
            return null;
        }
        var ask = Task.Run(() =>
        {
            try
            {
                return _probe.SelfAddresses?.Invoke();
            }
            catch (Exception)
            {
                return null;
            }
        });
        if (await Task.WhenAny(ask, Task.Delay(_probe.ReadLimit)).ConfigureAwait(false) == ask)
        {
            return await ask.ConfigureAwait(false);
        }
        Interlocked.Increment(ref _stuckAsks);
        _ = ask.ContinueWith(_ => Interlocked.Decrement(ref _stuckAsks), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return null;
    }

    private static bool HasUnc(FileOpFootprint f) => f.Paths.Any(p => p.Path.StartsWith(@"\\", StringComparison.Ordinal));

    /// <summary>
    /// できる物の名前が、もう在る項目の別名か (手で付けた短い名前は「~」を含まないことが在る。その項目の操作と、同じディレクトリの項目を取り合う。
    /// 外部の点検 (実装) の B5)。親 + 名前の本当のパスの最後の段が、名前と違えば、別名。無い・読めない名前は、別名でない (ふつうの、これから作る名前)。
    /// </summary>
    private bool IsAliasOfExisting(FileOpTouch t)
    {
        var final = _probe.FinalPath(Path.Combine(t.Parent, t.Name));
        return final is not null && !final.TrimEnd('\\').EndsWith(@"\" + t.Name, StringComparison.OrdinalIgnoreCase);
    }

    internal enum EntryState { Waiting, Readied, Dispatched, Cancelled, Removed }

    public sealed class Entry : IDisposable
    {
        private readonly FileOpGate _owner;
        private readonly FileOpKind _kind;
        private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FileOpFootprint> _footprint = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ShellStaWorker? _worker;
        private Action? _onWaiting;
        private bool _waitingKnown;

        internal Entry(FileOpGate owner, FileOpKind kind, Action? onCancelled)
        {
            _owner = owner;
            _kind = kind;
            OnCancelled = onCancelled;
        }

        // 帳簿の鍵 (_owner._gate) の中で読み書きする
        internal EntryState State { get; set; }

        internal Action? OnCancelled { get; }

        /// <summary>待ちが明けたら終わる。値 = 待つ相手が 1 つでも在ったか。門が閉じたら取り消し。続きは UI スレッドへ戻さない (RunContinuationsAsynchronously)。</summary>
        public Task<bool> Ready => _ready.Task;

        internal void CancelReady() => _ready.TrySetCanceled();

        /// <summary>待つ相手が在ると分かった時に 1 回 (Ready より前。どのスレッドから呼ばれるかは決めない)。Enter のあとすぐに付ける。付ける前に分かっていたら、付けた時に呼ぶ。</summary>
        public void OnWaiting(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            lock (_owner._gate)
            {
                if (!_waitingKnown)
                {
                    _onWaiting = callback;
                    return;
                }
            }
            Notify(callback);
        }

        // 知らせは、できれば出す物: 受け口が投げても、操作は止めない・呼んだ側へ出さない (外部の点検 (実装) の B2・B3)
        private static void Notify(Action? callback)
        {
            try
            {
                callback?.Invoke();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// 引き渡し。帳簿の鍵の中で、待ちが明けていて、門が閉じていなければ dispatch を呼んで true。そうでなければ、呼ばずに false。
        /// 門が閉じていたときの取り消しは、Close が onCancelled で数えて在る (呼ぶ側は、数えない)。待ちが明ける前 (Ready が終わる前) の呼び出しも false。
        /// dispatch の中で作った、その操作だけのスレッドは、戻り値で渡す (null = 覚えるスレッドは無い)。帳簿が覚え、Dispose で忘れる。
        /// </summary>
        public bool TryDispatch(Func<ShellStaWorker?> dispatch)
        {
            ArgumentNullException.ThrowIfNull(dispatch);
            // 門を閉じる処理と同じ鍵の中で、積む所まで済ませる (設計書 5.2 の表。外部の点検の 2): 渡したスレッドは、必ず Close の一覧に入る
            lock (_owner._gate)
            {
                // Close は、Readied も取り消しに替える。だから、Readied なら門は開いている
                if (State != EntryState.Readied)
                {
                    return false;
                }
                var worker = dispatch();
                State = EntryState.Dispatched;
                if (worker is not null)
                {
                    _worker = worker;
                    _owner._workers.Add(worker);
                }
                return true;
            }
        }

        /// <summary>外す (何度呼んでもよい。どのスレッドからでも)。終わりの合図を立てる。</summary>
        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (State == EntryState.Removed)
                {
                    return;
                }
                State = EntryState.Removed;
                _owner._entries.Remove(this);
                if (_worker is not null)
                {
                    _owner._workers.Remove(_worker);
                }
            }
            _ready.TrySetCanceled();
            _done.TrySetResult();
        }

        internal async Task RunAsync(Entry[] earlier, IReadOnlyList<FileOpTouch> touches, bool skipRead)
        {
            try
            {
                // 1. 自分の読み (UI の外。上限つき)
                var footprint = skipRead ? FileOpFootprint.UnknownOf(_kind) : await _owner.ReadAsync(_kind, touches).ConfigureAwait(false);

                // 2. 先の、まだ外れていない全部の触る場所が決まるのを待つ。先の名前の変更・移動・元に戻すが、自分の通る道を触るなら「分からない」に替える
                //    (先が「分からない」名前の変更なども、通る道を触らないと言い切れないので、同じく替える)
                // 先の読みが長引いたら (切断中の共有など)、関わりが分かる前でも、待つ知らせを出す (黙って待たせない。通しのレビューの Important-2)
                var settled = Task.WhenAll(earlier.Select(p => Task.WhenAny(p._footprint.Task, p._done.Task)));
                if (await Task.WhenAny(settled, Task.Delay(SlowEarlierRead)).ConfigureAwait(false) != settled)
                {
                    SignalWaiting();
                }
                await settled.ConfigureAwait(false);
                // この PC の口のアドレスは、比べる時に 1 回だけ聞く。比べる相手が在り、UNC の触る場所が比べに入るときだけ
                // (ローカルどうし・先の操作が無いときは聞かない。外部の点検 (U01) の 2、2 回目の 2)
                var compared = earlier.Where(p => p._footprint.Task.IsCompletedSuccessfully).Select(p => p._footprint.Task.Result).ToArray();
                var selfAddresses = !footprint.Unknown && compared.Length > 0 && (HasUnc(footprint) || compared.Any(HasUnc))
                    ? await _owner.AskSelfAddressesAsync().ConfigureAwait(false)
                    : null;
                foreach (var p in earlier)
                {
                    await Task.WhenAny(p._footprint.Task, p._done.Task).ConfigureAwait(false);
                    if (footprint.Unknown || !p._footprint.Task.IsCompletedSuccessfully)
                    {
                        continue;
                    }
                    var pf = p._footprint.Task.Result;
                    if (FileOpRelation.MutatesRouteOf(pf, footprint, _owner._probe.SelfNames, selfAddresses)
                        || (pf.Unknown && pf.Kind is FileOpKind.Rename or FileOpKind.Move or FileOpKind.Undo))
                    {
                        footprint = FileOpFootprint.UnknownOf(_kind);
                    }
                }
                _footprint.TrySetResult(footprint); // ここで決まる (あとから変えない)

                // 3. 先の、関わりの在る物が外れるのを待つ
                var waits = new List<Task>();
                foreach (var p in earlier)
                {
                    if (!p._done.Task.IsCompleted && FileOpRelation.Related(p._footprint.Task.Result, footprint, _owner._probe.SelfNames, selfAddresses))
                    {
                        waits.Add(p._done.Task);
                    }
                }
                if (waits.Count > 0)
                {
                    SignalWaiting();
                    await Task.WhenAll(waits).ConfigureAwait(false);
                }

                // 4. 明けた (門が閉じていたら、Close が取り消しを済ませている)
                lock (_owner._gate)
                {
                    if (State != EntryState.Waiting)
                    {
                        return;
                    }
                    State = EntryState.Readied;
                }
                _ready.TrySetResult(waits.Count > 0);
            }
            catch (Exception ex)
            {
                // 帳簿の中の想定外の失敗: 決まっていない触る場所は「分からない」にして、後ろを止めない。この操作は走らせない。
                // 状態を鍵の中で替えてから知らせる: あとから来る Close が、同じ操作を取り消しとして、もう 1 回数えないように (外部の点検 (実装) の B3。
                // 呼ぶ側が、Ready の例外で 1 回数える。Close が先に取り消していたら、Ready はもう取り消しで終わっている)
                _footprint.TrySetResult(FileOpFootprint.UnknownOf(_kind));
                lock (_owner._gate)
                {
                    if (State == EntryState.Waiting)
                    {
                        State = EntryState.Cancelled;
                    }
                }
                _ready.TrySetException(ex);
            }
        }

        private void SignalWaiting()
        {
            Action? callback;
            lock (_owner._gate)
            {
                _waitingKnown = true;
                callback = _onWaiting;
                _onWaiting = null;
            }
            Notify(callback);
        }
    }
}
