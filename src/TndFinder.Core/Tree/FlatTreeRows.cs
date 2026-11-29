using System.Collections.Specialized;
using System.Runtime.ExceptionServices;

namespace TndFinder.Core.Tree;

/// <summary>
/// 木の変化 (開閉・子の出し入れ・最上位の出し入れ) を受けて、見えている行の列 (<see cref="RowCollection{T}"/>) を <see cref="FlatTree"/> の答えのとおりに直す
/// (feedback-3 H09。フォルダー ツリーの TreeViewModel が使う)。
/// <list type="bullet">
/// <item>直している最中 (列の知らせを受けた側がその場で木を変えた) に来た変化は、古い番号の出し入れを積まずに「作り直しが要る」の印だけを立て、
/// 外側の直しが終わったあとで今の木から列を作り直す (Task 4 のレビュー C1)。食い違いからの立て直しも同じ仕組みを通る (L2)。</item>
/// <item>直しの途中で知らせの受け手が例外を出しても、印の後始末と、たまっていた作り直し (と、途中で止まった列の作り直し) を必ず行い、元の例外を上へ出す (L1)。</item>
/// <item>まとめて変える間 (<see cref="Batch"/>) の変化は数えず、終わったときにその節の下を 1 回だけ直す (テンキーの * 。R3)。
/// その間に節の外で変化があったら、終わったときに全体を作り直す (L3)。</item>
/// <item><see cref="Verify"/> なら直すたびに根から作り直した列と比べ、食い違えば数えて (<see cref="Mismatches"/>)、<see cref="Repaired"/> を出して作り直す。</item>
/// </list>
/// 木の口は <see cref="IFlatTreeNode{T}"/>。抜けた節 (親の子の列・最上位の列にたどれない) と、祖先が閉じている節の変化は、列に触れない。
/// </summary>
public sealed class FlatTreeRows<T> where T : class, IFlatTreeNode<T>
{
    /// <summary>作り直しの知らせの中で変化が続くとき、作り直しを繰り返す上限 (受け手が毎回木を変えても終わるように)。</summary>
    private const int MaxRebuildRounds = 8;

    private readonly IReadOnlyList<T> _roots;
    private bool _applying;
    private bool _dirty;
    private int _batchDepth;
    private T? _batchRoot;
    private bool _batchDirty;
    private bool _batchOutside;

    public FlatTreeRows(RowCollection<T> rows, IReadOnlyList<T> roots)
    {
        Rows = rows;
        _roots = roots;
    }

    /// <summary>見えている行の列。</summary>
    public RowCollection<T> Rows { get; }

    /// <summary>直すたびに根から作り直した列と比べる (Debug と確認用ハーネス)。</summary>
    public bool Verify { get; set; }

    /// <summary>食い違いを見つけた回数 (<see cref="Verify"/> の検査、または見えているはずの行が列に無かった)。</summary>
    public int Mismatches { get; private set; }

    /// <summary>食い違いを見つけて作り直す (引数は理由。パス・名前は入らない)。この知らせの中の木の変化は、作り直しに含める。</summary>
    public event EventHandler<string>? Repaired;

    /// <summary>節を開いた・閉じた。</summary>
    public void ExpandedChanged(T node)
    {
        if (Deferred(node))
        {
            return;
        }
        if (IsVisible(node))
        {
            Resync(node, "見えている項目の行が列に無い");
        }
    }

    /// <summary>節の子が変わった (<paramref name="e"/> は子の列の知らせ。1 件の追加・削除はその分だけ、ほかは子孫を入れ替える)。</summary>
    public void ChildrenChanged(T node, NotifyCollectionChangedEventArgs e)
    {
        if (Deferred(node) || !node.IsExpanded || !IsVisible(node))
        {
            return;
        }
        var at = IndexOf(node);
        if (at < 0)
        {
            Repair("開いた項目の行が列に無い");
            return;
        }
        Apply(e.Action switch
        {
            NotifyCollectionChangedAction.Add when e.NewItems is { Count: 1 } added => FlatTree.Inserted(Rows, at, e.NewStartingIndex, (T)added[0]!),
            NotifyCollectionChangedAction.Remove when e.OldItems is { Count: 1 } => FlatTree.Removed(Rows, at, e.OldStartingIndex),
            _ => FlatTree.ChildrenReplaced(Rows, at),
        });
    }

    /// <summary>最上位の節が入った・抜けた。</summary>
    public void RootsChanged(NotifyCollectionChangedEventArgs e)
    {
        if (Deferred(null))
        {
            return;
        }
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is { Count: 1 } added:
                Apply(FlatTree.Inserted(Rows, -1, e.NewStartingIndex, (T)added[0]!));
                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems is { Count: 1 }:
                Apply(FlatTree.Removed(Rows, -1, e.OldStartingIndex));
                break;
            default:
                Rebuild();
                break;
        }
    }

    /// <summary>今の木から列を作り直す (作り直しの知らせ 1 回。直す前後の知らせつき)。</summary>
    public void Rebuild()
    {
        if (Deferred(null))
        {
            return;
        }
        Run(ResetFromTree);
    }

    /// <summary>
    /// <paramref name="root"/> の下をまとめて変える間 (返した値を Dispose するまで)、変化を数えない。終わったら <paramref name="root"/> の下を 1 回だけ直す
    /// (<paramref name="root"/> が見えていなければ何もしない)。その間に <paramref name="root"/> の外で変化があったら、全体を作り直す。
    /// </summary>
    public IDisposable Batch(T root)
    {
        if (_batchDepth++ == 0)
        {
            _batchRoot = root;
        }
        return new BatchScope(this);
    }

    /// <summary>木につながっているか (親の子の列・最上位の列にたどれる)。</summary>
    public bool IsAttached(T node)
    {
        var n = node;
        for (; n.Parent is { } p; n = p)
        {
            if (!Contains(p.Children, n))
            {
                return false;
            }
        }
        return Contains(_roots, n);
    }

    /// <summary>行が列にあるはずか (木につながっていて、祖先がどれも開いている)。</summary>
    public bool IsVisible(T node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent)
        {
            if (!p.IsExpanded)
            {
                return false;
            }
        }
        return IsAttached(node);
    }

    /// <summary>
    /// 直している最中・まとめて変えている最中なら印だけを立てて true (呼び出し元は列に触れない)。<paramref name="node"/> = 変わった節 (最上位の変化は null)。
    /// </summary>
    private bool Deferred(T? node)
    {
        if (_applying)
        {
            _dirty = true;
            return true;
        }
        if (_batchDepth > 0)
        {
            if (node is not null && _batchRoot is { } root && IsSelfOrDescendant(node, root))
            {
                _batchDirty = true;
            }
            else
            {
                _batchOutside = true;
            }
            return true;
        }
        return false;
    }

    private static bool IsSelfOrDescendant(T node, T root)
    {
        for (T? n = node; n is not null; n = n.Parent)
        {
            if (ReferenceEquals(n, root))
            {
                return true;
            }
        }
        return false;
    }

    private void Resync(T node, string reason)
    {
        var at = IndexOf(node);
        if (at < 0)
        {
            Repair(reason);
            return;
        }
        Apply(FlatTree.ChildrenReplaced(Rows, at));
    }

    private void Apply(RowSplice<T> splice) => Run(() => Rows.Splice(splice));

    private void ResetFromTree() => Rows.ResetTo(FlatTree.Build(_roots));

    /// <summary>
    /// 列を直す。直している最中に来た変化は、終わったあとで今の木から作り直す。直しが例外で抜けたときも (列は途中かもしれないので) 作り直してから、
    /// 元の例外を上へ出す (作り直しも例外を出したら、両方を AggregateException で)。終わったら <see cref="Verify"/> の検査。
    /// </summary>
    private void Run(Action change)
    {
        Exception? failure = null;
        _applying = true;
        try
        {
            change();
        }
        catch (Exception ex)
        {
            failure = ex;
            _dirty = true;
        }
        finally
        {
            _applying = false;
        }
        failure = Drain(failure);
        if (failure is null && Verify && FlatTree.FirstMismatch(Rows, _roots) is var at and >= 0)
        {
            Repair($"行の列が木と食い違った (行 {at})");
            return;
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>たまっていた作り直しを、印が消えるまで行う (上限 <see cref="MaxRebuildRounds"/> 回)。例外は <paramref name="failure"/> に合わせて返す。</summary>
    private Exception? Drain(Exception? failure)
    {
        // 残した制約 (Task 4 の 3 回目のレビュー): 作り直しの知らせの受け手が毎回木を変え続けると、上限の回数で打ち切り、最後の変更を列へ
        // 入れないまま印を消して「済んだ」とする (次の直しか食い違いの検査まで、列が木と食い違う)。今の受け手 (位置合わせ・選択・フォーカスを
        // 合わせるだけ) は木を変えないので起きない。知らせの中で木を変える受け手を足すなら、打ち切りを例外か次の直しへの持ち越しにすること
        for (var round = 0; _dirty && round < MaxRebuildRounds; round++)
        {
            _dirty = false;
            _applying = true;
            try
            {
                ResetFromTree();
            }
            catch (Exception ex)
            {
                failure = failure is null ? ex : new AggregateException(failure, ex);
                _dirty = true;
            }
            finally
            {
                _applying = false;
            }
        }
        _dirty = false; // 上限で打ち切ったときも消す (上の「残した制約」)
        return failure;
    }

    /// <summary>食い違いからの立て直し: 数えて、知らせ (その中の変化は作り直しに含める)、今の木から作り直す。</summary>
    private void Repair(string reason)
    {
        Mismatches++;
        Exception? failure = null;
        _applying = true;
        try
        {
            Repaired?.Invoke(this, reason);
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _applying = false;
        }
        _dirty = true;
        failure = Drain(failure);
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private int IndexOf(T node)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            if (ReferenceEquals(Rows[i], node))
            {
                return i;
            }
        }
        return -1;
    }

    private static bool Contains(IReadOnlyList<T> list, T node)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], node))
            {
                return true;
            }
        }
        return false;
    }

    private void EndBatch()
    {
        if (--_batchDepth > 0)
        {
            return;
        }
        var root = _batchRoot!;
        var outside = _batchOutside;
        var inside = _batchDirty;
        _batchRoot = null;
        _batchOutside = false;
        _batchDirty = false;
        if (outside)
        {
            Rebuild();
        }
        else if (inside && IsVisible(root))
        {
            Resync(root, "まとめて開いた項目の行が列に無い");
        }
    }

    private sealed class BatchScope(FlatTreeRows<T> owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (!_done)
            {
                _done = true;
                owner.EndBatch();
            }
        }
    }
}
