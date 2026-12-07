using TndFinder.App.ViewModels;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// list-reselect-batch (R08、2026-12-03): 多くの項目を選んだまま、一覧の中身が変わった (見張りの読み直し) とき、選び直しは ViewModel へ 1 回でまとめて渡す。
/// 直す前は、残った選択を 1 個ずつ足すたびに、選択の全部を ViewModel へ渡していた (個数の 2 乗の仕事。6 万個を選んで削除すると、UI スレッドが数分止まった。
/// 計測は <see cref="MeasureDeleteStormScene"/>)。ここでは時間ではなく、渡した回数 (<c>FileListView.SelectionPushes</c>) で見る。
/// 全部を選んだ形 (<c>SelectAll</c> の近道) は通さない: 選んでいないフォルダーを 1 つ残す。項目はハーネスの作業フォルダーに作った架空のファイルで、消すのは <c>File.Delete</c>。
/// </summary>
internal sealed class ListReselectBatchScene : IScene
{
    private const int Count = 400;
    private const string Kept = "保管_A";

    public string Name => "list-reselect-batch";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var folder = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "list-reselect-batch-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, Kept));
        var files = new string[Count];
        for (var i = 0; i < Count; i++)
        {
            files[i] = Path.Combine(folder, $"資料_{i:000}.txt");
            File.WriteAllBytes(files[i], Array.Empty<byte>());
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, files[0], out var where), $"選び直し: 作ったファイルはハーネスの作業フォルダーの中 ({where})"))
        {
            return;
        }
        try
        {
            service.Navigate(tab.Model, folder);
            if (!Isolation.Check(
                    Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder) && vm.Items.Count == Count + 1, 30_000),
                    $"選び直し: 項目が {Count + 1} 個そろった ({vm.Items.Count})"))
            {
                return;
            }
            Ui.WaitFor(600);
            void SwitchAwayAndBack(string label, FileItemViewModel first)
            {
                if (pane.Tabs.Count < 2)
                {
                    Console.WriteLine($"  info 選び直し (タブを切り替えて戻る・{label}): ペインにタブが 1 つだけなので、見ていない");
                    return;
                }
                var expected = vm.SelectedItems.Count;
                service.ActivateTab(pane.Tabs.First(t => !ReferenceEquals(t, tab)).Model);
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(400);
                service.ActivateTab(tab.Model);
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.IsActive, 10_000);
                Ui.WaitFor(600);
                var listNow = FileListOf(ViewOf(context, pane)).ListControl;
                var listFirst = listNow.SelectedItems.Count > 0 ? listNow.SelectedItems[0] as FileItemViewModel : null;
                Isolation.Check(vm.SelectedItems.Count == expected && listNow.SelectedItems.Count == expected
                        && ReferenceEquals(vm.SelectedItems[0], first) && ReferenceEquals(listFirst, first)
                        && !listNow.SelectedItems.OfType<FileItemViewModel>().Any(i => i.Name == Kept),
                    $"選び直し (タブを切り替えて戻る・{label}): 選択 {expected} 個と、先頭「{first.Name}」のまま (ViewModel {vm.SelectedItems.Count} 個・先頭「{vm.SelectedItems.FirstOrDefault()?.Name}」、一覧 {listNow.SelectedItems.Count} 個・先頭「{listFirst?.Name}」)");
            }

            var view = FileListOf(ViewOf(context, pane));
            var list = view.ListControl;
            list.SelectAll();
            Ui.Pump();
            list.SelectedItems.Remove(vm.Items.First(i => i.Name == Kept));
            Ui.Pump();
            Isolation.Check(vm.SelectedItems.Count == Count, $"選び直し: 消す前の選択は {vm.SelectedItems.Count} 個 (期待 {Count})");

            var pushesBefore = view.SelectionPushes;
            var appliesBefore = vm.ApplyCount;
            File.Delete(files[0]);
            var shrunk = Ui.WaitUntil(() => vm.Items.Count == Count, 15_000);
            Ui.WaitFor(800);
            var applies = vm.ApplyCount - appliesBefore;
            var pushes = view.SelectionPushes - pushesBefore;
            Isolation.Check(shrunk && vm.SelectedItems.Count == Count - 1 && list.SelectedItems.Count == Count - 1
                    && !vm.SelectedItems.Any(i => i.Name == Kept) && !list.SelectedItems.OfType<FileItemViewModel>().Any(i => i.Name == Kept),
                $"選び直し: 1 個消えたあと、残りの {Count - 1} 個のファイルが選ばれたまま、選んでいないフォルダーは選ばれない (ViewModel {vm.SelectedItems.Count} 個、一覧 {list.SelectedItems.Count} 個、項目 {vm.Items.Count} 個)");
            // 1 回の反映につき、渡すのは多くて 2 回 (並びの差し替えで選択が空になった時と、選び直した時)。直す前は、選び直す項目の数だけ渡した
            Isolation.Check(applies >= 1 && pushes >= 1 && pushes <= 2 * applies,
                $"選び直し: ViewModel へ選択を渡した回数 {pushes} 回 (反映 {applies} 回。期待は 1 回以上、反映 1 回につき 2 回まで)");

            // ほぼ全部を、並びの順で選んだまま、別のタブへ切り替えて戻る (全部を選んでから外す道): 選択の先頭は、並びの最初のファイル
            SwitchAwayAndBack("並びの順", vm.Items.First(i => i.Name != Kept));

            // 選んだ順が並びの順と違う形 (手で選んだ順。F2 の対象は選択の先頭): ほぼ全部を選んでいても、選び直しで順を変えない (外部の点検の指摘)
            list.UnselectAll();
            Ui.Pump();
            var fileItems = vm.Items.Where(i => i.Name != Kept).ToArray();
            var primary = fileItems[^1];
            list.SelectedItems.Add(primary);
            foreach (var item in fileItems[..^1])
            {
                list.SelectedItems.Add(item);
            }
            Ui.Pump();
            var gone = fileItems[5];
            appliesBefore = vm.ApplyCount;
            var before = vm.Items.Count;
            File.Delete(Path.Combine(folder, gone.Name));
            shrunk = Ui.WaitUntil(() => vm.Items.Count == before - 1, 15_000);
            Ui.WaitFor(800);
            Isolation.Check(shrunk && vm.ApplyCount > appliesBefore && vm.SelectedItems.Count == fileItems.Length - 1
                    && ReferenceEquals(vm.SelectedItems[0], primary) && ReferenceEquals(list.SelectedItems[0], primary),
                $"選び直し (並びと違う順): 選択の先頭は、最初に選んだ「{primary.Name}」のまま (ViewModel の先頭「{vm.SelectedItems.FirstOrDefault()?.Name}」、選択 {vm.SelectedItems.Count} 個)");

            // 同じ選択のまま、別のタブへ切り替えて戻る (表示は空の一覧から選び直す。順に足す道): ここでも、選択の先頭と数は変わらない
            SwitchAwayAndBack("並びと違う順", primary);

            // 選んだ物のほうが少ない形 (全部を選んで外す道ではなく、足す道): 100 個だけを選び、選んでいない 1 個を消す
            const int Few = 100;
            list.UnselectAll();
            Ui.Pump();
            var chosen = vm.Items.Where(i => i.Name != Kept).Take(Few).ToArray();
            foreach (var item in chosen)
            {
                list.SelectedItems.Add(item);
            }
            Ui.Pump();
            var victim = vm.Items.Last(i => i.Name != Kept && !chosen.Contains(i));
            pushesBefore = view.SelectionPushes;
            appliesBefore = vm.ApplyCount;
            var itemsBefore = vm.Items.Count;
            File.Delete(Path.Combine(folder, victim.Name));
            shrunk = Ui.WaitUntil(() => vm.Items.Count == itemsBefore - 1, 15_000);
            Ui.WaitFor(800);
            applies = vm.ApplyCount - appliesBefore;
            pushes = view.SelectionPushes - pushesBefore;
            Isolation.Check(shrunk && vm.SelectedItems.Count == Few && list.SelectedItems.Count == Few && chosen.All(vm.SelectedItems.Contains),
                $"選び直し (少ない選択): 選んでいない 1 個が消えたあと、同じ {Few} 個が選ばれたまま (ViewModel {vm.SelectedItems.Count} 個、一覧 {list.SelectedItems.Count} 個)");
            Isolation.Check(applies >= 1 && pushes <= 2 * applies,
                $"選び直し (少ない選択): ViewModel へ選択を渡した回数 {pushes} 回 (反映 {applies} 回。期待は反映 1 回につき 2 回まで)");
        }
        finally
        {
            service.Navigate(tab.Model, home);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(home), 30_000);
            Ui.WaitFor(300);
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                Console.WriteLine($"  info 選び直し: 作ったフォルダーを消せませんでした: {folder}");
            }
        }
    }
}
