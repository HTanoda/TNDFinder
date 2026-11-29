using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.Core.Model;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// pane-tabs-6rows: 1 つのペインにタブ 60 個 (ui-refresh Task 5、設計書 5.6「最大 5 行、6 行目から縦のスクロールバー」)。
/// ちょうど 5 行ではスクロールバーが出ず、タブの列の高さが 5 + 5 × 28 + 3 = 148。6 行以上では出て、見える高さが 5 行分 + 余り 1 (141。6 行目は見えない)。
/// ホイール (WPF のイベントを流すだけ) で 1 行 (28) ずつ送れる。末尾のタブを選ぶと見える位置まで送る (BringActiveIntoView)。
/// 並べ替えの線 (ShowDropLine) が 2 行目のタブの間の隙間 (区切り線ありの既定で 9。Task U-B) に収まる。開いたタブは最後に閉じる。
/// </summary>
internal sealed class PaneTabs6RowsScene : IScene
{
    public string Name => "pane-tabs-6rows";

    private static readonly string[] Folders = { "01_総務", "02_文書", "03_会議資料", "04_写真", "20261106_【ABC】見積", "アーカイブ" };

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group = main.ActiveGroup!;
        var pane = group.Panes[0];
        var firstTab = pane.Model.Tabs[0];
        var opened = new List<TabModel>();
        var view = ViewOf(context, pane);
        var strip = StripOf(view);
        var scroller = Scroller(strip);
        var n = 0;
        void OpenOne()
        {
            opened.Add(service.OpenTab(pane.Model, Path.Combine(context.Fixture.Root, Folders[n % Folders.Length]), activate: false));
            n++;
        }

        // この場面は制限なし (tabs.maxRows = 0) の折り返し (ui-refresh Task 13 で既定が 3 になった)
        var maxRowsBefore = pane.Settings.Tabs.MaxRows;
        pane.Settings.Tabs.MaxRows = 0;
        strip.ApplyTabSettings();
        try
        {
            // ---- ちょうど 5 行: スクロールバーなし ----
            while (pane.Tabs.Count < 60)
            {
                OpenOne();
                Ui.Pump();
                if (RowCount(strip) >= 5)
                {
                    break;
                }
            }
            // 5 行目を埋めて、6 行目に入る直前まで
            while (true)
            {
                OpenOne();
                Ui.Pump();
                if (RowCount(strip) > 5)
                {
                    service.CloseTab(opened[^1]);
                    opened.RemoveAt(opened.Count - 1);
                    Ui.Pump();
                    break;
                }
            }
            Ui.WaitFor(200);
            var rows5 = RowCount(strip);
            Isolation.Check(rows5 == 5 && scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible && Math.Abs(strip.ActualHeight - 148) < 0.01,
                $"5 行 (タブ {pane.Tabs.Count} 個): スクロールバーなし、タブの列の高さ 148 (行 {rows5}、バー {scroller.ComputedVerticalScrollBarVisibility}、高さ {strip.ActualHeight:0.##})");
            CheckGeometry(strip, "5 行");

            // ---- 60 個: 6 行以上でスクロールバー ----
            while (pane.Tabs.Count < 60)
            {
                OpenOne();
            }
            Ui.WaitFor(400);
            var rows = RowCount(strip);
            Isolation.Check(pane.Tabs.Count == 60, $"タブ 60 個 ({pane.Tabs.Count})");
            // 見える高さ 141 = 5 行 (140) + 余り 1 (6 行目の上の余白 1 は透明なので、6 行目のタブは見えない。TabStrip.xaml の MaxHeight 149)
            Isolation.Check(rows >= 6 && scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible && Math.Abs(scroller.ViewportHeight - 141) < 0.01,
                $"{rows} 行: スクロールバーが出て、見える高さは 5 行分 140 + 余り 1 (バー {scroller.ComputedVerticalScrollBarVisibility}、見える高さ {scroller.ViewportHeight:0.##}、全体 {scroller.ExtentHeight:0.##})");
            CheckGeometry(strip, "60 個");

            // ---- ホイールで 1 行ずつ ----
            scroller.ScrollToVerticalOffset(0);
            Ui.WaitFor(100);
            strip.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Ui.WaitFor(100);
            var down = scroller.VerticalOffset;
            strip.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Ui.WaitFor(100);
            Isolation.Check(Math.Abs(down - 28) < 0.01 && Math.Abs(scroller.VerticalOffset) < 0.01,
                $"ホイールを下へ 1 段で 1 行 (28) 送り、上へ 1 段で戻る ({down:0.##} → {scroller.VerticalOffset:0.##})");

            // ---- 末尾のタブを選ぶと見える位置へ ----
            var last = pane.Model.Tabs[^1];
            service.ActivateTab(last);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var lastRoot = RootOf(strip, VmOf(pane, last));
            var lastTop = lastRoot.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
            Isolation.Check(scroller.VerticalOffset > 0 && lastTop >= 0 && lastTop + lastRoot.ActualHeight <= scroller.ActualHeight + 0.01,
                $"末尾のタブを選ぶと見える位置まで送る (送り {scroller.VerticalOffset:0.##}、タブの上端 {lastTop:0.##} / 見える高さ {scroller.ActualHeight:0.##})");
            context.Shoot("end");

            // ---- 並べ替えの線は 2 行目のタブの間の隙間に ----
            service.ActivateTab(firstTab);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var rects = strip.TabRects();
            var secondRowTop = rects.Select(r => Math.Round(r.Top, 1)).Distinct().OrderBy(t => t).ElementAt(1);
            var i = rects.ToList().FindIndex(r => Math.Abs(Math.Round(r.Top, 1) - secondRowTop) < 0.01) + 1;
            var point = new Point(rects[i].Left + 3, rects[i].Top + 13);
            var index = strip.ShowDropLine(point, pinnedTab: false);
            var line = (FrameworkElement)strip.FindName("DropIndicator")!;
            var lineLeft = Canvas.GetLeft(line);
            Isolation.Check(index == i && strip.IsDropLineVisible && lineLeft >= rects[i - 1].Right - 0.01 && lineLeft + line.Width <= rects[i].Left + 0.01
                    && Math.Abs(line.Height - 26) < 0.01,
                $"並べ替えの線: {i} 番目の前、隙間 {rects[i - 1].Right:0.##}〜{rects[i].Left:0.##} の中 (線 {lineLeft:0.##}〜{lineLeft + line.Width:0.##}、高さ {line.Height:0.##})");
            context.Shoot();
            strip.HideDropLine();
        }
        finally
        {
            service.ActivateTab(firstTab);
            foreach (var t in opened)
            {
                service.CloseTab(t);
            }
            pane.Settings.Tabs.MaxRows = maxRowsBefore;
            strip.ApplyTabSettings();
            Ui.WaitFor(300);
        }
    }
}
