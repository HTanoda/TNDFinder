using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class SplitGridMathTests
{
    private const double Eps = 1e-6;

    private static void AssertRect(LayoutRect actual, double x, double y, double w, double h)
    {
        Assert.Equal(x, actual.X, 6);
        Assert.Equal(y, actual.Y, 6);
        Assert.Equal(w, actual.Width, 6);
        Assert.Equal(h, actual.Height, 6);
    }

    [Fact]
    public void Cells_Grid2x2_FourRects()
    {
        var cells = SplitGridMath.Cells(SplitKind.Grid2x2, new[] { 0.25, 0.6 }, new LayoutSize(800, 500));

        Assert.Equal(4, cells.Count);
        AssertRect(cells[0], 0, 0, 200, 300);
        AssertRect(cells[1], 200, 0, 600, 300);
        AssertRect(cells[2], 0, 300, 200, 200);
        AssertRect(cells[3], 200, 300, 600, 200);
    }

    [Fact]
    public void Cells_Grid2x2_OrderIsRowMajor()
    {
        var cells = SplitGridMath.Cells(SplitKind.Grid2x2, new[] { 0.5, 0.5 }, new LayoutSize(100, 100));

        // 1 番目 (0 始まり) は右上
        Assert.True(cells[1].X > 0);
        Assert.Equal(0, cells[1].Y, 6);
        // 2 番目は左下
        Assert.Equal(0, cells[2].X, 6);
        Assert.True(cells[2].Y > 0);
    }

    [Fact]
    public void Cells_Left1Right2()
    {
        var cells = SplitGridMath.Cells(SplitKind.Left1Right2, new[] { 0.4, 0.3 }, new LayoutSize(1000, 600));

        Assert.Equal(3, cells.Count);
        AssertRect(cells[0], 0, 0, 400, 600);     // 左 (縦いっぱい)
        AssertRect(cells[1], 400, 0, 600, 180);   // 右上
        AssertRect(cells[2], 400, 180, 600, 420); // 右下
    }

    [Fact]
    public void Cells_Left2Right1_And_Top1Bottom2_FollowImportOrder()
    {
        var l2r1 = SplitGridMath.Cells(SplitKind.Left2Right1, new[] { 0.5, 0.5 }, new LayoutSize(100, 100));
        AssertRect(l2r1[0], 0, 0, 50, 50);    // 左上
        AssertRect(l2r1[1], 50, 0, 50, 100);  // 右 (縦いっぱい)
        AssertRect(l2r1[2], 0, 50, 50, 50);   // 左下

        var t1b2 = SplitGridMath.Cells(SplitKind.Top1Bottom2, new[] { 0.5, 0.5 }, new LayoutSize(100, 100));
        AssertRect(t1b2[0], 0, 0, 100, 50);   // 上 (横いっぱい)
        AssertRect(t1b2[1], 0, 50, 50, 50);   // 左下
        AssertRect(t1b2[2], 50, 50, 50, 50);  // 右下
    }

    [Theory]
    [InlineData(-1.0, 0.1)]
    [InlineData(0.05, 0.1)]
    [InlineData(0.95, 0.9)]
    [InlineData(2.0, 0.9)]
    [InlineData(0.42, 0.42)]
    public void WithSplitterMoved_Clamps(double requested, double expected)
    {
        var ratios = new[] { 0.5 };

        var moved = SplitGridMath.WithSplitterMoved(SplitKind.Cols2, ratios, 0, requested);

        Assert.Equal(expected, moved[0], 6);
        Assert.Equal(0.5, ratios[0]); // 元の配列は変えない
    }

    [Fact]
    public void WithSplitterMoved_KeepsOrderOfSplitsOnSameAxis()
    {
        var ratios = new[] { 1.0 / 3, 2.0 / 3 };

        var moved = SplitGridMath.WithSplitterMoved(SplitKind.Cols3, ratios, 0, 0.8);

        Assert.True(moved[0] <= moved[1] - 0.1 + Eps, $"{moved[0]} vs {moved[1]}");
        Assert.Equal(2.0 / 3, moved[1], 6);
    }

    [Fact]
    public void WithSplitterMoved_NonFiniteIsIgnored()
    {
        var moved = SplitGridMath.WithSplitterMoved(SplitKind.Cols2, new[] { 0.5 }, 0, double.NaN);

        Assert.Equal(0.5, moved[0], 6);
    }

    [Fact]
    public void Splitters_MatchRatioCountAndAxes()
    {
        foreach (var kind in Enum.GetValues<SplitKind>())
        {
            var splitters = SplitGridMath.Splitters(kind);
            Assert.Equal(PaneLayout.Default(kind).Ratios.Length, splitters.Length);
            Assert.Equal(Enumerable.Range(0, splitters.Length), splitters.Select(s => s.RatioIndex));
        }

        Assert.Equal(new[] { (0, true), (1, false) }, SplitGridMath.Splitters(SplitKind.Grid2x2));
        Assert.Equal(new[] { (0, false), (1, true) }, SplitGridMath.Splitters(SplitKind.Top1Bottom2));
        Assert.Equal(new[] { (0, false), (1, false), (2, true) }, SplitGridMath.Splitters(SplitKind.Grid3x2));
    }

    [Fact]
    public void SplitterBounds_Left1Right2_RowSplitterSpansRightColumnOnly()
    {
        var bounds = SplitGridMath.SplitterBounds(SplitKind.Left1Right2, new[] { 0.4, 0.3 }, new LayoutSize(1000, 600), 6);

        AssertRect(bounds[0], 397, 0, 6, 600);
        AssertRect(bounds[1], 400, 177, 600, 6);
    }

    [Fact]
    public void Cells_AllKinds_CoverWithoutOverlap()
    {
        var size = new LayoutSize(1234, 567);
        foreach (var kind in Enum.GetValues<SplitKind>())
        {
            var layout = PaneLayout.Default(kind);
            var cells = SplitGridMath.Cells(kind, layout.Ratios, size);

            Assert.Equal(PaneLayout.PaneCount(kind), cells.Count);
            Assert.Equal(size.Width * size.Height, cells.Sum(c => c.Width * c.Height), 6);
            for (var i = 0; i < cells.Count; i++)
            {
                var a = cells[i];
                Assert.True(a.X >= -Eps && a.Y >= -Eps && a.X + a.Width <= size.Width + Eps && a.Y + a.Height <= size.Height + Eps,
                    $"{kind} cell {i} outside");
                for (var j = i + 1; j < cells.Count; j++)
                {
                    var b = cells[j];
                    var ox = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                    var oy = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                    Assert.False(ox > Eps && oy > Eps, $"{kind} cells {i} and {j} overlap");
                }
            }
        }
    }

    [Fact]
    public void Cells_WrongRatioCount_FallsBackToDefault()
    {
        var cells = SplitGridMath.Cells(SplitKind.Cols2, Array.Empty<double>(), new LayoutSize(100, 10));

        AssertRect(cells[0], 0, 0, 50, 10);
        AssertRect(cells[1], 50, 0, 50, 10);
    }
}
