using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class TabSeparatorMathTests
{
    // 幅 100 のタブを間 9 で並べた 1 行 (上端 0)。i 番目の左端 = 109 i
    private static TabCell Cell(int i, double top = 0, double width = 100, double gap = 9) => new(i * (width + gap), i * (width + gap) + width, top);

    private static TabCell[] Row(int count, double top = 0) => Enumerable.Range(0, count).Select(i => Cell(i, top)).ToArray();

    [Fact]
    public void Gap_is_9_with_lines_and_2_without()
    {
        Assert.Equal(9, TabSeparatorMath.Gap(true));
        Assert.Equal(2, TabSeparatorMath.Gap(false));
    }

    [Fact]
    public void Lines_between_every_neighbour_in_the_same_row()
    {
        var lines = TabSeparatorMath.Lines(Row(4), activeIndex: -1, hoverIndex: -1, enabled: true);

        Assert.Equal(new[] { 0, 1, 2 }, lines);
    }

    [Fact]
    public void Lines_are_centred_in_the_gap()
    {
        var cells = Row(2);

        Assert.Equal(104.5, TabSeparatorMath.CenterX(cells[0], cells[1]));
    }

    [Theory]
    [InlineData(0, new[] { 1, 2, 3 })]
    [InlineData(2, new[] { 0, 3 })]
    [InlineData(4, new[] { 0, 1, 2 })]
    public void No_line_on_either_side_of_the_selected_tab(int active, int[] expected)
    {
        var lines = TabSeparatorMath.Lines(Row(5), activeIndex: active, hoverIndex: -1, enabled: true);

        Assert.Equal(expected, lines);
    }

    [Fact]
    public void No_line_on_either_side_of_the_hovered_tab()
    {
        var lines = TabSeparatorMath.Lines(Row(5), activeIndex: -1, hoverIndex: 2, enabled: true);

        Assert.Equal(new[] { 0, 3 }, lines);
    }

    [Fact]
    public void Selected_and_hovered_tabs_side_by_side_remove_three_lines()
    {
        var lines = TabSeparatorMath.Lines(Row(6), activeIndex: 2, hoverIndex: 3, enabled: true);

        Assert.Equal(new[] { 0, 4 }, lines);
    }

    [Fact]
    public void No_line_at_the_end_of_a_row_or_the_start_of_the_next()
    {
        // 1 行目に 3 枚、2 行目 (上端 28) に 2 枚: 1 行目の末尾 (2) と 2 行目の先頭 (3) の間には線を出さない
        var cells = Row(3).Concat(new[] { Cell(0, 28), Cell(1, 28) }).ToArray();

        var lines = TabSeparatorMath.Lines(cells, activeIndex: -1, hoverIndex: -1, enabled: true);

        Assert.Equal(new[] { 0, 1, 3 }, lines);
    }

    [Fact]
    public void No_line_between_the_last_tab_and_the_more_button()
    {
        var more = new TabCell(3 * 109, 3 * 109 + 50, 0, IsMore: true);
        var cells = Row(3).Append(more).ToArray();

        var lines = TabSeparatorMath.Lines(cells, activeIndex: -1, hoverIndex: -1, enabled: true);

        Assert.Equal(new[] { 0, 1 }, lines);
    }

    [Fact]
    public void A_single_tab_has_no_line()
    {
        Assert.Empty(TabSeparatorMath.Lines(Row(1), activeIndex: -1, hoverIndex: -1, enabled: true));
        Assert.Empty(TabSeparatorMath.Lines(Array.Empty<TabCell>(), activeIndex: -1, hoverIndex: -1, enabled: true));
    }

    [Fact]
    public void No_line_when_the_setting_is_off()
    {
        Assert.Empty(TabSeparatorMath.Lines(Row(5), activeIndex: -1, hoverIndex: -1, enabled: false));
    }

    [Fact]
    public void Active_tab_moved_to_the_end_of_the_last_row_follows_the_display_order()
    {
        // 行の数の上限でアクティブなタブ (元の並びの 9 番) を最後の行の最後に回した: 表示の順の枠で判定する (元の並びの番号は使わない)
        var cells = Row(3);

        var lines = TabSeparatorMath.Lines(cells, activeIndex: 2, hoverIndex: -1, enabled: true);

        Assert.Equal(new[] { 0 }, lines);
    }
}
