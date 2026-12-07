using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

public class WorkspaceServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(T0);
    private int _changed;

    private static TabModel Tab(string path, bool pinned = false, bool locked = false) => new()
    {
        Id = Guid.NewGuid(),
        IntendedPath = path,
        History = new List<string> { path },
        HistoryIndex = 0,
        Pinned = pinned,
        Locked = locked,
    };

    private static PaneModel Pane(params TabModel[] tabs) => new()
    {
        Id = Guid.NewGuid(),
        Tabs = tabs.ToList(),
    };

    private static GroupModel Group(SplitKind kind, params PaneModel[] panes) => new()
    {
        Id = Guid.NewGuid(),
        Name = "g",
        Layout = PaneLayout.Default(kind),
        Panes = panes.ToList(),
    };

    private WorkspaceService Make(params GroupModel[] groups)
    {
        var ws = new Workspace { Groups = groups.ToList() };
        var svc = new WorkspaceService(ws, _clock);
        svc.Changed += () => _changed++;
        return svc;
    }

    private static IEnumerable<string> Paths(PaneModel p) => p.Tabs.Select(t => t.IntendedPath);

    [Fact]
    public void OpenTab_AppendsAndActivates()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));

        var tab = svc.OpenTab(pane, @"C:\b");

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { @"C:\a", @"C:\b" }, Paths(pane));
        Assert.Same(tab, pane.Tabs[1]);
        Assert.Equal(1, pane.ActiveTabIndex);
        Assert.Same(tab, svc.ActiveTab);
        Assert.Equal(new[] { @"C:\b" }, tab.History);
        Assert.Equal(0, tab.HistoryIndex);
        Assert.Equal(T0, tab.LastActivated);
        Assert.NotEqual(Guid.Empty, tab.Id);
    }

    // ---- 0.2.4 K03: タブごとのグループ化 ----

    [Fact]
    public void SetGroupBy_Changes_RaisesOnce()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Type);

        Assert.Equal(1, _changed);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Type, tab.GroupBy);
    }

    [Fact]
    public void SetGroupBy_SameValue_DoesNotRaise()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Size);
        _changed = 0;

        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Size);
        Assert.Equal(0, _changed);

        // なし (null) から null も同じ
        var other = Tab(@"C:\Demo\企画_01");
        var svc2 = Make(Group(SplitKind.Single, Pane(other)));
        _changed = 0;
        svc2.SetGroupBy(other, null);
        Assert.Equal(0, _changed);
        Assert.Null(other.GroupBy);
    }

    [Theory]
    [InlineData("System.NoSuchColumn")]
    [InlineData("")]
    public void SetGroupBy_UnknownValue_StoresNull(string unknown)
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Name);
        _changed = 0;

        svc.SetGroupBy(tab, unknown);

        Assert.Null(tab.GroupBy);
        Assert.Equal(1, _changed); // 名前から「なし」へ変わったので 1 回
    }

    [Fact]
    public void SetGroupBy_TabInHiddenPane_Works()
    {
        var visible = Pane(Tab(@"C:\Demo\a"));
        var hiddenTab = Tab(@"C:\Demo\見積");
        var hidden = Pane(hiddenTab);
        var group = Group(SplitKind.Single, visible);
        group.HiddenPanes = new List<PaneModel> { hidden };
        var svc = Make(group);

        svc.SetGroupBy(hiddenTab, TndFinder.Core.Listing.ListingColumns.Modified);

        Assert.Equal(1, _changed);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Modified, hiddenTab.GroupBy);
    }

    [Fact]
    public void OpenTab_WithGroupBy_CarriesIt()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));

        var tab = svc.OpenTab(pane, @"C:\Demo\見積", groupBy: TndFinder.Core.Listing.ListingColumns.Type);

        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Type, tab.GroupBy);
    }

    [Fact]
    public void OpenTab_Default_GroupByIsNull()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));

        Assert.Null(svc.OpenTab(pane, @"C:\b").GroupBy);
    }

    [Fact]
    public void CloseAndReopen_KeepsGroupBy()
    {
        var b = Tab(@"C:\b");
        var pane = Pane(Tab(@"C:\a"), b);
        var svc = Make(Group(SplitKind.Single, pane));
        svc.SetGroupBy(b, TndFinder.Core.Listing.ListingColumns.Size);
        svc.CloseTab(b);

        var reopened = svc.ReopenLastClosed();

        Assert.Same(b, reopened);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Size, reopened!.GroupBy);
    }

    // ---- 0.2.5 L: 畳んだグループのキー (タブごと) ----

    private static string[] Keys(int count, int from = 0) => Enumerable.Range(from, count).Select(i => "key." + i).ToArray();

    // 畳んだキーを持てるのは、グループ化のあるタブだけ
    private static TabModel GroupedTab(string path)
    {
        var tab = Tab(path);
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        return tab;
    }

    [Fact]
    public void SetGroupCollapsed_Adds_Raises()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        var changed1 = svc.SetGroupCollapsed(tab, "date.today", true);
        var changed2 = svc.SetGroupCollapsed(tab, "date.older", true);

        Assert.True(changed1);
        Assert.True(changed2);
        Assert.Equal(2, _changed);
        Assert.Equal(new[] { "date.today", "date.older" }, tab.CollapsedGroups);
    }

    [Fact]
    public void SetGroupCollapsed_SameState_NoRaise()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupCollapsed(tab, "date.today", true);
        _changed = 0;

        var again = svc.SetGroupCollapsed(tab, "date.today", true);
        var openUnknown = svc.SetGroupCollapsed(tab, "date.older", false);

        Assert.False(again);
        Assert.False(openUnknown);
        Assert.Equal(0, _changed);
        Assert.Equal(new[] { "date.today" }, tab.CollapsedGroups);
    }

    [Fact]
    public void SetGroupCollapsed_Remove_LastOne_BecomesNull()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupCollapsed(tab, "a", true);
        svc.SetGroupCollapsed(tab, "b", true);
        _changed = 0;

        Assert.True(svc.SetGroupCollapsed(tab, "a", false));
        Assert.Equal(new[] { "b" }, tab.CollapsedGroups);
        Assert.True(svc.SetGroupCollapsed(tab, "b", false));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void SetGroupCollapsed_Over200_DropsOldest()
    {
        // 裁定 R1: 200 を超えたら先頭 (古い物) から捨て、後ろの 200 を残す
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        tab.CollapsedGroups = Keys(WorkspaceService.MaxCollapsedGroups).ToList();

        var changed = svc.SetGroupCollapsed(tab, "newest", true);

        Assert.True(changed);
        Assert.Equal(WorkspaceService.MaxCollapsedGroups, tab.CollapsedGroups!.Count);
        Assert.DoesNotContain("key.0", tab.CollapsedGroups);
        Assert.Equal("key.1", tab.CollapsedGroups[0]);
        Assert.Equal("newest", tab.CollapsedGroups[^1]);
    }

    [Fact]
    public void SetGroupCollapsed_TabInHiddenPane_Works()
    {
        var hiddenTab = GroupedTab(@"C:\Demo\見積");
        var group = Group(SplitKind.Single, Pane(Tab(@"C:\Demo\a")));
        group.HiddenPanes = new List<PaneModel> { Pane(hiddenTab) };
        var svc = Make(group);

        Assert.True(svc.SetGroupCollapsed(hiddenTab, "k", true));
        Assert.True(svc.SetCollapsedGroups(hiddenTab, new[] { "x", "y" }));

        Assert.Equal(2, _changed);
        Assert.Equal(new[] { "x", "y" }, hiddenTab.CollapsedGroups);
    }

    [Fact]
    public void SetGroupCollapsed_TabNotInWorkspace_Throws()
    {
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\a"))));

        Assert.Throws<ArgumentException>(() => svc.SetGroupCollapsed(Tab(@"C:\b"), "k", true));
        Assert.Throws<ArgumentException>(() => svc.SetCollapsedGroups(Tab(@"C:\b"), new[] { "k" }));
    }

    [Fact]
    public void SetCollapsedGroups_Replaces_DropsDuplicates()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupCollapsed(tab, "old", true);
        _changed = 0;

        var changed = svc.SetCollapsedGroups(tab, new[] { "a", "b", "a", "c", "b" });

        Assert.True(changed);
        Assert.Equal(1, _changed);
        Assert.Equal(new[] { "a", "b", "c" }, tab.CollapsedGroups);
    }

    [Fact]
    public void SetCollapsedGroups_SameContent_NoRaise_DifferentOrderIsAChange()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetCollapsedGroups(tab, new[] { "a", "b" });
        _changed = 0;

        Assert.False(svc.SetCollapsedGroups(tab, new[] { "a", "b" }));
        Assert.False(svc.SetCollapsedGroups(tab, new[] { "a", "b", "a" })); // 重なりを落とすと同じ
        Assert.Equal(0, _changed);

        // 並びは古い物から捨てる順を決めるので、同じ集合でも並びが違えば内容が変わったと数える
        Assert.True(svc.SetCollapsedGroups(tab, new[] { "b", "a" }));
        Assert.Equal(1, _changed);
        Assert.Equal(new[] { "b", "a" }, tab.CollapsedGroups);
    }

    [Fact]
    public void SetCollapsedGroups_Empty_BecomesNull_AndNoRaiseWhenAlreadyNull()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.False(svc.SetCollapsedGroups(tab, Array.Empty<string>()));
        Assert.Equal(0, _changed);

        svc.SetGroupCollapsed(tab, "a", true);
        _changed = 0;
        Assert.True(svc.SetCollapsedGroups(tab, Array.Empty<string>()));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetCollapsedGroups_Over200_KeepsTheLast200()
    {
        // 裁定 R1: 先頭から捨てて、後ろの 200 を残す
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.SetCollapsedGroups(tab, Keys(WorkspaceService.MaxCollapsedGroups + 5));

        Assert.Equal(WorkspaceService.MaxCollapsedGroups, tab.CollapsedGroups!.Count);
        Assert.Equal("key.5", tab.CollapsedGroups[0]);
        Assert.Equal("key.204", tab.CollapsedGroups[^1]);
    }

    [Fact]
    public void SetCollapsedGroups_CopiesTheInput()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        var input = new List<string> { "a", "b" };

        svc.SetCollapsedGroups(tab, input);
        input.Add("c");

        Assert.Equal(new[] { "a", "b" }, tab.CollapsedGroups);
    }

    [Fact]
    public void SetGroupBy_Changed_ClearsCollapsedGroups()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Modified);
        svc.SetGroupCollapsed(tab, "date.today", true);
        _changed = 0;

        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Type);

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(1, _changed); // 値の変更と畳みの解除で 1 回
    }

    [Fact]
    public void SetGroupBy_ToNone_ClearsCollapsedGroups()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Modified);
        svc.SetGroupCollapsed(tab, "date.today", true);

        svc.SetGroupBy(tab, null);

        Assert.Null(tab.GroupBy);
        Assert.Null(tab.CollapsedGroups);
    }

    [Fact]
    public void SetGroupBy_Same_KeepsCollapsedGroups()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Modified);
        svc.SetGroupCollapsed(tab, "date.today", true);
        _changed = 0;

        svc.SetGroupBy(tab, TndFinder.Core.Listing.ListingColumns.Modified);

        Assert.Equal(new[] { "date.today" }, tab.CollapsedGroups);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void OpenTab_WithCollapsedGroups_CopiesTheList()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));
        var passed = new List<string> { "date.today", "date.older" };

        var tab = svc.OpenTab(pane, @"C:\Demo\見積", groupBy: TndFinder.Core.Listing.ListingColumns.Modified, collapsedGroups: passed);
        passed.Add("date.week");
        passed[0] = "changed";

        Assert.Equal(new[] { "date.today", "date.older" }, tab.CollapsedGroups);
        Assert.NotSame(passed, tab.CollapsedGroups);
    }

    [Fact]
    public void OpenTab_Default_CollapsedGroupsIsNull()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));

        var modified = TndFinder.Core.Listing.ListingColumns.Modified;
        Assert.Null(svc.OpenTab(pane, @"C:\b").CollapsedGroups);
        // 空の入力は、グループ化があっても null (正規化を通る)
        Assert.Null(svc.OpenTab(pane, @"C:\c", groupBy: modified, collapsedGroups: Array.Empty<string>()).CollapsedGroups);
        // グループ化の無いタブには、渡されても持たせない
        Assert.Null(svc.OpenTab(pane, @"C:\d", collapsedGroups: new[] { "date.today" }).CollapsedGroups);
    }

    // ---- グループ化の無いタブは畳んだキーを持たない (起動時の検査が捨てて直した数に入れるため) ----

    [Fact]
    public void SetGroupCollapsed_UngroupedTab_Collapse_ReturnsFalse_NoRaise()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.False(svc.SetGroupCollapsed(tab, "date.today", true));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SetGroupCollapsed_UngroupedTab_Open_RemovesAnExistingKey()
    {
        var tab = Tab(@"C:\Demo\見積");
        tab.CollapsedGroups = new List<string> { "date.today", "date.older" };
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        // 読み込みが直す前の形 (サービスの Repair は畳みを触らない)

        Assert.True(svc.SetGroupCollapsed(tab, "date.today", false));

        Assert.Equal(new[] { "date.older" }, tab.CollapsedGroups);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetCollapsedGroups_UngroupedTab_NoKeys_ReturnsFalse_NoRaise()
    {
        var tab = Tab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.False(svc.SetCollapsedGroups(tab, new[] { "a", "b" }));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SetCollapsedGroups_UngroupedTab_HoldingKeys_ClearsThem_AsAChange()
    {
        var tab = Tab(@"C:\Demo\見積");
        tab.CollapsedGroups = new List<string> { "a" };
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.True(svc.SetCollapsedGroups(tab, new[] { "x" }));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetCollapsedGroups_AlreadyEmptyList_BecomesNull_StillNoRaise()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        tab.CollapsedGroups = new List<string>();
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.False(svc.SetCollapsedGroups(tab, Array.Empty<string>()));

        Assert.Null(tab.CollapsedGroups);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SetCollapsedGroups_ManyDuplicates_AttachesAListNoLargerThanItNeeds()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        var input = Enumerable.Repeat("a", 5000).ToList();

        svc.SetCollapsedGroups(tab, input);

        Assert.Equal(new[] { "a" }, tab.CollapsedGroups);
        Assert.Equal(1, tab.CollapsedGroups!.Capacity);
    }

    [Fact]
    public void SetCollapsedGroups_Over200_AttachesAListOfExactlyThe200()
    {
        var tab = GroupedTab(@"C:\Demo\見積");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.SetCollapsedGroups(tab, Keys(1000));

        Assert.Equal(WorkspaceService.MaxCollapsedGroups, tab.CollapsedGroups!.Count);
        Assert.Equal(WorkspaceService.MaxCollapsedGroups, tab.CollapsedGroups.Capacity);
    }

    [Fact]
    public void ReopenClosed_RestoresCollapsedGroups()
    {
        // 閉じたタブは TabModel をそのまま持つので、実装の前から通る見張り
        var b = Tab(@"C:\b");
        var pane = Pane(Tab(@"C:\a"), b);
        var svc = Make(Group(SplitKind.Single, pane));
        svc.SetGroupBy(b, TndFinder.Core.Listing.ListingColumns.Modified);
        svc.SetGroupCollapsed(b, "date.today", true);
        svc.CloseTab(b);

        var reopened = svc.ReopenLastClosed();

        Assert.Same(b, reopened);
        Assert.Equal(new[] { "date.today" }, reopened!.CollapsedGroups);
    }

    [Theory]
    [InlineData(false, false, TabCloseKind.Close)]
    [InlineData(true, false, TabCloseKind.ConfirmFirst)]
    [InlineData(false, true, TabCloseKind.Never)]
    [InlineData(true, true, TabCloseKind.Never)]
    public void CloseKindOf_PinnedConfirms_LockedNeverCloses(bool pinned, bool locked, TabCloseKind expected)
    {
        Assert.Equal(expected, WorkspaceService.CloseKindOf(Tab(@"C:\a", pinned, locked)));
    }

    [Fact]
    public void CloseKindFor_PinnedOnlyPcTab_IsNever_BecauseClosingChangesNothing()
    {
        var pc = Tab(WorkspaceService.PcPath, pinned: true);
        var pane = Pane(pc);
        var svc = Make(Group(SplitKind.Single, pane));

        Assert.Equal(TabCloseKind.Never, svc.CloseKindFor(pc));

        svc.CloseTab(pc);
        Assert.Equal(0, _changed);
        Assert.Same(pc, Assert.Single(pane.Tabs));
    }

    [Theory]
    [InlineData(@"C:\a", false)] // the only tab, not PC: closing replaces it with a PC tab
    [InlineData("PC", true)]      // PC with another tab beside it: closing removes it
    public void CloseKindFor_PinnedTabWhoseCloseChangesSomething_StillConfirms(string path, bool withOther)
    {
        var pinned = Tab(path, pinned: true);
        var pane = withOther ? Pane(pinned, Tab(@"C:\b")) : Pane(pinned);
        var svc = Make(Group(SplitKind.Single, pane));

        Assert.Equal(TabCloseKind.ConfirmFirst, svc.CloseKindFor(pinned));
    }

    [Fact]
    public void CloseTab_Locked_NoOp()
    {
        var locked = Tab(@"C:\a", locked: true);
        var pane = Pane(locked, Tab(@"C:\b"));
        var svc = Make(Group(SplitKind.Single, pane));

        svc.CloseTab(locked);

        Assert.Equal(0, _changed);
        Assert.Equal(2, pane.Tabs.Count);
        Assert.Empty(svc.Workspace.ClosedTabs);
    }

    [Fact]
    public void CloseTab_PushesClosedTabWithOrigin_AndCapsAt200()
    {
        var b = Tab(@"C:\b");
        var pane = Pane(Tab(@"C:\a"), b, Tab(@"C:\c"));
        var group = Group(SplitKind.Single, pane);
        var svc = Make(group);

        svc.CloseTab(b);

        Assert.Equal(1, _changed);
        var entry = Assert.Single(svc.Workspace.ClosedTabs);
        Assert.Same(b, entry.Tab);
        Assert.Equal(group.Id, entry.GroupId);
        Assert.Equal(pane.Id, entry.PaneId);
        Assert.Equal(1, entry.Index);
        Assert.Equal(T0, entry.ClosedAt);
        Assert.Equal(new[] { @"C:\a", @"C:\c" }, Paths(pane));

        for (var i = 0; i < 204; i++)
        {
            var t = svc.OpenTab(pane, $@"C:\x{i}");
            svc.CloseTab(t);
        }

        Assert.Equal(200, svc.Workspace.ClosedTabs.Count);
        Assert.Equal(@"C:\x203", svc.Workspace.ClosedTabs[0].Tab.IntendedPath);
        Assert.Equal(@"C:\x4", svc.Workspace.ClosedTabs[199].Tab.IntendedPath);
    }

    [Fact]
    public void CloseTab_LastInPane_LeavesPcTab()
    {
        var a = Tab(@"C:\a");
        var pane = Pane(a);
        var svc = Make(Group(SplitKind.Single, pane));

        svc.CloseTab(a);

        Assert.Equal(1, _changed);
        var pc = Assert.Single(pane.Tabs);
        Assert.Equal("PC", pc.IntendedPath);
        Assert.Equal(0, pane.ActiveTabIndex);
        Assert.Same(a, Assert.Single(svc.Workspace.ClosedTabs).Tab);
    }

    [Fact]
    public void CloseTab_OnlyPcTabInPane_NoOp()
    {
        var pc = Tab("PC");
        var pane = Pane(pc);
        var svc = Make(Group(SplitKind.Single, pane));

        svc.CloseTab(pc);

        Assert.Equal(0, _changed);
        Assert.Same(pc, Assert.Single(pane.Tabs));
        Assert.Empty(svc.Workspace.ClosedTabs);
    }

    [Fact]
    public void ReopenLastClosed_RestoresToOriginalPaneAndIndex()
    {
        var b = Tab(@"C:\b");
        var pane = Pane(Tab(@"C:\a"), b, Tab(@"C:\c"));
        var other = Pane(Tab(@"C:\o"));
        var svc = Make(Group(SplitKind.Cols2, pane, other));
        svc.CloseTab(b);
        svc.ActivatePane(other);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _changed = 0;

        var reopened = svc.ReopenLastClosed();

        Assert.Equal(1, _changed);
        Assert.Same(b, reopened);
        Assert.Equal(new[] { @"C:\a", @"C:\b", @"C:\c" }, Paths(pane));
        Assert.Same(pane, svc.ActivePane);
        Assert.Same(b, svc.ActiveTab);
        Assert.Equal(T0.AddMinutes(1), b.LastActivated);
        Assert.Empty(svc.Workspace.ClosedTabs);
    }

    [Fact]
    public void ReopenLastClosed_OriginGone_GoesToActivePane()
    {
        var pane = Pane(Tab(@"C:\a"), Tab(@"C:\b"));
        var svc = Make(Group(SplitKind.Single, pane));
        var orphan = Tab(@"C:\gone");
        svc.Workspace.ClosedTabs.Add(new ClosedTab
        {
            ClosedAt = T0,
            GroupId = Guid.NewGuid(),
            PaneId = Guid.NewGuid(),
            Index = 0,
            Tab = orphan,
        });

        var reopened = svc.ReopenLastClosed();

        Assert.Equal(1, _changed);
        Assert.Same(orphan, reopened);
        Assert.Equal(new[] { @"C:\a", @"C:\b", @"C:\gone" }, Paths(pane));
        Assert.Same(orphan, svc.ActiveTab);
        Assert.Empty(svc.Workspace.ClosedTabs);
    }

    [Fact]
    public void ReopenLastClosed_Empty_ReturnsNull()
    {
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\a"))));

        Assert.Null(svc.ReopenLastClosed());
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void Navigate_TruncatesForwardHistory()
    {
        var tab = Tab(@"C:\a");
        tab.History = new List<string> { @"C:\a", @"C:\b", @"C:\c" };
        tab.HistoryIndex = 1;
        tab.IntendedPath = @"C:\b";
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.Navigate(tab, @"C:\d");

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { @"C:\a", @"C:\b", @"C:\d" }, tab.History);
        Assert.Equal(2, tab.HistoryIndex);
        Assert.Equal(@"C:\d", tab.IntendedPath);
    }

    [Fact]
    public void Navigate_SamePath_NoOp()
    {
        var tab = Tab(@"C:\Work");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.Navigate(tab, @"c:\work\");

        Assert.Equal(0, _changed);
        Assert.Single(tab.History);
    }

    [Fact]
    public void Navigate_LockedTab_OpensNewTabInstead()
    {
        var locked = Tab(@"C:\a", locked: true);
        var pane = Pane(locked);
        var svc = Make(Group(SplitKind.Single, pane));

        svc.Navigate(locked, @"C:\b");

        Assert.Equal(1, _changed);
        Assert.Equal(@"C:\a", locked.IntendedPath);
        Assert.Equal(new[] { @"C:\a" }, locked.History);
        Assert.Equal(new[] { @"C:\a", @"C:\b" }, Paths(pane));
        Assert.Same(pane.Tabs[1], svc.ActiveTab);
        Assert.False(pane.Tabs[1].Locked);
    }

    [Fact]
    public void GoBack_GoForward_MoveIndexOnly()
    {
        var tab = Tab(@"C:\c");
        tab.History = new List<string> { @"C:\a", @"C:\b", @"C:\c" };
        tab.HistoryIndex = 2;
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        Assert.True(svc.CanGoBack(tab));
        Assert.False(svc.CanGoForward(tab));

        svc.GoBack(tab);
        Assert.Equal(1, _changed);
        Assert.Equal(1, tab.HistoryIndex);
        Assert.Equal(@"C:\b", tab.IntendedPath);
        Assert.Equal(3, tab.History.Count);
        Assert.True(svc.CanGoForward(tab));

        svc.GoForward(tab);
        Assert.Equal(2, _changed);
        Assert.Equal(2, tab.HistoryIndex);
        Assert.Equal(@"C:\c", tab.IntendedPath);
        Assert.Equal(3, tab.History.Count);

        svc.GoForward(tab);
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void GoToHistory_SetsIndexAndPath()
    {
        var tab = Tab(@"C:\d");
        tab.History = new List<string> { @"C:\a", @"C:\b", @"C:\c", @"C:\d" };
        tab.HistoryIndex = 3;
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.GoToHistory(tab, 0);
        Assert.Equal(1, _changed);
        Assert.Equal(0, tab.HistoryIndex);
        Assert.Equal(@"C:\a", tab.IntendedPath);
        Assert.Equal(4, tab.History.Count);

        svc.GoToHistory(tab, 2);
        Assert.Equal(2, _changed);
        Assert.Equal(2, tab.HistoryIndex);
        Assert.Equal(@"C:\c", tab.IntendedPath);

        // 今の位置・範囲外は何もしない
        svc.GoToHistory(tab, 2);
        svc.GoToHistory(tab, -1);
        svc.GoToHistory(tab, 4);
        Assert.Equal(2, _changed);
        Assert.Equal(2, tab.HistoryIndex);
    }

    [Fact]
    public void GoToHistory_Locked_OpensNewTab()
    {
        var tab = Tab(@"C:\c", locked: true);
        tab.History = new List<string> { @"C:\a", @"C:\b", @"C:\c" };
        tab.HistoryIndex = 2;
        var pane = Pane(tab);
        var svc = Make(Group(SplitKind.Single, pane));

        svc.GoToHistory(tab, 0);

        Assert.Equal(1, _changed);
        Assert.Equal(2, tab.HistoryIndex);
        Assert.Equal(@"C:\c", tab.IntendedPath);
        Assert.Equal(new[] { @"C:\c", @"C:\a" }, Paths(pane));
        Assert.Same(pane.Tabs[1], svc.ActiveTab);
        Assert.False(pane.Tabs[1].Locked);
    }

    [Fact]
    public void GoUp_MovesToParent_RootIsNoOp()
    {
        var tab = Tab(@"C:\a\b");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));

        svc.GoUp(tab);
        Assert.Equal(@"C:\a", tab.IntendedPath);
        svc.GoUp(tab);
        Assert.Equal(@"C:\", tab.IntendedPath);
        Assert.Equal(2, _changed);
        Assert.Equal(new[] { @"C:\a\b", @"C:\a", @"C:\" }, tab.History);

        svc.GoUp(tab);
        Assert.Equal(2, _changed);

        var unc = Tab(@"\\srv\share");
        var pc = Tab("PC");
        var svc2 = Make(Group(SplitKind.Single, Pane(unc, pc)));
        _changed = 0;
        svc2.GoUp(unc);
        svc2.GoUp(pc);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SetPinned_MovesTabAfterLastPinned()
    {
        var p1 = Tab(@"C:\p1", pinned: true);
        var a = Tab(@"C:\a");
        var b = Tab(@"C:\b");
        var c = Tab(@"C:\c");
        var pane = Pane(p1, a, b, c);
        pane.ActiveTabIndex = 1;
        var svc = Make(Group(SplitKind.Single, pane));

        svc.SetPinned(c, true);

        Assert.Equal(1, _changed);
        Assert.True(c.Pinned);
        Assert.Equal(new[] { @"C:\p1", @"C:\c", @"C:\a", @"C:\b" }, Paths(pane));
        Assert.Same(a, svc.ActiveTab);

        svc.SetPinned(p1, false);
        Assert.Equal(2, _changed);
        Assert.Equal(new[] { @"C:\c", @"C:\p1", @"C:\a", @"C:\b" }, Paths(pane));
        Assert.Same(a, svc.ActiveTab);

        svc.SetPinned(c, true);
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void MoveTab_SamePane_AdjustsForRemoval()
    {
        var a = Tab(@"C:\a");
        var pane = Pane(a, Tab(@"C:\b"), Tab(@"C:\c"));
        var svc = Make(Group(SplitKind.Single, pane));

        svc.MoveTab(a, pane, 2);
        Assert.Equal(new[] { @"C:\b", @"C:\a", @"C:\c" }, Paths(pane));
        Assert.Same(a, svc.ActiveTab);

        svc.MoveTab(a, pane, 3);
        Assert.Equal(new[] { @"C:\b", @"C:\c", @"C:\a" }, Paths(pane));
        Assert.Equal(2, _changed);

        svc.MoveTab(a, pane, 3);
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void MoveTab_OtherPane_LeavesPcInEmptySource()
    {
        var a = Tab(@"C:\a");
        var left = Pane(a);
        var right = Pane(Tab(@"C:\r"));
        var svc = Make(Group(SplitKind.Cols2, left, right));

        svc.MoveTab(a, right, 0);

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { "PC" }, Paths(left));
        Assert.Equal(new[] { @"C:\a", @"C:\r" }, Paths(right));
        Assert.Same(right, svc.ActivePane);
        Assert.Same(a, svc.ActiveTab);
    }

    [Fact]
    public void MoveTab_OtherPane_IntoMiddle_InsertsThereAndActivatesInTarget()
    {
        var a = Tab(@"C:\a");
        var left = Pane(Tab(@"C:\x"), a);
        var right = Pane(Tab(@"C:\r1"), Tab(@"C:\r2"), Tab(@"C:\r3"));
        var svc = Make(Group(SplitKind.Cols2, left, right));
        svc.ActivateTab(a);
        _changed = 0;

        svc.MoveTab(a, right, WorkspaceService.ClampMoveIndex(a, right, 2));

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { @"C:\x" }, Paths(left));
        Assert.Equal(new[] { @"C:\r1", @"C:\r2", @"C:\a", @"C:\r3" }, Paths(right));
        Assert.Equal(2, right.ActiveTabIndex);
        Assert.Same(right, svc.ActivePane);
        Assert.Same(a, svc.ActiveTab);
    }

    [Fact]
    public void ClampMoveIndex_OtherPane_UnpinnedIntoPinnedRange_LandsRightAfterPinned()
    {
        var a = Tab(@"C:\a");
        var left = Pane(Tab(@"C:\x"), a);
        var right = Pane(Tab(@"C:\p1", pinned: true), Tab(@"C:\p2", pinned: true), Tab(@"C:\r"));
        var svc = Make(Group(SplitKind.Cols2, left, right));

        svc.MoveTab(a, right, WorkspaceService.ClampMoveIndex(a, right, 0));

        Assert.Equal(new[] { @"C:\p1", @"C:\p2", @"C:\a", @"C:\r" }, Paths(right));
    }

    [Fact]
    public void ClampMoveIndex_OtherPane_PinnedPastPinnedRange_LandsAtEndOfPinned()
    {
        var p = Tab(@"C:\p", pinned: true);
        var left = Pane(p, Tab(@"C:\x"));
        var right = Pane(Tab(@"C:\q1", pinned: true), Tab(@"C:\r1"), Tab(@"C:\r2"));
        var svc = Make(Group(SplitKind.Cols2, left, right));

        svc.MoveTab(p, right, WorkspaceService.ClampMoveIndex(p, right, 3));

        Assert.Equal(new[] { @"C:\q1", @"C:\p", @"C:\r1", @"C:\r2" }, Paths(right));
    }

    [Fact]
    public void ClampMoveIndex_SamePane_KeepsPinnedOnTheLeft()
    {
        var p1 = Tab(@"C:\p1", pinned: true);
        var b = Tab(@"C:\b");
        var pane = Pane(p1, Tab(@"C:\p2", pinned: true), Tab(@"C:\a"), b);
        var svc = Make(Group(SplitKind.Single, pane));

        svc.MoveTab(p1, pane, WorkspaceService.ClampMoveIndex(p1, pane, 4));
        Assert.Equal(new[] { @"C:\p2", @"C:\p1", @"C:\a", @"C:\b" }, Paths(pane));

        svc.MoveTab(b, pane, WorkspaceService.ClampMoveIndex(b, pane, 0));
        Assert.Equal(new[] { @"C:\p2", @"C:\p1", @"C:\b", @"C:\a" }, Paths(pane));
    }

    [Fact]
    public void CloseOtherTabs_KeepsPinnedAndLocked()
    {
        var keep = Tab(@"C:\k");
        var pane = Pane(Tab(@"C:\p", pinned: true), Tab(@"C:\a"), keep, Tab(@"C:\l", locked: true), Tab(@"C:\b"));
        var svc = Make(Group(SplitKind.Single, pane));

        svc.CloseOtherTabs(keep);

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { @"C:\p", @"C:\k", @"C:\l" }, Paths(pane));
        Assert.Equal(new[] { @"C:\b", @"C:\a" }, svc.Workspace.ClosedTabs.Select(c => c.Tab.IntendedPath));
    }

    [Fact]
    public void CloseTabsToLeftAndRight()
    {
        var keep = Tab(@"C:\k");
        var pane = Pane(Tab(@"C:\a"), Tab(@"C:\b"), keep, Tab(@"C:\c"));
        var svc = Make(Group(SplitKind.Single, pane));

        svc.CloseTabsToRight(keep);
        Assert.Equal(new[] { @"C:\a", @"C:\b", @"C:\k" }, Paths(pane));
        svc.CloseTabsToLeft(keep);
        Assert.Equal(new[] { @"C:\k" }, Paths(pane));
        Assert.Equal(2, _changed);
        Assert.Equal(0, pane.ActiveTabIndex);

        svc.CloseTabsToLeft(keep);
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void ChangeLayout_4To2_HidesTrailingPanes_TabsStay()
    {
        var p0 = Pane(Tab(@"C:\Demo\見積\a"), Tab(@"C:\Demo\見積\b"));
        var p1 = Pane(Tab(@"C:\Demo\見積\c"), Tab(@"C:\Demo\見積\d"), Tab(@"C:\Demo\見積\e"));
        var p2 = Pane(Tab(@"\\demo-sv\share\資料\f"), Tab(@"\\demo-sv\share\資料\g"));
        var p3 = Pane(Tab(@"\\demo-sv\share\資料\h"), Tab(@"\\demo-sv\share\資料\i"), Tab(@"\\demo-sv\share\資料\j"));
        p1.ActiveTabIndex = 2;
        p2.ActiveTabIndex = 1;
        p3.ActiveTabIndex = 1;
        var all = new[] { p0, p1, p2, p3 };
        var paths = all.Select(p => Paths(p).ToArray()).ToArray();
        var actives = all.Select(p => p.ActiveTabIndex).ToArray();
        var group = Group(SplitKind.Grid2x2, p0, p1, p2, p3);
        var svc = Make(group);

        svc.ChangeLayout(group, SplitKind.Rows2);

        Assert.Equal(1, _changed);
        Assert.Equal(SplitKind.Rows2, group.Layout.Kind);
        Assert.Equal(new[] { 0.5 }, group.Layout.Ratios);
        Assert.Equal(new[] { p0, p1 }, group.Panes);
        Assert.Equal(new[] { p2, p3 }, group.HiddenPanes);
        for (var i = 0; i < all.Length; i++)
        {
            Assert.Equal(paths[i], Paths(all[i]));
            Assert.Equal(actives[i], all[i].ActiveTabIndex);
        }

        svc.ChangeLayout(group, SplitKind.Rows2);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetLayoutRatios_CopiesClampedAndRaisesOnce()
    {
        var group = Group(SplitKind.Grid2x2, Pane(Tab(@"C:\a")), Pane(Tab(@"C:\b")), Pane(Tab(@"C:\c")), Pane(Tab(@"C:\d")));
        var svc = Make(group);
        var ratios = new[] { 0.3, 1.5 };

        svc.SetLayoutRatios(group, ratios);

        Assert.Equal(1, _changed);
        Assert.Equal(new[] { 0.3, 0.9 }, group.Layout.Ratios);
        Assert.NotSame(ratios, group.Layout.Ratios);
        Assert.Equal(SplitKind.Grid2x2, group.Layout.Kind);

        svc.SetLayoutRatios(group, new[] { 0.3, 0.9 });
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetView_CopiesAndRaisesOnceOnlyWhenChanged()
    {
        var tab = Tab(@"C:\a");
        var svc = Make(Group(SplitKind.Single, Pane(tab)));
        var view = new ViewSettings
        {
            Mode = ViewMode.Details,
            Columns = new List<ColumnSpec> { new("System.ItemNameDisplay", 300) },
            SortColumn = "System.Size",
            SortDescending = true,
        };

        svc.SetView(tab, view);

        Assert.Equal(1, _changed);
        Assert.NotSame(view, tab.View);
        Assert.NotSame(view.Columns, tab.View.Columns);
        Assert.Equal("System.Size", tab.View.SortColumn);
        Assert.True(tab.View.SortDescending);
        Assert.Equal(new[] { new ColumnSpec("System.ItemNameDisplay", 300) }, tab.View.Columns);

        view.Columns[0] = new ColumnSpec("System.ItemNameDisplay", 999);
        Assert.Equal(300, tab.View.Columns[0].Width);

        svc.SetView(tab, new ViewSettings
        {
            Mode = ViewMode.Details,
            Columns = new List<ColumnSpec> { new("System.ItemNameDisplay", 300) },
            SortColumn = "System.Size",
            SortDescending = true,
        });
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetLayoutRatios_WrongCount_Throws()
    {
        var group = Group(SplitKind.Cols2, Pane(Tab(@"C:\a")), Pane(Tab(@"C:\b")));
        var svc = Make(group);

        Assert.Throws<ArgumentException>(() => svc.SetLayoutRatios(group, new[] { 0.3, 0.4 }));
        Assert.Throws<ArgumentException>(() => svc.SetLayoutRatios(group, new[] { double.NaN }));
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void ChangeLayout_1x1To2x2_NewPanesGetPcTab()
    {
        var p0 = Pane(Tab(@"C:\a"));
        var group = Group(SplitKind.Single, p0);
        var svc = Make(group);

        svc.ChangeLayout(group, SplitKind.Grid2x2);

        Assert.Equal(1, _changed);
        Assert.Equal(SplitKind.Grid2x2, group.Layout.Kind);
        Assert.Equal(4, group.Panes.Count);
        Assert.Same(p0, group.Panes[0]);
        foreach (var p in group.Panes.Skip(1))
        {
            Assert.Equal(new[] { "PC" }, Paths(p));
            Assert.NotEqual(Guid.Empty, p.Id);
        }
        Assert.Equal(4, group.Panes.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void AddGroup_And_RemoveGroup()
    {
        var first = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var svc = Make(first);

        var added = svc.AddGroup("作業");
        Assert.Equal(1, _changed);
        Assert.Equal("作業", added.Name);
        Assert.Equal(SplitKind.Single, added.Layout.Kind);
        Assert.Equal(new[] { "PC" }, Paths(Assert.Single(added.Panes)));
        Assert.Same(first, svc.ActiveGroup);

        svc.OpenTab(added.Panes[0], @"C:\x");
        Assert.Same(added, svc.ActiveGroup);
        _changed = 0;

        svc.RemoveGroup(added);
        Assert.Equal(1, _changed);
        Assert.Same(first, Assert.Single(svc.Workspace.Groups));
        Assert.Same(first, svc.ActiveGroup);
        Assert.Equal(new[] { @"C:\x", "PC" }, svc.Workspace.ClosedTabs.Select(c => c.Tab.IntendedPath));
    }

    [Fact]
    public void SetSideVisible_NewValue_WritesAndRaisesOnce()
    {
        var g = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var svc = Make(g);

        svc.SetSideVisible(g, false);

        Assert.False(g.SideVisible);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SetSideVisible_SameValue_NoRaise()
    {
        var g = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var svc = Make(g);

        svc.SetSideVisible(g, null);
        Assert.Equal(0, _changed);

        svc.SetSideVisible(g, false);
        _changed = 0;
        svc.SetSideVisible(g, false);

        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SetSideVisible_Null_ForgetsTheValue()
    {
        var g = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        g.SideVisible = true;
        var svc = Make(g);

        svc.SetSideVisible(g, null);

        Assert.Null(g.SideVisible);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void AddGroup_SideVisibleIsNull()
    {
        // 見張り: 今の親タブが false を覚えていても、新しい親タブは覚えていない
        var first = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        first.SideVisible = false;
        var svc = Make(first);

        var added = svc.AddGroup("作業");

        Assert.Null(added.SideVisible);
    }

    [Fact]
    public void RemoveGroup_LastGroup_Throws()
    {
        var only = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var svc = Make(only);

        Assert.Throws<InvalidOperationException>(() => svc.RemoveGroup(only));
        Assert.Equal(0, _changed);
        Assert.Single(svc.Workspace.Groups);
    }

    [Fact]
    public void MoveGroup_RenameGroup_KeepActiveGroup()
    {
        var g0 = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var g1 = Group(SplitKind.Single, Pane(Tab(@"C:\b")));
        var g2 = Group(SplitKind.Single, Pane(Tab(@"C:\c")));
        var svc = Make(g0, g1, g2);

        svc.MoveGroup(g0, 3);
        Assert.Equal(new[] { g1, g2, g0 }, svc.Workspace.Groups);
        Assert.Same(g0, svc.ActiveGroup);

        svc.RenameGroup(g1, "新");
        Assert.Equal("新", g1.Name);
        svc.RenameGroup(g1, "新");
        Assert.Equal(2, _changed);
    }

    [Fact]
    public void MoveGroup_SamePosition_NoRaise()
    {
        // index は移動前の並びでの挿入位置: 自分の位置と、その次 (自分の後ろ) はどちらも「動かない」(0.2.3 Task 13、親タブのドラッグの同じ位置への落とし)
        var g0 = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var g1 = Group(SplitKind.Single, Pane(Tab(@"C:\b")));
        var g2 = Group(SplitKind.Single, Pane(Tab(@"C:\c")));
        var svc = Make(g0, g1, g2);
        svc.ActivateGroup(g2);
        _changed = 0;

        svc.MoveGroup(g1, 1);
        svc.MoveGroup(g1, 2);
        svc.MoveGroup(g0, 0);
        svc.MoveGroup(g0, 1);
        svc.MoveGroup(g2, 2);
        svc.MoveGroup(g2, 3);
        // 範囲の外は端に収める: 先頭の前と末尾の後ろも、そこにいるなら動かない
        svc.MoveGroup(g0, -5);
        svc.MoveGroup(g2, 99);

        Assert.Equal(0, _changed);
        Assert.Equal(new[] { g0, g1, g2 }, svc.Workspace.Groups);
        Assert.Equal(2, svc.Workspace.ActiveGroupIndex);
        Assert.Same(g2, svc.ActiveGroup);

        // 右へ動かす (自分の位置 + 2 = 1 つ右の後ろ) と、末尾 (index == Count) は動いて 1 回ずつ知らせる
        svc.MoveGroup(g0, 2);
        Assert.Equal(new[] { g1, g0, g2 }, svc.Workspace.Groups);
        Assert.Equal(1, _changed);
        svc.MoveGroup(g1, 3);
        Assert.Equal(new[] { g0, g2, g1 }, svc.Workspace.Groups);
        Assert.Equal(2, _changed);
        Assert.Same(g2, svc.ActiveGroup);
    }

    [Fact]
    public void ActivateTab_SetsLastActivated_FromClock()
    {
        var target = Tab(@"C:\t");
        var g0 = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var g1 = Group(SplitKind.Cols2, Pane(Tab(@"C:\b")), Pane(Tab(@"C:\c"), target));
        var svc = Make(g0, g1);
        _clock.Advance(TimeSpan.FromHours(1));

        svc.ActivateTab(target);

        Assert.Equal(1, _changed);
        Assert.Equal(T0.AddHours(1), target.LastActivated);
        Assert.Equal(1, svc.Workspace.ActiveGroupIndex);
        Assert.Equal(1, g1.ActivePaneIndex);
        Assert.Equal(1, g1.Panes[1].ActiveTabIndex);
        Assert.Same(target, svc.ActiveTab);

        svc.ActivateTab(target);
        Assert.Equal(1, _changed);
    }

    // ---- 0.4.1: 背後に開いたタブには「最後に使った時刻」を書かない (検索の窓で、1 回も見ていないタブを、使ったタブの後ろに並べる) ----

    [Fact]
    public void OpenTab_Background_NewTabHasNoLastActivated()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));
        _clock.Advance(TimeSpan.FromMinutes(5));

        var tab = svc.OpenTab(pane, @"C:\b", activate: false);

        Assert.Equal(default, tab.LastActivated);
    }

    [Fact]
    public void OpenTab_Foreground_NewTabIsStamped()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));
        _clock.Advance(TimeSpan.FromMinutes(5));

        var tab = svc.OpenTab(pane, @"C:\b", activate: true);

        Assert.Equal(T0.AddMinutes(5), tab.LastActivated);
    }

    [Fact]
    public void OpenTab_Background_ThenActivate_IsStamped()
    {
        var pane = Pane(Tab(@"C:\a"));
        var svc = Make(Group(SplitKind.Single, pane));
        var tab = svc.OpenTab(pane, @"C:\b", activate: false);
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ActivateTab(tab);

        Assert.Equal(T0.AddMinutes(5), tab.LastActivated);
    }

    // ---- 0.4.0 Task 2: ペイン・親タブの切り替えでも「最後に使った時刻」を書く (検索の窓の並び順) ----

    [Fact]
    public void ActivatePane_StampsTheTabThatBecomesActive()
    {
        var a = Tab(@"C:\a");
        var o2 = Tab(@"C:\o2");
        var other = Pane(Tab(@"C:\o1"), o2);
        other.ActiveTabIndex = 1;
        var svc = Make(Group(SplitKind.Cols2, Pane(a), other));
        var before = a.LastActivated;
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ActivatePane(other);

        Assert.Equal(T0.AddMinutes(5), o2.LastActivated);
        Assert.Equal(before, a.LastActivated);
    }

    [Fact]
    public void ActivateGroup_StampsTheTabThatBecomesActive()
    {
        var target = Tab(@"C:\t");
        var g1 = Group(SplitKind.Single, Pane(Tab(@"C:\a")));
        var g2 = Group(SplitKind.Cols2, Pane(Tab(@"C:\b")), Pane(Tab(@"C:\c"), target));
        g2.ActivePaneIndex = 1;
        g2.Panes[1].ActiveTabIndex = 1;
        var svc = Make(g1, g2);
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ActivateGroup(g2);

        Assert.Equal(T0.AddMinutes(5), target.LastActivated);
    }

    [Fact]
    public void ActivatePane_SamePane_DoesNotRaiseOrStamp()
    {
        var a = Tab(@"C:\a");
        var pane = Pane(a);
        var svc = Make(Group(SplitKind.Cols2, pane, Pane(Tab(@"C:\o"))));
        var before = a.LastActivated;
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ActivatePane(pane);

        Assert.Equal(0, _changed);
        Assert.Equal(before, a.LastActivated);
    }

    [Fact]
    public void ActivatePane_RaisesChangedOnce()
    {
        var other = Pane(Tab(@"C:\o"));
        var svc = Make(Group(SplitKind.Cols2, Pane(Tab(@"C:\a")), other));
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ActivatePane(other);

        Assert.Equal(1, _changed);
    }

    // ---- 0.4.0 Task 2 直し 1: アクティブなタブが入れ替わる、どの道でも時刻を書く (Raise の 1 か所) ----

    private static readonly DateTimeOffset Old = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static TabModel OldTab(string path)
    {
        var t = Tab(path);
        t.LastActivated = Old;
        return t;
    }

    [Fact]
    public void CloseTab_ActiveTab_StampsTheNeighbourThatBecomesActive()
    {
        var a = OldTab(@"C:\a");
        var b = OldTab(@"C:\b");
        var pane = Pane(a, b);
        pane.ActiveTabIndex = 1;
        var svc = Make(Group(SplitKind.Single, pane));
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.CloseTab(b);

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(T0.AddMinutes(5), a.LastActivated);
    }

    [Fact]
    public void CloseTab_InactiveTab_DoesNotStamp()
    {
        var a = OldTab(@"C:\a");
        var b = OldTab(@"C:\b");
        var svc = Make(Group(SplitKind.Single, Pane(a, b)));
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.CloseTab(b);

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(Old, a.LastActivated);
    }

    [Fact]
    public void RemoveGroup_ActiveGroup_StampsTheTabThatBecomesActive()
    {
        var a = OldTab(@"C:\a");
        var g1 = Group(SplitKind.Single, Pane(a));
        var g2 = Group(SplitKind.Single, Pane(OldTab(@"C:\b")));
        var svc = Make(g1, g2);
        svc.ActivateGroup(g2);
        Assert.Equal(Old, a.LastActivated);
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.RemoveGroup(g2);

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(T0.AddMinutes(5), a.LastActivated);
    }

    [Fact]
    public void SplitShrink_HidingTheActivePane_StampsTheTabThatBecomesActive()
    {
        var a = OldTab(@"C:\a");
        var group = Group(SplitKind.Cols2, Pane(a), Pane(OldTab(@"C:\b")));
        group.ActivePaneIndex = 1;
        var svc = Make(group);
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.ChangeLayout(group, SplitKind.Single);

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(T0.AddMinutes(5), a.LastActivated);
    }

    [Fact]
    public void OpenTab_Background_DoesNotStampTheActiveTab()
    {
        var a = OldTab(@"C:\a");
        var pane = Pane(a);
        var svc = Make(Group(SplitKind.Single, pane));
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.OpenTab(pane, @"C:\b", activate: false);

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(Old, a.LastActivated);
    }

    [Fact]
    public void Navigate_ActiveTab_DoesNotStamp()
    {
        var a = OldTab(@"C:\a");
        var svc = Make(Group(SplitKind.Single, Pane(a)));
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.Navigate(a, @"C:\d");

        Assert.Equal(@"C:\d", a.IntendedPath);
        Assert.Equal(Old, a.LastActivated);
    }

    [Fact]
    public void Replace_DoesNotStampTheRestoredActiveTab()
    {
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\old"))));
        var restored = new Workspace { Groups = new List<GroupModel> { Group(SplitKind.Single, Pane(OldTab(@"D:\restored"))) } };
        _clock.Advance(TimeSpan.FromMinutes(5));

        svc.Replace(restored);

        Assert.Equal(@"D:\restored", svc.ActiveTab!.IntendedPath);
        Assert.Equal(Old, svc.ActiveTab.LastActivated);
    }

    [Fact]
    public void Constructor_DoesNotStamp()
    {
        var a = OldTab(@"C:\a");
        _clock.Advance(TimeSpan.FromMinutes(5));

        var svc = Make(Group(SplitKind.Single, Pane(a)));
        svc.Navigate(a, @"C:\d"); // 知らせを 1 回通す: コンストラクターが今のタブを覚えていなければ、ここで「新しく今になった」と見て時刻が付く

        Assert.Same(a, svc.ActiveTab);
        Assert.Equal(Old, a.LastActivated);
    }

    [Fact]
    public void Favorites_AddRemoveRenameMove()
    {
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\a"))));
        var favs = svc.Workspace.Favorites;

        // 追加: 末尾、パスは正規形、名前は前後の空白を除く。Changed は 1 回ずつ
        var a = svc.AddFavorite(" 作業 ", @"c:\work\");
        var b = svc.AddFavorite("", @"\\srv\share\x");
        var c = svc.AddFavorite("C", @"D:\c");
        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.NotNull(c);
        Assert.Equal(3, _changed);
        Assert.Equal(new[] { a, b, c }, favs);
        Assert.Equal("作業", a!.Name);
        Assert.Equal(@"C:\work", a.Path);
        Assert.Equal("", b!.Name);

        // 同じ場所 (大小・末尾の \ の違いだけ) は足さない: null、Changed なし
        Assert.Null(svc.AddFavorite("別名", @"C:\WORK"));
        Assert.Equal(3, _changed);
        Assert.Equal(3, favs.Count);
        Assert.Throws<ArgumentException>(() => svc.AddFavorite("x", "  "));

        // 名前の変更: 同じ名前・空白だけは何もしない
        svc.RenameFavorite(a, " 作業2 ");
        Assert.Equal("作業2", a.Name);
        Assert.Equal(4, _changed);
        svc.RenameFavorite(a, "作業2");
        svc.RenameFavorite(a, "   ");
        Assert.Equal("作業2", a.Name);
        Assert.Equal(4, _changed);

        // 並べ替え: index は移動前の並びでの挿入位置 (MoveGroup と同じ)。同じ位置は何もしない
        svc.MoveFavorite(a, 3);
        Assert.Equal(new[] { b, c, a }, favs);
        Assert.Equal(5, _changed);
        svc.MoveFavorite(a, 0);
        Assert.Equal(new[] { a, b, c }, favs);
        Assert.Equal(6, _changed);
        svc.MoveFavorite(b, 1);
        svc.MoveFavorite(b, 2);
        Assert.Equal(new[] { a, b, c }, favs);
        Assert.Equal(6, _changed);
        Assert.Same(a, favs[0]);

        // 削除: 同じインスタンスが消える。もう無いものは ArgumentException (Changed なし)
        svc.RemoveFavorite(b);
        Assert.Equal(new[] { a, c }, favs);
        Assert.Equal(7, _changed);
        Assert.Throws<ArgumentException>(() => svc.RemoveFavorite(b));
        Assert.Throws<ArgumentException>(() => svc.RenameFavorite(b, "x"));
        Assert.Throws<ArgumentException>(() => svc.MoveFavorite(b, 0));
        Assert.Equal(7, _changed);

        // 消したあとは同じ場所をもう一度足せる
        Assert.NotNull(svc.AddFavorite("", @"\\srv\share\x"));
        Assert.Equal(8, _changed);
    }

    [Fact]
    public void Replace_SwapsContentKeepsInstance_RepairsAndRaisesOnce()
    {
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\old"))));
        var live = svc.Workspace;
        var restoredTab = Tab(@"D:\restored");
        var restored = new Workspace
        {
            Groups = new List<GroupModel>
            {
                Group(SplitKind.Cols2, Pane(restoredTab), Pane()), // 2 つ目のペインは空 (Repair が PC タブで埋める)
                Group(SplitKind.Single, Pane(Tab(@"E:\x"))),
            },
            ActiveGroupIndex = 5, // 範囲外 (Repair が収める)
            Favorites = new List<Favorite> { new() { Name = "f", Path = @"\\srv\share" } },
            ClosedTabs = new List<ClosedTab> { new() { Tab = Tab(@"C:\closed") } },
        };

        svc.Replace(restored);

        Assert.Equal(1, _changed);
        Assert.Same(live, svc.Workspace); // 参照を持っている側 (お気に入りバーなど) はそのまま使える
        Assert.Equal(2, live.Groups.Count);
        // 中身は検査して直した写し (Task 6 A5): 同じ ID・同じ行き先で、入ってきたインスタンスそのものではない
        var liveTab = live.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(restoredTab.Id, liveTab.Id);
        Assert.Equal(@"D:\restored", liveTab.IntendedPath);
        Assert.Equal(WorkspaceService.PcPath, live.Groups[0].Panes[1].Tabs[0].IntendedPath);
        Assert.Equal(1, live.ActiveGroupIndex);
        Assert.Equal(@"\\srv\share", Assert.Single(live.Favorites).Path);
        Assert.Single(live.ClosedTabs);
        // 置き換えた後の操作は新しい中身に効く
        svc.ActivateTab(liveTab);
        Assert.Same(liveTab, svc.ActiveTab);
    }

    [Fact]
    public void Replace_ShapeBrokenButRepairable_PanesNull_IsRepaired_NotAnException()
    {
        // Task 6 A5: "Groups":[{"Panes":null}] は文法が正しい。修正前は今の状態を入れ替えたあとで Repair が NullReferenceException になった
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\old"))));
        var restored = WorkspaceJson.Deserialize("{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Panes\":null}]}");

        svc.Replace(restored);

        Assert.Equal("作業", Assert.Single(svc.Workspace.Groups).Name);
        Assert.Equal(WorkspaceService.PcPath, Assert.Single(Assert.Single(svc.Workspace.Groups[0].Panes).Tabs).IntendedPath);
        Assert.Equal(1, _changed);
    }

    [Fact]
    public void Replace_EmptyGroups_IsRepairedLikeBefore_KeepingTheFavorites()
    {
        // Task 6 D6: 前の Replace は空のグループの一覧を既定の 1 つで埋めて通していた (お気に入り・閉じたタブは残る)
        var svc = Make(Group(SplitKind.Single, Pane(Tab(@"C:\old"))));

        svc.Replace(WorkspaceJson.Deserialize("{\"Groups\":[],\"Favorites\":[{\"Name\":\"共有\",\"Path\":\"D:\\\\共有\"}]}"));

        Assert.Equal("親タブ 1", Assert.Single(svc.Workspace.Groups).Name);
        Assert.Equal(@"D:\共有", Assert.Single(svc.Workspace.Favorites).Path);
    }

    [Theory]
    [InlineData("{\"SchemaVersion\":{next},\"Groups\":[{\"Name\":\"x\"}]}")]
    public void Replace_Unusable_Throws_AndLeavesTheCurrentStateAsItWas(string json)
    {
        // {next} = 読める上限より 1 つ大きい版 (InlineData には定数しか書けないので、ここで入れる)
        json = json.Replace("{next}", (Workspace.CurrentSchemaVersion + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var old = Tab(@"C:\old");
        var svc = Make(Group(SplitKind.Single, Pane(old)));
        var before = WorkspaceJson.Serialize(svc.Workspace);

        var e = Assert.Throws<InvalidWorkspaceException>(() => svc.Replace(WorkspaceJson.Deserialize(json)));

        Assert.False(string.IsNullOrWhiteSpace(e.Message));
        Assert.Equal(before, WorkspaceJson.Serialize(svc.Workspace));
        Assert.Same(old, svc.Workspace.Groups[0].Panes[0].Tabs[0]);
        Assert.Equal(0, _changed);
    }

    // ---- 0.2.3 J08: 起動時の整え (Repair) と、壊れた状態での ChangeLayout ----

    [Fact]
    public void Repair_ClampsHiddenPaneActiveTabIndex()
    {
        var hidden = Pane(Tab(@"C:\Demo\見積"), Tab(@"\\demo-sv\share"));
        hidden.ActiveTabIndex = 5;
        var below = Pane(Tab(@"C:\Demo\a"));
        below.ActiveTabIndex = -3;
        var g = Group(SplitKind.Single, Pane(Tab(@"C:\Demo")));
        g.HiddenPanes.Add(hidden);
        g.HiddenPanes.Add(below);

        Make(g);

        Assert.Equal(1, hidden.ActiveTabIndex);
        Assert.Equal(0, below.ActiveTabIndex);
    }

    [Fact]
    public void Repair_NullAndEmptyHiddenPanes_AreDropped_NullListsBecomeEmpty()
    {
        // 検査を通らない入口 (コンストラクター) でも、非表示のペインの null・空を残さない (設計書 3.4 の起動時の整え)
        var keep = Pane(Tab(@"C:\Demo\見積"));
        var a = Group(SplitKind.Single, Pane(Tab(@"C:\Demo")));
        a.HiddenPanes = new List<PaneModel> { null!, Pane(), keep };
        var b = Group(SplitKind.Single, Pane(Tab(@"C:\Demo\b")));
        b.HiddenPanes = null!;
        b.RatiosByKind = null!;

        var svc = Make(a, b);

        Assert.Same(keep, Assert.Single(a.HiddenPanes));
        Assert.Empty(b.HiddenPanes);
        Assert.Empty(b.RatiosByKind);
        svc.ChangeLayout(b, SplitKind.Cols2);
        Assert.Equal(2, b.Panes.Count);
    }

    [Fact]
    public void ChangeLayout_HiddenPanesNull_Throws_AndLeavesTheGroupAsItWas()
    {
        // 壊れた状態で例外になるなら、ペインを動かす前に (見える一覧からも非表示の一覧からも消えたペインを作らない)
        var p0 = Pane(Tab(@"C:\Demo\0"));
        var p1 = Pane(Tab(@"C:\Demo\1"));
        var p2 = Pane(Tab(@"C:\Demo\2"));
        var p3 = Pane(Tab(@"C:\Demo\3"));
        var g = Group(SplitKind.Grid2x2, p0, p1, p2, p3);
        var svc = Make(g);
        g.HiddenPanes = null!;

        var ex = Record.Exception(() => svc.ChangeLayout(g, SplitKind.Single));

        Assert.NotNull(ex);
        Assert.Equal(new[] { p0, p1, p2, p3 }, g.Panes);
        Assert.Equal(SplitKind.Grid2x2, g.Layout.Kind);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void ChangeLayout_RatiosByKindNull_Throws_AndLeavesTheGroupAsItWas()
    {
        var p0 = Pane(Tab(@"C:\Demo\0"));
        var p1 = Pane(Tab(@"C:\Demo\1"));
        var g = Group(SplitKind.Cols2, p0, p1);
        var svc = Make(g);
        g.RatiosByKind = null!;

        var ex = Record.Exception(() => svc.ChangeLayout(g, SplitKind.Single));

        Assert.NotNull(ex);
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        Assert.Empty(g.HiddenPanes);
        Assert.Equal(SplitKind.Cols2, g.Layout.Kind);
        Assert.Equal(0, _changed);
    }
}
