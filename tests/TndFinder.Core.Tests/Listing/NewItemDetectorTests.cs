using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class NewItemDetectorTests
{
    [Fact]
    public void FindSingleNew_OneAdded_ReturnsThatName()
    {
        var before = new[] { "alpha.txt", "beta" };
        var after = new[] { "alpha.txt", "beta", "新しいフォルダー" };

        Assert.Equal("新しいフォルダー", NewItemDetector.FindSingleNew(before, after));
    }

    [Fact]
    public void FindSingleNew_NothingAdded_ReturnsNull()
    {
        var before = new[] { "alpha.txt", "beta" };
        var after = new[] { "beta", "alpha.txt" };

        Assert.Null(NewItemDetector.FindSingleNew(before, after));
    }

    [Fact]
    public void FindSingleNew_TwoAdded_ReturnsNull()
    {
        var before = new[] { "alpha.txt" };
        var after = new[] { "alpha.txt", "gamma.docx", "delta" };

        Assert.Null(NewItemDetector.FindSingleNew(before, after));
    }

    [Fact]
    public void FindSingleNew_SameNameDifferentCase_IsNotNew()
    {
        var before = new[] { "Report.TXT", "beta" };
        var after = new[] { "report.txt", "BETA", "memo.md" };

        Assert.Equal("memo.md", NewItemDetector.FindSingleNew(before, after));
    }

    [Fact]
    public void FindSingleNew_BeforeEmptyAfterOne_ReturnsThatName()
    {
        var before = Array.Empty<string>();
        var after = new[] { "新しいテキスト ドキュメント.txt" };

        Assert.Equal("新しいテキスト ドキュメント.txt", NewItemDetector.FindSingleNew(before, after));
    }
}
