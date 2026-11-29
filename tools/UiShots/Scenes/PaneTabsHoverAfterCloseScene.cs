using System.Windows;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// pane-tabs-hover-after-close (最終レビュー C の 6、FC6): マウスを動かさずにタブを閉じると、ポインターの下へ詰まってきたタブがホバー中になり、
/// その左右の区切り線が出ない (仕様書「ホバー中のタブの左右には出さない」)。並べるパネルの配置で枠が変わったら、タブバーが今のマウスの位置でホバー中のタブを取り直す。
/// マウスの位置は差し込み口 (<see cref="TabStrip.PointerInSurfaceOverride"/>) で与える (本物のマウスは読まない・動かさない)。
/// </summary>
internal sealed class PaneTabsHoverAfterCloseScene : IScene
{
    public string Name => "pane-tabs-hover-after-close";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        var pane = setup.Pane;
        var panel = setup.Panel;
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        try
        {
            var (rects, real) = strip.VisibleTabRects();
            // 1 行目の 3 枚目 (選択中でない) の真ん中にポインターがある
            const int k = 2;
            var pointer = new Point(rects[k].Left + rects[k].Width / 2, rects[k].Top + 13);
            TabStrip.PointerInSurfaceOverride = _ => pointer;
            var under = pane.Tabs[real[k]];
            strip.TrackTabHover(surface, pointer);
            Isolation.Check(ReferenceEquals(panel.HoverItem, under) && !ReferenceEquals(pane.ActiveTab, under),
                $"ポインターの下のタブ「{under.Title}」がホバー中 (選択中ではない)");

            // マウスを動かさずに、そのタブを閉じる (中クリックで続けて閉じるのと同じ形。閉じる経路はモデルから)
            context.Main.Service.CloseTab(under.Model);
            Ui.WaitFor(400);
            var (after, afterReal) = strip.VisibleTabRects();
            var nowUnder = Enumerable.Range(0, after.Count).Where(i => after[i].Contains(pointer)).Select(i => pane.Tabs[afterReal[i]]).FirstOrDefault();
            var lines = panel.DrawnSeparators();
            var aroundNow = lines.Count(d => ReferenceEquals(d.Left, nowUnder) || ReferenceEquals(d.Right, nowUnder));
            Isolation.Check(nowUnder is not null && !ReferenceEquals(nowUnder, under) && ReferenceEquals(panel.HoverItem, nowUnder) && aroundNow == 0,
                $"閉じたあと、ポインターの下へ詰まってきたタブ「{nowUnder?.Title}」がホバー中 (パネルのホバー中 {(panel.HoverItem as TabViewModel)?.Title ?? "なし"})、その左右の線は出ない ({aroundNow} 本)");

            // ポインターがタブの列の外にある (差し込み口が null) なら、見えているタブを閉じて枠が変わったとき、ホバー中のタブは持たない
            TabStrip.PointerInSurfaceOverride = _ => null;
            context.Main.Service.CloseTab(nowUnder!.Model);
            Ui.WaitFor(400);
            Isolation.Check(panel.HoverItem is null, $"ポインターが列の外なら、閉じたあとホバー中のタブは無い ({(panel.HoverItem as TabViewModel)?.Title ?? "なし"})");
        }
        finally
        {
            TabStrip.PointerInSurfaceOverride = null;
            strip.TrackTabHover(null);
        }
    }
}
