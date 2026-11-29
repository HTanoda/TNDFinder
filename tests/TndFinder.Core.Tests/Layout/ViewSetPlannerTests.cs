using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class ViewSetPlannerTests
{
    /// <summary>同一性で比べる見張りの要素・キー (名前は失敗のメッセージ用)。</summary>
    private sealed class S(string name)
    {
        public override string ToString() => name;
    }

    private static readonly S A = new("A"), B = new("B"), C = new("C"), D = new("D"), E = new("E");
    private static readonly S a1 = new("a1"), a2 = new("a2"), a3 = new("a3"), a4 = new("a4");
    private static readonly S b1 = new("b1"), b2 = new("b2"), b3 = new("b3"), b4 = new("b4");
    private static readonly S c1 = new("c1"), c2 = new("c2"), c3 = new("c3"), c4 = new("c4");
    private static readonly S d1 = new("d1"), d2 = new("d2"), e1 = new("e1"), e2 = new("e2");

    private static ViewSet Set(object key, params (object Item, int Handle)[] slots) =>
        new(key, slots.Select(s => new ViewSlot(s.Item, s.Handle)).ToArray());

    private static object[] Items(params object[] items) => items;

    /// <summary>組の列を 1 行の文字列にする (例 "A[a1:1 a2:-] B[b1:3]"。- は作る位置)。</summary>
    private static string Describe(IReadOnlyList<ViewSet> sets) =>
        string.Join(" ", sets.Select(s => $"{s.Key}[{string.Join(" ", s.Slots.Select(x => $"{x.Item}:{(x.Handle?.ToString() ?? "-")}"))}]"));

    private static string Describe(IEnumerable<ViewCreation> creations) => string.Join(" ", creations.Select(c => $"{c.Slot}={c.Item}"));

    private static string Describe(IEnumerable<ViewRebinding> rebindings) => string.Join(" ", rebindings.Select(r => $"{r.Handle}>{r.Item}"));

    private static string Describe(IEnumerable<int> releases) => string.Join(" ", releases.OrderBy(h => h));

    /// <summary>組と生きている要素 (省略時は、組の要素と切り替え先の要素の全部) から計画する。</summary>
    private static ViewSetPlan Plan(ViewSet[] sets, object key, object[] items, int limit, object[]? live = null) =>
        ViewSetPlanner.Plan(sets, key, items, live ?? sets.SelectMany(s => s.Slots.Select(x => x.Item)).Concat(items).ToArray(), limit,
            ReferenceEqualityComparer.Instance);

    private static void AssertPlan(ViewSetPlan plan, string sets, object? hidden, string creations, string rebindings, string releases)
    {
        Assert.Equal(sets, Describe(plan.Sets));
        Assert.Same(plan.Sets[0].Key, plan.ShownKey);
        Assert.Same(hidden, plan.HiddenKey);
        Assert.Equal(creations, Describe(plan.Creations));
        Assert.Equal(rebindings, Describe(plan.Rebindings));
        Assert.Equal(releases, Describe(plan.Releases));
    }

    // ---- 新しい組・残っている組 ----

    [Fact]
    public void Plan_NoSets_CreatesEveryView()
    {
        var plan = Plan(Array.Empty<ViewSet>(), A, Items(a1, a2), limit: 3);

        AssertPlan(plan, "A[a1:- a2:-]", hidden: null, creations: "0=a1 1=a2", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_TargetIsKept_ShowsItAsIs_AndHidesThePreviousSet()
    {
        var sets = new[] { Set(B, (b1, 1), (b2, 2)), Set(A, (a1, 3), (a2, 4)) };

        var plan = Plan(sets, A, Items(a1, a2), limit: 3);

        AssertPlan(plan, "A[a1:3 a2:4] B[b1:1 b2:2]", hidden: B, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_TargetIsAlreadyShown_NothingChanges()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)), Set(B, (b1, 3)) };

        var plan = Plan(sets, A, Items(a1, a2), limit: 3);

        AssertPlan(plan, "A[a1:1 a2:2] B[b1:3]", hidden: null, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_BelowLimit_CreatesANewSet_AndHidesThePreviousSet()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, B, Items(b1, b2, b3), limit: 3);

        AssertPlan(plan, "B[b1:- b2:- b3:-] A[a1:1 a2:2]", hidden: A, creations: "0=b1 1=b2 2=b3", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_AtLimit_ReusesTheLeastRecentlyShownSet_ThreeTimesInARow()
    {
        // 見せた順 C, B, A (C が見えている)。A, B, C は生きたまま (隠れているだけ)。
        var sets = new[] { Set(C, (c1, 5), (c2, 6)), Set(B, (b1, 3), (b2, 4)), Set(A, (a1, 1), (a2, 2)) };
        var live = Items(a1, a2, b1, b2, c1, c2, d1, d2, e1, e2);

        // D へ: いちばん古い A の組をつなぎ替える
        var p1 = ViewSetPlanner.Plan(sets, D, Items(d1, d2), live, 3, ReferenceEqualityComparer.Instance);
        AssertPlan(p1, "D[d1:1 d2:2] C[c1:5 c2:6] B[b1:3 b2:4]", hidden: C, creations: "", rebindings: "1>d1 2>d2", releases: "");

        // E へ: 次に古いのは B
        var p2 = ViewSetPlanner.Plan(p1.Sets, E, Items(e1, e2), live, 3, ReferenceEqualityComparer.Instance);
        AssertPlan(p2, "E[e1:3 e2:4] D[d1:1 d2:2] C[c1:5 c2:6]", hidden: D, creations: "", rebindings: "3>e1 4>e2", releases: "");

        // A へ戻る: A の組はもう無い。いちばん古いのは C
        var p3 = ViewSetPlanner.Plan(p2.Sets, A, Items(a1, a2), live, 3, ReferenceEqualityComparer.Instance);
        AssertPlan(p3, "A[a1:5 a2:6] E[e1:3 e2:4] D[d1:1 d2:2]", hidden: E, creations: "", rebindings: "5>a1 6>a2", releases: "");

        // 残っている D へ: 見せるだけで、見せた順だけが変わる
        var p4 = ViewSetPlanner.Plan(p3.Sets, D, Items(d1, d2), live, 3, ReferenceEqualityComparer.Instance);
        AssertPlan(p4, "D[d1:1 d2:2] A[a1:5 a2:6] E[e1:3 e2:4]", hidden: A, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_AtLimit_ReusesTheHiddenOldestSet_AndHidesTheVisibleOne()
    {
        // 上限 2、見せた順 A, B (A が見えていて B が古い) から C へ: 隠れている B をつなぎ替えて見せ、A を隠す
        // (つなぎ替えた組が見えていた組のとき = 上限 1 は、何も隠さない: Plan_Limit1_SwitchesAToBToCToA_MatchSyncItems)
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2)) };

        var plan = Plan(sets, C, Items(c1), limit: 2);

        AssertPlan(plan, "C[c1:2] A[a1:1]", hidden: A, creations: "", rebindings: "2>c1", releases: "");
    }

    // ---- ペインの数が違う組へのつなぎ替え ----

    [Fact]
    public void Plan_Reuse_FourViewsToTwoItems_RebindsTwo_ReleasesTwo()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2), (a3, 3), (a4, 4)) };

        var plan = Plan(sets, B, Items(b1, b2), limit: 1);

        AssertPlan(plan, "B[b1:1 b2:2]", hidden: null, creations: "", rebindings: "1>b1 2>b2", releases: "3 4");
    }

    [Fact]
    public void Plan_Reuse_TwoViewsToFourItems_RebindsTwo_CreatesTwo()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, B, Items(b1, b2, b3, b4), limit: 1);

        AssertPlan(plan, "B[b1:1 b2:2 b3:- b4:-]", hidden: null, creations: "2=b3 3=b4", rebindings: "1>b1 2>b2", releases: "");
    }

    // ---- 消えたペイン ----

    [Fact]
    public void Plan_DeadHiddenSet_IsReleased_ThenANewSetIsCreated()
    {
        // 隠れている B の親タブが消えた (b1, b2 は生きていない)。設計書 3.2: 消えたペインの表示は外す (つなぎ替えに使わない)
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2), (b2, 3)) };

        var plan = Plan(sets, C, Items(c1, c2), limit: 2, live: Items(a1, c1, c2));

        AssertPlan(plan, "C[c1:- c2:-] A[a1:1]", hidden: A, creations: "0=c1 1=c2", rebindings: "", releases: "2 3");
    }

    [Fact]
    public void Plan_DeadItemInAHiddenSet_ReleasesOnlyThatView()
    {
        // 切り替えは無い (今の A のまま)。隠れている B のペイン b2 が閉じられた
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2), (b2, 3)) };

        var plan = Plan(sets, A, Items(a1), limit: 3, live: Items(a1, b1));

        AssertPlan(plan, "A[a1:1] B[b1:2]", hidden: null, creations: "", rebindings: "", releases: "3");
    }

    [Fact]
    public void Plan_DeadHiddenSet_WithoutASwitch_IsReleased()
    {
        // 隠れている親タブ B を消した (切り替えは無い)
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2), (b2, 3)), Set(C, (c1, 4)) };

        var plan = Plan(sets, A, Items(a1), limit: 3, live: Items(a1, c1));

        AssertPlan(plan, "A[a1:1] C[c1:4]", hidden: null, creations: "", rebindings: "", releases: "2 3");
    }

    [Fact]
    public void Plan_WorkspaceReplaced_ReleasesEveryView_AndCreatesTheTarget()
    {
        // 作業場の置き換え: 全部のキーと要素が新しいインスタンス。設計書 3.2: 全部外し、今の親タブの分を作り直す
        var sets = new[] { Set(A, (a1, 1), (a2, 2)), Set(B, (b1, 3)), Set(C, (c1, 4)) };

        var plan = Plan(sets, D, Items(d1, d2), limit: 3, live: Items(d1, d2, e1));

        AssertPlan(plan, "D[d1:- d2:-]", hidden: null, creations: "0=d1 1=d2", rebindings: "", releases: "1 2 3 4");
    }

    [Fact]
    public void Plan_WorkspaceReplaced_WithLimit1_ReleasesAndCreates()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, D, Items(d1, d2), limit: 1, live: Items(d1, d2));

        AssertPlan(plan, "D[d1:- d2:-]", hidden: null, creations: "0=d1 1=d2", rebindings: "", releases: "1 2");
    }

    [Fact]
    public void Plan_TargetKeyKept_ButAllItsItemsDead_ReleasesThemAndCreates()
    {
        // キーは同じで、組の要素がどれも生きていない (#43 のような、反映のたびに新しいインスタンスになる場合)
        var sets = new[] { Set(B, (b1, 1)), Set(A, (a1, 2), (a2, 3)) };

        var plan = Plan(sets, A, Items(a3, a4), limit: 3, live: Items(b1, a3, a4));

        AssertPlan(plan, "A[a3:- a4:-] B[b1:1]", hidden: B, creations: "0=a3 1=a4", rebindings: "", releases: "2 3");
    }

    // ---- 同じ組で要素が入れ替わる ----

    [Fact]
    public void Plan_SameSet_OneItemReplacedByANewPane_ReleasesTheDeadView_AndCreates()
    {
        // ペイン a2 を閉じて新しいペイン a3 を開いた (a2 は生きていない)
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, A, Items(a1, a3), limit: 3, live: Items(a1, a3));

        AssertPlan(plan, "A[a1:1 a3:-]", hidden: null, creations: "1=a3", rebindings: "", releases: "2");
    }

    [Fact]
    public void Plan_SameSet_OneItemReplacedByALivePane_Rebinds()
    {
        // a2 は生きたまま (別の親タブにある) で、A の 2 番目が a3 になった: a2 の表示を a3 へつなぎ替える
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, A, Items(a1, a3), limit: 3, live: Items(a1, a2, a3));

        AssertPlan(plan, "A[a1:1 a3:2]", hidden: null, creations: "", rebindings: "2>a3", releases: "");
    }

    [Fact]
    public void Plan_SameSet_Reordered_KeepsEachViewWithItsItem()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2), (a3, 3)) };

        var plan = Plan(sets, A, Items(a3, a1, a2), limit: 3);

        AssertPlan(plan, "A[a3:3 a1:1 a2:2]", hidden: null, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_SameItemTwiceInTheTarget_GetsTwoViews()
    {
        var sets = new[] { Set(A, (a1, 1)) };

        var plan = Plan(sets, A, Items(a1, a1), limit: 3);

        AssertPlan(plan, "A[a1:1 a1:-]", hidden: null, creations: "1=a1", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_ItemShownByTheTarget_IsReleasedFromAHiddenSet()
    {
        // 1 つの要素を表示するのは 1 つの組だけ (隠れた組に同じ ViewModel の購読を残さない)
        var sets = new[] { Set(A, (a1, 1), (b2, 2)), Set(B, (b1, 3)) };

        var plan = Plan(sets, B, Items(b1, b2), limit: 3);

        AssertPlan(plan, "B[b1:3 b2:-] A[a1:1]", hidden: A, creations: "1=b2", rebindings: "", releases: "2");
    }

    // ---- 切り替え先が空 ----

    [Fact]
    public void Plan_EmptyTarget_WithLimit1_ReleasesEveryView()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, B, Items(), limit: 1);

        AssertPlan(plan, "B[]", hidden: null, creations: "", rebindings: "", releases: "1 2");
    }

    [Fact]
    public void Plan_EmptyTarget_BelowLimit_HidesThePreviousSet()
    {
        var sets = new[] { Set(A, (a1, 1)) };

        var plan = Plan(sets, B, Items(), limit: 3);

        AssertPlan(plan, "B[] A[a1:1]", hidden: A, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_EmptyHiddenSet_IsDropped()
    {
        // 要素 0 の隠れた組は表示を持たないので残さない (上限の数に数えない)
        var sets = new[] { Set(A, (a1, 1)), Set(B) };

        var plan = Plan(sets, C, Items(c1), limit: 2);

        AssertPlan(plan, "C[c1:-] A[a1:1]", hidden: A, creations: "0=c1", rebindings: "", releases: "");
    }

    // ---- 上限 1 = 今の SplitGrid.SyncItems ----

    /// <summary>
    /// SplitGrid.SyncItems (App、0.2.0) を写したもの: 位置ごとに 1 つの表示。余った表示を末尾から外し、位置 i の中身が違えば差し替え、足りない分を作る。
    /// </summary>
    private static (List<int> Releases, List<ViewRebinding> Rebindings, List<ViewCreation> Creations) SyncItemsModel(
        List<(object Item, int Handle)> presenters, IReadOnlyList<object> items, ref int nextHandle)
    {
        var releases = new List<int>();
        var rebindings = new List<ViewRebinding>();
        var creations = new List<ViewCreation>();
        while (presenters.Count > items.Count)
        {
            releases.Add(presenters[^1].Handle);
            presenters.RemoveAt(presenters.Count - 1);
        }
        for (var i = 0; i < items.Count; i++)
        {
            if (i < presenters.Count)
            {
                if (!ReferenceEquals(presenters[i].Item, items[i]))
                {
                    rebindings.Add(new ViewRebinding(presenters[i].Handle, items[i]));
                    presenters[i] = (items[i], presenters[i].Handle);
                }
                continue;
            }
            creations.Add(new ViewCreation(i, items[i]));
            presenters.Add((items[i], nextHandle++));
        }
        return (releases, rebindings, creations);
    }

    [Fact]
    public void Plan_Limit1_SwitchesAToBToCToA_MatchSyncItems()
    {
        // 親タブ A (3 ペイン) → B (2) → C (4) → A。どれも生きたまま
        var groups = new (object Key, object[] Items)[] { (A, Items(a1, a2, a3)), (B, Items(b1, b2)), (C, Items(c1, c2, c3, c4)), (A, Items(a1, a2, a3)) };
        var live = Items(a1, a2, a3, b1, b2, c1, c2, c3, c4);
        IReadOnlyList<ViewSet> sets = Array.Empty<ViewSet>();
        var presenters = new List<(object Item, int Handle)>();
        var plannerHandle = 1;
        var modelHandle = 1;
        var steps = 0;

        foreach (var (key, items) in groups)
        {
            var plan = ViewSetPlanner.Plan(sets, key, items, live, 1, ReferenceEqualityComparer.Instance);
            var expected = SyncItemsModel(presenters, items, ref modelHandle);

            Assert.Null(plan.HiddenKey);
            Assert.Same(key, plan.ShownKey);
            Assert.Equal(Describe(expected.Releases), Describe(plan.Releases));
            Assert.Equal(Describe(expected.Rebindings), Describe(plan.Rebindings));
            Assert.Equal(Describe(expected.Creations), Describe(plan.Creations));

            sets = plan.FillCreated(_ => plannerHandle++);
            Assert.Single(sets);
            Assert.Equal(
                string.Join(" ", presenters.Select(p => $"{p.Item}:{p.Handle}")),
                string.Join(" ", sets[0].Slots.Select(s => $"{s.Item}:{s.Handle}")));
            steps++;
        }

        Assert.Equal(4, steps);
        // A (1,2,3 を作る) → B (1,2 をつなぎ替え、3 を外す) → C (1,2 をつなぎ替え、4,5 を作る) → A (1,2,4 をつなぎ替え、5 を外す)
        Assert.Equal("A[a1:1 a2:2 a3:4]", Describe(sets));
    }

    [Fact]
    public void Plan_Limit1_FirstCall_Creates()
    {
        var plan = Plan(Array.Empty<ViewSet>(), A, Items(a1, a2), limit: 1);

        AssertPlan(plan, "A[a1:- a2:-]", hidden: null, creations: "0=a1 1=a2", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_Limit1_SameGroup_PaneAdded_CreatesOnlyTheNewSlot()
    {
        // 同じ親タブで分割を増やした (切り替えなし)
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };

        var plan = Plan(sets, A, Items(a1, a2, a3), limit: 1);

        AssertPlan(plan, "A[a1:1 a2:2 a3:-]", hidden: null, creations: "2=a3", rebindings: "", releases: "");
    }

    // ---- 入力が上限を超えている・不正な入力 ----

    [Fact]
    public void Plan_MoreSetsThanTheLimit_ReleasesTheLeastRecentlyShown()
    {
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2)), Set(C, (c1, 3)) };

        var plan = Plan(sets, A, Items(a1), limit: 2);

        AssertPlan(plan, "A[a1:1] B[b1:2]", hidden: null, creations: "", rebindings: "", releases: "3");
    }

    [Fact]
    public void Plan_LimitBelow1_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Plan(Array.Empty<ViewSet>(), A, Items(a1), limit: 0));
    }

    [Fact]
    public void Plan_DuplicateKeys_Throws()
    {
        var sets = new[] { Set(A, (a1, 1)), Set(A, (a2, 2)) };

        // 最終レビュー B の FB3: 前提の外は InvalidOperationException (MainViewModel.Guard の「古い対象への操作」(ArgumentException) に飲まれない)
        Assert.Throws<InvalidOperationException>(() => Plan(sets, A, Items(a1), limit: 3));
    }

    [Fact]
    public void Plan_DuplicateHandles_Throws()
    {
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 1)) };

        Assert.Throws<InvalidOperationException>(() => Plan(sets, A, Items(a1), limit: 3));
    }

    /// <summary>
    /// Task 5 F11: 同じ要素 (ペイン) が 2 つの組に入っている入力は、ふつうの流れでは作られない (計画は切り替え先でない組からその要素の表示を外す。
    /// 規則 5)。直さずに使うと、切り替え先でない 2 つの隠れた組が同じペインを表示し続ける。前提として弾く (SplitGrid は例外で組を作り直す。F10)。
    /// </summary>
    [Fact]
    public void Plan_SameItemInTwoSets_Throws()
    {
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2), (c1, 3)), Set(C, (c1, 4)) };

        Assert.Throws<InvalidOperationException>(() => Plan(sets, A, Items(a1), limit: 3));
        Assert.Throws<InvalidOperationException>(() => ViewSetPlanner.Prune(sets, Items(a1, b1, c1)));
    }

    [Fact]
    public void Plan_SameItemTwiceInOneSet_IsAllowed()
    {
        // 同じ要素が切り替え先に 2 回 (それぞれに表示を持たせる。SyncItems と同じ) は前提の外ではない
        var sets = new[] { Set(A, (a1, 1), (a1, 2)) };

        var plan = Plan(sets, A, Items(a1, a1), limit: 3);

        AssertPlan(plan, "A[a1:1 a1:2]", hidden: null, creations: "", rebindings: "", releases: "");
    }

    [Fact]
    public void Plan_InputSlotWithoutHandle_Throws()
    {
        var sets = new[] { new ViewSet(A, new[] { new ViewSlot(a1, null) }) };

        Assert.Throws<InvalidOperationException>(() => Plan(sets, A, Items(a1), limit: 3));
    }

    // ---- 作った番号を入れる ----

    [Fact]
    public void FillCreated_PutsTheNewHandlesInTheTargetSet_InCreationOrder()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };
        var plan = Plan(sets, A, Items(a3, a1, a4), limit: 3, live: Items(a1, a3, a4));
        var asked = new List<ViewCreation>();
        var next = 10;

        var filled = plan.FillCreated(c =>
        {
            asked.Add(c);
            return next++;
        });

        Assert.Equal("0=a3 2=a4", Describe(asked));
        Assert.Equal("A[a3:10 a1:1 a4:11]", Describe(filled));
    }

    // ---- 切り替え先が無いとき (Prune) ----

    [Fact]
    public void Prune_EverythingLive_KeepsTheSetsAsTheyAre()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2)), Set(B, (b1, 3)) };

        var pruned = ViewSetPlanner.Prune(sets, Items(a1, a2, b1), ReferenceEqualityComparer.Instance);

        Assert.Equal("A[a1:1 a2:2] B[b1:3]", Describe(pruned.Sets));
        Assert.Empty(pruned.Releases);
    }

    [Fact]
    public void Prune_DeadItems_ReleasesTheirViews_InEverySet_AndKeepsTheOrder()
    {
        var sets = new[] { Set(A, (a1, 1), (a2, 2), (a3, 3)), Set(B, (b1, 4), (b2, 5)) };

        var pruned = ViewSetPlanner.Prune(sets, Items(a1, a3, b2), ReferenceEqualityComparer.Instance);

        Assert.Equal("A[a1:1 a3:3] B[b2:5]", Describe(pruned.Sets));
        Assert.Equal("2 4", Describe(pruned.Releases));
    }

    [Fact]
    public void Prune_ASetWithNoLiveItem_IsDropped()
    {
        var sets = new[] { Set(A, (a1, 1)), Set(B, (b1, 2), (b2, 3)), Set(C, (c1, 4)) };

        var pruned = ViewSetPlanner.Prune(sets, Items(a1, c1), ReferenceEqualityComparer.Instance);

        Assert.Equal("A[a1:1] C[c1:4]", Describe(pruned.Sets));
        Assert.Equal("2 3", Describe(pruned.Releases));
    }

    [Fact]
    public void Prune_NothingLive_ReleasesEveryView_AndLeavesNoSet()
    {
        // 作業場の置き換え: 全部が新しいインスタンスになった
        var sets = new[] { Set(A, (a1, 1), (a2, 2)), Set(B, (b1, 3)) };

        var pruned = ViewSetPlanner.Prune(sets, Items(c1, c2), ReferenceEqualityComparer.Instance);

        Assert.Empty(pruned.Sets);
        Assert.Equal("1 2 3", Describe(pruned.Releases));
    }

    [Fact]
    public void Prune_ThenPlan_TheTargetIsCreatedFresh()
    {
        // 切り替え先が無い間に全部外れたら、次の切り替え先は新しく作る (古い表示をつなぎ替えに使わない)
        var sets = new[] { Set(A, (a1, 1), (a2, 2)) };
        var pruned = ViewSetPlanner.Prune(sets, Items(b1, b2), ReferenceEqualityComparer.Instance);

        var plan = ViewSetPlanner.Plan(pruned.Sets, B, Items(b1, b2), Items(b1, b2), limit: 1, ReferenceEqualityComparer.Instance);

        AssertPlan(plan, "B[b1:- b2:-]", hidden: null, creations: "0=b1 1=b2", rebindings: "", releases: "");
    }

    [Fact]
    public void Prune_RejectsSetsWithoutHandles()
    {
        var sets = new[] { new ViewSet(A, new[] { new ViewSlot(a1, null) }) };

        Assert.Throws<InvalidOperationException>(() => ViewSetPlanner.Prune(sets, Items(a1)));
    }
}
