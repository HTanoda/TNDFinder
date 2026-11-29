namespace TndFinder.Core.Layout;

/// <summary>
/// ペインの分割の種類と、各分割線の位置 (0〜1)。
/// Ratios の意味: Cols2/Rows2 [split]; Grid2x2 [colSplit, rowSplit]; Cols3/Rows3 [s1, s2];
/// Left1Right2 [colSplit, rightRowSplit]; Left2Right1 [colSplit, leftRowSplit];
/// Top1Bottom2 [rowSplit, bottomColSplit]; Top2Bottom1 [rowSplit, topColSplit];
/// Grid2x3 (2 行 3 列) [c1, c2, rowSplit]; Grid3x2 (3 行 2 列) [r1, r2, colSplit]。
/// ペインの順序は上から下、左から右。
/// </summary>
public sealed class PaneLayout
{
    public SplitKind Kind { get; set; } = SplitKind.Single;
    public double[] Ratios { get; set; } = Array.Empty<double>();

    public static int PaneCount(SplitKind k) => k switch
    {
        SplitKind.Single => 1,
        SplitKind.Cols2 or SplitKind.Rows2 => 2,
        SplitKind.Cols3 or SplitKind.Rows3
            or SplitKind.Left1Right2 or SplitKind.Left2Right1
            or SplitKind.Top1Bottom2 or SplitKind.Top2Bottom1 => 3,
        SplitKind.Grid2x2 => 4,
        SplitKind.Grid2x3 or SplitKind.Grid3x2 => 6,
        _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
    };

    public static PaneLayout Default(SplitKind k)
    {
        const double third = 1.0 / 3;
        const double twoThirds = 2.0 / 3;
        double[] ratios = k switch
        {
            SplitKind.Single => Array.Empty<double>(),
            SplitKind.Cols2 or SplitKind.Rows2 => new[] { 0.5 },
            SplitKind.Grid2x2
                or SplitKind.Left1Right2 or SplitKind.Left2Right1
                or SplitKind.Top1Bottom2 or SplitKind.Top2Bottom1 => new[] { 0.5, 0.5 },
            SplitKind.Cols3 or SplitKind.Rows3 => new[] { third, twoThirds },
            SplitKind.Grid2x3 or SplitKind.Grid3x2 => new[] { third, twoThirds, 0.5 },
            _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
        };
        return new PaneLayout { Kind = k, Ratios = ratios };
    }
}
