using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class SidePaneVisibilityTests
{
    [Theory]
    // feature, perGroup, remembered, global → expected
    [InlineData(true, false, null, true, true)]
    [InlineData(true, false, null, false, false)]
    [InlineData(true, false, false, true, true)]    // 親タブごとがオフなら、覚えた値を見ない
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, null, true, true)]      // 覚えていない親タブは、全体の値
    [InlineData(true, true, null, false, false)]
    [InlineData(true, true, false, true, false)]    // 覚えた値が勝つ
    [InlineData(true, true, true, false, true)]
    [InlineData(false, true, true, true, false)]    // 機能がオフなら、いつも出さない
    [InlineData(false, false, null, true, false)]
    public void Shown(bool feature, bool perGroup, bool? remembered, bool global, bool expected) =>
        Assert.Equal(expected, SidePaneVisibility.Shown(feature, perGroup, remembered, global));
}
