using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TndFinder.App.Controls;
using TndFinder.Core.Layout;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-tabs-list-edge (feedback-3 H10): 右下のペイン (窓の右端と下端に接する) の「他 N ▾」で一覧を開く。下に入らないので、
/// 位置の計算 (<see cref="OverlayPlacement.Place"/>) の規則どおりに上へ返す (入らなければ広いほうに置いて高さを詰める)。一覧は窓の中に収まり、
/// 右端は「他 N ▾」の右端にそろう。高さを詰めたときは、一覧の中で行がスクロールする (面の高さは使える高さ以下)。
/// </summary>
internal sealed class OverlayTabsListEdgeScene : IScene
{
    public string Name => "overlay-tabs-list-edge";

    public void Run(SceneContext context)
    {
        var group = context.Main.ActiveGroup!;
        if (!Isolation.Check(group.Panes.Count == 4, $"今の親タブは 4 分割 ({group.Panes.Count} ペイン)"))
        {
            return;
        }
        using var setup = new TabsOverflowSetup(context, paneIndex: 3);
        var window = context.Window;
        var root = Root(context);
        var host = Host(window);
        var strip = setup.Strip;
        var list = setup.Pane.TabList;
        var view = strip.OverflowListControl;
        var focused = new List<TextBox>();
        strip.PopupOpenOverride = null;
        view.FocusBoxOverride = focused.Add;
        try
        {
            strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
            var more = RectIn(strip.MoreButton, host);
            var box = host.ContentRect;
            var spot = host.LastSpot;
            var below = host.ActualHeight - (more.Bottom + 2);
            var above = more.Top - 2;
            Console.WriteLine($"  info 右下のペインの「他 N ▾」{Describe(more)}、下の余り {below:0.##}、上の余り {above:0.##}、一覧 {Describe(box)}、上へ返した {spot.Above}");
            Isolation.Check(list.IsOpen && host.IsShowing(view) && focused.Count == 1, "右下のペインで一覧が重ね層に出た (絞り込みの入力へのフォーカスは差し込み口)");
            var px = Px(window);
            Isolation.Check(below < 420 && spot.Above == (above > below) && Inside(box, host) && Math.Abs(box.Right - more.Right) < px
                    && box.Height <= spot.MaxHeight + 0.01
                    && (spot.Above ? Math.Abs(box.Bottom - (more.Top - 2)) < px || Math.Abs(box.Top) < px : Math.Abs(box.Top - (more.Bottom + 2)) < px),
                $"下に入らない (下の余り {below:0.##} < 420): 広いほう ({(spot.Above ? "上" : "下")}) に置き、窓の中に収まり、右端は「他 N ▾」にそろう (一覧 {Describe(box)}、使える高さ {spot.MaxHeight:0.##})");
            var scroller = (ScrollViewer)view.FindName("RowsScroller")!;
            Isolation.Check(scroller.ScrollableHeight > 0 && view.ActualHeight <= spot.MaxHeight + 0.01,
                $"一覧の行は中でスクロールする (スクロールできる高さ {scroller.ScrollableHeight:0.##}、面の高さ {view.ActualHeight:0.##} ≤ {spot.MaxHeight:0.##})");
            context.Shoot();
            context.ShootRegion(Around(box, root), 2, "box");

            // 修正 S8: 絞り込みで行が減って下にも入るようになっても、閉じるまで上のまま、上端も同じ (打っている欄が動かない)
            list.FilterText = "abc";
            Ui.WaitFor(300);
            var filtered = host.ContentRect;
            Isolation.Check(list.Rows.Count == 5 && host.LastSpot.Above && Math.Abs(filtered.Top - box.Top) < 0.01 && filtered.Height < box.Height && Inside(filtered, host),
                $"上へ返した一覧を絞り込んで 5 行にしても、上のまま・上端は同じ (上端 {box.Top:0.##} → {filtered.Top:0.##}、高さ {box.Height:0.##} → {filtered.Height:0.##}、上 {host.LastSpot.Above})");
            list.FilterText = "";
            Ui.WaitFor(200);
            host.PressOutside();
            Ui.WaitFor(200);
            CheckClosed(host, view, OverlayCloseReason.OutsidePress, "右下のペインの一覧を外側の押下で閉じた");
        }
        finally
        {
            list.Dismiss();
            view.FocusBoxOverride = null;
        }
    }
}
