using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class TreeReconcileTests
{
    [Fact]
    public void Match_KeepsExistingByPath_IgnoringCase()
    {
        var existing = new[] { @"C:\Demo\見積", @"C:\Demo\Docs", @"C:\Demo\企画_01" };
        var fresh = new[] { @"C:\Demo\docs", @"C:\Demo\企画_01", @"C:\DEMO\見積" };

        Assert.Equal(new[] { 1, 2, 0 }, TreeReconcile.Match(existing, fresh));
    }

    [Fact]
    public void Match_NewOnes_AreMinus1()
    {
        var existing = new[] { @"C:\Demo\見積", @"C:\Demo\消えた_01" };
        var fresh = new[] { @"C:\Demo\あとから_01", @"C:\Demo\見積", @"C:\Demo\あとから_02" };

        Assert.Equal(new[] { -1, 0, -1 }, TreeReconcile.Match(existing, fresh));
    }

    [Fact]
    public void Match_DuplicatePaths_UseEachExistingOnce()
    {
        var existing = new[] { @"C:\Demo\見積", @"C:\Demo\Docs", @"C:\Demo\見積" };
        var fresh = new[] { @"C:\Demo\見積", @"C:\Demo\見積", @"C:\Demo\見積" };

        Assert.Equal(new[] { 0, 2, -1 }, TreeReconcile.Match(existing, fresh));
    }

    [Fact]
    public void Match_Empty()
    {
        Assert.Empty(TreeReconcile.Match(Array.Empty<string>(), Array.Empty<string>()));
        Assert.Empty(TreeReconcile.Match(new[] { @"C:\Demo\見積" }, Array.Empty<string>()));
        Assert.Equal(new[] { -1, -1 }, TreeReconcile.Match(Array.Empty<string>(), new[] { @"C:\Demo\見積", @"C:\Demo\Docs" }));
    }
}
