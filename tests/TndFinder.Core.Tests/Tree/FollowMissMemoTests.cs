using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class FollowMissMemoTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IsRecent_WithinWindow_True()
    {
        var memo = new FollowMissMemo();
        memo.Note(@"C:\Demo\見積", "無い_01", T0);

        Assert.True(memo.IsRecent(@"C:\Demo\見積", "無い_01", T0));
        Assert.True(memo.IsRecent(@"c:\demo\見積", "無い_01", T0.AddSeconds(29)));
        // 別の名前・別の親は覚えていない
        Assert.False(memo.IsRecent(@"C:\Demo\見積", "無い_02", T0.AddSeconds(1)));
        Assert.False(memo.IsRecent(@"C:\Demo\Docs", "無い_01", T0.AddSeconds(1)));
    }

    [Fact]
    public void IsRecent_AfterWindow_False()
    {
        var memo = new FollowMissMemo();
        memo.Note(@"C:\Demo\見積", "無い_01", T0);

        Assert.True(memo.IsRecent(@"C:\Demo\見積", "無い_01", T0.AddSeconds(29)));
        Assert.False(memo.IsRecent(@"C:\Demo\見積", "無い_01", T0.AddSeconds(31)));
        // もう一度覚えると、その時刻から数える
        memo.Note(@"C:\Demo\見積", "無い_01", T0.AddSeconds(31));
        Assert.True(memo.IsRecent(@"C:\Demo\見積", "無い_01", T0.AddSeconds(60)));
    }

    [Fact]
    public void Forget_ClearsThatParentOnly()
    {
        var memo = new FollowMissMemo();
        memo.Note(@"C:\Demo\見積", "無い_01", T0);
        memo.Note(@"C:\Demo\見積", "無い_02", T0);
        memo.Note(@"C:\Demo\Docs", "無い_01", T0);

        memo.Forget(@"C:\DEMO\見積");

        Assert.False(memo.IsRecent(@"C:\Demo\見積", "無い_01", T0));
        Assert.False(memo.IsRecent(@"C:\Demo\見積", "無い_02", T0));
        Assert.True(memo.IsRecent(@"C:\Demo\Docs", "無い_01", T0));
    }

    [Fact]
    public void KeepsAtMost64()
    {
        var memo = new FollowMissMemo();
        for (var i = 0; i < 65; i++)
        {
            memo.Note(@"C:\Demo\見積", $"無い_{i:00}", T0.AddMilliseconds(i));
        }

        // いちばん古い組だけを捨てた
        Assert.False(memo.IsRecent(@"C:\Demo\見積", "無い_00", T0.AddSeconds(1)));
        for (var i = 1; i < 65; i++)
        {
            Assert.True(memo.IsRecent(@"C:\Demo\見積", $"無い_{i:00}", T0.AddSeconds(1)));
        }
    }
}
