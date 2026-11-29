using TndFinder.Core.Logging;

namespace TndFinder.Core.Tests.Logging;

/// <summary>Dispatcher の処理の控え (OperationStack。App の DispatcherActivity が使う)。feedback-3 H09 G5。</summary>
public sealed class OperationStackTests
{
    private sealed class Op(string name)
    {
        public override string ToString() => name;
    }

    [Fact]
    public void Nested_PushPop_RestoresTheParent()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        var b = new Op("b");
        s.Push(a, 10, 0);
        s.Push(b, 20, 0);
        Assert.Same(b, s.Current);
        Assert.Equal(20, s.Pop(b)?.Start);
        Assert.Same(a, s.Current);
        Assert.Equal(10, s.Pop(a)?.Start);
        Assert.Null(s.Current);
        Assert.Equal(0, s.Depth);
    }

    [Fact]
    public void OuterEndingFirst_DropsTheInner_AndForgetsItsReference()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        var b = new Op("b");
        s.Push(a, 1, 0);
        s.Push(b, 2, 0);
        Assert.Equal(1, s.Pop(a)?.Start);
        Assert.Null(s.Current);
        Assert.False(s.Holds(a));
        Assert.False(s.Holds(b));
        // あとから来た b の終わりは何もしない
        Assert.Null(s.Pop(b));
        Assert.Equal(0, s.Depth);
    }

    [Fact]
    public void BeyondCapacity_EndingRevealsTheKnownParent_OrUnknown()
    {
        var s = new OperationStack(capacity: 2);
        var a = new Op("a");
        var b = new Op("b");
        var c = new Op("c");
        var d = new Op("d");
        s.Push(a, 1, 0);
        s.Push(b, 2, 0);
        s.Push(c, 3, 0);
        s.Push(d, 4, 0);
        Assert.Same(d, s.Current);
        Assert.False(s.Holds(c));
        // d (控えの外) が終わった: 親の c も控えの外なので不明
        Assert.Null(s.Pop(d));
        Assert.Same(OperationStack.Unknown, s.Current);
        // c (控えの外) が終わった: 親の b は控えにある
        Assert.Null(s.Pop(c));
        Assert.Same(b, s.Current);
        Assert.Equal(2, s.Pop(b)?.Start);
        Assert.Same(a, s.Current);
    }

    [Fact]
    public void EndOfAnOperationStartedBeforeAttaching_IsIgnored()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        s.Push(a, 1, 0);
        Assert.Null(s.Pop(new Op("before")));
        Assert.Same(a, s.Current);
        Assert.Equal(1, s.Depth);
    }

    [Fact]
    public void Clear_EmptiesEverything()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        s.Push(a, 1, 0);
        s.Push(new Op("b"), 2, 0);
        s.Clear();
        Assert.Null(s.Current);
        Assert.Equal(0, s.Depth);
        Assert.False(s.Holds(a));
    }

    [Fact]
    public void Current_IsReadableFromAnotherThread()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        s.Push(a, 1, 0);
        object? seen = null;
        var t = new Thread(() => seen = s.Current);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(5)));
        Assert.Same(a, seen);
    }

    [Fact]
    public void OperationStack_Pop_ReturnsModalAtStart()
    {
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        var b = new Op("b");
        s.Push(a, 10, 100);
        s.Push(b, 20, 700);
        Assert.Equal((20L, 700L), s.Pop(b));
        Assert.Equal((10L, 100L), s.Pop(a));
    }

    [Fact]
    public void OperationStack_OuterPopAfterInnerDropped_StillReturnsItsOwnModalAtStart()
    {
        // 外側の処理が先に終わり、内側が控えごと外される場合でも、外側は自分の始まりの値を返す
        var s = new OperationStack(capacity: 4);
        var a = new Op("a");
        var b = new Op("b");
        s.Push(a, 1, 5);
        s.Push(b, 2, 9);
        Assert.Equal((1L, 5L), s.Pop(a));
    }
}
