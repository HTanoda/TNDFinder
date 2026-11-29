using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class RowFitTests
{
    private static readonly double[] Min3 = { 74, 74, 74 };

    [Fact]
    public void Widths_keep_the_natural_widths_when_they_fit()
    {
        Assert.Equal(new double[] { 100, 200, 300 }, RowFit.Widths(new double[] { 100, 200, 300 }, Min3, 600));
    }

    [Fact]
    public void Widths_shrink_the_long_names_first()
    {
        // 100 + c + c = 400 → c = 150。短い 100 はそのまま
        var widths = RowFit.Widths(new double[] { 100, 200, 300 }, Min3, 400);

        Assert.Equal(100, widths[0], 6);
        Assert.Equal(150, widths[1], 6);
        Assert.Equal(150, widths[2], 6);
        Assert.True(widths.Sum() <= 400 + 1e-9);
    }

    [Fact]
    public void Widths_stop_at_the_minimum()
    {
        Assert.Equal(new double[] { 74, 74, 74 }, RowFit.Widths(new double[] { 100, 200, 300 }, Min3, 100));
    }

    [Fact]
    public void Widths_never_go_below_the_minimum_even_when_the_natural_width_is_smaller()
    {
        // 「+」より短い名前でも最小の幅 (ボタンの MinWidth) は守る
        var widths = RowFit.Widths(new double[] { 60, 300 }, new double[] { 74, 74 }, 200);

        Assert.Equal(74, widths[0], 6);
        Assert.Equal(126, widths[1], 6);
    }

    [Fact]
    public void Widths_with_no_items_is_empty()
    {
        Assert.Empty(RowFit.Widths(Array.Empty<double>(), Array.Empty<double>(), 100));
    }

    [Theory]
    [InlineData(-10, 1000, 400, 0)]
    [InlineData(250, 1000, 400, 250)]
    [InlineData(900, 1000, 400, 600)]
    [InlineData(50, 300, 400, 0)] // 入りきっているときは送らない
    public void ClampOffset_keeps_the_content_inside_the_viewport(double offset, double content, double viewport, double expected)
    {
        Assert.Equal(expected, RowFit.ClampOffset(offset, content, viewport));
    }

    [Theory]
    [InlineData(0, 100, 200, 400, 0)] // もう見えている
    [InlineData(0, 500, 600, 400, 200)] // 右にある → 右端をそろえる
    [InlineData(300, 100, 200, 400, 100)] // 左にある → 左端をそろえる
    [InlineData(0, 500, 1000, 400, 500)] // 見える幅より広い → 左端
    public void BringIntoView_moves_just_enough(double offset, double left, double right, double viewport, double expected)
    {
        Assert.Equal(expected, RowFit.BringIntoView(offset, left, right, viewport));
    }
}
