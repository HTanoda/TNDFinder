using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public sealed class PasteRefreshPlanTests
{
    [Fact]
    public void The_extra_rereads_widen_to_5_15_and_60_seconds_after_the_shell_returned()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), PasteRefreshPlan.DelayBefore(0));
        Assert.Equal(TimeSpan.FromSeconds(10), PasteRefreshPlan.DelayBefore(1));
        Assert.Equal(TimeSpan.FromSeconds(45), PasteRefreshPlan.DelayBefore(2));
        Assert.Null(PasteRefreshPlan.DelayBefore(3));
        Assert.Null(PasteRefreshPlan.DelayBefore(-1));
    }

    [Fact]
    public void The_extra_rereads_add_up_to_the_planned_times()
    {
        var at = TimeSpan.Zero;
        var times = new List<TimeSpan>();
        for (var step = 0; PasteRefreshPlan.DelayBefore(step) is { } d; step++)
        {
            at += d;
            times.Add(at);
        }

        Assert.Equal(PasteRefreshPlan.ExtraAt, times);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void Rereads_continue_only_on_the_same_folder_without_a_live_watcher(bool sameFolder, bool watched, bool expected)
    {
        Assert.Equal(expected, PasteRefreshPlan.Continue(sameFolder, watched));
    }
}
