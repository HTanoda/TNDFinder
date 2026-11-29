using System.Windows;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// menu-hidden-group (Task 5 F9): 待ちのあとに「この表示が見えているか・持ち主が同じか」を見ずに動く所。
/// (1) 右クリックのメニュー: メニューの前の確認 (<see cref="FileListView.MenuCheckOverride"/>。ネットワークのプローブの代わりに、場面が終わらせるまで待つ) の間に、
/// 表示を残している別の親タブへ切り替える → 前の親タブのメニューを開かない (<see cref="FileListView.ShowMenuOverride"/> が呼ばれない)。A → B → A と戻っても古い頼みは捨てる。
/// 切り替えなければ開く (対照)。本物のメニューは開かない。
/// (2) 行へのフォーカス (作成のあとの選択 → Loaded で行へ): その前に親タブを切り替える → 隠れた表示の行へフォーカスを頼まない。
/// (3) ペインがアクティブになったときのフォーカス (<see cref="FileListView.FocusForActivation"/>。「他 N ▾」を閉じたあと Loaded で呼ばれる) を、隠れた表示に頼まない。
/// フォーカスはすべて差し込み口 (<see cref="FileListView.FocusRequestOverride"/>) で数えるだけ (本物のフォーカスは動かさない)。作成は差し替え (何も作らない)。
/// </summary>
internal sealed class MenuHiddenGroupScene : IScene
{
    public string Name => "menu-hidden-group";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var pane = group1.Panes[0];
        var vm = pane.ActiveTab!.List!;
        var fileList = FileListOf(ViewOf(context, pane));
        var shown = new List<(bool Items, bool Shell)>();
        var focus = new List<(string Kind, UIElement Target)>();
        TaskCompletionSource<bool>? gate = null;
        fileList.MenuCheckOverride = _ =>
        {
            gate = new TaskCompletionSource<bool>();
            return gate.Task;
        };
        fileList.ShowMenuOverride = (items, shell) => shown.Add((items, shell));
        fileList.FocusRequestOverride = (kind, target) => focus.Add((kind, target));
        using var worker = new ShellStaWorker();
        try
        {
            void Settle()
            {
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(300);
            }

            void Menu(string label, Action? during, bool expectShown)
            {
                shown.Clear();
                gate = null;
                vm.SetSelection(new[] { Item(vm, "見積書.xlsx") });
                fileList.ShowMenu(new Point(0, 0), forItems: true);
                if (!Isolation.Check(gate is not null && shown.Count == 0, $"メニュー ({label}): 確認を待っている (まだ開いていない)"))
                {
                    return;
                }
                during?.Invoke();
                gate!.SetResult(true);
                Ui.WaitFor(200);
                Isolation.Check(expectShown ? shown.Count == 1 : shown.Count == 0,
                    $"メニュー ({label}): 開いた回数 {shown.Count} (期待 {(expectShown ? 1 : 0)})");
            }

            // ---- (1) 右クリックのメニュー ----
            Menu("切り替えない (対照)", null, expectShown: true);
            Menu("待つ間に別の親タブへ", () =>
            {
                service.ActivateGroup(group2.Model);
                Settle();
            }, expectShown: false);
            service.ActivateGroup(group1.Model);
            Settle();
            Menu("待つ間に別の親タブへ行って戻った (A → B → A)", () =>
            {
                service.ActivateGroup(group2.Model);
                Settle();
                service.ActivateGroup(group1.Model);
                Settle();
            }, expectShown: false);

            // ---- (2) 作成のあとの選択 → 行へのフォーカス (Loaded) の前に、別の親タブへ ----
            var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
            {
                // 何も作らない。今ある「02_文書」を作れたことにする (一覧の反映で選ばれ、行へフォーカスを頼む経路)
                CreateOverrideForHarness = (dir, _, _) => new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, "02_文書")),
            };
            main.Services!.UseFileOpsForHarness(ops);
            var switched = false;
            void SwitchAfterView(object? sender, ItemsAppliedEventArgs e)
            {
                // 一覧の表示 (先に購読している) が行へのフォーカスを Loaded に積んだあと、同じ反映の中で親タブを切り替える
                if (e.Select is not null && !switched)
                {
                    switched = true;
                    service.ActivateGroup(group2.Model);
                }
            }
            vm.ItemsApplied += SwitchAfterView;
            focus.Clear();
            try
            {
                var create = vm.CreateItemAsync("02_文書", folder: true);
                Ui.WaitUntil(() => create.IsCompleted && switched, 10_000);
                Settle();
            }
            finally
            {
                vm.ItemsApplied -= SwitchAfterView;
                main.Services!.UseFileOpsForHarness(null);
            }
            var hiddenItemFocus = focus.Where(f => f.Kind == FileListView.FocusItemKind).ToArray();
            Isolation.Check(switched && !fileList.IsVisible && hiddenItemFocus.Length == 0,
                $"行へのフォーカス: 親タブを切り替えたあと、隠れた表示の行へは頼まない ({hiddenItemFocus.Length} 回、表示は隠れている {!fileList.IsVisible})");

            // ---- (3) 隠れた表示へのアクティブ化のフォーカス ----
            focus.Clear();
            fileList.FocusForActivation(null);
            Isolation.Check(focus.Count == 0, $"アクティブ化のフォーカス: 隠れた表示には頼まない ({focus.Count} 回)");

            service.ActivateGroup(group1.Model);
            Settle();
            focus.Clear();
            fileList.FocusForActivation(null);
            Isolation.Check(focus.Count == 1 && focus[0].Kind == FileListView.FocusForActivationKind,
                $"アクティブ化のフォーカス (対照): 見えている表示には 1 回 ({focus.Count} 回)");

            // ---- (4) 修正 T5: 同じタブの中での行き来・選択の変化 ----
            var tab = pane.ActiveTab!;
            var home = tab.Model.IntendedPath!;
            void Navigate(string path)
            {
                service.Navigate(tab.Model, path);
                Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(path)
                                   && vm.Status == TndFinder.Core.Listing.ListingStatus.Live, 10_000);
                Ui.WaitFor(300);
            }
            Menu("待つ間に同じタブで別のフォルダーへ行って戻った", () =>
            {
                Navigate(context.Fixture.Documents);
                Navigate(home);
            }, expectShown: false);
            Menu("待つ間に別の行を選んだ", () => vm.SetSelection(new[] { Item(vm, "メモ.txt") }), expectShown: false);

            // 一覧へのフォーカス (選択が無ければ先頭を選んで Loaded で行へ) の前に、別の親タブへ
            focus.Clear();
            fileList.ListControl.UnselectAll();
            fileList.FocusList();
            service.ActivateGroup(group2.Model);
            Settle();
            var listFocus = focus.Count(f => f.Kind == FileListView.FocusListKind);
            Isolation.Check(listFocus == 0, $"一覧へのフォーカス: 後回しの間に親タブを切り替えたら、隠れた表示の行へは頼まない ({listFocus} 回)");
            service.ActivateGroup(group1.Model);
            Settle();

            // 修正 T12: 一覧へのフォーカスの後回しの間に、同じタブで別のフォルダーへ移った (表示は隠れない)
            focus.Clear();
            fileList.ListControl.UnselectAll();
            fileList.FocusList();
            service.Navigate(tab.Model, context.Fixture.Documents);
            Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(context.Fixture.Documents)
                               && vm.Status == TndFinder.Core.Listing.ListingStatus.Live, 10_000);
            Ui.WaitFor(300);
            var movedFocus = focus.Count(f => f.Kind == FileListView.FocusListKind);
            Isolation.Check(movedFocus == 0, $"一覧へのフォーカス: 後回しの間に同じタブで別のフォルダーへ移ったら頼まない ({movedFocus} 回)");
            Navigate(home);

            // 名前の変更の欄へのフォーカス (Loaded) の前に、別の親タブへ
            var boxes = new List<System.Windows.Controls.TextBox>();
            fileList.FocusRenameBoxOverride = boxes.Add;
            var memo = Item(vm, "メモ.txt");
            vm.BeginRename(memo);
            service.ActivateGroup(group2.Model);
            Settle();
            Isolation.Check(boxes.Count == 0, $"名前の変更の欄へのフォーカス: 後回しの間に親タブを切り替えたら頼まない ({boxes.Count} 回)");
            if (memo.IsEditing)
            {
                vm.CancelRename(memo);
            }
            service.ActivateGroup(group1.Model);
            Settle();

            // 開く・プロパティ: 確認 (プローブの代わり。場面が終わらせるまで待つ) の間に、同じタブで別のフォルダーへ移った
            TaskCompletionSource<bool>? reach = null;
            vm.ReachabilityOverride = () =>
            {
                reach = new TaskCompletionSource<bool>();
                return reach.Task;
            };
            var shownProps = new List<string[]>();
            vm.ShowPropertiesOverride = shownProps.Add;
            var folder = Item(vm, "02_文書");
            var open = vm.OpenAsync(folder);
            Navigate(context.Fixture.Photos);
            reach!.SetResult(true);
            Ui.WaitUntil(() => open.IsCompleted, 5000);
            Ui.WaitFor(300);
            Isolation.Check(FileListViewModel.KeyOf(tab.Model.IntendedPath!) == FileListViewModel.KeyOf(context.Fixture.Photos),
                $"開く: 確認の間にタブが移ったら、前のフォルダーの項目へは移動しない (タブのフォルダー {Path.GetFileName(tab.Model.IntendedPath)})");
            Navigate(home);
            vm.SetSelection(new[] { Item(vm, "見積書.xlsx") });
            reach = null;
            var props = vm.PropertiesAsync();
            Navigate(context.Fixture.Photos);
            reach!.SetResult(true);
            Ui.WaitUntil(() => props.IsCompleted, 5000);
            Isolation.Check(shownProps.Count == 0, $"プロパティ: 確認の間にタブが移ったら出さない ({shownProps.Count} 回)");
            Navigate(home);
            vm.SetSelection(new[] { Item(vm, "見積書.xlsx") });
            reach = null;
            props = vm.PropertiesAsync();
            reach!.SetResult(true);
            Ui.WaitUntil(() => props.IsCompleted, 5000);
            Isolation.Check(shownProps.Count == 1 && shownProps[0].Length == 1 && Path.GetFileName(shownProps[0][0]) == "見積書.xlsx",
                $"プロパティ (対照): 移らなければ押したときの選択で出す ({shownProps.Count} 回)");

            // 最終レビュー B の FB5: 複数選択の Enter。1 つ目の確認の間に同じタブで別のフォルダーへ移ったら、残りも開かない (ファイルを開く・フォルダーを新しいタブで)。
            // ファイルを開くのは差し替え (控えるだけ。本物のアプリは起動しない)
            var launched = new List<string>();
            vm.LaunchOverride = launched.Add;
            Navigate(home);
            var reachCalls = 0;
            vm.ReachabilityOverride = () =>
            {
                reachCalls++;
                if (reachCalls == 1)
                {
                    reach = new TaskCompletionSource<bool>();
                    return reach.Task;
                }
                return Task.FromResult(true);
            };
            var tabsBefore = pane.Tabs.Count;
            reach = null;
            vm.SetSelection(new[] { Item(vm, "見積書.xlsx"), Item(vm, "メモ.txt"), Item(vm, "02_文書") });
            var multi = vm.OpenSelectionAsync();
            Navigate(context.Fixture.Photos);
            reach!.SetResult(true);
            Ui.WaitUntil(() => multi.IsCompleted, 5000);
            Settle();
            Isolation.Check(launched.Count == 0 && pane.Tabs.Count == tabsBefore,
                $"複数の Enter: 1 つ目の確認の間にタブが移ったら、残りも開かない (開いたファイル {launched.Count} 個、増えたタブ {pane.Tabs.Count - tabsBefore} 枚。期待 0 / 0)");
            // 修正前に開いた背景のタブは閉じて、あとの場面へ残さない
            foreach (var extra in pane.Tabs.Skip(tabsBefore).Select(t => t.Model).ToList())
            {
                service.CloseTab(extra);
            }
            Settle();
            launched.Clear();
            // 対照: 移らなければ両方のファイルを開く
            Navigate(home);
            reachCalls = 1;
            vm.SetSelection(new[] { Item(vm, "見積書.xlsx"), Item(vm, "メモ.txt") });
            multi = vm.OpenSelectionAsync();
            Ui.WaitUntil(() => multi.IsCompleted, 5000);
            Isolation.Check(launched.Select(Path.GetFileName).SequenceEqual(new[] { "見積書.xlsx", "メモ.txt" }),
                $"複数の Enter (対照): 移らなければ選んだファイルを全部開く ({string.Join(" / ", launched.Select(Path.GetFileName))})");
            Isolation.CheckOffScreen(context.Window, "menu-hidden-group の後");
        }
        finally
        {
            fileList.MenuCheckOverride = null;
            fileList.ShowMenuOverride = null;
            fileList.FocusRequestOverride = null;
            fileList.FocusRenameBoxOverride = null;
            vm.ReachabilityOverride = null;
            vm.ShowPropertiesOverride = null;
            vm.LaunchOverride = null;
            if (!string.Equals(pane.ActiveTab?.Model.IntendedPath, null, StringComparison.Ordinal) && pane.ActiveTab is { } t
                && !string.Equals(FileListViewModel.KeyOf(t.Model.IntendedPath!), FileListViewModel.KeyOf(context.Fixture.Root), StringComparison.OrdinalIgnoreCase)
                && ReferenceEquals(t, pane.Tabs[0]))
            {
                service.Navigate(t.Model, context.Fixture.Root);
            }
            if (!ReferenceEquals(main.ActiveGroup, group1))
            {
                service.ActivateGroup(group1.Model);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }
}
