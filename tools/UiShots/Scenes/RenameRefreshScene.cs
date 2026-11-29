using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// rename-refresh (Task 5 F4): 名前を打っている途中に、見張りの知らせで一覧が入れ替わる (行の追加と並び替え) と、欄が作り直されてフォーカスを失い、
/// 「欄を離れた」と同じ扱いで打ちかけの名前が確定しうる (外部レビューの読み)。本物のフォーカスは使えないので、製品の「欄がフォーカスを失った」の入口
/// (一覧に付けた <see cref="Keyboard.LostKeyboardFocusEvent"/> の受け手) に、WPF が出すのと同じ形の知らせを、入れ替えの最中 (ItemsApplied の中) と
/// 入れ替えのあと (Input の優先度。WPF がフォーカスを見直すとき) に、前の欄から出す。
/// 改名はシェルに渡さない (<see cref="ShellFileOps.RenameOverrideForHarness"/>: 呼ばれた回数を数えるだけ)。対象はハーネスの作業フォルダーのファイル。
/// 主張: 改名が出ていない / 欄が開いたまま / 打った文字が残っている / 新しい欄へフォーカスを戻す依頼が来た (差し込み口)。
/// 診断として、入れ替えの最中に前の欄がまだ一覧の中にあるか・DataContext は何かも書く。
/// 最後に (Task 5 F7)、窓を閉じ始めたときの確定 (<see cref="MainViewModel.CommitRenamesOnClose"/>) が、打ちかけの名前で改名を 1 回出すことも確かめる。
/// </summary>
internal sealed class RenameRefreshScene : IScene
{
    public string Name => "rename-refresh";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "打ちかけの名前: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "rename-refresh-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);
        foreach (var n in new[] { "b_メモ.txt", "c_予定.txt", "d_手順.txt" })
        {
            File.WriteAllBytes(Path.Combine(dir, n), new byte[8]);
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(dir, "b_メモ.txt"), out var where),
                $"打ちかけの名前: 対象はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var renames = new List<(string Path, string Name)>();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, newName) =>
            {
                renames.Add((path, newName));
                return null;
            },
        };
        services!.UseFileOpsForHarness(ops);
        var fileList = FileListOf(ViewOf(context, pane));
        var focused = new List<TextBox>();
        fileList.FocusRenameBoxOverride = focused.Add;
        FileItemViewModel? item = null;
        try
        {
            main.Service.Navigate(tab.Model, dir);
            Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(dir)
                               && vm.Status == TndFinder.Core.Listing.ListingStatus.Live && vm.Items.Count == 3, 10_000);
            Ui.WaitFor(400);
            item = Item(vm, "b_メモ.txt");
            vm.BeginRename(item);
            Ui.WaitFor(400);
            var list = fileList.ListControl;
            var oldBox = CellPart<TextBox>(Row(list, item), "RenameBox");
            oldBox.Text = "b_メモ_打ちかけ";
            oldBox.Select(4, 2);
            var typed = item.EditName;
            focused.Clear();

            string? during = null;
            var raisedDuring = false;
            void Raise(TextBox box) => box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, null)
            {
                RoutedEvent = Keyboard.LostKeyboardFocusEvent,
            });
            EventHandler<ItemsAppliedEventArgs> onApplied = (_, _) =>
            {
                if (raisedDuring)
                {
                    return;
                }
                raisedDuring = true;
                // 入れ替えの最中: 前の欄の状態を控えて、前の欄からフォーカスを失った知らせを出す
                during = $"前の欄は一覧の中 {oldBox.IsDescendantOf(list)}、DataContext {(oldBox.DataContext is FileItemViewModel f ? f.Name : oldBox.DataContext?.ToString() ?? "null")}";
                Raise(oldBox);
            };
            vm.ItemsApplied += onApplied;
            // 行の追加 (見張りの知らせ) と並び替え (降順)
            File.WriteAllBytes(Path.Combine(dir, "a_追加.txt"), new byte[8]);
            vm.Refresh();
            Ui.WaitUntil(() => vm.Items.Count == 4, 10_000);
            vm.SortBy(TndFinder.Core.Listing.ListingColumns.Name);
            Ui.WaitUntil(() => raisedDuring, 5_000);
            Ui.WaitFor(300);
            vm.ItemsApplied -= onApplied;
            // 入れ替えのあと (WPF がフォーカスを見直す Input の優先度) にも、前の欄から知らせを出す
            Dispatcher.CurrentDispatcher.Invoke(() => Raise(oldBox), DispatcherPriority.Input);
            Ui.WaitFor(400);
            Console.WriteLine($"  info 入れ替えの最中: {during ?? "反映が来なかった"}。入れ替えのあと: 前の欄は一覧の中 {oldBox.IsDescendantOf(list)}");

            var newBox = Row(list, item) is { } row ? CellPart<TextBox>(row, "RenameBox") : null;
            Isolation.Check(raisedDuring, "打ちかけの名前: 一覧の入れ替えが起きた (行の追加と並び替え)");
            Isolation.Check(renames.Count == 0, $"打ちかけの名前: 改名は出ていない (差し替えの呼ばれた回数 {renames.Count})");
            Isolation.Check(item.IsEditing && item.EditName == typed, $"打ちかけの名前: 欄は開いたまま (編集中 {item.IsEditing})、打った文字「{item.EditName}」が残る");
            Isolation.Check(newBox is not null && focused.Count >= 1 && ReferenceEquals(focused[^1], newBox) && newBox.Text == typed,
                $"打ちかけの名前: 新しい欄にフォーカスを戻す依頼 ({focused.Count} 回、欄の文字「{newBox?.Text}」)");
            Isolation.CheckOffScreen(context.Window, "打ちかけの名前の後");

            // Task 5 F7: 窓を閉じ始めたとき (終了の段 CommitRenames) は、打ちかけの名前を、欄を離れたときと同じく確定する (改名は差し替えに 1 回届く)
            main.CommitRenamesOnClose();
            Ui.WaitFor(200);
            Isolation.Check(renames.Count == 1 && renames[0].Name == typed && !item.IsEditing,
                $"閉じ始めの確定: 改名が 1 回出た ({renames.Count} 回、名前「{(renames.Count > 0 ? renames[0].Name : "")}」)、欄は閉じた (編集中 {item.IsEditing})");
        }
        finally
        {
            if (item is { IsEditing: true })
            {
                vm.CancelRename(item);
            }
            vm.SortBy(TndFinder.Core.Listing.ListingColumns.Name);
            fileList.FocusRenameBoxOverride = null;
            services.UseFileOpsForHarness(null);
            main.Service.Navigate(tab.Model, home);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }
}
