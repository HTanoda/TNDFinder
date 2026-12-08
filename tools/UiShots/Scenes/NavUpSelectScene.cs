using TndFinder.App.ViewModels;

namespace UiShots.Scenes;

/// <summary>
/// nav-up-select (W01): 上へ (Backspace / Alt+↑ と同じ <c>GoUp</c>)・戻る (<c>GoBack</c>) で祖先のフォルダーへ移ると、来たフォルダーの行が選ばれ、
/// その行へのフォーカスが頼まれる (エクスプローラーと同じ)。対照: 祖先でない所 (兄弟のフォルダー) から戻ったときは選ばない。
/// 移る先はハーネスの作業フォルダー (fixture) の中だけ。本物のフォーカスは差し込み口で控えるだけ (要手動確認)。
/// </summary>
internal sealed class NavUpSelectScene : IScene
{
    public string Name => "nav-up-select";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        var child = context.Fixture.Documents;
        var sibling = Path.Combine(context.Fixture.Root, "03_会議資料");
        // 移るだけで何も書かない: 移る先が確認用のフォルダー (fixture) の中に在ればよい
        if (!Isolation.Check(Directory.Exists(child) && Directory.Exists(sibling)
                && string.Equals(FileListViewModel.KeyOf(home), FileListViewModel.KeyOf(context.Fixture.Root), StringComparison.OrdinalIgnoreCase),
                "上へ・戻るの選択: 一覧は確認用のフォルダーを表示していて、移る先はその中に在る"))
        {
            return;
        }

        var selects = new List<string>();
        void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                selects.Add(s.ParsingName);
            }
        }
        list.ItemsApplied += OnApplied;
        var fileList = ListChecks.FileListOf(PaneChecks.ViewOf(context, pane));
        var rowFocus = new List<System.Windows.UIElement>();
        fileList.FocusRequestOverride = (kind, target) =>
        {
            if (kind == TndFinder.App.Controls.FileListView.FocusItemKind)
            {
                rowFocus.Add(target);
            }
        };
        try
        {
            void Settle(string path)
            {
                Ui.WaitUntil(() => string.Equals(FileListViewModel.KeyOf(list.Path), FileListViewModel.KeyOf(path), StringComparison.OrdinalIgnoreCase) && list.IsActive
                                   && list.Status is TndFinder.Core.Listing.ListingStatus.Live, 10_000);
                Ui.WaitFor(600);
            }

            void Expect(string label, string? expected)
            {
                var selected = list.SelectedItems.Select(i => i.Name).ToArray();
                Isolation.Check(expected is null ? selects.Count == 0 : selects.Count == 1 && string.Equals(selects[0], Path.Combine(home, expected), StringComparison.OrdinalIgnoreCase),
                    $"上へ・戻るの選択 ({label}): 一覧の反映で選ばれた行 {(selects.Count == 0 ? "なし" : string.Join(" / ", selects.Select(Path.GetFileName)))} (期待 {expected ?? "なし"})");
                if (expected is not null)
                {
                    Isolation.Check(selected.SequenceEqual(new[] { expected }),
                        $"上へ・戻るの選択 ({label}): 一覧の選択 {(selected.Length == 0 ? "なし" : string.Join(" / ", selected))}");
                    Isolation.Check(rowFocus.Count == 1 && rowFocus[0] is System.Windows.Controls.ListViewItem { DataContext: FileItemViewModel f } && f.Name == expected,
                        $"上へ・戻るの選択 ({label}): 来たフォルダーの行へのフォーカスの頼みが 1 回 (差し込み口 {rowFocus.Count} 回。本物のフォーカスは要手動確認)");
                }
                selects.Clear();
                rowFocus.Clear();
            }

            void Enter(string path)
            {
                main.Service.Navigate(tab.Model, path);
                Settle(path);
                selects.Clear();
                rowFocus.Clear();
            }

            // (1) 上へ
            Enter(child);
            main.Service.GoUp(tab.Model);
            Settle(home);
            Expect("上へ", "02_文書");

            // (2) 戻る (戻る先が祖先)
            Enter(child);
            main.Service.GoBack(tab.Model);
            Settle(home);
            Expect("戻る", "02_文書");

            // (3) 対照: 03_会議資料 → 02_文書 と移って戻る。戻る先は祖先でないので、何も選ばない
            Enter(sibling);
            main.Service.Navigate(tab.Model, child);
            Settle(child);
            selects.Clear();
            main.Service.GoBack(tab.Model);
            Settle(sibling);
            Expect("祖先でない所へ戻る (対照)", null);
        }
        finally
        {
            // 戻す移動も祖先へ移る (03_会議資料 → 確認用のフォルダー) ので、来たフォルダーへのフォーカスの頼みが出る。差し込み口は、それが済んでから外す
            if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
            {
                main.Service.Navigate(tab.Model, home);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(600);
            list.ItemsApplied -= OnApplied;
            fileList.FocusRequestOverride = null;
        }
    }
}
