using System.Windows.Controls;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-follow-long: 9 階層目の名前が 60 文字のフォルダーへ追従させる (ui-refresh Task 8、設計書 5.4)。名前の右端までは動かせないので、
/// 縦棒の左に 8 を残した位置で止まる (縦棒の左端が表示域の 8) ことを数値で主張する。
/// </summary>
internal sealed class SidebarTreeFollowLongScene : IScene
{
    public string Name => "sidebar-tree-follow-long";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        try
        {
            var levels = DeepLevels.Take(8).Append(LongName).ToArray();
            var node = FollowTo(context, PathOf(context, levels));
            if (node is null)
            {
                return;
            }
            Isolation.Check(node.Name.Length == 60, $"名前は 60 文字 ({node.Name.Length})");
            CheckFollowHorizontal(context, node, "9 階層 + 60 文字", expectZero: false);
            var tree = TreeView(context);
            var sv = tree.Scroller!;
            var last = tree.LastFollowHorizontal!.Value;
            var item = Container(context, node);
            var barX = ViewportX(context, Part<Border>(item, "Bar"));
            Isolation.Check(last.BarX - 8 < last.RowRight - last.ViewportWidth && System.Math.Abs(barX - 8) < 0.01 && System.Math.Abs(sv.HorizontalOffset - (last.BarX - 8)) < 0.01,
                $"名前が長い: 縦棒の左に 8 を残して止まる (縦棒の左端は表示域の {barX:0.##}、横の位置 {sv.HorizontalOffset:0.##} = 縦棒 {last.BarX:0.##} - 8)");
            CheckRowParts(context, item, "選択行 (60 文字)", selected: true);
            CheckChevron(Container(context, node.Parent!), "開いている親 (08_最終)", expanded: true);

            var bmp = Render(context);
            var root = Root(context);
            CheckPixel(bmp, Local(Part<Border>(item, "Bar"), root, 1.5, 7), ColorOf("Tnd.Accent"), "縦棒の中央は Accent (表示域の中に描かれている)");
            context.Shoot();
            ShootSidebar(context);

            // 比べるために: WPF のまま (行の BringIntoView を見出しの中身へ言い換える) だと、横の位置はアイコンが左端に来る所になり縦棒が切れる
            CheckPointerKeepsHorizontal(context, node, "9 階層 + 60 文字");
            CheckStaleMarks(context, node, "9 階層 + 60 文字");
        }
        finally
        {
            Restore(context);
        }
    }
}
