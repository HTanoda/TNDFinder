using TndFinder.Core.Logging;

namespace TndFinder.Core.Tests.Logging;

public sealed class PerfKeysTests
{
    [Theory]
    [InlineData(@"K:\work\dept", "K:")]
    [InlineData(@"k:\work", "K:")]
    [InlineData(@"K:\", "K:")]
    [InlineData(@"C:/Users/someone", "C:")]
    [InlineData(@"\\192.0.2.10\share\dept", "unc")]
    [InlineData(@"\\fileserver\秘密の共有", "unc")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "other")]
    [InlineData("", "other")]
    [InlineData(null, "other")]
    public void ForPath_GivesDriveLetterUncOrOther(string? path, string expected)
    {
        Assert.Equal(expected, PerfKeys.ForPath(path));
    }

    [Fact]
    public void LiveListingOps_HaveTheDocumentedNames()
    {
        Assert.Equal("enumerate.start", PerfOps.EnumerateStart);
        Assert.Equal("startup.liveListings", PerfOps.StartupLiveListings);
    }

    [Fact]
    public void StallOps_HaveTheDocumentedNames()
    {
        Assert.Equal("ui.longop", PerfOps.UiLongOp);
        Assert.Equal("ui.stall", PerfOps.UiStall);
        Assert.Equal("group.switch.idle", PerfOps.GroupSwitchIdle);
        Assert.Equal("sync.passes", PerfOps.SyncPasses);
        Assert.Equal("tree.follow", PerfOps.TreeFollow);
        Assert.Equal("mem", PerfOps.Mem);
    }

    [Theory]
    [InlineData(3, 8, 2, "3:8:2")]
    [InlineData(-1, 4, 0, "-1:4:0")]
    [InlineData(-5, 0, 0, "-1:0:0")]
    public void TreeFollow_IsStepsDepthLoads(int steps, int depth, int loads, string expected)
    {
        Assert.Equal(expected, PerfKeys.TreeFollow(steps, depth, loads));
    }

    [Theory]
    [InlineData(@"\\192.0.2.10\share\dept")]
    [InlineData(@"\\fileserver\keiri\2026")]
    public void ForPath_NeverContainsServerOrShareName(string path)
    {
        var key = PerfKeys.ForPath(path);
        Assert.DoesNotContain("192.0.2", key, StringComparison.Ordinal);
        Assert.DoesNotContain("share", key, StringComparison.Ordinal);
        Assert.DoesNotContain("fileserver", key, StringComparison.Ordinal);
        Assert.DoesNotContain("keiri", key, StringComparison.Ordinal);
    }
}
