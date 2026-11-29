using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class PaneLayoutTests
{
    [Fact]
    public void PaneCount_AllKinds()
    {
        Assert.Equal(1, PaneLayout.PaneCount(SplitKind.Single));
        Assert.Equal(2, PaneLayout.PaneCount(SplitKind.Cols2));
        Assert.Equal(2, PaneLayout.PaneCount(SplitKind.Rows2));
        Assert.Equal(4, PaneLayout.PaneCount(SplitKind.Grid2x2));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Cols3));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Rows3));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Left1Right2));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Left2Right1));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Top1Bottom2));
        Assert.Equal(3, PaneLayout.PaneCount(SplitKind.Top2Bottom1));
        Assert.Equal(6, PaneLayout.PaneCount(SplitKind.Grid2x3));
        Assert.Equal(6, PaneLayout.PaneCount(SplitKind.Grid3x2));
    }

    [Theory]
    [InlineData(SplitKind.Single, new double[0])]
    [InlineData(SplitKind.Cols2, new[] { 0.5 })]
    [InlineData(SplitKind.Rows2, new[] { 0.5 })]
    [InlineData(SplitKind.Grid2x2, new[] { 0.5, 0.5 })]
    [InlineData(SplitKind.Cols3, new[] { 1.0 / 3, 2.0 / 3 })]
    [InlineData(SplitKind.Rows3, new[] { 1.0 / 3, 2.0 / 3 })]
    [InlineData(SplitKind.Left1Right2, new[] { 0.5, 0.5 })]
    [InlineData(SplitKind.Left2Right1, new[] { 0.5, 0.5 })]
    [InlineData(SplitKind.Top1Bottom2, new[] { 0.5, 0.5 })]
    [InlineData(SplitKind.Top2Bottom1, new[] { 0.5, 0.5 })]
    [InlineData(SplitKind.Grid2x3, new[] { 1.0 / 3, 2.0 / 3, 0.5 })]
    [InlineData(SplitKind.Grid3x2, new[] { 1.0 / 3, 2.0 / 3, 0.5 })]
    public void Default_IsEqualSplit(SplitKind kind, double[] expected)
    {
        var layout = PaneLayout.Default(kind);
        Assert.Equal(kind, layout.Kind);
        Assert.Equal(expected.Length, layout.Ratios.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], layout.Ratios[i], 1e-9);
    }

    [Fact]
    public void Default_ReturnsIndependentArrays()
    {
        var a = PaneLayout.Default(SplitKind.Cols2);
        a.Ratios[0] = 0.9;
        Assert.Equal(0.5, PaneLayout.Default(SplitKind.Cols2).Ratios[0], 1e-9);
    }
}
