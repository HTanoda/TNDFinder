using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class FlatTreeTests
{
    /// <summary>テスト用の節 (名前は架空)。親を渡すと親の子の末尾に入る。</summary>
    private sealed class N : IFlatTreeNode<N>
    {
        public N(string name, N? parent = null, bool expanded = false)
        {
            Name = name;
            Parent = parent;
            Depth = parent is null ? 0 : parent.Depth + 1;
            IsExpanded = expanded;
            parent?.Kids.Add(this);
        }

        public string Name { get; }

        public N? Parent { get; }

        public List<N> Kids { get; } = new();

        public IReadOnlyList<N> Children => Kids;

        public bool IsExpanded { get; set; }

        public int Depth { get; }

        public override string ToString() => Name;
    }

    private static string Names(IEnumerable<N> rows) => string.Join(",", rows.Select(r => r.Name));

    /// <summary>
    /// a (開) ─ a1, a2 (開) ─ a21
    /// b (閉) ─ b1 (開) ─ b11
    /// c (閉、子なし)
    /// </summary>
    private static (List<N> Roots, Dictionary<string, N> Map) Sample()
    {
        var a = new N("a", expanded: true);
        var a1 = new N("a1", a);
        var a2 = new N("a2", a, expanded: true);
        var a21 = new N("a21", a2);
        var b = new N("b");
        var b1 = new N("b1", b, expanded: true);
        var b11 = new N("b11", b1);
        var c = new N("c");
        var map = new[] { a, a1, a2, a21, b, b1, b11, c }.ToDictionary(n => n.Name);
        return (new List<N> { a, b, c }, map);
    }

    [Fact]
    public void Build_EmptyRootsGivesNoRows()
    {
        Assert.Empty(FlatTree.Build(new List<N>()));
    }

    [Fact]
    public void Build_DescendsOnlyIntoOpenNodes_AndNotUnderAClosedOne()
    {
        var (roots, _) = Sample();
        var rows = FlatTree.Build(roots);
        // b は閉じているので、その下で開いている b1 (と b11) は数えない
        Assert.Equal("a,a1,a2,a21,b,c", Names(rows));
        Assert.Equal(new[] { 0, 1, 1, 2, 0, 0 }, rows.Select(r => r.Depth));
    }

    [Fact]
    public void Expanded_InsertsTheOpenDescendantsRightAfterTheNode()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        m["b"].IsExpanded = true;
        var s = FlatTree.Expanded(rows, 4);
        Assert.Equal(5, s.Index);
        Assert.Equal(0, s.RemoveCount);
        // 開いた節の中で開いていた節 (b1) の子も入る
        Assert.Equal("b1,b11", Names(s.Insert));
        Assert.Equal(Names(FlatTree.Build(roots)), Names(FlatTree.Apply(rows, s)));
    }

    [Fact]
    public void Collapsed_RemovesAllVisibleDescendants()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        m["a"].IsExpanded = false;
        var s = FlatTree.Collapsed(rows, 0);
        Assert.Equal((1, 3, 0), (s.Index, s.RemoveCount, s.Insert.Count));
        Assert.Equal("a,b,c", Names(FlatTree.Apply(rows, s)));
    }

    [Fact]
    public void Collapsed_TheLastRow()
    {
        var c = new N("c", expanded: true);
        new N("c1", c);
        new N("c2", c);
        var roots = new List<N> { new N("a"), c };
        var rows = FlatTree.Build(roots);
        Assert.Equal("a,c,c1,c2", Names(rows));
        c.IsExpanded = false;
        var s = FlatTree.Collapsed(rows, 1);
        Assert.Equal((2, 2), (s.Index, s.RemoveCount));
        Assert.Equal("a,c", Names(FlatTree.Apply(rows, s)));
        c.IsExpanded = true;
        var back = FlatTree.Expanded(FlatTree.Apply(rows, s), 1);
        Assert.Equal((2, 0, "c1,c2"), (back.Index, back.RemoveCount, Names(back.Insert)));
    }

    [Fact]
    public void Inserted_InTheMiddle_GoesAfterThePreviousSiblingsSubtree()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        // a の子の 2 番目 (a2 の後ろ) に、開いた子を持つ節を入れる: a2 の子孫 (a21) を飛ばした位置。
        // 入れる行は子とその見えている子孫。親と深さを正しく作る (a の子 = 深さ 1、その子 = 深さ 2)
        var ax = new N("ax", m["a"], expanded: true);
        m["a"].Kids.Remove(ax);
        var ax1 = new N("ax1", ax);
        m["a"].Kids.Insert(2, ax);
        Assert.Equal((1, 2), (ax.Depth, ax1.Depth));
        var s = FlatTree.Inserted(rows, 0, 2, ax);
        Assert.Equal((4, 0, "ax,ax1"), (s.Index, s.RemoveCount, Names(s.Insert)));
        var inserted = FlatTree.Apply(rows, s);
        Assert.Equal("a,a1,a2,a21,ax,ax1,b,c", Names(inserted));
        Assert.Equal(-1, FlatTree.FirstMismatch(inserted, roots));
        // 入れた節を閉じる・抜く
        Assert.Equal(4, FlatTree.ParentIndex(inserted, 5));
        Assert.Equal(0, FlatTree.ParentIndex(inserted, 4));
        ax.IsExpanded = false;
        var closed = FlatTree.Apply(inserted, FlatTree.Collapsed(inserted, 4));
        Assert.Equal("a,a1,a2,a21,ax,b,c", Names(closed));
        m["a"].Kids.Remove(ax);
        var removed = FlatTree.Apply(closed, FlatTree.Removed(closed, 0, 2));
        Assert.Equal("a,a1,a2,a21,b,c", Names(removed));
        Assert.Equal(-1, FlatTree.FirstMismatch(removed, roots));

        // 1 番目 (a1 と a2 の間) なら a1 の次
        var (roots2, m2) = Sample();
        var rows2 = FlatTree.Build(roots2);
        var ay = new N("ay", m2["a"]);
        m2["a"].Kids.Remove(ay);
        m2["a"].Kids.Insert(1, ay);
        var s2 = FlatTree.Inserted(rows2, 0, 1, ay);
        Assert.Equal((2, 0, "ay"), (s2.Index, s2.RemoveCount, Names(s2.Insert)));
        Assert.Equal(Names(FlatTree.Build(roots2)), Names(FlatTree.Apply(rows2, s2)));
    }

    [Fact]
    public void Removed_TakesTheChildAndItsOpenDescendants()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        m["a"].Kids.RemoveAt(1);
        var s = FlatTree.Removed(rows, 0, 1);
        Assert.Equal((2, 2, 0), (s.Index, s.RemoveCount, s.Insert.Count));
        Assert.Equal(Names(FlatTree.Build(roots)), Names(FlatTree.Apply(rows, s)));
    }

    [Fact]
    public void RootLevel_InsertAndRemove()
    {
        var (roots, _) = Sample();
        var rows = FlatTree.Build(roots);
        // 根の列の 1 番目 (a の子孫の後ろ) にドライブのような根を入れる
        var d = new N("d");
        roots.Insert(1, d);
        var s = FlatTree.Inserted(rows, -1, 1, d);
        Assert.Equal((4, 0, "d"), (s.Index, s.RemoveCount, Names(s.Insert)));
        var after = FlatTree.Apply(rows, s);
        Assert.Equal(Names(FlatTree.Build(roots)), Names(after));

        // 開いた根 (a) を抜く
        roots.RemoveAt(0);
        var r = FlatTree.Removed(after, -1, 0);
        Assert.Equal((0, 4), (r.Index, r.RemoveCount));
        Assert.Equal("d,b,c", Names(FlatTree.Apply(after, r)));
    }

    [Fact]
    public void ChildrenReplaced_RemovesTheOldRowsAndInsertsTheNewWhenOpen()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        var a = m["a"];
        a.Kids.Clear();
        new N("n1", a);
        new N("n2", a);
        var s = FlatTree.ChildrenReplaced(rows, 0);
        Assert.Equal((1, 3, "n1,n2"), (s.Index, s.RemoveCount, Names(s.Insert)));
        Assert.Equal("a,n1,n2,b,c", Names(FlatTree.Apply(rows, s)));

        // 閉じている節の子が入れ替わっても、列は変わらない
        var closed = FlatTree.ChildrenReplaced(rows, 4);
        Assert.Equal((5, 0, 0), (closed.Index, closed.RemoveCount, closed.Insert.Count));
    }

    [Fact]
    public void TwoThousandRows_OpenAndClose()
    {
        var top = new N("top");
        var big = new N("big", top);
        top.IsExpanded = true;
        for (var i = 0; i < 2000; i++)
        {
            new N("f" + i, big);
        }
        var after = new N("after", top);
        var roots = new List<N> { top, new N("z") };
        var rows = FlatTree.Build(roots);
        Assert.Equal("top,big,after,z", Names(rows));

        big.IsExpanded = true;
        var open = FlatTree.Expanded(rows, 1);
        Assert.Equal((2, 0, 2000), (open.Index, open.RemoveCount, open.Insert.Count));
        var opened = FlatTree.Apply(rows, open);
        Assert.Equal(2004, opened.Count);
        Assert.Same(after, opened[2002]);
        Assert.Equal("f1999", opened[2001].Name);
        Assert.Equal(-1, FlatTree.FirstMismatch(opened, roots));
        Assert.Equal(2002, FlatTree.SubtreeEnd(opened, 1));
        Assert.Equal(1, FlatTree.ParentIndex(opened, 1500));

        big.IsExpanded = false;
        var close = FlatTree.Collapsed(opened, 1);
        Assert.Equal((2, 2000), (close.Index, close.RemoveCount));
        var closed = FlatTree.Apply(opened, close);
        Assert.Equal("top,big,after,z", Names(closed));
        Assert.Equal(-1, FlatTree.FirstMismatch(closed, roots));
    }

    [Fact]
    public void Relatives_ParentFirstChildAndSubtreeEnd()
    {
        var (roots, m) = Sample();
        m["b"].IsExpanded = true;
        var rows = FlatTree.Build(roots);
        Assert.Equal("a,a1,a2,a21,b,b1,b11,c", Names(rows));
        Assert.Equal(-1, FlatTree.ParentIndex(rows, 0));
        Assert.Equal(0, FlatTree.ParentIndex(rows, 1));
        Assert.Equal(0, FlatTree.ParentIndex(rows, 2));
        Assert.Equal(2, FlatTree.ParentIndex(rows, 3));
        Assert.Equal(5, FlatTree.ParentIndex(rows, 6));
        Assert.Equal(-1, FlatTree.ParentIndex(rows, 7));

        Assert.Equal(1, FlatTree.FirstChildIndex(rows, 0));
        Assert.Equal(-1, FlatTree.FirstChildIndex(rows, 1));
        Assert.Equal(3, FlatTree.FirstChildIndex(rows, 2));
        Assert.Equal(-1, FlatTree.FirstChildIndex(rows, 7));

        Assert.Equal(4, FlatTree.SubtreeEnd(rows, 0));
        Assert.Equal(2, FlatTree.SubtreeEnd(rows, 1));
        Assert.Equal(4, FlatTree.SubtreeEnd(rows, 2));
        Assert.Equal(7, FlatTree.SubtreeEnd(rows, 4));
        Assert.Equal(8, FlatTree.SubtreeEnd(rows, 7));

        Assert.Equal(4, FlatTree.ChildRowIndex(rows, -1, 1));
        Assert.Equal(7, FlatTree.ChildRowIndex(rows, -1, 2));
        Assert.Equal(2, FlatTree.ChildRowIndex(rows, 0, 1));
    }

    [Fact]
    public void AnchorIndex_TheRowItselfOrTheNearestAncestorLeft()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        Assert.Equal(3, FlatTree.AnchorIndex(rows, m["a21"]));
        m["a2"].IsExpanded = false;
        var closed = FlatTree.Build(roots);
        Assert.Equal(2, FlatTree.AnchorIndex(closed, m["a21"]));
        m["a"].IsExpanded = false;
        Assert.Equal(0, FlatTree.AnchorIndex(FlatTree.Build(roots), m["a21"]));
        var orphan = new N("orphan");
        Assert.Equal(-1, FlatTree.AnchorIndex(closed, orphan));
    }

    [Fact]
    public void AnchorFor_FindsTheSamePlaceAfterTheChildrenWereReplaced()
    {
        var (roots, m) = Sample();
        var a = m["a"];
        var oldA2 = m["a2"];
        // 子の入れ替え (読み直し): 同じ名前 (= 同じ場所) の新しい節
        a.Kids.Clear();
        new N("a1", a);
        new N("a2", a);
        var rows = FlatTree.Build(roots);
        Assert.Equal((2, true), FlatTree.AnchorFor(rows, oldA2, n => n.Name));
        // 同じ名前でも深さが違えば別の場所
        var deep = new N("b", new N("x"));
        Assert.Equal(-1, FlatTree.AnchorFor(rows, deep, n => n.Name).Index);
        // 鍵が無ければ祖先
        Assert.Equal((0, false), FlatTree.AnchorFor(rows, m["a21"], _ => null));
        // 節そのものがあればそれ
        Assert.Equal((0, true), FlatTree.AnchorFor(rows, a, n => n.Name));
    }

    [Fact]
    public void FirstMismatch_FindsADriftedRow()
    {
        var (roots, m) = Sample();
        var rows = FlatTree.Build(roots);
        Assert.Equal(-1, FlatTree.FirstMismatch(rows, roots));
        m["b"].IsExpanded = true; // 列を直していない
        Assert.Equal(5, FlatTree.FirstMismatch(rows, roots));
        var shorter = rows.Take(4).ToList();
        m["b"].IsExpanded = false;
        Assert.Equal(4, FlatTree.FirstMismatch(shorter, roots));
    }

    [Fact]
    public void Apply_DoesNotChangeTheInput()
    {
        var (roots, _) = Sample();
        var rows = FlatTree.Build(roots);
        var s = new RowSplice<N>(1, 2, new[] { new N("x") });
        var next = FlatTree.Apply(rows, s);
        Assert.Equal("a,x,a21,b,c", Names(next));
        Assert.Equal("a,a1,a2,a21,b,c", Names(rows));
    }
}

public class FlatTreeScrollTests
{
    [Theory]
    // もう全部見えている: 動かさない (ちょうど上端・ちょうど下端も)
    [InlineData(5, 28, 280, 0, 0)]
    [InlineData(10, 28, 280, 280, 280)]
    [InlineData(19, 28, 280, 280, 280)]
    // 上にはみ出している: 上端に合わせる
    [InlineData(3, 28, 280, 100, 84)]
    // 下にはみ出している: 下端に合わせる
    [InlineData(20, 28, 280, 280, 308)]
    [InlineData(100, 28, 280, 0, 2548)]
    // 少しだけ下にはみ出している
    [InlineData(10, 28, 290, 0, 18)]
    public void VerticalOffsetFor_MovesTheLeast(int index, double rowHeight, double viewport, double offset, double expected)
    {
        Assert.Equal(expected, FlatTreeScroll.VerticalOffsetFor(index, rowHeight, viewport, offset), 6);
    }

    [Fact]
    public void MinimalOffset_ARowTallerThanTheViewportGoesToItsTop()
    {
        Assert.Equal(280, FlatTreeScroll.MinimalOffset(280, 300, 200, 0));
        Assert.Equal(280, FlatTreeScroll.MinimalOffset(280, 300, 200, 400));
        // 表示域が無い: 動かさない
        Assert.Equal(55, FlatTreeScroll.MinimalOffset(280, 28, 0, 55));
    }

    [Theory]
    // 表示域が 0・負・NaN: 動かさない
    [InlineData(280, 28, 0, 55, 55)]
    [InlineData(280, 28, -10, 55, 55)]
    [InlineData(280, 28, double.NaN, 55, 55)]
    public void MinimalOffset_NoViewportKeepsTheOffset(double start, double length, double viewport, double offset, double expected)
    {
        Assert.Equal(expected, FlatTreeScroll.MinimalOffset(start, length, viewport, offset));
    }

    [Fact]
    public void BadNumbers_DoNotThrowAndGiveSafeAnswers()
    {
        Assert.Equal((0, 0.0), FlatTreeScroll.TopRow(double.NaN, 28));
        Assert.Equal((0, 0.0), FlatTreeScroll.TopRow(-50, 28));
        Assert.Equal((0, 0.0), FlatTreeScroll.TopRow(100, 0));
        Assert.Equal((0, 0.0), FlatTreeScroll.TopRow(100, double.NaN));
        Assert.Equal(0, FlatTreeScroll.PageTarget(5, 100, 0, 0, 280, down: true));
        Assert.Equal(0, FlatTreeScroll.PageTarget(5, 100, 0, double.NaN, 280, down: true));
        Assert.InRange(FlatTreeScroll.PageTarget(5, 100, double.NaN, 28, 280, down: true), 0, 99);
        Assert.InRange(FlatTreeScroll.PageTarget(5, 100, 0, 28, 0, down: true), 0, 99);
        Assert.InRange(FlatTreeScroll.PageTarget(5, 100, -100, 28, double.NaN, down: false), 0, 99);
        Assert.Equal(0, FlatTreeScroll.OffsetForAnchor(-3, 5, 28, anchorSurvived: true));
    }

    [Fact]
    public void MinimalOffset_Horizontal()
    {
        // アイコンから名前の右端まで (100〜340) を幅 256 の表示域へ: 右にはみ出しているので右端を合わせる
        Assert.Equal(84, FlatTreeScroll.MinimalOffset(100, 240, 256, 0));
        // 表示域より長い: 左端 (アイコン) に
        Assert.Equal(100, FlatTreeScroll.MinimalOffset(100, 400, 256, 0));
        Assert.Equal(40, FlatTreeScroll.MinimalOffset(40, 100, 256, 60));
    }

    [Theory]
    [InlineData(0, 28, 0, 0)]
    [InlineData(84, 28, 3, 0)]
    [InlineData(90, 28, 3, 6)]
    [InlineData(27.9999999, 28, 1, 0)]
    public void TopRow(double offset, double rowHeight, int index, double remainder)
    {
        var (i, r) = FlatTreeScroll.TopRow(offset, rowHeight);
        Assert.Equal(index, i);
        Assert.Equal(remainder, r, 5);
    }

    [Fact]
    public void OffsetForAnchor_KeepsTheDistanceOnlyWhenTheRowSurvived()
    {
        Assert.Equal(28 * 7 + 6, FlatTreeScroll.OffsetForAnchor(7, 6, 28, anchorSurvived: true));
        Assert.Equal(28 * 7, FlatTreeScroll.OffsetForAnchor(7, 6, 28, anchorSurvived: false));
        Assert.Equal(0, FlatTreeScroll.OffsetForAnchor(-1, 6, 28, anchorSurvived: false));
    }

    [Theory]
    // 表示域 280 / 28 = 10 行。位置 0 なら 0〜9 が全部見えている
    [InlineData(3, 100, 0, true, 9)]   // 頁の最後の行へ
    [InlineData(9, 100, 0, true, 19)]  // もう最後の行: 1 頁先へ
    [InlineData(95, 100, 2380, true, 99)] // 終わりで止まる
    [InlineData(7, 100, 0, false, 0)]  // 上へ: 頁の最初の行へ
    [InlineData(10, 100, 280, false, 0)] // もう最初の行: 1 頁前へ
    [InlineData(-1, 100, 0, true, 0)]  // 選んでいない: 最初の行
    [InlineData(0, 0, 0, true, -1)]    // 行が無い
    public void PageTarget(int index, int count, double offset, bool down, int expected)
    {
        Assert.Equal(expected, FlatTreeScroll.PageTarget(index, count, offset, 28, 280, down));
    }

    [Fact]
    public void PageTarget_PartiallyVisibleRowsDoNotCount()
    {
        // 位置 14 (0 行目の下半分から) 表示域 280: 全部見えているのは 1〜9。1 頁 = 10 行
        Assert.Equal(9, FlatTreeScroll.PageTarget(2, 100, 14, 28, 280, down: true));
        Assert.Equal(1, FlatTreeScroll.PageTarget(5, 100, 14, 28, 280, down: false));
    }
}

public class RowCollectionTests
{
    private static RowCollection<string> Filled(int n) => new(Enumerable.Range(0, n).Select(i => "r" + i));

    [Fact]
    public void SmallSplice_IsNotifiedRowByRow()
    {
        var rows = Filled(10);
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => events.Add(e.Action);
        var splicing = 0;
        var spliced = 0;
        rows.Splicing += (_, _) => splicing++;
        rows.Spliced += (_, _) => spliced++;
        rows.Splice(new RowSplice<string>(2, 3, new[] { "x", "y" }));
        Assert.Equal(new[] { "r0", "r1", "x", "y", "r5", "r6", "r7", "r8", "r9" }, rows);
        Assert.Equal(5, events.Count);
        Assert.Equal(3, events.Count(a => a == System.Collections.Specialized.NotifyCollectionChangedAction.Remove));
        Assert.Equal(2, events.Count(a => a == System.Collections.Specialized.NotifyCollectionChangedAction.Add));
        Assert.Equal((1, 1), (splicing, spliced));
    }

    [Fact]
    public void ExactlyTheThreshold_IsStillRowByRow_OneMoreIsOneReset()
    {
        var rows = Filled(5);
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => events.Add(e.Action);
        rows.Splice(new RowSplice<string>(5, 0, Enumerable.Range(0, FlatTree.ResetThreshold).Select(i => "a" + i).ToList()));
        Assert.Equal(FlatTree.ResetThreshold, events.Count);
        Assert.All(events, a => Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, a));

        events.Clear();
        rows.Splice(new RowSplice<string>(1, 1, Enumerable.Range(0, FlatTree.ResetThreshold).Select(i => "b" + i).ToList()));
        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, events);
        Assert.Equal(5 + FlatTree.ResetThreshold - 1 + FlatTree.ResetThreshold, rows.Count);
        Assert.Equal("r0", rows[0]);
        Assert.Equal("b0", rows[1]);
        Assert.Equal("r2", rows[1 + FlatTree.ResetThreshold]);
    }

    [Fact]
    public void LargeRemoval_IsOneReset_AndTheEventsCarryTheSplice()
    {
        var rows = Filled(3000);
        var events = 0;
        rows.CollectionChanged += (_, _) => events++;
        RowSplice<string>? seen = null;
        var countBefore = -1;
        rows.Splicing += (_, s) => { seen = s; countBefore = rows.Count; };
        rows.Splice(new RowSplice<string>(1, 2000, Array.Empty<string>()));
        Assert.Equal(1, events);
        Assert.Equal(1000, rows.Count);
        Assert.Equal("r2001", rows[1]);
        Assert.Equal((1, 2000), (seen!.Value.Index, seen.Value.RemoveCount));
        Assert.Equal(3000, countBefore);
    }

    [Fact]
    public void EmptySplice_SaysNothing()
    {
        var rows = Filled(3);
        var events = 0;
        rows.CollectionChanged += (_, _) => events++;
        rows.Splicing += (_, _) => events++;
        rows.Splice(new RowSplice<string>(1, 0, Array.Empty<string>()));
        Assert.Equal(0, events);
    }

    [Fact]
    public void ResetTo_ReplacesEverythingWithOneReset()
    {
        var rows = Filled(3);
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedAction>();
        rows.CollectionChanged += (_, e) => events.Add(e.Action);
        rows.ResetTo(new[] { "q" });
        Assert.Equal(new[] { "q" }, rows);
        Assert.Equal(new[] { System.Collections.Specialized.NotifyCollectionChangedAction.Reset }, events);
    }
}
