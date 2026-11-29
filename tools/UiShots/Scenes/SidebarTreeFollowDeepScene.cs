using System.Windows.Controls;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-follow-deep: ツリーの追従の横位置 (ui-refresh Task 8、設計書 5.4。0.1.1 の試用フィードバック)。確認用のフォルダーの 9 階層目
/// (<c>…\09_提出</c>) をアクティブなタブで開いて追従させ (サイドバーの幅 256)、追従のあと選択中の行の縦棒が表示域の中にあり、
/// 横の位置が <see cref="TndFinder.Core.Tree.TreeFollowMath.HorizontalOffset"/> の値であることを数値で主張する。
/// マウスで押した行の BringIntoView では横に動かないことも主張する。
/// </summary>
internal sealed class SidebarTreeFollowDeepScene : IScene
{
    public string Name => "sidebar-tree-follow-deep";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        try
        {
            var node = FollowTo(context, PathOf(context, DeepLevels));
            if (node is null)
            {
                return;
            }
            var side = (System.Windows.FrameworkElement)context.Window.FindName("SidePane")!;
            Isolation.Check(System.Math.Abs(side.ActualWidth - 256) < 0.01, $"サイドバーの幅 256 ({side.ActualWidth:0.##})");
            var tree = TreeView(context);
            var sv = tree.Scroller!;
            var last = tree.LastFollowHorizontal!.Value;
            Isolation.Check(last.RowRight > last.ViewportWidth && sv.HorizontalOffset > 0,
                $"深い行は表示域に収まらず、横へ動いた (名前の右端 {last.RowRight:0.##} > 表示域 {last.ViewportWidth:0.##}、横の位置 {sv.HorizontalOffset:0.##})");
            CheckFollowHorizontal(context, node, "9 階層 (09_提出)", expectZero: false);
            var item = Container(context, node);
            var label = Label(item);
            var nameRight = label.TransformToAncestor(Host(context)).Transform(new System.Windows.Point(label.ActualWidth, 0)).X;
            var barX = ViewportX(context, Part<Border>(item, "Bar"));
            Console.WriteLine($"  info 9 階層: 縦棒の左端は表示域の {barX:0.##}、名前の右端は {nameRight:0.##} (表示域 {sv.ViewportWidth:0.##})");
            if (last.BarX - 8 >= last.RowRight - last.ViewportWidth)
            {
                Isolation.Check(System.Math.Abs(nameRight - sv.ViewportWidth) < 0.01, $"名前の右端が表示域の右端に来る所で止まる ({nameRight:0.##} / {sv.ViewportWidth:0.##})");
            }

            CheckRowParts(context, item, "選択行 (09_提出)", selected: true);
            var parentItem = Container(context, node.Parent!);
            CheckIndent(context, parentItem, item, "08_最終 → 09_提出");
            CheckChevron(parentItem, "開いている親 (08_最終)", expanded: true);
            CheckChevron(item, "子の無い項目 (09_提出、まだ読んでいない)", expanded: false);
            CheckLabel(item, "Tnd.SelectedRowText", "選択行");

            var bmp = Render(context);
            var root = Root(context);
            CheckPixel(bmp, Local(Part<Border>(item, "Bar"), root, 1.5, 7), ColorOf("Tnd.Accent"), "縦棒の中央は Accent (表示域の中に描かれている)");
            context.Shoot();
            ShootSidebar(context);

            CheckPointerKeepsHorizontal(context, node, "9 階層");
        }
        finally
        {
            Restore(context);
        }
    }
}
