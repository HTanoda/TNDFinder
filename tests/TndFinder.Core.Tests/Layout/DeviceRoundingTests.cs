using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class DeviceRoundingTests
{
    [Theory]
    [InlineData(1.0, 1.0, 1.0)]
    [InlineData(1.0, 1.25, 0.8)]           // 1.25 px -> 1 px
    [InlineData(1.0, 1.5, 4.0 / 3)]        // 1.5 px -> 2 px (to even, as WPF's Math.Round)
    [InlineData(1.0, 1.75, 8.0 / 7)]       // 1.75 px -> 2 px
    [InlineData(2.0, 1.25, 1.6)]           // 2.5 px -> 2 px (to even)
    [InlineData(2.0, 1.75, 16.0 / 7)]      // 3.5 px -> 4 px
    [InlineData(1.0, 2.5, 0.8)]            // 2.5 px -> 2 px (to even)
    [InlineData(2.0, 2.0, 2.0)]
    public void Round_IsAWholeNumberOfDevicePixels_LikeWpfLayoutRounding(double dip, double scale, double expected)
    {
        var r = DeviceRounding.Round(dip, scale);

        Assert.Equal(expected, r, 9);
        Assert.Equal(Math.Round(r * scale), r * scale, 9);
    }

    [Fact]
    public void Round_ScaleOne_RoundsToWholeDip()
    {
        Assert.Equal(2.0, DeviceRounding.Round(1.6, 1.0), 9);
    }
}
