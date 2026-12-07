using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>
/// 見えているペイン 2 つの位置の入れ替え (R06、設計書 6.1)。同じインスタンスを動かし、アクティブなペインは同じペインのまま、
/// 分割の種類・比率・非表示のペイン・集めたタブの控えには触らない。主張はフックの外で行う (フックの中では値を控えるだけ)。
/// </summary>
public class PaneSwapTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(T0);
    private int _changed;

    private static Guid Gid(int n) => new(n, 0, 0, new byte[8]);

    private static TabModel Tab(string path, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        IntendedPath = path,
        History = new List<string> { path },
        HistoryIndex = 0,
    };

    private static PaneModel Pane(Guid? id, params TabModel[] tabs) => new()
    {
        Id = id ?? Guid.NewGuid(),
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
        var svc = new WorkspaceService(new Workspace { Groups = groups.ToList() }, _clock);
        svc.Changed += () => _changed++;
        return svc;
    }

    /// <summary>ペイン 4 つ (p0..p3) の 2×2 の親タブ。各ペインにタブが 2 つ。作ったあと _changed は 0。</summary>
    private (WorkspaceService Svc, GroupModel G, PaneModel[] P) Four()
    {
        var p = Enumerable.Range(0, 4)
            .Select(i => Pane(null, Tab($@"C:\Demo\見積\p{i}a"), Tab($@"C:\Demo\見積\p{i}b")))
            .ToArray();
        var g = Group(SplitKind.Grid2x2, p);
        var svc = Make(g);
        _changed = 0;
        return (svc, g, p);
    }

    private static void AssertPanes(GroupModel g, params PaneModel[] expected)
    {
        Assert.Equal(expected.Length, g.Panes.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Same(expected[i], g.Panes[i]);
        }
    }

    [Fact]
    public void SwapPanes_Adjacent_SwapsTheSameInstances()
    {
        var (svc, g, p) = Four();
        var tabs = p.Select(x => x.Tabs.ToArray()).ToArray();

        svc.SwapPanes(g, 1, 2);

        AssertPanes(g, p[0], p[2], p[1], p[3]);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(tabs[i].Length, p[i].Tabs.Count);
            for (var k = 0; k < tabs[i].Length; k++)
            {
                Assert.Same(tabs[i][k], p[i].Tabs[k]);
            }
        }
    }

    [Fact]
    public void SwapPanes_FirstAndLast()
    {
        var (svc, g, p) = Four();

        svc.SwapPanes(g, 0, 3);

        AssertPanes(g, p[3], p[1], p[2], p[0]);
    }

    [Theory]
    [InlineData(0, 0, 2, 2)]
    [InlineData(2, 0, 2, 0)]
    [InlineData(1, 0, 2, 1)]
    public void SwapPanes_ActivePaneStaysTheSamePane(int active, int a, int b, int expectedIndex)
    {
        var (svc, g, _) = Four();
        g.ActivePaneIndex = active;
        var pane = g.Panes[active];

        svc.SwapPanes(g, a, b);

        Assert.Equal(expectedIndex, g.ActivePaneIndex);
        Assert.Same(pane, g.Panes[g.ActivePaneIndex]);
    }

    [Fact]
    public void SwapPanes_ActiveIndexIsSetBeforeTheChangeIsRaised()
    {
        var (svc, g, p) = Four();
        g.ActivePaneIndex = 0;
        PaneModel? seen = null;
        svc.Changed += () => seen = g.Panes[g.ActivePaneIndex];

        svc.SwapPanes(g, 0, 2);

        Assert.Same(p[0], seen);
    }

    [Fact]
    public void SwapPanes_KeepsLayoutRatiosAndHiddenPanes()
    {
        var (svc, g, p) = Four();
        svc.SetLayoutRatios(g, new[] { 0.3, 0.7 });
        var otherKind = new[] { 0.25, 0.75 };
        g.RatiosByKind[SplitKind.Cols2] = otherKind;
        var h0 = Pane(null, Tab(@"C:\Demo\見積\h0"));
        var h1 = Pane(null, Tab(@"C:\Demo\見積\h1"));
        g.HiddenPanes = new List<PaneModel> { h0, h1 };
        var kind = g.Layout.Kind;
        var ratios = g.Layout.Ratios.ToArray();

        svc.SwapPanes(g, 0, 1);

        Assert.Equal(kind, g.Layout.Kind);
        Assert.Equal(ratios, g.Layout.Ratios);
        Assert.Equal(new[] { SplitKind.Cols2 }, g.RatiosByKind.Keys);
        Assert.Equal(otherKind, g.RatiosByKind[SplitKind.Cols2]);
        Assert.Equal(2, g.HiddenPanes.Count);
        Assert.Same(h0, g.HiddenPanes[0]);
        Assert.Same(h1, g.HiddenPanes[1]);
        AssertPanes(g, p[1], p[0], p[2], p[3]);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 4)]
    [InlineData(4, 0)]
    [InlineData(2, 2)]
    public void SwapPanes_OutOfRangeOrSame_ChangesNothing_NoRaise(int a, int b)
    {
        var (svc, g, p) = Four();
        g.ActivePaneIndex = 2;

        svc.SwapPanes(g, a, b);

        AssertPanes(g, p);
        Assert.Equal(2, g.ActivePaneIndex);
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SwapPanes_RaisesChangedOnce()
    {
        var (svc, g, _) = Four();

        svc.SwapPanes(g, 1, 3);

        Assert.Equal(1, _changed);
    }

    [Fact]
    public void SwapPanes_UnknownGroup_Throws()
    {
        var (svc, _, _) = Four();
        var stranger = Group(SplitKind.Cols2, Pane(null, Tab("PC")), Pane(null, Tab("PC")));

        // ChangeLayout に作業場に無い親タブを渡したときと同じ型
        Assert.Throws<ArgumentException>(() => svc.ChangeLayout(stranger, SplitKind.Single));
        Assert.Throws<ArgumentException>(() => svc.SwapPanes(stranger, 0, 1));
        Assert.Equal(0, _changed);
    }

    [Fact]
    public void SwapPanes_RoundTripsThroughJson()
    {
        var (svc, g, p) = Four();
        g.ActivePaneIndex = 3;

        svc.SwapPanes(g, 0, 3);
        var restored = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(svc.Workspace)).Groups.Single();

        Assert.Equal(new[] { p[3].Id, p[1].Id, p[2].Id, p[0].Id }, restored.Panes.Select(x => x.Id));
        Assert.Equal(g.ActivePaneIndex, restored.ActivePaneIndex);
        Assert.Equal(0, restored.ActivePaneIndex);
    }

    [Fact]
    public void SwapPanes_ThenReduceAndRestoreLayout_KeepsTheSwappedOrder()
    {
        var (svc, g, p) = Four();

        svc.SwapPanes(g, 0, 3);
        svc.ChangeLayout(g, SplitKind.Cols2);
        AssertPanes(g, p[3], p[1]);
        svc.ChangeLayout(g, SplitKind.Grid2x2);

        AssertPanes(g, p[3], p[1], p[2], p[0]);
    }

    // ---- 集めたタブの控え ----

    /// <summary>
    /// 同じ形の作業場 (ペインの Id・タブの Id は番号で固定)。2×2 から上下 2 へ減らし、見える [p0, p1]、非表示 [p2, p3]。
    /// p0: a0 a1 / p1: b0 b1 / p2: c0 c1 / p3: d0 d1。
    /// </summary>
    private (WorkspaceService Svc, GroupModel G, PaneModel P0, PaneModel P1) GatherWorld()
    {
        PaneModel P(int n, string x) => Pane(Gid(100 + n), Tab($@"C:\Demo\見積\{x}0", Gid(10 * n + 1)), Tab($@"C:\Demo\見積\{x}1", Gid(10 * n + 2)));
        var p0 = P(0, "a");
        var p1 = P(1, "b");
        var g = Group(SplitKind.Grid2x2, p0, p1, P(2, "c"), P(3, "d"));
        var svc = Make(g);
        svc.ChangeLayout(g, SplitKind.Rows2);
        Assert.Equal(2, g.HiddenPanes.Count);
        return (svc, g, p0, p1);
    }

    /// <summary>戻したあとの、見えるペインと非表示のペインを、Id で引いたペインごとのタブの Id の並びにする。</summary>
    private static Dictionary<Guid, Guid[]> ByPaneId(GroupModel g) =>
        g.AllPanes().ToDictionary(x => x.Id, x => x.Tabs.Select(t => t.Id).ToArray());

    private static void AssertSameByPaneId(Dictionary<Guid, Guid[]> expected, Dictionary<Guid, Guid[]> actual)
    {
        Assert.Equal(expected.Keys.OrderBy(k => k), actual.Keys.OrderBy(k => k));
        foreach (var (id, tabs) in expected)
        {
            Assert.Equal(tabs, actual[id]);
        }
    }

    [Fact]
    public void SwapPanes_KeepsTheGatherMemo_UndoGatherGivesTheSameResultAsWithoutSwap()
    {
        var (svc1, g1, _, _) = GatherWorld();
        var (svc2, g2, _, _) = GatherWorld();
        Assert.Equal(4, svc1.GatherHiddenTabs(g1));
        Assert.Equal(4, svc2.GatherHiddenTabs(g2));

        svc2.SwapPanes(g2, 0, 1);

        Assert.True(svc2.CanUndoGather(g2));
        var n1 = svc1.UndoGather(g1);
        var n2 = svc2.UndoGather(g2);
        Assert.Equal(n1, n2);
        Assert.Equal(4, n2);
        AssertSameByPaneId(ByPaneId(g1), ByPaneId(g2));
        Assert.Equal(g1.HiddenPanes.Select(x => x.Id), g2.HiddenPanes.Select(x => x.Id));
    }

    [Fact]
    public void SwapPanes_AfterMovingAGatheredTab_UndoGatherGivesTheSameResultAsWithoutSwap()
    {
        var (svc1, g1, _, q1) = GatherWorld();
        var (svc2, g2, _, q2) = GatherWorld();
        Assert.Equal(4, svc1.GatherHiddenTabs(g1));
        Assert.Equal(4, svc2.GatherHiddenTabs(g2));
        svc1.MoveTab(g1.Panes[0].Tabs.Single(t => t.Id == Gid(21)), q1, q1.Tabs.Count);
        svc2.MoveTab(g2.Panes[0].Tabs.Single(t => t.Id == Gid(21)), q2, q2.Tabs.Count);

        svc2.SwapPanes(g2, 0, 1);

        var n1 = svc1.UndoGather(g1);
        var n2 = svc2.UndoGather(g2);
        Assert.Equal(n1, n2);
        Assert.Equal(4, n2);
        AssertSameByPaneId(ByPaneId(g1), ByPaneId(g2));
    }
}
