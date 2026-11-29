using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class PaneLayoutInferenceTests
{
    private static void AssertRatios(double[] expected, double[] actual, double tol = 0.001)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i], tol);
    }

    [Fact]
    public void Infer_Tablacus2x2_Group6()
    {
        // window1.xml Group 6 の順
        var rects = new[]
        {
            new PaneRect(0.5, 0.4984, 0.5, 0.5016),
            new PaneRect(0, 0, 0.5, 0.4984),
            new PaneRect(0.5, 0, 0.5, 0.4984),
            new PaneRect(0, 0.4984, 0.5, 0.5016),
        };
        var (layout, order) = PaneLayoutInference.Infer(rects);
        Assert.Equal(SplitKind.Grid2x2, layout.Kind);
        AssertRatios(new[] { 0.5, 0.4984 }, layout.Ratios);
        Assert.Equal(new[] { 1, 2, 3, 0 }, order);
    }

    [Fact]
    public void Infer_Tablacus2x2_UnevenColumns_Group8()
    {
        var rects = new[]
        {
            new PaneRect(0, 0.5, 0.4593, 0.5),
            new PaneRect(0.4593, 0, 0.5407, 0.5),
            new PaneRect(0.4593, 0.5, 0.5407, 0.5),
            new PaneRect(0, 0, 0.4593, 0.5),
        };
        var (layout, order) = PaneLayoutInference.Infer(rects);
        Assert.Equal(SplitKind.Grid2x2, layout.Kind);
        AssertRatios(new[] { 0.4593, 0.5 }, layout.Ratios);
        Assert.Equal(new[] { 3, 1, 0, 2 }, order);
    }

    [Fact]
    public void Infer_SinglePane_FullSize()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[] { new PaneRect(0, 0, 1, 1) });
        Assert.Equal(SplitKind.Single, layout.Kind);
        Assert.Empty(layout.Ratios);
        Assert.Equal(new[] { 0 }, order);
    }

    [Fact]
    public void Infer_TwoColumns()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0, 0.4, 1),
            new PaneRect(0.4, 0, 0.6, 1),
        });
        Assert.Equal(SplitKind.Cols2, layout.Kind);
        AssertRatios(new[] { 0.4 }, layout.Ratios);
        Assert.Equal(new[] { 0, 1 }, order);
    }

    [Fact]
    public void Infer_Overlapping_FallsBackToSingle()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0, 0.6, 1),
            new PaneRect(0.4, 0, 0.6, 1),
        });
        Assert.Equal(SplitKind.Single, layout.Kind);
        Assert.Empty(layout.Ratios);
        Assert.Equal(new[] { 0, 1 }, order);
    }

    [Fact]
    public void Infer_Gap_FallsBackToSingle()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0, 0.4, 1),
            new PaneRect(0.5, 0, 0.5, 1),
        });
        Assert.Equal(SplitKind.Single, layout.Kind);
        Assert.Equal(new[] { 0, 1 }, order);
    }

    [Fact]
    public void Infer_Empty_ReturnsSingleWithEmptyOrder()
    {
        var (layout, order) = PaneLayoutInference.Infer(Array.Empty<PaneRect>());
        Assert.Equal(SplitKind.Single, layout.Kind);
        Assert.Empty(order);
    }

    [Fact]
    public void Infer_TwoRows_Reversed()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0.3, 1, 0.7),
            new PaneRect(0, 0, 1, 0.3),
        });
        Assert.Equal(SplitKind.Rows2, layout.Kind);
        AssertRatios(new[] { 0.3 }, layout.Ratios);
        Assert.Equal(new[] { 1, 0 }, order);
    }

    [Fact]
    public void Infer_ThreeColumns()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0.7, 0, 0.3, 1),
            new PaneRect(0, 0, 0.25, 1),
            new PaneRect(0.25, 0, 0.45, 1),
        });
        Assert.Equal(SplitKind.Cols3, layout.Kind);
        AssertRatios(new[] { 0.25, 0.7 }, layout.Ratios);
        Assert.Equal(new[] { 1, 2, 0 }, order);
    }

    [Fact]
    public void Infer_Left1Right2()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0.4, 0.6, 0.6, 0.4),
            new PaneRect(0, 0, 0.4, 1),
            new PaneRect(0.4, 0, 0.6, 0.6),
        });
        Assert.Equal(SplitKind.Left1Right2, layout.Kind);
        AssertRatios(new[] { 0.4, 0.6 }, layout.Ratios);
        Assert.Equal(new[] { 1, 2, 0 }, order);
    }

    [Fact]
    public void Infer_Top2Bottom1()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0.55, 1, 0.45),
            new PaneRect(0.3, 0, 0.7, 0.55),
            new PaneRect(0, 0, 0.3, 0.55),
        });
        Assert.Equal(SplitKind.Top2Bottom1, layout.Kind);
        AssertRatios(new[] { 0.55, 0.3 }, layout.Ratios);
        Assert.Equal(new[] { 2, 1, 0 }, order);
    }

    [Fact]
    public void Infer_Grid2x3()
    {
        double[] cols = { 0, 0.3, 0.6, 1 };
        double[] rows = { 0, 0.5, 1 };
        var rects = new List<PaneRect>();
        for (int r = 1; r >= 0; r--)
            for (int c = 0; c < 3; c++)
                rects.Add(new PaneRect(cols[c], rows[r], cols[c + 1] - cols[c], rows[r + 1] - rows[r]));
        var (layout, order) = PaneLayoutInference.Infer(rects);
        Assert.Equal(SplitKind.Grid2x3, layout.Kind);
        AssertRatios(new[] { 0.3, 0.6, 0.5 }, layout.Ratios);
        Assert.Equal(new[] { 3, 4, 5, 0, 1, 2 }, order);
    }

    [Fact]
    public void Infer_FivePanes_FallsBackToSingle()
    {
        var (layout, order) = PaneLayoutInference.Infer(new[]
        {
            new PaneRect(0, 0, 0.2, 1),
            new PaneRect(0.2, 0, 0.2, 1),
            new PaneRect(0.4, 0, 0.2, 1),
            new PaneRect(0.6, 0, 0.2, 1),
            new PaneRect(0.8, 0, 0.2, 1),
        });
        Assert.Equal(SplitKind.Single, layout.Kind);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, order);
    }
}
