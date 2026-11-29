using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>
/// 非表示のペインのタブを、アクティブなペインへ集める・集めたタブを元のペインへ戻す (0.2.3 J08、設計書 3.4・3.9)。
/// 戻すのは「今もその親タブの見えるペインにある物だけ」。期待する数と並びは、どれも手で数えた値を書く
/// (戻り値はそのままステータスバーの「タブ N 個を…」になる)。
/// </summary>
public class GatherHiddenTabsTests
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

    private static string[] Paths(PaneModel p) => p.Tabs.Select(t => t.IntendedPath).ToArray();

    private const string A = @"C:\Demo\見積\";
    private const string B = @"C:\Demo\見積\b\";
    private const string S = @"\\demo-sv\share\資料\";

    /// <summary>
    /// 2×2 から上下 2 へ減らした親タブ (分割の操作で作る)。見える [p0, p1]、非表示 [p2, p3]、アクティブなペインは p0。
    /// p0: a0 a1 (アクティブ a0) / p1: b0 b1 b2 (アクティブ b2) / p2: c0 c1 (アクティブ c1) / p3: d0 d1 d2 (アクティブ d1)。
    /// タブは全部で 10、非表示は 5。作ったあと _changed は 0 に戻す。
    /// </summary>
    private (WorkspaceService Svc, GroupModel G, PaneModel P0, PaneModel P1, PaneModel P2, PaneModel P3) Standard(params GroupModel[] others)
    {
        var p0 = Pane(Tab(A + "a0"), Tab(A + "a1"));
        var p1 = Pane(Tab(B + "b0"), Tab(B + "b1"), Tab(B + "b2"));
        p1.ActiveTabIndex = 2;
        var p2 = Pane(Tab(S + "c0"), Tab(S + "c1"));
        p2.ActiveTabIndex = 1;
        var p3 = Pane(Tab(S + "d0"), Tab(S + "d1"), Tab(S + "d2"));
        p3.ActiveTabIndex = 1;
        var g = Group(SplitKind.Grid2x2, p0, p1, p2, p3);
        var svc = Make(new[] { g }.Concat(others).ToArray());
        svc.ChangeLayout(g, SplitKind.Rows2);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        _changed = 0;
        return (svc, g, p0, p1, p2, p3);
    }

    private static TabModel TabAt(PaneModel p, string path) => p.Tabs.Single(t => t.IntendedPath == path);

    /// <summary>
    /// どのテストの最後にも: 作業場の決まり (見えるペインは空でない・添字が範囲内・非表示のペインも空でない)、
    /// 全部の親タブの全部のペインと閉じたタブを通してタブの Id に重なりが無いこと、ペインの Id に重なりが無いこと、
    /// 全部のペインでピン留めのタブが左端にまとまっていること。
    /// </summary>
    private static void AssertWellFormed(WorkspaceService svc)
    {
        var w = svc.Workspace;
        Assert.NotEmpty(w.Groups);
        Assert.InRange(w.ActiveGroupIndex, 0, w.Groups.Count - 1);
        foreach (var g in w.Groups)
        {
            Assert.NotEmpty(g.Panes);
            Assert.InRange(g.ActivePaneIndex, 0, g.Panes.Count - 1);
            foreach (var p in g.AllPanes())
            {
                Assert.NotEmpty(p.Tabs);
                Assert.InRange(p.ActiveTabIndex, 0, p.Tabs.Count - 1);
                var pinned = p.Tabs.Count(t => t.Pinned);
                Assert.All(p.Tabs.Take(pinned), t => Assert.True(t.Pinned));
            }
        }
        var tabIds = w.Groups.SelectMany(g => g.AllPanes()).SelectMany(p => p.Tabs).Select(t => t.Id)
            .Concat(w.ClosedTabs.Select(c => c.Tab.Id)).ToList();
        Assert.Equal(tabIds.Count, tabIds.Distinct().Count());
        var paneIds = w.Groups.SelectMany(g => g.AllPanes()).Select(p => p.Id).ToList();
        Assert.Equal(paneIds.Count, paneIds.Distinct().Count());
    }

    private static int TabCount(GroupModel g) => g.AllPanes().Sum(p => p.Tabs.Count);

    // ---- 集める ----

    [Fact]
    public void Gather_AppendsHiddenTabsToActivePane_InOrder()
    {
        var (svc, g, p0, p1, p2, p3) = Standard();
        var a0 = p0.Tabs[0];
        var gathered = p2.Tabs.Concat(p3.Tabs).ToArray();

        var n = svc.GatherHiddenTabs(g);

        Assert.Equal(5, n);
        Assert.Equal(new[] { A + "a0", A + "a1", S + "c0", S + "c1", S + "d0", S + "d1", S + "d2" }, Paths(p0));
        Assert.Equal(gathered, p0.Tabs.Skip(2)); // 同じインスタンスが動く (写しではない)
        Assert.Empty(g.HiddenPanes);
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        Assert.Equal(0, p0.ActiveTabIndex);
        Assert.Same(a0, p0.Tabs[p0.ActiveTabIndex]);
        Assert.Equal(new[] { B + "b0", B + "b1", B + "b2" }, Paths(p1));
        Assert.Equal(2, p1.ActiveTabIndex);
        Assert.Equal(0, g.ActivePaneIndex);
        Assert.Equal(1, _changed);
        Assert.Equal(10, TabCount(g));
        Assert.True(svc.CanUndoGather(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void Gather_NoHidden_ReturnsZero_NoRaise()
    {
        var p0 = Pane(Tab(A + "a0"), Tab(A + "a1"));
        var g = Group(SplitKind.Single, p0);
        var svc = Make(g);
        var before = p0.Tabs.ToArray();

        var n = svc.GatherHiddenTabs(g);

        Assert.Equal(0, n);
        Assert.Equal(0, _changed);
        Assert.Equal(before, p0.Tabs);
        Assert.False(svc.CanUndoGather(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void Gather_NoHidden_KeepsExistingMemo()
    {
        var (svc, g, _, _, p2, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var changed = _changed;

        var n = svc.GatherHiddenTabs(g); // 集める物が無い = 集めていない。控えは捨てない

        Assert.Equal(0, n);
        Assert.Equal(changed, _changed);
        Assert.True(svc.CanUndoGather(g));
        Assert.Equal(5, svc.UndoGather(g));
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        AssertWellFormed(svc);
    }

    /// <summary>古い決まり (分割を減らすと、消えるペインのタブを残る最後のペインの末尾へ) と同じ結果になる: アクティブなペインが残る最後のペインのとき。</summary>
    [Fact]
    public void Gather_ActivePaneIsLast_MatchesTheOldMergeOrder()
    {
        var p0 = Pane(Tab(A + "a"));
        var p1 = Pane(Tab(A + "b"), Tab(A + "c"));
        var p2 = Pane(Tab(S + "d"));
        var p3 = Pane(Tab(S + "e"), Tab(S + "f"));
        var g = Group(SplitKind.Grid2x2, p0, p1, p2, p3);
        g.ActivePaneIndex = 3;
        var svc = Make(g);
        svc.ChangeLayout(g, SplitKind.Cols2);
        Assert.Equal(1, g.ActivePaneIndex);
        _changed = 0;

        var n = svc.GatherHiddenTabs(g);

        Assert.Equal(3, n);
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        Assert.Equal(new[] { A + "a" }, Paths(p0));
        Assert.Equal(new[] { A + "b", A + "c", S + "d", S + "e", S + "f" }, Paths(p1));
        Assert.Equal(6, TabCount(g));
        Assert.Equal(1, g.ActivePaneIndex);
        Assert.Equal(1, _changed);
        AssertWellFormed(svc);
    }

    /// <summary>
    /// ピン留めのタブは行き先のピン留めの範囲の末尾、それ以外は末尾 (どちらもペインの順・タブの順)。アクティブなタブは同じタブのまま。
    /// 行き先 p0: P (ピン)・u0・u1、アクティブは u0。非表示 p2: hp1 (ピン)・hu1 / p3: hp2 (ピン)・hu2 (ロック)・hu3。
    /// </summary>
    [Fact]
    public void Gather_PinnedHiddenTabs_GoToTheEndOfThePinnedRange_ActiveTabUnchanged()
    {
        var (svc, g, p0, p2, p3) = PinnedFixture();
        var u0 = TabAt(p0, A + "u0");

        var n = svc.GatherHiddenTabs(g);

        Assert.Equal(5, n);
        Assert.Equal(new[] { A + "P", S + "hp1", S + "hp2", A + "u0", A + "u1", S + "hu1", S + "hu2", S + "hu3" }, Paths(p0));
        Assert.Equal(3, p0.ActiveTabIndex);
        Assert.Same(u0, p0.Tabs[p0.ActiveTabIndex]);
        Assert.Empty(g.HiddenPanes);
        Assert.True(TabAt(p0, S + "hu2").Locked);
        Assert.Equal(1, _changed);
        AssertWellFormed(svc);
    }

    private (WorkspaceService Svc, GroupModel G, PaneModel P0, PaneModel P2, PaneModel P3) PinnedFixture()
    {
        var p0 = Pane(Tab(A + "P", pinned: true), Tab(A + "u0"), Tab(A + "u1"));
        p0.ActiveTabIndex = 1;
        var p1 = Pane(Tab(B + "b0"));
        var p2 = Pane(Tab(S + "hp1", pinned: true), Tab(S + "hu1"));
        p2.ActiveTabIndex = 1;
        var p3 = Pane(Tab(S + "hp2", pinned: true), Tab(S + "hu2", locked: true), Tab(S + "hu3"));
        p3.ActiveTabIndex = 2;
        var g = Group(SplitKind.Rows2, p0, p1);
        g.HiddenPanes = new List<PaneModel> { p2, p3 };
        var svc = Make(g);
        return (svc, g, p0, p2, p3);
    }

    // ---- 戻す ----

    [Fact]
    public void UndoGather_RestoresPanesTabsAndActiveTab()
    {
        var (svc, g, p0, p1, p2, p3) = Standard();
        var before = g.AllPanes().Select(p => (Pane: p, p.Id, Tabs: p.Tabs.ToArray(), p.ActiveTabIndex)).ToList();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var changed = _changed;

        var n = svc.UndoGather(g);

        Assert.Equal(5, n);
        Assert.Equal(changed + 1, _changed);
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        Assert.Equal(new[] { p2.Id, p3.Id }, g.HiddenPanes.Select(p => p.Id));
        var all = g.AllPanes().ToList();
        Assert.Equal(before.Count, all.Count);
        for (var i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].Id, all[i].Id);
            Assert.Same(before[i].Pane, all[i]); // ペインも元のインスタンス (画面側は Id で ViewModel を引く。古い参照を残さない)
            Assert.Equal(before[i].Tabs, all[i].Tabs); // 同じタブのインスタンスが同じ順
            Assert.Equal(before[i].ActiveTabIndex, all[i].ActiveTabIndex);
        }
        Assert.Equal(0, g.ActivePaneIndex);
        Assert.Equal(10, TabCount(g));
        Assert.False(svc.CanUndoGather(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_Twice_SecondReturnsZero_NoRaise()
    {
        var (svc, g, p0, _, _, _) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        Assert.Equal(5, svc.UndoGather(g));
        var changed = _changed;
        var tabs = p0.Tabs.ToArray();

        Assert.Equal(0, svc.UndoGather(g));

        Assert.Equal(changed, _changed);
        Assert.Equal(tabs, p0.Tabs);
        Assert.Equal(2, g.HiddenPanes.Count);
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_NoMemo_ReturnsZero_ChangesNothing()
    {
        var (svc, g, p0, p1, p2, p3) = Standard();

        Assert.False(svc.CanUndoGather(g));
        Assert.Equal(0, svc.UndoGather(g));

        Assert.Equal(0, _changed);
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_SkipsClosedTab()
    {
        var (svc, g, p0, _, p2, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var d0 = TabAt(p0, S + "d0");
        svc.CloseTab(d0);

        var n = svc.UndoGather(g);

        Assert.Equal(4, n);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        Assert.Equal(new[] { S + "c0", S + "c1" }, Paths(p2));
        Assert.Equal(1, p2.ActiveTabIndex);
        Assert.Equal(new[] { S + "d1", S + "d2" }, Paths(p3));
        Assert.Equal(0, p3.ActiveTabIndex); // 控えのアクティブ d1 が残っている → その位置
        Assert.Equal(new[] { A + "a0", A + "a1" }, Paths(p0));
        Assert.Same(d0, svc.Workspace.ClosedTabs[0].Tab);
        Assert.Equal(10 - 1, TabCount(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_SkipsTabMovedToAnotherGroup()
    {
        var o0 = Pane(Tab(A + "other"));
        var other = Group(SplitKind.Single, o0);
        var (svc, g, p0, _, p2, p3) = Standard(other);
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var c0 = TabAt(p0, S + "c0");
        svc.MoveTab(c0, o0, o0.Tabs.Count);

        var n = svc.UndoGather(g);

        Assert.Equal(4, n);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        Assert.Equal(new[] { S + "c1" }, Paths(p2));
        Assert.Equal(0, p2.ActiveTabIndex);
        Assert.Equal(new[] { S + "d0", S + "d1", S + "d2" }, Paths(p3));
        Assert.Equal(1, p3.ActiveTabIndex);
        Assert.Equal(new[] { A + "other", S + "c0" }, Paths(o0));
        Assert.Same(c0, o0.Tabs[1]);
        Assert.Equal(10 - 1, TabCount(g));
        Assert.Equal(2, TabCount(other));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_TakesBackTabMovedToAnotherVisiblePane()
    {
        var (svc, g, p0, p1, p2, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var d2 = TabAt(p0, S + "d2");
        svc.MoveTab(d2, p1, p1.Tabs.Count);
        Assert.Equal(new[] { B + "b0", B + "b1", B + "b2", S + "d2" }, Paths(p1));

        var n = svc.UndoGather(g);

        Assert.Equal(5, n);
        Assert.Equal(new[] { B + "b0", B + "b1", B + "b2" }, Paths(p1));
        Assert.Equal(2, p1.ActiveTabIndex);
        Assert.Equal(new[] { S + "d0", S + "d1", S + "d2" }, Paths(p3));
        Assert.Same(d2, p3.Tabs[2]);
        Assert.Equal(1, p3.ActiveTabIndex);
        Assert.Equal(new[] { S + "c0", S + "c1" }, Paths(p2));
        Assert.Equal(new[] { A + "a0", A + "a1" }, Paths(p0));
        Assert.Equal(10, TabCount(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_PaneWithNoSurvivingTabs_IsNotRecreated()
    {
        var (svc, g, p0, _, _, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        svc.CloseTab(TabAt(p0, S + "c0"));
        svc.CloseTab(TabAt(p0, S + "c1"));

        var n = svc.UndoGather(g);

        Assert.Equal(3, n);
        Assert.Equal(new[] { p3.Id }, g.HiddenPanes.Select(p => p.Id));
        Assert.Equal(new[] { S + "d0", S + "d1", S + "d2" }, Paths(p3));
        Assert.Equal(1, p3.ActiveTabIndex);
        Assert.Equal(10 - 2, TabCount(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_ActiveTabClosed_ActiveIndexIsZero()
    {
        var (svc, g, p0, _, _, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        svc.CloseTab(TabAt(p0, S + "d1")); // p3 のアクティブだったタブ (控えの添字は 1)

        var n = svc.UndoGather(g);

        Assert.Equal(4, n);
        Assert.Equal(new[] { S + "d0", S + "d2" }, Paths(p3));
        Assert.Equal(0, p3.ActiveTabIndex);
        Assert.Equal(10 - 1, TabCount(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_WhenTargetPaneKeepsOnlyGatheredTabs_LeavesAPcTab()
    {
        var (svc, g, p0, _, p2, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        svc.CloseTab(TabAt(p0, A + "a0"));
        svc.CloseTab(TabAt(p0, A + "a1"));
        Assert.Equal(new[] { S + "c0", S + "c1", S + "d0", S + "d1", S + "d2" }, Paths(p0));

        var n = svc.UndoGather(g);

        Assert.Equal(5, n); // 足した PC は数えない
        Assert.Equal(new[] { "PC" }, Paths(p0));
        Assert.Equal(0, p0.ActiveTabIndex);
        Assert.Equal(new[] { S + "c0", S + "c1" }, Paths(p2));
        Assert.Equal(new[] { S + "d0", S + "d1", S + "d2" }, Paths(p3));
        Assert.Equal(10 - 2 + 1, TabCount(g));
        AssertWellFormed(svc);
    }

    /// <summary>
    /// 設計書 3.9 の組み合わせ: 集める → 1 つ閉じる・1 つ別の見えるペインへ移す・1 つ別の親タブへ移す → 戻す。
    /// この親タブの見えるペインに残っている物だけが、元のペインへ元の順で帰る。
    /// </summary>
    [Fact]
    public void UndoGather_AfterCloseMoveToPaneAndMoveToGroup_OnlyRemainingTabsReturn()
    {
        var o0 = Pane(Tab(A + "other"));
        var other = Group(SplitKind.Single, o0);
        var (svc, g, p0, p1, p2, p3) = Standard(other);
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        Assert.Equal(new[] { A + "a0", A + "a1", S + "c0", S + "c1", S + "d0", S + "d1", S + "d2" }, Paths(p0));
        var c0 = TabAt(p0, S + "c0");
        var d2 = TabAt(p0, S + "d2");
        var d0 = TabAt(p0, S + "d0");
        svc.CloseTab(c0);
        svc.MoveTab(d2, p1, p1.Tabs.Count);
        svc.MoveTab(d0, o0, o0.Tabs.Count);

        var n = svc.UndoGather(g);

        // 集めた 5 − 閉じた c0 − ほかの親タブへ移した d0 = 3 (c1, d1, d2。p1 へ移した d2 も帰る)
        Assert.Equal(3, n);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        Assert.Equal(new[] { S + "c1" }, Paths(p2));
        Assert.Equal(0, p2.ActiveTabIndex); // 控えのアクティブ c1 が残っている → その位置
        Assert.Equal(new[] { S + "d1", S + "d2" }, Paths(p3));
        Assert.Same(d2, p3.Tabs[1]);
        Assert.Equal(0, p3.ActiveTabIndex); // 控えのアクティブ d1 → その位置
        Assert.Equal(new[] { A + "a0", A + "a1" }, Paths(p0));
        Assert.Equal(new[] { B + "b0", B + "b1", B + "b2" }, Paths(p1));
        Assert.Equal(2, p1.ActiveTabIndex);
        Assert.Equal(new[] { A + "other", S + "d0" }, Paths(o0));
        Assert.Same(d0, o0.Tabs[1]);
        Assert.Same(c0, svc.Workspace.ClosedTabs[0].Tab);
        // 10 − 閉じた 1 − ほかの親タブへ移した 1
        Assert.Equal(8, TabCount(g));
        Assert.Equal(2, TabCount(other));
        AssertWellFormed(svc);
    }

    /// <summary>レビューの焦点 3: 集めたタブを閉じる・別の親タブへ移す・行き先の元のタブを全部閉じる → 戻す。</summary>
    [Fact]
    public void UndoGather_AfterCloseMoveToGroupAndEmptyingTarget_OnlySurvivorsReturn()
    {
        var o0 = Pane(Tab(A + "other"));
        var other = Group(SplitKind.Single, o0);
        var (svc, g, p0, p1, p2, p3) = Standard(other);
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        svc.CloseTab(TabAt(p0, S + "c0"));
        var d0 = TabAt(p0, S + "d0");
        svc.MoveTab(d0, o0, o0.Tabs.Count);
        svc.CloseTab(TabAt(p0, A + "a0"));
        svc.CloseTab(TabAt(p0, A + "a1"));
        Assert.Equal(new[] { S + "c1", S + "d1", S + "d2" }, Paths(p0));

        var n = svc.UndoGather(g);

        Assert.Equal(3, n);
        Assert.Equal(new[] { "PC" }, Paths(p0));
        Assert.Equal(new[] { B + "b0", B + "b1", B + "b2" }, Paths(p1));
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        Assert.Equal(new[] { S + "c1" }, Paths(p2));
        Assert.Equal(0, p2.ActiveTabIndex);
        Assert.Equal(new[] { S + "d1", S + "d2" }, Paths(p3));
        Assert.Equal(0, p3.ActiveTabIndex);
        Assert.Equal(new[] { A + "other", S + "d0" }, Paths(o0));
        // 10 − 閉じた 3 − ほかの親タブへ移した 1 + 足した PC 1
        Assert.Equal(7, TabCount(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_PinnedAndLockedTabs_KeepFlagsAndOrder()
    {
        var (svc, g, p0, p2, p3) = PinnedFixture();
        var before = new[] { p2, p3 }.Select(p => (p.Tabs.ToArray(), p.ActiveTabIndex)).ToList();
        Assert.Equal(5, svc.GatherHiddenTabs(g));

        var n = svc.UndoGather(g);

        Assert.Equal(5, n);
        Assert.Equal(new[] { A + "P", A + "u0", A + "u1" }, Paths(p0));
        Assert.Equal(1, p0.ActiveTabIndex);
        Assert.Equal(new[] { p2, p3 }, g.HiddenPanes);
        Assert.Equal(before[0].Item1, p2.Tabs);
        Assert.Equal(before[0].ActiveTabIndex, p2.ActiveTabIndex);
        Assert.Equal(before[1].Item1, p3.Tabs);
        Assert.Equal(before[1].ActiveTabIndex, p3.ActiveTabIndex);
        Assert.True(TabAt(p2, S + "hp1").Pinned);
        Assert.True(TabAt(p3, S + "hp2").Pinned);
        Assert.True(TabAt(p3, S + "hu2").Locked);
        Assert.False(TabAt(p3, S + "hu3").Pinned);
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_AfterUnpinningTheFirstGatheredTab_KeepsPinnedTabsFirst()
    {
        var p0 = Pane(Tab(A + "a"));
        var p1 = Pane(Tab(B + "b"));
        var p2 = Pane(Tab(S + "x0", pinned: true), Tab(S + "x1", pinned: true), Tab(S + "x2"));
        p2.ActiveTabIndex = 0;
        var g = Group(SplitKind.Rows2, p0, p1);
        g.HiddenPanes = new List<PaneModel> { p2 };
        var svc = Make(g);
        Assert.Equal(3, svc.GatherHiddenTabs(g));
        Assert.Equal(new[] { S + "x0", S + "x1", A + "a", S + "x2" }, Paths(p0));
        svc.SetPinned(TabAt(p0, S + "x0"), false);

        var n = svc.UndoGather(g);

        Assert.Equal(3, n);
        Assert.Equal(new[] { S + "x1", S + "x0", S + "x2" }, Paths(p2));
        Assert.Equal(1, p2.ActiveTabIndex); // 控えのアクティブ x0 を Id で引く (控えの添字 0 ではない)
        Assert.Equal(new[] { A + "a" }, Paths(p0));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_AfterPinningAGatheredTab_KeepsPinnedTabsFirst()
    {
        var p0 = Pane(Tab(A + "a"));
        var p1 = Pane(Tab(B + "b"));
        var p2 = Pane(Tab(S + "y0"), Tab(S + "y1"), Tab(S + "y2"));
        p2.ActiveTabIndex = 2;
        var g = Group(SplitKind.Rows2, p0, p1);
        g.HiddenPanes = new List<PaneModel> { p2 };
        var svc = Make(g);
        Assert.Equal(3, svc.GatherHiddenTabs(g));
        svc.SetPinned(TabAt(p0, S + "y2"), true);
        Assert.Equal(new[] { S + "y2", A + "a", S + "y0", S + "y1" }, Paths(p0));

        var n = svc.UndoGather(g);

        Assert.Equal(3, n);
        Assert.Equal(new[] { S + "y2", S + "y0", S + "y1" }, Paths(p2));
        Assert.Equal(0, p2.ActiveTabIndex);
        Assert.Equal(new[] { A + "a" }, Paths(p0));
        AssertWellFormed(svc);
    }

    [Fact]
    public void UndoGather_NothingSurvived_NoRaise_ConsumesMemo()
    {
        var (svc, g, p0, p1, _, _) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        foreach (var path in new[] { "c0", "c1", "d0", "d1", "d2" })
        {
            svc.CloseTab(TabAt(p0, S + path));
        }
        Assert.True(svc.CanUndoGather(g));
        var changed = _changed;

        var n = svc.UndoGather(g);

        Assert.Equal(0, n);
        Assert.Equal(changed, _changed);
        Assert.False(svc.CanUndoGather(g));
        Assert.Empty(g.HiddenPanes);
        Assert.Equal(new[] { A + "a0", A + "a1" }, Paths(p0));
        Assert.Equal(new[] { p0, p1 }, g.Panes);
        AssertWellFormed(svc);
    }

    // ---- 控えを捨てる場面 ----

    [Fact]
    public void CanUndoGather_FalseAfter_ChangeLayout()
    {
        var (svc, g, p0, _, _, _) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        Assert.True(svc.CanUndoGather(g));

        svc.ChangeLayout(g, SplitKind.Grid2x2);

        Assert.False(svc.CanUndoGather(g));
        var changed = _changed;
        var tabs = p0.Tabs.ToArray();
        Assert.Equal(0, svc.UndoGather(g));
        Assert.Equal(changed, _changed);
        Assert.Equal(tabs, p0.Tabs);
        Assert.Empty(g.HiddenPanes);
        AssertWellFormed(svc);
    }

    [Fact]
    public void CanUndoGather_StaysAfter_SameKindChangeLayout()
    {
        var (svc, g, _, _, _, _) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));

        svc.ChangeLayout(g, SplitKind.Rows2); // 同じ種類: 何も変わらない。控えも残る

        Assert.True(svc.CanUndoGather(g));
        AssertWellFormed(svc);
    }

    /// <summary>
    /// もう一度集めると、前の控えは捨て、新しい控えだけが残る (1 段だけ)。
    /// 集めたあとに非表示のペインができるのはふつう分割の変更 (それ自体が控えを捨てる) なので、ここではモデルに直接 1 つ足して確かめる。
    /// </summary>
    [Fact]
    public void SecondGather_ReplacesTheFirstMemo_UndoReturnsOnlyTheSecondGather()
    {
        var (svc, g, p0, _, _, _) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        var p4 = Pane(Tab(S + "e0"), Tab(S + "e1"));
        g.HiddenPanes.Add(p4);

        Assert.Equal(2, svc.GatherHiddenTabs(g));
        Assert.True(svc.CanUndoGather(g));

        var n = svc.UndoGather(g);

        Assert.Equal(2, n);
        Assert.Equal(new[] { p4 }, g.HiddenPanes);
        Assert.Equal(new[] { A + "a0", A + "a1", S + "c0", S + "c1", S + "d0", S + "d1", S + "d2" }, Paths(p0));
        Assert.False(svc.CanUndoGather(g));
        Assert.Equal(0, svc.UndoGather(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void CanUndoGather_FalseAfter_RemoveGroup()
    {
        var keep = Group(SplitKind.Single, Pane(Tab(A + "keep")));
        var (svc, g, _, _, _, _) = Standard(keep);
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        Assert.True(svc.CanUndoGather(g));

        svc.RemoveGroup(g);

        Assert.False(svc.CanUndoGather(g));
        AssertWellFormed(svc);
    }

    [Fact]
    public void CanUndoGather_FalseAfter_Replace()
    {
        var (svc, g, _, _, _, _) = Standard();
        // 同じ親タブ (同じ Id) を持つ復元ポイント: 控えの鍵が一致しても、入れ替えたら戻せない
        var json = WorkspaceJson.Serialize(svc.Workspace);
        Assert.Equal(5, svc.GatherHiddenTabs(g));
        Assert.True(svc.CanUndoGather(g));

        svc.Replace(WorkspaceJson.Deserialize(json));

        var restored = svc.Workspace.Groups.Single();
        Assert.Equal(g.Id, restored.Id);
        Assert.Equal(2, restored.HiddenPanes.Count);
        Assert.False(svc.CanUndoGather(restored));
        Assert.False(svc.CanUndoGather(g));
        var changed = _changed;
        var panes = restored.AllPanes().Select(p => p.Tabs.ToArray()).ToList();
        Assert.Equal(0, svc.UndoGather(restored));
        Assert.Equal(changed, _changed);
        Assert.Equal(panes, restored.AllPanes().Select(p => p.Tabs.ToArray()).ToList());
        AssertWellFormed(svc);
    }

    /// <summary>控えは保存しない: 集めたあとの JSON に、集める前のペインの Id は現れない。</summary>
    [Fact]
    public void Gather_MemoIsNotSerialized()
    {
        var (svc, g, _, _, p2, p3) = Standard();
        Assert.Equal(5, svc.GatherHiddenTabs(g));

        var json = WorkspaceJson.Serialize(svc.Workspace);

        Assert.True(svc.CanUndoGather(g));
        Assert.DoesNotContain(p2.Id.ToString(), json);
        Assert.DoesNotContain(p3.Id.ToString(), json);
        AssertWellFormed(svc);
    }
}
