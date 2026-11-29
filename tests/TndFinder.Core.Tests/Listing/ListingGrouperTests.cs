using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

public class ListingGrouperTests
{
    private static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    private static readonly TimeZoneInfo Jst = TimeZoneInfo.CreateCustomTimeZone("TestJst", TimeSpan.FromHours(9), "TestJst", "TestJst");

    // この PC の日付で 2026-11-18 水曜 (UTC+9)。
    private static GroupClock Clock(DayOfWeek first = DayOfWeek.Sunday) =>
        new(DateTimeOffset.Parse("2026-11-18T03:00:00Z"), Jst, first);

    private static DateTimeOffset Utc(string iso) => DateTimeOffset.Parse(iso + (iso.EndsWith('Z') ? "" : "Z"));

    private static ListingEntry File(string name, string modified = "2026-11-17T15:30Z", long size = 1, string type = "テキスト") =>
        new() { Name = name, Size = size, Modified = Utc(modified), TypeText = type };

    private static ListingEntry Dir(string name, string modified = "2026-11-17T15:30Z", string type = "ファイル フォルダー") =>
        new() { Name = name, IsDirectory = true, Modified = Utc(modified), TypeText = type };

    private static string[] Keys(IEnumerable<ListingGroup> g) => g.Select(x => x.Key).ToArray();

    private static string[] Titles(IEnumerable<ListingGroup> g) => g.Select(x => x.Title).ToArray();

    private static string[] Names(IEnumerable<ListingEntry> e) => e.Select(x => x.Name).ToArray();

    private static string KeyOf(string groupColumn, ListingEntry e) =>
        Assert.Single(ListingGrouper.Group(new[] { e }, groupColumn, null, false, Cmp, Clock())).Key;

    // ---- 更新日時の境界 ----

    [Theory]
    [InlineData("2026-11-17T15:30Z", "date.today")]
    [InlineData("2026-11-17T14:59Z", "date.yesterday")]
    [InlineData("2026-11-15T15:00Z", "date.thisWeek")]
    [InlineData("2026-11-14T15:00Z", "date.thisWeek")]
    [InlineData("2026-11-14T14:59Z", "date.lastWeek")]
    [InlineData("2026-11-07T15:00Z", "date.lastWeek")]
    [InlineData("2026-11-07T14:59Z", "date.thisMonth")]
    [InlineData("2026-10-31T15:00Z", "date.thisMonth")]
    [InlineData("2026-10-31T14:59Z", "date.lastMonth")]
    [InlineData("2026-09-30T15:00Z", "date.lastMonth")]
    [InlineData("2026-09-30T14:59Z", "date.thisYear")]
    [InlineData("2025-12-31T15:00Z", "date.thisYear")]
    [InlineData("2025-12-31T14:59Z", "date.older")]
    [InlineData("2026-12-01T00:00Z", "date.today")]
    public void Group_ByModified_Boundaries(string modified, string expectedKey)
    {
        Assert.Equal(expectedKey, KeyOf(ListingColumns.Modified, File("x", modified)));
    }

    [Fact]
    public void Group_ByModified_FirstDayMonday_SundayIsLastWeek()
    {
        var g = ListingGrouper.Group(new[] { File("x", "2026-11-14T15:00Z") }, ListingColumns.Modified, null, false, Cmp, Clock(DayOfWeek.Monday));

        Assert.Equal("date.lastWeek", Assert.Single(g).Key);
    }

    [Fact]
    public void Group_ByModified_DefaultDate_GoesToOlder()
    {
        var e = new ListingEntry { Name = "x", TypeText = "テキスト" };

        Assert.Equal("date.older", KeyOf(ListingColumns.Modified, e));
    }

    // ---- サイズの境界 ----

    [Theory]
    [InlineData(0L, "size.empty")]
    [InlineData(1L, "size.tiny")]
    [InlineData(16384L, "size.tiny")]
    [InlineData(16385L, "size.small")]
    [InlineData(1048576L, "size.small")]
    [InlineData(1048577L, "size.medium")]
    [InlineData(134217728L, "size.medium")]
    [InlineData(134217729L, "size.large")]
    [InlineData(1073741824L, "size.large")]
    [InlineData(1073741825L, "size.huge")]
    [InlineData(4294967296L, "size.huge")]
    [InlineData(4294967297L, "size.gigantic")]
    public void Group_BySize_Boundaries(long size, string expectedKey)
    {
        Assert.Equal(expectedKey, KeyOf(ListingColumns.Size, File("x", size: size)));
    }

    [Fact]
    public void Group_BySize_FileWithNoSize_GoesToEmpty()
    {
        var e = new ListingEntry { Name = "x", TypeText = "テキスト" };

        Assert.Equal("size.empty", KeyOf(ListingColumns.Size, e));
    }

    [Fact]
    public void Group_BySize_Folder_GoesToFolderGroup()
    {
        Assert.Equal("size.folder", KeyOf(ListingColumns.Size, Dir("d")));
    }

    // ---- 名前の先頭の 1 文字 ----

    [Theory]
    [InlineData("1月.txt", "name.digit")]
    [InlineData("９月.txt", "name.digit")]
    [InlineData("abc", "name.ah")]
    [InlineData("Ｈ", "name.ah")]
    [InlineData("i", "name.ip")]
    [InlineData("Zeta", "name.qz")]
    [InlineData("あ", "name.kana")]
    [InlineData("ア", "name.kana")]
    [InlineData("ｱ", "name.kana")]
    [InlineData("報告", "name.kanji")]
    [InlineData("_x", "name.other")]
    [InlineData("", "name.other")]
    public void Group_ByName_FirstCharacter(string name, string expectedKey)
    {
        Assert.Equal(expectedKey, KeyOf(ListingColumns.Name, File(name)));
    }

    // ---- 種類 ----

    [Fact]
    public void Group_ByType_FolderKeyAndTitleFromFirstFolder_FilesByTypeText()
    {
        var items = new[] { File("a", type: "B 種類"), Dir("d1", type: "ファイル フォルダー"), File("b", type: "A 種類"), Dir("d2", type: "別の名前") };

        var g = ListingGrouper.Group(items, ListingColumns.Type, null, false, Cmp, Clock());

        Assert.Equal(new[] { "type.folder", "type:A 種類", "type:B 種類" }, Keys(g));
        Assert.Equal(new[] { "ファイル フォルダー", "A 種類", "B 種類" }, Titles(g));
        Assert.Equal(new[] { "d1", "d2" }, Names(g[0].Items));
    }

    // ---- 見出し ----

    [Fact]
    public void Group_Titles_Date()
    {
        var g = ListingGrouper.Group(DateSamples(), ListingColumns.Modified, ListingColumns.Name, false, Cmp, Clock());

        Assert.Equal(new[] { "今日", "昨日", "今週", "先週", "今月", "先月", "今年", "かなり前" }, Titles(g));
    }

    [Fact]
    public void Group_Titles_Name()
    {
        var g = ListingGrouper.Group(NameSamples(), ListingColumns.Name, null, false, Cmp, Clock());

        Assert.Equal(new[] { "0 - 9", "A - H", "I - P", "Q - Z", "かな", "漢字", "その他" }, Titles(g));
    }

    [Fact]
    public void Group_Titles_Size()
    {
        var g = ListingGrouper.Group(SizeSamples(), ListingColumns.Size, ListingColumns.Name, false, Cmp, Clock());

        Assert.Equal(
            new[] { "超巨大 (4 GB 超)", "巨大 (1 - 4 GB)", "大 (128 MB - 1 GB)", "中 (1 - 128 MB)", "小 (16 KB - 1 MB)", "極小 (0 - 16 KB)", "空 (0 KB)", "フォルダー" },
            Titles(g));
    }

    // ---- グループの順 (4 グループ化 x 3 通り) ----

    private static ListingEntry[] DateSamples() => new[]
    {
        File("older", "2025-12-31T14:59Z"), File("lastMonth", "2026-09-30T15:00Z"), File("today", "2026-11-17T15:30Z"),
        File("thisYear", "2025-12-31T15:00Z"), File("thisMonth", "2026-10-31T15:00Z"), File("lastWeek", "2026-11-07T15:00Z"),
        File("yesterday", "2026-11-17T14:59Z"), File("thisWeek", "2026-11-15T15:00Z"),
    };

    private static readonly string[] DateOrder =
        { "date.today", "date.yesterday", "date.thisWeek", "date.lastWeek", "date.thisMonth", "date.lastMonth", "date.thisYear", "date.older" };

    private static ListingEntry[] NameSamples() => new[]
    {
        File("_x"), File("報告"), File("Zeta"), File("あ"), File("i"), File("abc"), File("1月.txt"),
    };

    private static readonly string[] NameOrder =
        { "name.digit", "name.ah", "name.ip", "name.qz", "name.kana", "name.kanji", "name.other" };

    private static ListingEntry[] TypeSamples() => new[]
    {
        File("c", type: "C 種類"), File("a", type: "A 種類"), Dir("d"), File("b", type: "B 種類"),
    };

    private static readonly string[] TypeOrder = { "type.folder", "type:A 種類", "type:B 種類", "type:C 種類" };

    private static ListingEntry[] SizeSamples() => new[]
    {
        File("tiny", size: 100), Dir("folder"), File("gig", size: 5000000000), File("empty", size: 0), File("huge", size: 2000000000),
        File("small", size: 500000), File("large", size: 500000000), File("medium", size: 5000000),
    };

    private static readonly string[] SizeOrder =
        { "size.gigantic", "size.huge", "size.large", "size.medium", "size.small", "size.tiny", "size.empty", "size.folder" };

    [Fact]
    public void Group_ByModified_OtherSortColumn_TableOrder() =>
        Assert.Equal(DateOrder, Keys(ListingGrouper.Group(DateSamples(), ListingColumns.Modified, ListingColumns.Name, false, Cmp, Clock())));

    [Fact]
    public void Group_ByModified_SameColumnAscending_Reversed() =>
        Assert.Equal(DateOrder.Reverse(), Keys(ListingGrouper.Group(DateSamples(), ListingColumns.Modified, ListingColumns.Modified, false, Cmp, Clock())));

    [Fact]
    public void Group_ByModified_SameColumnDescending_TableOrder() =>
        Assert.Equal(DateOrder, Keys(ListingGrouper.Group(DateSamples(), ListingColumns.Modified, ListingColumns.Modified, true, Cmp, Clock())));

    [Fact]
    public void Group_ByName_OtherSortColumn_TableOrder() =>
        Assert.Equal(NameOrder, Keys(ListingGrouper.Group(NameSamples(), ListingColumns.Name, ListingColumns.Size, false, Cmp, Clock())));

    [Fact]
    public void Group_ByName_SameColumnAscending_TableOrder() =>
        Assert.Equal(NameOrder, Keys(ListingGrouper.Group(NameSamples(), ListingColumns.Name, ListingColumns.Name, false, Cmp, Clock())));

    [Fact]
    public void Group_ByName_SameColumnDescending_Reversed() =>
        Assert.Equal(NameOrder.Reverse(), Keys(ListingGrouper.Group(NameSamples(), ListingColumns.Name, ListingColumns.Name, true, Cmp, Clock())));

    [Fact]
    public void Group_ByType_OtherSortColumn_FolderFirstThenTitleAscending() =>
        Assert.Equal(TypeOrder, Keys(ListingGrouper.Group(TypeSamples(), ListingColumns.Type, ListingColumns.Name, false, Cmp, Clock())));

    [Fact]
    public void Group_ByType_SameColumnAscending_Same() =>
        Assert.Equal(TypeOrder, Keys(ListingGrouper.Group(TypeSamples(), ListingColumns.Type, ListingColumns.Type, false, Cmp, Clock())));

    [Fact]
    public void Group_ByType_SameColumnDescending_Reversed_FolderLast() =>
        Assert.Equal(TypeOrder.Reverse(), Keys(ListingGrouper.Group(TypeSamples(), ListingColumns.Type, ListingColumns.Type, true, Cmp, Clock())));

    [Fact]
    public void Group_BySize_OtherSortColumn_TableOrder() =>
        Assert.Equal(SizeOrder, Keys(ListingGrouper.Group(SizeSamples(), ListingColumns.Size, ListingColumns.Name, false, Cmp, Clock())));

    [Fact]
    public void Group_BySize_SameColumnAscending_Reversed_FolderFirst() =>
        Assert.Equal(SizeOrder.Reverse(), Keys(ListingGrouper.Group(SizeSamples(), ListingColumns.Size, ListingColumns.Size, false, Cmp, Clock())));

    [Fact]
    public void Group_BySize_SameColumnDescending_TableOrder() =>
        Assert.Equal(SizeOrder, Keys(ListingGrouper.Group(SizeSamples(), ListingColumns.Size, ListingColumns.Size, true, Cmp, Clock())));

    // ---- グループの中身 ----

    [Fact]
    public void Group_MixesFoldersAndFiles_InsideAGroup()
    {
        var items = new[] { File("c"), Dir("b"), File("a") };

        var g = ListingGrouper.Group(items, ListingColumns.Modified, ListingColumns.Name, false, Cmp, Clock());

        Assert.Equal(new[] { "a", "b", "c" }, Names(Assert.Single(g).Items));
    }

    [Fact]
    public void Group_DropsEmptyGroups()
    {
        var g = ListingGrouper.Group(new[] { File("a") }, ListingColumns.Size, null, false, Cmp, Clock());

        Assert.Single(g);
        Assert.Empty(ListingGrouper.Group(Array.Empty<ListingEntry>(), ListingColumns.Size, null, false, Cmp, Clock()));
    }

    [Fact]
    public void Group_UnknownColumn_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            ListingGrouper.Group(new[] { File("a") }, "System.Unknown", null, false, Cmp, Clock()));
    }
}
