using TndFinder.App.ViewModels;
using TndFinder.Shell;

namespace UiShots.Scenes;

/// <summary>
/// create-select-switch (Task 5 F3): 新規作成 (「+」・Ctrl+Shift+N) と名前の変更の確定を出したあと、終わる前に同じタブで別のフォルダーへ移ると、
/// 作成の結果 (の名前) が移った先の同じ名前の既存の項目に当たり、その項目が選ばれる・名前の変更が始まる、を作る。
/// 作成・改名はシェルに渡さない (<see cref="ShellFileOps.CreateOverrideForHarness"/> / <see cref="ShellFileOps.RenameOverrideForHarness"/>):
/// 差し替えの中で同じタブを、ハーネスの作業フォルダーに作った「同じ名前の項目のあるフォルダー」へ移してから、元のフォルダーにできたことにして答える (何も作らない・変えない)。
/// 主張: 移った先の一覧の反映で、どの行も選ばれない (ItemsApplied の Select が無い) / 名前の変更が始まらない。対照: 移らなければ選ばれる。
/// </summary>
internal sealed class CreateSelectSwitchScene : IScene
{
    public string Name => "create-select-switch";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "作成のあとの選択: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var other = Path.Combine(work, "create-select-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(Path.Combine(other, "作業中"));
        Directory.CreateDirectory(Path.Combine(other, "新しいフォルダー"));
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(other, "作業中"), out var where) && list.CanModify,
                $"作成のあとの選択: 移る先はハーネスの今回の作業フォルダーの中 ({where})、一覧は変更できる"))
        {
            return;
        }

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        services!.UseFileOpsForHarness(ops);
        var selects = new List<string>();
        void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                selects.Add(s.ParsingName);
            }
        }
        list.ItemsApplied += OnApplied;
        // 一覧の本物のフォーカス (行の Focus()、名前の変更の欄の Focus() / Keyboard.Focus()) は利用者の入力を奪うので、差し込み口で控えるだけにする
        var fileList = ListChecks.FileListOf(PaneChecks.ViewOf(context, pane));
        var rowFocus = new List<System.Windows.UIElement>();
        var boxFocus = new List<System.Windows.Controls.TextBox>();
        fileList.FocusRequestOverride = (kind, target) =>
        {
            if (kind == TndFinder.App.Controls.FileListView.FocusItemKind)
            {
                rowFocus.Add(target);
            }
        };
        fileList.FocusRenameBoxOverride = boxFocus.Add;
        try
        {
            void Settle(string path)
            {
                Ui.WaitUntil(() => string.Equals(FileListViewModel.KeyOf(list.Path), FileListViewModel.KeyOf(path), StringComparison.OrdinalIgnoreCase) && list.IsActive
                                   && list.Status is TndFinder.Core.Listing.ListingStatus.Live, 10_000);
                Ui.WaitFor(600);
            }

            void Back()
            {
                main.Service.Navigate(tab.Model, home);
                Settle(home);
            }

            void Expect(string label, bool moved)
            {
                var editing = list.Items.Where(i => i.IsEditing).Select(i => i.Name).ToArray();
                Isolation.Check(moved ? selects.Count == 0 : selects.Count == 1,
                    $"作成のあとの選択 ({label}): 一覧の反映で選ばれた行 {(selects.Count == 0 ? "なし" : string.Join(" / ", selects.Select(Path.GetFileName)))}"
                    + $" (期待 {(moved ? "なし" : "1 行")})");
                Isolation.Check(editing.Length == 0 || !moved,
                    $"作成のあとの選択 ({label}): 名前の変更は始まっていない ({(editing.Length == 0 ? "なし" : string.Join(" / ", editing))})");
                foreach (var i in list.Items.Where(i => i.IsEditing))
                {
                    list.CancelRename(i);
                }
                selects.Clear();
            }

            // (1) 「+」: 作る間に別のフォルダーへ
            ops.CreateOverrideForHarness = (dir, name, folder) =>
            {
                main.Service.Navigate(tab.Model, other);
                return new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, name));
            };
            var t1 = list.CreateItemAsync("作業中", folder: true);
            Ui.WaitUntil(() => t1.IsCompleted, 10_000);
            Settle(other);
            Expect("「+」で作る間に移った", moved: true);
            Back();

            // (2) Ctrl+Shift+N: 作る間に別のフォルダーへ (移らなければ名前の変更が始まる経路)
            var t2 = list.NewFolderAsync();
            Ui.WaitUntil(() => t2.IsCompleted, 10_000);
            Settle(other);
            Expect("Ctrl+Shift+N で作る間に移った", moved: true);
            Back();

            // (3) 名前の変更の確定: 変える間に別のフォルダーへ
            ops.CreateOverrideForHarness = null;
            ops.RenameOverrideForHarness = (path, newName) =>
            {
                main.Service.Navigate(tab.Model, other);
                return Path.Combine(Path.GetDirectoryName(path)!, newName);
            };
            var memo = list.Items.First(i => !i.IsDirectory);
            memo.EditName = "作業中";
            memo.IsEditing = true;
            var t3 = list.CommitRenameAsync(memo);
            Ui.WaitUntil(() => t3.IsCompleted, 10_000);
            Settle(other);
            Expect("名前の変更の確定の間に移った", moved: true);
            Back();

            // (4) 対照: 移らなければ、できた項目 (今あるフォルダー「02_文書」を作れたことにする) が選ばれる
            ops.RenameOverrideForHarness = null;
            ops.CreateOverrideForHarness = (dir, name, _) => new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, name));
            rowFocus.Clear();
            var t4 = list.CreateItemAsync("02_文書", folder: true);
            Ui.WaitUntil(() => t4.IsCompleted, 10_000);
            Ui.WaitUntil(() => selects.Count > 0, 5_000);
            Ui.WaitUntil(() => rowFocus.Count > 0, 5_000);
            Expect("移らない (対照)", moved: false);
            Isolation.Check(rowFocus.Count == 1 && rowFocus[0] is System.Windows.Controls.ListViewItem { DataContext: FileItemViewModel { Name: "02_文書" } },
                $"作成のあとの選択 (移らない、対照): できた行へのフォーカスの頼みが 1 回 (差し込み口 {rowFocus.Count} 回。本物のフォーカスは要手動確認)");

            // (5) 対照: Ctrl+Shift+N で移らなければ、できた項目 (今ある「02_文書」を作れたことにする) で名前の変更が始まる
            ops.CreateOverrideForHarness = (dir, _, _) => new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, "02_文書"));
            boxFocus.Clear();
            var t5 = list.NewFolderAsync();
            Ui.WaitUntil(() => t5.IsCompleted, 10_000);
            Ui.WaitUntil(() => list.Items.Any(i => i.IsEditing), 5_000);
            Ui.WaitUntil(() => boxFocus.Count > 0, 5_000);
            var editing = list.Items.Where(i => i.IsEditing).Select(i => i.Name).ToArray();
            Isolation.Check(editing.SequenceEqual(new[] { "02_文書" }),
                $"作成のあとの選択 (Ctrl+Shift+N で移らない、対照): 名前の変更が始まった行 {(editing.Length == 0 ? "なし" : string.Join(" / ", editing))}");
            Isolation.Check(boxFocus.Count == 1 && boxFocus[0].Name == "RenameBox",
                $"作成のあとの選択 (Ctrl+Shift+N で移らない、対照): 名前の変更の欄へのフォーカスの頼みが 1 回 (差し込み口 {boxFocus.Count} 回。本物のフォーカスは要手動確認)");
            Expect("Ctrl+Shift+N で移らない (対照)", moved: false);
        }
        finally
        {
            list.ItemsApplied -= OnApplied;
            fileList.FocusRequestOverride = null;
            fileList.FocusRenameBoxOverride = null;
            ops.CreateOverrideForHarness = null;
            ops.RenameOverrideForHarness = null;
            services.UseFileOpsForHarness(null);
            if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
            {
                main.Service.Navigate(tab.Model, home);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        }
    }
}
