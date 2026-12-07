using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-columns: 列の並びと選択の縦棒 (ui-refresh Task 7 の修正 1)。グループ 2 の一覧で 1 行を選び、既定の並びと、更新日時の列を先頭へ移した並び
/// (<see cref="GridView.Columns"/> の Move。マウスは使わない) のそれぞれで主張する:
/// 先頭の列のセルの文字の左端が縦棒の右端より 4 DIP 以上右 / どの列も見出しの文字とセルの文字の位置が同じ (左寄せは左端、サイズは右端。0.5 DIP 以内) /
/// 幅のつまみ (PART_HeaderGripper) の中心がセルの列の右端 (0.5 DIP 以内) / <c>IsOnNameText</c> が名前の文字の上で true、文字の右の空きとアイコンで false。
/// 最後に列の並びを元に戻す。
/// </summary>
internal sealed class ListColumnsScene : IScene
{
    public string Name => "list-columns";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        ListView? list = null;
        GridView? grid = null;
        int movedFrom = -1;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            var fileList = FileListOf(ViewOf(context, pane));
            list = fileList.ListControl;
            grid = (GridView)list.View;
            var vm = pane.ActiveTab!.List!;
            var item = Item(vm, "見積書.xlsx");
            Select(list, item);

            Check(context, fileList, list, grid, item, root, "既定の並び");
            context.Shoot("default");

            movedFrom = grid.Columns.IndexOf(grid.Columns.Single(c => KeyOf(c) == ListingColumns.Modified));
            grid.Columns.Move(movedFrom, 0);
            Ui.WaitFor(700);
            Isolation.Check(KeyOf(grid.Columns[0]) == ListingColumns.Modified, $"更新日時の列が先頭 ({string.Join(" / ", grid.Columns.Select(KeyOf))})");
            Check(context, fileList, list, grid, item, root, "更新日時が先頭");
            context.Shoot("reordered");
            var o = Offset(list, root);
            context.ShootRegion(new Rect(o.X, o.Y, 520, 28 * 3 + 30), 3, "reordered-zoom");
        }
        finally
        {
            if (grid is not null && movedFrom >= 0)
            {
                var now = grid.Columns.IndexOf(grid.Columns.Single(c => KeyOf(c) == ListingColumns.Modified));
                grid.Columns.Move(now, movedFrom);
                Ui.WaitFor(700);
            }
            list?.SelectedItems.Clear();
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    private static string KeyOf(GridViewColumn c) => (string)((GridViewColumnHeader)c.Header).Tag;

    private static void Check(SceneContext context, FileListView fileList, ListView list, GridView grid, FileItemViewModel item, FrameworkElement root, string label)
    {
        var row = Row(list, item);
        Ui.WaitFor(100);
        var bar = TemplatePart<Border>(row, "AccentBar");
        var cells = TemplatePart<GridViewRowPresenter>(row, "Cells");
        var barRight = Offset(bar, root).X + bar.ActualWidth;
        var name = CellPart<TextBlock>(row, "NameText");
        var icon = CellPart<Image>(row, "NameIcon");
        FrameworkElement CellText(string key) => key switch
        {
            ListingColumns.Name => icon,
            ListingColumns.Modified => Descendants<TextBlock>(row).First(t => t.Text == item.ModifiedText),
            ListingColumns.Type => Descendants<TextBlock>(row).First(t => t.Text == item.TypeText),
            _ => Descendants<TextBlock>(row).First(t => t.Text == item.SizeText),
        };

        // 縦棒と先頭の列の文字
        var firstKey = KeyOf(grid.Columns[0]);
        var firstLeft = Offset(CellText(firstKey), root).X;
        Isolation.Check(bar.Visibility == Visibility.Visible && firstLeft - barRight >= 4,
            $"{label}: 先頭の列 ({firstKey}) の文字の左端 {firstLeft:0.##} は縦棒の右端 {barRight:0.##} より 4 以上右 (差 {firstLeft - barRight:0.##})");

        // 見出しの文字とセルの文字、幅のつまみと列の右端
        var headers = Descendants<GridViewColumnHeader>(list).Where(h => h.Role == GridViewColumnHeaderRole.Normal && h.Tag is string).ToList();
        var cellsLeft = Offset(cells, root).X;
        var right = cellsLeft;
        foreach (var col in grid.Columns)
        {
            var key = KeyOf(col);
            right += col.ActualWidth;
            var header = headers.Single(h => (string)h.Tag == key);
            var presenter = Descendants<ContentPresenter>(header).First();
            var text = CellText(key);
            double hx, cx;
            if (key == ListingColumns.Size)
            {
                hx = Offset(presenter, root).X + presenter.ActualWidth;
                cx = Offset(text, root).X + text.ActualWidth;
            }
            else
            {
                hx = Offset(presenter, root).X;
                cx = Offset(text, root).X;
            }
            Isolation.Check(Math.Abs(hx - cx) <= 0.5, $"{label}: {key} の見出しの文字 {hx:0.##} = セルの文字 {cx:0.##} ({(key == ListingColumns.Size ? "右端" : "左端")})");
            var grip = Descendants<Thumb>(header).First(t => t.Name == "PART_HeaderGripper");
            var gx = Offset(grip, root).X + grip.ActualWidth / 2;
            Isolation.Check(Math.Abs(gx - right) <= 0.5, $"{label}: {key} の幅のつまみの中心 {gx:0.##} = セルの列の右端 {right:0.##}");
        }

        // ゆっくり 2 回目のクリックの門が使う「名前の文字の上か」
        var nameAt = name.TranslatePoint(new Point(0, name.ActualHeight / 2), list);
        var width = FileListView.NameTextWidth(name);
        var onText = fileList.IsOnNameText(name, new Point(nameAt.X + 2, nameAt.Y));
        // V01: 名前の列の左から 200 (列の右の端まで) か、文字の幅の広いほうまでが、名前の上
        var nameColLeft = cellsLeft + grid.Columns.TakeWhile(c => KeyOf(c) != ListingColumns.Name).Sum(c => c.ActualWidth);
        var nameColRight = nameColLeft + grid.Columns.Single(c => KeyOf(c) == ListingColumns.Name).ActualWidth;
        var textLeft = Offset(name, root).X;
        var hitRight = Math.Max(textLeft + width, Math.Min(nameColLeft + TndFinder.Core.Input.MarqueeMath.NameHitMinWidth, nameColRight));
        var insideHit = fileList.IsOnNameText(name, new Point(nameAt.X + hitRight - textLeft - 3, nameAt.Y));
        var rightOfHit = fileList.IsOnNameText(name, new Point(nameAt.X + hitRight - textLeft + 3, nameAt.Y));
        var onIcon = fileList.IsOnNameText(icon, icon.TranslatePoint(new Point(8, 8), list));
        Isolation.Check(onText && insideHit && !rightOfHit && !onIcon,
            $"{label}: IsOnNameText は文字の上で true ({onText})、名前の上の右端 ({hitRight - nameColLeft:0.##} = 列の左から) の 3 手前で true ({insideHit})・3 先で false ({rightOfHit})、アイコンで false ({onIcon})");

        // 名前の列を 150 に狭め、列の右の端の 2 手前 (文字の要素の外の余白かもしれない所) を、本物の当たり判定で引いた要素から決める
        // (ゆっくり 2 回目の名前の変更は、押した要素を渡す。外部の点検 (V01〜V03) の 2)
        var nameCol = grid.Columns.Single(c => KeyOf(c) == ListingColumns.Name);
        var widthWas = nameCol.Width;
        nameCol.Width = 150;
        Ui.WaitFor(300);
        try
        {
            var before = grid.Columns.TakeWhile(c => KeyOf(c) != ListingColumns.Name).Sum(c => c.ActualWidth);
            var edge = cells.TranslatePoint(new Point(before + nameCol.ActualWidth - 2, row.ActualHeight / 2), list);
            var hit = list.InputHitTest(edge) as DependencyObject;
            var shortName = FileListView.NameTextWidth(name) < 140;
            Isolation.Check(shortName && fileList.IsOnNameText(hit, edge),
                $"{label}: 名前の列 150 の右の端の 2 手前は、押した要素 ({hit?.GetType().Name}) から引いても名前の上 ({fileList.IsOnNameText(hit, edge)}。名前は短い {shortName})");
        }
        finally
        {
            nameCol.Width = widthWas;
            Ui.WaitFor(300);
        }
    }
}
