using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

public class GroupCollapseTests
{
    private static ListingEntry File(string name) => new() { Name = name, TypeText = "テキスト" };

    [Fact]
    public void IsActive_EmptyFilter_True()
    {
        Assert.True(GroupCollapse.IsActive(""));
        Assert.True(GroupCollapse.IsActive(null));
    }

    [Fact]
    public void IsActive_WithFilter_False()
    {
        Assert.False(GroupCollapse.IsActive("見積"));
        Assert.False(GroupCollapse.IsActive(" "));
    }

    [Fact]
    public void GroupKeyOf_FindsTheGroup()
    {
        var a = File("企画_01.txt");
        var b = File("企画_02.txt");
        var c = File("見積_03.txt");
        var groups = new[]
        {
            new ListingGroup("date.today", "今日", new[] { a }),
            new ListingGroup("date.lastWeek", "先週", new[] { b, c }),
        };

        Assert.Equal("date.today", GroupCollapse.GroupKeyOf(groups, a));
        Assert.Equal("date.lastWeek", GroupCollapse.GroupKeyOf(groups, c));
    }

    [Fact]
    public void GroupKeyOf_NotFound_Null()
    {
        var a = File("企画_01.txt");
        // 同じ中身の別の項目は当たらない (参照で比べる。一覧の組み立ては項目の参照で行を引く)
        var twin = File("企画_01.txt");
        var groups = new[] { new ListingGroup("date.today", "今日", new[] { a }) };

        Assert.Null(GroupCollapse.GroupKeyOf(groups, twin));
        Assert.Null(GroupCollapse.GroupKeyOf(Array.Empty<ListingGroup>(), a));
    }
}
