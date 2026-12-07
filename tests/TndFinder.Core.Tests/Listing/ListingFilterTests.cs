using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

public class ListingFilterTests
{
    private static ListingEntry File(string name, long size = 0, int day = 1) =>
        new() { Name = name, Size = size, Modified = new DateTimeOffset(2026, 11, day, 0, 0, 0, TimeSpan.Zero), TypeText = "ファイル" };

    private static ListingEntry Dir(string name, int day = 1) =>
        new() { Name = name, IsDirectory = true, Modified = new DateTimeOffset(2026, 11, day, 0, 0, 0, TimeSpan.Zero), TypeText = "フォルダー" };

    private static string[] Names(IEnumerable<ListingEntry> e) => e.Select(x => x.Name).ToArray();

    private static ListingEntry WithAttr(ListingEntry e, uint attributes)
    {
        e.Attributes = attributes;
        return e;
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("　", false)]
    [InlineData("見積", true)]
    [InlineData(" *.xlsx ", true)]
    public void IsEffective(string? filter, bool expected)
    {
        Assert.Equal(expected, ListingFilter.IsEffective(filter));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("見積")]
    public void IsEffective_AgreesWithApply(string? filter)
    {
        var items = new[] { File("見積.xlsx"), File("a.txt"), File("b.txt") };

        var kept = ListingFilter.Apply(items, filter).Count();

        Assert.Equal(!ListingFilter.IsEffective(filter), kept == 3);
    }

    [Fact]
    public void SplitHidden_ShowHidden_ReturnsSameInstance()
    {
        IReadOnlyList<ListingEntry> items = new[] { WithAttr(File("a.txt"), 0x2), File("~$見本.xlsx") };

        var (visible, hidden) = ListingFilter.SplitHidden(items, true);

        Assert.Same(items, visible);
        Assert.Equal(0, hidden);
    }

    [Fact]
    public void SplitHidden_DropsHiddenAttributeAndTildeDollar_CountsThem()
    {
        IReadOnlyList<ListingEntry> items = new[]
        {
            File("b.txt"),
            WithAttr(File("secret.txt"), 0x22),
            File("~$見本.xlsx"),
            Dir("企画_01"),
        };

        var (visible, hidden) = ListingFilter.SplitHidden(items, false);

        Assert.Equal(new[] { "b.txt", "企画_01" }, Names(visible));
        Assert.Equal(2, hidden);
    }

    [Fact]
    public void SplitHidden_ShowHidden_DropsOnlyProtectedLikeFiles_CountsThem()
    {
        IReadOnlyList<ListingEntry> items = new[]
        {
            WithAttr(File("~$見本.xlsx"), 0x22),
            WithAttr(File("secret.txt"), 0x22),
            WithAttr(Dir("~控え"), 0x12),
            File("b.txt"),
        };

        var (visible, hidden) = ListingFilter.SplitHidden(items, true);

        Assert.Equal(new[] { "secret.txt", "~控え", "b.txt" }, Names(visible));
        Assert.Equal(1, hidden);
    }

    [Fact]
    public void SplitHidden_ShowHidden_NothingToDrop_ReturnsSameInstance()
    {
        IReadOnlyList<ListingEntry> items = new[] { WithAttr(File("secret.txt"), 0x22), File("~$見本.xlsx"), WithAttr(Dir("~控え"), 0x12) };

        var (visible, hidden) = ListingFilter.SplitHidden(items, true);

        Assert.Same(items, visible);
        Assert.Equal(0, hidden);
    }

    [Fact]
    public void SplitHidden_SystemOnly_Stays()
    {
        IReadOnlyList<ListingEntry> items = new[] { WithAttr(File("sys.dll"), 0x4), File("c.txt") };

        var (visible, hidden) = ListingFilter.SplitHidden(items, false);

        Assert.Equal(new[] { "sys.dll", "c.txt" }, Names(visible));
        Assert.Equal(0, hidden);
    }

    [Fact]
    public void Filter_SpaceSeparated_And()
    {
        var items = new[] { File("見積 A社 2026.xlsx"), File("見積 B社.xlsx"), File("請求 A社.pdf"), Dir("A社 見積") };

        var result = ListingFilter.Apply(items, "見積  A社");

        Assert.Equal(new[] { "見積 A社 2026.xlsx", "A社 見積" }, Names(result));
    }

    [Fact]
    public void Filter_Wildcard_Xlsx()
    {
        var items = new[] { File("a.xlsx"), File("b.xlsx.bak"), File("c.XLSX"), File("xlsx.txt"), File("d1.csv"), File("d22.csv") };

        Assert.Equal(new[] { "a.xlsx", "c.XLSX" }, Names(ListingFilter.Apply(items, "*.xlsx")));
        Assert.Equal(new[] { "d1.csv" }, Names(ListingFilter.Apply(items, "d?.csv")));
        // ワイルドカードの語は名前全体に合わせる。ワイルドカードの無い語は部分一致。
        Assert.Equal(new[] { "a.xlsx", "b.xlsx.bak", "c.XLSX", "xlsx.txt" }, Names(ListingFilter.Apply(items, "xlsx")));
    }

    [Fact]
    public void Filter_CaseInsensitive()
    {
        var items = new[] { File("Report.DOCX"), File("report-old.docx"), File("memo.txt") };

        Assert.Equal(new[] { "Report.DOCX", "report-old.docx" }, Names(ListingFilter.Apply(items, "REPORT")));
        Assert.Equal(new[] { "Report.DOCX", "report-old.docx" }, Names(ListingFilter.Apply(items, "*.Docx")));
    }

    [Fact]
    public void Filter_EmptyOrBlank_ReturnsAll()
    {
        var items = new[] { File("a"), Dir("b") };

        Assert.Equal(new[] { "a", "b" }, Names(ListingFilter.Apply(items, "")));
        Assert.Equal(new[] { "a", "b" }, Names(ListingFilter.Apply(items, "  　 ")));
    }

    [Fact]
    public void Sort_FoldersFirst_ThenName()
    {
        var items = new[] { File("b.txt"), Dir("z"), File("a.txt"), Dir("m"), File("C.txt") };

        var result = ListingSorter.Sort(items, ListingColumns.Name, descending: false, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(new[] { "m", "z", "a.txt", "b.txt", "C.txt" }, Names(result));
    }

    [Fact]
    public void Sort_BySize_Desc_FoldersStillFirst()
    {
        var items = new[] { File("small", 10), Dir("d2"), File("big", 5000), Dir("d1"), File("mid", 300), File("mid2", 300) };

        var result = ListingSorter.Sort(items, ListingColumns.Size, descending: true, StringComparer.OrdinalIgnoreCase);

        // フォルダーは常に先頭 (同じ大きさ 0 なので名前順)。同じ大きさのファイルは名前の昇順。
        Assert.Equal(new[] { "d1", "d2", "big", "mid", "mid2", "small" }, Names(result));
    }

    [Fact]
    public void Sort_ByModified_And_Type_UseNameAsTieBreak()
    {
        var items = new[] { File("b", day: 3), File("a", day: 3), File("c", day: 1) };

        Assert.Equal(new[] { "c", "a", "b" }, Names(ListingSorter.Sort(items, ListingColumns.Modified, false, StringComparer.OrdinalIgnoreCase)));
        Assert.Equal(new[] { "a", "b", "c" }, Names(ListingSorter.Sort(items, ListingColumns.Type, false, StringComparer.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Sort_UnknownColumn_FallsBackToName()
    {
        var items = new[] { File("b"), File("a") };

        Assert.Equal(new[] { "a", "b" }, Names(ListingSorter.Sort(items, "System.Unknown", false, StringComparer.OrdinalIgnoreCase)));
    }

    [Fact]
    public void Sort_FoldersFirstFalse_Mixes()
    {
        var items = new[] { File("b.txt"), Dir("z"), File("a.txt"), Dir("m") };

        var result = ListingSorter.Sort(items, ListingColumns.Name, false, StringComparer.OrdinalIgnoreCase, foldersFirst: false);

        Assert.Equal(new[] { "a.txt", "b.txt", "m", "z" }, Names(result));
    }

    [Fact]
    public void Sort_DefaultArgument_StillPutsFoldersFirst()
    {
        var items = new[] { File("a.txt"), Dir("z") };

        Assert.Equal(new[] { "z", "a.txt" }, Names(ListingSorter.Sort(items, ListingColumns.Name, false, StringComparer.OrdinalIgnoreCase)));
    }
}
