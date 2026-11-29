using TndFinder.Core.Logging;

namespace TndFinder.Core.Tests.Logging;

/// <summary>モーダルのダイアログを開いていた時間の時計 (feedback J12)。時刻と記録先は差し替えて、窓は出さない。</summary>
public sealed class ModalClockTests
{
    private static Func<long> Times(params long[] values)
    {
        var i = 0;
        return () => values[i++];
    }

    [Fact]
    public void Run_AddsElapsedToTotal_AndRecordsKind()
    {
        var clock = new ModalClock();
        var records = new List<(string Kind, double Ms)>();

        var result = clock.Run("confirm", () => true, Times(100, 400), (k, ms) => records.Add((k, ms)));

        Assert.True(result);
        Assert.Equal(300, clock.TotalTicks);
        Assert.Equal([("confirm", ModalClock.TicksToMs(300))], records);
    }

    [Fact]
    public void Run_Nested_CountsOuterOnly()
    {
        var clock = new ModalClock();
        var records = new List<(string Kind, double Ms)>();
        // 外 100 → 内 (内側の時計は 150 → 250 のはずだが読まれない) → 外 400。内側の分は外側の 300 に含まれ、二重に数えない
        var outerNow = Times(100, 400);
        long innerNowCalls = 0;
        Func<long> innerNow = () => { innerNowCalls++; return 999999; };

        clock.Run("restore-points", () =>
        {
            clock.Run("confirm", () => 0, innerNow, (k, ms) => records.Add((k, ms)));
            return 0;
        }, outerNow, (k, ms) => records.Add((k, ms)));

        Assert.Equal(300, clock.TotalTicks);
        Assert.Equal(0, innerNowCalls);
        Assert.Equal([("restore-points", ModalClock.TicksToMs(300))], records);
    }

    [Fact]
    public void Run_ShowModalThrows_StillAdds_AndRethrows()
    {
        var clock = new ModalClock();
        var records = new List<(string Kind, double Ms)>();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            clock.Run<int>("import", () => throw new InvalidOperationException("x"), Times(10, 60), (k, ms) => records.Add((k, ms))));

        Assert.Equal("x", ex.Message);
        Assert.Equal(50, clock.TotalTicks);
        Assert.Single(records);
        // 例外のあとも入れ子の深さは戻っている (次の Run は外側として数える)
        clock.Run("confirm", () => 0, Times(0, 5), null);
        Assert.Equal(55, clock.TotalTicks);
    }

    [Fact]
    public void Run_WithoutRecord_StillAdds()
    {
        var clock = new ModalClock();
        clock.Run("confirm", () => 0, Times(0, 7), null);
        Assert.Equal(7, clock.TotalTicks);
    }

    [Fact]
    public void LongOpMs_SubtractsTheModalTimeInsideTheOperation()
    {
        // 処理 1643 ms、その中のモーダル 1500 ms → 143 ms (しきい値 200 未満なので ui.longop には書かない)
        var f = System.Diagnostics.Stopwatch.Frequency;
        long Ticks(double ms) => (long)(ms * f / 1000.0);

        var ms = ModalClock.LongOpMs(startTicks: 1000, nowTicks: 1000 + Ticks(1643), modalAtStart: 50, modalNow: 50 + Ticks(1500));

        Assert.InRange(ms, 142.9, 143.1);
        Assert.True(ms < UiStall.PerfThresholdMs);
    }

    [Fact]
    public void LongOpMs_ModalOutsideTheOperationIsNotSubtracted()
    {
        // 始まりのときの値が差し引きの基準: それより前に開いていたモーダルは引かない
        var f = System.Diagnostics.Stopwatch.Frequency;
        var ms = ModalClock.LongOpMs(startTicks: 0, nowTicks: f / 2, modalAtStart: 9999, modalNow: 9999);
        Assert.InRange(ms, 499.9, 500.1);
    }

    [Fact]
    public void LongOpMs_NeverNegative()
    {
        Assert.Equal(0, ModalClock.LongOpMs(startTicks: 0, nowTicks: 10, modalAtStart: 0, modalNow: 50));
    }

    [Fact]
    public void OuterAndInnerOperations_EachSubtractTheModalTimeThatPassedBetweenTheirOwnStartAndEnd()
    {
        // 外側の処理 (0〜5000) の中で、内側の処理 (1000〜3000) が 1500 のモーダルを開いた。
        // その前に別の 300 のモーダルが外側の中・内側の前にあった。
        var clock = new ModalClock();
        var stack = new OperationStack(capacity: 4);
        var outer = new object();
        var inner = new object();

        stack.Push(outer, 0, clock.TotalTicks);
        clock.Run("confirm", () => 0, Times(100, 400), null);
        Assert.Equal(300, clock.TotalTicks);
        stack.Push(inner, 1000, clock.TotalTicks);
        clock.Run("confirm", () => 0, Times(1200, 2700), null);

        var (iStart, iModal) = stack.Pop(inner)!.Value;
        var (oStart, oModal) = stack.Pop(outer)!.Value;

        Assert.Equal(ModalClock.TicksToMs(2000 - 1500), ModalClock.LongOpMs(iStart, 3000, iModal, clock.TotalTicks), 6);
        Assert.Equal(ModalClock.TicksToMs(5000 - 1800), ModalClock.LongOpMs(oStart, 5000, oModal, clock.TotalTicks), 6);
    }
}
