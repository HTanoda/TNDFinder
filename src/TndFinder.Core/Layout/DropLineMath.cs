namespace TndFinder.Core.Layout;

/// <summary>
/// 折り返した項目 (ペインのタブ・お気に入りバー) の並べ替えの計算 (WPF の要素に依存しない。App の <c>TabDropMath</c> が WPF の Rect から呼ぶ)。
/// rects は各項目の見た目の枠 (左上から行優先の並び)。行は枠の上端で見分ける。線は隣り合う 2 つの枠の隙間 (gap) の中央に置く。
/// 隙間は呼ぶ側の項目の間隔: ペインのタブは <see cref="TabSeparatorMath.Gap"/> (区切り線ありで 9、なしで 2)、お気に入りバーは <see cref="DefaultGap"/>。
/// </summary>
public static class DropLineMath
{
    /// <summary>お気に入りバーの項目の間の隙間 (FavoritesBar.xaml の ItemRoot の右余白 2)。gap を渡さない呼び出しの既定。</summary>
    public const double DefaultGap = 2;

    /// <summary>線の幅。TabStrip.xaml と FavoritesBar.xaml の DropIndicator の Width と同じ値にする。</summary>
    public const double IndicatorWidth = 2;

    /// <summary>
    /// マウスの位置 (px, py) での挿入位置 (移動前の並びで、この位置の項目の前に入る。末尾なら rects.Count) と、線の置き場所。
    /// 行は py を含む行 (上より上なら最初の行、下より下なら最後の行)。行の中では各項目の中央より左なら、その項目の前。
    /// 行の末尾 (最後の項目の中央より右) を指したときは、次の行の先頭ではなく、その行の最後の項目の右に線を出す (After = true、Anchor = その項目)。
    /// </summary>
    public static (int Index, int Anchor, bool After) Hit(IReadOnlyList<LayoutRect> rects, double px, double py)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (rects.Count == 0)
        {
            return (0, -1, false);
        }
        var rows = Rows(rects);
        var row = rows[^1];
        foreach (var r in rows)
        {
            if (py < rects[r[0]].Y + rects[r[0]].Height)
            {
                row = r;
                break;
            }
        }
        foreach (var i in row)
        {
            var rect = rects[i];
            if (px < rect.X + rect.Width / 2)
            {
                return (i, i, false);
            }
        }
        return (row[^1] + 1, row[^1], true);
    }

    /// <summary>Hit の Anchor / After から線の位置 (左端 X、上端、高さ) を出す。</summary>
    public static (double X, double Top, double Height) IndicatorAt(IReadOnlyList<LayoutRect> rects, int anchor, bool after, double gap = DefaultGap)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (anchor < 0 || anchor >= rects.Count)
        {
            return (0, 0, 0);
        }
        var r = rects[anchor];
        return (after ? After(r, gap) : Before(r, gap), r.Y, r.Height);
    }

    /// <summary>挿入位置 index を示す線の位置 (左端 X、上端、高さ)。行の先頭ならその項目の左、末尾なら前の項目の右。</summary>
    public static (double X, double Top, double Height) IndicatorFor(IReadOnlyList<LayoutRect> rects, int index, double gap = DefaultGap)
    {
        ArgumentNullException.ThrowIfNull(rects);
        if (rects.Count == 0)
        {
            return (0, 0, 0);
        }
        if (index >= rects.Count)
        {
            var last = rects[^1];
            return (After(last, gap), last.Y, last.Height);
        }
        var r = rects[Math.Max(0, index)];
        return (Before(r, gap), r.Y, r.Height);
    }

    // 枠の左の隙間の中央 / 右の隙間の中央に、幅 IndicatorWidth の線を置く (gap 2 なら隙間をちょうど埋める)
    private static double Before(LayoutRect r, double gap) => r.X - (gap + IndicatorWidth) / 2;

    private static double After(LayoutRect r, double gap) => r.X + r.Width + (gap - IndicatorWidth) / 2;

    private static List<List<int>> Rows(IReadOnlyList<LayoutRect> rects)
    {
        var rows = new List<List<int>>();
        double? top = null;
        for (var i = 0; i < rects.Count; i++)
        {
            if (top is null || Math.Abs(rects[i].Y - top.Value) > 0.5)
            {
                rows.Add(new List<int>());
                top = rects[i].Y;
            }
            rows[^1].Add(i);
        }
        return rows;
    }
}
