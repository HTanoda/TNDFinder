using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class TextFitTests
{
    [Fact]
    public void Wider_than_available_by_more_than_tolerance_is_clipped()
    {
        Assert.True(TextFit.IsClipped(needed: 100.6, available: 100));
        Assert.True(TextFit.IsClipped(needed: 300, available: 120));
    }

    [Fact]
    public void Within_tolerance_or_smaller_is_not_clipped()
    {
        Assert.False(TextFit.IsClipped(needed: 100.5, available: 100));
        Assert.False(TextFit.IsClipped(needed: 100, available: 100));
        Assert.False(TextFit.IsClipped(needed: 40, available: 120));
    }

    [Fact]
    public void Nothing_to_draw_is_not_clipped_even_with_no_room()
    {
        Assert.False(TextFit.IsClipped(needed: 0, available: 0));
    }

    [Fact]
    public void Custom_tolerance_is_used()
    {
        Assert.True(TextFit.IsClipped(needed: 102, available: 100, tolerance: 1));
        Assert.False(TextFit.IsClipped(needed: 101, available: 100, tolerance: 1));
    }
}
