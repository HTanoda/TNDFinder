using TndFinder.Core.Import;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Import;

public class TablacusOtherParsersTests
{
    [Fact]
    public void Favorites_NameAndPath()
    {
        using var s = TablacusFixtures.Open("menus.xml");
        var favs = TablacusMenusParser.ParseFavorites(s);
        Assert.Equal(3, favs.Count);
        Assert.Equal(("部署共有", @"K:\Dept"), (favs[0].Name, favs[0].Path));
        Assert.Equal(("デスクトップ", "デスクトップ"), (favs[1].Name, favs[1].Path));
        Assert.Equal(("共有ドキュメント", @"\\srv\share\Docs"), (favs[2].Name, favs[2].Path));
    }

    [Fact]
    public void ClosedTabs_FirstLineIsPath_RestIsHistory()
    {
        using var s = TablacusFixtures.Open("closedtabs.xml");
        var items = TablacusClosedTabsParser.Parse(s);
        Assert.Equal(2, items.Count);
        Assert.Equal(@"K:\Dept\Old", items[0].Path);
        Assert.Equal(new[] { @"K:\Dept\Old\Prev", @"K:\Dept" }, items[0].History.ToArray());
        Assert.Equal(@"\\srv\share\Closed", items[1].Path);
        Assert.Empty(items[1].History);
    }

    [Fact]
    public void FavoritesAndClosedTabs_KeepTrailingFullWidthSpaceOfTheName()
    {
        // 名前の末尾の全角スペースは名前の一部 (削ると別のフォルダーを指す)。前後の改行と半角スペースは今までどおり除く
        const string menus = "<TablacusExplorer><Favorites><Item Name=\"資料\">\r\n  C:\\A\\資料\u3000 \r\n</Item></Favorites></TablacusExplorer>";
        using var m = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(menus));
        Assert.Equal("C:\\A\\資料\u3000", Assert.Single(TablacusMenusParser.ParseFavorites(m)).Path);

        const string closed = "<TablacusExplorer><Item> C:\\A\\資料\u3000\r\nC:\\A\u3000 \r\n</Item></TablacusExplorer>";
        using var c = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(closed));
        var item = Assert.Single(TablacusClosedTabsParser.Parse(c));
        Assert.Equal("C:\\A\\資料\u3000", item.Path);
        Assert.Equal(new[] { "C:\\A\u3000" }, item.History.ToArray());
    }

    [Fact]
    public void ClosedTabs_CrLfAndBlankLines_Ignored()
    {
        const string xml = "<TablacusExplorer><Item>C:\\A\r\n\r\nC:\\B\r\n</Item><Item>  </Item></TablacusExplorer>";
        using var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        var item = Assert.Single(TablacusClosedTabsParser.Parse(s));
        Assert.Equal(@"C:\A", item.Path);
        Assert.Equal(new[] { @"C:\B" }, item.History.ToArray());
    }

    [Fact]
    public void Remember_ColumnsParsed()
    {
        using var s = TablacusFixtures.Open("remember.xml");
        var items = TablacusRememberParser.Parse(s);
        Assert.Equal(2, items.Count);

        var first = items[0];
        Assert.Equal(@"K:\dept\proja", first.NormalizedPath);
        Assert.Equal(4, first.View.Columns.Count);
        Assert.Equal(
            new[] { "System.ItemNameDisplay", "System.DateModified", "System.ItemTypeText", "System.Size" },
            first.View.Columns.Select(c => c.PropertyKey).ToArray());
        Assert.Equal(new[] { 340, 180, 150, 100 }, first.View.Columns.Select(c => c.Width).ToArray());
        Assert.Equal("System.DateModified", first.View.SortColumn);
        Assert.False(first.View.SortDescending);
        Assert.Equal(ViewMode.Details, first.View.Mode);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1793920651902), first.LastUsed);

        var second = items[1];
        Assert.Equal(@"\\srv\share\docs", second.NormalizedPath);
        Assert.Equal(ViewMode.Icons, second.View.Mode);
        Assert.Equal(new ColumnSpec("System.ItemNameDisplay", 250), Assert.Single(second.View.Columns));
    }

    [Fact]
    public void Addons_EnabledFlags()
    {
        using var s = TablacusFixtures.Open("addons.xml");
        var flags = TablacusAddonsParser.ParseEnabled(s);
        Assert.True(flags["treeview"]);
        Assert.False(flags["previewwindow"]);
        Assert.True(flags["everything"]);
        Assert.True(flags["mouse"]);
        Assert.False(flags["usercss"]);
        Assert.False(flags["nolevel"]);
    }
}
