using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class CardEdgeMathTests
{
    // ui-refresh Task 5: the edge keeps the totals of feedback-1 Task 9 (2 / 2 / 3 / 4 device px at 100 / 125 / 150 / 175 %).
    // The inner ring is the 1-DIP stroke of an inactive pane (1 / 1 / 2 / 2), the outer ring the remainder (1 / 1 / 1 / 2).
    // 200 % and 250 % follow the same rule (round half to even, like WPF): total 4 and 5, inner 2 and 2.
    [Theory]
    [InlineData(1.0, 1, 1)]
    [InlineData(1.25, 1, 1)]
    [InlineData(1.5, 1, 2)]
    [InlineData(1.75, 2, 2)]
    [InlineData(2.0, 2, 2)]
    [InlineData(2.5, 3, 2)]
    public void EdgePx_KnownScales(double scale, int outer, int inner)
    {
        var e = CardEdgeMath.EdgePx(scale);

        Assert.Equal(outer, e.OuterPx);
        Assert.Equal(inner, e.InnerPx);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.25)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    public void EdgePx_TotalIsTwoDipRounded_InnerIsOneDipRounded_BothAtLeastOne(double scale)
    {
        var e = CardEdgeMath.EdgePx(scale);

        Assert.Equal(Math.Max(2, (int)Math.Round(2 * scale)), e.OuterPx + e.InnerPx);
        Assert.Equal(Math.Max(1, (int)Math.Round(scale)), e.InnerPx);
        Assert.True(e.OuterPx >= 1, $"{scale}: the outer ring is gone");
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void EdgePx_BadScale_TreatedAs100Percent(double scale)
    {
        Assert.Equal((1, 1), CardEdgeMath.EdgePx(scale));
    }
}
