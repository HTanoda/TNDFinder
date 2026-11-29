using System.Diagnostics;
using System.Windows.Threading;
using TndFinder.Core.Logging;
using TndFinder.Shell;

namespace TndFinder.App.Services;

/// <summary>
/// UI スレッドが止まっていないかの見張り (feedback-3 H09 から、Release でもいつも動かす: 試用の間はフリーズの跡を必ず残す)。
/// <para>
/// 別スレッドが <see cref="DefaultInterval"/> (250 ms) ごとに UI スレッドへ空の処理を <see cref="Dispatcher.InvokeAsync(Action, DispatcherPriority)"/> で投げる
/// (優先度 Input = 利用者の操作と同じ)。往復の時間は「投げた時」から「その空の処理が UI スレッドで走った時」まで (時刻は空の処理の中で控える:
/// 見張りのスレッドが遅れて起きた分・書き出しの待ちを往復に入れない)。往復の途中で PC がスリープ・休止した往復は、Stopwatch の経過と
/// スリープ中は進まない時計 (<see cref="UnbiasedClock"/>) の経過の差 (<see cref="UiStall.SleptDuring"/>) で見分け、進行中の回ごと捨てる
/// (「まだ止まっている」を書く前にも見る。捨てたことは INFO で 1 行)。戻るのを待つ間は <see cref="SampleStep"/> (50 ms) ごとに、
/// UI スレッドが今いる処理の印 (<see cref="UiScope.Current"/>) と、走っている Dispatcher の処理 (<see cref="DispatcherActivity.Current"/>) を読んで数える
/// (読むのは控えた参照だけ。UI の物 (DependencyObject) には触れない)。
/// </para>
/// <para>
/// 「止まっている回」は <see cref="StallTracker"/> (Core。決まりは単体テストで固定) が組み立てる: 200 ms 以上 (設定オン / Debug なら 51 ms 以上) の往復で
/// 回を始め・続け、速い往復が 2 回続いたら終わる。終わった回は <see cref="UiStall.Targets"/> の判定で、アプリのログ (WARN。最長か合計が 1000 ms 以上、
/// 設定オンなら 50 ms 超) と計測ログ (<c>--perf</c>、op <c>ui.stall</c>、最長が 200 ms 以上) に 1 行。行の印と処理は、回の間にいちばん長く見えていたもの
/// (いちばん多く読んだもの)。行の中身は <see cref="UiStall.AppMessage"/> / <see cref="UiStall.PerfKey"/>。
/// </para>
/// <para>
/// 戻らないとき: 回の始まりから 2・10・30・60 秒、その後は 60 秒ごと (回ごとに上限 10 行) に、戻るのを待たずに「まだ止まっている」の行を書く
/// (固まったまま終了させられても跡が残るように)。アプリのログは行ごとにファイルへ書き足す (<see cref="AppLog"/> は 1 行ごとに開いて閉じる)。
/// 計測ログはこの行だけ、書いたあと <see cref="PerfLog.Flush"/> で書き出しを最大 500 ms 待つ (待つのは見張りのスレッド)。
/// </para>
/// <para>
/// 想定外の例外 (メモリ不足での割り当ての失敗など) は、見張りのスレッドの全体で受け、もう整形も書き出しもせずに見張りを止める
/// (止めたことは固定の文の 1 行と、例外の DEBUG の 1 行。どちらも try の中)。バックグラウンドのスレッドの例外でアプリを落とさないため。
/// </para>
/// <para>
/// 寿命: <see cref="Start"/> から <see cref="Stop"/> まで。終了時の保存 (UI スレッドがワーカーを最大 3 秒待つ) の前に止める
/// (意図して止めている時間を「止まっていた」と書かないため)。止める合図が立ったあとは、途中の回も含めて何も書かない (書く直前に合図を見る)。
/// </para>
/// </summary>
public sealed class UiThreadWatchdog : IDisposable
{
    public const string Module = "UiThread";

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>戻るのを待つ間に印を読む間隔。</summary>
    public static readonly TimeSpan SampleStep = TimeSpan.FromMilliseconds(50);

    private static readonly TimeSpan StillFlushWait = TimeSpan.FromMilliseconds(500);

    private readonly Dispatcher _dispatcher;
    private readonly AppLog _log;
    private readonly PerfLog? _perf;
    private readonly DispatcherActivity? _activity;
    private readonly bool _verbose;
    private readonly TimeSpan _interval;
    private readonly ManualResetEventSlim _stop = new(false);
    private Thread? _thread;
    private int _warnings;

    /// <param name="perf">op <c>ui.stall</c> の書き先 (<c>--perf</c> でなければ null か Enabled=false)。</param>
    /// <param name="activity">走っている Dispatcher の処理の印 (無ければ処理は <c>-</c>)。</param>
    /// <param name="verbose">設定 <c>Diagnostics.UiWatchdog</c>: アプリのログに 50 ms 超の停止も書く。</param>
    public UiThreadWatchdog(Dispatcher dispatcher, AppLog log, PerfLog? perf, DispatcherActivity? activity, bool verbose, TimeSpan? interval = null)
    {
        _dispatcher = dispatcher;
        _log = log;
        _perf = perf is { Enabled: true } ? perf : null;
        _activity = activity;
        _verbose = verbose;
        _interval = interval ?? DefaultInterval;
    }

    /// <summary>
    /// アプリのログに短い停止 (50 ms 超) も書くか: Debug ビルドでは常に、Release では設定 <c>Diagnostics.UiWatchdog</c> が true のとき。
    /// 見張りそのものは設定にかかわらずいつも動く (最長か合計が 1 秒以上の回はいつも書く)。
    /// </summary>
    public static bool IsVerbose(TndFinder.Core.Settings.AppSettings settings)
    {
#if DEBUG
        return true;
#else
        return settings.Diagnostics?.UiWatchdog == true;
#endif
    }

    /// <summary>書いた WARN の行数 (確認用)。</summary>
    public int Warnings => Volatile.Read(ref _warnings);

    public bool IsRunning => _thread is { IsAlive: true };

    public void Start()
    {
        if (_thread is not null)
        {
            throw new InvalidOperationException("The watchdog is already started.");
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "UiThreadWatchdog" };
        _thread.Start();
    }

    /// <summary>止める (どのスレッドから呼んでもよい。UI スレッドが止まっていても待たずに抜ける: 見張りは UI スレッドを要らない)。</summary>
    public void Stop()
    {
        _stop.Set();
        var t = _thread;
        if (t is not null && !ReferenceEquals(Thread.CurrentThread, t))
        {
            t.Join(TimeSpan.FromSeconds(1));
        }
    }

    public void Dispose()
    {
        Stop();
    }

    // ---- 見張りのスレッドだけが触る ----

    // UI スレッドで空の処理が走った印 (時刻と GC の合計を 1 つの物で。null = まだ走っていない)
    private readonly ProbeSlot _slot = new();

    // 進むだけの時計の起点 (時刻はここからの差で ms にする。値に 1000 を掛けてから割らない: K5)
    private long _origin;

    /// <summary>行に書く印と処理の数 (長かった順)。</summary>
    private const int RankedCount = 4;

    private void Run()
    {
        try
        {
            RunCore();
        }
        catch (Exception ex)
        {
            // もう整形も書き出しもしない。止めたことだけを固定の文で残す (止める合図のあとは書かない。それも失敗したら黙って終わる)
            try
            {
                if (!_stop.IsSet)
                {
                    _log.Warn(Module, "見張りを止めました (" + ex.GetType().Name + ")");
                }
                if (!_stop.IsSet)
                {
                    _log.Debug(Module, ex);
                }
            }
            catch (Exception)
            {
                // 記録できなくてもアプリは落とさない
            }
        }
    }

    private long MsOf(long ticks) => UiStall.ElapsedMs(_origin, ticks, Stopwatch.Frequency);

    private long NowMs() => MsOf(Stopwatch.GetTimestamp());

    private static GcTotals Gc() => new(GC.GetTotalPauseDuration().TotalMilliseconds, GC.CollectionCount(2));

    private void RunCore()
    {
        _origin = Stopwatch.GetTimestamp();
        var tracker = new StallTracker(_verbose, _perf is not null);
        // 回の間に数えた印と処理の鍵 (回が始まったら、遅い往復の分を足していく。処理は実体ではなく鍵で数える: K1)
        var episodeScopes = new SampleTally<string>();
        var episodeOps = new SampleTally<DispatcherActivity.OpKey>();
        var probeScopes = new SampleTally<string>();
        var probeOps = new SampleTally<DispatcherActivity.OpKey>();
        // UI スレッドで走った時刻と GC の合計を、空の処理の中で 1 つの物として控える (K2・K3)
        Action probe = () => _slot.Mark(Stopwatch.GetTimestamp(), Gc());
        // 往復の途中でスリープしたと分かった: その往復と進行中の回を捨てる (行は書かない。INFO を 1 行: K6)
        void DropForSleep()
        {
            tracker.Discard();
            episodeScopes.Clear();
            episodeOps.Clear();
            probeScopes.Clear();
            probeOps.Clear();
            if (!_stop.IsSet)
            {
                _log.Info(Module, "スリープからの復帰のため、計測を 1 回捨てました");
            }
        }
        while (!_stop.IsSet)
        {
            var gcAtPost = Gc();
            _slot.Reset();
            // 往復の始まりは投げる直前に取る (K2)。スリープ中は進まない時計も同じ所で取る (K6)
            var unbiasedAtPost = UnbiasedClock.Now100ns();
            var posted = NowMs();
            DispatcherOperation op;
            try
            {
                op = _dispatcher.InvokeAsync(probe, DispatcherPriority.Input);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
            {
                return; // Dispatcher が終わった
            }

            probeScopes.Clear();
            probeOps.Clear();
            while (!WaitDone(op))
            {
                if (_stop.IsSet || _dispatcher.HasShutdownStarted)
                {
                    return;
                }
                // 寝かされていた間に UI が往復を済ませていたら、「まだ止まっている」とは書かない (ふつうの往復として下で扱う: K2)
                if (_slot.Read() is not null)
                {
                    break;
                }
                // 「まだ止まっている」を書く前に、往復の途中でスリープしていないかを見る (Stopwatch はスリープ中も進む: K6)。
                // スリープしていたら、ここまでの往復と進行中の回を捨て、待ちは今から測り直す (復帰のあとも本当に止まっていれば、そこから回が始まる)
                var waitNow = NowMs();
                if (UiStall.SleptDuring(waitNow - posted, UiStall.UnbiasedElapsedMs(unbiasedAtPost, UnbiasedClock.Now100ns())))
                {
                    DropForSleep();
                    gcAtPost = Gc();
                    unbiasedAtPost = UnbiasedClock.Now100ns();
                    posted = NowMs();
                    continue;
                }
                probeScopes.Add(UiScope.Current ?? "-");
                probeOps.Add(DispatcherActivity.KeyOf(_activity?.Current));
                if (tracker.OnWaiting(posted, waitNow, gcAtPost, Gc()) is { } still && _slot.Read() is null)
                {
                    // 回の数え (回が終わるたびに空にしてある) に、戻っていないこの往復の分を足して書く
                    var scopes = new SampleTally<string>();
                    scopes.AddAll(episodeScopes);
                    scopes.AddAll(probeScopes);
                    var ops = new SampleTally<DispatcherActivity.OpKey>();
                    ops.AddAll(episodeOps);
                    ops.AddAll(probeOps);
                    Write(still, scopes, ops);
                }
            }
            if (op.Status == DispatcherOperationStatus.Aborted)
            {
                return;
            }
            if (!op.Task.IsCompleted)
            {
                // 印は入ったが処理の完了の知らせがまだ: 少し待つ (空の処理なので、すぐ終わる)
                op.Task.Wait(SampleStep);
            }
            // 完了したのに印が無い (取り消された等) 往復は数えない (K2)。途中でスリープ・休止した往復は、進行中の回ごと捨てる
            // (Stopwatch の経過とスリープ中は進まない時計の経過の差が 2 秒以上。壁の時計とは比べない: 時計の合わせ直しで本物の停止を捨てないため。K6)
            var stamp = _slot.Read();
            if (UiStall.SleptDuring(NowMs() - posted, UiStall.UnbiasedElapsedMs(unbiasedAtPost, UnbiasedClock.Now100ns())))
            {
                DropForSleep();
            }
            else if (stamp is not null)
            {
                var outcome = tracker.OnProbe(posted, MsOf(stamp.Ticks), gcAtPost, stamp.Gc);
                if (outcome.Slow)
                {
                    // 遅い往復の間に読んだ分だけを回に数える (速い往復の間の値は数えない)
                    episodeScopes.AddAll(probeScopes);
                    episodeOps.AddAll(probeOps);
                }
                else if (outcome.Ended is { } ended)
                {
                    Write(ended, episodeScopes, episodeOps);
                    episodeScopes.Clear();
                    episodeOps.Clear();
                }
            }

            var rest = _interval - TimeSpan.FromMilliseconds(Math.Max(0, NowMs() - posted));
            if (rest > TimeSpan.Zero && _stop.Wait(rest))
            {
                break;
            }
        }
    }

    private void Write(StallReport report, SampleTally<string> scopes, SampleTally<DispatcherActivity.OpKey> ops)
    {
        // 止める合図のあとは書かない (終了時の保存で UI スレッドを意図して止めている間を「止まっていた」と書かない)。
        // 合図は、メモリの採取の前・整形の前・ログへ渡す直前に見る (K4)
        if (report.Targets == StallTargets.None || _stop.IsSet)
        {
            return;
        }
        var memory = MemorySample.Take(SystemMemory.LoadPercent());
        if (_stop.IsSet)
        {
            return;
        }
        // 名前の文字列はここ (行を書くとき) で作る。長かった順に上位 4 つまで。上位は先に見えた 16 種類の中の順で、
        // それを超えて「ほか」にまとめた読み (50 ms ごとの 1 回) の数は末尾の >...(+N) に出す (K7)
        var scope = UiStall.Ranked(scopes.TopKeys(RankedCount), scopes.HasMoreThan(RankedCount), scopes.OtherCount);
        var op = UiStall.Ranked(ops.TopKeys(RankedCount).Select(DispatcherActivity.Describe).ToList(), ops.HasMoreThan(RankedCount), ops.OtherCount);
        var info = new StallInfo(report, scope, op, memory);
        var appLine = (report.Targets & StallTargets.AppLog) != 0 ? UiStall.AppMessage(info) : null;
        var perfKey = (report.Targets & StallTargets.PerfLog) != 0 ? UiStall.PerfKey(info) : null;
        if (_stop.IsSet)
        {
            return;
        }
        if (appLine is not null)
        {
            Interlocked.Increment(ref _warnings);
            _log.Warn(Module, appLine);
        }
        if (perfKey is not null && _perf is { } perf && !_stop.IsSet)
        {
            perf.Record(PerfOps.UiStall, UiStall.PerfKey(info), UiStall.PerfMs(info));
            if (report.Still)
            {
                perf.Flush(StillFlushWait);
            }
        }
    }

    /// <summary>処理が戻ったか、待つ上限 (<see cref="SampleStep"/>) まで待つ。</summary>
    private static bool WaitDone(DispatcherOperation op)
    {
        try
        {
            return op.Task.Wait(SampleStep) || op.Status is DispatcherOperationStatus.Completed or DispatcherOperationStatus.Aborted;
        }
        catch (AggregateException)
        {
            return true; // 取り消された (Dispatcher の終了)
        }
    }
}
