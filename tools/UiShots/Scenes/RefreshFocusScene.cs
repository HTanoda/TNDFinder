using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.OverlayChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// refresh-focus (最終レビュー B の FB1): 作成のあとの一覧の読み直しが届いたときの「行へのフォーカス」と「名前の変更の開始」は、キーボード フォーカスが
/// ほかの生きている要素 (「＋」の名前の欄など) にあるときは取らない。どこにも無い・一覧の中にあるときは今までどおり取る。
/// フォーカスの持ち主は差し込み口 (<see cref="FileListView.FocusOwnerOverride"/>) で答え、本物のフォーカスは動かさない。行へのフォーカス・名前の変更の欄への
/// フォーカスは差し込み口で数える。作成は差し替え (今ある「02_文書」を作れたことにする。何も作らない)。
/// 筋書き A: 「＋」で 1 つ目を作った直後に「＋」をもう一度開いて 2 つ目の名前を打っている間に、1 つ目の読み直しが届く → 2 つ目の箱は開いたまま、名前も残る。
/// </summary>
internal sealed class RefreshFocusScene : IScene
{
    public string Name => "refresh-focus";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var pane = main.ActiveGroup!.Panes[0];
        var vm = pane.ActiveTab!.List!;
        var view = ViewOf(context, pane);
        var fileList = FileListOf(view);
        // アクティブなタブの「+」(窓の上の行のボタン・名前の欄と、その ViewModel。R09)
        var bar = AddressRows.TopBar(context.Window);
        var item = AddressRows.TopVm(pane.ActiveTab!).NewItem;
        var itemFocus = new List<string>();
        var boxFocus = new List<TextBox>();
        var nameFocus = new List<TextBox>();
        fileList.FocusRequestOverride = (kind, _) => itemFocus.Add(kind);
        fileList.FocusRenameBoxOverride = boxFocus.Add;
        bar.NewItemFocusOverride = nameFocus.Add;
        bar.FocusListRequestOverride = () => { };
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            CreateOverrideForHarness = (dir, _, _) => new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, "02_文書")),
        };
        main.Services!.UseFileOpsForHarness(ops);
        try
        {
            void Settle()
            {
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(400);
            }

            void Create(string label, Func<IInputElement?> owner, bool expectFocus)
            {
                itemFocus.Clear();
                fileList.FocusOwnerOverride = owner;
                var task = vm.CreateItemAsync("一つ目_確認用", folder: true);
                Ui.WaitUntil(() => task.IsCompleted, 10_000);
                Settle();
                var count = itemFocus.Count(k => k == FileListView.FocusItemKind);
                Isolation.Check(expectFocus ? count == 1 : count == 0,
                    $"読み直しのあとの行へのフォーカス ({label}): 頼んだ回数 {count} (期待 {(expectFocus ? 1 : 0)})、選ばれた行 {string.Join(" / ", vm.SelectedItems.Select(i => i.Name))}");
            }

            // 筋書き A: 2 つ目の「＋」が開いていて、その名前の欄がフォーカスを持っている
            item.Open();
            Ui.WaitFor(300);
            item.Name = "二つ目_打ちかけ";
            var nameBox = bar.NewItemNameInput;
            Create("持ち主は 2 つ目の「＋」の名前の欄", () => nameBox, expectFocus: false);
            Isolation.Check(item.IsOpen && item.Name == "二つ目_打ちかけ",
                $"筋書き A: 2 つ目の「＋」は開いたまま ({item.IsOpen})、打った名前「{item.Name}」が残っている");
            item.Close();
            Settle();

            Create("持ち主はどこにも無い", () => null, expectFocus: true);
            Create("持ち主は一覧の中", () => fileList.ListControl, expectFocus: true);

            // 読み直し由来の名前の変更の開始 (Ctrl+Shift+N のあと)
            void NewFolder(string label, Func<IInputElement?> owner, bool expectRename)
            {
                boxFocus.Clear();
                fileList.FocusOwnerOverride = owner;
                var task = vm.NewFolderAsync();
                Ui.WaitUntil(() => task.IsCompleted, 10_000);
                Settle();
                var editing = vm.Items.Where(i => i.IsEditing).Select(i => i.Name).ToArray();
                Isolation.Check(expectRename ? editing.Length == 1 && boxFocus.Count == 1 : editing.Length == 0 && boxFocus.Count == 0,
                    $"読み直しのあとの名前の変更の開始 ({label}): 編集中 {(editing.Length == 0 ? "なし" : string.Join(" / ", editing))}、欄へのフォーカス {boxFocus.Count} 回 (期待 {(expectRename ? "始まる" : "始まらない")})");
                foreach (var i in vm.Items.Where(i => i.IsEditing))
                {
                    vm.CancelRename(i);
                }
            }
            NewFolder("持ち主はよその欄", () => nameBox, expectRename: false);
            NewFolder("持ち主はどこにも無い", () => null, expectRename: true);
        }
        finally
        {
            item.Close();
            fileList.FocusRequestOverride = null;
            fileList.FocusRenameBoxOverride = null;
            fileList.FocusOwnerOverride = null;
            bar.NewItemFocusOverride = null;
            bar.FocusListRequestOverride = null;
            main.Services!.UseFileOpsForHarness(null);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }
}
