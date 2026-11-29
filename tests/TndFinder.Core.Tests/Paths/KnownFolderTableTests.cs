using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public sealed class KnownFolderTableTests
{
    private static KnownFolderTable Sample() => new(new (KnownFolderKind, string)[]
    {
        (KnownFolderKind.Documents, @"C:\Demo\Docs"),
        (KnownFolderKind.Pictures, @"C:\Demo\Pics"),
    });

    [Fact]
    public void Find_ExactPath()
    {
        Assert.Equal(KnownFolderKind.Documents, Sample().Find(@"C:\Demo\Docs"));
        Assert.Equal(KnownFolderKind.Pictures, Sample().Find(@"C:\Demo\Pics"));
    }

    [Fact]
    public void Find_IgnoresCaseAndTrailingSeparator()
    {
        Assert.Equal(KnownFolderKind.Documents, Sample().Find(@"c:\demo\docs\"));
    }

    [Fact]
    public void Find_ChildFolder_IsNull()
    {
        Assert.Null(Sample().Find(@"C:\Demo\Docs\Sub"));
        Assert.Null(Sample().Find(@"C:\Demo"));
    }

    [Fact]
    public void Find_NullOrEmpty_IsNull()
    {
        Assert.Null(Sample().Find(null));
        Assert.Null(Sample().Find(""));
        Assert.Null(Sample().Find("   "));
    }

    [Fact]
    public void Empty_FindsNothing()
    {
        Assert.Null(KnownFolderTable.Empty.Find(@"C:\Demo\Docs"));
        Assert.False(KnownFolderTable.Empty.HasChildOf(@"C:\Demo"));
    }

    [Fact]
    public void HasChildOf_ParentOfAnEntry_True()
    {
        Assert.True(Sample().HasChildOf(@"C:\Demo"));
        Assert.True(Sample().HasChildOf(@"c:\demo\"));
        Assert.False(Sample().HasChildOf(@"C:\Other"));
        Assert.False(Sample().HasChildOf(null));
    }

    [Fact]
    public void Find_UncEntry_MatchesWithoutTouchingIt()
    {
        var table = new KnownFolderTable(new (KnownFolderKind, string)[]
        {
            (KnownFolderKind.Documents, @"\\demo-sv\redirect\Documents"),
        });

        Assert.Equal(KnownFolderKind.Documents, table.Find(@"\\DEMO-SV\redirect\documents\"));
        Assert.True(table.HasChildOf(@"\\demo-sv\redirect"));
    }

    [Fact]
    public void Find_SamePathInTwoKinds_FirstWins()
    {
        var table = new KnownFolderTable(new (KnownFolderKind, string)[]
        {
            (KnownFolderKind.Music, @"C:\Demo\Shared"),
            (KnownFolderKind.Videos, @"C:\Demo\Shared"),
        });

        Assert.Equal(KnownFolderKind.Music, table.Find(@"C:\Demo\Shared"));
    }
}
