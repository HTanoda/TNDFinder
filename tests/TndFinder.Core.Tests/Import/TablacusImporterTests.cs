using System.Text;
using TndFinder.Core.Import;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Import;

public sealed class TablacusImporterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 1, 2, 3, TimeSpan.Zero);
    private readonly FakeClock _clock = new(Now);
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (var d in _tempDirs)
        {
            try { Directory.Delete(d, recursive: true); } catch (IOException) { }
        }
    }

    private static DriveMap Map()
    {
        var map = new DriveMap();
        map.Add('K', @"\\srv\share");
        return map;
    }

    private TablacusImporter Importer() => new(Map(), _clock);

    private Workspace ImportFixture(UncPolicy policy = UncPolicy.KeepAsIs) =>
        Importer().Import(TablacusFixtures.Root, policy);

    /// <summary>config\ に指定のファイルを置いた一時フォルダー (UTF-8 BOM なし)。</summary>
    private string TempTablacus(params (string Name, string Xml)[] files)
    {
        var root = Path.Combine(Path.GetTempPath(), "tndfinder-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        _tempDirs.Add(root);
        foreach (var (name, xml) in files)
            File.WriteAllText(Path.Combine(root, "config", name), xml, new UTF8Encoding(false));
        return root;
    }

    private static IEnumerable<TabModel> AllTabs(Workspace ws) =>
        ws.Groups.SelectMany(g => g.Panes).SelectMany(p => p.Tabs);

    [Fact]
    public void Import_Fixture_GroupsPanesTabs()
    {
        var ws = ImportFixture();
        Assert.Equal(2, ws.Groups.Count);
        Assert.Equal(SplitKind.Grid2x2, ws.Groups[0].Layout.Kind);
        Assert.Equal(4, ws.Groups[0].Panes.Count);
        Assert.Equal(1, ws.ActiveGroupIndex);

        Assert.Equal("Temp", ws.Groups[0].Name);
        Assert.Equal("グループ C", ws.Groups[1].Name);
        Assert.Equal("#ff0000", ws.Groups[1].Color);
        Assert.True(ws.Groups[1].Locked);
        Assert.Equal(SplitKind.Single, ws.Groups[1].Layout.Kind);

        // 位置順: 左上, 右上, 左下, 右下
        var panes = ws.Groups[0].Panes;
        Assert.Equal(new[] { "0" }, panes[0].Tabs.Select(t => t.IntendedPath).ToArray());
        Assert.Equal(new[] { @"\\srv\share\Docs", @"K:\Dept\ProjB" }, panes[1].Tabs.Select(t => t.IntendedPath).ToArray());
        Assert.Equal(new[] { "PC" }, panes[2].Tabs.Select(t => t.IntendedPath).ToArray());
        Assert.Equal(new[] { @"K:\Dept\ProjA" }, panes[3].Tabs.Select(t => t.IntendedPath).ToArray());

        // SelectedIndex → ActiveTabIndex (search タブが選択されていたペインは 0)
        Assert.Equal(new[] { 0, 1, 0, 0 }, panes.Select(p => p.ActiveTabIndex).ToArray());
        Assert.Equal(1, ws.Groups[1].Panes[0].ActiveTabIndex);

        var docs = panes[1].Tabs[0];
        Assert.Equal(ViewMode.Icons, docs.View.Mode);
        Assert.Equal("*.pdf", docs.View.Filter);
        Assert.Equal(new[] { @"\\srv\share", @"\\srv\share\Docs" }, docs.History.ToArray());
        Assert.Equal(1, docs.HistoryIndex);
        Assert.Null(panes[1].Tabs[1].View.Filter);

        Assert.All(AllTabs(ws), t => Assert.Equal(Now, t.LastActivated));
        Assert.Equal(AllTabs(ws).Count(), AllTabs(ws).Select(t => t.Id).Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, AllTabs(ws).Select(t => t.Id));
    }

    [Fact]
    public void Import_Lock1_BecomesLocked_NotPinned()
    {
        var ws = ImportFixture();
        var locked = AllTabs(ws).Where(t => t.Locked).ToList();
        var tab = Assert.Single(locked);
        Assert.Equal(@"K:\Dept\ProjA", tab.IntendedPath);
        Assert.False(tab.Pinned);
        Assert.All(AllTabs(ws), t => Assert.False(t.Pinned));
    }

    [Fact]
    public void Parse_RelativeTabPath_KeptAndFlagged()
    {
        var importer = Importer();
        var ws = importer.Import(TablacusFixtures.Root, UncPolicy.KeepAsIs);
        Assert.Contains(AllTabs(ws), t => t.IntendedPath == "0");

        var preview = importer.Preview(TablacusFixtures.Root);
        Assert.Contains("タブのパスが絶対パスではありません: 0", preview.Warnings);
        Assert.Single(preview.Warnings, w => w == "タブのパスが絶対パスではありません: 0");
    }

    [Fact]
    public void Import_InvalidLogEntry_DroppedAndWarned()
    {
        var importer = Importer();
        var ws = importer.Import(TablacusFixtures.Root, UncPolicy.KeepAsIs);
        var tab = AllTabs(ws).Single(t => t.IntendedPath == @"K:\Dept\ProjA");
        Assert.Equal(new[] { @"K:\Dept\ProjA", @"K:\Dept\ProjA\Sub" }, tab.History.ToArray());
        Assert.Equal(0, tab.HistoryIndex);
        Assert.DoesNotContain(AllTabs(ws).SelectMany(t => t.History), h => h == "作業メモ");

        var preview = importer.Preview(TablacusFixtures.Root);
        Assert.Single(preview.Warnings, w => w == "履歴の値を捨てました: 作業メモ");
    }

    [Fact]
    public void Import_SearchTab_GoesToClosedTabs()
    {
        var ws = ImportFixture();
        Assert.DoesNotContain(AllTabs(ws), t => t.IntendedPath.StartsWith("search:", StringComparison.OrdinalIgnoreCase));
        var closed = ws.ClosedTabs.Single(c => c.Tab.IntendedPath == "search:xyz");
        Assert.Equal(ws.Groups[0].Id, closed.GroupId);
        Assert.Equal(ws.Groups[0].Panes[0].Id, closed.PaneId);
        Assert.Equal(1, closed.Index);
        Assert.Equal(Now, closed.ClosedAt);

        // closedtabs.xml の 2 件も入る
        Assert.Equal(3, ws.ClosedTabs.Count);
        var old = ws.ClosedTabs.Single(c => c.Tab.IntendedPath == @"K:\Dept\Old");
        Assert.Equal(new[] { @"K:\Dept\Old", @"K:\Dept\Old\Prev", @"K:\Dept" }, old.Tab.History.ToArray());
    }

    [Fact]
    public void Import_AboutBlank_BecomesPcTab()
    {
        var ws = ImportFixture();
        var tab = Assert.Single(ws.Groups[0].Panes[2].Tabs);
        Assert.Equal("PC", tab.IntendedPath);
        Assert.Equal(new[] { "PC" }, tab.History.ToArray());
        Assert.DoesNotContain(AllTabs(ws), t => t.IntendedPath == "about:blank");
    }

    [Fact]
    public void Import_PreferLetter_RewritesUnc()
    {
        var ws = ImportFixture(UncPolicy.PreferLetter);
        var docs = ws.Groups[0].Panes[1].Tabs[0];
        Assert.Equal(@"K:\Docs", docs.IntendedPath);
        Assert.Equal(new[] { @"K:\", @"K:\Docs" }, docs.History.ToArray());
        Assert.Contains(ws.Favorites, f => f.Path == @"K:\Docs");
        Assert.Contains(ws.ClosedTabs, c => c.Tab.IntendedPath == @"K:\Closed");

        var unc = ImportFixture(UncPolicy.PreferUnc);
        Assert.Contains(AllTabs(unc), t => t.IntendedPath == @"\\srv\share\Dept\ProjA");

        var keep = ImportFixture(UncPolicy.KeepAsIs);
        Assert.Contains(AllTabs(keep), t => t.IntendedPath == @"\\srv\share\Docs");
        Assert.Contains(AllTabs(keep), t => t.IntendedPath == @"K:\Dept\ProjA");
    }

    [Fact]
    public void Preview_Counts_MatchImport()
    {
        var importer = Importer();
        var preview = importer.Preview(TablacusFixtures.Root);
        var ws = importer.Import(TablacusFixtures.Root, UncPolicy.PreferLetter);
        Assert.Equal(ws.Groups.Count, preview.GroupCount);
        Assert.Equal(ws.Groups.Sum(g => g.Panes.Count), preview.PaneCount);
        Assert.Equal(AllTabs(ws).Count(), preview.TabCount);
        Assert.Equal(ws.Favorites.Count, preview.FavoriteCount);
        Assert.Equal(ws.ClosedTabs.Count, preview.ClosedTabCount);

        Assert.Equal(2, preview.GroupCount);
        Assert.Equal(5, preview.PaneCount);
        Assert.Equal(7, preview.TabCount);      // 8 - search:xyz
        Assert.Equal(3, preview.FavoriteCount);
        Assert.Equal(3, preview.ClosedTabCount);
        Assert.Equal(2, preview.Warnings.Count);
    }

    [Fact]
    public void Import_UninferablePanes_MergedIntoSingleAndWarned()
    {
        const string xml =
            "<TablacusExplorer>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"60%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\A\"/></Ctrl>" +
            "<Ctrl Type=\"196608\" Left=\"40%\" Top=\"0\" Width=\"60%\" Height=\"100%\" SelectedIndex=\"1\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\B\"/><Ctrl Type=\"1\" Path=\"C:\\C\"/></Ctrl>" +
            "<Ctrl Type=\"196608\" Left=\"1in\" Top=\"0\" Width=\"50%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"0\" Group=\"2\"><Ctrl Type=\"1\" Path=\"C:\\D\"/></Ctrl>" +
            "<Ctrl Type=\"196608\" Left=\"50%\" Top=\"0\" Width=\"50%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"0\" Group=\"2\"><Ctrl Type=\"1\" Path=\"C:\\E\"/></Ctrl>" +
            "<Group Index=\"1\"><Item Name=\"重なり\" Color=\"\" Lock=\"0\"/><Item Name=\"不明\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        var dir = TempTablacus(("window1.xml", xml));
        var importer = Importer();
        var ws = importer.Import(dir, UncPolicy.KeepAsIs);

        Assert.Equal(SplitKind.Single, ws.Groups[0].Layout.Kind);
        var pane = Assert.Single(ws.Groups[0].Panes);
        Assert.Equal(new[] { @"C:\A", @"C:\B", @"C:\C" }, pane.Tabs.Select(t => t.IntendedPath).ToArray());
        Assert.Equal(0, pane.ActiveTabIndex);
        Assert.Equal(new[] { @"C:\D", @"C:\E" }, Assert.Single(ws.Groups[1].Panes).Tabs.Select(t => t.IntendedPath).ToArray());

        var preview = importer.Preview(dir);
        Assert.Equal(
            new[] { "推定できないペイン配置のため 1 ペインにまとめました: 親タブ「重なり」", "推定できないペイン配置のため 1 ペインにまとめました: 親タブ「不明」" },
            preview.Warnings.ToArray());
        Assert.Equal(0, preview.FavoriteCount);
        Assert.Equal(0, preview.ClosedTabCount);
    }

    [Fact]
    public void Import_VisibleDisagreesWithIndex_IndexWins_AndEmptyGroupGetsPcTab()
    {
        const string xml =
            "<TablacusExplorer>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"5\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\A\"/></Ctrl>" +
            "<Group Index=\"2\"><Item Name=\"A\" Color=\"\" Lock=\"0\"/><Item Name=\"B\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        var ws = Importer().Import(TempTablacus(("window1.xml", xml)), UncPolicy.KeepAsIs);
        Assert.Equal(1, ws.ActiveGroupIndex);
        Assert.Equal(0, ws.Groups[0].Panes[0].ActiveTabIndex); // 範囲外 → 0
        var pcOnly = Assert.Single(Assert.Single(ws.Groups[1].Panes).Tabs);
        Assert.Equal("PC", pcOnly.IntendedPath);
    }

    [Fact]
    public void Import_ExtraWindow_AppendedOnlyWhenItHasRealTabs()
    {
        const string w1 =
            "<TablacusExplorer><Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\A\"/></Ctrl>" +
            "<Group Index=\"1\"><Item Name=\"A\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        const string blank =
            "<TablacusExplorer><Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"0\"><Ctrl Type=\"1\" Path=\"about:blank\"/></Ctrl></TablacusExplorer>";
        const string real =
            "<TablacusExplorer><Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"0\"><Ctrl Type=\"1\" Path=\"C:\\W3\"/></Ctrl></TablacusExplorer>";
        var dir = TempTablacus(("window1.xml", w1), ("window2.xml", blank), ("window3.xml", real));
        var ws = Importer().Import(dir, UncPolicy.KeepAsIs);
        Assert.Equal(new[] { "A", "ウィンドウ 3" }, ws.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(@"C:\W3", ws.Groups[1].Panes[0].Tabs[0].IntendedPath);
        Assert.Equal(0, ws.ActiveGroupIndex);
    }

    [Fact]
    public void Import_GroupsWithoutAName_AreNamedAsParentTabs()
    {
        // Group/Item が 1 つだけで、ペインは Group="2" まで在る → 2 つ目は名前が無い
        const string xml =
            "<TablacusExplorer>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\A\"/></Ctrl>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"0\" Group=\"2\"><Ctrl Type=\"1\" Path=\"C:\\B\"/></Ctrl>" +
            "<Group Index=\"1\"><Item Name=\"A\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        var ws = Importer().Import(TempTablacus(("window1.xml", xml)), UncPolicy.KeepAsIs);
        Assert.Equal(new[] { "A", "親タブ 2" }, ws.Groups.Select(g => g.Name).ToArray());

        // ペインも Group も無い → はじめの 1 つ
        var empty = Importer().Import(TempTablacus(("window1.xml", "<TablacusExplorer></TablacusExplorer>")), UncPolicy.KeepAsIs);
        Assert.Equal("親タブ 1", Assert.Single(empty.Groups).Name);
    }

    [Fact]
    public void Import_InvalidPathAtLogIndex_HistoryIndexPointsAtIntendedPath()
    {
        const string xml =
            "<TablacusExplorer>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\">" +
            "<Ctrl Type=\"1\" Path=\"0\" LogIndex=\"1\"><Log Path=\"K:\\A\"/><Log Path=\"0\"/><Log Path=\"K:\\B\"/></Ctrl>" +
            "<Ctrl Type=\"1\" Path=\"K:\\C\" LogIndex=\"1\"><Log Path=\"K:\\A\"/><Log Path=\"作業メモ\"/><Log Path=\"K:\\B\"/></Ctrl>" +
            "</Ctrl>" +
            "<Group Index=\"1\"><Item Name=\"A\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        var dir = TempTablacus(("window1.xml", xml));
        var importer = Importer();
        var tabs = importer.Import(dir, UncPolicy.KeepAsIs).Groups[0].Panes[0].Tabs;

        var invalid = tabs[0];
        Assert.Equal("0", invalid.IntendedPath);
        Assert.Equal(new[] { @"K:\A", "0", @"K:\B" }, invalid.History.ToArray());
        Assert.Equal(1, invalid.HistoryIndex);
        Assert.Equal(invalid.IntendedPath, invalid.History[invalid.HistoryIndex]);

        // 現在位置の値が別の Invalid 値でも、そこに IntendedPath を置く
        var other = tabs[1];
        Assert.Equal(new[] { @"K:\A", @"K:\C", @"K:\B" }, other.History.ToArray());
        Assert.Equal(1, other.HistoryIndex);
        Assert.Equal(other.IntendedPath, other.History[other.HistoryIndex]);

        var warnings = importer.Preview(dir).Warnings;
        Assert.Equal(new[] { "タブのパスが絶対パスではありません: 0", "履歴の値を捨てました: 作業メモ" }, warnings.ToArray());
    }

    [Fact]
    public void Import_Fixture_EveryTabHistoryIndexPointsAtIntendedPath()
    {
        foreach (var policy in new[] { UncPolicy.KeepAsIs, UncPolicy.PreferLetter, UncPolicy.PreferUnc })
        {
            var ws = ImportFixture(policy);
            foreach (var t in AllTabs(ws).Concat(ws.ClosedTabs.Select(c => c.Tab)))
            {
                Assert.InRange(t.HistoryIndex, 0, t.History.Count - 1);
                Assert.Equal(t.IntendedPath, t.History[t.HistoryIndex], StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void Import_MissingWindow1_Throws()
    {
        var dir = TempTablacus();
        Assert.Throws<FileNotFoundException>(() => Importer().Import(dir, UncPolicy.KeepAsIs));
        Assert.Throws<FileNotFoundException>(() => Importer().Preview(dir));
    }

    [Fact]
    public void ImportFolderMemory_And_FeatureFlags_FromFixture()
    {
        var importer = Importer();
        var mem = importer.ImportFolderMemory(TablacusFixtures.Root);
        Assert.Equal(2, mem.Count);
        Assert.Equal(@"K:\dept\proja", mem[0].NormalizedPath);
        Assert.Equal(@"K:\docs", mem[1].NormalizedPath); // map で UNC → ドライブ文字

        var flags = importer.ImportFeatureFlags(TablacusFixtures.Root);
        Assert.True(flags["treeview"]);
        Assert.False(flags["previewwindow"]);
        Assert.True(flags["favoritesbar"]);
        Assert.True(flags[TablacusAddonsParser.TreeviewListKey]);
    }

    [Fact]
    public void ImportFeatureFlags_Fixture_MapsToFavoritesInTheSidePane()
    {
        // フィクスチャ: treeview Enabled="1" List="1"、favoritesbar Enabled="1"
        var s = new AppSettings();
        ImportPlan.ApplyImportedLayout(s, Importer().ImportFeatureFlags(TablacusFixtures.Root));

        Assert.False(s.Features.FavoritesBar);
        Assert.Equal(TreeSettings.SideModeFavorites, s.Tree.SideMode);
    }

    [Fact]
    public void ImportFeatureFlags_TreeviewWithoutList_FavoritesBarKeepsItsState()
    {
        var dir = TempTablacus(("addons.xml",
            "<TablacusExplorer><treeview Enabled=\"1\" Level=\"2\"/><favoritesbar Enabled=\"1\" Level=\"2\"/></TablacusExplorer>"));
        var flags = Importer().ImportFeatureFlags(dir);
        Assert.False(flags[TablacusAddonsParser.TreeviewListKey]);

        var s = new AppSettings();
        s.Tree.SideMode = TreeSettings.SideModeFavorites; // 既定から始める: バーが出るのでツリーに変わること
        ImportPlan.ApplyImportedLayout(s, flags);

        Assert.True(s.Features.FavoritesBar);
        Assert.Equal(TreeSettings.SideModeTree, s.Tree.SideMode);
    }
}
