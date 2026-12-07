using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Settings;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-cleanup (feedback-2 H02、設計書 6 章の 4・3.3・3.4): 表示を残す親タブの数 3、親タブ 3 つ × 各 4 ペイン。
/// 親タブ 1 で途中の操作を 4 つ作り、<see cref="GroupViewModel.ActivateCommand"/> で親タブ 2 へ切り替えて、**親タブ 2 を見せている間に**、
/// 隠れた親タブ 1 の表示の上でそれぞれが取りやめ・閉じていることを主張する。親タブ 1 へ戻り、取りやめたままで、一覧の選択とスクロールの位置が
/// 離れる前のままであることを主張する。
/// <list type="bullet">
/// <item>矩形選択の途中 (ペイン 1): <see cref="FileListView.BeginMarqueeAt"/>、キャプチャは <see cref="FileListView.MarqueeCaptureOverride"/> で控えるだけ (MarqueeScene と同じ)。</item>
/// <item>名前の変更の欄 (ペイン 2): <see cref="FileListViewModel.BeginRename"/>、欄へのフォーカスは <see cref="FileListView.FocusRenameBoxOverride"/> で控えるだけ (ListRenameScene と同じ)。</item>
/// <item>アドレスの編集 (ペイン 3): ViewModel に EditText → IsEditing を入れる (AddressRowChecks と同じ。入力欄にフォーカスを入れない)。</item>
/// <item>「他 N ▾」の一覧 (ペイン 4): 一覧の ViewModel を開き、本物の Popup は <see cref="TabStrip.PopupOpenOverride"/> で開かない (TabsOverflowChecks と同じ)。</item>
/// </list>
/// フォーカス (設計書 3.4): 製品と同じ <see cref="KeyBindingService"/> をこの窓につなぎ、どの一覧へ・どの種類のフォーカスを頼んだかを
/// <see cref="FileListView.FocusRequestOverride"/> で受ける (本物のフォーカスも論理フォーカスも動かさない)。差し込み口は全部の一覧に、
/// KeyBindingService をつなぐ前に入れる (親タブ 2 の表示を先に 1 回作っておく)。
/// 名前の変更の途中で表示が隠れたとき (設計書 3.3) は、欄がフォーカスを失ったときと同じく確定する。ハーネスが作業フォルダーに作った
/// 架空のファイル (<c>改名前_light.txt</c> → <c>改名後_light.txt</c>) の名前を本当に変え、File.GetAttributes で確かめる。名前の変更はシェルに渡さず
/// (<see cref="ShellFileOps.RenameOverrideForHarness"/> で File.Move。シェルの名前の変更はエクスプローラーの「元に戻す」の記録に入る)、
/// 対象と移り先が作業フォルダーの中であることを先に主張する。本物のフォーカスでは隠れた欄が少し遅れてフォーカスを失う (LostKeyboardFocus) ので、
/// その知らせを隠れた欄に流して (WPF のルーティング イベントを要素に直接流す。フォーカスは動かさない) 確定が 1 回だけであることを主張する。
/// 名前を変えないまま開いた欄 (<c>そのまま_light.txt</c>) は、隠れたら編集が終わり、ファイルの名前と更新日時は変わらない。
/// ペインの中のタブの切り替え (今の動き、変えていない) では編集のまま残ることも見張りとして主張する。
/// ハーネスで作れない状態 (本物の Popup の「+」、タブの並べ替えのドラッグ = 本物のマウスのキャプチャ、長押し、ホイールの端数) は手動確認に回す。
/// </summary>
internal sealed class GroupViewsCleanupScene : IScene
{
    public string Name => "group-views-cleanup";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3, groups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        // ペイン 3 の主張は、ペインの行の編集が隠れると取りやめになること (R09 の既定はオフ。この場面の窓だけで設定をオンにする)
        AddressRows.SetPaneRows(main, window, true);
        if (!Isolation.Check(main.Settings.Features.PaneAddressRows, "準備: 設定「ペインごとのアドレス欄も出す」をオンにした"))
        {
            return;
        }

        // 親タブ 2 の表示を先に作る (差し込み口を入れてから KeyBindingService をつなぐため)
        var ready = Switch(session, g2) & Switch(session, g1);
        if (!Isolation.Check(ready && Count(window) == (8, 4), $"準備: 親タブ 2 の表示を作って 1 へ戻った (PaneView {Count(window)})"))
        {
            return;
        }

        var requests = new List<(FileListView List, string Kind, UIElement Target)>();
        foreach (var v in PaneViews(window))
        {
            var fl = ListOf(v);
            fl.FocusRequestOverride = (kind, target) => requests.Add((fl, kind, target));
        }
        new KeyBindingService(Keymap.Default, new CommandRegistry()).Attach(window, main);

        // ---- ペイン 1: スクロール・選択・矩形選択の途中 ----
        var marqueeList = ListOf(ViewOf(window, g1.Panes[0])!);
        var lv = marqueeList.ListControl;
        var captures = new List<bool>();
        marqueeList.MarqueeCaptureOverride = capture =>
        {
            captures.Add(capture);
            return true;
        };
        lv.SelectedItems.Clear();
        lv.SelectedItems.Add(lv.Items[10]);
        lv.SelectedItems.Add(lv.Items[12]);
        var scroller = ScrollerOf(marqueeList)!;
        scroller.ScrollToVerticalOffset(200);
        Ui.WaitFor(300);
        var offset = scroller.VerticalOffset;
        var selected = lv.SelectedItems.Cast<object>().ToList();
        var started = marqueeList.BeginMarqueeAt(ContentAtRow(marqueeList, lv, 8), ModifierKeys.None);
        marqueeList.UpdateMarqueeTo(ContentAtRow(marqueeList, lv, 14));
        Ui.Pump();
        var during = lv.SelectedItems.Count;
        Isolation.Check(offset > 100 && selected.Count == 2 && started && marqueeList.IsMarqueeActive && during == 7,
            $"準備 (ペイン 1): スクロール {offset:0.##}、2 行を選んでから矩形選択を始めた (途中の選択 {during} 行、差し込み口 [{string.Join(",", captures)}])");

        // ---- ペイン 2: 名前の変更の欄 (確認用のファイル 2 つ。今回の作業フォルダーの中だけ) ----
        var renamePane = g1.Panes[1];
        var renameList = ListOf(ViewOf(window, renamePane)!);
        var renameVm = renamePane.ActiveTab!.List!;
        var dir = renamePane.ActiveTab.Model.IntendedPath!;
        var oldPath = Path.Combine(dir, $"改名前_{context.Theme}.txt");
        var newName = $"改名後_{context.Theme}.txt";
        var newPath = Path.Combine(dir, newName);
        var keepPath = Path.Combine(dir, $"そのまま_{context.Theme}.txt");
        var inWork = ConfirmChecks.IsInHarnessWorkFolder(context, oldPath, out var whereOld)
                     & ConfirmChecks.IsInHarnessWorkFolder(context, newPath, out var whereNew)
                     & ConfirmChecks.IsInHarnessWorkFolder(context, keepPath, out _);
        if (!Isolation.Check(inWork && session.Main.Services is { FileOps: null } && !Exists(oldPath) && !Exists(newPath) && !Exists(keepPath),
                $"準備 (ペイン 2): 名前を変えるファイルはハーネスの今回の作業フォルダーの中 ({whereOld} → {whereNew})、窓に FileOps は無い、まだ在るファイルは無い"))
        {
            return;
        }
        File.WriteAllBytes(oldPath, new byte[16]);
        File.WriteAllBytes(keepPath, new byte[16]);
        var keepWritten = File.GetLastWriteTimeUtc(keepPath);
        renamePane.ActiveTab.RequestRefresh();
        Ui.WaitUntil(() => renameVm.Items.Any(i => IsFile(i, oldPath)) && renameVm.Items.Any(i => IsFile(i, keepPath)), 10_000);
        Ui.WaitFor(300);
        // 名前の変更はシェルに渡さず、作業フォルダーの中で File.Move だけをする (シェルの名前の変更はエクスプローラーの「元に戻す」の記録に入る)
        var renames = new List<(string Path, string Name)>();
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, name) =>
            {
                renames.Add((path, name));
                var dest = Path.Combine(Path.GetDirectoryName(path)!, name);
                if (!ConfirmChecks.IsInHarnessWorkFolder(context, path, out _) || !ConfirmChecks.IsInHarnessWorkFolder(context, dest, out _))
                {
                    return null;
                }
                File.Move(path, dest);
                return dest;
            },
        };
        session.Main.Services!.UseFileOpsForHarness(ops);

        var renameFocus = new List<TextBox>();
        renameList.FocusRenameBoxOverride = renameFocus.Add;
        var item = renameVm.Items.Single(i => IsFile(i, oldPath));
        var originalName = item.Name;
        renameVm.BeginRename(item);
        Ui.WaitFor(400);
        var opened = CellPart<TextBox>(Row(renameList.ListControl, item), "RenameBox");
        Isolation.Check(item.IsEditing && opened.IsVisible && renameFocus.Count == 1,
            $"準備 (ペイン 2): 名前の変更の欄を開いた ({originalName}、欄 {opened.Visibility}、フォーカスの差し替え口 {renameFocus.Count} 回)");
        // タブを行き来すると行の器が作り直されるので、欄はそのあとで取り直す。タブの切り替えでペイン 2 がアクティブになるので、ペイン 1 に戻す
        var box = CheckTabSwitchDuringRename(session, renamePane, renameList, item, originalName);
        g1.Panes[0].ActivateCommand.Execute(null);
        Ui.WaitFor(300);
        Isolation.Check(ReferenceEquals(main.ActivePane, g1.Panes[0]), "準備: 親タブ 1 のアクティブなペインはペイン 1");
        // 新しい名前を打つ (製品の経路: 欄の Text は EditName に UpdateSourceTrigger=PropertyChanged で束縛。フォーカスは入れない)
        box.Text = newName;
        Ui.Pump();
        Isolation.Check(item.IsEditing && item.EditName == newName, $"準備 (ペイン 2): 欄に新しい名前を入れた (EditName {item.EditName})");

        // ---- ペイン 3: アドレスの編集 ----
        var addressPane = g1.Panes[2];
        // ペインの中の行の編集 (R09。隠れると取りやめになるのは、ペインの行の ViewModel)
        var address = AddressRows.PaneVm(addressPane.ActiveTab!);
        address.EditText = addressPane.ActiveTab!.Model.IntendedPath ?? "";
        address.IsEditing = true;
        Ui.WaitFor(200);
        Isolation.Check(address.IsEditing, "準備 (ペイン 3): アドレスの編集に入った (入力欄にフォーカスは入れない)");

        // ---- ペイン 4: 「他 N ▾」の一覧 ----
        var listPane = g1.Panes[3];
        var strip = StripOf(ViewOf(window, listPane)!);
        var popupCalls = new List<bool>();
        strip.PopupOpenOverride = popupCalls.Add;
        listPane.TabList.ToggleCommand.Execute(null);
        Ui.Pump();
        Isolation.Check(listPane.TabList.IsOpen && popupCalls.SequenceEqual(new[] { true }),
            $"準備 (ペイン 4): 「他 N ▾」の一覧を開いた (差し込み口 [{string.Join(", ", popupCalls)}]。本物の Popup は開かない)");

        // ---- 親タブ 2 へ ----
        requests.Clear();
        var ok = Switch(session, g2);
        var hidden = ViewsOf(window, g1);
        Isolation.Check(ok && hidden.All(v => v is not null && !v.IsVisible) && Count(window) == (8, 4),
            $"親タブ 2 へ切り替えた: 親タブ 1 の 4 つの表示は隠れて残っている (PaneView {Count(window)})");

        Isolation.Check(!marqueeList.IsMarqueeActive && captures.LastOrDefault() == false && marqueeList.MarqueeLayerControl.Shown is null,
            $"親タブ 2 を見せている間: 隠れたペイン 1 の矩形選択は取りやめ (途中 {marqueeList.IsMarqueeActive}、差し込み口 [{string.Join(",", captures)}]、矩形 {(marqueeList.MarqueeLayerControl.Shown is null ? "なし" : "あり")})");
        CheckSelection(lv, marqueeList.ViewModel!, selected, "親タブ 2 を見せている間: 隠れたペイン 1 の選択は矩形選択を始めたときの 2 行に戻った");
        Isolation.Check(!address.IsEditing, $"親タブ 2 を見せている間: 隠れたペイン 3 のアドレスの編集は取りやめ (編集中 {address.IsEditing})");
        Isolation.Check(!listPane.TabList.IsOpen && popupCalls.LastOrDefault() == false,
            $"親タブ 2 を見せている間: 隠れたペイン 4 の「他 N ▾」の一覧は閉じた (開いている {listPane.TabList.IsOpen}、差し込み口 [{string.Join(", ", popupCalls)}])");

        // 名前の変更: 欄がフォーカスを失ったときと同じく確定する (隠れた時点で)。ファイルは新しい名前になる
        var editingWhileHidden = renameVm.Items.Count(i => i.IsEditing);
        var renamedWhileHidden = renames.Count;
        Isolation.Check(editingWhileHidden == 0 && renamedWhileHidden == 1 && !Exists(oldPath) && Exists(newPath),
            $"親タブ 2 を見せている間: 隠れたペイン 2 の名前の変更は確定した (編集中の項目 {editingWhileHidden}、名前の変更 {renamedWhileHidden} 回、" +
            $"前の名前 {(Exists(oldPath) ? "在る" : "無い (FileNotFoundException)")}、新しい名前 {(Exists(newPath) ? "在る" : "無い")})");
        // 本物のフォーカスでは、少し遅れて隠れた欄がフォーカスを失う。その知らせでもう一度確定しない (確定は 1 回)
        Isolation.Check(ReferenceEquals(box.DataContext, item) && !box.IsVisible, $"知らせを流す欄は隠れたペイン 2 の、確定した項目の欄 (見えている {box.IsVisible})");
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, null) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });
        Ui.Pump();
        Isolation.Check(renames.Count == 1 && !item.IsEditing,
            $"親タブ 2 を見せている間: 隠れた欄がフォーカスを失った知らせのあとも、名前の変更は 1 回だけ ({renames.Count} 回)");

        var g2Active = main.ActivePane;
        var g2List = g2Active is null || ViewOf(window, g2Active) is not { } g2View ? null : ListOf(g2View);
        Isolation.Check(g2List is not null && g2Active is not null && g2.Panes.Contains(g2Active)
                && requests.Count == 1 && ReferenceEquals(requests[0].List, g2List) && IsActivationKind(requests[0].Kind),
            $"親タブ 2 へ: 親タブ 2 のアクティブなペインの一覧へ「アクティブになったとき」の形のフォーカスを 1 回頼んだ ({Describe(requests, session)})");

        // ---- 親タブ 1 へ戻る ----
        requests.Clear();
        ok = Switch(session, g1);
        Isolation.Check(ok && ViewsOf(window, g1).All(v => v is not null && v.IsVisible), "親タブ 1 へ戻った (同じ表示が見えている)");
        Isolation.Check(!marqueeList.IsMarqueeActive && !address.IsEditing && !listPane.TabList.IsOpen && popupCalls.LastOrDefault() == false,
            $"戻ったあと: 矩形選択・アドレスの編集・「他 N ▾」の一覧は取りやめたまま (矩形選択 {marqueeList.IsMarqueeActive}、編集 {address.IsEditing}、一覧 {listPane.TabList.IsOpen}、差し込み口 [{string.Join(", ", popupCalls)}])");
        CheckSelection(lv, marqueeList.ViewModel!, selected, "戻ったあと: ペイン 1 の選択は離れる前の 2 行");
        Isolation.Check(Math.Abs(scroller.VerticalOffset - offset) < 0.01, $"戻ったあと: ペイン 1 のスクロールの位置は離れる前のまま ({offset:0.##} → {scroller.VerticalOffset:0.##})");
        Ui.WaitUntil(() => renameVm.Items.Any(i => IsFile(i, newPath)), 10_000);
        Isolation.Check(!renameVm.Items.Any(i => i.IsEditing) && renames.Count == 1 && renameVm.Items.Any(i => IsFile(i, newPath)),
            $"戻ったあと: ペイン 2 は名前の変更の欄を出していない (編集中の項目 {renameVm.Items.Count(i => i.IsEditing)})、一覧に新しい名前がある");

        var g1Active = main.ActivePane;
        var activations = requests.Where(r => IsActivationKind(r.Kind)).ToList();
        var target = activations.Count == 1 ? activations[0].Target : null;
        Isolation.Check(ReferenceEquals(g1Active, g1.Panes[0]) && activations.Count == 1 && ReferenceEquals(activations[0].List, marqueeList)
                && target is ListViewItem { DataContext: var row } && selected.Contains(row),
            $"親タブ 1 へ: ペイン 1 の一覧へ「アクティブになったとき」の形のフォーカスを 1 回頼み、宛先は選択中の行 ({Describe(requests, session)})");

        CheckUnchangedNameOnHide(session, renamePane, renameList, keepPath, keepWritten, renames);

        Isolation.CheckOffScreen(window, "group-views-cleanup の終わり (窓が前面になっていない)");
        context.Shoot(window);
        foreach (var editing in renameVm.Items.Where(i => i.IsEditing).ToList())
        {
            renameVm.CancelRename(editing);
        }
        Ui.Pump();
        session.Main.Services!.UseFileOpsForHarness(null);
    }

    /// <summary>
    /// 名前を変えずに欄を開いたまま親タブを切り替える: 隠れた時点で編集は終わり (確定の経路で、名前が同じなので何もしない)、ファイルの名前と更新日時は変わらない。
    /// </summary>
    private static void CheckUnchangedNameOnHide(Session session, PaneViewModel pane, FileListView fileList, string keepPath, DateTime keepWritten, List<(string Path, string Name)> renames)
    {
        var g1 = session.Main.Groups[0];
        var g2 = session.Main.Groups[1];
        var vm = pane.ActiveTab!.List!;
        var item = vm.Items.Single(i => IsFile(i, keepPath));
        var before = renames.Count;
        vm.BeginRename(item);
        Ui.WaitFor(300);
        var opened = item.IsEditing && CellPart<TextBox>(Row(fileList.ListControl, item), "RenameBox").IsVisible;
        g1.Panes[0].ActivateCommand.Execute(null);
        var ok = Switch(session, g2);
        var editing = vm.Items.Count(i => i.IsEditing);
        Isolation.Check(opened && ok && editing == 0 && renames.Count == before && Exists(keepPath) && File.GetLastWriteTimeUtc(keepPath) == keepWritten,
            $"名前を変えずに欄を開いたまま切り替え: 隠れた時点で編集は終わり (編集中の項目 {editing})、名前の変更は呼ばれず ({renames.Count - before} 回)、" +
            $"ファイルの名前と更新日時はそのまま ({(Exists(keepPath) ? "在る" : "無い")}、{File.GetLastWriteTimeUtc(keepPath):O} / {keepWritten:O})");
        Switch(session, g1);
    }

    private static bool IsFile(FileItemViewModel item, string path) =>
        string.Equals(item.Name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>ファイルが在るか。「無い」と言われた (FileNotFoundException) ときだけ false。ほかの例外はそのまま出す。</summary>
    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// 今のタブの切り替えでの結果を確かめる (設計書 3.3 の「同じ結果」の元): 名前の変更の途中でペインの中のタブを切り替えると、
    /// 前のタブの項目は編集のまま残り (確定も取りやめもしない)、戻ると欄がまた出る。
    /// </summary>
    /// <returns>戻ったあとの名前の変更の欄。</returns>
    private static TextBox CheckTabSwitchDuringRename(Session session, PaneViewModel pane, FileListView fileList, FileItemViewModel item, string originalName)
    {
        var main = session.Main;
        var first = pane.ActiveTab!;
        var other = main.Service.OpenTab(pane.Model, main.Groups[0].Panes[2].ActiveTab!.Model.IntendedPath!, activate: false);
        main.Service.ActivateTab(other);
        var away = Ui.WaitUntil(() => !ReferenceEquals(pane.ActiveTab, first) && Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(300);
        var pendingAway = item.IsEditing;
        main.Service.ActivateTab(first.Model);
        var back = Ui.WaitUntil(() => ReferenceEquals(pane.ActiveTab, first) && Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(400);
        var boxBack = CellPart<TextBox>(Row(fileList.ListControl, item), "RenameBox");
        Isolation.Check(away && back && pendingAway && item.IsEditing && item.Name == originalName && boxBack.IsVisible,
            $"今の動き (ペインの中のタブの切り替え): 別のタブへ移っても名前の変更は編集のまま ({pendingAway})、戻ると欄がまた出る ({boxBack.Visibility})、名前は {item.Name}");
        main.Service.CloseTab(other);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(200);
        return CellPart<TextBox>(Row(fileList.ListControl, item), "RenameBox");
    }

    private static bool IsActivationKind(string kind) =>
        kind is FileListView.FocusForActivationKind or FileListView.FocusForActivationLogicalKind;

    /// <summary>一覧の中身の座標で、番号 <paramref name="index"/> の行の縦の中央 (横は名前の列の中)。行は画面にあるもの。</summary>
    private static Point ContentAtRow(FileListView fileList, ListView list, int index)
    {
        var row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(index);
        var p = row.TranslatePoint(new Point(200, row.ActualHeight / 2), list);
        return fileList.ContentPointFromList(p)!.Value;
    }

    private static void CheckSelection(ListView list, FileListViewModel vm, IReadOnlyCollection<object> expected, string label)
    {
        var got = list.SelectedItems.Cast<object>().ToList();
        var vmGot = vm.SelectedItems.Cast<object>().ToList();
        Isolation.Check(got.Count == expected.Count && got.All(expected.Contains) && vmGot.Count == expected.Count && vmGot.All(expected.Contains),
            $"{label} (ListView {got.Count} 行、ViewModel {vmGot.Count} 行、期待 {expected.Count} 行)");
    }

    private static string Describe(List<(FileListView List, string Kind, UIElement Target)> requests, Session session)
    {
        if (requests.Count == 0)
        {
            return "依頼なし";
        }
        var views = PaneViews(session.Window);
        var groups = session.Main.Groups;
        return string.Join("; ", requests.Select(r =>
        {
            var pane = views.FirstOrDefault(v => ReferenceEquals(ListOf(v), r.List))?.DataContext as PaneViewModel;
            var group = pane is null ? -1 : groups.IndexOf(groups.FirstOrDefault(g => g.Panes.Contains(pane))!);
            var number = pane is null || group < 0 ? 0 : groups[group].Panes.IndexOf(pane) + 1;
            return $"親タブ {group + 1} ペイン {number} の一覧、{r.Kind}、宛先 {r.Target.GetType().Name}";
        }));
    }
}
