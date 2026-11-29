namespace TndFinder.Core.Tree;

/// <summary>
/// 平らな一覧として描く木の節 (<see cref="FlatTree"/> が読む口。feedback-3 H09、設計書 2026-11-13)。
/// 深さは作るときに決める (根が 0、子は親 + 1)。
/// </summary>
public interface IFlatTreeNode<T> where T : class, IFlatTreeNode<T>
{
    /// <summary>親 (根は null)。</summary>
    T? Parent { get; }

    /// <summary>子の列 (閉じていても持っていてよい。閉じている節の下は数えない)。</summary>
    IReadOnlyList<T> Children { get; }

    /// <summary>開いているか。</summary>
    bool IsExpanded { get; }

    /// <summary>深さ (根が 0)。</summary>
    int Depth { get; }
}

/// <summary>見えている行の列の直し方: <see cref="Index"/> 番目から <see cref="RemoveCount"/> 行を抜き、同じ位置に <see cref="Insert"/> を入れる。</summary>
public readonly record struct RowSplice<T>(int Index, int RemoveCount, IReadOnlyList<T> Insert)
{
    /// <summary>何も変わらない。</summary>
    public static RowSplice<T> None { get; } = new(0, 0, Array.Empty<T>());

    /// <summary>出し入れする行の数 (抜く + 入れる)。</summary>
    public int Size => RemoveCount + Insert.Count;
}

/// <summary>
/// 木を「見えている行だけを上から並べた列」にする計算 (純粋関数)。行は深さの分だけ字下げして描く。
/// 開いている節の子孫は行になり、閉じている節の下は (中に開いた節があっても) 数えない。
/// 開く・閉じる・子が入った・抜けた・全部入れ替わった、のそれぞれについて、今の列のどこから何行を抜き何行を入れるかを返す
/// (今の列 = 変わる前の木を映した列。行の深さで子孫の範囲を決める。入れる行は変わったあとの木から作る)。
/// </summary>
public static class FlatTree
{
    /// <summary>出し入れがこの行数を超えたら、1 行ずつではなく作り直しの知らせ 1 回にする (WPF の一覧はまとめての出し入れの知らせを受け付けない)。</summary>
    public const int ResetThreshold = 50;

    /// <summary>根の列から、見えている行の列を作る。</summary>
    public static List<T> Build<T>(IEnumerable<T> roots) where T : class, IFlatTreeNode<T>
    {
        var rows = new List<T>();
        foreach (var root in roots)
        {
            rows.Add(root);
            AppendVisibleDescendants(root, rows);
        }
        return rows;
    }

    /// <summary>節の見えている子孫 (開いていなければ空)。上から順。</summary>
    public static List<T> VisibleDescendants<T>(T node) where T : class, IFlatTreeNode<T>
    {
        var rows = new List<T>();
        AppendVisibleDescendants(node, rows);
        return rows;
    }

    private static void AppendVisibleDescendants<T>(T node, List<T> rows) where T : class, IFlatTreeNode<T>
    {
        if (!node.IsExpanded)
        {
            return;
        }
        // 深さ優先 (上から順)。再帰の代わりに子の列と位置の組を積む
        var stack = new Stack<(IReadOnlyList<T> Children, int Next)>();
        stack.Push((node.Children, 0));
        while (stack.Count > 0)
        {
            var (children, next) = stack.Pop();
            if (next >= children.Count)
            {
                continue;
            }
            var child = children[next];
            stack.Push((children, next + 1));
            rows.Add(child);
            if (child.IsExpanded && child.Children.Count > 0)
            {
                stack.Push((child.Children, 0));
            }
        }
    }

    /// <summary><paramref name="index"/> の行の子孫の行の終わり (子孫の最後の行の次の番号)。子孫が見えていなければ index + 1。</summary>
    public static int SubtreeEnd<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T>
    {
        var depth = rows[index].Depth;
        var end = index + 1;
        while (end < rows.Count && rows[end].Depth > depth)
        {
            end++;
        }
        return end;
    }

    /// <summary>親の行の番号 (根なら -1)。</summary>
    public static int ParentIndex<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T>
    {
        var depth = rows[index].Depth;
        for (var i = index - 1; i >= 0; i--)
        {
            if (rows[i].Depth < depth)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>最初の子の行の番号 (子の行が見えていなければ -1)。</summary>
    public static int FirstChildIndex<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T> =>
        index + 1 < rows.Count && rows[index + 1].Depth == rows[index].Depth + 1 ? index + 1 : -1;

    /// <summary><paramref name="index"/> の節を開いた (その下の行はまだ列に無い)。<see cref="ChildrenReplaced"/> と同じ答え。</summary>
    public static RowSplice<T> Expanded<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T> => ChildrenReplaced(rows, index);

    /// <summary><paramref name="index"/> の節を閉じた (その下の行はまだ列にある)。<see cref="ChildrenReplaced"/> と同じ答え。</summary>
    public static RowSplice<T> Collapsed<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T> => ChildrenReplaced(rows, index);

    /// <summary>
    /// <paramref name="index"/> の節の子孫の行を、今の木に合わせる: 列にある子孫の行 (深さで決まる範囲) を抜き、開いていれば今の見えている子孫を入れる。
    /// 子が全部入れ替わったとき・開いた・閉じたときのどれにも使える。
    /// </summary>
    public static RowSplice<T> ChildrenReplaced<T>(IReadOnlyList<T> rows, int index) where T : class, IFlatTreeNode<T>
    {
        var node = rows[index];
        var remove = SubtreeEnd(rows, index) - index - 1;
        IReadOnlyList<T> insert = node.IsExpanded ? VisibleDescendants(node) : Array.Empty<T>();
        return new RowSplice<T>(index + 1, remove, insert);
    }

    /// <summary>
    /// 子 <paramref name="child"/> が <paramref name="childIndex"/> 番目に入った。<paramref name="parentIndex"/> は開いている親の行 (根の列なら -1)。
    /// 列の中の兄弟は、入る前の兄弟。
    /// </summary>
    public static RowSplice<T> Inserted<T>(IReadOnlyList<T> rows, int parentIndex, int childIndex, T child) where T : class, IFlatTreeNode<T>
    {
        var at = ChildRowIndex(rows, parentIndex, childIndex);
        var insert = new List<T> { child };
        AppendVisibleDescendants(child, insert);
        return new RowSplice<T>(at, 0, insert);
    }

    /// <summary><paramref name="childIndex"/> 番目 (抜ける前の位置) の子が抜けた。<paramref name="parentIndex"/> は開いている親の行 (根の列なら -1)。</summary>
    public static RowSplice<T> Removed<T>(IReadOnlyList<T> rows, int parentIndex, int childIndex) where T : class, IFlatTreeNode<T>
    {
        var at = ChildRowIndex(rows, parentIndex, childIndex);
        var remove = at < rows.Count ? SubtreeEnd(rows, at) - at : 0;
        return new RowSplice<T>(at, remove, Array.Empty<T>());
    }

    /// <summary><paramref name="parentIndex"/> の行 (根の列なら -1) の <paramref name="childIndex"/> 番目の子の行の番号 (兄弟の子孫を飛ばして数える)。</summary>
    public static int ChildRowIndex<T>(IReadOnlyList<T> rows, int parentIndex, int childIndex) where T : class, IFlatTreeNode<T>
    {
        var at = parentIndex + 1;
        for (var k = 0; k < childIndex && at < rows.Count; k++)
        {
            at = SubtreeEnd(rows, at);
        }
        return at;
    }

    /// <summary>
    /// 作り直したあとの位置合わせの基準: <paramref name="anchor"/> の行の番号。その行が無ければ、いちばん近い祖先で列にあるものの番号。どれも無ければ -1。
    /// </summary>
    public static int AnchorIndex<T>(IReadOnlyList<T> rows, T anchor) where T : class, IFlatTreeNode<T>
    {
        for (var n = anchor; n is not null; n = n.Parent)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (ReferenceEquals(rows[i], n))
                {
                    return i;
                }
            }
        }
        return -1;
    }

    /// <summary>
    /// 位置合わせの基準の行を探す (Task 4 のレビュー R2): <paramref name="anchor"/> の行があればそれ。無ければ、同じ場所を指す行
    /// (<paramref name="key"/> が null でなく同じで、深さも同じ。子の入れ替え・読み直しで同じフォルダーが新しい節になったとき)。
    /// それも無ければ、いちばん近い祖先 (<see cref="AnchorIndex{T}(IReadOnlyList{T}, T)"/>)。
    /// <c>Same</c> = 基準の行そのもの (か同じ場所の行) が見つかった (前の行の上端からの距離も保ってよい)。
    /// </summary>
    public static (int Index, bool Same) AnchorFor<T>(IReadOnlyList<T> rows, T anchor, Func<T, string?> key) where T : class, IFlatTreeNode<T>
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (ReferenceEquals(rows[i], anchor))
            {
                return (i, true);
            }
        }
        if (key(anchor) is { Length: > 0 } k)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Depth == anchor.Depth && string.Equals(key(rows[i]), k, StringComparison.OrdinalIgnoreCase))
                {
                    return (i, true);
                }
            }
        }
        return (AnchorIndex(rows, anchor), false);
    }

    /// <summary>列に <paramref name="splice"/> を当てた結果 (新しい列。元の列は変えない)。</summary>
    public static List<T> Apply<T>(IReadOnlyList<T> rows, RowSplice<T> splice)
    {
        var next = new List<T>(rows.Count - splice.RemoveCount + splice.Insert.Count);
        for (var i = 0; i < splice.Index; i++)
        {
            next.Add(rows[i]);
        }
        next.AddRange(splice.Insert);
        for (var i = splice.Index + splice.RemoveCount; i < rows.Count; i++)
        {
            next.Add(rows[i]);
        }
        return next;
    }

    /// <summary>列が、根から作り直した列と同じか (食い違いの検査)。違えば最初に違う番号、同じなら -1。</summary>
    public static int FirstMismatch<T>(IReadOnlyList<T> rows, IEnumerable<T> roots) where T : class, IFlatTreeNode<T>
    {
        var expected = Build(roots);
        var n = Math.Min(rows.Count, expected.Count);
        for (var i = 0; i < n; i++)
        {
            if (!ReferenceEquals(rows[i], expected[i]))
            {
                return i;
            }
        }
        return rows.Count == expected.Count ? -1 : n;
    }
}

/// <summary>平らな一覧の縦横の位置の計算 (行の高さはどれも同じ。純粋関数)。</summary>
public static class FlatTreeScroll
{
    /// <summary>位置の比べの許し (ピクセルの端数の誤差)。</summary>
    private const double Epsilon = 1e-6;

    /// <summary>
    /// [<paramref name="start"/>, start + <paramref name="length"/>) を表示域 (<paramref name="viewport"/>、今の位置 <paramref name="offset"/>) に入れる最小の移動の、新しい位置。
    /// もう全部見えていれば動かさない。上 (左) にはみ出していれば上端に、下 (右) にはみ出していれば下端に合わせる。表示域より長ければ上端に。
    /// 表示域が 0 以下なら動かさない。
    /// </summary>
    public static double MinimalOffset(double start, double length, double viewport, double offset)
    {
        if (!(viewport > 0))
        {
            return offset;
        }
        var end = start + length;
        if (start >= offset - Epsilon && end <= offset + viewport + Epsilon)
        {
            return offset;
        }
        if (length >= viewport || start < offset)
        {
            return start;
        }
        return end - viewport;
    }

    /// <summary><paramref name="index"/> の行を見える位置へ動かすときの縦の位置 (<see cref="MinimalOffset"/>)。</summary>
    public static double VerticalOffsetFor(int index, double rowHeight, double viewport, double offset) =>
        MinimalOffset(index * rowHeight, rowHeight, viewport, offset);

    /// <summary>表示域のいちばん上の行 (一部だけ見えていてもよい) の番号と、その行の上端から表示域の上端までの距離。</summary>
    public static (int Index, double Remainder) TopRow(double offset, double rowHeight)
    {
        if (!(rowHeight > 0) || !(offset > 0))
        {
            return (0, 0);
        }
        var index = (int)Math.Floor((offset + Epsilon) / rowHeight);
        return (index, Math.Max(0, offset - index * rowHeight));
    }

    /// <summary>作り直したあと、基準の行 <paramref name="index"/> を前と同じ位置に出す縦の位置 (基準の行が残っていれば前の距離も保つ)。</summary>
    public static double OffsetForAnchor(int index, double remainder, double rowHeight, bool anchorSurvived) =>
        index < 0 ? 0 : index * rowHeight + (anchorSurvived ? remainder : 0);

    /// <summary>
    /// PageDown / PageUp で移る行 (ItemsControl の頁送りと同じ形): 下へなら、表示域の中で全部見えている最後の行より上にいればその行へ、
    /// もうその行 (かより下) にいれば 1 頁 (表示域に全部入る行の数) 先へ。上へも同じ。今の行が無ければ (-1) 最初の行。行が無ければ -1。
    /// </summary>
    public static int PageTarget(int index, int count, double offset, double rowHeight, double viewport, bool down)
    {
        if (count <= 0)
        {
            return -1;
        }
        if (index < 0 || !(rowHeight > 0))
        {
            return 0;
        }
        var perPage = Math.Max(1, (int)Math.Floor((viewport + Epsilon) / rowHeight));
        var firstFull = Math.Clamp((int)Math.Ceiling((offset - Epsilon) / rowHeight), 0, count - 1);
        var lastFull = Math.Clamp((int)Math.Floor((offset + viewport + Epsilon) / rowHeight) - 1, firstFull, count - 1);
        var target = down
            ? (index < lastFull ? lastFull : index + perPage)
            : (index > firstFull ? firstFull : index - perPage);
        return Math.Clamp(target, 0, count - 1);
    }
}
