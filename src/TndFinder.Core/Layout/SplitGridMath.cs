namespace TndFinder.Core.Layout;

/// <summary>レイアウト計算用の矩形 (WPF の Rect を Core に持ち込まないため)。</summary>
public readonly record struct LayoutRect(double X, double Y, double Width, double Height);

/// <summary>レイアウト計算用の大きさ。</summary>
public readonly record struct LayoutSize(double Width, double Height);

/// <summary>
/// ペイン分割の矩形と分割線の計算。比率の意味は <see cref="PaneLayout"/> のとおりで、
/// どの比率も全体の幅 (列の分割) または高さ (行の分割) に対する割合。
/// <see cref="Cells"/> はペイン順 (左上のセルで上から下、左から右) に返す。取り込んだ配置
/// (<see cref="PaneLayoutInference"/>) と同じ順序なので、Tablacus と同じ位置に表示される。
/// </summary>
public static class SplitGridMath
{
    public const double MinRatio = 0.1;
    public const double MaxRatio = 0.9;

    /// <summary>同じ向きに並ぶ 2 本の分割線の最小の間隔 (全体に対する割合)。</summary>
    public const double MinGap = 0.1;

    /// <summary>
    /// 各ペインの矩形 (ペイン順)。境界を共有し、重なりも隙間も無い。
    /// ratios の個数が種類と合わないときは既定の比率を使う。
    /// </summary>
    public static IReadOnlyList<LayoutRect> Cells(SplitKind k, double[] ratios, LayoutSize size)
    {
        var r = Normalize(k, ratios);
        double w = Math.Max(0, size.Width), h = Math.Max(0, size.Height);

        LayoutRect Box(double x0, double y0, double x1, double y1) =>
            new(x0 * w, y0 * h, (x1 - x0) * w, (y1 - y0) * h);

        return k switch
        {
            SplitKind.Single => new[] { Box(0, 0, 1, 1) },
            SplitKind.Cols2 => new[] { Box(0, 0, r[0], 1), Box(r[0], 0, 1, 1) },
            SplitKind.Rows2 => new[] { Box(0, 0, 1, r[0]), Box(0, r[0], 1, 1) },
            SplitKind.Grid2x2 => new[]
            {
                Box(0, 0, r[0], r[1]), Box(r[0], 0, 1, r[1]),
                Box(0, r[1], r[0], 1), Box(r[0], r[1], 1, 1),
            },
            SplitKind.Cols3 => new[] { Box(0, 0, r[0], 1), Box(r[0], 0, r[1], 1), Box(r[1], 0, 1, 1) },
            SplitKind.Rows3 => new[] { Box(0, 0, 1, r[0]), Box(0, r[0], 1, r[1]), Box(0, r[1], 1, 1) },
            // [colSplit, rightRowSplit]: 左, 右上, 右下
            SplitKind.Left1Right2 => new[] { Box(0, 0, r[0], 1), Box(r[0], 0, 1, r[1]), Box(r[0], r[1], 1, 1) },
            // [colSplit, leftRowSplit]: 左上, 右, 左下
            SplitKind.Left2Right1 => new[] { Box(0, 0, r[0], r[1]), Box(r[0], 0, 1, 1), Box(0, r[1], r[0], 1) },
            // [rowSplit, bottomColSplit]: 上, 左下, 右下
            SplitKind.Top1Bottom2 => new[] { Box(0, 0, 1, r[0]), Box(0, r[0], r[1], 1), Box(r[1], r[0], 1, 1) },
            // [rowSplit, topColSplit]: 左上, 右上, 下
            SplitKind.Top2Bottom1 => new[] { Box(0, 0, r[1], r[0]), Box(r[1], 0, 1, r[0]), Box(0, r[0], 1, 1) },
            // 2 行 3 列 [c1, c2, rowSplit]
            SplitKind.Grid2x3 => new[]
            {
                Box(0, 0, r[0], r[2]), Box(r[0], 0, r[1], r[2]), Box(r[1], 0, 1, r[2]),
                Box(0, r[2], r[0], 1), Box(r[0], r[2], r[1], 1), Box(r[1], r[2], 1, 1),
            },
            // 3 行 2 列 [r1, r2, colSplit]
            SplitKind.Grid3x2 => new[]
            {
                Box(0, 0, r[2], r[0]), Box(r[2], 0, 1, r[0]),
                Box(0, r[0], r[2], r[1]), Box(r[2], r[0], 1, r[1]),
                Box(0, r[1], r[2], 1), Box(r[2], r[1], 1, 1),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
        };
    }

    /// <summary>
    /// 分割線の一覧。RatioIndex = 動かす比率の添字、Vertical = 縦の線 (列の分割を左右に動かす)。
    /// 添字の順に 1 本ずつ (比率 1 つにつき分割線 1 本)。
    /// </summary>
    public static (int RatioIndex, bool Vertical)[] Splitters(SplitKind k) => k switch
    {
        SplitKind.Single => Array.Empty<(int, bool)>(),
        SplitKind.Cols2 => new[] { (0, true) },
        SplitKind.Rows2 => new[] { (0, false) },
        SplitKind.Grid2x2 or SplitKind.Left1Right2 or SplitKind.Left2Right1 => new[] { (0, true), (1, false) },
        SplitKind.Top1Bottom2 or SplitKind.Top2Bottom1 => new[] { (0, false), (1, true) },
        SplitKind.Cols3 => new[] { (0, true), (1, true) },
        SplitKind.Rows3 => new[] { (0, false), (1, false) },
        SplitKind.Grid2x3 => new[] { (0, true), (1, true), (2, false) },
        SplitKind.Grid3x2 => new[] { (0, false), (1, false), (2, true) },
        _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
    };

    /// <summary>
    /// 各分割線のつかみ領域 (<see cref="Splitters"/> と同じ順)。線の中心が境界に来る、太さ thickness の帯。
    /// 長さは、その線が分けているペインの範囲 (Left1Right2 の行の線なら右の列だけ)。
    /// </summary>
    public static IReadOnlyList<LayoutRect> SplitterBounds(SplitKind k, double[] ratios, LayoutSize size, double thickness)
    {
        var r = Normalize(k, ratios);
        double w = Math.Max(0, size.Width), h = Math.Max(0, size.Height), half = thickness / 2;

        // 縦の線: x = at, y0..y1 (割合)。横の線: y = at, x0..x1 (割合)。
        LayoutRect V(double at, double y0, double y1) => new(at * w - half, y0 * h, thickness, (y1 - y0) * h);
        LayoutRect H(double at, double x0, double x1) => new(x0 * w, at * h - half, (x1 - x0) * w, thickness);

        return k switch
        {
            SplitKind.Single => Array.Empty<LayoutRect>(),
            SplitKind.Cols2 => new[] { V(r[0], 0, 1) },
            SplitKind.Rows2 => new[] { H(r[0], 0, 1) },
            SplitKind.Grid2x2 => new[] { V(r[0], 0, 1), H(r[1], 0, 1) },
            SplitKind.Cols3 => new[] { V(r[0], 0, 1), V(r[1], 0, 1) },
            SplitKind.Rows3 => new[] { H(r[0], 0, 1), H(r[1], 0, 1) },
            SplitKind.Left1Right2 => new[] { V(r[0], 0, 1), H(r[1], r[0], 1) },
            SplitKind.Left2Right1 => new[] { V(r[0], 0, 1), H(r[1], 0, r[0]) },
            SplitKind.Top1Bottom2 => new[] { H(r[0], 0, 1), V(r[1], r[0], 1) },
            SplitKind.Top2Bottom1 => new[] { H(r[0], 0, 1), V(r[1], 0, r[0]) },
            SplitKind.Grid2x3 => new[] { V(r[0], 0, 1), V(r[1], 0, 1), H(r[2], 0, 1) },
            SplitKind.Grid3x2 => new[] { H(r[0], 0, 1), H(r[1], 0, 1), V(r[2], 0, 1) },
            _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
        };
    }

    /// <summary>
    /// ratioIndex の比率を newRatio にした新しい配列を返す (元の配列は変えない)。
    /// 値は <see cref="MinRatio"/>〜<see cref="MaxRatio"/> に収め、同じ向きに並ぶ隣の線とは
    /// <see cref="MinGap"/> 以上離す。NaN・無限大は無視して元の値のまま。
    /// </summary>
    public static double[] WithSplitterMoved(SplitKind k, double[] ratios, int ratioIndex, double newRatio)
    {
        var r = (double[])Normalize(k, ratios).Clone();
        if ((uint)ratioIndex >= (uint)r.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(ratioIndex), ratioIndex, null);
        }
        if (!double.IsFinite(newRatio))
        {
            return r;
        }

        double lo = MinRatio, hi = MaxRatio;
        var (prev, next) = SameAxisNeighbours(k, ratioIndex);
        if (prev >= 0)
        {
            lo = Math.Max(lo, r[prev] + MinGap);
        }
        if (next >= 0)
        {
            hi = Math.Min(hi, r[next] - MinGap);
        }
        r[ratioIndex] = lo <= hi ? Math.Clamp(newRatio, lo, hi) : r[ratioIndex];
        return r;
    }

    /// <summary>同じ向きで手前・奥に並ぶ線の比率の添字 (無ければ -1)。</summary>
    private static (int Prev, int Next) SameAxisNeighbours(SplitKind k, int i) => k switch
    {
        SplitKind.Cols3 or SplitKind.Rows3 or SplitKind.Grid2x3 or SplitKind.Grid3x2 => i switch
        {
            0 => (-1, 1),
            1 => (0, -1),
            _ => (-1, -1),
        },
        _ => (-1, -1),
    };

    private static double[] Normalize(SplitKind k, double[]? ratios)
    {
        var d = PaneLayout.Default(k).Ratios;
        if (ratios is null || ratios.Length != d.Length || ratios.Any(v => !double.IsFinite(v)))
        {
            return d;
        }
        return ratios;
    }
}
