using TndFinder.Core.Input;

namespace TndFinder.Core.Tests.Input;

/// <summary>見出しの行の当たりと、押下・放しの答え (<see cref="GroupHeaderHit"/>、0.2.5 設計 4.3)。</summary>
public sealed class GroupHeaderHitTests
{
    // ---- PartAt: 行の左端から印の右 4 px までが印 ----

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(17)]    // 印の右端 13 + 4
    public void PartAt_InsideChevronRange_Chevron(double x)
    {
        Assert.Equal(GroupHeaderPart.Chevron, GroupHeaderHit.PartAt(x, chevronRight: 13, canCollapse: true));
    }

    [Theory]
    [InlineData(17.01)]
    [InlineData(18)]
    [InlineData(120)]
    public void PartAt_Beyond_Body(double x)
    {
        Assert.Equal(GroupHeaderPart.Body, GroupHeaderHit.PartAt(x, chevronRight: 13, canCollapse: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(120)]
    public void PartAt_CannotCollapse_AlwaysBody(double x)
    {
        Assert.Equal(GroupHeaderPart.Body, GroupHeaderHit.PartAt(x, chevronRight: 13, canCollapse: false));
    }

    // ---- OnPress: 部分 × 回数 1・2・3 × 開閉が効くか ----

    [Theory]
    [InlineData(GroupHeaderPart.Chevron, 1, true, GroupHeaderAction.Toggle)]
    [InlineData(GroupHeaderPart.Chevron, 2, true, GroupHeaderAction.Toggle)]
    [InlineData(GroupHeaderPart.Chevron, 3, true, GroupHeaderAction.Toggle)]
    [InlineData(GroupHeaderPart.Body, 1, true, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Body, 2, true, GroupHeaderAction.Toggle)]
    [InlineData(GroupHeaderPart.Body, 3, true, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, 1, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, 2, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, 3, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Body, 1, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Body, 2, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Body, 3, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.None, 1, true, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.None, 2, true, GroupHeaderAction.None)]
    public void OnPress_Table(GroupHeaderPart part, int clickCount, bool canCollapse, GroupHeaderAction expected)
    {
        Assert.Equal(expected, GroupHeaderHit.OnPress(part, clickCount, canCollapse));
    }

    // ---- OnClickRelease ----

    [Theory]
    [InlineData(GroupHeaderPart.Body, false, false, GroupHeaderAction.SelectGroup)]
    [InlineData(GroupHeaderPart.Body, false, true, GroupHeaderAction.AddGroupToSelection)]
    [InlineData(GroupHeaderPart.Body, true, false, GroupHeaderAction.ClearSelection)]
    [InlineData(GroupHeaderPart.Body, true, true, GroupHeaderAction.ClearSelection)]
    [InlineData(GroupHeaderPart.Chevron, false, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, false, true, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, true, false, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.Chevron, true, true, GroupHeaderAction.None)]
    [InlineData(GroupHeaderPart.None, false, false, GroupHeaderAction.None)]
    public void OnClickRelease_Table(GroupHeaderPart part, bool collapsed, bool ctrl, GroupHeaderAction expected)
    {
        Assert.Equal(expected, GroupHeaderHit.OnClickRelease(part, collapsed, ctrl));
    }
}
