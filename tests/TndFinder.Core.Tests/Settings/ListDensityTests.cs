using TndFinder.Core.Settings;

namespace TndFinder.Core.Tests.Settings;

public class ListDensityTests
{
    [Theory]
    [InlineData("Compact", 24.0)]
    [InlineData(" compact ", 24.0)]
    [InlineData("Normal", 28.0)]
    [InlineData("", 28.0)]
    [InlineData(null, 28.0)]
    [InlineData("Dense", 28.0)]
    public void RowHeightFor_Density(string? density, double expected)
    {
        Assert.Equal(expected, ListSettings.RowHeightFor(density));
    }

    [Fact]
    public void RowHeights_NormalIs28_CompactIs24()
    {
        Assert.Equal(28.0, ListSettings.NormalRowHeight);
        Assert.Equal(24.0, ListSettings.CompactRowHeight);
    }
}
