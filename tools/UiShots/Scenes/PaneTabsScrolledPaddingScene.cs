using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// pane-tabs-scrolled-padding (最終レビュー C の 1、FC1): 行の上限なし (<c>tabs.maxRows</c> = 0) でタブの列を 1 行以上送ったとき、
/// タブの列の上の余白・下の余白・縦のスクロールバー (出ていれば) を押しても、見えていない行のタブに当たらない (余白のまま)。
/// 本物のマウスの当たりと同じ要素を、見た目の木の当たり判定 (入力ではない) で求め、製品の入口 (<see cref="TabStrip.HitTabAt"/>・
/// <see cref="TabStrip.LeftDownCore"/>・<see cref="TabStrip.StripMouseDownCore"/>) に点と一緒に渡す (マウスは動かさない)。
/// あわせて、縦のスクロールバーが自分の列を取るのか、中身に重なるのかを測って info に出す (TabStrip.xaml のコメントの確認)。
/// </summary>
internal sealed class PaneTabsScrolledPaddingScene : IScene
{
    public string Name => "pane-tabs-scrolled-padding";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        var pane = setup.Pane;
        try
        {
            setup.SetMaxRows(0);
            var scroller = (ScrollViewer)strip.FindName("Scroller")!;
            var surface = (FrameworkElement)strip.FindName("Surface")!;
            scroller.ScrollToVerticalOffset(28 * 2);
            Ui.WaitFor(300);
            if (!Isolation.Check(scroller.VerticalOffset > 28 && scroller.ScrollableHeight > 0,
                    $"行の上限 0 で、タブの列を 2 行送った (送り {scroller.VerticalOffset:0.##} / 送れる {scroller.ScrollableHeight:0.##})"))
            {
                return;
            }

            // スクロールバーは自分の列を取るか、中身に重なるか (中身の表示の幅 + バーの幅 と ScrollViewer の幅)
            var presenter = Descendants<ScrollContentPresenter>(scroller).First();
            var bar = Descendants<ScrollBar>(scroller).FirstOrDefault(b => b.Orientation == Orientation.Vertical && b.IsVisible);
            var barLeft = bar is null ? double.NaN : bar.TransformToAncestor(scroller).Transform(new Point(0, 0)).X;
            var presenterRight = presenter.TransformToAncestor(scroller).Transform(new Point(presenter.ActualWidth, 0)).X;
            Console.WriteLine($"  info 縦のスクロールバー: {(bar is null ? "出ていない" : $"左端 {barLeft:0.##}、幅 {bar.ActualWidth:0.##}")}、中身の表示の右端 {presenterRight:0.##}、" +
                              $"ScrollViewer の幅 {scroller.ActualWidth:0.##} → {(bar is null ? "-" : presenterRight <= barLeft + 0.5 ? "自分の列を取る (中身と重ならない)" : "中身に重なる")}");

            var shown = setup.Shown().Where(s => s.Rect.Height > 0).ToList();
            var visibleTop = shown.Where(s => s.Rect.Top >= -0.5).Min(s => s.Rect.Top);
            var firstVisible = shown.First(s => Math.Abs(s.Rect.Top - visibleTop) < 0.5);
            // Shown の枠はスクロールする所の基準 (つかむ印の列の外)。押す点はタブの列の基準なので、移して使う
            var x = scroller.TranslatePoint(new Point(firstVisible.Rect.Left + firstVisible.Rect.Width / 2, 0), strip).X;
            var points = new List<(string What, Point InStrip)>
            {
                ("上の余白 (タブの列の上端から 2)", new Point(x, 2)),
                ("下の余白 (タブの列の下端から 2)", new Point(x, strip.ActualHeight - 2)),
            };
            if (bar is not null)
            {
                points.Add(("縦のスクロールバーの真ん中", bar.TranslatePoint(new Point(bar.ActualWidth / 2, bar.ActualHeight / 2), strip)));
            }
            foreach (var (what, inStrip) in points)
            {
                var hit = strip.InputHitTest(inStrip) as DependencyObject;
                var inSurface = strip.TranslatePoint(inStrip, surface);
                var underSurface = hit is not null && (ReferenceEquals(hit, surface) || surface.IsAncestorOf(hit));
                Console.WriteLine($"  info {what}: 当たった要素 {hit?.GetType().Name ?? "なし"} {(hit as FrameworkElement)?.Name}、Surface の中 {underSurface}、Surface 基準の点 ({inSurface.X:0.##}, {inSurface.Y:0.##})");
                var (tab, _) = strip.HitTabAt(hit, inSurface);
                Isolation.Check(tab is null, $"{what}: 当たりは余白 (見えていない行のタブに当たらない。当たり {tab?.Title ?? "余白"})");

                var active = pane.ActiveTab;
                strip.LeftDownCore(hit, inSurface, inStrip);
                strip.CancelDrag();
                var afterLeft = pane.ActiveTab;
                // 中クリック: 余白なら「閉じたタブを戻す」(戻すタブがあれば 1 つ増える) で、今あるタブはどれも閉じない
                var before = pane.Tabs.ToList();
                strip.StripMouseDownCore(hit, inSurface, MouseButton.Middle, 1);
                Ui.WaitFor(200);
                var closed = before.Where(t => !pane.Tabs.Contains(t)).Select(t => t.Title).ToList();
                Isolation.Check(ReferenceEquals(afterLeft, active) && closed.Count == 0,
                    $"{what}: 左クリックでタブは切り替わらず ({active?.Title} → {afterLeft?.Title})、中クリックで閉じたタブ {(closed.Count == 0 ? "なし" : string.Join(", ", closed))}");
            }
            context.Shoot();
        }
        finally
        {
            // 行の上限は TabsOverflowSetup の後始末が元に戻す
            strip.CancelDrag();
        }
    }
}
