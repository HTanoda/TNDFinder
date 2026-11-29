using System.Collections.Specialized;
using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

/// <summary>FlatTreeRows (木の変化 → 行の列の直し) のテスト。節の名前は架空。</summary>
public class FlatTreeRowsTests
{
    private sealed class N : IFlatTreeNode<N>
    {
        public N(string name, N? parent = null)
        {
            Name = name;
            Parent = parent;
            Depth = parent is null ? 0 : parent.Depth + 1;
        }

        public string Name { get; }

        public N? Parent { get; }

        public List<N> Kids { get; } = new();

        public IReadOnlyList<N> Children => Kids;

        public bool IsExpanded { get; set; }

        public int Depth { get; }

        public N Add(string name)
        {
            var c = new N(name, this);
            Kids.Add(c);
            return c;
        }

        public override string ToString() => Name;
    }

    private static NotifyCollectionChangedEventArgs Added(N child, int index) => new(NotifyCollectionChangedAction.Add, child, index);

    private static NotifyCollectionChangedEventArgs Removed(N child, int index) => new(NotifyCollectionChangedAction.Remove, child, index);

    private static readonly NotifyCollectionChangedEventArgs Reset = new(NotifyCollectionChangedAction.Reset);

    private static string Names(IEnumerable<N> rows) => string.Join(",", rows.Select(r => r.Name));

    private static (List<N> Roots, FlatTreeRows<N> Sync) Make(params N[] roots)
    {
        var list = roots.ToList();
        var rows = new RowCollection<N>(FlatTree.Build(list));
        return (list, new FlatTreeRows<N>(rows, list));
    }

    // ---- C1: 直している最中の変化 ----

    [Fact]
    public void ChangeInsideARowNotification_EndsWithTheRowsOfTheCurrentTree()
    {
        var a = new N("a");
        var a1 = a.Add("a1");
        a.Add("a2");
        a1.Add("x");
        var (roots, sync) = Make(a);
        // a1 が列に入った知らせの中で a1 を開く (受け手がその場で木を変える)
        sync.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && ReferenceEquals(e.NewItems![0], a1) && !a1.IsExpanded)
            {
                a1.IsExpanded = true;
                sync.ExpandedChanged(a1);
            }
        };
        a.IsExpanded = true;
        sync.ExpandedChanged(a);
        Assert.Equal("a,a1,x,a2", Names(sync.Rows));
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
    }

    [Fact]
    public void ChangeInsideARowNotification_WithTwoListeners_DoesNotThrow()
    {
        var a = new N("a");
        var a1 = a.Add("a1");
        a.Add("a2");
        a1.Add("x");
        var (roots, sync) = Make(a);
        var seen = 0;
        sync.Rows.CollectionChanged += (_, _) => seen++;
        sync.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && ReferenceEquals(e.NewItems![0], a1) && !a1.IsExpanded)
            {
                a1.IsExpanded = true;
                sync.ExpandedChanged(a1);
            }
        };
        a.IsExpanded = true;
        var ex = Record.Exception(() => sync.ExpandedChanged(a));
        Assert.Null(ex);
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
        Assert.True(seen > 0);
    }

    [Fact]
    public void CloseAndReplaceInsideARowNotification()
    {
        var a = new N("a") { IsExpanded = true };
        var a1 = a.Add("a1");
        a1.IsExpanded = true;
        a1.Add("y");
        var b = new N("b");
        b.Add("b1");
        var (roots, sync) = Make(a, b);
        var done = false;
        sync.Rows.CollectionChanged += (_, e) =>
        {
            if (!done && e.Action == NotifyCollectionChangedAction.Add)
            {
                done = true;
                // 閉じる + 子の入れ替え
                a1.IsExpanded = false;
                sync.ExpandedChanged(a1);
                a.Kids.Add(new N("a9", a));
                sync.ChildrenChanged(a, Reset);
            }
        };
        b.IsExpanded = true;
        sync.ExpandedChanged(b);
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
        Assert.Equal("a,a1,a9,b,b1", Names(sync.Rows));
    }

    // ---- L1: 直しの途中で受け手が例外を出す ----

    [Fact]
    public void ReceiverThrows_ExceptionGoesUp_RowsAreRebuilt_SplicedIsRaised_NextChangeWorks()
    {
        var a = new N("a");
        var a1 = a.Add("a1");
        var a2 = a.Add("a2");
        a1.Add("x");
        var (roots, sync) = Make(a);
        var splicing = 0;
        var spliced = 0;
        sync.Rows.Splicing += (_, _) => splicing++;
        sync.Rows.Spliced += (_, _) => spliced++;
        var thrown = false;
        sync.Rows.CollectionChanged += (_, e) =>
        {
            if (!thrown && e.Action == NotifyCollectionChangedAction.Add && ReferenceEquals(e.NewItems![0], a1))
            {
                thrown = true;
                a1.IsExpanded = true;
                sync.ExpandedChanged(a1);
                throw new InvalidOperationException("受け手の失敗");
            }
        };
        a.IsExpanded = true;
        var ex = Assert.Throws<InvalidOperationException>(() => sync.ExpandedChanged(a));
        Assert.Equal("受け手の失敗", ex.Message);
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
        Assert.Equal(splicing, spliced);
        // 次のふつうの直しが通る
        a2.Add("y");
        a2.IsExpanded = true;
        sync.ExpandedChanged(a2);
        Assert.Equal("a,a1,x,a2,y", Names(sync.Rows));
        Assert.Equal(splicing, spliced);
    }

    [Fact]
    public void SplicingAndSplicedArePairedEvenWhenAListenerThrows()
    {
        var rows = new RowCollection<string>(new[] { "p", "q" });
        var splicing = 0;
        var spliced = 0;
        rows.Splicing += (_, _) => splicing++;
        rows.Spliced += (_, _) => spliced++;
        rows.CollectionChanged += (_, _) => throw new InvalidOperationException("x");
        Assert.Throws<InvalidOperationException>(() => rows.Splice(new RowSplice<string>(0, 1, Array.Empty<string>())));
        Assert.Throws<InvalidOperationException>(() => rows.ResetTo(new[] { "z" }));
        Assert.Equal((2, 2), (splicing, spliced));
    }

    // ---- L2: 立て直しの最中の変化 ----

    [Fact]
    public void ChangeInsideARepair_IsNotLost()
    {
        var a = new N("a") { IsExpanded = true };
        a.Add("a1");
        var b = new N("b");
        b.Add("b1");
        var (roots, sync) = Make(a, b);
        sync.Verify = true;
        // 列を壊す (木と食い違わせる)
        sync.Rows.Splice(new RowSplice<N>(1, 1, Array.Empty<N>()));
        var opened = false;
        sync.Rows.CollectionChanged += (_, e) =>
        {
            if (!opened && e.Action == NotifyCollectionChangedAction.Reset)
            {
                opened = true;
                b.IsExpanded = true;
                sync.ExpandedChanged(b);
            }
        };
        var repairs = 0;
        sync.Repaired += (_, _) => repairs++;
        // ふつうの直し (検査で食い違いを見つけて立て直す)
        var c = new N("c");
        roots.Add(c);
        sync.RootsChanged(Added(c, 2));
        Assert.True(opened);
        Assert.Equal("a,a1,b,b1,c", Names(sync.Rows));
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
        Assert.Equal(1, repairs);
    }

    // ---- L3: まとめて開く間の、枝の外の変化 ----

    [Fact]
    public void ChangesOutsideTheBatch_AreKept()
    {
        var top = new N("top") { IsExpanded = true };
        var k = top.Add("k");
        k.Add("k1");
        var other = new N("other");
        other.Add("o1");
        var (roots, sync) = Make(top, other);
        using (sync.Batch(top))
        {
            k.IsExpanded = true;
            sync.ExpandedChanged(k);
            // 枝の外: 根が増える・別の枝が開く
            var drive = new N("drive");
            roots.Add(drive);
            sync.RootsChanged(Added(drive, 2));
            other.IsExpanded = true;
            sync.ExpandedChanged(other);
        }
        Assert.Equal("top,k,k1,other,o1,drive", Names(sync.Rows));
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
    }

    // ---- C6: 作り直しにも前後の知らせ ----

    [Fact]
    public void ResetTo_RaisesSplicingAndSpliced()
    {
        var rows = new RowCollection<string>(new[] { "p", "q", "r" });
        RowSplice<string>? before = null;
        var countAtBefore = -1;
        var after = 0;
        rows.Splicing += (_, s) => { before = s; countAtBefore = rows.Count; };
        rows.Spliced += (_, _) => after++;
        rows.ResetTo(new[] { "x", "y" });
        Assert.NotNull(before);
        Assert.Equal((0, 3, 2), (before!.Value.Index, before.Value.RemoveCount, before.Value.Insert.Count));
        Assert.Equal(3, countAtBefore);
        Assert.Equal(1, after);
    }

    // ---- R3: まとめて開く ----

    [Fact]
    public void Batch_ResyncsOnce()
    {
        var top = new N("top") { IsExpanded = true };
        var kids = Enumerable.Range(0, 30).Select(i => top.Add("k" + i)).ToList();
        foreach (var k in kids)
        {
            k.Add(k.Name + "_c");
        }
        var (roots, sync) = Make(top);
        var splices = 0;
        sync.Rows.Splicing += (_, _) => splices++;
        using (sync.Batch(top))
        {
            foreach (var k in kids)
            {
                k.IsExpanded = true;
                sync.ExpandedChanged(k);
            }
        }
        Assert.Equal(1, splices);
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
        Assert.Equal(61, sync.Rows.Count);
    }

    // ---- つながり・見える ----

    [Fact]
    public void IsAttachedAndIsVisible()
    {
        var a = new N("a");
        var a1 = a.Add("a1");
        var gone = new N("gone", a);
        var (_, sync) = Make(a);
        Assert.True(sync.IsAttached(a1));
        Assert.False(sync.IsAttached(gone));
        Assert.False(sync.IsVisible(a1));
        a.IsExpanded = true;
        Assert.True(sync.IsVisible(a1));
        Assert.False(sync.IsVisible(gone));
        Assert.False(sync.IsAttached(new N("orphan")));
    }

    [Fact]
    public void ChangesUnderAClosedOrDetachedNode_DoNotTouchTheRows()
    {
        var a = new N("a");
        var a1 = a.Add("a1");
        var (roots, sync) = Make(a);
        var events = 0;
        sync.Rows.CollectionChanged += (_, _) => events++;
        a1.IsExpanded = true;
        sync.ExpandedChanged(a1);
        var gone = new N("gone", a) { IsExpanded = true };
        gone.Add("g1");
        sync.ChildrenChanged(gone, Reset);
        Assert.Equal(0, events);
        Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
    }

    // ---- R6: 無作為に混ぜる ----

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(2026)]
    public void RandomMix_RowsAlwaysEqualTheRebuild(int seed)
    {
        var rng = new Random(seed);
        var roots = new List<N>();
        var sync = new FlatTreeRows<N>(new RowCollection<N>(), roots);
        var all = new List<N>();
        var serial = 0;
        N NewNode(N? parent) => new("n" + serial++, parent);
        for (var i = 0; i < 3; i++)
        {
            var r = NewNode(null);
            roots.Add(r);
            all.Add(r);
            sync.RootsChanged(Added(r, roots.Count - 1));
        }
        var marked = 0;
        for (var step = 0; step < 600; step++)
        {
            var attached = all.Where(sync.IsAttached).ToList();
            var n = attached[rng.Next(attached.Count)];
            switch (rng.Next(6))
            {
                case 0:
                case 1:
                    n.IsExpanded = !n.IsExpanded;
                    sync.ExpandedChanged(n);
                    break;
                case 2:
                {
                    var c = NewNode(n);
                    var at = rng.Next(n.Kids.Count + 1);
                    n.Kids.Insert(at, c);
                    all.Add(c);
                    sync.ChildrenChanged(n, Added(c, at));
                    break;
                }
                case 3:
                    if (n.Kids.Count > 0)
                    {
                        var at = rng.Next(n.Kids.Count);
                        var c = n.Kids[at];
                        n.Kids.RemoveAt(at);
                        sync.ChildrenChanged(n, Removed(c, at));
                    }
                    break;
                case 4:
                {
                    n.Kids.Clear();
                    var count = rng.Next(0, rng.Next(2) == 0 ? 5 : 70);
                    for (var k = 0; k < count; k++)
                    {
                        var c = NewNode(n);
                        c.IsExpanded = rng.Next(3) == 0;
                        n.Kids.Add(c);
                        all.Add(c);
                    }
                    sync.ChildrenChanged(n, Reset);
                    break;
                }
                default:
                    if (rng.Next(4) == 0 && roots.Count > 1)
                    {
                        var at = rng.Next(roots.Count);
                        var r = roots[at];
                        roots.RemoveAt(at);
                        sync.RootsChanged(Removed(r, at));
                    }
                    else
                    {
                        var r = NewNode(null);
                        var at = rng.Next(roots.Count + 1);
                        roots.Insert(at, r);
                        all.Add(r);
                        sync.RootsChanged(Added(r, at));
                    }
                    break;
            }
            Assert.Equal(-1, FlatTree.FirstMismatch(sync.Rows, roots));
            marked++;
        }
        Assert.Equal(600, marked);
        Assert.Equal(0, sync.Mismatches);
    }

    // ---- R6: 1 行ずつの知らせの番号と項目 ----

    [Fact]
    public void RowByRowNotifications_CarryIndexAndItem_AndIntermediateState()
    {
        var rows = new RowCollection<string>(new[] { "r0", "r1", "r2", "r3" });
        var log = new List<string>();
        rows.CollectionChanged += (_, e) =>
        {
            var item = (e.NewItems ?? e.OldItems)![0];
            var at = e.Action == NotifyCollectionChangedAction.Add ? e.NewStartingIndex : e.OldStartingIndex;
            log.Add($"{e.Action}:{at}:{item}:[{string.Join(",", rows)}]");
        };
        rows.Splice(new RowSplice<string>(1, 2, new[] { "x", "y" }));
        Assert.Equal(new[]
        {
            "Remove:1:r1:[r0,r2,r3]",
            "Remove:1:r2:[r0,r3]",
            "Add:1:x:[r0,x,r3]",
            "Add:2:y:[r0,x,y,r3]",
        }, log);
    }
}
