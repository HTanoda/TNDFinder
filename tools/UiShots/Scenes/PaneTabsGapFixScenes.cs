using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// pane-tabs-drop-row-end (Task U-B の修正 W1): 1 行目をちょうど埋めた並び (タブの列の幅を、1 行目の最後のタブの右端 + 左右の余白 16 にする) で、
/// 1 行目の末尾に落とすときの並べ替えの線 (<see cref="TabStrip.ShowDropLine"/> を直接呼ぶ) が、線を描く面 (<c>Surface</c>。ScrollViewer の中身で、外は切り取られる)
/// の中にあることを主張する。間 9 (区切り線あり) と間 2 (オフ) の両方。修正前は線の左端 = タブの右端 + (間 − 2) / 2 が面の右端以上になり、線が切り取られて見えない。
/// タブの列の幅は場面の間だけ固定し、最後に外す。
/// </summary>
internal sealed class PaneTabsDropRowEndScene : IScene
{
    public string Name => "pane-tabs-drop-row-end";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        try
        {
            foreach (var on in new[] { true, false })
            {
                SeparatorChecks.ApplySeparators(context.Window, main, on);
                strip.ClearValue(FrameworkElement.WidthProperty);
                strip.UpdateLayout();
                CheckRowEnd(context, setup, on ? "間 9" : "間 2", on ? "on" : "off");
            }
        }
        finally
        {
            strip.HideDropLine();
            strip.ClearValue(FrameworkElement.WidthProperty);
            SeparatorChecks.ApplySeparators(context.Window, main, on: true);
        }
    }

    private static void CheckRowEnd(SceneContext context, TabsOverflowSetup setup, string label, string part)
    {
        var strip = setup.Strip;
        var panel = setup.Panel;
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        // 1 行目の最後のタブの右端 (パネルの基準) で、タブの列の幅を決める: 使える幅 = その右端 (1 行目がちょうど埋まる。次のタブは前から入らなかった)
        var shown = SeparatorChecks.Shown(strip);
        var firstTop = SeparatorChecks.In(shown[0].Root, panel).Top;
        var row1 = shown.Where(s => Math.Abs(SeparatorChecks.In(s.Root, panel).Top - firstTop) < 0.5).ToList();
        var rowRight = SeparatorChecks.In(row1[^1].Root, panel).Right;
        // 幅を決めるのはスクロールする所 (左右の余白 8 + 8)。つかむ印の列 (出ていれば その幅) はその外なので、タブの列の幅との差を足す
        strip.Width = rowRight + 16 + (strip.ActualWidth - PaneChecks.Scroller(strip).ActualWidth);
        strip.UpdateLayout();
        Ui.WaitFor(200);
        var (rects, real) = strip.VisibleTabRects();
        var rowEnd = rects.Where(r => Math.Abs(r.Top - rects[0].Top) < 0.5).Select((r, i) => (r, i)).Last();
        var fullOk = Math.Abs(rowEnd.r.Right - surface.ActualWidth) < 0.01 && rowEnd.i == row1.Count - 1;
        if (!Isolation.Check(fullOk,
                $"{label}: 1 行目がちょうど埋まる (最後のタブの右端 {rowEnd.r.Right:0.##} / 線を描く面の幅 {surface.ActualWidth:0.##}、1 行目 {rowEnd.i + 1} 枚 / 前 {row1.Count} 枚)"))
        {
            return;
        }
        var index = strip.ShowDropLine(new Point(rowEnd.r.Right - 3, rowEnd.r.Top + 13), pinnedTab: false);
        var line = (FrameworkElement)strip.FindName("DropIndicator")!;
        var left = Canvas.GetLeft(line);
        Isolation.Check(index == real[rowEnd.i] + 1 && strip.IsDropLineVisible && left >= -0.01 && left + line.Width <= surface.ActualWidth + 0.01,
            $"{label}: 1 行目の末尾に落とす線 ({index} 番の前) は線を描く面の中 (線 {left:0.##}〜{left + line.Width:0.##} / 面の幅 {surface.ActualWidth:0.##}、間 {strip.TabGap})");
        var at = Offset(strip, Root(context));
        context.ShootRegion(new Rect(at.X + strip.ActualWidth - 140, at.Y, 140, 40), 4, part);
        strip.HideDropLine();
    }
}

/// <summary>
/// pane-tabs-more-next-row (Task U-B の修正 W4): タブの列の幅を少しずつ狭めて、上限 3 行の最後の行に 1 枚も入らない並び (2 行のタブ + 「他 N ▾」) を探し、
/// 「他 N ▾」が前の行の右へはみ出さず、次の行の先頭 (列の左から 8) に出て、列の中に収まることを主張する。幅は最後に外す。
/// </summary>
internal sealed class PaneTabsMoreNextRowScene : IScene
{
    public string Name => "pane-tabs-more-next-row";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        var panel = setup.Panel;
        var more = strip.MoreButton;
        try
        {
            double found = -1;
            for (var w = 420.0; w >= 120; w -= 1)
            {
                strip.Width = w;
                strip.UpdateLayout();
                // 「他 N ▾」が出ているのにタブの行が上限 3 に届かない = 最後の行に 1 枚も入らなかった
                if (panel.IsMoreShown && TabsOverflowSetup.Rows(setup.Shown()) < 3)
                {
                    found = w;
                    break;
                }
            }
            if (!Isolation.Check(found > 0, $"最後の行に 1 枚も入らない並びを作れた (タブの列の幅 {found})"))
            {
                return;
            }
            Ui.WaitFor(200);
            var shownNow = setup.Shown();
            var lastTop = shownNow.Max(s => s.Rect.Top);
            var rows = TabsOverflowSetup.Rows(shownNow);
            // 位置の決まりは、スクロールする所の中の物 (つかむ印の列はその外)。原点は setup.Shown と同じスクロールする所
            var area = setup.Area;
            var moreRect = more.TransformToAncestor(area).TransformBounds(new Rect(more.RenderSize));
            Isolation.Check(rows == 2 && Math.Abs(moreRect.Left - 8) < 0.01 && Math.Abs(moreRect.Top - (lastTop + 28)) < 0.01
                    && moreRect.Right <= area.ActualWidth - 8 + 0.01 && Equals(more.Content, $"他 {panel.HiddenCount}"),
                $"「他 N ▾」は 3 行目の先頭 (タブ {rows} 行。ボタン {moreRect.Left:0.##},{moreRect.Top:0.##}〜{moreRect.Right:0.##} / 最後のタブの行 {lastTop:0.##}、スクロールする所の幅 {area.ActualWidth:0.##}、{more.Content})");
            Isolation.Check(Math.Abs(strip.ActualHeight - (5 + 3 * 28 + 3)) < 0.01, $"タブの列の高さは 3 行分 {5 + 3 * 28 + 3} ({strip.ActualHeight:0.##})");
            var at = Offset(strip, Root(context));
            context.ShootRegion(new Rect(at.X, at.Y, strip.ActualWidth, strip.ActualHeight), 3, "narrow");
        }
        finally
        {
            strip.ClearValue(FrameworkElement.WidthProperty);
            strip.UpdateLayout();
        }
    }
}

/// <summary>
/// pane-tabs-gap-hit (Task U-B の修正 W2、こちらの裁定): 同じ行のタブとタブの間は余白ではなく、左半分が左のタブ・右半分が右のタブの当たり。
/// 製品の入口 (<see cref="TabStrip.LeftDownCore"/>・<see cref="TabStrip.StripMouseDownCore"/>・<see cref="TabStrip.TrackTabHover"/>・<see cref="TabStrip.HitTabAt"/>) に、
/// 本物のマウスの当たりと同じ要素 (間の上は Surface) と点を渡して呼ぶ (マウスは動かさない。右クリックのメニューは開かないので、当たりの関数だけを主張)。
/// 左クリック = そのタブがアクティブ、ダブルクリック = 新しいタブを開かない、中クリック = そのタブを閉じる (閉じたタブを戻さない)、ホバー = そのタブ (間の線は出ない)。
/// 行の先頭の左・行の末尾の右・行と行の間は今までどおり余白。間 9 と間 2 (設定をオフ) の両方。
/// </summary>
internal sealed class PaneTabsGapHitScene : IScene
{
    public string Name => "pane-tabs-gap-hit";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        try
        {
            foreach (var on in new[] { true, false })
            {
                SeparatorChecks.ApplySeparators(context.Window, main, on);
                Check(context, setup, on ? "間 9" : "間 2", on);
            }
        }
        finally
        {
            strip.CancelDrag();
            strip.TrackTabHover(null);
            SeparatorChecks.ApplySeparators(context.Window, main, on: true);
        }
    }

    private static void Check(SceneContext context, TabsOverflowSetup setup, string label, bool shoot)
    {
        var strip = setup.Strip;
        var pane = setup.Pane;
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        var (rects, real) = strip.VisibleTabRects();
        // 1 行目の 3 枚目と 4 枚目の間 (どちらも選択中でない)
        const int k = 2;
        if (!Isolation.Check(rects.Count > 6 && Math.Abs(rects[k].Top - rects[k + 1].Top) < 0.5 && Math.Abs(rects[k + 1].Left - rects[k].Right - strip.TabGap) < 0.01,
                $"{label}: 1 行目の {k} 番と {k + 1} 番は同じ行で、間 {strip.TabGap}"))
        {
            return;
        }
        var left = pane.Tabs[real[k]];
        var right = pane.Tabs[real[k + 1]];
        var y = rects[k].Top + 13;
        var inLeft = new Point(rects[k].Right + 0.25, y);
        var inRight = new Point(rects[k + 1].Left - 0.25, y);

        // ---- 当たりの関数 ----
        var lastOfRow = Enumerable.Range(0, rects.Count).Last(i => Math.Abs(rects[i].Top - rects[0].Top) < 0.5);
        var rowEnd = new Point(rects[lastOfRow].Right + 3, y);
        var beforeFirst = new Point(rects[0].Left - 3, y);
        var betweenRows = new Point((rects[k].Right + rects[k + 1].Left) / 2, rects[k].Bottom + 1);
        Isolation.Check(ReferenceEquals(strip.HitTabAt(surface, inLeft).Tab, left) && ReferenceEquals(strip.HitTabAt(surface, inRight).Tab, right),
            $"{label}: 間の左半分は左のタブ ({left.Title})、右半分は右のタブ ({right.Title}) の当たり " +
            $"(左 {(strip.HitTabAt(surface, inLeft).Tab)?.Title ?? "余白"} / 右 {(strip.HitTabAt(surface, inRight).Tab)?.Title ?? "余白"})");
        Isolation.Check(strip.HitTabAt(surface, rowEnd).Tab is null && strip.HitTabAt(surface, beforeFirst).Tab is null && strip.HitTabAt(surface, betweenRows).Tab is null,
            $"{label}: 行の末尾の右・行の先頭の左・行と行の間 (縦 2) は余白のまま");

        // ---- ホバー: 間の上でもどちらかのタブ。その間の線は出ない ----
        strip.TrackTabHover(surface, inLeft);
        var hoverLeft = strip.RowPanel!.HoverItem;
        strip.TrackTabHover(surface, inRight);
        var hoverRight = strip.RowPanel!.HoverItem;
        var drawnAcross = strip.RowPanel!.DrawnSeparators().Any(d => ReferenceEquals(d.Left, left) && ReferenceEquals(d.Right, right));
        Isolation.Check(ReferenceEquals(hoverLeft, left) && ReferenceEquals(hoverRight, right) && !drawnAcross,
            $"{label}: 間の上のホバーは左半分で左のタブ・右半分で右のタブ、その間の線は出ない (左 {(hoverLeft as TabViewModel)?.Title ?? "なし"} / 右 {(hoverRight as TabViewModel)?.Title ?? "なし"}、線 {(drawnAcross ? "あり" : "なし")})");
        if (shoot)
        {
            var at = Offset(strip, Root(context));
            context.ShootRegion(new Rect(at.X, at.Y, strip.ActualWidth, 40), 3, "hover-gap");
        }
        strip.TrackTabHover(null);

        // ---- 左クリック: そのタブがアクティブ (押下を外す) ----
        strip.LeftDownCore(surface, inLeft, new Point(0, 0));
        var activeLeft = pane.ActiveTab;
        strip.CancelDrag();
        strip.LeftDownCore(surface, inRight, new Point(0, 0));
        var activeRight = pane.ActiveTab;
        strip.CancelDrag();
        Isolation.Check(ReferenceEquals(activeLeft, left) && ReferenceEquals(activeRight, right),
            $"{label}: 間の左半分の左クリックで左のタブ、右半分で右のタブがアクティブ ({activeLeft?.Title} / {activeRight?.Title})");

        // ---- ダブルクリック: 間では新しいタブを開かない ----
        var count = pane.Tabs.Count;
        strip.StripMouseDownCore(surface, inLeft, System.Windows.Input.MouseButton.Left, 1);
        strip.StripMouseDownCore(surface, inLeft, System.Windows.Input.MouseButton.Left, 2);
        Ui.WaitFor(200);
        Isolation.Check(pane.Tabs.Count == count, $"{label}: 間のダブルクリックで新しいタブは開かない (タブ {count} → {pane.Tabs.Count})");

        // ---- 中クリック: 右半分で右のタブを閉じる (閉じたタブを戻さない) ----
        context.Main.Service.ActivateTab(pane.Tabs[0].Model);
        Ui.WaitFor(200);
        var before = pane.Tabs.ToList();
        strip.StripMouseDownCore(surface, inRight, System.Windows.Input.MouseButton.Middle, 1);
        Ui.WaitFor(300);
        Isolation.Check(pane.Tabs.Count == before.Count - 1 && !pane.Tabs.Contains(right) && pane.Tabs.Contains(left),
            $"{label}: 間の右半分の中クリックで右のタブ ({right.Title}) を閉じる (タブ {before.Count} → {pane.Tabs.Count}。左のタブは残る)");
    }
}
