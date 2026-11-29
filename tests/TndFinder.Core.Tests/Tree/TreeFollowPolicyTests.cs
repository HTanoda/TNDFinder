using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class TreeFollowPolicyTests
{
    [Theory]
    // ローカルの固定ディスク: 切断でなければ読む (状態不明でも。設定には左右されない)
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, null, true, true)]
    [InlineData(true, null, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, false, false, false)]
    // ネットワーク・取り外し可能: 設定がオンで、つながっているときだけ読む
    [InlineData(false, true, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, null, true, false)]
    [InlineData(false, null, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, false)]
    public void MayLoad_FollowsTheRule(bool isLocalFixed, bool? rootState, bool followLoadsNetwork, bool expected)
    {
        Assert.Equal(expected, TreeFollowPolicy.MayLoad(isLocalFixed, rootState, followLoadsNetwork));
    }

    [Theory]
    // 読み直すのは、まだ読んでいない親を読むときと同じ条件で、「さらに」の無い親で、少し前に見つからなかった組でないときだけ
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, false)]
    public void MayReload_FollowsTheRule(bool mayLoad, bool parentHasMore, bool missedRecently, bool expected)
    {
        Assert.Equal(expected, TreeFollowPolicy.MayReload(mayLoad, parentHasMore, missedRecently));
    }
}
