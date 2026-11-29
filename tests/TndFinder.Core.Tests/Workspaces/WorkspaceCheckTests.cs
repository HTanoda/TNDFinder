using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>
/// Task 6 A5: 文法は正しいが形が壊れた作業場を、今の状態に触る前に検査して直す。値はどれも架空のもの。
/// </summary>
public class WorkspaceCheckTests
{
    private static readonly FakeClock Clock = new(new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));

    private const string TabA = "{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\データ\\\\02_文書\",\"History\":[\"C:\\\\データ\\\\02_文書\"],\"HistoryIndex\":0}";

    private static Workspace Parse(string json) => WorkspaceJson.Deserialize(json);

    private static string OneGroup(string panes, string extra = "") =>
        "{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":" + panes + "}]" + extra + "}";

    private static string OnePane(string tabs) => "[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":" + tabs + "}]";

    /// <summary>直した写しを、本物のサービスに渡しても例外にならない (Repair と不変条件を通る)。</summary>
    private static WorkspaceService Load(WorkspaceCheckResult r)
    {
        Assert.True(r.IsUsable, r.Problem);
        return new WorkspaceService(r.Workspace!, Clock);
    }

    [Fact]
    public void Valid_IsUnchanged_NoRepairs_AndACopy()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));

        var r = WorkspaceCheck.Prepare(w);

        Assert.True(r.IsUsable);
        Assert.Equal(0, r.Repairs);
        Assert.NotSame(w, r.Workspace);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(r.Workspace!));
    }

    [Fact]
    public void PanesNull_IsRepaired_AndTheServiceAcceptsIt()
    {
        var w = Parse(OneGroup("null"));

        var r = WorkspaceCheck.Prepare(w);

        Assert.True(r.Repairs > 0);
        Assert.Null(w.Groups[0].Panes); // 入ってきた物には触らない
        var svc = Load(r);
        Assert.Single(svc.Workspace.Groups[0].Panes);
    }

    // ---- D6: 前の読み込み (検査なしで WorkspaceService の Repair に渡す) が受け入れていた形は、今も直して通す ----

    private const string Keep = ",\"Favorites\":[{\"Name\":\"共有\",\"Path\":\"D:\\\\共有\\\\見積\"}],\"ClosedTabs\":[{\"Tab\":" + TabA + "}]";

    public static TheoryData<string> PreviouslyAccepted => new()
    {
        "{\"Groups\":[]" + Keep + "}",
        "{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[]}]" + Keep + "}",
        "{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[]}]}]" + Keep + "}",
        "{\"ActiveGroupIndex\":9,\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"ActivePaneIndex\":-3,\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},\"Panes\":[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"ActiveTabIndex\":5,\"Tabs\":[" + TabA + "]}]}]" + Keep + "}",
    };

    [Theory]
    [MemberData(nameof(PreviouslyAccepted))]
    public void ShapesThePreviousLoadAccepted_StillPass_AndKeepTheFavoritesAndClosedTabs(string json)
    {
        // 前の読み込み: 検査なしでサービスに渡すと Repair が直して通した
        var previous = new WorkspaceService(Parse(json), Clock).Workspace;

        var now = Load(WorkspaceCheck.Prepare(Parse(json))).Workspace;

        Assert.Equal(previous.Groups.Count, now.Groups.Count);
        Assert.Equal(previous.Favorites.Select(f => f.Path), now.Favorites.Select(f => f.Path));
        Assert.Equal(previous.ClosedTabs.Count, now.ClosedTabs.Count);
        Assert.Equal(previous.ActiveGroupIndex, now.ActiveGroupIndex);
    }

    [Fact]
    public void GroupsNull_IsRepairedLikeAnEmptyList_KeepingTheRest()
    {
        var r = WorkspaceCheck.Prepare(Parse("{\"Groups\":null" + Keep + "}"));

        var ws = Load(r).Workspace;
        Assert.Single(ws.Groups);
        Assert.Single(ws.Favorites);
        Assert.Single(ws.ClosedTabs);
    }

    [Fact]
    public void NullGroupEntries_AreDropped_AndAnEmptyListGetsTheDefaultGroup()
    {
        var ws = Load(WorkspaceCheck.Prepare(Parse("{\"Groups\":[null]}"))).Workspace;

        Assert.Single(ws.Groups);
    }

    [Fact]
    public void Null_IsRejected()
    {
        Assert.False(WorkspaceCheck.Prepare(null).IsUsable);
    }

    [Fact]
    public void NewerSchemaVersion_IsRejected()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        w.SchemaVersion = Workspace.CurrentSchemaVersion + 1;

        var r = WorkspaceCheck.Prepare(w);

        Assert.False(r.IsUsable);
        Assert.Contains("新しい版", r.Problem);
    }

    [Fact]
    public void NullGroupPaneAndTabEntries_AreDropped()
    {
        var w = Parse("{\"Groups\":[null,{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},"
            + "\"Panes\":[null,{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[null," + TabA + "]}]}]}");

        var svc = Load(WorkspaceCheck.Prepare(w));

        Assert.Single(svc.Workspace.Groups);
        Assert.Single(svc.Workspace.Groups[0].Panes);
        Assert.Single(svc.Workspace.Groups[0].Panes[0].Tabs);
        Assert.Equal(@"C:\データ\02_文書", svc.Workspace.Groups[0].Panes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void TabsNull_TabPathNull_HistoryNull_ViewNull_AreRepaired()
    {
        var w = Parse(OneGroup("[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":null},"
            + "{\"Id\":\"cccccccc-0000-0000-0000-000000000002\",\"Tabs\":[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000009\",\"IntendedPath\":null,\"History\":null,\"View\":null}]}]"));

        var r = WorkspaceCheck.Prepare(w);
        var svc = Load(r);

        var tab = svc.Workspace.Groups[0].Panes[1].Tabs[0];
        Assert.Equal(WorkspaceService.PcPath, tab.IntendedPath);
        Assert.Equal(new[] { WorkspaceService.PcPath }, tab.History);
        Assert.Equal(0, tab.HistoryIndex);
        Assert.NotNull(tab.View);
        Assert.Single(svc.Workspace.Groups[0].Panes[0].Tabs);
    }

    [Fact]
    public void ViewColumns_NullEntriesNullKeysUnknownKeysAndBadWidths_AreDropped()
    {
        // Task 6 D3: "View":{"Columns":[null]} は検査を通り、画面の作り直し (FileListViewModel.ApplyView) で null を踏んだ
        var w = Parse(OneGroup(OnePane("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\データ\",\"History\":[\"C:\\\\データ\"],"
            + "\"View\":{\"Columns\":[null,{\"PropertyKey\":null,\"Width\":100},{\"PropertyKey\":\"System.Unknown\",\"Width\":100},{\"PropertyKey\":\"System.Size\",\"Width\":0},"
            + "{\"PropertyKey\":\"System.ItemNameDisplay\",\"Width\":240}]}}]")));

        var r = WorkspaceCheck.Prepare(w);

        var cols = Load(r).Workspace.Groups[0].Panes[0].Tabs[0].View.Columns;
        Assert.Equal(new[] { "System.ItemNameDisplay" }, cols.Select(c => c.PropertyKey));
        Assert.True(r.Repairs >= 4);
    }

    [Fact]
    public void ViewColumnsNull_BecomesEmpty()
    {
        var w = Parse(OneGroup(OnePane("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\データ\",\"History\":[\"C:\\\\データ\"],\"View\":{\"Columns\":null}}]")));

        Assert.NotNull(Load(WorkspaceCheck.Prepare(w)).Workspace.Groups[0].Panes[0].Tabs[0].View.Columns);
    }

    [Fact]
    public void HistoryIndexOutOfRange_AndNullHistoryEntries_AreRepaired()
    {
        var w = Parse(OneGroup(OnePane("[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"IntendedPath\":\"C:\\\\データ\",\"History\":[\"C:\\\\\",null,\"C:\\\\データ\"],\"HistoryIndex\":7}]")));

        var tab = Load(WorkspaceCheck.Prepare(w)).Workspace.Groups[0].Panes[0].Tabs[0];

        Assert.Equal(new[] { @"C:\", @"C:\データ" }, tab.History);
        Assert.Equal(1, tab.HistoryIndex);
    }

    [Fact]
    public void DuplicateAndEmptyIds_GetNewIds()
    {
        // 2 つのペインに同じ ID のタブ、グループの ID が空
        var w = Parse("{\"Groups\":[{\"Id\":\"00000000-0000-0000-0000-000000000000\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Cols2\",\"Ratios\":[0.5]},\"Panes\":["
            + "{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[" + TabA + "]},"
            + "{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[" + TabA + "]}]}]}");

        var ws = Load(WorkspaceCheck.Prepare(w)).Workspace;

        var g = ws.Groups[0];
        Assert.NotEqual(Guid.Empty, g.Id);
        Assert.NotEqual(g.Panes[0].Id, g.Panes[1].Id);
        Assert.NotEqual(g.Panes[0].Tabs[0].Id, g.Panes[1].Tabs[0].Id);
        Assert.Equal(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), g.Panes[0].Tabs[0].Id); // 最初の 1 つはそのまま
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Kind\":\"Cols2\",\"Ratios\":null}")]
    [InlineData("{\"Kind\":\"Cols2\",\"Ratios\":[0.5,0.5,0.5]}")]
    [InlineData("{\"Kind\":\"Cols2\",\"Ratios\":[1.5]}")]
    [InlineData("{\"Kind\":99,\"Ratios\":[]}")]
    public void BrokenLayout_IsRepairedToADefault(string layout)
    {
        var w = Parse("{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Layout\":" + layout + ",\"Panes\":"
            + "[{\"Id\":\"cccccccc-0000-0000-0000-000000000001\",\"Tabs\":[" + TabA + "]},{\"Id\":\"cccccccc-0000-0000-0000-000000000002\",\"Tabs\":[]}]}]}");

        var r = WorkspaceCheck.Prepare(w);

        Assert.True(r.Repairs > 0);
        var l = Load(r).Workspace.Groups[0].Layout;
        Assert.True(Enum.IsDefined(l.Kind));
        Assert.Equal(PaneLayout.Default(l.Kind).Ratios.Length, l.Ratios.Length);
        Assert.All(l.Ratios, x => Assert.InRange(x, 0.0001, 0.9999));
    }

    [Fact]
    public void BrokenClosedTabsAndFavorites_AreDropped()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]"),
            ",\"ClosedTabs\":[null,{\"Tab\":null},{\"Tab\":" + TabA.Replace("0001\"", "0002\"", StringComparison.Ordinal) + "}],"
            + "\"Favorites\":[null,{\"Name\":\"共有\",\"Path\":null},{\"Name\":null,\"Path\":\"D:\\\\共有\\\\見積\"}]"));

        var ws = Load(WorkspaceCheck.Prepare(w)).Workspace;

        Assert.Single(ws.ClosedTabs);
        Assert.Single(ws.Favorites);
        Assert.Equal("", ws.Favorites[0].Name);
        Assert.Equal(@"D:\共有\見積", ws.Favorites[0].Path);
    }

    [Fact]
    public void ClosedTabsOverTheCap_AreTrimmedKeepingTheNewest()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        for (var i = 0; i < WorkspaceService.MaxClosedTabs + 5; i++)
        {
            w.ClosedTabs.Add(new ClosedTab { Index = i, Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = "PC", History = { "PC" } } });
        }

        var ws = Load(WorkspaceCheck.Prepare(w)).Workspace;

        Assert.Equal(WorkspaceService.MaxClosedTabs, ws.ClosedTabs.Count);
        Assert.Equal(0, ws.ClosedTabs[0].Index); // 先頭が最新 (PushClosed は先頭に入れる)
    }

    [Fact]
    public void ClosedTabsOverTheCap_CountAsRepairs()
    {
        // Task 6 N12 の裁定: 読み込みで切り詰める (WorkspaceService) のは残すが、直した数に入れる (N7 で、上書きの前に写しを残す)
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        for (var i = 0; i < WorkspaceService.MaxClosedTabs + 5; i++)
        {
            w.ClosedTabs.Add(new ClosedTab { Index = i, Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = "PC", History = { "PC" } } });
        }
        var atTheCap = Parse(OneGroup(OnePane("[" + TabA + "]")));
        for (var i = 0; i < WorkspaceService.MaxClosedTabs; i++)
        {
            atTheCap.ClosedTabs.Add(new ClosedTab { Index = i, Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = "PC", History = { "PC" } } });
        }

        var over = WorkspaceCheck.Prepare(w);
        var at = WorkspaceCheck.Prepare(atTheCap);

        Assert.Equal(5, over.Repairs);
        Assert.Equal(0, at.Repairs);
    }

    // ---- 0.2.4 K03: タブのグループ化 (知らない値は null にして 1 つと数える) ----

    private static TabModel TabWithGroupBy(string path, string? groupBy) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = path,
        History = { path },
        GroupBy = groupBy,
    };

    [Fact]
    public void Check_UnknownGroupBy_BecomesNull_Counts1()
    {
        const string Unknown = "System.NoSuchColumn";

        // 開いているタブ
        var open = Parse(OneGroup(OnePane("[" + TabA + "]")));
        open.Groups[0].Panes[0].Tabs[0].GroupBy = Unknown;
        var openResult = WorkspaceCheck.Prepare(open);
        Assert.Equal(1, openResult.Repairs);
        Assert.Null(openResult.Workspace!.Groups[0].Panes[0].Tabs[0].GroupBy);

        // 非表示のペインのタブ
        var hidden = Parse(OneGroup(OnePane("[" + TabA + "]")));
        hidden.Groups[0].HiddenPanes = new List<PaneModel>
        {
            new() { Id = Guid.NewGuid(), Tabs = { TabWithGroupBy(@"C:\Demo\見積", Unknown) } },
        };
        var hiddenResult = WorkspaceCheck.Prepare(hidden);
        Assert.Equal(1, hiddenResult.Repairs);
        Assert.Null(hiddenResult.Workspace!.Groups[0].HiddenPanes[0].Tabs[0].GroupBy);

        // 閉じたタブ
        var closed = Parse(OneGroup(OnePane("[" + TabA + "]")));
        closed.ClosedTabs.Add(new ClosedTab { Index = 0, Tab = TabWithGroupBy(@"C:\Demo\企画_01", Unknown) });
        var closedResult = WorkspaceCheck.Prepare(closed);
        Assert.Equal(1, closedResult.Repairs);
        Assert.Null(closedResult.Workspace!.ClosedTabs[0].Tab.GroupBy);
    }

    [Fact]
    public void Check_KnownGroupBy_IsKept_NoRepairs()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        w.Groups[0].Panes[0].Tabs[0].GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(0, r.Repairs);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Modified, r.Workspace!.Groups[0].Panes[0].Tabs[0].GroupBy);
    }

    // ---- 0.2.5 L: 畳んだグループのキー (null・空・重なりを落とし、200 で切る。GroupBy が無ければ捨てる) ----

    [Fact]
    public void TabContent_CollapsedGroups_DropsNullEmptyDuplicates_CountsEach()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        tab.CollapsedGroups = new List<string> { "a", null!, "", "b", "a", "c" };

        var r = WorkspaceCheck.Prepare(w);

        // null 1、空 1、重なり 1
        Assert.Equal(3, r.Repairs);
        Assert.Equal(new[] { "a", "b", "c" }, r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void TabContent_CollapsedGroups_CaseDifferenceIsNotADuplicate()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Type;
        tab.CollapsedGroups = new List<string> { "kind.Doc", "kind.doc" };

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(0, r.Repairs);
        Assert.Equal(new[] { "kind.Doc", "kind.doc" }, r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void TabContent_CollapsedGroups_Over200_KeepsTheLast200_CountsOnce()
    {
        // 裁定 R1: 先頭から捨てて後ろの 200 を残す
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Type;
        tab.CollapsedGroups = Enumerable.Range(0, 205).Select(i => "key." + i).ToList();

        var r = WorkspaceCheck.Prepare(w);

        var kept = r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups!;
        Assert.Equal(1, r.Repairs);
        Assert.Equal(WorkspaceService.MaxCollapsedGroups, kept.Count);
        Assert.Equal("key.5", kept[0]);
        Assert.Equal("key.204", kept[^1]);
    }

    [Fact]
    public void TabContent_CollapsedGroups_ManyDuplicates_KeepsAListNoLargerThanItNeeds()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Type;
        tab.CollapsedGroups = Enumerable.Repeat("a", 5000).ToList();

        var r = WorkspaceCheck.Prepare(w);

        var kept = r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups!;
        Assert.Equal(new[] { "a" }, kept);
        Assert.Equal(4999, r.Repairs);
        Assert.Equal(1, kept.Capacity);
    }

    [Fact]
    public void TabContent_CollapsedGroups_Exactly200_NoRepair()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Type;
        tab.CollapsedGroups = Enumerable.Range(0, 200).Select(i => "key." + i).ToList();

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(0, r.Repairs);
        Assert.Equal(200, r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups!.Count);
    }

    [Fact]
    public void TabContent_NoGroupBy_ClearsCollapsedGroups()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = null;
        tab.CollapsedGroups = new List<string> { "date.today" };

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(1, r.Repairs);
        Assert.Null(r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void TabContent_UnknownGroupBy_ClearsCollapsedGroups_CountsEachRepair()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = "System.NoSuchColumn";
        tab.CollapsedGroups = new List<string> { "x" };

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(2, r.Repairs); // 知らない列 1、畳みの破棄 1
        Assert.Null(r.Workspace!.Groups[0].Panes[0].Tabs[0].GroupBy);
        Assert.Null(r.Workspace.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void TabContent_EmptyCollapsedGroups_BecomesNull_WithoutCounting()
    {
        var w = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        tab.CollapsedGroups = new List<string>();

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(0, r.Repairs); // 空は「畳んだ物なし」と同じ。数えず、null に正す
        Assert.Null(r.Workspace!.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
    }

    [Fact]
    public void TabContent_CollapsedGroups_HiddenPaneAndClosedTab_AreChecked()
    {
        var hidden = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var hiddenTab = TabWithGroupBy(@"C:\Demo\見積", null);
        hiddenTab.CollapsedGroups = new List<string> { "k" };
        hidden.Groups[0].HiddenPanes = new List<PaneModel> { new() { Id = Guid.NewGuid(), Tabs = { hiddenTab } } };
        var hiddenResult = WorkspaceCheck.Prepare(hidden);
        Assert.Equal(1, hiddenResult.Repairs);
        Assert.Null(hiddenResult.Workspace!.Groups[0].HiddenPanes[0].Tabs[0].CollapsedGroups);

        var closed = Parse(OneGroup(OnePane("[" + TabA + "]")));
        var closedTab = TabWithGroupBy(@"C:\Demo\企画_01", TndFinder.Core.Listing.ListingColumns.Modified);
        closedTab.CollapsedGroups = new List<string> { "k", "k" };
        closed.ClosedTabs.Add(new ClosedTab { Index = 0, Tab = closedTab });
        var closedResult = WorkspaceCheck.Prepare(closed);
        Assert.Equal(1, closedResult.Repairs);
        Assert.Equal(new[] { "k" }, closedResult.Workspace!.ClosedTabs[0].Tab.CollapsedGroups);
    }

    // ---- 0.2.3 J08: 非表示のペインと種類ごとの比 (設計書 3.4 の最後、3.7) ----
    // 主張は Load (サービスの Repair と不変条件) の前に、検査の結果の上で行う

    private const string TabB = "{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"IntendedPath\":\"\\\\\\\\demo-sv\\\\share\",\"History\":[\"\\\\\\\\demo-sv\\\\share\"],\"HistoryIndex\":0}";

    private static string Hidden(string id, string tabs) => "{\"Id\":\"" + id + "\",\"Tabs\":" + tabs + "}";

    private static string GroupWithHidden(string groupId, string visiblePaneId, string visibleTabs, string hiddenPanes, string extra = "") =>
        "{\"Id\":\"" + groupId + "\",\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},"
        + "\"Panes\":[{\"Id\":\"" + visiblePaneId + "\",\"Tabs\":" + visibleTabs + "}],\"HiddenPanes\":" + hiddenPanes + extra + "}";

    private const string G1 = "bbbbbbbb-0000-0000-0000-000000000001";
    private const string G2 = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string P1 = "cccccccc-0000-0000-0000-000000000001";
    private const string P2 = "cccccccc-0000-0000-0000-000000000002";

    [Fact]
    public void ValidHiddenPanesAndRatios_NoRepairs()
    {
        var w = Parse("{\"SchemaVersion\":2,\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[" + Hidden(P2, "[" + TabB + "]") + "]",
            ",\"RatiosByKind\":{\"Cols2\":[0.4],\"Grid2x2\":[0.3,0.7],\"Single\":[]}") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        Assert.Equal(0, r.Repairs);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(r.Workspace!));
        Load(r);
    }

    [Fact]
    public void Version2_IsAccepted()
    {
        var w = Parse("{\"SchemaVersion\":2,\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[" + Hidden(P2, "[" + TabB + "]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        Assert.True(r.IsUsable, r.Problem);
        Assert.Single(Load(r).Workspace.Groups[0].HiddenPanes);
    }

    [Fact]
    public void Check_HiddenPaneIdDuplicatesAVisiblePane_IsReassigned()
    {
        // 非表示のペインが見えるペインと同じ Id: 見える方が Id を保ち、非表示の方に新しい Id
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[" + Hidden(P1, "[" + TabB + "]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var g = r.Workspace!.Groups[0];
        Assert.Equal(Guid.Parse(P1), g.Panes[0].Id);
        Assert.NotEqual(Guid.Parse(P1), g.HiddenPanes[0].Id);
        Assert.NotEqual(Guid.Empty, g.HiddenPanes[0].Id);
        Assert.Equal(1, r.Repairs);
        Load(r);
    }

    [Fact]
    public void Check_HiddenPaneIdDuplicatesAVisiblePaneOfALaterGroup_TheVisibleKeepsItsId()
    {
        // 前の親タブの非表示のペインと、後の親タブの見えるペインが同じ Id: 親タブの順ではなく、見えるペインを先に数える
        var w = Parse("{\"Groups\":["
            + GroupWithHidden(G1, P1, "[" + TabA + "]", "[" + Hidden(P2, "[" + TabB + "]") + "]") + ","
            + GroupWithHidden(G2, P2, "[" + TabA.Replace("0001\"", "0003\"", StringComparison.Ordinal) + "]", "[]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var ws = r.Workspace!;
        Assert.Equal(Guid.Parse(P2), ws.Groups[1].Panes[0].Id);
        Assert.NotEqual(Guid.Parse(P2), ws.Groups[0].HiddenPanes[0].Id);
        Assert.Equal(1, r.Repairs);
        Load(r);
    }

    [Fact]
    public void Check_HiddenTabIdDuplicate_IsReassigned()
    {
        // 非表示のペインのタブが、見えるペインのタブと同じ Id: 見える方が保つ
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[" + Hidden(P2, "[" + TabA + "]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var g = r.Workspace!.Groups[0];
        Assert.Equal(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), g.Panes[0].Tabs[0].Id);
        Assert.NotEqual(g.Panes[0].Tabs[0].Id, g.HiddenPanes[0].Tabs[0].Id);
        Assert.Equal(1, r.Repairs);
        Load(r);
    }

    [Fact]
    public void Check_HiddenPaneWithNoTabs_IsDropped()
    {
        // タブが 0 個 (空・null の一覧・null の要素だけ) の非表示のペインは落とす (見えるペインのように PC を足さない)
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]",
            "[" + Hidden("cccccccc-0000-0000-0000-000000000003", "[]") + "," + Hidden(P2, "[" + TabB + "]") + ","
            + Hidden("cccccccc-0000-0000-0000-000000000004", "null") + "," + Hidden("cccccccc-0000-0000-0000-000000000005", "[null]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var hidden = Assert.Single(r.Workspace!.Groups[0].HiddenPanes);
        Assert.Equal(Guid.Parse(P2), hidden.Id);
        // 空 1 + (null の一覧 1 + 空 1) + (null の要素 1 + 空 1)
        Assert.Equal(5, r.Repairs);
        Load(r);
    }

    [Fact]
    public void Check_NullHiddenPanesList_BecomesEmpty()
    {
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "null") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        Assert.NotNull(r.Workspace!.Groups[0].HiddenPanes);
        Assert.Empty(r.Workspace.Groups[0].HiddenPanes);
        Assert.Equal(1, r.Repairs);
        Assert.Null(w.Groups[0].HiddenPanes); // 入ってきた物には触らない
        Load(r);
    }

    [Fact]
    public void Check_NullRatiosByKind_BecomesEmpty()
    {
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[]", ",\"RatiosByKind\":null") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        Assert.NotNull(r.Workspace!.Groups[0].RatiosByKind);
        Assert.Empty(r.Workspace.Groups[0].RatiosByKind);
        Assert.Equal(1, r.Repairs);
        var svc = Load(r);
        // 壊れた形のままなら ChangeLayout が例外になる (Task 7 のレビュー)
        svc.ChangeLayout(svc.Workspace.Groups[0], SplitKind.Cols2);
        Assert.Equal(2, svc.Workspace.Groups[0].Panes.Count);
    }

    [Fact]
    public void Check_NullHiddenPaneElement_IsDropped()
    {
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[null," + Hidden(P2, "[null," + TabB + "]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var hidden = Assert.Single(r.Workspace!.Groups[0].HiddenPanes);
        Assert.Single(hidden.Tabs);
        Assert.Equal(2, r.Repairs);
        Load(r);
    }

    [Fact]
    public void Check_HiddenTabContent_IsRepairedLikeAVisibleTab()
    {
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]",
            "[" + Hidden(P2, "[{\"Id\":\"aaaaaaaa-0000-0000-0000-000000000009\",\"IntendedPath\":null,\"History\":null,\"View\":null}]") + "]") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var tab = r.Workspace!.Groups[0].HiddenPanes[0].Tabs[0];
        Assert.Equal(WorkspaceService.PcPath, tab.IntendedPath);
        Assert.Equal(new[] { WorkspaceService.PcPath }, tab.History);
        Assert.NotNull(tab.View);
        Load(r);
    }

    [Fact]
    public void Check_RatiosByKind_BadEntries_AreDropped()
    {
        // 個数違い (Grid2x2 に 1 つ)・範囲の外 (1.5、0)・定義に無い種類 (99)・null。残るのは Cols2 だけ
        var w = Parse("{\"Groups\":[" + GroupWithHidden(G1, P1, "[" + TabA + "]", "[]",
            ",\"RatiosByKind\":{\"Cols2\":[0.4],\"Grid2x2\":[0.5],\"Rows2\":[1.5],\"Cols3\":[0,0.5],\"99\":[0.5],\"Rows3\":null}") + "]}");

        var r = WorkspaceCheck.Prepare(w);

        var ratios = r.Workspace!.Groups[0].RatiosByKind;
        Assert.Equal(new[] { SplitKind.Cols2 }, ratios.Keys);
        Assert.Equal(new[] { 0.4 }, ratios[SplitKind.Cols2]);
        Assert.Equal(5, r.Repairs);
        Load(r);
    }

    [Fact]
    public void NextSchemaVersion_IsRejected()
    {
        var w = Parse("{\"SchemaVersion\":3,\"Groups\":[]}");
        Assert.Equal(Workspace.CurrentSchemaVersion + 1, w.SchemaVersion);

        Assert.False(WorkspaceCheck.Prepare(w).IsUsable);
    }
}
