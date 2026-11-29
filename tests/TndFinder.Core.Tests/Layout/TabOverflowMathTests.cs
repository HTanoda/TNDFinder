using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class TabOverflowMathTests
{
    // 幅 100 のタブ 10 個、使える幅 430、間 2、「他 N」の幅 60 (1 行に 4 個: 4 × 100 + 3 × 2 = 406)
    private static readonly double[] Ten = Enumerable.Repeat(100.0, 10).ToArray();

    [Fact]
    public void Layout_maxRows_0_shows_every_tab()
    {
        var layout = TabOverflowMath.Layout(Ten, 430, 2, 0, 60, 0);

        Assert.Equal(Enumerable.Range(0, 10), layout.Visible);
        Assert.Equal(0, layout.HiddenCount);
    }

    [Fact]
    public void Layout_shows_every_tab_when_all_fit_in_maxRows()
    {
        // 3 行で 12 個まで入る
        var layout = TabOverflowMath.Layout(Ten, 430, 2, 3, 60, 0);

        Assert.Equal(Enumerable.Range(0, 10), layout.Visible);
        Assert.Equal(0, layout.HiddenCount);
    }

    [Fact]
    public void Layout_keeps_room_for_the_more_button_on_the_last_row()
    {
        // 1 行目 0〜3、2 行目は「他 N」の場所 (60 + 2) を空けて 3 個 (3 × 100 + 2 × 2 + 62 = 366 ≤ 430、4 個なら 468)
        var layout = TabOverflowMath.Layout(Ten, 430, 2, 2, 60, 0);

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, layout.Visible);
        Assert.Equal(3, layout.HiddenCount);
    }

    [Fact]
    public void Layout_puts_a_hidden_active_tab_in_the_last_visible_slot()
    {
        var layout = TabOverflowMath.Layout(Ten, 430, 2, 2, 60, 9);

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 9 }, layout.Visible);
        Assert.Equal(3, layout.HiddenCount);
    }

    [Fact]
    public void Layout_gives_a_tab_wider_than_the_row_a_row_of_its_own()
    {
        var layout = TabOverflowMath.Layout(new double[] { 500 }, 430, 2, 1, 60, 0);

        Assert.Equal(new[] { 0 }, layout.Visible);
        Assert.Equal(0, layout.HiddenCount);
    }

    [Fact]
    public void Layout_with_no_room_hides_every_tab()
    {
        var layout = TabOverflowMath.Layout(Ten, 0, 2, 3, 60, 0);

        Assert.Empty(layout.Visible);
        Assert.Equal(10, layout.HiddenCount);
    }

    [Fact]
    public void Layout_removes_tabs_from_the_end_until_a_wide_active_tab_fits()
    {
        // 2 行目は 100 + 100 + 100 (+ 62)。隠れる側のアクティブなタブは幅 250: 最後の 1 つ (6) と替えても 100 + 2 + 100 + 2 + 250 + 62 = 516 > 430 なので
        // 5 も外す (100 + 2 + 250 + 62 = 414)
        var widths = Ten.ToArray();
        widths[8] = 250;

        var layout = TabOverflowMath.Layout(widths, 430, 2, 2, 60, 8);

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 8 }, layout.Visible);
        Assert.Equal(4, layout.HiddenCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)] // 範囲の外 (widths.Count)
    public void Layout_without_an_active_tab_still_shows_the_first_tab_when_the_last_row_would_be_empty(int activeIndex)
    {
        // 1 行だけで、最初のタブ (400) と「他 N」(60) が並ばない: それでも最初のタブは出す (「他 N」だけにしない)
        var layout = TabOverflowMath.Layout(new double[] { 400, 100 }, 430, 0, 1, 60, activeIndex);

        Assert.Equal(new[] { 0 }, layout.Visible);
        Assert.Equal(1, layout.HiddenCount);
    }

    public static IEnumerable<object[]> Inputs() => new[]
    {
        // widths, available, gap, maxRows, moreWidth, activeIndex
        new object[] { new double[] { 400, 100 }, 430.0, 0.0, 1, 60.0, -1 },
        new object[] { new double[] { 400, 100 }, 430.0, 0.0, 1, 60.0, 1 },
        new object[] { new double[] { 500, 500, 500 }, 430.0, 2.0, 2, 60.0, 2 },
        new object[] { new double[] { 500, 500, 500 }, 430.0, 2.0, 1, 60.0, -1 },
        new object[] { new double[] { 100, 100, 100, 100, 100, 100, 100, 100, 100, 100 }, 430.0, 2.0, 2, 60.0, 9 },
        new object[] { new double[] { 100, 100, 100, 100, 100, 100, 100, 100, 100, 100 }, 430.0, 2.0, 1, 60.0, 99 },
        new object[] { new double[] { 50, 300, 20, 420, 10, 80 }, 300.0, 2.0, 2, 280.0, 3 },
        new object[] { new double[] { 50, 300, 20, 420, 10, 80 }, 50.0, 0.0, 3, 60.0, 0 },
        new object[] { new double[] { 30 }, 10.0, 2.0, 1, 60.0, 0 },
    };

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Layout_always_shows_something_without_duplicates_and_counts_every_tab(double[] widths, double available, double gap, int maxRows,
        double moreWidth, int activeIndex)
    {
        var layout = TabOverflowMath.Layout(widths, available, gap, maxRows, moreWidth, activeIndex);

        Assert.NotEmpty(layout.Visible);
        Assert.Equal(layout.Visible.Count, layout.Visible.Distinct().Count());
        Assert.All(layout.Visible, v => Assert.InRange(v, 0, widths.Length - 1));
        Assert.Equal(widths.Length, layout.Visible.Count + layout.HiddenCount);
    }

    [Fact]
    public void Layout_keeps_the_real_order_when_the_active_tab_is_visible()
    {
        var layout = TabOverflowMath.Layout(Ten, 430, 2, 2, 60, 5);

        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, layout.Visible);
        Assert.Equal(3, layout.HiddenCount);
    }

    // ---- Place (Task U-B: タブどうしの間 9 / 2) ----

    [Theory]
    [InlineData(9, 3)]
    [InlineData(2, 4)]
    public void Place_puts_the_gap_between_tabs_in_a_row(double gap, int perRow)
    {
        // 使える幅 420、幅 100: 間 9 なら 3 枚 (318。4 枚目まで入れると 427 > 420)、間 2 なら 4 枚 (406)
        var place = TabOverflowMath.Place(Ten, Enumerable.Range(0, 10).ToArray(), 420, gap, 0);

        Assert.Equal(Enumerable.Range(0, perRow).Select(i => i * (100 + gap)), place.X.Take(perRow));
        Assert.All(place.Row.Take(perRow), r => Assert.Equal(0, r));
        Assert.Equal(1, place.Row[perRow]);
        Assert.Equal(0, place.X[perRow]);
        Assert.Equal((int)Math.Ceiling(10.0 / perRow), place.Rows);
    }

    [Fact]
    public void Place_does_not_count_the_gap_after_the_last_tab_of_a_row()
    {
        // ちょうど 3 × 100 + 2 × 9 = 318 の幅に 3 枚入る (行の末尾のタブの後ろに間を足さない)
        var place = TabOverflowMath.Place(Ten, new[] { 0, 1, 2 }, 318, 9, 0);

        Assert.Equal(new[] { 0, 0, 0 }, place.Row);
        Assert.Equal(1, place.Rows);
    }

    [Fact]
    public void Place_stops_wrapping_on_the_last_allowed_row()
    {
        // 上限 2 行: 2 行目に入ったら、それ以上は折り返さない (幅の広いアクティブなタブを最後に回したとき)
        var place = TabOverflowMath.Place(new double[] { 100, 100, 100, 400 }, new[] { 0, 1, 2, 3 }, 430, 9, 2);

        Assert.Equal(new[] { 0, 0, 0, 1 }, place.Row);
        Assert.Equal(2, place.Rows);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(2)]
    public void Place_puts_the_more_button_one_gap_after_the_last_tab(double gap)
    {
        var place = TabOverflowMath.Place(Ten, new[] { 0, 1 }, 430, gap, 1);

        Assert.Equal(100 + gap + 100 + gap, place.MoreX);
    }

    [Fact]
    public void Place_puts_the_more_button_at_the_start_of_the_next_row_when_the_last_allowed_row_holds_no_tab()
    {
        // レビュー 4 の例: 使える幅 300、上限 3 行、タブはどれも 250 (4 枚。3 枚なら 3 行に全部入る)、「他 N」60、間 9。Layout は 2 枚を表示
        // (3 枚目は 250 + 9 + 60 > 300 で最後の行に入らない)。「他 N ▾」を 2 行目の 259 に置くと右端 319 で 19 はみ出す。3 行目の先頭 (0) に置く
        var widths = new double[] { 250, 250, 250, 250 };
        var layout = TabOverflowMath.Layout(widths, 300, 9, 3, 60, 0);
        Assert.Equal(new[] { 0, 1 }, layout.Visible);

        var place = TabOverflowMath.Place(widths, layout.Visible, 300, 9, 3);

        Assert.Equal(2, place.Rows);
        Assert.Equal(2, place.MoreRow);
        Assert.Equal(0, place.MoreX);
    }

    [Fact]
    public void Place_puts_the_more_button_on_the_last_row_when_that_row_holds_tabs()
    {
        var place = TabOverflowMath.Place(Ten, new[] { 0, 1, 2, 3, 4 }, 420, 9, 2);

        Assert.Equal(2, place.Rows);
        Assert.Equal(1, place.MoreRow);
        Assert.Equal(100 + 9 + 100 + 9, place.MoreX);
    }

    [Fact]
    public void Place_does_not_wrap_when_there_is_no_width()
    {
        // 使える幅 0 (ペインがほとんど無い): WrapPanel と同じく 1 行のまま (タブ 1 枚ごとに行を作らない)
        var place = TabOverflowMath.Place(new double[] { 0, 0, 0 }, new[] { 0, 1, 2 }, 0, 9, 0);

        Assert.Equal(1, place.Rows);
        Assert.Equal(new[] { 0, 0, 0 }, place.Row);
    }

    [Fact]
    public void Place_puts_no_gap_around_a_zero_width_item()
    {
        // 幅 0 の項目 (Collapsed の入れ物など) の前後に間を数えない: 100 + 9 + 100 = 209 (間を 2 回数えて 218 にしない)
        var place = TabOverflowMath.Place(new double[] { 100, 0, 100 }, new[] { 0, 1, 2 }, 420, 9, 0);

        Assert.Equal(new double[] { 0, 100, 109 }, place.X);
        Assert.Equal(209 + 9, place.MoreX);
    }

    [Fact]
    public void Layout_with_gap_9_hides_more_tabs_than_with_gap_2()
    {
        // 使える幅 420、3 行、「他 N」60: 間 2 なら 4 + 4 + 2 で 10 枚とも入る。間 9 なら 1 行に 3 枚で 4 行要るので、
        // 2 行 (6 枚) + 最後の行 3 枚 (3 × 100 + 2 × 9 + 間 9 + 60 = 387 ≤ 420。4 枚目は 496) = 9 枚、隠れた 1
        var wide = Enumerable.Repeat(100.0, 10).ToArray();

        Assert.Equal(0, TabOverflowMath.Layout(wide, 420, 2, 3, 60, 0).HiddenCount);
        Assert.Equal(1, TabOverflowMath.Layout(wide, 420, 9, 3, 60, 0).HiddenCount);
    }
}
