using TndFinder.Core.Input;
using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Input;

/// <summary>矩形選択の計算 (<see cref="MarqueeMath"/>、ui-refresh Task 10、設計書 5.10)。</summary>
public sealed class MarqueeMathTests
{
    // ---- RowRange: 行 i は [i × h, (i + 1) × h) ----

    [Theory]
    [InlineData(0, 0, 0, 0)]        // 高さ 0 の区間はその点を含む行
    [InlineData(27.9, 28, 0, 1)]    // 28 は行 1 の始まり
    [InlineData(28, 56, 1, 2)]
    [InlineData(100, 30, 1, 3)]     // 順不同
    [InlineData(-50, 10, 0, 0)]     // 上にはみ出した分は切る
    [InlineData(250, 999, 8, 9)]    // 下にはみ出した分は切る
    public void RowRange_RowsTouched(double y1, double y2, int first, int last)
    {
        Assert.Equal((first, last), MarqueeMath.RowRange(y1, y2, 28, 10));
    }

    [Theory]
    [InlineData(300, 400, 28, 10)]  // 全部が最後の行より下
    [InlineData(-50, -10, 28, 10)]  // 全部が先頭の行より上
    [InlineData(0, 10, 28, 0)]      // 行が無い
    [InlineData(0, 10, 0, 10)]      // 行の高さが 0
    [InlineData(0, 10, -1, 10)]
    public void RowRange_NothingTouched_IsNull(double y1, double y2, double rowHeight, int count)
    {
        Assert.Null(MarqueeMath.RowRange(y1, y2, rowHeight, count));
    }

    [Fact]
    public void RowRange_EndExactlyAtLastRowBottom_IsOutside()
    {
        // 行 9 は [252, 280)。280 ちょうどは行の外なので、区間 [280, 290] は何にも触れない
        Assert.Null(MarqueeMath.RowRange(280, 290, 28, 10));
        Assert.Equal((9, 9), MarqueeMath.RowRange(279.9, 290, 28, 10));
    }

    // ---- Compose ----

    [Fact]
    public void Compose_Replace_IsTheRangeOnly()
    {
        Assert.Equal(new[] { 4, 5, 6 }, Sorted(MarqueeMath.Compose(new[] { 1, 5 }, (4, 6), MarqueeMode.Replace)));
    }

    [Fact]
    public void Compose_Add_IsTheUnion()
    {
        Assert.Equal(new[] { 1, 4, 5, 6 }, Sorted(MarqueeMath.Compose(new[] { 1, 5 }, (4, 6), MarqueeMode.Add)));
    }

    [Fact]
    public void Compose_Toggle_IsTheSymmetricDifference()
    {
        Assert.Equal(new[] { 1, 4, 6 }, Sorted(MarqueeMath.Compose(new[] { 1, 5 }, (4, 6), MarqueeMode.Toggle)));
    }

    [Fact]
    public void Compose_NoRange_ReplaceIsEmpty_ToggleKeepsInitial()
    {
        Assert.Empty(MarqueeMath.Compose(new[] { 1, 5 }, null, MarqueeMode.Replace));
        Assert.Equal(new[] { 1, 5 }, Sorted(MarqueeMath.Compose(new[] { 1, 5 }, null, MarqueeMode.Toggle)));
        Assert.Equal(new[] { 1, 5 }, Sorted(MarqueeMath.Compose(new[] { 1, 5 }, null, MarqueeMode.Add)));
    }

    [Fact]
    public void Compose_TouchedSet_SameRulesAsRange()
    {
        // アイコン表示: 触れた項目は番号の範囲にならない (折り返しの 2 次元)
        var touched = new[] { 0, 3, 5 };
        Assert.Equal(new[] { 0, 3, 5 }, Sorted(MarqueeMath.ComposeTouched(new[] { 1, 5 }, touched, MarqueeMode.Replace)));
        Assert.Equal(new[] { 0, 1, 3, 5 }, Sorted(MarqueeMath.ComposeTouched(new[] { 1, 5 }, touched, MarqueeMode.Add)));
        Assert.Equal(new[] { 0, 1, 3 }, Sorted(MarqueeMath.ComposeTouched(new[] { 1, 5 }, touched, MarqueeMode.Toggle)));
    }

    // ---- StartsMarquee (設計書 5.10 の「始まる場所」) ----

    [Fact]
    public void StartsMarquee_NoRowUnderPointer_Starts()
    {
        // 最後の行より下 (アイコン表示では項目の無い所)
        Assert.True(MarqueeMath.StartsMarquee(onRow: false, onNameContent: false, inNameColumn: false, rightOfColumns: false));
    }

    [Fact]
    public void StartsMarquee_RightOfLastColumn_Starts()
    {
        Assert.True(MarqueeMath.StartsMarquee(onRow: true, onNameContent: false, inNameColumn: false, rightOfColumns: true));
    }

    [Fact]
    public void StartsMarquee_NameColumnRightOfTheName_Starts()
    {
        Assert.True(MarqueeMath.StartsMarquee(onRow: true, onNameContent: false, inNameColumn: true, rightOfColumns: false));
    }

    [Fact]
    public void StartsMarquee_OnTheNameText_IsDragAndDrop()
    {
        Assert.False(MarqueeMath.StartsMarquee(onRow: true, onNameContent: true, inNameColumn: true, rightOfColumns: false));
    }

    [Fact]
    public void StartsMarquee_OnTheModifiedColumn_IsDragAndDrop()
    {
        // 更新日時・種類・サイズの列は、文字の無い所でもドラッグ & ドロップ
        Assert.False(MarqueeMath.StartsMarquee(onRow: true, onNameContent: false, inNameColumn: false, rightOfColumns: false));
    }

    // ---- IsEmptyCell (L07: 文字が空のセルの右クリックは「何もない所」) ----

    [Fact]
    public void IsEmptyCell_SizeColumn_EmptyText_True()
    {
        Assert.True(MarqueeMath.IsEmptyCell(onRow: true, details: true, ListingColumns.Size, ""));
        Assert.True(MarqueeMath.IsEmptyCell(onRow: true, details: true, ListingColumns.Size, null));
    }

    [Fact]
    public void IsEmptyCell_SizeColumn_WithText_False()
    {
        Assert.False(MarqueeMath.IsEmptyCell(onRow: true, details: true, ListingColumns.Size, "12 KB"));
    }

    [Fact]
    public void IsEmptyCell_NameColumn_False()
    {
        Assert.False(MarqueeMath.IsEmptyCell(onRow: true, details: true, ListingColumns.Name, ""));
    }

    [Fact]
    public void IsEmptyCell_NotDetails_False()
    {
        Assert.False(MarqueeMath.IsEmptyCell(onRow: true, details: false, ListingColumns.Size, ""));
    }

    [Fact]
    public void IsEmptyCell_OffRow_False()
    {
        Assert.False(MarqueeMath.IsEmptyCell(onRow: false, details: true, ListingColumns.Size, ""));
    }

    [Fact]
    public void IsEmptyCell_NoColumn_False()
    {
        Assert.False(MarqueeMath.IsEmptyCell(onRow: true, details: true, null, ""));
    }

    [Theory]
    [InlineData(ListingColumns.Modified)]
    [InlineData(ListingColumns.Type)]
    public void IsEmptyCell_TypeAndModifiedColumns_EmptyText_True(string column)
    {
        Assert.True(MarqueeMath.IsEmptyCell(onRow: true, details: true, column, ""));
        Assert.False(MarqueeMath.IsEmptyCell(onRow: true, details: true, column, "x"));
    }

    // ---- AutoScrollStep: 端を越えた距離に比例 (半分)、最小 2、上限 8 行 ----

    [Theory]
    [InlineData(200, 0)]      // 中
    [InlineData(0, 0)]        // 上端ちょうど
    [InlineData(400, 0)]      // 下端ちょうど
    [InlineData(-10, -5)]     // 上へ 10 越えた
    [InlineData(410, 5)]      // 下へ 10 越えた
    [InlineData(401, 2)]      // 越えた距離が小さくても 2
    [InlineData(-1, -2)]
    [InlineData(1400, 224)]   // 上限 8 行 (8 × 28)
    public void AutoScrollStep_ProportionalAndCapped(double pointerY, double expected)
    {
        Assert.Equal(expected, MarqueeMath.AutoScrollStep(pointerY, 400, 28), 6);
    }

    /// <summary>V01: 名前が短くても、名前の列の左から 200 までは名前の上。長い名前は文字の幅まで。列の右の端は超えない。文字より左は名前の上でない (今までどおり)。</summary>
    [Theory]
    [InlineData(150, 60, -30, 340, true)]   // 短い名前: 文字の右 90 でも、列の左から 180 なので名前の上 (直す前は何も無い所)
    [InlineData(169, 60, -30, 340, true)]   // 列の左から 199
    [InlineData(171, 60, -30, 340, false)]  // 列の左から 201: 何も無い所
    [InlineData(250, 280, -30, 340, true)]  // 長い名前: 文字の幅まで
    [InlineData(290, 280, -30, 340, false)]
    [InlineData(100, 60, -30, 120, false)]  // 列が 120 と狭い: 列の右の端 (文字から 90) まで
    [InlineData(89.5, 60, -30, 120, true)]
    [InlineData(90, 60, -30, 120, false)]   // 列の右の端ちょうどは、隣の列
    [InlineData(-5, 60, -30, 340, false)]   // 文字より左 (アイコン)
    public void OnNameText_counts_at_least_200_from_the_column_left(double x, double textWidth, double columnLeft, double columnWidth, bool expected) =>
        Assert.Equal(expected, MarqueeMath.OnNameText(x, textWidth, columnLeft, columnWidth));

    [Fact]
    public void OnNameText_without_a_column_is_the_text_width() =>
        Assert.False(MarqueeMath.OnNameText(100, 60, null, 0));

    private static int[] Sorted(IReadOnlyCollection<int> set) => set.OrderBy(i => i).ToArray();
}
