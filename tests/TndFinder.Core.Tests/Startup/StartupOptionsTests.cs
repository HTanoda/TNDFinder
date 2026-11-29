using TndFinder.Core.Startup;

namespace TndFinder.Core.Tests.Startup;

public class StartupOptionsTests
{
    [Fact]
    public void DataDir_SeparateValue_IsNotAPath()
    {
        var o = StartupOptions.Parse(new[] { "--data-dir", @"C:\tmp\x", @"C:\work" });
        Assert.Null(o.Error);
        Assert.Equal(@"C:\tmp\x", o.DataDir);
        Assert.Equal(new[] { @"C:\work" }, o.Paths);
    }

    [Fact]
    public void DataDir_EqualsForm()
    {
        var o = StartupOptions.Parse(new[] { @"--data-dir=C:\tmp\x" });
        Assert.Null(o.Error);
        Assert.Equal(@"C:\tmp\x", o.DataDir);
        Assert.Empty(o.Paths);
    }

    [Fact]
    public void DataDir_MissingValue_IsError()
    {
        var o = StartupOptions.Parse(new[] { "--data-dir" });
        Assert.NotNull(o.Error);
        Assert.Null(o.DataDir);
        Assert.Empty(o.Paths);
    }

    [Theory]
    [InlineData("--data-dir=")]
    [InlineData("--data-dir=  ")]
    public void DataDir_EmptyValue_IsError(string arg)
    {
        var o = StartupOptions.Parse(new[] { arg, @"C:\a" });
        Assert.NotNull(o.Error);
        Assert.Null(o.DataDir);
    }

    [Fact]
    public void DataDir_FollowedByFlag_IsError_AndTheFlagStillCounts()
    {
        var o = StartupOptions.Parse(new[] { "--data-dir", "--perf" });
        Assert.NotNull(o.Error);
        Assert.Null(o.DataDir);
        Assert.True(o.Perf);
    }

    [Fact]
    public void DataDir_Twice_IsError()
    {
        var o = StartupOptions.Parse(new[] { "--data-dir", @"C:\tmp\x", @"--data-dir=C:\tmp\y" });
        Assert.NotNull(o.Error);
        Assert.Null(o.DataDir);
    }

    [Fact]
    public void Perf_AndPath()
    {
        var o = StartupOptions.Parse(new[] { "--perf", @"C:\a" });
        Assert.Null(o.Error);
        Assert.True(o.Perf);
        Assert.Null(o.DataDir);
        Assert.Equal(new[] { @"C:\a" }, o.Paths);
    }

    [Fact]
    public void UnknownFlag_IsDropped()
    {
        var o = StartupOptions.Parse(new[] { "--unknown", @"C:\a" });
        Assert.Null(o.Error);
        Assert.False(o.Perf);
        Assert.Equal(new[] { @"C:\a" }, o.Paths);
    }

    [Fact]
    public void NoArgs()
    {
        var o = StartupOptions.Parse(Array.Empty<string>());
        Assert.Null(o.Error);
        Assert.Null(o.DataDir);
        Assert.False(o.Perf);
        Assert.Empty(o.Paths);
    }
}
