using TndFinder.Core.Network;
using TndFinder.Core.Settings;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Network;

public class DriveHealthMonitorTests
{
    private const string K = @"K:\";
    private const string Unc = @"\\192.0.2.10\share";

    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 9, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeProbe _probe;
    private readonly List<(string Root, DriveState State)> _events = new();
    private readonly object _eventsLock = new();

    public DriveHealthMonitorTests()
    {
        _probe = new FakeProbe(_clock);
    }

    private static bool IsNetwork(string root) =>
        root.StartsWith(@"\\", StringComparison.Ordinal) || string.Equals(root, K, StringComparison.OrdinalIgnoreCase);

    private DriveHealthMonitor Create(NetworkSettings? s = null)
    {
        var m = new DriveHealthMonitor(_probe, _clock, IsNetwork, s ?? new NetworkSettings());
        m.StateChanged += r =>
        {
            lock (_eventsLock)
            {
                _events.Add((r.Root, r.State));
            }
        };
        return m;
    }

    private List<DriveState> EventStates(string root)
    {
        lock (_eventsLock)
        {
            return _events.Where(e => string.Equals(e.Root, root, StringComparison.OrdinalIgnoreCase)).Select(e => e.State).ToList();
        }
    }

    private int EventCount(string root, DriveState state) => EventStates(root).Count(s => s == state);

    [Fact]
    public async Task Track_LocalRoot_ConnectedWithoutProbe()
    {
        using var m = Create();
        m.Track(@"C:\Users\someone");
        Assert.Equal(DriveState.Connected, m.StateOf(@"C:\"));

        await m.TickAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));
        await m.TickAsync(CancellationToken.None);

        Assert.Empty(_probe.Calls);
        Assert.Equal(DriveState.Connected, m.StateOf(@"C:\"));
        var root = Assert.Single(m.Roots);
        Assert.False(root.IsNetwork);
    }

    [Fact]
    public async Task Tick_NetworkRoot_Reachable_Connected()
    {
        using var m = Create();
        m.Track(@"K:\02_文書\a.xlsx");
        Assert.Equal(DriveState.Unknown, m.StateOf(K));

        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Connected, m.StateOf(K));
        var call = Assert.Single(_probe.Calls);
        Assert.Equal(K, call.Path);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), call.Timeout);
        Assert.Equal(1, EventCount(K, DriveState.Connected));
        var root = Assert.Single(m.Roots);
        Assert.True(root.IsNetwork);
        Assert.Equal(_clock.UtcNow, root.LastProbe);
    }

    [Fact]
    public async Task Tick_Unreachable_Disconnected_RaisesEvent()
    {
        using var m = Create();
        _probe.Enqueue(K, ProbeOutcome.Unreachable);
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
        Assert.Equal(new[] { DriveState.Disconnected }, EventStates(K));
    }

    [Fact]
    public async Task Tick_Disconnected_PollsEvery10s_NotBefore()
    {
        using var m = Create();
        _probe.Default = ProbeOutcome.Unreachable;
        var start = _clock.UtcNow;
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));

        _clock.Advance(TimeSpan.FromSeconds(9));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(start + TimeSpan.FromSeconds(10), _probe.Calls[1].At);
        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
    }

    [Fact]
    public async Task Tick_Connected_PollsEvery60s()
    {
        using var m = Create();
        var start = _clock.UtcNow;
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));

        _clock.Advance(TimeSpan.FromSeconds(59));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));

        _clock.Advance(TimeSpan.FromSeconds(1));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(start + TimeSpan.FromSeconds(60), _probe.Calls[1].At);
        // 接続のまま変わらないので、2 回目のプローブでイベントは増えない。
        Assert.Equal(1, EventCount(K, DriveState.Connected));
    }

    [Fact]
    public async Task Tick_UsesConfiguredIntervals()
    {
        using var m = Create(new NetworkSettings { ProbeTimeoutMs = 500, DisconnectedPollSec = 3, ConnectedPollSec = 7 });
        _probe.Enqueue(K, ProbeOutcome.Reachable, ProbeOutcome.Unreachable);
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(500), _probe.Calls[0].Timeout);
        _clock.Advance(TimeSpan.FromSeconds(6));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));
        _clock.Advance(TimeSpan.FromSeconds(1));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(DriveState.Disconnected, m.StateOf(K));

        _clock.Advance(TimeSpan.FromSeconds(2));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
        _clock.Advance(TimeSpan.FromSeconds(1));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(3, _probe.CallsFor(K));
    }

    [Fact]
    public async Task Tick_ReadsSettingsLive_AndReconfigureSwapsTheObject()
    {
        // 設定画面は同じ NetworkSettings の値を書き換える (次のプローブから効く)。
        // 持ち運びの読み込みは節ごと差し替えるので、Reconfigure で新しい節を渡す。
        var s = new NetworkSettings { ProbeTimeoutMs = 500, ConnectedPollSec = 60 };
        using var m = Create(s);
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(500), _probe.Calls[0].Timeout);

        s.ProbeTimeoutMs = 800;
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(TimeSpan.FromMilliseconds(800), _probe.Calls[1].Timeout);

        m.Reconfigure(new NetworkSettings { ProbeTimeoutMs = 1500, ConnectedPollSec = 5 });
        s.ProbeTimeoutMs = 9999; // 古い節はもう読まない
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(3, _probe.CallsFor(K));
        Assert.Equal(TimeSpan.FromMilliseconds(1500), _probe.Calls[2].Timeout);

        _clock.Advance(TimeSpan.FromSeconds(5));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(4, _probe.CallsFor(K));
    }

    [Fact]
    public async Task OnNetworkChanged_ForcesImmediateProbe()
    {
        using var m = Create();
        m.Track(@"K:\x");
        m.Track(Unc + @"\y");
        m.Track(@"C:\z");
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));
        Assert.Equal(1, _probe.CallsFor(Unc));

        _clock.Advance(TimeSpan.FromSeconds(5));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));

        m.OnNetworkChanged();
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(2, _probe.CallsFor(Unc));
        Assert.Equal(0, _probe.CallsFor(@"C:\"));
    }

    [Fact]
    public async Task ReportFailure_DisconnectCode_ImmediatelyDisconnected()
    {
        using var m = Create();
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(DriveState.Connected, m.StateOf(K));

        _clock.Advance(TimeSpan.FromSeconds(30));
        m.ReportFailure(@"K:\x\y\b.txt", 64);

        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
        Assert.Equal(1, EventCount(K, DriveState.Disconnected));

        // 期限は「今 + 10 秒」(接続中の 60 秒周期ではない)。
        _probe.Default = ProbeOutcome.Unreachable;
        _clock.Advance(TimeSpan.FromSeconds(9));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));
        _clock.Advance(TimeSpan.FromSeconds(1));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));

        // ここまでの再確認で Reconnecting -> Disconnected を 1 往復している。
        Assert.Equal(new[] { DriveState.Connected, DriveState.Disconnected, DriveState.Reconnecting, DriveState.Disconnected }, EventStates(K));

        // 切断中の 2 回目の報告は状態が変わらないのでイベントを増やさない。
        var before = EventStates(K).Count;
        m.ReportFailure(@"K:\x", 53);
        Assert.Equal(before, EventStates(K).Count);
    }

    [Fact]
    public async Task ReportFailure_NotFoundCode_NoChange()
    {
        using var m = Create();
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        var before = EventStates(K).Count;

        m.ReportFailure(@"K:\x\missing", 3);
        m.ReportFailure(@"K:\x\missing", 2);
        m.ReportFailure(@"K:\x\secret", 5);
        m.ReportFailure(@"K:\x\secret", 1326);

        Assert.Equal(DriveState.Connected, m.StateOf(K));
        Assert.Equal(before, EventStates(K).Count);
    }

    [Fact]
    public void ReportFailure_UntrackedOrLocalRoot_Ignored()
    {
        using var m = Create();
        m.Track(@"C:\x");
        m.ReportFailure(@"C:\x\y", 64);
        m.ReportFailure(@"K:\x", 64);
        m.ReportFailure("shell:Downloads", 64);

        Assert.Equal(DriveState.Connected, m.StateOf(@"C:\"));
        Assert.Equal(DriveState.Unknown, m.StateOf(K));
        Assert.Single(m.Roots);
        Assert.Empty(_events);
    }

    [Fact]
    public async Task Reconnect_RaisesConnectedEvent_Once()
    {
        using var m = Create();
        _probe.Enqueue(K, ProbeOutcome.Reachable, ProbeOutcome.Unreachable, ProbeOutcome.Unreachable, ProbeOutcome.Reachable, ProbeOutcome.Reachable);
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);          // Unknown -> Connected
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);          // Connected -> Disconnected
        _clock.Advance(TimeSpan.FromSeconds(10));
        await m.TickAsync(CancellationToken.None);          // Disconnected -> Reconnecting -> Disconnected
        _clock.Advance(TimeSpan.FromSeconds(10));
        await m.TickAsync(CancellationToken.None);          // Disconnected -> Reconnecting -> Connected
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);          // Connected のまま

        Assert.Equal(DriveState.Connected, m.StateOf(K));
        Assert.Equal(5, _probe.CallsFor(K));
        Assert.Equal(2, EventCount(K, DriveState.Connected)); // 初回 + 再接続の 1 回
        Assert.Equal(
            new[]
            {
                DriveState.Connected,
                DriveState.Disconnected,
                DriveState.Reconnecting, DriveState.Disconnected,
                DriveState.Reconnecting, DriveState.Connected,
            },
            EventStates(K));
    }

    [Fact]
    public async Task Tick_ConnectedToUnreachable_SkipsReconnecting()
    {
        using var m = Create();
        _probe.Enqueue(K, ProbeOutcome.Reachable, ProbeOutcome.Unreachable);
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(new[] { DriveState.Connected, DriveState.Disconnected }, EventStates(K));
    }

    [Fact]
    public async Task Tick_Missing_RootIsConnected()
    {
        using var m = Create();
        _probe.Enqueue(K, ProbeOutcome.Missing);
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Connected, m.StateOf(K));
        // 接続中の周期 (60 秒) で次を聞く。
        _clock.Advance(TimeSpan.FromSeconds(59));
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(1, _probe.CallsFor(K));
    }

    [Fact]
    public async Task Tick_ProbeThrows_TreatedAsUnreachable()
    {
        using var m = Create();
        _probe.Throw = new IOException("boom");
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
    }

    [Fact]
    public async Task Tick_HungProbe_TreatedAsUnreachable_DoesNotBlock()
    {
        // 応答しないプローブ (Gate を完了させない)。監視役自身の打ち切り (タイムアウトの 2 倍) で抜ける。
        // ここだけは実時間の打ち切りに頼る (数ミリ秒)。
        using var m = Create(new NetworkSettings { ProbeTimeoutMs = 5 });
        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        m.Track(@"K:\x");

        var tick = m.TickAsync(CancellationToken.None);
        var finished = await Task.WhenAny(tick, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(tick, finished);
        await tick;
        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
    }

    [Fact]
    public async Task Tick_WhileRoundInProgress_ReturnsImmediately()
    {
        using var m = Create();
        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        m.Track(@"K:\x");

        var first = m.TickAsync(CancellationToken.None);
        var second = m.TickAsync(CancellationToken.None);

        Assert.True(second.IsCompleted);
        Assert.False(first.IsCompleted);
        Assert.Equal(1, _probe.CallsFor(K));

        _probe.Gate.SetResult();
        await first;
        Assert.Equal(DriveState.Connected, m.StateOf(K));

        // 前の回が終われば、次の回は普通に走る。
        _probe.Gate = null;
        m.OnNetworkChanged();
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
    }

    [Fact]
    public async Task Tick_DueRoots_ProbedConcurrently()
    {
        using var m = Create();
        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        m.Track(@"K:\x");
        m.Track(Unc + @"\y");

        var tick = m.TickAsync(CancellationToken.None);

        // どちらも Gate で止まっているのに、2 本とも呼ばれている (1 本ずつ順番に待っていない)。
        Assert.Equal(1, _probe.CallsFor(K));
        Assert.Equal(1, _probe.CallsFor(Unc));
        _probe.Gate.SetResult();
        await tick;
        Assert.Equal(DriveState.Connected, m.StateOf(K));
        Assert.Equal(DriveState.Connected, m.StateOf(Unc));
    }

    [Fact]
    public async Task Tick_DisconnectedRoot_ReconnectingWhileProbing()
    {
        using var m = Create();
        _probe.Enqueue(K, ProbeOutcome.Unreachable, ProbeOutcome.Reachable);
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(DriveState.Disconnected, m.StateOf(K));

        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _clock.Advance(TimeSpan.FromSeconds(10));
        var tick = m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Reconnecting, m.StateOf(K));
        _probe.Gate.SetResult();
        await tick;
        Assert.Equal(DriveState.Connected, m.StateOf(K));
    }

    [Fact]
    public async Task OnNetworkChanged_DuringProbe_InFlightResultDoesNotPostponeNextProbe()
    {
        using var m = Create();
        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        m.Track(@"K:\x");

        var tick = m.TickAsync(CancellationToken.None);
        m.OnNetworkChanged();               // 変化はプローブを出したあとに起きた
        _probe.Gate.SetResult();
        await tick;

        _probe.Gate = null;
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(2, _probe.CallsFor(K));
    }

    [Fact]
    public async Task ReportFailure_DuringProbe_InFlightReachableDoesNotOverride()
    {
        using var m = Create();
        _probe.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        m.Track(@"K:\x");

        var tick = m.TickAsync(CancellationToken.None);
        m.ReportFailure(@"K:\x\a", 64);     // 出したあとで見えた切断のほうが新しい
        _probe.Gate.SetResult();
        await tick;

        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
        Assert.Equal(0, EventCount(K, DriveState.Connected));
    }

    [Fact]
    public void Track_RootsAreCaseInsensitive_AndInvalidIgnored()
    {
        using var m = Create();
        m.Track(@"k:\a");
        m.Track(@"K:\b");
        m.Track(@"\\192.0.2.10\SHARE\x");
        m.Track(Unc + @"\y");
        m.Track("shell:Downloads");
        m.Track("");
        m.Track("relative\\path");

        Assert.Equal(2, m.Roots.Count);
        Assert.Equal(DriveState.Unknown, m.StateOf(@"k:\"));
        Assert.Equal(DriveState.Unknown, m.StateOf(@"\\192.0.2.10\Share"));
    }

    [Fact]
    public async Task StateOf_AcceptsPathUnderRoot()
    {
        using var m = Create();
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Connected, m.StateOf(@"K:\x\y"));
        Assert.Equal(DriveState.Unknown, m.StateOf(@"Z:\"));
        Assert.Equal(DriveState.Unknown, m.StateOf("shell:Downloads"));
    }

    [Fact]
    public async Task Roots_AreSnapshots()
    {
        using var m = Create();
        m.Track(@"K:\x");
        var before = m.Roots;
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Unknown, before[0].State);
        Assert.Equal(DriveState.Connected, m.Roots[0].State);
    }

    [Fact]
    public async Task Dispose_StopsFurtherProbes()
    {
        var m = Create();
        m.Track(@"K:\x");
        m.Dispose();
        await m.TickAsync(CancellationToken.None);

        Assert.Empty(_probe.Calls);
    }

    // ---- Task 5 fix 1: 「接続を確かめた」知らせ (Connected → Connected も) と、今すぐ確かめる依頼 ----

    private static List<string> ConfirmedRoots(DriveHealthMonitor m)
    {
        var list = new List<string>();
        m.Confirmed += r =>
        {
            lock (list)
            {
                list.Add(r.Root);
            }
        };
        return list;
    }

    [Fact]
    public async Task Confirmed_RaisedOnEveryConnectedProbe_IncludingConnectedToConnected()
    {
        using var m = Create();
        var confirmed = ConfirmedRoots(m);
        m.Track(@"K:\x");

        await m.TickAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(60));
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(new[] { K, K }, confirmed);
        // 状態の変化の知らせは最初の 1 回だけ
        Assert.Equal(1, EventCount(K, DriveState.Connected));
    }

    [Fact]
    public async Task Confirmed_RaisedForMissing_NotForUnreachable()
    {
        using var m = Create();
        var confirmed = ConfirmedRoots(m);
        m.Track(@"K:\x");
        _probe.Enqueue(K, ProbeOutcome.Unreachable, ProbeOutcome.Missing);

        await m.TickAsync(CancellationToken.None);
        Assert.Empty(confirmed);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(new[] { K }, confirmed);
        Assert.Equal(DriveState.Connected, m.StateOf(K));
    }

    [Fact]
    public async Task RequestProbe_ConnectedRoot_ProbesOnNextTick_StateKeptUntilTheResult()
    {
        using var m = Create();
        var confirmed = ConfirmedRoots(m);
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);

        m.RequestProbe(@"K:\x\y");

        // 依頼しただけでは状態を変えない (切断の帯を出さない)
        Assert.Equal(DriveState.Connected, m.StateOf(K));
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(2, _probe.CallsFor(K));
        Assert.Equal(DriveState.Connected, m.StateOf(K));
        Assert.Equal(0, EventCount(K, DriveState.Disconnected));
        Assert.Equal(2, confirmed.Count);
    }

    [Fact]
    public async Task RequestProbe_UnreachableResult_Disconnects()
    {
        using var m = Create();
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        _probe.Enqueue(K, ProbeOutcome.Unreachable);

        m.RequestProbe(K);
        await m.TickAsync(CancellationToken.None);

        Assert.Equal(DriveState.Disconnected, m.StateOf(K));
        Assert.Equal(1, EventCount(K, DriveState.Disconnected));
    }

    [Fact]
    public async Task RequestProbe_DisconnectedRoot_KeepsTheDisconnectedPoll()
    {
        using var m = Create();
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        m.ReportFailure(K, 53);

        m.RequestProbe(K);
        await m.TickAsync(CancellationToken.None);

        // 切断中の根は 10 秒おきの確認のまま (依頼で前倒ししない)
        Assert.Equal(1, _probe.CallsFor(K));
    }

    [Fact]
    public async Task RequestProbe_UntrackedOrLocalRoot_Ignored()
    {
        using var m = Create();
        m.Track(@"C:\work");
        m.RequestProbe(@"C:\work");
        m.RequestProbe(@"M:\never");
        await m.TickAsync(CancellationToken.None);

        Assert.Empty(_probe.Calls);
    }

    [Fact]
    public async Task RequestProbe_DuringProbe_InFlightResultIsDiscarded_AndProbedAgain()
    {
        using var m = Create();
        var confirmed = ConfirmedRoots(m);
        m.Track(@"K:\x");
        await m.TickAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(60));
        var gate = new TaskCompletionSource();
        _probe.Gate = gate;
        var running = m.TickAsync(CancellationToken.None);

        m.RequestProbe(K);
        _probe.Gate = null;
        gate.SetResult();
        await running;

        // 出したあとに依頼が来た結果は古い: 確かめたとは言わない。次の回でもう一度調べる
        Assert.Single(confirmed);
        await m.TickAsync(CancellationToken.None);
        Assert.Equal(3, _probe.CallsFor(K));
        Assert.Equal(2, confirmed.Count);
    }

    // ---- Task 12: 状態の変化のログ (drive: <根のキー> の状態: <前> → <後>) ----

    private DriveHealthMonitor CreateLogged(string logDir) =>
        new(_probe, _clock, IsNetwork, new NetworkSettings(), new TndFinder.Core.Logging.AppLog(logDir, _clock));

    private static List<string> DriveLines(string logDir)
    {
        if (!Directory.Exists(logDir))
        {
            return new List<string>();
        }
        return Directory.GetFiles(logDir, "app-*.log")
            .SelectMany(File.ReadAllLines)
            .Where(l => l.Contains("drive:", StringComparison.Ordinal))
            .ToList();
    }

    [Fact]
    public async Task StateChanges_AreLoggedOncePerChange_WithKeyOnly()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "tndfinder-drivelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var m = CreateLogged(logDir);
            m.Track(@"K:\02_文書\a.xlsx");
            m.Track(Unc + @"\y");
            Assert.Empty(DriveLines(logDir)); // 登録しただけでは出さない

            await m.TickAsync(CancellationToken.None);
            var afterFirst = DriveLines(logDir);
            Assert.Equal(2, afterFirst.Count);
            Assert.Contains(afterFirst, l => l.EndsWith("[INFO] drive: K: の状態: 未確認 → 接続", StringComparison.Ordinal));
            Assert.Contains(afterFirst, l => l.EndsWith("[INFO] drive: unc の状態: 未確認 → 接続", StringComparison.Ordinal));

            // 接続のまま確かめ直しても出さない
            _clock.Advance(TimeSpan.FromSeconds(60));
            await m.TickAsync(CancellationToken.None);
            Assert.Equal(2, DriveLines(logDir).Count);

            m.ReportFailure(@"K:\02_文書\a.xlsx", 64);
            var all = DriveLines(logDir);
            Assert.Equal(3, all.Count);
            Assert.EndsWith("[INFO] drive: K: の状態: 接続 → 切断", all[2], StringComparison.Ordinal);

            // 切断のままの報告は出さない
            m.ReportFailure(@"K:\x", 53);
            Assert.Equal(3, DriveLines(logDir).Count);

            // パスも共有のアドレスも入らない
            foreach (var line in all)
            {
                var message = line[(line.IndexOf("drive:", StringComparison.Ordinal))..];
                Assert.DoesNotContain('\\', message);
                Assert.DoesNotContain("192.0.2", message, StringComparison.Ordinal);
                Assert.DoesNotContain("share", message, StringComparison.Ordinal);
                Assert.DoesNotContain("文書", message, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }

    [Fact]
    public void EventsReachingTheLogOutOfOrder_StillLogOnlyTransitionsThatHappened()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "tndfinder-drivelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var m = CreateLogged(logDir);
            // 実際の順: 接続 → 切断 (ReportFailure、行あり)、切断 → 再接続中 (Tick、表示だけ: 行なし)、再接続中 → 接続 (行「切断 → 接続」)。
            // ログへは逆の順に届く。どの行も、ロックの中で決めた「最後に書いた本当の状態」から書くので、実際にあった変化だけになる
            var connected = new DriveRoot(K, true, DriveState.Connected, default);
            var disconnected = new DriveRoot(K, true, DriveState.Disconnected, default);
            var reconnecting = new DriveRoot(K, true, DriveState.Reconnecting, default);
            m.LogChanges(new List<DriveHealthMonitor.StateEvent> { new(connected, DriveState.Reconnecting, DriveState.Disconnected) });
            m.LogChanges(new List<DriveHealthMonitor.StateEvent> { new(reconnecting, DriveState.Disconnected, null) });
            m.LogChanges(new List<DriveHealthMonitor.StateEvent> { new(disconnected, DriveState.Connected, DriveState.Connected) });
            m.LogChanges(new List<DriveHealthMonitor.StateEvent> { new(disconnected, DriveState.Disconnected, DriveState.Disconnected) }); // 変化なし: 書かない

            var suffixes = DriveLines(logDir).Select(l => l[(l.IndexOf("drive:", StringComparison.Ordinal))..]).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Assert.Equal(
                new[] { "drive: K: の状態: 切断 → 接続", "drive: K: の状態: 接続 → 切断" }.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                suffixes);
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ReconnectingAndBack_AreLoggedWithTheJapaneseLabels()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "tndfinder-drivelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var m = CreateLogged(logDir);
            _probe.Enqueue(K, ProbeOutcome.Unreachable, ProbeOutcome.Reachable);
            m.Track(@"K:\x");

            await m.TickAsync(CancellationToken.None);          // 未確認 → 切断
            _clock.Advance(TimeSpan.FromSeconds(10));
            await m.TickAsync(CancellationToken.None);          // 切断 → 再接続中 (表示だけ) → 接続

            var suffixes = DriveLines(logDir).Select(l => l[(l.IndexOf("drive:", StringComparison.Ordinal))..]).ToArray();
            Assert.Equal(
                new[]
                {
                    "drive: K: の状態: 未確認 → 切断",
                    "drive: K: の状態: 切断 → 接続",
                },
                suffixes);
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }

    /// <summary>
    /// 長い切断 (final F2): 切断のままの根を 10 秒ごとに調べ直すたびに 切断 → 再接続中 → 切断 を書くと、1 つの根で 1 日に約 17,000 行になる。
    /// 再接続中は表示の状態なので書かない。接続 → 切断 と、戻ったときの 切断 → 接続 の 2 行だけ。
    /// </summary>
    [Fact]
    public async Task LongOutage_WritesTwoLines_NotOnePairPerProbe()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "tndfinder-drivelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var m = CreateLogged(logDir);
            var reconnectingSeen = 0;
            m.StateChanged += r =>
            {
                if (r.State == DriveState.Reconnecting)
                {
                    reconnectingSeen++;
                }
            };
            const int failedProbes = 6;
            _probe.Enqueue(K, Enumerable.Repeat(ProbeOutcome.Reachable, 1)
                .Concat(Enumerable.Repeat(ProbeOutcome.Unreachable, 1 + failedProbes))
                .Append(ProbeOutcome.Reachable)
                .ToArray());
            m.Track(@"K:\02_文書\a.xlsx");
            await m.TickAsync(CancellationToken.None);          // 未確認 → 接続
            var start = DriveLines(logDir).Count;

            _clock.Advance(TimeSpan.FromSeconds(60));
            await m.TickAsync(CancellationToken.None);          // 接続 → 切断
            for (var i = 0; i < failedProbes; i++)
            {
                _clock.Advance(TimeSpan.FromSeconds(10));
                await m.TickAsync(CancellationToken.None);      // 切断 → 再接続中 → 切断 (表示だけ)
            }
            _clock.Advance(TimeSpan.FromSeconds(10));
            await m.TickAsync(CancellationToken.None);          // 切断 → 再接続中 → 接続

            var suffixes = DriveLines(logDir).Skip(start).Select(l => l[(l.IndexOf("drive:", StringComparison.Ordinal))..]).ToArray();
            Assert.Equal(new[] { "drive: K: の状態: 接続 → 切断", "drive: K: の状態: 切断 → 接続" }, suffixes);
            Assert.Equal(DriveState.Connected, m.StateOf(K));
            Assert.Equal(1 + failedProbes, reconnectingSeen); // 画面への知らせ (再接続中) は今までどおり毎回
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }

    /// <summary>購読側が例外を投げても、その変化の行は書く (final F2: try/finally)。</summary>
    [Fact]
    public void ThrowingHandler_DoesNotLoseTheLogLine()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "tndfinder-drivelog-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var m = CreateLogged(logDir);
            m.Track(@"K:\x");
            m.StateChanged += _ => throw new InvalidOperationException("購読側の失敗");

            Assert.Throws<InvalidOperationException>(() => m.ReportFailure(@"K:\x", 64));

            var suffixes = DriveLines(logDir).Select(l => l[(l.IndexOf("drive:", StringComparison.Ordinal))..]).ToArray();
            Assert.Equal(new[] { "drive: K: の状態: 未確認 → 切断" }, suffixes);
        }
        finally
        {
            if (Directory.Exists(logDir))
            {
                Directory.Delete(logDir, recursive: true);
            }
        }
    }
}
