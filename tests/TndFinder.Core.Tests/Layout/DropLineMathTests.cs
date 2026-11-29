using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class DropLineMathTests
{
    // 幅 100・高さ 26 のタブを、間 gap で 1 行に count 枚 (上端 top)
    private static List<LayoutRect> Row(int count, double gap, double top = 0) =>
        Enumerable.Range(0, count).Select(i => new LayoutRect(i * (100 + gap), top, 100, 26)).ToList();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_line_before_a_tab_is_centred_in_the_gap_for_the_setting(bool separators)
    {
        var gap = TabSeparatorMath.Gap(separators);
        var rects = Row(3, gap);

        var (x, top, height) = DropLineMath.IndicatorAt(rects, 1, after: false, gap);

        // 線 (幅 2) の中心が 0 番の右端と 1 番の左端の中央
        var center = (rects[0].X + rects[0].Width + rects[1].X) / 2;
        Assert.Equal(center, x + DropLineMath.IndicatorWidth / 2, 6);
        Assert.Equal(0, top);
        Assert.Equal(26, height);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_line_after_the_last_tab_of_a_row_is_where_the_next_gap_would_be(bool separators)
    {
        var gap = TabSeparatorMath.Gap(separators);
        var rects = Row(3, gap);

        var (x, _, _) = DropLineMath.IndicatorFor(rects, 3, gap);

        Assert.Equal(rects[2].X + 100 + gap / 2, x + DropLineMath.IndicatorWidth / 2, 6);
    }

    [Fact]
    public void With_gap_9_the_line_stays_inside_the_gap()
    {
        var rects = Row(2, 9);

        var (x, _, _) = DropLineMath.IndicatorAt(rects, 1, after: false, 9);

        Assert.True(x >= rects[0].X + rects[0].Width && x + DropLineMath.IndicatorWidth <= rects[1].X, $"線 {x}〜{x + 2} は隙間 100〜109 の中");
        Assert.Equal(103.5, x, 6);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(2)]
    public void Hit_decides_by_the_tab_centre_whatever_the_gap(double gap)
    {
        var rects = Row(3, gap);
        var mid1 = rects[1].X + 50;

        Assert.Equal((1, 1, false), DropLineMath.Hit(rects, mid1 - 0.1, 13));
        Assert.Equal((2, 2, false), DropLineMath.Hit(rects, mid1 + 0.1, 13));
        // 隙間の中 (1 番の右端と 2 番の左端の間) は 2 番の前
        Assert.Equal((2, 2, false), DropLineMath.Hit(rects, rects[1].X + 100 + gap / 2, 13));
        // 行の末尾 (最後のタブの中央より右): 最後のタブの右
        Assert.Equal((3, 2, true), DropLineMath.Hit(rects, rects[2].X + 90, 13));
    }

    [Fact]
    public void Hit_picks_the_row_under_the_point()
    {
        var rects = Row(2, 9).Concat(Row(2, 9, top: 28)).ToList();

        Assert.Equal((2, 2, false), DropLineMath.Hit(rects, 10, 40));
        Assert.Equal((4, 3, true), DropLineMath.Hit(rects, 200, 200));
        Assert.Equal((0, 0, false), DropLineMath.Hit(rects, 10, -50));
    }
}
