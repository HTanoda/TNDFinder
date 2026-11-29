using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Model;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// title-bar-many: 窓の幅 900 で親タブが入りきらないとき (設計書 5.1)。
/// (1) グループ 6 個: 名前を縮めて 1 行に収まり (送りなし)、どの親タブも 72 以上 / (2) グループ 14 個: 全部が最小の 72 で、ホイールで横に送れ、
/// 末尾の選択中の親タブが見える位置にある / どちらも「+」の右にドラッグの空きが 96 以上、空き = HTCAPTION。
/// 名前は架空のもの。追加したグループは最後に消し、窓の幅を戻す。末尾で選ぶのは確認用のフォルダーを開いているグループ 2 (PC を読まない)。
/// </summary>
internal sealed class TitleBarManyScene : IScene
{
    public string Name => "title-bar-many";

    private static readonly string[] Names =
    {
        "20261106_【ABC】見積 打ち合わせ資料 (第 2 版)", "共有_サンプル課 経理 2026 年度 上期", "02_文書 お客さま提出用 最終版のまとめ", "写真 整理前の取り込み",
        "見積", "作業中", "テンプレート", "アーカイブ", "参考資料", "未整理", "週次の報告", "検証用",
    };

    public void Run(SceneContext context)
    {
        var window = context.Window;
        var main = context.Main;
        var service = main.Service;
        var root = (FrameworkElement)window.Content;
        var group1 = service.Workspace.Groups[0];
        var group2 = service.Workspace.Groups[1];
        var oldWidth = window.Width;
        var added = new List<GroupModel>();
        try
        {
            window.Width = oldWidth - (root.ActualWidth - 900);
            Ui.WaitFor(200);
            Isolation.Check(Math.Abs(root.ActualWidth - 900) < 0.5, $"窓の中身の幅 900 ({root.ActualWidth:0.##})");
            var groupBar = (GroupBar)window.FindName("GroupBarView")!;
            var host = (FrameworkElement)groupBar.FindName("GroupsHost")!;

            // ---- (1) 6 個: 縮めて収まる ----
            foreach (var name in Names.Take(4))
            {
                added.Add(service.AddGroup(name));
            }
            Ui.WaitFor(300);
            var panel = groupBar.RowPanel!;
            var tabs = Tabs(host);
            Isolation.Check(tabs.Count == 6, $"グループが 6 個 ({tabs.Count})");
            Isolation.Check(panel.RowNaturalWidth > host.ActualWidth + 0.5 && !panel.CanScroll && Math.Abs(panel.RowContentWidth - host.ActualWidth) < 0.5,
                $"6 個: 自然な幅の合計 {panel.RowNaturalWidth:0.#} > 見える幅 {host.ActualWidth:0.#} なので縮めて、中身 {panel.RowContentWidth:0.#} がちょうど収まる (送りなし)");
            Isolation.Check(tabs.All(t => t.ActualWidth >= 72 - 0.01), "6 個: どの親タブも 72 以上 (" + string.Join(" ", tabs.Select(t => t.ActualWidth.ToString("0.#"))) + ")");
            CheckNoOverlap(host, tabs, "6 個");
            CheckDrag(window, groupBar, root);
            context.Shoot("6");

            // ---- (2) 14 個: 最小の幅で送る。末尾の選択中の親タブが見える ----
            foreach (var name in Names.Skip(4))
            {
                added.Add(service.AddGroup(name));
            }
            service.MoveGroup(group2, service.Workspace.Groups.Count); // 移動前の並びでの挿入位置 = 末尾
            service.ActivateGroup(group2);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            tabs = Tabs(host);
            Isolation.Check(tabs.Count == 14, $"グループが 14 個 ({tabs.Count})");
            Isolation.Check(panel.CanScroll && tabs.All(t => Math.Abs(t.ActualWidth - 72) < 0.01),
                $"14 個: 全部が最小の 72 で送れる (中身 {panel.RowContentWidth:0.#} / 見える幅 {host.ActualWidth:0.#}、幅 " +
                string.Join(" ", tabs.Select(t => t.ActualWidth.ToString("0.#")).Distinct()) + ")");
            var active = tabs.Single(t => ((GroupViewModel)t.DataContext).IsActive);
            var activeLeft = active.TransformToAncestor(host).Transform(new Point(0, 0)).X;
            Isolation.Check(ReferenceEquals(active, tabs[^1]) && activeLeft >= -0.01 && activeLeft + active.ActualWidth <= host.ActualWidth + 0.01,
                $"末尾の選択中の親タブが見える位置 ({tabs.IndexOf(active) + 1} 番目 / {tabs.Count}、{activeLeft:0.#}〜{activeLeft + active.ActualWidth:0.#} / 見える幅 {host.ActualWidth:0.#}、送り {panel.RowOffset:0.#})");
            CheckNoOverlap(host, tabs, "14 個");
            CheckDrag(window, groupBar, root);

            // ホイール (WPF のイベントを要素に流すだけ。OS の入力は合成しない): 上へ 1 段で左へ 60
            var before = panel.RowOffset;
            host.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Ui.Pump();
            Isolation.Check(Math.Abs(panel.RowOffset - Math.Max(0, before - GroupBar.WheelStep)) < 0.01,
                $"ホイールを上へ 1 段で左へ送る (送り {before:0.#} → {panel.RowOffset:0.#})");
            host.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Ui.Pump();
            Isolation.Check(Math.Abs(panel.RowOffset - before) < 0.01, $"下へ 1 段で戻る (送り {panel.RowOffset:0.#})");
            context.Shoot();

            // 窓を 100 狭める: 末尾の選択中の親タブは見える範囲に残る (送りを直す)
            window.Width -= 100;
            Ui.WaitFor(300);
            var narrowLeft = active.TransformToAncestor(host).Transform(new Point(0, 0)).X;
            Isolation.Check(narrowLeft >= -0.01 && narrowLeft + active.ActualWidth <= host.ActualWidth + 0.01,
                $"窓を 800 に狭めても選択中の親タブが見える ({narrowLeft:0.#}〜{narrowLeft + active.ActualWidth:0.#} / 見える幅 {host.ActualWidth:0.#}、送り {panel.RowOffset:0.#})");
            // ホイールで送ったあと、見える幅も項目の幅も変わらない配置し直しでは、送りを動かさない (利用者の送りと争わない)
            host.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Ui.WaitFor(100);
            var wheeled = panel.RowOffset;
            panel.InvalidateArrange();
            Ui.WaitFor(100);
            Isolation.Check(Math.Abs(panel.RowOffset - wheeled) < 0.01, $"配置し直しただけではホイールで送った位置を動かさない (送り {wheeled:0.#} → {panel.RowOffset:0.#})");
        }
        finally
        {
            service.ActivateGroup(group1);
            service.MoveGroup(group2, 1);
            foreach (var g in added)
            {
                service.RemoveGroup(g);
            }
            window.Width = oldWidth;
            Ui.WaitFor(300);
        }
    }

    private static List<Button> Tabs(FrameworkElement host) =>
        Descendants<Button>(host).Where(b => b.DataContext is GroupViewModel).ToList();

    /// <summary>親タブが重ならずに並んでいる (次の親タブの左端 ≥ この親タブの右端 + 余白 2)。</summary>
    private static void CheckNoOverlap(FrameworkElement host, List<Button> tabs, string label)
    {
        var lefts = tabs.Select(t => t.TransformToAncestor(host).Transform(new Point(0, 0)).X).ToList();
        var bad = Enumerable.Range(0, tabs.Count - 1).Where(i => lefts[i + 1] < lefts[i] + tabs[i].ActualWidth + 2 - 0.01).ToList();
        Isolation.Check(bad.Count == 0, $"{label}: 親タブが重ならない (左端 " + string.Join(" ", lefts.Select(l => l.ToString("0.#"))) + ")");
    }

    private static void CheckDrag(Window window, GroupBar groupBar, FrameworkElement root)
    {
        var add = (FrameworkElement)groupBar.FindName("AddGroupButton")!;
        var min = (FrameworkElement)window.FindName("MinimizeButton")!;
        var addRight = Offset(add, root).X + add.ActualWidth;
        var drag = Offset(min, root).X - addRight;
        Isolation.Check(drag >= TitleBarChecks.DragMin - 0.01, $"「+」の右のドラッグの空き {drag:0.##} ≥ {TitleBarChecks.DragMin}");
        var code = NcHitTest(window, root, addRight + drag / 2, 20);
        Isolation.Check(code == 2, $"WM_NCHITTEST ドラッグの空き = {HitName(code)} (期待 HTCAPTION)");
    }
}
