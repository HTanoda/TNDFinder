using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class TabHitMathTests
{
    // 幅 100・高さ 26 のタブを間 gap で 1 行に count 枚 (上端 top)。行の間は 2 (次の行の上端 = 28)
    private static List<LayoutRect> Row(int count, double gap, double top = 0) =>
        Enumerable.Range(0, count).Select(i => new LayoutRect(i * (100 + gap), top, 100, 26)).ToList();

    [Theory]
    [InlineData(9)]
    [InlineData(2)]
    public void Inside_a_tab_hits_that_tab(double gap)
    {
        var tabs = Row(3, gap);

        Assert.Equal(1, TabHitMath.TabAt(tabs, 100 + gap + 50, 13));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(2)]
    public void The_left_half_of_a_gap_hits_the_left_tab_and_the_right_half_the_right_tab(double gap)
    {
        var tabs = Row(3, gap);
        var gapLeft = tabs[0].X + tabs[0].Width;

        Assert.Equal(0, TabHitMath.TabAt(tabs, gapLeft, 13));
        Assert.Equal(0, TabHitMath.TabAt(tabs, gapLeft + gap / 2 - 0.01, 13));
        Assert.Equal(1, TabHitMath.TabAt(tabs, gapLeft + gap / 2, 13));
        Assert.Equal(1, TabHitMath.TabAt(tabs, tabs[1].X - 0.01, 13));
    }

    [Fact]
    public void Left_of_the_first_tab_and_right_of_the_last_tab_of_a_row_are_background()
    {
        var tabs = Row(3, 9, top: 0).Concat(Row(2, 9, top: 28)).ToList();

        Assert.Equal(-1, TabHitMath.TabAt(tabs, -3, 13));
        // 1 行目の最後のタブの右 (次の枠は次の行の先頭: 隣ではない)
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 2 * 109 + 100 + 4, 13));
        Assert.Equal(-1, TabHitMath.TabAt(tabs, -3, 41));
        // 2 行目の最後のタブの右 (「他 N ▾」が置かれる所との間も同じ)
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 109 + 100 + 4, 41));
    }

    [Fact]
    public void Between_rows_is_background_even_under_a_gap()
    {
        var tabs = Row(3, 9, top: 0).Concat(Row(3, 9, top: 28)).ToList();

        // 1 行目の下端 26 と 2 行目の上端 28 の間、横は間の中
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 104, 27));
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 50, 27));
        Assert.Equal(3, TabHitMath.TabAt(tabs, 50, 28));
        Assert.Equal(4, TabHitMath.TabAt(tabs, 106, 41));
    }

    [Fact]
    public void A_single_tab_has_no_gap()
    {
        var tabs = Row(1, 9);

        Assert.Equal(0, TabHitMath.TabAt(tabs, 50, 13));
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 104, 13));
        Assert.Equal(-1, TabHitMath.TabAt(Array.Empty<LayoutRect>(), 0, 0));
    }

    [Fact]
    public void Above_and_below_the_tabs_is_background()
    {
        var tabs = Row(2, 9, top: 1);

        Assert.Equal(-1, TabHitMath.TabAt(tabs, 104, 0.5));
        Assert.Equal(-1, TabHitMath.TabAt(tabs, 104, 27));
        Assert.Equal(0, TabHitMath.TabAt(tabs, 103, 1));
    }
}
