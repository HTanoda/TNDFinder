using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class GroupHeaderLandingTests
{
    // 行: 0 [今日] 1 見積_1 2 見積_2 3 見積_3 4 [昨日] 5 見積_5 6 [かなり前] 7 見積_8 8 見積_9
    // (項目の無いグループは並ばないので、見出しは続かない)
    private static readonly bool[] Rows = { true, false, false, false, true, false, true, false, false };

    private static int For(int header, int? origin) => GroupHeaderLanding.ItemIndexFor(Rows.Length, i => Rows[i], header, origin);

    [Fact]
    public void HeaderAtRow0_MovingUp_FirstItemAfterIt()
    {
        // 行 3 から Home: 見出し 0 の前に項目は無い → 見出しの次 (行 1)
        Assert.Equal(1, For(0, 3));
    }

    [Fact]
    public void MiddleHeader_MovingUp_LastItemOfGroupAbove()
    {
        // 行 5 (昨日の最初の項目) から ↑ / PageUp で見出し 4 に落ちた → 上のグループの最後の項目 (行 3)
        Assert.Equal(3, For(4, 5));
        // 行 8 から PageUp で見出し 6 → 行 5
        Assert.Equal(5, For(6, 8));
    }

    [Fact]
    public void MiddleHeader_MovingDown_FirstItemOfItsGroup()
    {
        // 行 3 から ↓ / PageDown で見出し 4 → 見出しのグループの最初の項目 (行 5)
        Assert.Equal(5, For(4, 3));
        Assert.Equal(7, For(6, 1));
    }

    [Fact]
    public void NoOrigin_TreatedAsMovingDown()
    {
        Assert.Equal(1, For(0, null));
        Assert.Equal(5, For(4, null));
    }

    [Fact]
    public void OriginOnTheHeaderItself_TreatedAsMovingDown()
    {
        // 来た行が見出しと同じ番号 (起こらないはずの入力): 下へ動いたとみなす
        Assert.Equal(5, For(4, 4));
    }

    [Fact]
    public void NoItems_MinusOne()
    {
        Assert.Equal(-1, GroupHeaderLanding.ItemIndexFor(1, _ => true, 0, null));
    }
}
