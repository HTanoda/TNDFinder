namespace TndFinder.Core.Layout;

/// <summary>
/// タブの列の 1 つの枠 (表示の順)。<see cref="Left"/> / <see cref="Right"/> は見た目の枠の左右 (間の余白を含まない)、<see cref="Top"/> は行の見分けに使う上端。
/// <see cref="IsMore"/> は「他 N ▾」のボタン (タブではない。手前に線を出さない)。
/// </summary>
public readonly record struct TabCell(double Left, double Right, double Top, bool IsMore = false);

/// <summary>
/// ペインのタブの間の区切り線 (UI 仕様書「ペインのタブ」、Task U-B)。WPF の要素に依存しない。
/// 線を出すのは、同じ行で隣り合う 2 枚のタブの間だけ。次の所には出さない: 選択中のタブの左右 / ホバー中のタブの左右 /
/// 折り返した各行の先頭と末尾 (行の境は組にならない) / 「他 N ▾」の手前 / 設定 <c>tabs.separators</c> がオフ。
/// </summary>
public static class TabSeparatorMath
{
    /// <summary>区切り線を出すときのタブどうしの横の間隔 (線はこの中央)。</summary>
    public const double GapWithLines = 9;

    /// <summary>区切り線を出さないとき (<c>tabs.separators</c> = false) のタブどうしの横の間隔 (0.2.0 の間隔)。</summary>
    public const double GapWithoutLines = 2;

    /// <summary>線の高さ (タブの上下の中央)。</summary>
    public const double LineHeight = 14;

    // 行の見分けと隣り合いの判定の誤差 (文字の幅の小数)
    private const double Tolerance = 0.5;

    /// <summary>タブどうしの横の間隔 (<c>tabs.separators</c> の値から)。</summary>
    public static double Gap(bool separators) => separators ? GapWithLines : GapWithoutLines;

    /// <summary>
    /// 線を出す組: 返す k ごとに、<paramref name="cells"/>[k] と [k + 1] の間に線を 1 本出す (小さい順)。
    /// <paramref name="activeIndex"/> / <paramref name="hoverIndex"/> は選択中・ホバー中の枠の番号 (無ければ -1)。<paramref name="enabled"/> が false なら 1 本も出さない。
    /// </summary>
    public static IReadOnlyList<int> Lines(IReadOnlyList<TabCell> cells, int activeIndex, int hoverIndex, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (!enabled)
        {
            return Array.Empty<int>();
        }
        var result = new List<int>();
        for (var k = 0; k + 1 < cells.Count; k++)
        {
            var left = cells[k];
            var right = cells[k + 1];
            if (left.IsMore || right.IsMore || !SameRow(left, right))
            {
                continue;
            }
            if (k == activeIndex || k + 1 == activeIndex || k == hoverIndex || k + 1 == hoverIndex)
            {
                continue;
            }
            result.Add(k);
        }
        return result;
    }

    /// <summary>線の中心の X (左の枠の右端と右の枠の左端の中央)。</summary>
    public static double CenterX(TabCell left, TabCell right) => (left.Right + right.Left) / 2;

    private static bool SameRow(TabCell left, TabCell right) =>
        Math.Abs(left.Top - right.Top) < Tolerance && right.Left >= left.Right - Tolerance;
}
