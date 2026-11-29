using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TndFinder.App.Controls;
using TndFinder.Core.Layout;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-tabs-list-fit (feedback-3 Task 2 の修正 S1): 上にも下にも入らない「他 N ▾」の一覧 (高さを詰める配置)。窓の中身の高さを 260 下げて
/// (左上は動かさないので画面外のまま。最後に戻して (c) を確かめ直す)、右下のペインで開く。
/// 主張: 配置が落ち着く (待っている間に層の測定・配置の回数が増え続けない、窓の LayoutUpdated が来る)、一覧は使える高さに詰めて窓の中、行は中でスクロールする、
/// 基準が動いたら置き直す (行の上限を 3 → 2 にして「他 N ▾」を上へ動かす)、窓の大きさの変更で閉じる。
/// 修正前のコードは、配置の中で中身を別の制約で測り直すので、そのたびに層の測定が無効になり、測定と配置が止まらない (回数が増え続け、LayoutUpdated が来ない)。
/// </summary>
internal sealed class OverlayTabsListFitScene : IScene
{
    private const double Lower = 260;

    public string Name => "overlay-tabs-list-fit";

    public void Run(SceneContext context)
    {
        var window = context.Window;
        var group = context.Main.ActiveGroup!;
        if (!Isolation.Check(group.Panes.Count == 4, $"今の親タブは 4 分割 ({group.Panes.Count} ペイン)"))
        {
            return;
        }
        window.Height -= Lower;
        Ui.WaitFor(400);
        Isolation.CheckOffScreen(window, "窓の中身の高さを下げたあと");
        try
        {
            using var setup = new TabsOverflowSetup(context, paneIndex: 3);
            Run(context, setup);
        }
        finally
        {
            window.Height += Lower;
            Ui.WaitFor(400);
            Isolation.CheckOffScreen(window, "窓の中身の高さを戻したあと");
        }
    }

    private static void Run(SceneContext context, TabsOverflowSetup setup)
    {
        var window = context.Window;
        var root = Root(context);
        var host = Host(window);
        var strip = setup.Strip;
        var list = setup.Pane.TabList;
        var view = strip.OverflowListControl;
        var focused = new List<TextBox>();
        var updates = 0;
        void OnUpdated(object? sender, EventArgs e) => updates++;
        strip.PopupOpenOverride = null;
        view.FocusBoxOverride = focused.Add;
        window.LayoutUpdated += OnUpdated;
        try
        {
            strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            // 先に、ディスパッチャーが暇になれるかを打ち切り付きで見る (配置が終わらないと Ui.Pump が戻らない)
            var idle = Ui.IdleWithin(3000);
            var passes = (host.MeasurePasses, host.ArrangePasses);
            if (!Isolation.Check(idle, $"一覧を開いて 3 秒以内にディスパッチャーが暇になる (ApplicationIdle まで行き着く。層の測定 {passes.MeasurePasses} 回・配置 {passes.ArrangePasses} 回)"))
            {
                // 繰り返しを止める (閉じれば中身を測らない)
                list.Dismiss();
                Ui.IdleWithin(3000);
                return;
            }
            Ui.WaitFor(500);
            var m1 = host.MeasurePasses;
            var a1 = host.ArrangePasses;
            updates = 0;
            Ui.WaitFor(500);
            var m2 = host.MeasurePasses;
            var a2 = host.ArrangePasses;
            Isolation.Check(list.IsOpen && host.IsShowing(view) && m2 == m1 && a2 == a1,
                $"詰める配置が落ち着く: 0.5 秒待つ間に層の測定 {m2 - m1} 回・配置 {a2 - a1} 回 (どちらも 0)、開いてからの合計 測定 {m2}・配置 {a2}");
            // 何かを無効にして配置を 1 回走らせ、窓の LayoutUpdated が来る (配置が終わる) ことを見る
            updates = 0;
            root.InvalidateArrange();
            Ui.WaitFor(300);
            Isolation.Check(updates > 0, $"配置が終わり、窓の LayoutUpdated が来る ({updates} 回)");

            var more = RectIn(strip.MoreButton, host);
            var spot = host.LastSpot;
            var box = host.ContentRect;
            var scroller = (ScrollViewer)view.FindName("RowsScroller")!;
            var below = host.ActualHeight - (more.Bottom + 2);
            var above = more.Top - 2;
            Console.WriteLine($"  info 「他 N ▾」{Describe(more)}、下の余り {below:0.##}、上の余り {above:0.##}、一覧 {Describe(box)}、使える高さ {spot.MaxHeight:0.##}");
            // 詰めた高さは使える高さ以下で、その 1 DIP 以内 (中の配置の丸めの分だけ短くなりうる)
            Isolation.Check(below < 420 && above < 420 && box.Height <= spot.MaxHeight + 0.01 && box.Height > spot.MaxHeight - 1
                    && Math.Abs(spot.MaxHeight - Math.Max(above, below)) < 0.01
                    && Inside(box, host) && Math.Abs(view.ActualHeight - box.Height) < 0.51 && scroller.ScrollableHeight > 0,
                $"上にも下にも入らない (上 {above:0.##}・下 {below:0.##} < 420): 広いほうに置いて高さを {box.Height:0.##} に詰め (使える高さ {spot.MaxHeight:0.##})、窓の中、" +
                $"面の高さ {view.ActualHeight:0.##}、行は中でスクロールする ({scroller.ScrollableHeight:0.##})");
            context.Shoot();

            // 基準が動いたら置き直す: 行の上限を 2 にして「他 N ▾」を上へ動かす (一覧は開いたまま)
            setup.SetMaxRows(2);
            Ui.WaitFor(300);
            var moved = RectIn(strip.MoreButton, host);
            var box2 = host.ContentRect;
            var spot2 = host.LastSpot;
            Isolation.Check(host.IsShowing(view) && Math.Abs(moved.Top - more.Top) > 1 && Math.Abs(box2.Right - moved.Right) < Px(window)
                    && (spot2.Above ? box2.Bottom <= moved.Top - 2 + Px(window) : Math.Abs(box2.Top - (moved.Bottom + 2)) < Px(window)) && Inside(box2, host),
                $"「他 N ▾」が動いた ({more.Top:0.##} → {moved.Top:0.##}): 一覧は置き直された ({Describe(box)} → {Describe(box2)}、上 {spot2.Above})");
            var m3 = host.MeasurePasses;
            Ui.WaitFor(500);
            Isolation.Check(host.MeasurePasses == m3, $"置き直したあとも落ち着く (0.5 秒で測定 {host.MeasurePasses - m3} 回)");

            // 窓の大きさの変更で閉じる (この配置でも SizeChanged が届く)
            NudgeWindowSize(window);
            CheckClosed(host, view, OverlayCloseReason.WindowResized, "詰めた配置から、窓の大きさの変更");
        }
        finally
        {
            window.LayoutUpdated -= OnUpdated;
            list.Dismiss();
            view.FocusBoxOverride = null;
            setup.SetMaxRows(3);
        }
    }
}
