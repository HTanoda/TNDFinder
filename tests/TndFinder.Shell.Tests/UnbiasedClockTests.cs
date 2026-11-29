namespace TndFinder.Shell.Tests;

/// <summary>スリープ中は進まない時計 (QueryUnbiasedInterruptTime)。feedback-3 H09 K6。</summary>
public sealed class UnbiasedClockTests
{
    [Fact]
    public void Now100ns_IsAvailable_AndDoesNotGoBack()
    {
        var a = UnbiasedClock.Now100ns();
        Thread.Sleep(20);
        var b = UnbiasedClock.Now100ns();
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.True(b!.Value >= a!.Value);
        // 起きている間は Stopwatch と同じ速さで進む (20 ms 眠らせたら、少なくとも 10 ms は進む)
        Assert.True(b.Value - a.Value >= 10 * 10_000UL, $"advanced {(b.Value - a.Value) / 10_000} ms");
    }
}
