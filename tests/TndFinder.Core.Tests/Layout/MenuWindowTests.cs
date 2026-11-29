using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class MenuWindowTests
{
    [Fact]
    public void Range_UnderLimit_IsAll()
    {
        Assert.Equal((0, 5), MenuWindow.Range(5, 2, 300));
        Assert.Equal((0, 300), MenuWindow.Range(300, 299, 300));
    }

    [Fact]
    public void Range_CurrentNearStart() => Assert.Equal((0, 300), MenuWindow.Range(400, 10, 300));

    [Fact]
    public void Range_CurrentNearEnd() => Assert.Equal((100, 300), MenuWindow.Range(400, 399, 300));

    [Fact]
    public void Range_CurrentInMiddle() => Assert.Equal((350, 300), MenuWindow.Range(1000, 500, 300));

    [Fact]
    public void Range_NoCurrent_IsHead()
    {
        Assert.Equal((0, 300), MenuWindow.Range(400, -1, 300));
        Assert.Equal((0, 300), MenuWindow.Range(400, 400, 300));
    }

    [Fact]
    public void Range_Empty() => Assert.Equal((0, 0), MenuWindow.Range(0, -1, 300));

    [Theory]
    [InlineData(10, -1, -1)]
    [InlineData(10, 3, 0)]
    public void Range_NonPositiveLimit_IsEmpty(int count, int current, int limit) => Assert.Equal((0, 0), MenuWindow.Range(count, current, limit));
}
