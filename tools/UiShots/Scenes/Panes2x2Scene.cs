using System.Windows;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.Core.Layout;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// panes-2x2: 4 つのペインのカード (ui-refresh Task 5、設計書 5.5)。カードの箱の間 6 (= SplitGrid.SplitterThickness) と、本体の上・右・下の余白 7
/// (どちらも見える枠 (Stroke) の位置で 8 になるように、見えない外の輪の分を引いた値)、ペインの間の画素がすべて Base (分割線の線を描かない)、
/// どのペインも不透明度 1、アクティブなペインだけ Accent の縁。
/// </summary>
internal sealed class Panes2x2Scene : IScene
{
    public string Name => "panes-2x2";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var root = Root(context);
        var group = main.ActiveGroup!;
        Isolation.Check(group.Panes.Count == 4, $"ペインが 4 つ ({group.Panes.Count})");
        var views = group.Panes.Select(p => ViewOf(context, p)).ToList();
        var cards = views.Select(Card).ToList();
        Rect Box(FrameworkElement c) => new(Offset(c, root), c.RenderSize);
        var tl = Box(cards[0]);
        var tr = Box(cards[1]);
        var bl = Box(cards[2]);
        var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
        var outerDip = CardEdgeMath.EdgePx(scale).OuterPx / scale;

        var gapH = tr.Left - tl.Right;
        var gapV = bl.Top - tl.Bottom;
        Isolation.Check(Math.Abs(gapH - SplitGrid.SplitterThickness) < 0.01 && Math.Abs(gapV - SplitGrid.SplitterThickness) < 0.01,
            $"カードの箱の間 {SplitGrid.SplitterThickness} (横 {gapH:0.##}、縦 {gapV:0.##})。見える枠の間 {gapH + 2 * outerDip:0.##}");
        // 上の余白の基準は、本体の上の行 = 窓の上のアドレスの行の下端 (R09。お気に入りバーは、この場面では出ていない)
        var topRow = AddressRows.TopRow(context.Window);
        var status = (FrameworkElement)context.Window.FindName("StatusBarRow")!;
        var right = root.ActualWidth - tr.Right;
        var bottom = Offset(status, root).Y - Box(cards[3]).Bottom;
        var top = tl.Top - (Offset(topRow, root).Y + topRow.ActualHeight);
        Isolation.Check(Math.Abs(right - 7) < 0.01 && Math.Abs(bottom - 7) < 0.01 && Math.Abs(top - 7) < 0.01,
            $"本体の余白 上 {top:0.##}・右 {right:0.##}・下 {bottom:0.##} (どれも 7。見える枠まで {7 + outerDip:0.##})");
        Isolation.Check(views.All(v => v.Opacity == 1), "どのペインも不透明度 1 (薄くしない)");

        Console.WriteLine($"  info 画素を読むときの倍率 {scale:0.##}");
        var bmp = Ui.RenderWindowContent(context.Window, scale);
        // ペインの間 (左上と右上のカードの箱の間 6、上下の中央の高さ) の画素はすべて Base
        var baseColor = ColorOf("Tnd.Base");
        var y = (int)Math.Round((tl.Top + tl.Height / 2) * scale);
        var xs = Enumerable.Range((int)Math.Ceiling(tl.Right * scale), Math.Max(0, (int)Math.Floor(tr.Left * scale) - (int)Math.Ceiling(tl.Right * scale))).ToList();
        var notBase = xs.Where(x => Ui.PixelAt(bmp, x, y) != baseColor).Select(x => $"{x}:#{Ui.PixelAt(bmp, x, y):X6}").ToList();
        Isolation.Check(xs.Count > 0 && notBase.Count == 0, $"ペインの間の {xs.Count} 列がすべて Base (分割線の線なし)" + (notBase.Count == 0 ? "" : ": " + string.Join(" ", notBase)));
        for (var i = 0; i < views.Count; i++)
        {
            var label = $"ペイン {i + 1}{(group.Panes[i].IsActive ? " (アクティブ)" : "")}";
            // 一覧の高さの中央で読む (R09: アドレスの行の位置に頼らない)
            var list = ListChecks.FileListOf(views[i]);
            CheckEdge(bmp, root, views[i], Offset(list, views[i]).Y + list.ActualHeight / 2, group.Panes[i].IsActive, scale, label, out _);
        }
        context.Shoot();
    }
}
