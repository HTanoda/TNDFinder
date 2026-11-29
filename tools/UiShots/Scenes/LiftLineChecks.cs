using System.Windows;
using System.Windows.Media;
using TndFinder.App.Controls;

namespace UiShots.Scenes;

/// <summary>
/// 持ち上げの層の挿入位置の線 (0.2.3 最終の直し F1) の主張。子タブの場面 (tab-drag-lift・tab-drag-drop-zones) と親タブの場面 (group-drag) が使う。
/// 帯の線 (TabStrip の DropIndicator / GroupBar の DropLine) は帯の中にあって写しの下になるので、層が同じ線を写しより上に描く。
/// </summary>
internal static class LiftLineChecks
{
    /// <summary>
    /// 帯の線 <paramref name="stripLine"/> が出ているとき: (1) 層の線も出ていて、窓の中の枠が帯の線と同じ (0.5 px 以内)、層の見た目の子の順で写しより後。
    /// (2) 線の中央への窓のヒット テストは、層の線にも写しにも当たらない。呼ぶ前に配置を済ませておく (帯の線の枠は配置のあとの値で測る)。
    /// </summary>
    public static void OnTop(Window window, DragLiftLayer layer, FrameworkElement stripLine, string label)
    {
        var strip = stripLine.TransformToAncestor(window).TransformBounds(new Rect(stripLine.RenderSize));
        var shown = layer.DropLineBounds;
        var same = layer.IsDropLineShown && !shown.IsEmpty
            && Math.Abs(shown.X - strip.X) < 0.5 && Math.Abs(shown.Y - strip.Y) < 0.5
            && Math.Abs(shown.Width - strip.Width) < 0.5 && Math.Abs(shown.Height - strip.Height) < 0.5;
        int copyAt = -1, lineAt = -1;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(layer); i++)
        {
            var child = VisualTreeHelper.GetChild(layer, i);
            if (ReferenceEquals(child, layer.Copy))
            {
                copyAt = i;
            }
            if (ReferenceEquals(child, layer.DropLine))
            {
                lineAt = i;
            }
        }
        Isolation.Check(stripLine.IsVisible && same && copyAt >= 0 && lineAt > copyAt,
            $"{label}: 帯の線 ({Describe(strip)}、見える {stripLine.IsVisible}) と同じ所に層の線が出ている ({(layer.IsDropLineShown ? Describe(shown) : "出ていない")})、" +
            $"層の見た目の子の順で写し {copyAt} 番目 < 線 {lineAt} 番目 (線が写しより上)");

        var center = new Point(strip.X + strip.Width / 2, strip.Y + strip.Height / 2);
        var hit = VisualTreeHelper.HitTest(window, center)?.VisualHit;
        var onLayer = hit is not null && (ReferenceEquals(hit, layer.DropLine) || ReferenceEquals(hit, layer.Copy) || ReferenceEquals(hit, layer) || layer.IsAncestorOf(hit));
        Isolation.Check(!onLayer, $"{label}: 線の中央 ({center.X:0.#}, {center.Y:0.#}) への窓のヒット テストは層の線にも写しにも当たらない (当たったのは {hit?.GetType().Name ?? "なし"})");
    }

    /// <summary>層の線が出ていない (枠の場合・取りやめの場合)。</summary>
    public static void None(DragLiftLayer layer, string label) =>
        Isolation.Check(!layer.IsDropLineShown && layer.DropLineBounds.IsEmpty, $"{label}: 層の線は出ていない ({(layer.IsDropLineShown ? Describe(layer.DropLineBounds) : "なし")})");

    private static string Describe(Rect r) => $"({r.X:0.##}, {r.Y:0.##}) {r.Width:0.##}×{r.Height:0.##}";
}
