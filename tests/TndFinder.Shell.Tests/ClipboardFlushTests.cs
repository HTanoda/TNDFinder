namespace TndFinder.Shell.Tests;

/// <summary>クリップボードの書き出しのやり直し (J09)。本物のクリップボードには触れず、flush と sleep を差し替えて記録だけする。</summary>
public sealed class ClipboardFlushTests
{
    private static readonly int Other = unchecked((int)0x80004005);

    private static (int Hr, int Attempts) RunWith(int[] results, List<int> sleeps, out int calls)
    {
        var n = 0;
        var r = ClipboardFlush.Run(() => results[Math.Min(n++, results.Length - 1)], sleeps.Add);
        calls = n;
        return r;
    }

    [Fact]
    public void Run_SucceedsFirstTime_NoSleep()
    {
        var sleeps = new List<int>();
        var r = RunWith(new[] { 0 }, sleeps, out var calls);
        Assert.Equal((0, 1), r);
        Assert.Equal(1, calls);
        Assert.Empty(sleeps);
    }

    [Fact]
    public void Run_CantOpenTwice_ThenOk()
    {
        var sleeps = new List<int>();
        var r = RunWith(new[] { ClipboardFlush.CantOpen, ClipboardFlush.CantOpen, 0 }, sleeps, out _);
        Assert.Equal((0, 3), r);
        Assert.Equal(new[] { 30, 60 }, sleeps);
    }

    [Fact]
    public void Run_AlwaysCantOpen_FiveAttempts_TotalSleep450()
    {
        var sleeps = new List<int>();
        var r = RunWith(new[] { ClipboardFlush.CantOpen }, sleeps, out var calls);
        Assert.Equal((ClipboardFlush.CantOpen, 5), r);
        Assert.Equal(5, calls);
        Assert.Equal(450, sleeps.Sum());
    }

    [Fact]
    public void Run_OtherFailure_NoRetry()
    {
        var sleeps = new List<int>();
        var r = RunWith(new[] { Other }, sleeps, out var calls);
        Assert.Equal((Other, 1), r);
        Assert.Equal(1, calls);
        Assert.Empty(sleeps);
    }
}
