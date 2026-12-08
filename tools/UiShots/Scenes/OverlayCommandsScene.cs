using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.Core.Layout;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.OverlayChecks;

namespace UiShots.Scenes;

/// <summary>
/// overlay-commands (feedback-3 Task 2 の修正 S3 の 1): 重ね層が開いている間に、キー・マウスの割当の命令が下のペインへ届く経路。
/// 自分の窓 (親タブ 2 つ × 各 4 ペイン) に製品と同じ <see cref="KeyBindingService"/> をつなぐ (どの一覧のフォーカスの依頼も先に差し込み口で受け、本物のフォーカスは動かさない)。
/// 命令は <see cref="KeyBindingService.HandleKey"/> / <see cref="KeyBindingService.HandleMouse"/> を、フォーカスの持ち主 (欄) を渡して直接呼ぶ (合成入力は使わない)。
/// 主張: 命令として実行されるキー (Alt+↑・Ctrl+1) とマウスの戻るボタン (中身の上で押した) は、先に重ね層を閉じてから実行する (理由「命令」、持ち主はフォーカスを戻さない、
/// 「＋」の打ちかけの名前は捨てる)。欄が自分で使うキー (Ctrl+A・Tab・Enter・Esc 以外の命令にならないキー) は命令にならず、重ね層は開いたまま。
/// 修正前のコードは命令を実行するだけで重ね層を閉じないので、Alt+↑ のあとも「＋」は開いたまま (タブは親フォルダーへ移っている)。
/// </summary>
internal sealed class OverlayCommandsScene : IScene
{
    public string Name => "overlay-commands";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3, groups: 2);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var host = Host(window);
        var listRequests = new List<string>();
        foreach (var v in PaneViews(window))
        {
            ListOf(v).FocusRequestOverride = (kind, _) => listRequests.Add(kind);
        }
        // 製品と同じ命令の登録簿 (Session と同じ登録)
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterTabCommands(registry);
        TndFinder.App.App.RegisterListCommands(registry);
        TndFinder.App.App.RegisterViewCommands(registry);
        // ペインの切り替え (製品では App の非公開の登録。同じ中身)
        registry.Register(CommandIds.Pane(1), c => c.Main.ActivatePaneNumber(1));
        // 検索の窓の代わり (Task 6 までは製品に無い): 重ね層に空の Border を出すだけ。主窓の中身を基準にする
        var palette = new Border { Width = 200, Height = 40 };
        registry.Register(CommandIds.PaletteTabs, _ => host.Show(palette, (FrameworkElement)window.Content, OverlayAlign.BottomLeft, 0, _ => { }));
        // アクティブなペインを変えて、かつ小窓を開くコマンドの代わり (Ctrl+2 の pane.2 に入れる。この場面のほかの主張は pane.2 を使わない)
        registry.Register(CommandIds.Pane(2), c =>
        {
            c.Main.ActivatePaneNumber(2);
            host.Show(palette, (FrameworkElement)window.Content, OverlayAlign.BottomLeft, 0, _ => { });
        });
        var keys = new KeyBindingService(Keymap.Default, registry);
        keys.Attach(window, main);
        Ui.WaitFor(300);

        var pane = main.ActiveGroup!.Panes[0];
        var view = ViewOf(window, pane)!;
        // アクティブなタブの「+」の働き: 窓の上の行のボタン・箱・差し込み口と、その ViewModel (R09)
        var bar = AddressRows.TopBar(window);
        var strip = PaneChecks.StripOf(view);
        var item = AddressRows.TopVm(pane.ActiveTab!).NewItem;
        var barRequests = new List<string>();
        bar.NewItemFocusOverride = _ => { };
        bar.FocusListRequestOverride = () => barRequests.Add("list");
        strip.OverflowListControl.FocusBoxOverride = _ => { };
        var stripRequests = 0;
        strip.FocusListRequestOverride = () => stripRequests++;
        var name = bar.NewItemNameInput;
        try
        {
            void OpenNew()
            {
                ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Ui.WaitFor(300);
            }

            // 欄が自分で使うキーは命令にならない: 開いたまま
            OpenNew();
            item.Name = "打ちかけ_重ね層";
            var editing = keys.HandleKey(Key.A, ModifierKeys.Control, name, isRepeat: false);
            var tab = keys.HandleKey(Key.Tab, ModifierKeys.None, name, isRepeat: false);
            var up = keys.HandleKey(Key.Up, ModifierKeys.None, name, isRepeat: false);
            Isolation.Check(!editing && !tab && !up && host.IsShowing(bar.NewItemContent) && item.IsOpen,
                $"欄のキー (Ctrl+A {editing}・Tab {tab}・↑ {up}) は命令にならず、「＋」は開いたまま");

            // Alt+↑ (上へ): 先に閉じてから移る
            var before = pane.ActiveTab!.IntendedPath;
            var listRequestsBefore = listRequests.Count;
            var ran = keys.HandleKey(Key.Up, ModifierKeys.Alt, name, isRepeat: false);
            var closedFirst = !host.IsOpen && host.LastCloseReason == OverlayCloseReason.Command && !item.IsOpen;
            Ui.WaitUntil(() => !string.Equals(pane.ActiveTab!.IntendedPath, before, StringComparison.OrdinalIgnoreCase) && Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var after = pane.ActiveTab!.IntendedPath;
            Isolation.Check(ran && closedFirst && host.ChildCount == 0 && barRequests.Count == 0,
                $"Alt+↑ (命令): 先に「＋」を閉じた (閉じていた {closedFirst}、理由 {host.LastCloseReason})、一覧へのフォーカスの依頼なし ({barRequests.Count})");
            Isolation.Check(!string.Equals(after, before, StringComparison.OrdinalIgnoreCase),
                $"Alt+↑ の命令は実行された (タブのフォルダー {Path.GetFileName(before)} → {Path.GetFileName(after) ?? after})");
            // 最終レビュー C の 3 (FC3): 命令で重ね層を閉じたら、命令のあとでアクティブなペインの一覧へフォーカスを頼む (キーの行き先が窓そのものに落ちない)。
            // 頼み方は既にある規則 (ハーネスの窓はフォーカスを持たないので「窓の論理フォーカスだけ」)。差し込み口で数えるだけ
            // 0.8.3 (W01): 上へ移った先で来たフォルダーを選び、その行へのフォーカスを 1 回頼む ("item") のは、閉じたあとの頼みとは別に数える
            var afterClose = listRequests.Skip(listRequestsBefore).ToList();
            Isolation.Check(afterClose.Count(k => k != "item") == 1 && afterClose.Count(k => k == "item") <= 1,
                $"Alt+↑ で「＋」を閉じたあと、アクティブなペインの一覧へフォーカスを 1 回頼んだ ([{string.Join(", ", afterClose)}]。本物のフォーカスとその後の ↓ は要手動確認)");

            // マウスの戻るボタンを中身 (名前の欄) の上で押した: 先に閉じてから戻る
            OpenNew();
            var backFrom = pane.ActiveTab!.IntendedPath;
            var back = keys.HandleMouse(MouseButton.XButton1, ModifierKeys.None, name);
            var closedBack = !host.IsOpen && host.LastCloseReason == OverlayCloseReason.Command && !item.IsOpen;
            Ui.WaitUntil(() => !string.Equals(pane.ActiveTab!.IntendedPath, backFrom, StringComparison.OrdinalIgnoreCase) && Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            Isolation.Check(back && closedBack && string.Equals(pane.ActiveTab!.IntendedPath, before, StringComparison.OrdinalIgnoreCase) && barRequests.Count == 0,
                $"マウスの戻るボタン (中身の上): 先に「＋」を閉じ (理由 {host.LastCloseReason})、戻った ({Path.GetFileName(pane.ActiveTab!.IntendedPath)})、依頼なし");

            // 「他 N ▾」の一覧を開いたまま Ctrl+1 (ペイン 1 へ): 先に一覧を閉じる
            pane.TabList.ToggleCommand.Execute(null);
            Ui.WaitFor(300);
            var opened = host.IsShowing(strip.OverflowListControl);
            var ctrl1 = keys.HandleKey(Key.D1, ModifierKeys.Control, strip.OverflowListControl.FilterInput, isRepeat: false);
            Ui.WaitFor(300);
            Isolation.Check(opened && ctrl1 && !host.IsOpen && host.LastCloseReason == OverlayCloseReason.Command && !pane.TabList.IsOpen && stripRequests == 0,
                $"一覧を開いたまま Ctrl+1 (命令): 先に一覧を閉じた (理由 {host.LastCloseReason})、一覧の持ち主のフォーカスの依頼なし ({stripRequests})");

            // 設計書 5.5 の直し: 「他 N ▾」の一覧を開いたまま Ctrl+T (小窓を開くコマンド): 一覧を閉じ、検索の窓を出し、一覧 (FileListView) へのフォーカスは頼まない。
            // 直す前のコードは、閉じたので命令のあとで一覧へのフォーカスを 1 回頼み、開いたばかりの欄から奪う
            pane.TabList.ToggleCommand.Execute(null);
            Ui.WaitFor(300);
            var openedT = host.IsShowing(strip.OverflowListControl);
            var listBeforeT = listRequests.Count;
            var ctrlT = keys.HandleKey(Key.T, ModifierKeys.Control, strip.OverflowListControl.FilterInput, isRepeat: false);
            Ui.WaitFor(300); // Loaded より下の優先度まで流す
            var afterT = listRequests.Skip(listBeforeT).ToList();
            Isolation.Check(openedT && ctrlT && !pane.TabList.IsOpen && host.IsShowing(palette),
                $"一覧を開いたまま Ctrl+T: 一覧は閉じ (開いていた {openedT} → {pane.TabList.IsOpen})、層は検索の窓の代わりを出している ({host.IsShowing(palette)})");
            Isolation.Check(afterT.Count == 0,
                $"Ctrl+T で小窓を開いたあと、一覧へのフォーカスの頼みは増えない ([{string.Join(", ", afterT)}])");
            host.Close(palette);
            Ui.WaitFor(100);

            // 直し 1 回目: コマンドより前に積まれた頼み (ここでは OnMainPropertyChanged が、ペインの切り替わりで積む物) も、小窓を開いたら取り消す。
            // 直す前のコードは、Run の頼みは出さないが、積んで在った頼みが Loaded で走り、一覧へのフォーカスを 1 回頼む
            var group = main.ActiveGroup!;
            var listBefore2 = listRequests.Count;
            var ctrl2 = keys.HandleKey(Key.D2, ModifierKeys.Control, window, isRepeat: false);
            Ui.WaitFor(300); // Loaded より下の優先度まで流す
            var after2 = listRequests.Skip(listBefore2).ToList();
            Isolation.Check(ctrl2 && host.IsShowing(palette) && ReferenceEquals(main.ActivePane, group.Panes[1]) && after2.Count == 0,
                $"ペインを切り替えて小窓を開くコマンド (Ctrl+2): 層は出している ({host.IsShowing(palette)})、アクティブはペイン 2 ({ReferenceEquals(main.ActivePane, group.Panes[1])})、一覧へのフォーカスの頼みは増えない ([{string.Join(", ", after2)}])");
            // 見張り: 取り消しが、そのあとの頼みまで消していない
            host.Close(palette);
            Ui.WaitFor(100);
            var listBefore1 = listRequests.Count;
            var back1 = keys.HandleKey(Key.D1, ModifierKeys.Control, window, isRepeat: false);
            Ui.WaitFor(300);
            var after1 = listRequests.Skip(listBefore1).ToList();
            Isolation.Check(back1 && !host.IsOpen && ReferenceEquals(main.ActivePane, group.Panes[0]) && after1.Count == 1,
                $"そのあと小窓を開かない Ctrl+1: 一覧へのフォーカスの頼みが 1 回増える ([{string.Join(", ", after1)}])");
            CheckFolderChangedRefuses(context, session, pane, bar, item);
            Isolation.CheckOffScreen(window, "overlay-commands の終わり");
            context.Shoot(window);
        }
        finally
        {
            item.Close();
            pane.TabList.Dismiss();
            host.Close(palette);
            bar.NewItemFocusOverride = null;
            bar.FocusListRequestOverride = null;
            strip.FocusListRequestOverride = null;
            strip.OverflowListControl.FocusBoxOverride = null;
        }
    }

    /// <summary>
    /// 修正 S3 の 2: 「＋」を開いたまま、命令以外の経路 (ここではモデルの GoUp を直接呼ぶ。見張りの知らせでの移動などの代わり) でタブが別のフォルダーへ移った。
    /// 確定しても作らず、小窓を閉じる。作成はシェルに渡さない差し替えで受け、引数を控えるだけ (何も作らない)。差し替えが効いていることを、流す前に隔離の主張で確かめる。
    /// 修正前のコードは、確定のときの (移った先の) フォルダーへ作る (差し替えが 1 回呼ばれる)。
    /// </summary>
    private static void CheckFolderChangedRefuses(SceneContext context, Session session, TndFinder.App.ViewModels.PaneViewModel pane, BreadcrumbBar bar,
        TndFinder.App.ViewModels.NewItemViewModel item)
    {
        var main = session.Main;
        var creates = new List<(string Dir, string Name)>();
        using var worker = new TndFinder.Shell.ShellStaWorker();
        var ops = new TndFinder.Shell.ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            CreateOverrideForHarness = (dir, name, _) =>
            {
                creates.Add((dir, name));
                return new TndFinder.Shell.ShellOpResult(TndFinder.Shell.ShellOpOutcome.Done, Path.Combine(dir, name));
            },
        };
        main.Services!.UseFileOpsForHarness(ops);
        try
        {
            ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
            var opened = pane.ActiveTab!.IntendedPath;
            item.Name = "移った先には作らない";
            main.Service.GoUp(pane.ActiveTab!.Model);
            Ui.WaitUntil(() => !string.Equals(pane.ActiveTab!.IntendedPath, opened, StringComparison.OrdinalIgnoreCase) && Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var now = pane.ActiveTab!.IntendedPath ?? "";
            var stillOpen = item.IsOpen;
            // 隔離: 流す前に、作成が差し替えに行くこと・移った先がハーネスの一時フォルダーの中であることを確かめる
            var work = Path.GetFullPath(Path.GetDirectoryName(context.Fixture.Root)!);
            if (!Isolation.Check(ReferenceEquals(main.Services.FileOps, ops) && ops.CreateOverrideForHarness is not null
                    && Path.GetFullPath(now).StartsWith(work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && Path.GetFileName(work).StartsWith("TndFinder-UiShots-", StringComparison.Ordinal),
                    $"隔離: 作成の口は差し替え (シェルに渡らない)、今のフォルダーはハーネスの作業フォルダーの下 ({Path.GetFileName(work)})"))
            {
                return;
            }
            ((Button)bar.FindName("NewItemOkButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(500);
            Isolation.Check(stillOpen && creates.Count == 0 && !item.IsOpen && !Host(session.Window).IsOpen,
                $"「＋」を開いたままタブが別のフォルダーへ移った ({Path.GetFileName(opened)} → {Path.GetFileName(now)}): 確定しても作らず (作成の口 {creates.Count} 回)、小窓を閉じた (開いていた {stillOpen} → {item.IsOpen})");
        }
        finally
        {
            item.Close();
            main.Services.UseFileOpsForHarness(null);
        }
    }
}
