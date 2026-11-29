using TndFinder.Core.Import;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Import;

public class ImportPlanTests
{
    private static Workspace PcOnly(int panes) => new()
    {
        Groups =
        {
            new GroupModel
            {
                Id = Guid.NewGuid(),
                Panes = Enumerable.Range(0, panes).Select(_ => new PaneModel
                {
                    Id = Guid.NewGuid(),
                    Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = WorkspaceService.PcPath, History = { WorkspaceService.PcPath } } },
                }).ToList(),
            },
        },
    };

    /// <summary>非表示のペイン (0.2.3 J08) に PC 以外のタブがあれば、まだ何もしていない形ではない。</summary>
    [Fact]
    public void IsBlank_HiddenPaneWithFolderTab_IsFalse()
    {
        var w = PcOnly(1);
        w.Groups[0].HiddenPanes.Add(new PaneModel
        {
            Id = Guid.NewGuid(),
            Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Demo\見積" } },
        });

        Assert.False(ImportPlan.IsBlank(w));
    }

    [Fact]
    public void IsBlank_DefaultPcTabsOnly_True_AnythingElse_False()
    {
        Assert.True(ImportPlan.IsBlank(PcOnly(4)));

        var withFolder = PcOnly(4);
        withFolder.Groups[0].Panes[2].Tabs.Add(new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Windows" });
        Assert.False(ImportPlan.IsBlank(withFolder));

        var twoPcTabs = PcOnly(1);
        twoPcTabs.Groups[0].Panes[0].Tabs.Add(new TabModel { Id = Guid.NewGuid(), IntendedPath = WorkspaceService.PcPath });
        Assert.False(ImportPlan.IsBlank(twoPcTabs));

        var twoGroups = PcOnly(1);
        twoGroups.Groups.Add(PcOnly(1).Groups[0]);
        Assert.False(ImportPlan.IsBlank(twoGroups));

        var withFavorite = PcOnly(4);
        withFavorite.Favorites.Add(new Favorite { Name = "a", Path = @"C:\a" });
        Assert.False(ImportPlan.IsBlank(withFavorite));

        var withClosed = PcOnly(4);
        withClosed.ClosedTabs.Add(new ClosedTab { Tab = new TabModel { IntendedPath = @"C:\b" } });
        Assert.False(ImportPlan.IsBlank(withClosed));
    }

    [Fact]
    public void ApplyFeatureFlags_MapsKnownAddons_LeavesOthers()
    {
        var f = new FeatureSettings();
        var flags = new Dictionary<string, bool>
        {
            ["treeview"] = false,
            ["drivebar"] = false,
            ["favoritesbar"] = true,
            ["statusbar"] = false,
            ["filterbar"] = false,
            ["undoclosetab"] = false,
            ["inactivepane"] = false,
            ["split6"] = false,
        };

        var applied = ImportPlan.ApplyFeatureFlags(f, flags);

        // inactivepane と split6 は対応する設定が無い (ui-refresh Task 5: 非アクティブなペインを薄くする設定は無くなった)
        Assert.Equal(6, applied);
        Assert.False(f.Tree);
        Assert.False(f.DriveBar);
        Assert.True(f.FavoritesBar);
        Assert.False(f.StatusBar);
        Assert.False(f.FilterBar);
        Assert.False(f.UndoCloseTab);

        // 書かれていないアドオンは今の値のまま
        var g = new FeatureSettings { Tree = false };
        Assert.Equal(1, ImportPlan.ApplyFeatureFlags(g, new Dictionary<string, bool> { ["drivebar"] = false }));
        Assert.False(g.Tree);
        Assert.False(g.DriveBar);
        Assert.True(g.StatusBar);
    }

    [Fact]
    public void ApplyFeatureFlags_InactivePane_HasNoMatchingSetting()
    {
        // 「対応する設定が無い項目」: 写さず、数にも入れない (split6 と同じ扱い)
        var f = new FeatureSettings();
        var before = System.Text.Json.JsonSerializer.Serialize(f);

        var applied = ImportPlan.ApplyFeatureFlags(f, new Dictionary<string, bool> { ["inactivepane"] = false });

        Assert.Equal(0, applied);
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(f));
    }

    [Fact]
    public void ApplyImportedLayout_TreeviewAsList_FavoritesBarOff_SidePaneFavorites()
    {
        // Tablacus の左ペインをリスト表示 (treeview List="1") で使っていた: お気に入りバーは有効でも出さない
        var s = new AppSettings();
        s.Features.FavoritesBar = true;
        s.Tree.SideMode = TreeSettings.SideModeTree;
        var flags = new Dictionary<string, bool>
        {
            ["treeview"] = true,
            [TablacusAddonsParser.TreeviewListKey] = true,
            ["favoritesbar"] = true,
        };

        var applied = ImportPlan.ApplyImportedLayout(s, flags);

        Assert.Equal(2, applied);
        Assert.True(s.Features.Tree);
        Assert.False(s.Features.FavoritesBar);
        Assert.Equal(TreeSettings.SideModeFavorites, s.Tree.SideMode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyImportedLayout_TreeviewNotAsList_FavoritesBarFollowsItsAddon(bool favoritesBar)
    {
        // 左ペインは取り込み前と逆の値から始める (偶然一致で通らないように)
        var s = new AppSettings();
        s.Features.FavoritesBar = !favoritesBar;
        s.Tree.SideMode = favoritesBar ? TreeSettings.SideModeFavorites : TreeSettings.SideModeTree;
        var flags = new Dictionary<string, bool>
        {
            ["treeview"] = true,
            [TablacusAddonsParser.TreeviewListKey] = false,
            ["favoritesbar"] = favoritesBar,
        };

        ImportPlan.ApplyImportedLayout(s, flags);

        Assert.Equal(favoritesBar, s.Features.FavoritesBar);
        // お気に入りは 2 か所に出さない: バーを出すなら左ペインはツリー、出さないならお気に入り
        Assert.Equal(favoritesBar ? TreeSettings.SideModeTree : TreeSettings.SideModeFavorites, s.Tree.SideMode);
    }

    [Fact]
    public void ApplyImportedLayout_FavoritesBarOff_SidePaneTreeBecomesFavorites()
    {
        var s = new AppSettings();
        s.Features.FavoritesBar = true;
        s.Tree.SideMode = TreeSettings.SideModeTree;
        var flags = new Dictionary<string, bool>
        {
            ["treeview"] = true,
            ["favoritesbar"] = false,
        };

        ImportPlan.ApplyImportedLayout(s, flags);

        Assert.False(s.Features.FavoritesBar);
        Assert.Equal(TreeSettings.SideModeFavorites, s.Tree.SideMode);
    }

    [Fact]
    public void ApplyImportedLayout_TreeviewDisabled_ListAttributeIgnored()
    {
        // 無効のアドオンの List="1" は「左ペインをリストで使っていた」ことにならない (バーは出るので左ペインはツリー)
        var s = new AppSettings();
        s.Tree.SideMode = TreeSettings.SideModeFavorites;
        var flags = new Dictionary<string, bool>
        {
            ["treeview"] = false,
            [TablacusAddonsParser.TreeviewListKey] = true,
            ["favoritesbar"] = true,
        };

        ImportPlan.ApplyImportedLayout(s, flags);

        Assert.False(s.Features.Tree);
        Assert.True(s.Features.FavoritesBar);
        Assert.Equal(TreeSettings.SideModeTree, s.Tree.SideMode);
    }
}
