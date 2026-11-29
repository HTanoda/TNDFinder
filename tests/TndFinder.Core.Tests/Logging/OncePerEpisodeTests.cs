using TndFinder.Core.Logging;

namespace TndFinder.Core.Tests.Logging;

public sealed class OncePerEpisodeTests
{
    [Fact]
    public void TryAnnounce_FirstTimeTrue_ThenFalseUntilReset()
    {
        var once = new OncePerEpisode<string>();

        Assert.True(once.TryAnnounce("K:"));
        Assert.False(once.TryAnnounce("K:"));
        Assert.False(once.TryAnnounce("K:"));

        once.Reset("K:");

        Assert.True(once.TryAnnounce("K:"));
        Assert.False(once.TryAnnounce("K:"));
    }

    [Fact]
    public void Keys_AreIndependent()
    {
        var once = new OncePerEpisode<string>();

        Assert.True(once.TryAnnounce("K:"));
        Assert.True(once.TryAnnounce("unc"));
        once.Reset("K:");

        Assert.False(once.TryAnnounce("unc"));
        Assert.True(once.TryAnnounce("K:"));
    }

    [Fact]
    public void Reset_OfAKeyNeverAnnounced_DoesNothing()
    {
        var once = new OncePerEpisode<string>();

        once.Reset("K:");

        Assert.True(once.TryAnnounce("K:"));
    }

    [Fact]
    public void Comparer_IsUsedForKeys()
    {
        var once = new OncePerEpisode<string>(StringComparer.OrdinalIgnoreCase);

        Assert.True(once.TryAnnounce(@"K:\"));
        Assert.False(once.TryAnnounce(@"k:\"));
        once.Reset(@"k:\");
        Assert.True(once.TryAnnounce(@"K:\"));
    }

    [Fact]
    public void TryAnnounce_FromManyThreads_IsTrueExactlyOnce()
    {
        var once = new OncePerEpisode<string>();
        var wins = 0;

        Parallel.For(0, 64, _ =>
        {
            if (once.TryAnnounce("K:"))
            {
                Interlocked.Increment(ref wins);
            }
        });

        Assert.Equal(1, wins);
    }
}
