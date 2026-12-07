using TndFinder.Core.Model;
using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class PathReplacementTests
{
    [Fact]
    public void Apply_RuleEndingWithFullWidthSpace_DoesNotMatchTheShorterSibling()
    {
        // 規則の From の末尾の全角スペースは名前の一部。削ると、1 文字短い兄弟のフォルダーとその下に一致してしまう
        var rules = new List<(string From, string To)> { ("K:\\資料\u3000 ", "D:\\移行\u3000") };

        Assert.Equal(@"K:\資料\x", PathReplacement.Apply(@"K:\資料\x", rules));
        Assert.Equal("D:\\移行\u3000\\x", PathReplacement.Apply("K:\\資料\u3000\\x", rules));
    }

    [Fact]
    public void Apply_PrefixReplaced_FirstRuleWins()
    {
        var rules = new List<(string From, string To)>
        {
            (@"K:\02_文書", @"D:\移行\事業"),
            (@"k:\", @"\\srv\share\"),
            (@"K:\02_文書\予算", @"E:\使われない"),
        };

        // 前方一致は大文字小文字を区別しない。最初に一致した規則だけが効く (3 番目は 1 番目に負ける)
        Assert.Equal(@"D:\移行\事業\予算\2026", PathReplacement.Apply(@"k:\02_文書\予算\2026", rules));
        // 1 番目に一致しないものは 2 番目へ。末尾の \ の有無はどちらでも同じ結果
        Assert.Equal(@"\\srv\share\03_庶務", PathReplacement.Apply(@"K:\03_庶務", rules));
        // ルートちょうどは正規形 (UNC の共有のルートは末尾の \ なし。PathNormalizer.RootOf と同じ形)
        Assert.Equal(@"\\srv\share", PathReplacement.Apply(@"K:\", rules));
        // 区切りの途中では一致しない (02_文書2 は 02_文書 の下ではない)
        Assert.Equal(@"\\srv\share\02_文書2", PathReplacement.Apply(@"K:\02_文書2", rules));
        // どれにも一致しなければそのまま
        Assert.Equal(@"C:\Windows", PathReplacement.Apply(@"C:\Windows", rules));
        Assert.Equal("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
            PathReplacement.Apply("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", rules));
        // From が空の規則は無視する
        Assert.Equal(@"C:\x", PathReplacement.Apply(@"C:\x", new List<(string, string)> { ("", @"D:\") }));
    }

    [Fact]
    public void Apply_Workspace_AllPathFieldsReplaced()
    {
        static TabModel Tab(string path, params string[] history) => new()
        {
            Id = Guid.NewGuid(),
            IntendedPath = path,
            History = history.ToList(),
            HistoryIndex = history.Length - 1,
        };

        var w = new Workspace
        {
            Groups =
            {
                new GroupModel
                {
                    Id = Guid.NewGuid(),
                    Name = "g",
                    Panes =
                    {
                        new PaneModel { Id = Guid.NewGuid(), Tabs = { Tab(@"K:\a\b", @"K:\a", @"C:\x", @"K:\a\b") } },
                        new PaneModel { Id = Guid.NewGuid(), Tabs = { Tab(@"C:\y", @"C:\y") } },
                    },
                },
            },
            ClosedTabs = { new ClosedTab { Tab = Tab(@"K:\closed", @"K:\", @"K:\closed") } },
            Favorites = { new Favorite { Name = "共有", Path = @"K:\fav" }, new Favorite { Name = "PC", Path = "shell:MyComputerFolder" } },
        };
        var rules = new List<(string From, string To)> { (@"K:\", @"\\srv\s") };

        var r = PathReplacement.Apply(w, rules);

        var t0 = r.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(@"\\srv\s\a\b", t0.IntendedPath);
        Assert.Equal(new[] { @"\\srv\s\a", @"C:\x", @"\\srv\s\a\b" }, t0.History);
        Assert.Equal(2, t0.HistoryIndex);
        Assert.Equal(@"C:\y", r.Groups[0].Panes[1].Tabs[0].IntendedPath);
        Assert.Equal(@"\\srv\s\closed", r.ClosedTabs[0].Tab.IntendedPath);
        Assert.Equal(new[] { @"\\srv\s", @"\\srv\s\closed" }, r.ClosedTabs[0].Tab.History);
        Assert.Equal(@"\\srv\s\fav", r.Favorites[0].Path);
        Assert.Equal("shell:MyComputerFolder", r.Favorites[1].Path);
        // 元の作業場は変えない (書き換えた写しを返す)
        Assert.Equal(@"K:\a\b", w.Groups[0].Panes[0].Tabs[0].IntendedPath);
        Assert.Equal(@"K:\fav", w.Favorites[0].Path);
        // 規則が無ければ同じ内容の写し
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(PathReplacement.Apply(w, new List<(string, string)>())));
    }

    /// <summary>非表示のペイン (0.2.3 J08) のタブも「全部のタブ」に入る。見えるペインのタブと同じく置き換える。</summary>
    [Fact]
    public void PathReplacement_AppliesToHiddenTabs()
    {
        var hidden = new TabModel
        {
            Id = Guid.NewGuid(),
            IntendedPath = @"\\demo-sv\share\資料\見積",
            History = { @"\\demo-sv\share\資料", @"\\demo-sv\share\資料\見積" },
            HistoryIndex = 1,
        };
        var w = new Workspace
        {
            Groups =
            {
                new GroupModel
                {
                    Id = Guid.NewGuid(),
                    Name = "g",
                    Panes = { new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Demo" } } } },
                    HiddenPanes = { new PaneModel { Id = Guid.NewGuid(), Tabs = { hidden } } },
                },
            },
        };
        var rules = new List<(string From, string To)> { (@"\\demo-sv\share", @"T:\") };

        var r = PathReplacement.Apply(w, rules);

        var t = r.Groups[0].HiddenPanes[0].Tabs[0];
        Assert.Equal(hidden.Id, t.Id);
        Assert.Equal(@"T:\資料\見積", t.IntendedPath);
        Assert.Equal(new[] { @"T:\資料", @"T:\資料\見積" }, t.History);
        Assert.Equal(@"\\demo-sv\share\資料\見積", hidden.IntendedPath);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Apply_KeepsTheSchemaVersion_SoANewerWorkspaceIsStillRefused(int hiddenPanes)
    {
        // 0.2.3: 写しは Serialize (書く版を中身で決める) を通るが、写しの版は元の作業場の値のまま。
        // 取り込んだ新しい版の作業場が、置き換えの規則を通しただけで「読める版」に化けない
        var g = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = "g",
            Panes = { new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Demo\見積", History = { @"C:\Demo\見積" } } } } },
        };
        for (var i = 0; i < hiddenPanes; i++)
        {
            g.HiddenPanes.Add(new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Demo", History = { @"C:\Demo" } } } });
        }
        var w = new Workspace { SchemaVersion = Workspace.CurrentSchemaVersion + 1, Groups = { g } };

        var r = PathReplacement.Apply(w, new List<(string From, string To)> { (@"C:\Demo", @"D:\Demo") });

        Assert.Equal(Workspace.CurrentSchemaVersion + 1, r.SchemaVersion);
        Assert.False(TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(r).IsUsable);
    }

    // ---- 検査の前に通る (PortableBundle.Import は WorkspaceCheck より先に Apply を呼ぶ): null を踏んで落ちず、残して検査に数えさせる ----

    private static readonly List<(string From, string To)> DemoRule = new() { (@"\\demo-sv\share", @"T:\") };

    private static TabModel ShareTab(string name) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = @"\\demo-sv\share\" + name,
        History = { @"\\demo-sv\share\" + name },
    };

    private static PaneModel PaneOf(params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList() };

    private static GroupModel GroupOf(params PaneModel[] panes) => new() { Id = Guid.NewGuid(), Name = "g", Panes = panes.ToList() };

    private static Workspace Apply(Workspace w)
    {
        Workspace? r = null;
        var ex = Record.Exception(() => r = PathReplacement.Apply(w, DemoRule));
        Assert.Null(ex);
        return r!;
    }

    [Fact]
    public void Apply_NullGroup_IsSkippedAndKept()
    {
        var w = new Workspace { Groups = new List<GroupModel> { null!, GroupOf(PaneOf(ShareTab("見積"))) } };

        var r = Apply(w);

        Assert.Null(r.Groups[0]);
        Assert.Equal(@"T:\見積", r.Groups[1].Panes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Apply_NullVisiblePane_IsSkippedAndKept()
    {
        var w = new Workspace { Groups = { GroupOf(null!, PaneOf(ShareTab("見積"))) } };

        var r = Apply(w);

        Assert.Null(r.Groups[0].Panes[0]);
        Assert.Equal(@"T:\見積", r.Groups[0].Panes[1].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Apply_NullHiddenPane_IsSkippedAndKept()
    {
        var g = GroupOf(PaneOf(ShareTab("a")));
        g.HiddenPanes = new List<PaneModel> { null!, PaneOf(ShareTab("見積")) };
        var w = new Workspace { Groups = { g } };

        var r = Apply(w);

        Assert.Null(r.Groups[0].HiddenPanes[0]);
        Assert.Equal(@"T:\見積", r.Groups[0].HiddenPanes[1].Tabs[0].IntendedPath);
        Assert.Equal(@"T:\a", r.Groups[0].Panes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Apply_NullTabList_DoesNotThrow()
    {
        // null の一覧は、写し (WhenWritingNull で項目ごと書かない → 読むと既定の空の一覧) の時点で空の一覧になる (null のままは残らない)
        var nullTabs = new PaneModel { Id = Guid.NewGuid(), Tabs = null! };
        var w = new Workspace { Groups = { GroupOf(nullTabs, PaneOf(ShareTab("見積"))) } };

        var r = Apply(w);

        Assert.Empty(r.Groups[0].Panes[0].Tabs);
        Assert.Equal(@"T:\見積", r.Groups[0].Panes[1].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Apply_NullTab_IsSkippedAndKept()
    {
        var w = new Workspace { Groups = { GroupOf(PaneOf(null!, ShareTab("見積"))) } };

        var r = Apply(w);

        Assert.Null(r.Groups[0].Panes[0].Tabs[0]);
        Assert.Equal(@"T:\見積", r.Groups[0].Panes[0].Tabs[1].IntendedPath);
    }

    [Fact]
    public void Apply_NullTabInAHiddenPane_IsSkippedAndKept_LaterTabsReplaced()
    {
        var g = GroupOf(PaneOf(ShareTab("a")));
        g.HiddenPanes.Add(PaneOf(null!, ShareTab("見積"), ShareTab("資料")));
        var w = new Workspace { Groups = { g } };

        var r = Apply(w);

        var hidden = r.Groups[0].HiddenPanes[0];
        Assert.Null(hidden.Tabs[0]);
        Assert.Equal(@"T:\見積", hidden.Tabs[1].IntendedPath);
        Assert.Equal(@"T:\資料", hidden.Tabs[2].IntendedPath);
        Assert.Equal(new[] { @"T:\資料" }, hidden.Tabs[2].History);
    }

    [Fact]
    public void Apply_NullHistoryEntry_ClosedTabAndFavorite_AreSkippedAndKept()
    {
        // ApplyTab が触る履歴の要素と、閉じたタブ・お気に入りの一覧の要素も同じ
        var tab = ShareTab("見積");
        tab.History = new List<string> { null!, @"\\demo-sv\share\見積" };
        var w = new Workspace
        {
            Groups = { GroupOf(PaneOf(tab)) },
            ClosedTabs = new List<ClosedTab> { null!, new() { Tab = ShareTab("閉") } },
            Favorites = new List<Favorite> { null!, new() { Name = "共有", Path = @"\\demo-sv\share\資料" } },
        };

        var r = Apply(w);

        var t = r.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(@"T:\見積", t.IntendedPath);
        Assert.Null(t.History[0]);
        Assert.Equal(@"T:\見積", t.History[1]);
        Assert.Null(r.ClosedTabs[0]);
        Assert.Equal(@"T:\閉", r.ClosedTabs[1].Tab.IntendedPath);
        Assert.Null(r.Favorites[0]);
        Assert.Equal(@"T:\資料", r.Favorites[1].Path);
    }

    /// <summary>
    /// ルートちょうどのタブ (K:\ など) は、To が末尾の \ なしで書かれていても開ける正規形 (T:\) になる。
    /// T: のままだと Classify が Invalid にし、PC の入れ替え後にルートのタブが開けない。
    /// </summary>
    [Theory]
    [InlineData(@"K:\", @"K:", @"T:", @"T:\")]
    [InlineData(@"K:\", @"K:\", @"t:", @"T:\")]
    [InlineData(@"\\s\share\", @"\\s\share", @"U:", @"U:\")]
    [InlineData(@"\\s\share", @"\\s\share\", @"U:\", @"U:\")]
    [InlineData(@"K:\", @"K:\", @"\\srv\share\", @"\\srv\share")]
    public void Apply_ExactRoot_ReturnsNormalizedTo(string path, string from, string to, string expected)
    {
        var rules = new List<(string From, string To)> { (from, to) };
        var result = PathReplacement.Apply(path, rules);
        Assert.Equal(expected, result);
        Assert.NotEqual(PathKind.Invalid, PathNormalizer.Classify(result));
    }
}
