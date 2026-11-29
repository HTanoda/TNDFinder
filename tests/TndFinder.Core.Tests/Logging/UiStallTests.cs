using System.Reflection;
using TndFinder.Core.Logging;

namespace TndFinder.Core.Tests.Logging;

/// <summary>UI スレッドの停止の印 (UiScope)・止まっている回 (StallTracker)・行の中身 (UiStall)・呼び先の名前 (DispatcherNames)。feedback-3 H09。</summary>
public sealed class UiStallTests
{
    // ---- UiScope ----

    [Fact]
    public void Scope_NestsAndRestoresThePreviousName()
    {
        Assert.Null(UiScope.Current);
        using (UiScope.Enter(UiScopes.MainSync))
        {
            Assert.Equal("main.sync", UiScope.Current);
            using (UiScope.Enter(UiScopes.SplitApply))
            {
                Assert.Equal("split.apply", UiScope.Current);
            }
            Assert.Equal("main.sync", UiScope.Current);
        }
        Assert.Null(UiScope.Current);
    }

    [Fact]
    public void Scope_IsVisibleFromAnotherThread()
    {
        string? seen = "not read";
        using (UiScope.Enter(UiScopes.TreeScroll))
        {
            var t = new Thread(() => seen = UiScope.Current);
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(5)));
        }
        Assert.Equal("tree.scroll", seen);
        Assert.Null(UiScope.Current);
    }

    [Fact]
    public void Scope_Names_AreDistinctFixedAsciiWithoutSeparators()
    {
        var names = typeof(UiScopes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(UiScopeId)).Select(f => ((UiScopeId)f.GetValue(null)!).Name!).ToList();
        Assert.True(names.Count >= 20, $"names {names.Count}");
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        foreach (var n in names)
        {
            Assert.Matches("^[a-z][a-z.]*[a-z]$", n);
        }
    }

    [Fact]
    public void ScopeId_CannotBeMadeOutsideCore()
    {
        // 定数以外 (タブ名など) を渡せないように、外から作るコンストラクターが無い
        Assert.Empty(typeof(UiScopeId).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Null(default(UiScopeId).Name);
        using (UiScope.Enter(default))
        {
            Assert.Null(UiScope.Current);
        }
    }

    // ---- 止まっている回 (StallTracker) ----

    private static readonly GcTotals Gc0 = new(0, 0);

    /// <summary>往復を 1 つ流す: <paramref name="at"/> に投げ、<paramref name="rt"/> ms 後に UI スレッドで走り、そこで GC の合計が <paramref name="gc"/>。</summary>
    private static StallProbeOutcome Probe(StallTracker t, ref long at, long rt, GcTotals? gc = null, long gap = 250)
    {
        var outcome = t.OnProbe(at, at + rt, Gc0, gc ?? Gc0);
        at += Math.Max(rt, gap);
        return outcome;
    }

    [Fact]
    public void Episode_TwentyProbesOf900Ms_IsOneAppLogLine()
    {
        // 1 秒未満の処理が続く形 (r05 の InitializeViewport)。修正前はアプリのログに 0 行
        var t = new StallTracker(verbose: false, perfEnabled: false);
        long at = 0;
        var ended = new List<StallReport>();
        for (var i = 0; i < 20; i++)
        {
            Assert.Null(Probe(t, ref at, 900).Ended);
        }
        for (var i = 0; i < 2; i++)
        {
            if (Probe(t, ref at, 5).Ended is { } e)
            {
                ended.Add(e);
            }
        }
        var r = Assert.Single(ended);
        Assert.Equal(20, r.Count);
        Assert.Equal(18_000, r.SumMs);
        Assert.Equal(900, r.MaxMs);
        Assert.Equal(19 * 900 + 900, r.DurMs);
        Assert.Equal(StallTargets.AppLog, r.Targets);
        Assert.False(r.Still);
    }

    [Fact]
    public void Episode_OneProbeOf1000Ms_IsOneLineAsBefore()
    {
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        Assert.Null(Probe(t, ref at, 1000).Ended);
        Assert.Null(Probe(t, ref at, 5).Ended);
        var r = Probe(t, ref at, 5).Ended;
        Assert.NotNull(r);
        Assert.Equal((1000, 1, 1000L, 1000L), (r.Value.MaxMs, r.Value.Count, r.Value.SumMs, r.Value.DurMs));
        Assert.Equal(StallTargets.AppLog | StallTargets.PerfLog, r.Value.Targets);
    }

    [Fact]
    public void Episode_TwoProbesOf300Ms_IsPerfOnly()
    {
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        Probe(t, ref at, 300);
        Probe(t, ref at, 300);
        Probe(t, ref at, 5);
        var r = Probe(t, ref at, 5).Ended;
        Assert.NotNull(r);
        Assert.Equal(600, r.Value.SumMs);
        Assert.Equal(StallTargets.PerfLog, r.Value.Targets);
        // --perf なしなら、どこにも書かない
        var quiet = new StallTracker(verbose: false, perfEnabled: false);
        at = 0;
        Probe(quiet, ref at, 300);
        Probe(quiet, ref at, 300);
        Probe(quiet, ref at, 5);
        Assert.Equal(StallTargets.None, Probe(quiet, ref at, 5).Ended!.Value.Targets);
    }

    [Fact]
    public void Episode_OneFastProbeInBetween_DoesNotSplitIt_TwoDo()
    {
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        Probe(t, ref at, 600);
        Assert.Null(Probe(t, ref at, 5).Ended);
        Probe(t, ref at, 600);
        Assert.True(t.InEpisode);
        Assert.Null(Probe(t, ref at, 5).Ended);
        var r = Probe(t, ref at, 5).Ended;
        Assert.NotNull(r);
        Assert.Equal(2, r.Value.Count);
        Assert.Equal(1200, r.Value.SumMs);
        Assert.Equal(StallTargets.AppLog | StallTargets.PerfLog, r.Value.Targets);
        Assert.False(t.InEpisode);
    }

    [Fact]
    public void Episode_SlowFrom_Is200_Or51WhenVerbose()
    {
        Assert.Equal(200, new StallTracker(false, false).SlowFromMs);
        Assert.Equal(200, new StallTracker(false, true).SlowFromMs);
        Assert.Equal(51, new StallTracker(true, false).SlowFromMs);
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        Assert.False(Probe(t, ref at, 199).Slow);
        Assert.False(t.InEpisode);
        Assert.True(Probe(t, ref at, 200).Slow);
        Assert.True(t.InEpisode);
        // 設定オン: 60 ms の往復もアプリのログ
        var v = new StallTracker(verbose: true, perfEnabled: false);
        at = 0;
        Probe(v, ref at, 60);
        Probe(v, ref at, 5);
        Assert.Equal(StallTargets.AppLog, Probe(v, ref at, 5).Ended!.Value.Targets);
    }

    [Fact]
    public void Episode_GcIsOverTheWholeEpisode()
    {
        // 1.5 秒の往復が 10 回: gc は回の始まり (最初の往復を投げた時) から最後の遅い往復が戻った時まで
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        for (var i = 1; i <= 10; i++)
        {
            t.OnProbe(at, at + 1500, new GcTotals(100 * (i - 1), i - 1), new GcTotals(100 * i, i));
            at += 1500;
        }
        // 速い往復の間の GC は数えない
        t.OnProbe(at, at + 5, new GcTotals(5000, 50), new GcTotals(5000, 50));
        var r = t.OnProbe(at + 250, at + 255, new GcTotals(6000, 60), new GcTotals(6000, 60)).Ended;
        Assert.NotNull(r);
        Assert.Equal(1000, r.Value.GcPauseMs);
        Assert.Equal(10, r.Value.Gen2);
        Assert.Equal(1500, r.Value.MaxMs);
        Assert.Equal(15_000, r.Value.DurMs);
    }

    [Fact]
    public void StillBlocked_CountsFromTheEpisodeStart_AndIsCappedPerEpisode()
    {
        // 3 秒の往復が 150 回 (450 秒)。修正前は往復ごとに 2 秒の行が出た (約 150 行)
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 1_000;
        var still = new List<StallReport>();
        for (var i = 0; i < 150; i++)
        {
            for (var w = 50; w <= 3000; w += 50)
            {
                if (t.OnWaiting(at, at + w, Gc0, Gc0) is { } s)
                {
                    still.Add(s);
                }
            }
            t.OnProbe(at, at + 3000, Gc0, Gc0);
            at += 3000;
        }
        Assert.Equal(UiStall.StillBlockedLimit, still.Count);
        var expected = new long[] { 2_000, 10_000, 30_000, 60_000, 120_000, 180_000, 240_000, 300_000, 360_000, 420_000 };
        Assert.Equal(expected, still.Select(s => s.DurMs).ToArray());
        Assert.All(still, s => Assert.True(s.Still));
        Assert.All(still, s => Assert.Equal(StallTargets.AppLog | StallTargets.PerfLog, s.Targets));
        // 10 秒の行: 3 回戻って 4 回目の途中 (1 秒) = 4 往復、合計 10 秒、最長 3 秒
        Assert.Equal((4, 10_000L, 3_000L), (still[1].Count, still[1].SumMs, still[1].MaxMs));
    }

    [Fact]
    public void StillBlocked_OneProbeThatNeverReturns_StartsTheEpisodeAtItsPost()
    {
        var t = new StallTracker(verbose: false, perfEnabled: false);
        Assert.Null(t.OnWaiting(500, 650, Gc0, Gc0));
        Assert.Null(t.OnWaiting(500, 2_400, Gc0, Gc0));
        var s = t.OnWaiting(500, 2_550, new GcTotals(0, 0), new GcTotals(300, 2));
        Assert.NotNull(s);
        Assert.Equal((2_050L, 1, 2_050L, 2_050L), (s.Value.DurMs, s.Value.Count, s.Value.SumMs, s.Value.MaxMs));
        Assert.Equal((300.0, 2), (s.Value.GcPauseMs, s.Value.Gen2));
        Assert.Equal(StallTargets.AppLog, s.Value.Targets);
        Assert.True(t.InEpisode);
    }

    // ---- どのログに書くか ----

    [Theory]
    [InlineData(999, 999, false, false, StallTargets.None)]
    [InlineData(1000, 1000, false, false, StallTargets.AppLog)]
    [InlineData(900, 1000, false, false, StallTargets.AppLog)]
    [InlineData(900, 999, false, false, StallTargets.None)]
    [InlineData(199, 199, false, true, StallTargets.None)]
    [InlineData(200, 200, false, true, StallTargets.PerfLog)]
    [InlineData(1000, 1000, false, true, StallTargets.AppLog | StallTargets.PerfLog)]
    [InlineData(50, 50, true, false, StallTargets.None)]
    [InlineData(51, 51, true, false, StallTargets.AppLog)]
    [InlineData(200, 200, true, true, StallTargets.AppLog | StallTargets.PerfLog)]
    public void Targets_UseMaxOrSum(long max, long sum, bool verbose, bool perf, StallTargets expected)
    {
        Assert.Equal(expected, UiStall.Targets(max, sum, verbose, perf));
    }

    [Fact]
    public void StillBlocked_At2_10_30_60ThenEvery60Seconds_UpTo10Lines()
    {
        var times = Enumerable.Range(0, 12).Select(UiStall.StillBlockedAt).ToList();
        var expected = new double?[] { 2, 10, 30, 60, 120, 180, 240, 300, 360, 420, null, null };
        Assert.Equal(expected, times.Select(t => t?.TotalSeconds).ToArray());
        Assert.Null(UiStall.StillBlockedAt(-1));
        Assert.Equal(10, UiStall.StillBlockedLimit);
    }

    // ---- 行の中身 ----

    private static readonly MemorySample Memory = new(PrivateMb: 812, HeapMb: 420, Gen2: 37, LoadPercent: 91);

    private static StallInfo Info(bool still) => new(
        new StallReport(MaxMs: 1234, DurMs: 15000, Count: 12, SumMs: 9000, GcPauseMs: 12.4, Gen2: 1, Still: still, Targets: StallTargets.AppLog),
        "main.sync", "Background:FolderTree.ScrollStep", Memory);

    [Fact]
    public void PerfKey_HasTheValuesInTheDocumentedOrder()
    {
        Assert.Equal("scope=main.sync|op=Background:FolderTree.ScrollStep|dur=15000|n=12|sum=9000|max=1234|gc=12|g2=1|load=91|priv=812|heap=420",
            UiStall.PerfKey(Info(still: false)));
        Assert.EndsWith("|still", UiStall.PerfKey(Info(still: true)), StringComparison.Ordinal);
        Assert.Equal(1234, UiStall.PerfMs(Info(still: false)));
        Assert.Equal(15000, UiStall.PerfMs(Info(still: true)));
    }

    [Fact]
    public void PerfKey_MarksUnknownValues()
    {
        var unknown = new StallInfo(new StallReport(300, 300, 1, 300, 0, 0, false, StallTargets.PerfLog), "-", "-", new MemorySample(-1, 3, 0, null));
        Assert.Equal("scope=-|op=-|dur=300|n=1|sum=300|max=300|gc=0|g2=0|load=?|priv=?|heap=3", UiStall.PerfKey(unknown));
    }

    [Fact]
    public void AppMessage_KeepsBlockedMaxAndAddsDurCountSum()
    {
        Assert.Equal("blocked 1234 ms (dur=15000 ms n=12 sum=9000 ms scope=main.sync op=Background:FolderTree.ScrollStep gc=12 ms g2=1 load=91% priv=812 MB heap=420 MB)",
            UiStall.AppMessage(Info(still: false)));
        Assert.Equal("blocked 15000 ms so far (still blocked) (max=1234 ms n=12 sum=9000 ms scope=main.sync op=Background:FolderTree.ScrollStep gc=12 ms g2=1 load=91% priv=812 MB heap=420 MB)",
            UiStall.AppMessage(Info(still: true)));
    }

    [Fact]
    public void Lines_ContainNoCsvSeparatorAndNoPath()
    {
        foreach (var line in new[] { UiStall.PerfKey(Info(false)), UiStall.AppMessage(Info(true)), Memory.PerfKey })
        {
            Assert.NotEmpty(line);
            Assert.DoesNotContain(",", line, StringComparison.Ordinal);
            Assert.DoesNotContain("\\", line, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MemoryKey_IsPrivHeapGen2Load()
    {
        Assert.Equal("priv=812|heap=420|g2=37|load=91", Memory.PerfKey);
        Assert.Equal("priv=812|heap=420|g2=37|load=?", (Memory with { LoadPercent = null }).PerfKey);
    }

    [Fact]
    public void MemorySample_Take_ReadsThisProcess_AndKeepsTheGivenLoad()
    {
        var m = MemorySample.Take(loadPercent: 42);
        Assert.True(m.PrivateMb > 0, $"priv {m.PrivateMb}");
        Assert.True(m.HeapMb >= 0);
        Assert.True(m.Gen2 >= 0);
        Assert.Equal(42, m.LoadPercent);
        Assert.Null(MemorySample.Take(loadPercent: null).LoadPercent);
    }

    // ---- いちばん長く見えていた値 ----

    [Fact]
    public void Tally_IsTheMostSeenValue_TiesGoToTheFirst()
    {
        var t = new SampleTally<string>();
        Assert.False(t.HasAny);
        Assert.Empty(t.TopKeys(4));
        foreach (var v in new[] { "a", "b", "b", "-", "a", "c" })
        {
            t.Add(v);
        }
        Assert.True(t.HasAny);
        // a 2 回・b 2 回: 先に見た a
        Assert.Equal(new[] { "a", "b", "-", "c" }, t.TopKeys(4));
        t.Add("b");
        Assert.Equal(new[] { "b", "a" }, t.TopKeys(2));
        var merged = new SampleTally<string>();
        merged.AddAll(t);
        Assert.Equal("b", merged.TopKeys(1).Single());
        Assert.Equal(7, merged.Total);
        t.Clear();
        Assert.False(t.HasAny);
        Assert.Equal(0, t.Total);
    }

    [Fact]
    public void Tally_IsBounded_ManyDistinctKeysGoToOther()
    {
        // K1: 別々の処理が 1 万個続いても、持つ数は上限のまま。合計は合い、上位も正しい
        var t = new SampleTally<string>(capacity: 16);
        t.Add("heavy", 500);
        t.Add("second", 300);
        for (var i = 0; i < 10_000; i++)
        {
            t.Add("op" + i);
        }
        Assert.Equal(16, t.Count);
        Assert.Equal(10_000 - 14, t.OtherCount);
        Assert.Equal(500 + 300 + 10_000, t.Total);
        Assert.Equal(new[] { "heavy", "second" }, t.TopKeys(2));
        Assert.True(t.HasMoreThan(2));
        // 同じ鍵は何度足しても 1 つ
        var same = new SampleTally<string>(capacity: 16);
        for (var i = 0; i < 1000; i++)
        {
            same.Add("x");
        }
        Assert.Equal(1, same.Count);
        Assert.Equal(1000, same.Total);
        Assert.False(same.HasMoreThan(1));
        // まとめても上限を超えない
        var merged = new SampleTally<string>(capacity: 16);
        merged.AddAll(t);
        merged.AddAll(t);
        Assert.Equal(16, merged.Count);
        Assert.Equal(2 * t.Total, merged.Total);
    }

    [Theory]
    [InlineData(new[] { "a" }, false, "a")]
    [InlineData(new[] { "a", "b", "c" }, false, "a>b>c")]
    [InlineData(new[] { "a", "b" }, true, "a>b>...")]
    [InlineData(new string[0], false, "-")]
    public void Ranked_JoinsTheTopKeys(string[] keys, bool more, string expected)
    {
        Assert.Equal(expected, UiStall.Ranked(keys, more));
    }

    [Fact]
    public void Ranked_ShowsHowManyWereLumpedIntoOther()
    {
        // 先に 16 種類が入ったあと、17 種類目以降が長く見えていた (K7): 上位は先の 16 種類の中の順、「ほか」の数を末尾に出す
        var t = new SampleTally<string>();
        for (var i = 0; i < 16; i++)
        {
            t.Add("k" + i, 16 - i);
        }
        t.Add("late1", 500);
        t.Add("late2", 300);
        Assert.Equal(800, t.OtherCount);
        Assert.Equal("k0>k1>k2>k3>...(+800)", UiStall.Ranked(t.TopKeys(4), t.HasMoreThan(4), t.OtherCount));
        // 「ほか」が無ければ今までどおり
        Assert.Equal("k0>k1>...", UiStall.Ranked(new[] { "k0", "k1" }, true, 0));
    }

    // ---- 時刻 (K2・K5) ----

    [Fact]
    public void ElapsedMs_TakesTheDifferenceFirst_SoHugeTicksDoNotOverflow()
    {
        // 1000 を掛けてから割るとあふれる値どうしでも、差は正しい
        const long freq = 10_000_000;
        var start = long.MaxValue / 2;
        Assert.Equal(1500, UiStall.ElapsedMs(start, start + 15_000_000, freq));
        Assert.Equal(0, UiStall.ElapsedMs(start, start - 5, freq));
        Assert.True(start * 1000 < 0, "the old conversion overflows for this value");
    }

    // ---- スリープの見分け (K6。Stopwatch はスリープ中も進み、QueryUnbiasedInterruptTime は進まない) ----

    [Theory]
    [InlineData(3_600_000, 3_000, true)]   // 往復の途中で 1 時間スリープした
    [InlineData(30_000, 30_000, false)]    // 本物の 30 秒の停止 (両方の時計が同じだけ進んだ)
    [InlineData(2_500, 400, true)]         // 2.1 秒のスリープ
    [InlineData(250, 250, false)]          // ふつうの往復
    [InlineData(2_400, 400, true)]         // 差が 2 秒ちょうど: スリープとみなす
    [InlineData(2_399, 400, false)]        // 差が 2 秒に 1 ms 足りない
    public void SleptDuring_IsTheGapBetweenStopwatchAndTheUnbiasedClock(long stopwatchMs, long unbiasedMs, bool expected)
    {
        Assert.Equal(expected, UiStall.SleptDuring(stopwatchMs, unbiasedMs));
    }

    [Fact]
    public void SleptDuring_CannotTellWithoutTheUnbiasedClock()
    {
        // 進まない時計が取れなかった: 見分けられないので、今までどおり往復として扱う (捨てない)
        Assert.False(UiStall.SleptDuring(3_600_000, null));
    }

    [Fact]
    public void UnbiasedElapsedMs_ConvertsTheDifferenceOf100NsUnits()
    {
        Assert.Equal(1_500, UiStall.UnbiasedElapsedMs(10_000_000UL, 25_000_000UL));
        Assert.Equal(0, UiStall.UnbiasedElapsedMs(25_000_000UL, 25_000_000UL));
        // 取れなかった、または戻った値は「分からない」
        Assert.Null(UiStall.UnbiasedElapsedMs(null, 25_000_000UL));
        Assert.Null(UiStall.UnbiasedElapsedMs(10_000_000UL, null));
        Assert.Null(UiStall.UnbiasedElapsedMs(25_000_000UL, 10_000_000UL));
        // 大きな値どうしでも差は正しい
        Assert.Equal(2, UiStall.UnbiasedElapsedMs(ulong.MaxValue - 20_000, ulong.MaxValue));
    }

    [Fact]
    public void Discard_DropsTheEpisode_AndTheNextSlowProbeStartsANewOne()
    {
        var t = new StallTracker(verbose: false, perfEnabled: true);
        long at = 0;
        Assert.True(Probe(t, ref at, 900).Slow);
        Assert.True(Probe(t, ref at, 900).Slow);
        Assert.True(t.InEpisode);
        t.Discard();
        Assert.False(t.InEpisode);
        // 捨てたあとの速い往復では、捨てた回の行が出ない
        Assert.Null(Probe(t, ref at, 5).Ended);
        Assert.Null(Probe(t, ref at, 5).Ended);
        // 次の遅い往復から新しい回が始まる (始まりはその往復を投げた時。捨てた回の数は混ざらない)
        Assert.True(Probe(t, ref at, 300).Slow);
        Assert.Null(Probe(t, ref at, 5).Ended);
        var r = Probe(t, ref at, 5).Ended;
        Assert.NotNull(r);
        Assert.Equal((300L, 1, 300L, 300L), (r.Value.MaxMs, r.Value.Count, r.Value.SumMs, r.Value.DurMs));
    }

    [Fact]
    public void Discard_AlsoResetsTheStillBlockedSchedule()
    {
        var t = new StallTracker(verbose: false, perfEnabled: false);
        // 戻らない往復を待つ間に 2 秒の「まだ止まっている」を 1 行
        Assert.NotNull(t.OnWaiting(0, 2_000, Gc0, Gc0));
        t.Discard();
        Assert.False(t.InEpisode);
        // 捨てたあとの新しい往復: 回の始まりから 2 秒で、また最初の「まだ止まっている」が出る (捨てた回の 2 秒・10 秒の続きではない)
        Assert.Null(t.OnWaiting(10_000, 11_000, Gc0, Gc0));
        var still = t.OnWaiting(10_000, 12_000, Gc0, Gc0);
        Assert.NotNull(still);
        Assert.Equal(2_000, still.Value.DurMs);
        Assert.Equal(1, still.Value.Count);
    }

    // ---- UI スレッドで控えた往復の印 (K2・K3) ----

    [Fact]
    public void ProbeSlot_KeepsTimeAndGcTogether_AndResets()
    {
        var slot = new ProbeSlot();
        Assert.Null(slot.Read());
        slot.Mark(1234, new GcTotals(50, 2));
        var stamp = slot.Read();
        Assert.NotNull(stamp);
        Assert.Equal(1234, stamp!.Ticks);
        Assert.Equal(new GcTotals(50, 2), stamp.Gc);
        slot.Reset();
        Assert.Null(slot.Read());
    }

    [Fact]
    public void Episode_UsesTheGcRecordedOnTheUiThread_NotLaterGrowth()
    {
        // K3: 最後の遅い往復が 1000 ms で戻ったときの GC の合計 (UI スレッドで控えた値) で回を閉じる。見張りが遅れて読んだ値は使わない
        var t = new StallTracker(verbose: false, perfEnabled: true);
        t.OnProbe(0, 1000, new GcTotals(0, 0), new GcTotals(10, 1));
        t.OnProbe(1000, 1005, new GcTotals(900, 9), new GcTotals(900, 9));
        var r = t.OnProbe(1250, 1255, new GcTotals(900, 9), new GcTotals(900, 9)).Ended;
        Assert.NotNull(r);
        Assert.Equal((10.0, 1), (r.Value.GcPauseMs, r.Value.Gen2));
    }

    // ---- 呼び先の名前 ----

    [Theory]
    [InlineData("FolderTree", "<ScrollToNode>b__32_0", "FolderTree.ScrollToNode")]
    [InlineData("TreeViewModel", "<FollowAsync>d__55", "TreeViewModel.FollowAsync")]
    [InlineData("Program", "<<Main>$>g__Named|0_5", "Program.Main")]
    [InlineData("SynchronizationContextAwaitTaskContinuation", "<.cctor>b__8_0", "SynchronizationContextAwaitTaskContinuation..cctor")]
    [InlineData("MediaContext", "RenderMessageHandler", "MediaContext.RenderMessageHandler")]
    [InlineData("Foo`1", "A,B|C>D:E", "Foo`1.A_B_C_D_E")]
    [InlineData(null, null, "?.?")]
    [InlineData("", "Run", "?.Run")]
    [InlineData("Odd", "<unclosed", "Odd._unclosed")]
    public void Describe_GivesTypeDotOriginalMethod(string? type, string? method, string expected)
    {
        Assert.Equal(expected, DispatcherNames.Describe(type, method));
    }

    [Fact]
    public void Describe_IsCappedInLength()
    {
        var s = DispatcherNames.Describe(new string('T', 100), "M");
        Assert.Equal(DispatcherNames.MaxLength, s.Length);
    }

    [Theory]
    [InlineData("<>c", true)]
    [InlineData("<>c__DisplayClass5_0", true)]
    [InlineData("FolderTree", false)]
    [InlineData(null, false)]
    public void IsCompilerGenerated_IsTheAngleBracketPrefix(string? name, bool expected)
    {
        Assert.Equal(expected, DispatcherNames.IsCompilerGenerated(name));
    }
}
