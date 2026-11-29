using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-favorites: 左ペインのお気に入りのリスト (ui-refresh Task 8、設計書 5.3)。切り替え (お気に入りの側が Surface)、
/// 行の寸法 (高さ 28・角丸 5、ツリーの行と同じ)、ホバー (Base の上の Hover。<see cref="ListRow.ShowHoverProperty"/> を立てる)、内側の余白 8 を主張する。
/// </summary>
internal sealed class SidebarFavoritesScene : IScene
{
    public string Name => "sidebar-favorites";

    public void Run(SceneContext context)
    {
        var w = context.Window;
        var list = w.FavoritesListView;
        var vm = context.Main.Favorites;
        FrameworkElement? hover = null;
        try
        {
            w.SetSideMode("Favorites");
            Ui.WaitFor(300);
            CheckSwitch(context, treeSelected: false);
            Isolation.Check(vm.Items.Count == 2 && list.IsVisible && !w.FolderTreeView.IsVisible, $"お気に入りのリストを出している (項目 {vm.Items.Count})");
            var rows = vm.Items.Select(i => list.RootFor(i)).OfType<Border>().ToList();
            Isolation.Check(rows.Count == 2 && rows.All(r => Math.Abs(r.ActualHeight - 28) < 0.01 && r.CornerRadius == new CornerRadius(5)),
                $"行はツリーと同じ寸法: 高さ 28・角丸 5 ({string.Join(" ", rows.Select(r => $"{r.ActualHeight:0.##}/{r.CornerRadius.TopLeft}"))})");
            hover = rows[1];
            ListRow.SetShowHover(hover, true);
            Ui.WaitFor(200);
            Isolation.Check(Is(rows[1].Background, "Tnd.Hover") && IsTransparent(rows[0].Background),
                $"ホバーの行は Hover、ほかは地のまま ({Describe(rows[1].Background)} / {Describe(rows[0].Background)})");
            var root = Root(context);
            var side = (FrameworkElement)w.FindName("SidePane")!;
            var rowAt = Offset(rows[0], root);
            var sideAt = Offset(side, root);
            Isolation.Check(Math.Abs(rowAt.X - sideAt.X - 8) < 0.01 && Math.Abs(sideAt.X + side.ActualWidth - (rowAt.X + rows[0].ActualWidth) - 8) < 0.01,
                $"行は左右 8 の余白 (左 {rowAt.X - sideAt.X:0.##}、右 {sideAt.X + side.ActualWidth - (rowAt.X + rows[0].ActualWidth):0.##})");
            var names = rows.Select(r => Descendants<TextBlock>(r).First(t => t.Name == "ItemName")).ToList();
            Isolation.Check(names.All(n => Math.Abs(n.FontSize - ListText.FontSize) < 0.001), $"名前は ListText の大きさ ({names[0].FontSize:0.##})");

            var bmp = Render(context);
            CheckPixel(bmp, Local(rows[1], root, rows[1].ActualWidth - 4, 14), ColorOn("Tnd.Hover", "Tnd.Base"), "ホバーの行の地 (右端の近く) = Base の上の Hover");
            CheckPixel(bmp, Local(rows[0], root, rows[0].ActualWidth - 4, 14), ColorOf("Tnd.Base"), "ホバーしていない行は Base");
            context.Shoot();
            ShootSidebar(context);

            // 切断中のお気に入り (最終レビュー C の 4、FC4): 名前は Text3、ホバー中は Text2 (タブ・ドライブの切断中と同じ。前は Fluent の無効の色)
            var down = vm.Items[0];
            try
            {
                down.IsDown = true;
                Ui.WaitFor(150);
                Isolation.Check(Is(names[0].Foreground, "Tnd.Text3"), $"切断中のお気に入りの名前 = Text3 ({Describe(names[0].Foreground)})");
                ListRow.SetShowHover(rows[0], true);
                Ui.WaitFor(150);
                Isolation.Check(Is(names[0].Foreground, "Tnd.Text2"), $"ホバー中の切断中のお気に入りの名前 = Text2 ({Describe(names[0].Foreground)})");
                ListRow.SetShowHover(rows[0], false);
            }
            finally
            {
                down.IsDown = false;
                Ui.WaitFor(150);
            }
        }
        finally
        {
            hover?.ClearValue(ListRow.ShowHoverProperty);
            Restore(context);
        }
    }
}
