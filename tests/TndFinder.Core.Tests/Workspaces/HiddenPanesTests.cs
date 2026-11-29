using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>
/// 分割を減らしても、見えなくなったペインをタブごと非表示のペインとして保つ (0.2.3 J08、設計書 3.3・3.4・3.9)。
/// ペインとタブは作り直さず、同じインスタンスが Panes と HiddenPanes の間を動く。
/// </summary>
public class HiddenPanesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);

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

    /// <summary>p0〜p(n-1)。各 2〜3 タブ、ActiveTabIndex は 0 以外も混ぜる。</summary>
    private static PaneModel[] Panes(int n) => Enumerable.Range(0, n).Select(i =>
    {
        var tabs = Enumerable.Range(0, 2 + i % 2).Select(j => Tab($@"C:\Demo\見積\{i}-{j}")).ToArray();
        var pane = Pane(tabs);
        pane.ActiveTabIndex = (i + 1) % tabs.Length;
        return pane;
    }).ToArray();

    /// <summary>ペインの並び・各ペインのタブ (インスタンスと順)・ActiveTabIndex を控える。</summary>
    private static List<(PaneModel Pane, Guid Id, TabModel[] Tabs, int Active)> Snapshot(GroupModel g) =>
        g.AllPanes().Select(p => (p, p.Id, p.Tabs.ToArray(), p.ActiveTabIndex)).ToList();

    private static void AssertSameAs(List<(PaneModel Pane, Guid Id, TabModel[] Tabs, int Active)> before, GroupModel g)
    {
        var all = g.AllPanes().ToList();
        Assert.Equal(before.Select(b => b.Id), all.Select(p => p.Id));
        for (var i = 0; i < before.Count; i++)
        {
            Assert.Same(before[i].Pane, all[i]);
            Assert.Equal(before[i].Tabs, all[i].Tabs); // 同じインスタンスが同じ順
            Assert.Equal(before[i].Active, all[i].ActiveTabIndex);
        }
        var tabIds = all.SelectMany(p => p.Tabs).Select(t => t.Id).ToList();
        Assert.Equal(before.Sum(b => b.Tabs.Length), tabIds.Count);
        Assert.Equal(tabIds.Count, tabIds.Distinct().Count());
    }

    // ---- 分割を変える ----

    /// <summary>start の数のペインから steps の順に分割を変え、終わりの全部のペインが始めと同じであることを主張する。</summary>
    private void ReduceThenBack(SplitKind start, params SplitKind[] steps)
    {
        var group = Group(start, Panes(PaneLayout.PaneCount(start)));
        var svc = Make(group);
        var before = Snapshot(group);

        foreach (var kind in steps)
        {
            svc.ChangeLayout(group, kind);
        }

        Assert.Equal(steps.Length, _changed);
        Assert.Empty(group.HiddenPanes);
        AssertSameAs(before, group);
    }

    [Fact]
    public void ChangeLayout_4To2To4_RestoresEverything() =>
        ReduceThenBack(SplitKind.Grid2x2, SplitKind.Rows2, SplitKind.Grid2x2);

    [Fact]
    public void ChangeLayout_4To1To4_RestoresEverything() =>
        ReduceThenBack(SplitKind.Grid2x2, SplitKind.Single, SplitKind.Grid2x2);

    [Fact]
    public void ChangeLayout_4To2To1To4_RestoresEverything() =>
        ReduceThenBack(SplitKind.Grid2x2, SplitKind.Rows2, SplitKind.Single, SplitKind.Grid2x2);

    [Fact]
    public void ChangeLayout_6To1To6_RestoresEverything() =>
        ReduceThenBack(SplitKind.Grid2x3, SplitKind.Single, SplitKind.Grid2x3);

    [Fact]
    public void ChangeLayout_4To2To3_RestoresOnePane()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Grid2x2, p);
        var svc = Make(group);
        var before = Snapshot(group);

        svc.ChangeLayout(group, SplitKind.Rows2);
        svc.ChangeLayout(group, SplitKind.Cols3);

        Assert.Equal(new[] { p[0], p[1], p[2] }, group.Panes);
        Assert.Equal(new[] { p[3] }, group.HiddenPanes);
        AssertSameAs(before, group);
    }

    [Fact]
    public void ChangeLayout_1To4_NoHidden_NewPanesGetPcTab()
    {
        var p0 = Pane(Tab(@"C:\Demo\見積"));
        var group = Group(SplitKind.Single, p0);
        var svc = Make(group);

        svc.ChangeLayout(group, SplitKind.Grid2x2);

        Assert.Equal(1, _changed);
        Assert.Empty(group.HiddenPanes);
        Assert.Equal(4, group.Panes.Count);
        Assert.Same(p0, group.Panes[0]);
        foreach (var p in group.Panes.Skip(1))
        {
            Assert.Equal(new[] { "PC" }, Paths(p));
        }
        Assert.Equal(4, group.Panes.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void ChangeLayout_ActivePaneHidden_MovesActiveToLastVisible()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Grid2x2, p);
        group.ActivePaneIndex = 3;
        var svc = Make(group);
        var p1Active = p[1].ActiveTabIndex;
        var p3Active = p[3].ActiveTabIndex;

        svc.ChangeLayout(group, SplitKind.Rows2);

        Assert.Equal(1, group.ActivePaneIndex);
        Assert.Same(p[1], svc.ActivePane);
        Assert.Equal(p1Active, p[1].ActiveTabIndex);
        Assert.Equal(p3Active, p[3].ActiveTabIndex);
    }

    [Fact]
    public void ChangeLayout_WhileReduced_EditsToVisiblePanes_DoNotTouchHidden()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Grid2x2, p);
        var svc = Make(group);
        var hiddenBefore = new[] { p[2], p[3] }.Select(x => (x.Tabs.ToArray(), x.ActiveTabIndex)).ToList();

        svc.ChangeLayout(group, SplitKind.Rows2);
        var opened = svc.OpenTab(p[0], @"\\demo-sv\share\資料");
        svc.CloseTab(p[0].Tabs[0]);
        svc.MoveTab(opened, p[0], 0);
        svc.MoveTab(p[0].Tabs[^1], p[1], 0);
        svc.ChangeLayout(group, SplitKind.Grid2x2);

        Assert.Equal(new[] { p[0], p[1], p[2], p[3] }, group.Panes);
        Assert.Empty(group.HiddenPanes);
        Assert.Equal(hiddenBefore[0].Item1, p[2].Tabs);
        Assert.Equal(hiddenBefore[0].ActiveTabIndex, p[2].ActiveTabIndex);
        Assert.Equal(hiddenBefore[1].Item1, p[3].Tabs);
        Assert.Equal(hiddenBefore[1].ActiveTabIndex, p[3].ActiveTabIndex);
    }

    [Fact]
    public void ChangeLayout_RemembersRatiosPerKind()
    {
        var group = Group(SplitKind.Grid2x2, Panes(4));
        var svc = Make(group);
        svc.SetLayoutRatios(group, new[] { 0.3, 0.7 });
        var left = group.Layout.Ratios;

        svc.ChangeLayout(group, SplitKind.Rows2);
        // 初めて入る種類は既定
        Assert.Equal(PaneLayout.Default(SplitKind.Rows2).Ratios, group.Layout.Ratios);
        // 離れた種類の比は写しで持つ (同じ配列を共有しない)
        Assert.True(group.RatiosByKind.TryGetValue(SplitKind.Grid2x2, out var stored));
        Assert.Equal(new[] { 0.3, 0.7 }, stored);
        Assert.NotSame(left, stored);

        svc.ChangeLayout(group, SplitKind.Grid2x2);
        Assert.Equal(SplitKind.Grid2x2, group.Layout.Kind);
        Assert.Equal(new[] { 0.3, 0.7 }, group.Layout.Ratios);
        Assert.NotSame(group.RatiosByKind[SplitKind.Grid2x2], group.Layout.Ratios);
        Assert.Equal(new[] { 0.5 }, group.RatiosByKind[SplitKind.Rows2]);
    }

    [Fact]
    public void ChangeLayout_StoredRatiosWithWrongCount_UsesDefault()
    {
        var group = Group(SplitKind.Grid2x2, Panes(4));
        group.RatiosByKind[SplitKind.Cols3] = new[] { 0.4 };
        var svc = Make(group);

        svc.ChangeLayout(group, SplitKind.Cols3);

        Assert.Equal(PaneLayout.Default(SplitKind.Cols3).Ratios, group.Layout.Ratios);
    }

    // ---- 探し方: 非表示のタブに効くのは SetView・SetPinned・SetLocked だけ ----

    /// <summary>見える [p0, p1]、非表示 [p2, p3] の親タブ (分割を通さずに作る。探し方だけを見るため)。</summary>
    private (WorkspaceService Svc, GroupModel Group, PaneModel[] P) Reduced()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Rows2, p[0], p[1]);
        group.HiddenPanes = new List<PaneModel> { p[2], p[3] };
        var svc = Make(group);
        return (svc, group, p);
    }

    [Fact]
    public void SetView_OnHiddenTab_IsApplied()
    {
        var (svc, _, p) = Reduced();
        var tab = p[2].Tabs[1];

        svc.SetView(tab, new ViewSettings { Mode = ViewMode.Details, SortColumn = "System.Size", Filter = "見積" });

        Assert.Equal(1, _changed);
        Assert.Equal(ViewMode.Details, tab.View.Mode);
        Assert.Equal("見積", tab.View.Filter);
    }

    [Fact]
    public void SetPinned_OnHiddenTab_IsApplied_InsideItsPane()
    {
        var (svc, group, p) = Reduced();
        var active = p[3].Tabs[p[3].ActiveTabIndex];
        var tab = p[3].Tabs[^1];

        svc.SetPinned(tab, true);

        Assert.Equal(1, _changed);
        Assert.True(tab.Pinned);
        Assert.Same(tab, p[3].Tabs[0]);
        Assert.Same(active, p[3].Tabs[p[3].ActiveTabIndex]);
        Assert.Equal(new[] { p[2], p[3] }, group.HiddenPanes);
    }

    [Fact]
    public void SetLocked_OnHiddenTab_IsApplied()
    {
        var (svc, _, p) = Reduced();
        var tab = p[2].Tabs[0];

        svc.SetLocked(tab, true);

        Assert.Equal(1, _changed);
        Assert.True(tab.Locked);
    }

    [Fact]
    public void ActivateTab_OnHiddenTab_Throws()
    {
        var (svc, group, p) = Reduced();

        Assert.Throws<ArgumentException>(() => svc.ActivateTab(p[2].Tabs[0]));

        Assert.Equal(0, _changed);
        Assert.Equal(0, group.ActivePaneIndex);
    }

    [Fact]
    public void OtherTabOperations_OnHiddenTab_Throw()
    {
        var (svc, _, p) = Reduced();
        var tab = p[3].Tabs[0];
        var before = p[3].Tabs.ToArray();

        Assert.Throws<ArgumentException>(() => svc.CloseTab(tab));
        Assert.Throws<ArgumentException>(() => svc.CloseOtherTabs(tab));
        Assert.Throws<ArgumentException>(() => svc.CloseKindFor(tab));
        Assert.Throws<ArgumentException>(() => svc.Navigate(tab, @"\\demo-sv\share\資料"));
        Assert.Throws<ArgumentException>(() => svc.GoUp(tab));
        Assert.Throws<ArgumentException>(() => svc.GoToHistory(tab, 0));
        Assert.Throws<ArgumentException>(() => svc.MoveTab(tab, p[0], 0));

        Assert.Equal(0, _changed);
        Assert.Equal(before, p[3].Tabs);
    }

    [Fact]
    public void MoveTab_ToHiddenPane_Throws()
    {
        var (svc, _, p) = Reduced();
        var tab = p[0].Tabs[0];

        Assert.Throws<ArgumentException>(() => svc.MoveTab(tab, p[2], 0));
        Assert.Throws<ArgumentException>(() => svc.OpenTab(p[2], @"C:\Demo\見積"));
        Assert.Throws<ArgumentException>(() => svc.ActivatePane(p[2]));

        Assert.Equal(0, _changed);
        Assert.Same(tab, p[0].Tabs[0]);
    }

    // ---- ほかの操作との関係 ----

    [Fact]
    public void RemoveGroup_PushesHiddenTabsToClosed_AfterVisible()
    {
        var keep = Group(SplitKind.Single, Pane(Tab(@"C:\Demo")));
        var p = Panes(4);
        var group = Group(SplitKind.Rows2, p[0], p[1]);
        group.HiddenPanes = new List<PaneModel> { p[2], p[3] };
        var svc = Make(keep, group);

        svc.RemoveGroup(group);

        // 今の決まり (ペイン・タブの順に入れ、最後のタブが先頭) を AllPanes() の順に当てた物
        var expected = p.SelectMany(pane => pane.Tabs.Select((t, i) => (Tab: t, PaneId: pane.Id, Index: i))).Reverse().ToList();
        var closed = svc.Workspace.ClosedTabs;
        Assert.Equal(expected.Count, closed.Count);
        Assert.Equal(expected.Select(e => e.Tab), closed.Select(c => c.Tab));
        Assert.Equal(expected.Select(e => e.PaneId), closed.Select(c => c.PaneId));
        Assert.Equal(expected.Select(e => e.Index), closed.Select(c => c.Index));
        Assert.All(closed, c => Assert.Equal(group.Id, c.GroupId));
    }

    [Fact]
    public void ReopenLastClosed_OriginalPaneHidden_GoesToActivePane()
    {
        // 元の親タブは残っているが、元のペインが非表示。今アクティブな親タブのアクティブなペインの末尾へ戻す
        var active = Pane(Tab(@"C:\Demo\a"), Tab(@"C:\Demo\b"));
        var current = Group(SplitKind.Single, active);
        var p = Panes(4);
        var origin = Group(SplitKind.Rows2, p[0], p[1]);
        origin.HiddenPanes = new List<PaneModel> { p[2], p[3] };
        var svc = Make(current, origin);
        var hiddenTabs = p[2].Tabs.ToArray();
        var closedTab = Tab(@"\\demo-sv\share\資料");
        svc.Workspace.ClosedTabs.Add(new ClosedTab { ClosedAt = T0, GroupId = origin.Id, PaneId = p[2].Id, Index = 0, Tab = closedTab });

        var reopened = svc.ReopenLastClosed();

        Assert.Same(closedTab, reopened);
        Assert.Same(closedTab, active.Tabs[^1]);
        Assert.Same(closedTab, svc.ActiveTab);
        Assert.Same(current, svc.ActiveGroup);
        Assert.Equal(hiddenTabs, p[2].Tabs);
    }

    // ---- GroupModel ----

    [Fact]
    public void AllPanes_ListsVisibleThenHidden_And_HiddenCounts()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Rows2, p[0], p[1]);
        group.HiddenPanes = new List<PaneModel> { p[2], p[3] };

        Assert.Equal(p, group.AllPanes());
        Assert.Equal((2, p[2].Tabs.Count + p[3].Tabs.Count), group.HiddenCounts());
        Assert.Equal((0, 0), Group(SplitKind.Single, Pane(Tab(@"C:\Demo"))).HiddenCounts());
    }

    // ---- 保存の形 (Task 8 の前に、今の WorkspaceJson のままで往復するかを控える) ----

    [Fact]
    public void Json_RoundTrip_KeepsHiddenPanesAndRatiosByKind()
    {
        var p = Panes(4);
        var group = Group(SplitKind.Rows2, p[0], p[1]);
        group.HiddenPanes = new List<PaneModel> { p[2], p[3] };
        group.RatiosByKind[SplitKind.Grid2x2] = new[] { 0.3, 0.7 };
        var w = new Workspace { Groups = { group } };

        var json = WorkspaceJson.Serialize(w);
        var back = WorkspaceJson.Deserialize(json).Groups[0];

        Assert.Contains("\"RatiosByKind\":{\"Grid2x2\":[0.3,0.7]}", json);
        Assert.Equal(new[] { p[2].Id, p[3].Id }, back.HiddenPanes.Select(x => x.Id));
        Assert.Equal(p[3].Tabs.Select(t => t.Id), back.HiddenPanes[1].Tabs.Select(t => t.Id));
        Assert.Equal(p[3].ActiveTabIndex, back.HiddenPanes[1].ActiveTabIndex);
        Assert.Equal(new[] { 0.3, 0.7 }, back.RatiosByKind[SplitKind.Grid2x2]);
        Assert.Equal(json, WorkspaceJson.Serialize(new Workspace { Groups = { back } }));
    }
}
