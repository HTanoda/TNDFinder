using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class TreeFollowMathTests
{
    [Theory]
    // 行の全体が収まる: 動かさない (浅い階層で祖先の山形を切らない)
    [InlineData(50, 200, 256, 0)]
    // 深い: 名前の右端が見える所まで (縦棒の左の余白の上限 202 より手前で止まる)
    [InlineData(210, 420, 256, 164)]
    // 名前が長い: 縦棒の左に 8 を残した所で止まる (名前の右端は切れる)
    [InlineData(100, 900, 256, 92)]
    [InlineData(300, 380, 256, 124)]
    // 縦棒が左端の近く: 余白 8 を取ると負になるので 0
    [InlineData(4, 900, 256, 0)]
    // 表示域の幅が無い (まだ並べていない): 0
    [InlineData(210, 420, 0, 0)]
    [InlineData(210, 420, -5, 0)]
    public void HorizontalOffset_KeepsTheBarInViewWithAMargin(double barX, double rowRight, double viewport, double expected)
    {
        Assert.Equal(expected, TreeFollowMath.HorizontalOffset(barX, rowRight, viewport));
    }

    [Fact]
    public void HorizontalOffset_MarginIsAParameter()
    {
        Assert.Equal(100, TreeFollowMath.HorizontalOffset(100, 900, 256, margin: 0));
    }
}
