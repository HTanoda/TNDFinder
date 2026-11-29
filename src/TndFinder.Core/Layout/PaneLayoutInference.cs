namespace TndFinder.Core.Layout;

/// <summary>ペインの矩形 (ウインドウに対する 0〜1 の割合)。</summary>
public sealed record PaneRect(double Left, double Top, double Width, double Height);

/// <summary>
/// Tablacus の各ペインの矩形から分割の種類と比率を推定する。
/// 列の境界 (Left と Left+Width) と行の境界 (Top と Top+Height) を許容差内でまとめて格子を作り、
/// 各矩形が格子のセルを重なりも隙間もなく 1 回ずつ覆うときだけ種類を決める。
/// 推定できないときは Single と [0..n-1] を返す (呼び出し側が全タブを 1 ペインに入れる)。
/// </summary>
public static class PaneLayoutInference
{
    private const double Tolerance = 0.01;

    public static (PaneLayout Layout, int[] OrderByPosition) Infer(IReadOnlyList<PaneRect> rects)
    {
        ArgumentNullException.ThrowIfNull(rects);
        int n = rects.Count;
        var fallback = (PaneLayout.Default(SplitKind.Single), Enumerable.Range(0, n).ToArray());
        if (n == 0) return fallback;

        foreach (var r in rects)
        {
            if (!IsFinite(r.Left) || !IsFinite(r.Top) || !IsFinite(r.Width) || !IsFinite(r.Height))
                return fallback;
            if (r.Width < Tolerance || r.Height < Tolerance) return fallback;
        }

        var cols = Cluster(rects.SelectMany(r => new[] { r.Left, r.Left + r.Width }));
        var rows = Cluster(rects.SelectMany(r => new[] { r.Top, r.Top + r.Height }));
        if (!SpansUnit(cols) || !SpansUnit(rows)) return fallback;

        int nCols = cols.Length - 1;
        int nRows = rows.Length - 1;
        if (nCols > 3 || nRows > 3) return fallback;

        // 各矩形を格子の添字 [c0, c1) x [r0, r1) に写す
        var cells = new (int C0, int C1, int R0, int R1)[n];
        var covered = new int[nRows, nCols];
        for (int i = 0; i < n; i++)
        {
            var r = rects[i];
            int c0 = IndexOf(cols, r.Left), c1 = IndexOf(cols, r.Left + r.Width);
            int r0 = IndexOf(rows, r.Top), r1 = IndexOf(rows, r.Top + r.Height);
            if (c0 < 0 || c1 <= c0 || r0 < 0 || r1 <= r0) return fallback;
            cells[i] = (c0, c1, r0, r1);
            for (int y = r0; y < r1; y++)
                for (int x = c0; x < c1; x++)
                    covered[y, x]++;
        }
        foreach (var count in covered)
            if (count != 1) return fallback; // 重なり (2 以上) または隙間 (0)

        double[] colSplits = cols[1..^1];
        double[] rowSplits = rows[1..^1];

        PaneLayout? layout;
        if (n == nCols * nRows)
        {
            layout = (nRows, nCols) switch
            {
                (1, 1) => new PaneLayout { Kind = SplitKind.Single },
                (1, 2) => new PaneLayout { Kind = SplitKind.Cols2, Ratios = colSplits },
                (2, 1) => new PaneLayout { Kind = SplitKind.Rows2, Ratios = rowSplits },
                (2, 2) => new PaneLayout { Kind = SplitKind.Grid2x2, Ratios = new[] { colSplits[0], rowSplits[0] } },
                (1, 3) => new PaneLayout { Kind = SplitKind.Cols3, Ratios = colSplits },
                (3, 1) => new PaneLayout { Kind = SplitKind.Rows3, Ratios = rowSplits },
                (2, 3) => new PaneLayout { Kind = SplitKind.Grid2x3, Ratios = new[] { colSplits[0], colSplits[1], rowSplits[0] } },
                (3, 2) => new PaneLayout { Kind = SplitKind.Grid3x2, Ratios = new[] { rowSplits[0], rowSplits[1], colSplits[0] } },
                _ => null,
            };
        }
        else if (n == 3 && nRows == 2 && nCols == 2)
        {
            // 1 枚が 2 セルにまたがる (覆いの検査済みなので、またがるのはちょうど 1 枚)
            var span = cells.Single(cell => (cell.C1 - cell.C0) * (cell.R1 - cell.R0) == 2);
            double c = colSplits[0], r = rowSplits[0];
            layout = span switch
            {
                (0, 1, 0, 2) => new PaneLayout { Kind = SplitKind.Left1Right2, Ratios = new[] { c, r } },
                (1, 2, 0, 2) => new PaneLayout { Kind = SplitKind.Left2Right1, Ratios = new[] { c, r } },
                (0, 2, 0, 1) => new PaneLayout { Kind = SplitKind.Top1Bottom2, Ratios = new[] { r, c } },
                (0, 2, 1, 2) => new PaneLayout { Kind = SplitKind.Top2Bottom1, Ratios = new[] { r, c } },
                _ => null,
            };
        }
        else
        {
            layout = null;
        }
        if (layout is null) return fallback;

        // 上から下、左から右 (矩形の左上のセルで並べる)
        int[] order = Enumerable.Range(0, n)
            .OrderBy(i => cells[i].R0)
            .ThenBy(i => cells[i].C0)
            .ToArray();
        return (layout, order);
    }

    private static bool IsFinite(double v) => double.IsFinite(v);

    /// <summary>許容差内の値を 1 つの境界にまとめ、各まとまりの平均を昇順で返す。</summary>
    private static double[] Cluster(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var result = new List<double>();
        int start = 0;
        for (int i = 1; i <= sorted.Count; i++)
        {
            if (i == sorted.Count || sorted[i] - sorted[start] > Tolerance)
            {
                double sum = 0;
                for (int j = start; j < i; j++) sum += sorted[j];
                result.Add(sum / (i - start));
                start = i;
            }
        }
        return result.ToArray();
    }

    private static bool SpansUnit(double[] bounds) =>
        bounds.Length >= 2
        && Math.Abs(bounds[0]) <= Tolerance
        && Math.Abs(bounds[^1] - 1) <= Tolerance;

    private static int IndexOf(double[] bounds, double v)
    {
        for (int i = 0; i < bounds.Length; i++)
            if (Math.Abs(bounds[i] - v) <= Tolerance) return i;
        return -1;
    }
}
