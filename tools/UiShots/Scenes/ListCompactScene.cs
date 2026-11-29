using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-compact: 密度「詰める」(ui-refresh Task 7、設計書 6 章)。List.Density = "Compact" を設定画面と同じ経路 (各一覧の ApplyDisplaySettings と
/// MainWindow.ApplyListDensity) で反映し、一覧の行・左ペインのお気に入りのリスト・フォルダーツリーの行の高さがどれも 24 になることを主張する。
/// 選択行の帯と縦棒も 24 の行に収まる。最後に「標準」へ戻して 28 に戻ることを主張する。
/// </summary>
internal sealed class ListCompactScene : IScene
{
    public string Name => "list-compact";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var saved = main.Settings.List.Density;
        ListView? list = null;
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            var fileList = FileListOf(ViewOf(context, pane));
            list = fileList.ListControl;
            var vm = pane.ActiveTab!.List!;
            Apply(context, "Compact");
            var sel = Item(vm, "02_文書");
            var selFaded = Item(vm, "~$見積書.xlsx");
            Select(list, sel, selFaded);
            Ui.WaitFor(200);

            var rows = vm.Items.Select(i => Row(list, i)).ToList();
            Isolation.Check(rows.All(r => Math.Abs(r.ActualHeight - 24) < 0.01), $"一覧の行 {rows.Count} 行がどれも高さ 24 ({string.Join(" ", rows.Select(r => r.ActualHeight.ToString("0.##")).Distinct())})");
            CheckRowGeometry(Row(list, sel), 24, "詰めた選択行");
            CheckRowLook(Row(list, selFaded), "詰めた選択行の沈める項目", strip: "Tnd.SelectedRow", ring: null, bar: true, name: "Tnd.SelectedRowText", detail: "Tnd.SelectedRowText2", faded: true);
            var favorites = Descendants<FavoritesList>(context.Window).Single();
            var tree = Descendants<FolderTree>(context.Window).Single();
            Isolation.Check(favorites.RowHeight == 24 && tree.RowHeight == 24,
                $"左ペインのお気に入りのリストとフォルダーツリーの行も 24 ({favorites.RowHeight:0.##} / {tree.RowHeight:0.##})");
            var favRoots = main.Favorites.Items.Select(favorites.RootFor).Where(r => r is not null).ToList();
            Isolation.Check(favRoots.Count > 0 && favRoots.All(r => Math.Abs(r!.ActualHeight - 24) < 0.01),
                $"お気に入りのリストの項目の高さ 24 ({string.Join(" ", favRoots.Select(r => r!.ActualHeight.ToString("0.##")).Distinct())})");

            context.Shoot();
            var root = Root(context);
            var origin = Offset(list, root);
            context.ShootRegion(new Rect(origin.X, origin.Y, 760, 24 * 14 + 30), 2, "rows");

            Apply(context, "Normal");
            Isolation.Check(vm.Items.Select(i => Row(list, i)).All(r => Math.Abs(r.ActualHeight - 28) < 0.01) && favorites.RowHeight == 28 && tree.RowHeight == 28,
                "「標準」に戻すと一覧・お気に入りのリスト・ツリーとも 28");
        }
        finally
        {
            Apply(context, saved);
            list?.SelectedItems.Clear();
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>設定画面と同じ経路 (SettingsApplier の List の分) で密度を反映する。</summary>
    private static void Apply(SceneContext context, string density)
    {
        context.Main.Settings.List.Density = density;
        foreach (var l in Descendants<FileListView>(context.Window))
        {
            l.ApplyDisplaySettings();
        }
        context.Window.ApplyListDensity();
        Ui.WaitFor(200);
    }
}
