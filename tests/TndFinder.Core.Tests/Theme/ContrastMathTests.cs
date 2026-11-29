using TndFinder.Core.Theme;

namespace TndFinder.Core.Tests.Theme;

public class ContrastMathTests
{
    [Fact]
    public void Black_on_white_is_21()
    {
        Assert.Equal(21.0, ContrastMath.Ratio(0xFF000000, 0xFFFFFFFF), 2);
    }

    [Fact]
    public void White_on_black_is_the_same_ratio()
    {
        Assert.Equal(ContrastMath.Ratio(0xFF000000, 0xFFFFFFFF), ContrastMath.Ratio(0xFFFFFFFF, 0xFF000000), 6);
    }

    [Theory]
    [InlineData(0xFF000000u)]
    [InlineData(0xFF808080u)]
    [InlineData(0xFF0F6CBDu)]
    public void Same_color_is_1(uint color)
    {
        Assert.Equal(1.0, ContrastMath.Ratio(color, color), 9);
    }

    [Theory]
    [InlineData(0x80000000u, 0xFFFFFFFFu)]
    [InlineData(0xFF000000u, 0x0DFFFFFFu)]
    [InlineData(0x00000000u, 0xFFFFFFFFu)]
    public void Ratio_refuses_a_translucent_color(uint foreground, uint background)
    {
        // A translucent token has no contrast of its own: composite it on the surface under it first (Over).
        Assert.Throws<ArgumentException>(() => ContrastMath.Ratio(foreground, background));
    }

    [Fact]
    public void Over_with_alpha_0_leaves_the_surface()
    {
        Assert.Equal("#FFABCDEF", $"#{ContrastMath.Over(0x00123456, 0xFFABCDEF):X8}");
    }

    [Fact]
    public void Over_with_alpha_FF_is_the_color_itself()
    {
        Assert.Equal("#FF123456", $"#{ContrastMath.Over(0xFF123456, 0xFFABCDEF):X8}");
    }

    [Theory]
    [InlineData(0x80FFFFFFu, 0xFF000000u, 0xFF808080u)] // 255 * 128 / 255 = 128
    [InlineData(0x80000000u, 0xFFFFFFFFu, 0xFF7F7F7Fu)] // 255 * 127 / 255 = 127
    [InlineData(0x0D000000u, 0xFFFFFFFFu, 0xFFF2F2F2u)] // 255 * 242 / 255 = 242
    [InlineData(0x40FF0000u, 0xFF0000FFu, 0xFF4000BFu)] // red 64, blue 191
    public void Over_blends_each_channel_by_alpha(uint argb, uint under, uint expected)
    {
        Assert.Equal($"#{expected:X8}", $"#{ContrastMath.Over(argb, under):X8}");
    }

    [Fact]
    public void Over_rounds_the_premultiplied_color_first_like_WPF()
    {
        // Red: 98 x 51 / 255 = 19.6 -> 20, + 37 x 204 / 255 = 29.6 -> 49.6 -> 50 (rounding once would give 49.2 -> 49).
        // Blue: 247 x 51 / 255 = 49.4 -> 49, + 44 x 204 / 255 = 35.2 -> 84 (once: 84.6 -> 85). The harness read #324254 from WPF.
        Assert.Equal("#FF324254", $"#{ContrastMath.Over(0x3362AEF7, 0xFF25272C):X8}");
    }

    [Fact]
    public void Over_refuses_a_translucent_surface()
    {
        // The surface under a translucent token is always an opaque color (or itself the result of Over).
        Assert.Throws<ArgumentException>(() => ContrastMath.Over(0x80FFFFFF, 0x80000000));
    }
}
