using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class PaneSpotlightTests
{
    [Fact]
    public void VisibleIndexes_Off_IsAll() =>
        Assert.Equal(new[] { 0, 1, 2, 3 }, PaneSpotlight.VisibleIndexes(4, 2, false));

    [Fact]
    public void VisibleIndexes_On_IsActiveOnly() =>
        Assert.Equal(new[] { 2 }, PaneSpotlight.VisibleIndexes(4, 2, true));

    [Fact]
    public void VisibleIndexes_On_SinglePane() =>
        Assert.Equal(new[] { 0 }, PaneSpotlight.VisibleIndexes(1, 0, true));

    [Fact]
    public void VisibleIndexes_On_ActiveOutOfRange_IsClamped()
    {
        Assert.Equal(new[] { 3 }, PaneSpotlight.VisibleIndexes(4, 9, true));
        Assert.Equal(new[] { 0 }, PaneSpotlight.VisibleIndexes(4, -1, true));
    }

    [Fact]
    public void VisibleIndexes_NoPanes_IsEmpty()
    {
        Assert.Empty(PaneSpotlight.VisibleIndexes(0, 0, true));
        Assert.Empty(PaneSpotlight.VisibleIndexes(0, 0, false));
    }

    [Fact]
    public void ShowsStrip_OnlyWhenOnAndTwoOrMore()
    {
        Assert.False(PaneSpotlight.ShowsStrip(1, true));
        Assert.True(PaneSpotlight.ShowsStrip(2, true));
        Assert.False(PaneSpotlight.ShowsStrip(4, false));
    }
}
