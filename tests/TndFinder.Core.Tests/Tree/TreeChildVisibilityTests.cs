using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class TreeChildVisibilityTests
{
    [Theory]
    // 表示する設定: どれも見える
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, true)]
    // 非表示の設定: 隠す項目でなければ見える。隠す項目は、タブの道筋で出した物 (forced) だけ見える
    [InlineData(false, false, false, true)]
    [InlineData(false, false, true, true)]
    [InlineData(false, true, false, false)]
    [InlineData(false, true, true, true)]
    public void IsVisible_FollowsTheRule(bool showHidden, bool isHiddenItem, bool forced, bool expected)
    {
        Assert.Equal(expected, TreeChildVisibility.IsVisible(showHidden, isHiddenItem, forced));
    }
}
