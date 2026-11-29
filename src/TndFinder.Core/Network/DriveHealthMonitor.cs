using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;

namespace TndFinder.Core.Network;

/// <summary>
/// 「この root に届くか」を一元管理する。タブはパスを保ったまま、画面はドライブごとの状態を
/// ここから読む。タイマーは持たない (App が 1 秒周期で <see cref="TickAsync"/> を呼ぶ)。
/// <para>状態の規則:</para>
/// <list type="bullet">
/// <item>ローカルの root (<c>isNetworkRoot</c> が false) は登録した時点で <see cref="DriveState.Connected"/>。プローブしない。</item>
/// <item>ネットワークの root は <see cref="DriveState.Unknown"/> で登録し、次の <see cref="TickAsync"/> ですぐ調べる。</item>
/// <item>プローブの結果: <see cref="ProbeOutcome.Reachable"/> / <see cref="ProbeOutcome.Missing"/> は
/// <see cref="DriveState.Connected"/> (次は <see cref="NetworkSettings.ConnectedPollSec"/> 後)。
/// <see cref="ProbeOutcome.Unreachable"/> は <see cref="DriveState.Disconnected"/>
/// (次は <see cref="NetworkSettings.DisconnectedPollSec"/> 後)。</item>
/// <item>切断中の root を調べている間だけ <see cref="DriveState.Reconnecting"/> (表示用)。
/// 接続中からの切断は Reconnecting を経ずに直接 Disconnected。</item>
/// <item><see cref="StateChanged"/> は状態の値が変わったときだけ、ロックの外で上げる。
/// <see cref="Confirmed"/> はプローブの結果が「接続」のたびに (Connected → Connected も)、StateChanged のあとで上げる。</item>
/// <item><see cref="RequestProbe"/> は接続中の root を次の回で調べ直させる (状態はプローブの結果が決める)。</item>
/// <item>プローブを出したあとに <see cref="OnNetworkChanged"/> / <see cref="ReportFailure"/> / <see cref="RequestProbe"/> が来たら、
/// 戻ってきた結果は古いので捨てる (状態も期限も、あとから来た側の決定を残す)。</item>
/// </list>
/// <para>
/// スレッド: 公開メンバーはどのスレッドから呼んでもよい。ロックは 1 つで、プローブを待つ間は握らない。
/// <see cref="TickAsync"/> は回を重ねない (前の回が終わっていなければすぐ戻る)。
/// 監視役自身もプローブをタイムアウトの 2 倍で打ち切るので、応答しないプローブ実装でも回が止まらない。
/// </para>
/// </summary>
public sealed class DriveHealthMonitor : IDisposable
{
    /// <summary>監視役による打ち切りで返す結果のコード (ERROR_SEM_TIMEOUT)。</summary>
    private const int TimeoutWin32 = 121;

    private const string LogModule = "drive";

    private readonly IPathProbe _probe;
    private readonly IClock _clock;
    private readonly Func<string, bool> _isNetworkRoot;
    private readonly AppLog? _log;
    // 値はプローブのたびに読む (設定画面の変更は次のプローブから効く)。節ごとの差し替えは Reconfigure
    private volatile NetworkSettings _settings;

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Entry> _order = new();

    // Dispose では Cancel だけ行う (Dispose すると、競合した TickAsync の Token 取得が例外になる)。
    private readonly CancellationTokenSource _disposeCts = new();
    private int _ticking;
    private volatile bool _disposed;

    public DriveHealthMonitor(IPathProbe probe, IClock clock, Func<string, bool> isNetworkRoot, NetworkSettings s, AppLog? log = null)
    {
        _log = log;
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _isNetworkRoot = isNetworkRoot ?? throw new ArgumentNullException(nameof(isNetworkRoot));
        _settings = s ?? throw new ArgumentNullException(nameof(s));
    }

    /// <summary>
    /// 設定の節を差し替える (持ち運びの読み込みは節ごと置き換えるため)。次のプローブから新しい値を使う。
    /// 予定済みの次のプローブの時刻は変えない。
    /// </summary>
    public void Reconfigure(NetworkSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        _settings = s;
    }

    /// <summary>状態が変わった root の写し。ロックの外で、呼び出したスレッドの上で上がる。</summary>
    public event Action<DriveRoot>? StateChanged;

    /// <summary>
    /// プローブの結果で root が「接続」と確かめられた (Connected → Connected も、Missing も含む)。<see cref="StateChanged"/> のあとで、
    /// ロックの外で、呼び出したスレッドの上で上がる。出したあとに割り込みがあった (古い) 結果では上げない。
    /// フォルダーの見張りが、止まった見張りを「次に接続を確かめたとき」に付け直すために使う (Task 5 / F17)。
    /// </summary>
    public event Action<DriveRoot>? Confirmed;

    /// <summary>
    /// 接続中のネットワークの root を、次の <see cref="TickAsync"/> で調べ直す (見張りのエラーなど、切断かもしれないが確かでない兆候のとき)。
    /// 状態はここでは変えず、プローブの結果が決める。プローブ中の結果は古いとして捨てる。
    /// 切断中・再接続中 (切断中の確認の間隔で調べている)、未登録、ローカルの root は何もしない。
    /// </summary>
    public void RequestProbe(string path)
    {
        var root = PathNormalizer.RootOf(path);
        if (root == null)
        {
            return;
        }
        lock (_lock)
        {
            if (!_entries.TryGetValue(root, out var e) || !e.IsNetwork || e.State is DriveState.Disconnected or DriveState.Reconnecting)
            {
                return;
            }
            e.NextProbeAt = _clock.UtcNow;
            e.Generation++;
        }
    }

    /// <summary>登録済みの root の写し (登録順)。</summary>
    public IReadOnlyList<DriveRoot> Roots
    {
        get
        {
            lock (_lock)
            {
                return _order.Select(e => e.Snapshot()).ToList();
            }
        }
    }

    /// <summary>
    /// <paramref name="path"/> の root を登録する。root を求められないパス (特殊フォルダー・不正) は無視する。
    /// 登録済みなら何もしない。
    /// </summary>
    public void Track(string path)
    {
        var root = PathNormalizer.RootOf(path);
        if (root == null || _disposed)
        {
            return;
        }

        lock (_lock)
        {
            if (_entries.ContainsKey(root))
            {
                return;
            }
        }

        // 判定 (DriveInfo など) はロックの外で行う。判定できなければネットワーク扱い
        // (調べて確かめるほうが、確かめずに「接続」と言うより安全)。
        bool isNetwork;
        try
        {
            isNetwork = _isNetworkRoot(root);
        }
        catch (Exception)
        {
            isNetwork = true;
        }

        lock (_lock)
        {
            if (_entries.ContainsKey(root))
            {
                return;
            }
            var initial = isNetwork ? DriveState.Unknown : DriveState.Connected;
            var entry = new Entry(root, isNetwork)
            {
                State = initial,
                LoggedState = initial,
                NextProbeAt = _clock.UtcNow,
            };
            _entries.Add(root, entry);
            _order.Add(entry);
        }
    }

    /// <summary>root (または root の下のパス) の状態。未登録なら <see cref="DriveState.Unknown"/>。</summary>
    public DriveState StateOf(string root)
    {
        var key = PathNormalizer.RootOf(root);
        if (key == null)
        {
            return DriveState.Unknown;
        }
        lock (_lock)
        {
            return _entries.TryGetValue(key, out var e) ? e.State : DriveState.Unknown;
        }
    }

    /// <summary>期限が来たネットワークの root を並行してプローブし、結果を反映する。</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        if (_disposed || Interlocked.CompareExchange(ref _ticking, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var now = _clock.UtcNow;
            var timeout = ProbeTimeout();
            var due = new List<(Entry Entry, long Generation)>();
            var events = new List<StateEvent>();

            lock (_lock)
            {
                foreach (var e in _order)
                {
                    if (!e.IsNetwork || now < e.NextProbeAt)
                    {
                        continue;
                    }
                    due.Add((e, e.Generation));
                    if (e.State == DriveState.Disconnected)
                    {
                        SetState(e, DriveState.Reconnecting, events);
                    }
                }
            }
            Raise(events);

            if (due.Count == 0)
            {
                return;
            }

            ProbeResult?[] results;
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposeCts.Token))
            {
                var tasks = new Task<ProbeResult?>[due.Count];
                for (var i = 0; i < due.Count; i++)
                {
                    tasks[i] = ProbeOneAsync(due[i].Entry.Root, timeout, linked.Token);
                }
                results = await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            events.Clear();
            var confirmed = new List<DriveRoot>();
            var doneAt = _clock.UtcNow;
            lock (_lock)
            {
                for (var i = 0; i < due.Count; i++)
                {
                    if (Apply(due[i].Entry, due[i].Generation, results[i], doneAt, events))
                    {
                        confirmed.Add(due[i].Entry.Snapshot());
                    }
                }
            }
            Raise(events);
            RaiseConfirmed(confirmed);

            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            Volatile.Write(ref _ticking, 0);
        }
    }

    /// <summary>ネットワークが変わった。すべてのネットワークの root を次の <see cref="TickAsync"/> で調べる。</summary>
    public void OnNetworkChanged()
    {
        lock (_lock)
        {
            var now = _clock.UtcNow;
            foreach (var e in _order)
            {
                if (!e.IsNetwork)
                {
                    continue;
                }
                e.NextProbeAt = now;
                e.Generation++;
            }
        }
    }

    /// <summary>
    /// 列挙などで Win32 エラーを見た。切断系なら root を即 <see cref="DriveState.Disconnected"/> にし、
    /// 次のプローブを「今 + <see cref="NetworkSettings.DisconnectedPollSec"/>」にする。
    /// それ以外のコード、未登録・ローカルの root は何もしない。
    /// </summary>
    public void ReportFailure(string path, int win32)
    {
        if (!Win32ErrorClassifier.IsDisconnect(win32))
        {
            return;
        }
        var root = PathNormalizer.RootOf(path);
        if (root == null)
        {
            return;
        }

        var events = new List<StateEvent>();
        lock (_lock)
        {
            if (!_entries.TryGetValue(root, out var e) || !e.IsNetwork)
            {
                return;
            }
            e.Generation++;
            e.NextProbeAt = _clock.UtcNow + DisconnectedPoll();
            SetState(e, DriveState.Disconnected, events);
        }
        Raise(events);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        StateChanged = null;
        Confirmed = null;
        _disposeCts.Cancel();
    }

    private async Task<ProbeResult?> ProbeOneAsync(string root, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var result = await _probe.ProbeAsync(root, timeout, ct).WaitAsync(timeout + timeout, ct).ConfigureAwait(false);
            return result ?? new ProbeResult(ProbeOutcome.Unreachable, 0, TimeSpan.Zero);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 打ち切り (呼び出し元のキャンセル / Dispose)。答えは無いので状態を動かさない。
            return null;
        }
        catch (TimeoutException)
        {
            return new ProbeResult(ProbeOutcome.Unreachable, TimeoutWin32, timeout + timeout);
        }
        catch (Exception)
        {
            // プローブは失敗を結果で返す契約だが、投げられても「確かめられなかった」として扱う。
            return new ProbeResult(ProbeOutcome.Unreachable, 0, TimeSpan.Zero);
        }
    }

    // _lock を握って呼ぶ。結果で「接続」と確かめたら true。
    private bool Apply(Entry e, long generation, ProbeResult? result, DateTimeOffset now, List<StateEvent> events)
    {
        if (e.Generation != generation || result == null)
        {
            // 出したあとに割り込みがあった (結果は古い) か、答えが無い。
            // 状態と期限は割り込んだ側の決定を残し、表示用の Reconnecting だけを元に戻す。
            if (e.State == DriveState.Reconnecting)
            {
                SetState(e, DriveState.Disconnected, events);
            }
            return false;
        }

        e.LastProbe = now;
        if (result.Outcome == ProbeOutcome.Unreachable)
        {
            e.NextProbeAt = now + DisconnectedPoll();
            SetState(e, DriveState.Disconnected, events);
            return false;
        }
        // Missing は root では接続扱い (共有は応答している。パスが無いのは上位の NotFound)。
        e.NextProbeAt = now + ConnectedPoll();
        SetState(e, DriveState.Connected, events);
        return true;
    }

    // _lock の外で、StateChanged のあとに呼ぶ。
    private void RaiseConfirmed(List<DriveRoot> confirmed)
    {
        var handler = Confirmed;
        if (handler == null)
        {
            return;
        }
        foreach (var root in confirmed)
        {
            handler(root);
        }
    }

    // _lock を握って呼ぶ。
    private static void SetState(Entry e, DriveState state, List<StateEvent> events)
    {
        if (e.State == state)
        {
            return;
        }
        var before = e.State;
        e.State = state;
        var loggedFrom = LoggedFromFor(e.LoggedState, state);
        if (loggedFrom is not null)
        {
            e.LoggedState = state;
        }
        events.Add(new StateEvent(e.Snapshot(), before, loggedFrom));
    }

    /// <summary>
    /// ログに書く変化か (final F2)。再接続中は表示の状態 (切断中の根を調べている間だけ) なので、入るのも出るのも書かない。
    /// 書くのは本当の状態 (未確認・接続・切断) が、最後に書いた本当の状態から変わったときだけ: 接続に入る・接続から出る・未確認から出る。
    /// 書くなら「前」(= 最後に書いた本当の状態) を返し、書かないなら null。戻ったときの行は「切断 → 接続」になる。
    /// </summary>
    internal static DriveState? LoggedFromFor(DriveState lastLogged, DriveState next) =>
        next == DriveState.Reconnecting || next == lastLogged ? null : lastLogged;

    // _lock の外で呼ぶ。ログは購読側を呼んだあとに書く (遅いディスクで一覧の読み直しなどを待たせない)。
    private void Raise(List<StateEvent> events)
    {
        if (events.Count == 0)
        {
            return;
        }
        try
        {
            var handler = StateChanged;
            if (handler != null)
            {
                foreach (var e in events)
                {
                    handler(e.After);
                }
            }
        }
        finally
        {
            // 購読側が投げても、変化の行は失わない
            LogChanges(events);
        }
    }

    /// <summary>
    /// 状態の変化 1 件: 変えたあとの写しと、_lock の中で変える直前に取った前の状態。
    /// <see cref="LoggedFrom"/> は、この変化をログに書くときの「前」(最後に書いた本当の状態。<see cref="LoggedFromFor"/>)。書かない変化は null。
    /// </summary>
    internal readonly record struct StateEvent(DriveRoot After, DriveState Before, DriveState? LoggedFrom);

    // 本当の状態が変わるたびに 1 行 (根のキーだけ。パス・共有名・サーバー名は書かない)。_lock の外で呼ぶ。
    // 「前」は変えた瞬間に _lock の中で決めたもの。スレッドの間で届く順は前後しうるが、書く行はどれも実際にあった変化。
    internal void LogChanges(List<StateEvent> events)
    {
        if (_log is null)
        {
            return;
        }
        foreach (var e in events)
        {
            if (e.LoggedFrom is not { } from || from == e.After.State)
            {
                continue;
            }
            _log.Info(LogModule, $"{PerfKeys.ForPath(e.After.Root)} の状態: {LabelOf(from)} → {LabelOf(e.After.State)}");
        }
    }

    private static string LabelOf(DriveState state) => state switch
    {
        DriveState.Connected => "接続",
        DriveState.Reconnecting => "再接続中",
        DriveState.Disconnected => "切断",
        _ => "未確認",
    };

    private TimeSpan ProbeTimeout() => TimeSpan.FromMilliseconds(Math.Max(1, _settings.ProbeTimeoutMs));

    private TimeSpan DisconnectedPoll() => TimeSpan.FromSeconds(Math.Max(1, _settings.DisconnectedPollSec));

    private TimeSpan ConnectedPoll() => TimeSpan.FromSeconds(Math.Max(1, _settings.ConnectedPollSec));

    private sealed class Entry
    {
        public Entry(string root, bool isNetwork)
        {
            Root = root;
            IsNetwork = isNetwork;
        }

        public string Root { get; }

        public bool IsNetwork { get; }

        public DriveState State { get; set; }

        /// <summary>最後にログへ書いた (書くと決めた) 本当の状態。_lock の中で <see cref="State"/> と一緒に変える (再接続中にはならない)。</summary>
        public DriveState LoggedState { get; set; }

        public DateTimeOffset LastProbe { get; set; }

        public DateTimeOffset NextProbeAt { get; set; }

        /// <summary>割り込み (ネットワーク変化・切断の報告) のたびに増やす。出したプローブの結果が古いかの判定に使う。</summary>
        public long Generation { get; set; }

        public DriveRoot Snapshot() => new(Root, IsNetwork, State, LastProbe);
    }
}
