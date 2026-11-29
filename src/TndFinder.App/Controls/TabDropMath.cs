using System.Windows;
using TndFinder.Core.Layout;

namespace TndFinder.App.Controls;

/// <summary>
/// 折り返したタブの並べ替えの計算の、WPF の Rect / Point の入り口 (計算そのものは Core の <see cref="DropLineMath"/>。単体テストはそちら)。
/// 隙間は呼ぶ側の項目の間隔: タブバーは並べるパネルの <see cref="TabRowPanel.ItemGap"/> (<c>tabs.separators</c> で 9 か 2)、お気に入りバーは <see cref="DefaultGap"/>。
/// </summary>
internal static class TabDropMath
{
    /// <summary>お気に入りバーの項目の間の隙間 (FavoritesBar.xaml の ItemRoot の右余白 2)。gap を渡さない呼び出しの既定。</summary>
    public const double DefaultGap = DropLineMath.DefaultGap;

    /// <summary>線の幅。TabStrip.xaml と FavoritesBar.xaml の DropIndicator の Width と同じ値にする。</summary>
    public const double IndicatorWidth = DropLineMath.IndicatorWidth;

    /// <summary>マウスの位置 p での挿入位置 (<see cref="DropLineMath.Hit"/> の Index)。</summary>
    public static int InsertIndex(IReadOnlyList<Rect> rects, Point p) => Hit(rects, p).Index;

    /// <summary><see cref="DropLineMath.Hit"/>。</summary>
    public static (int Index, int Anchor, bool After) Hit(IReadOnlyList<Rect> rects, Point p) => DropLineMath.Hit(Convert(rects), p.X, p.Y);

    /// <summary><see cref="DropLineMath.IndicatorAt"/>。</summary>
    public static (double X, double Top, double Height) IndicatorAt(IReadOnlyList<Rect> rects, int anchor, bool after, double gap = DefaultGap) =>
        DropLineMath.IndicatorAt(Convert(rects), anchor, after, gap);

    /// <summary><see cref="DropLineMath.IndicatorFor"/>。</summary>
    public static (double X, double Top, double Height) IndicatorFor(IReadOnlyList<Rect> rects, int index, double gap = DefaultGap) =>
        DropLineMath.IndicatorFor(Convert(rects), index, gap);

    private static LayoutRect[] Convert(IReadOnlyList<Rect> rects)
    {
        var result = new LayoutRect[rects.Count];
        for (var i = 0; i < rects.Count; i++)
        {
            var r = rects[i];
            result[i] = r.IsEmpty ? default : new LayoutRect(r.X, r.Y, r.Width, r.Height);
        }
        return result;
    }
}
