using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Settings;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// list-hidden (0.2.4 Task 2、設計書 4.3・4.5): 既定 (<c>list.showHidden</c> = false) の一覧は、隠し項目 (隠し属性、または名前が <c>~$</c> で始まる) を
/// <see cref="FileListViewModel.Items"/> に入れない。件数・選択・全選択に入らない。切り替えの入口は 3 つ (右クリックの「表示」・ツールバーの「表示形式 ▾」の
/// 末尾の「隠しファイルを表示」、設定画面の「外観」、コマンド <c>view.toggleHidden</c>) で、どれも読み直さずに反映し、設定の保存を頼む。
/// ハーネスの共通の準備は「表示する」(<see cref="Session"/>)。この場面が自分で false にして確かめ、finally で true に戻す。
/// 設定の反映 (<see cref="SettingsApplier"/> の List の範囲) は、隠し項目の表示の値が変わったときだけ一覧を組み立て直し、ツリーの追従を頼む ((i)。密度だけの変更では走らない)。
/// 名前の変更の欄・行へのフォーカス、矩形選択のマウスの取り込みは差し込み口で控えるだけ (本物のフォーカス・取り込みはしない)。
/// 作成はシェルに渡さない (<see cref="ShellFileOps.CreateOverrideForHarness"/>。差し替えの中で、場面の作業フォルダーに隠し属性のフォルダーを作る)。
/// (j) (0.2.5 Task 2、L03): 表示する設定でも、隠し属性つきの <c>~</c> で始まるファイルは行に出さない。名前の変更はシェルに渡さない
/// (<see cref="ShellFileOps.RenameOverrideForHarness"/>。差し替えの中で、場面の作業フォルダーのファイルの名前を変えて隠し属性を付ける)。
/// </summary>
internal sealed class ListHiddenScene : IScene
{
    private const string HiddenAttrFile = "隠し設定.ini";
    private const string TildeFile = "~$見積書.xlsx";
    private const string HiddenToggleText = "隠しファイルを表示";
    private const string HiddenNotice = "隠し項目のため表示していません";
    private const string SettingLabel = "隠しファイルと隠しフォルダーを表示する";
    private const string SettingNote = "オフ (既定) のとき、隠し属性の項目と、名前が ~$ で始まる項目 (Office の一時ファイル) を、一覧とツリーに出しません。";
    // (j) L03: 隠し属性つきの ~ で始まるファイルは、表示する設定でも出さない
    private const string TildeHiddenFile = "~$見本.xlsx";
    private const string TildeHiddenTemp = "~作業.tmp";
    private const string TildePlainFile = "~$控え.docx";
    private const string TildeHiddenFolder = "~保管";
    private const string RenameFrom = "メモ_01.txt";
    private const string RenameTo = "~メモ_01.txt";

    public string Name => "list-hidden";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "隠し項目: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var settings = main.Settings;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var other = pane.Tabs.First(t => !ReferenceEquals(t, tab));
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var otherHome = other.Model.IntendedPath!;
        var root = context.Fixture.Root;
        if (!Isolation.Check(ReferenceEquals(main.ActivePane, pane) && FileListViewModel.KeyOf(home) == FileListViewModel.KeyOf(root) && settings.List.ShowHidden,
                $"隠し項目: アクティブなペインの 1 つ目のタブが確認用のフォルダーの根、ハーネスの共通の準備は「表示する」({settings.List.ShowHidden})"))
        {
            return;
        }
        // 確認用のフォルダーの根の中身 (Fixture.cs): ファイル 7 個 (隠し属性の「隠し設定.ini」と名前だけの「~$見積書.xlsx」を含む) とフォルダー 6 個。
        // 全場面を続けて走らせると、前の場面が根にフォルダーを足している (テーマの 2 回目も) ので、数は今の一覧 (表示する) から取る
        Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live, 5_000);
        var rootAll = vm.Items.Count;
        var rootHidden = vm.Items.Count(i => ItemFade.IsHiddenItem(i.Name, i.Attributes));
        var rootVisible = rootAll - rootHidden;
        if (!Isolation.Check(vm.Items.Any(i => i.Name == HiddenAttrFile) && vm.Items.Any(i => i.Name == TildeFile) && rootHidden == 2,
                $"隠し項目: 根の一覧 (表示する) に「{HiddenAttrFile}」と「{TildeFile}」があり、隠し項目はその 2 つだけ (全部 {rootAll} 個、隠し項目 {rootHidden} 個。確認用のフォルダーを作った直後は 13 個)"))
        {
            return;
        }
        var view = ViewOf(context, pane);
        var fileList = FileListOf(view);
        var listView = fileList.ListControl;
        var work = Path.GetDirectoryName(root)!;
        var onlyHidden = Path.Combine(work, "list-hidden-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        var tildeDir = Path.Combine(work, "list-hidden-tilde-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        var tildeOnly = Path.Combine(work, "list-hidden-tilde-only-" + context.Theme + (context.HighContrast ? "-hc" : ""));

        // 本物のフォーカス・マウスの取り込みは使わない (差し込み口で控える)
        var rowFocus = new List<UIElement>();
        var boxFocus = new List<TextBox>();
        fileList.FocusRequestOverride = (_, target) => rowFocus.Add(target);
        fileList.FocusRenameBoxOverride = boxFocus.Add;
        var captures = new List<bool>();
        fileList.MarqueeCaptureOverride = capture =>
        {
            captures.Add(capture);
            return true;
        };
        var selects = new List<string>();
        void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                selects.Add(s.Name);
            }
        }
        vm.ItemsApplied += OnApplied;
        var saves = 0;
        void OnSave(object? sender, EventArgs e) => saves++;
        main.SettingsSaveRequested += OnSave;

        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        SettingsViewModel? settingsVm = null;
        try
        {
            bool ShowsHidden(FileListViewModel l) => l.Items.Any(i => i.Name == HiddenAttrFile) && l.Items.Any(i => i.Name == TildeFile);
            bool Settled(FileListViewModel l, int count) =>
                l.IsActive && l.Status is ListingStatus.Live && l.Items.Count == count;

            // ---- (a) 既定 (false): 隠し項目は Items に無い。件数 = 見える数 ----
            settings.List.ShowHidden = false;
            main.ApplyShowHidden();
            Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
            Ui.WaitFor(200);
            var names = vm.Items.Select(i => i.Name).ToArray();
            Isolation.Check(!names.Contains(HiddenAttrFile) && !names.Contains(TildeFile) && vm.Items.Count == rootVisible && vm.HiddenCount == rootHidden,
                $"(a) 非表示: 「{HiddenAttrFile}」(隠し属性) と「{TildeFile}」(名前だけ) は Items に無い (Items {vm.Items.Count} 個、期待 {rootVisible}。隠した数 {vm.HiddenCount}、期待 {rootHidden})");
            Isolation.Check(main.StatusBar.ItemsText == StatusBarViewModel.FormatCount(vm.Items.Count),
                $"(a) 非表示: 状態バーの件数は見える数 (「{main.StatusBar.ItemsText}」、期待「{StatusBarViewModel.FormatCount(vm.Items.Count)}」)");
            context.Shoot("off");

            // ---- (b) 全選択は見える項目だけ (Review Focus 1) ----
            listView.SelectAll();
            Ui.Pump();
            Isolation.Check(vm.SelectedItems.Count == vm.Items.Count && vm.SelectedItems.All(i => !i.IsFaded) && vm.SelectedCount == vm.Items.Count,
                $"(b) 全選択: 選択の数 {vm.SelectedItems.Count} = Items {vm.Items.Count}、隠し項目を含まない (状態バーの選択の数 {vm.SelectedCount})");
            listView.SelectedItems.Clear();
            Ui.Pump();

            // ---- (c) コマンドの切り替え (true): 読み直さずに出て、薄く描く。保存を 1 回頼む ----
            var refreshes = vm.RefreshRequests;
            saves = 0;
            main.ToggleShowHidden();
            Ui.WaitUntil(() => ShowsHidden(vm), 5_000);
            Ui.WaitFor(200);
            var shown = vm.Items.Where(i => i.Name is HiddenAttrFile or TildeFile).ToArray();
            Isolation.Check(shown.Length == 2 && shown.All(i => i.IsFaded) && vm.Items.Count == rootAll && vm.HiddenCount == 0,
                $"(c) 表示へ切り替え: 2 つが Items に出て薄く描く (出た {shown.Length} 個、薄い {shown.Count(i => i.IsFaded)} 個、Items {vm.Items.Count}、隠した数 {vm.HiddenCount})");
            Isolation.Check(vm.RefreshRequests == refreshes,
                $"(c) 表示へ切り替え: 一覧の読み直しは頼んでいない (読み直しの回数 {refreshes} → {vm.RefreshRequests})");
            Isolation.Check(settings.List.ShowHidden && saves == 1,
                $"(c) 表示へ切り替え: 設定の値は true ({settings.List.ShowHidden})、保存の頼みは 1 回 ({saves} 回)");
            context.Shoot("on");

            // ---- (d) 「表示」のメニュー: 一覧の BuildViewMenu・ツールバーの「表示形式 ▾」・右クリックの「表示」が同じ並び ----
            string Describe(IReadOnlyList<CustomMenuItem> items) =>
                string.Join(" / ", items.Select(i => i.IsSeparator ? "──" : i.Text + (i.Checked ? " ●" : "")));
            bool Same(IReadOnlyList<CustomMenuItem> a, IReadOnlyList<CustomMenuItem>? b) =>
                b is not null && a.Count == b.Count && a.Zip(b).All(p => p.First.Text == p.Second.Text && p.First.Checked == p.Second.Checked && p.First.IsSeparator == p.Second.IsSeparator
                                                                 && p.First.CheckKind == p.Second.CheckKind);
            var menu = vm.BuildViewMenu();
            var expectedHead = new[] { "詳細", "一覧", "アイコン", "タイル" };
            Isolation.Check(menu.Count == 6 && menu.Take(4).Select(i => i.Text).SequenceEqual(expectedHead) && menu[4].IsSeparator
                    && menu[5].Text == HiddenToggleText && menu[5].Checked == settings.List.ShowHidden,
                $"(d) 一覧の「表示」のメニュー: {Describe(menu)} (最後の行「{HiddenToggleText}」、印 = 設定の値 {settings.List.ShowHidden})");
            // 印の形 (修正 1): 「隠しファイルを表示」はチェックの印、表示形式の 4 行は今までどおり丸印 (Win32 のメニューの描き分け。WPF のメニューはどちらもチェック)
            Isolation.Check(menu.Count == 6 && menu[5].CheckKind == MenuCheckKind.Check && menu.Take(4).All(i => i.CheckKind == MenuCheckKind.Radio),
                $"(d) 印の形: 「{HiddenToggleText}」は {(menu.Count == 6 ? menu[5].CheckKind : "なし")} (期待 Check)、表示形式の 4 行は {string.Join(",", menu.Take(4).Select(i => i.CheckKind))} (期待 Radio)");
            var toolbarMenu = main.Toolbar.BuildViewMenu();
            var background = FileListView.BackgroundPrepend(vm, canPaste: false).FirstOrDefault(i => i.Text == "表示")?.Children;
            Isolation.Check(Same(menu, toolbarMenu) && Same(menu, background),
                $"(d) ツールバーの「表示形式 ▾」({Describe(toolbarMenu)}) と右クリックの「表示」({(background is null ? "なし" : Describe(background))}) は一覧の「表示」と同じ並び");
            // 押すと切り替わる (ツールバーの行で false、右クリックの行で true に戻す)
            saves = 0;
            toolbarMenu[^1].Invoke();
            Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
            Isolation.Check(!settings.List.ShowHidden && vm.HiddenCount == rootHidden && !ShowsHidden(vm),
                $"(d) ツールバーの「{HiddenToggleText}」を押すと非表示 (設定 {settings.List.ShowHidden}、隠した数 {vm.HiddenCount})");
            Isolation.Check(!vm.BuildViewMenu()[^1].Checked, "(d) 非表示のとき「隠しファイルを表示」に印は無い");
            FileListView.BackgroundPrepend(vm, canPaste: false).First(i => i.Text == "表示").Children![^1].Invoke();
            Ui.WaitUntil(() => ShowsHidden(vm), 5_000);
            Isolation.Check(settings.List.ShowHidden && vm.Items.Count == rootAll && saves == 2,
                $"(d) 右クリックの「{HiddenToggleText}」を押すと表示 (設定 {settings.List.ShowHidden}、Items {vm.Items.Count}、保存の頼み {saves} 回)");

            // ---- 設定画面の項目 (「外観」の「密度」の次)。変えるとその場で一覧に反映する ----
            settingsVm = BackgroundChecks.SettingsViewModel(context, main, context.Window);
            var appearance = settingsVm.Category("外観").Items.ToList();
            var density = appearance.FindIndex(i => i.Label == "密度");
            var toggle = appearance.OfType<ToggleItem>().FirstOrDefault(i => i.Label == SettingLabel);
            Isolation.Check(toggle is not null && density >= 0 && appearance.IndexOf(toggle) == density + 1 && toggle.Note == SettingNote && toggle.Value,
                $"設定画面: 「外観」の「密度」の次に「{SettingLabel}」(位置 {(toggle is null ? -1 : appearance.IndexOf(toggle))}、密度 {density}、注記 {(toggle?.Note == SettingNote ? "一致" : "不一致")}、値 {toggle?.Value})");
            if (toggle is not null)
            {
                toggle.Value = false;
                Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
                Isolation.Check(!settings.List.ShowHidden && vm.HiddenCount == rootHidden,
                    $"設定画面: オフにすると、その場で一覧から外れる (設定 {settings.List.ShowHidden}、隠した数 {vm.HiddenCount}、Items {vm.Items.Count})");
                toggle.Value = true;
                Ui.WaitUntil(() => ShowsHidden(vm), 5_000);
                Isolation.Check(settings.List.ShowHidden && vm.Items.Count == rootAll,
                    $"設定画面: オンに戻すと出る (設定 {settings.List.ShowHidden}、Items {vm.Items.Count})");
            }

            // ---- (i) 隠し項目の表示に触れない一覧の設定の変更 (密度) では、一覧の組み立て直しもツリーの追従も頼まない。値が変わったときだけ反映する (最終レビューの F6) ----
            var applier = new SettingsApplier(settings, main, context.Window, null, null);
            var savedDensity = settings.List.Density;
            try
            {
                Ui.WaitFor(300);
                var applies = vm.ApplyCount;
                var follows = main.Tree.FollowNowCount;
                settings.List.Density = string.Equals(savedDensity, "Compact", StringComparison.Ordinal) ? "Normal" : "Compact";
                applier.Apply(SettingsScope.List);
                Ui.WaitFor(500);
                Isolation.Check(vm.ApplyCount == applies && main.Tree.FollowNowCount == follows && vm.Items.Count == rootAll,
                    $"(i) 密度だけを変えた (List の範囲): 一覧は組み立て直さず (反映 {vm.ApplyCount - applies} 回)、ツリーの追従も頼まない ({main.Tree.FollowNowCount - follows} 回)");
                settings.List.Density = savedDensity;
                applier.Apply(SettingsScope.List);
                Ui.WaitFor(300);
                applies = vm.ApplyCount;
                follows = main.Tree.FollowNowCount;
                settings.List.ShowHidden = false;
                applier.Apply(SettingsScope.List);
                Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
                Ui.WaitFor(200);
                Isolation.Check(vm.ApplyCount > applies && main.Tree.FollowNowCount - follows == 1 && vm.HiddenCount == rootHidden,
                    $"(i) 隠し項目の表示を変えた (List の範囲): 一覧は組み立て直し (反映 {vm.ApplyCount - applies} 回、隠した数 {vm.HiddenCount})、ツリーの追従を 1 回頼む ({main.Tree.FollowNowCount - follows} 回)");
                settings.List.ShowHidden = true;
                applier.Apply(SettingsScope.List);
                Ui.WaitUntil(() => ShowsHidden(vm), 5_000);
            }
            finally
            {
                if (!string.Equals(settings.List.Density, savedDensity, StringComparison.Ordinal))
                {
                    settings.List.Density = savedDensity;
                    applier.Apply(SettingsScope.List);
                }
            }

            // ---- キーの設定の画面: 既定のキーの無いコマンドの行が出る。keymap.json で割り当てられる ----
            var keyRow = KeysItem.BuildRows(Keymap.Default).FirstOrDefault(r => r.CommandId == CommandIds.ViewToggleHidden);
            Isolation.Check(keyRow is { Description: "隠しファイルの表示の切り替え", GestureText: "(なし)" } && keyRow.Gestures.Count == 0,
                $"キーの設定の画面: 「{CommandIds.ViewToggleHidden}」の行 ({(keyRow is null ? "なし" : $"{keyRow.Description} / {keyRow.GestureText}")})");
            var keyRows = KeysItem.BuildRows(Keymap.Default).Count();
            Isolation.Check(keyRows == CommandIds.All.Count,
                $"キーの設定の画面: 行の数 {keyRows} = コマンドの数 (CommandIds.All) {CommandIds.All.Count}");
            var assigned = Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.ViewToggleHidden] = new[] { "Ctrl+Alt+H" } }));
            var assignedRow = KeysItem.BuildRows(assigned).First(r => r.CommandId == CommandIds.ViewToggleHidden);
            Isolation.Check(assigned.CommandFor("Ctrl+Alt+H") == CommandIds.ViewToggleHidden && assignedRow.Gestures.SequenceEqual(new[] { "Ctrl+Alt+H" }),
                $"キーの設定の画面: keymap.json で割り当てたキーが行に出て、そのキーでコマンドが引ける ({assignedRow.GestureText})");
            Isolation.Check(main.Commands.CanRun(CommandIds.ViewToggleHidden, main.CreateContext()),
                $"コマンド「{CommandIds.ViewToggleHidden}」は登録されていて実行できる");

            // ---- (g) Review Focus 4: 隠し項目の名前の変更の途中・矩形選択の途中で切り替える ----
            var hiddenItem = vm.Items.First(i => i.Name == HiddenAttrFile);
            vm.BeginRename(hiddenItem);
            Ui.Pump();
            Isolation.Check(hiddenItem.IsEditing, $"(g) 表示のとき、隠し属性のファイルの名前の変更を始めた ({hiddenItem.IsEditing})");
            main.ToggleShowHidden();
            Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(!vm.Items.Any(i => i.IsEditing) && !hiddenItem.IsEditing,
                $"(g) 名前の変更の途中で非表示へ: 編集は取りやめ (編集中 {vm.Items.Count(i => i.IsEditing)} 個、隠した項目 {hiddenItem.IsEditing})");
            listView.SelectedItems.Clear();
            Ui.Pump();
            var last = Row(listView, vm.Items[^1]);
            var below = last.TranslatePoint(new Point(120, last.ActualHeight + 20), listView);
            var first = Row(listView, vm.Items[0]);
            var top = first.TranslatePoint(new Point(120, first.ActualHeight / 2), listView);
            var began = fileList.BeginMarqueeAt(fileList.ContentPointFromList(below)!.Value, ModifierKeys.None);
            fileList.UpdateMarqueeTo(fileList.ContentPointFromList(top)!.Value);
            Ui.Pump();
            Isolation.Check(began && fileList.IsMarqueeActive, $"(g) 矩形選択を始めた ({began}、途中 {fileList.IsMarqueeActive})");
            main.ToggleShowHidden();
            Ui.WaitUntil(() => ShowsHidden(vm), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(!fileList.IsMarqueeActive && fileList.MarqueeLayerControl.Shown is null && captures.Count >= 2 && !captures[^1],
                $"(g) 矩形選択の途中で表示へ: 矩形選択は取りやめ、矩形は消え、取り込みを放した (途中 {fileList.IsMarqueeActive}、取り込み {string.Join(",", captures)})");
            listView.SelectedItems.Clear();
            Ui.Pump();

            // ---- (h) 表示していないタブ (同じペインの別のタブ) は、次に表示したときに新しい設定で並ぶ ----
            var service = main.Service;
            service.ActivateTab(other.Model);
            Ui.WaitUntil(() => other.List is { IsActive: true }, 5_000);
            service.Navigate(other.Model, root);
            Ui.WaitUntil(() => other.List is { } ol && Settled(ol, rootAll) && FileListViewModel.KeyOf(ol.Path) == FileListViewModel.KeyOf(root), 10_000);
            Ui.WaitFor(200);
            var otherVm = other.List!;
            Isolation.Check(otherVm.Items.Count == rootAll, $"(h) 別のタブで確認用のフォルダーの根を表示 (Items {otherVm.Items.Count}、期待 {rootAll})");
            service.ActivateTab(tab.Model);
            Ui.WaitUntil(() => Settled(vm, rootAll), 10_000);
            Ui.WaitFor(200);
            main.ToggleShowHidden();
            Ui.WaitUntil(() => Settled(vm, rootVisible), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(!otherVm.IsActive && !settings.List.ShowHidden, $"(h) 別のタブを隠した間に非表示へ切り替えた (別のタブは表示中 {otherVm.IsActive}、設定 {settings.List.ShowHidden})");
            service.ActivateTab(other.Model);
            Ui.WaitUntil(() => Settled(otherVm, rootVisible) && otherVm.HiddenCount == rootHidden, 10_000);
            Ui.WaitFor(200);
            Isolation.Check(otherVm.Items.Count == rootVisible && otherVm.HiddenCount == rootHidden && !ShowsHidden(otherVm),
                $"(h) 別のタブを表示すると新しい設定で並ぶ (Items {otherVm.Items.Count}、期待 {rootVisible}。隠した数 {otherVm.HiddenCount})");
            service.Navigate(other.Model, otherHome);
            Ui.WaitUntil(() => other.List is { } ol2 && ol2.Status is ListingStatus.Live && FileListViewModel.KeyOf(ol2.Path) == FileListViewModel.KeyOf(otherHome), 10_000);
            service.ActivateTab(tab.Model);
            Ui.WaitUntil(() => Settled(vm, rootVisible), 10_000);
            Ui.WaitFor(200);

            // ---- (e) 隠し項目だけのフォルダー (非表示のとき) ----
            Directory.CreateDirectory(onlyHidden);
            foreach (var n in new[] { "隠し_01.ini", "隠し_02.ini" })
            {
                var p = Path.Combine(onlyHidden, n);
                File.WriteAllBytes(p, new byte[8]);
                File.SetAttributes(p, FileAttributes.Hidden);
            }
            if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(onlyHidden, "隠し_01.ini"), out var where),
                    $"(e) 隠し項目だけのフォルダーはハーネスの今回の作業フォルダーの中 ({where})"))
            {
                return;
            }
            service.Navigate(tab.Model, onlyHidden);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(onlyHidden)
                               && vm.PlaceholderText is not null && vm.PlaceholderText != "読み込み中…", 10_000);
            Ui.WaitFor(300);
            const string emptyText = "このフォルダーは空です (隠し項目 2 個)";
            Isolation.Check(vm.Items.Count == 0 && vm.HiddenCount == 2 && vm.PlaceholderText == emptyText,
                $"(e) 隠し項目だけのフォルダー: 「{vm.PlaceholderText}」(期待「{emptyText}」、Items {vm.Items.Count}、隠した数 {vm.HiddenCount})");
            context.Shoot("only-hidden");
            vm.FilterText = "x";
            Ui.WaitUntil(() => vm.PlaceholderText == "一致する項目はありません", 5_000);
            Isolation.Check(vm.PlaceholderText == "一致する項目はありません",
                $"(e) 絞り込みに 1 文字入れると「{vm.PlaceholderText}」(期待「一致する項目はありません」)");
            vm.FilterText = "";
            Ui.WaitUntil(() => vm.PlaceholderText == emptyText, 5_000);

            // ---- (f) 作成のあとに選ぶ項目が隠し項目: 選ばず、名前の変更も始めず、状態バーで知らせる ----
            services!.UseFileOpsForHarness(ops);
            if (!Isolation.Check(vm.CanModify, $"(f) 一覧は変更できる ({vm.CanModify})"))
            {
                return;
            }
            ops.CreateOverrideForHarness = (dir, name, _) =>
            {
                var made = Path.Combine(onlyHidden, name);
                var d = Directory.CreateDirectory(made);
                d.Attributes |= FileAttributes.Hidden;
                return new ShellOpResult(ShellOpOutcome.Done, made);
            };
            main.StatusBar.ShowTransient("", 0);
            selects.Clear();
            rowFocus.Clear();
            boxFocus.Clear();
            var created = vm.NewFolderAsync();
            Ui.WaitUntil(() => created.IsCompleted, 10_000);
            Ui.WaitUntil(() => main.StatusBar.TransientText == HiddenNotice || vm.Items.Any(i => i.IsEditing) || selects.Count > 0, 10_000);
            Ui.WaitFor(300);
            Isolation.Check(main.StatusBar.TransientText == HiddenNotice,
                $"(f) 作った項目が隠し項目: 状態バー「{main.StatusBar.TransientText}」(期待「{HiddenNotice}」)");
            Isolation.Check(selects.Count == 0 && vm.SelectedItems.Count == 0 && !vm.Items.Any(i => i.IsEditing) && boxFocus.Count == 0,
                $"(f) 作った項目は選ばれず、名前の変更も始まらない (選ばれた {selects.Count}、選択 {vm.SelectedItems.Count}、編集中 {vm.Items.Count(i => i.IsEditing)}、欄へのフォーカスの頼み {boxFocus.Count})");
            Isolation.Check(vm.Items.Count == 0 && vm.HiddenCount == 3,
                $"(f) 一覧に隠しフォルダーは出ない (Items {vm.Items.Count}、隠した数 {vm.HiddenCount})");

            // ---- (f2) 修正 2: 表示する設定で、作った隠し項目が絞り込みで外れているだけなら、隠し項目の知らせは出さない (今までどおり黙ってあきらめる) ----
            settings.List.ShowHidden = true;
            main.ApplyShowHidden();
            Ui.WaitUntil(() => vm.Items.Count == 3 && vm.HiddenCount == 0, 5_000);
            vm.FilterText = "隠し_";
            Ui.WaitUntil(() => vm.Items.Count == 2 && vm.Items.All(i => i.Name.StartsWith("隠し_", StringComparison.Ordinal)), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(vm.Items.Count == 2 && !vm.Items.Any(i => i.Name == "新しいフォルダー"),
                $"(f2) 表示する設定・絞り込み「隠し_」: 隠しフォルダー「新しいフォルダー」は絞り込みで外れている (Items {string.Join(" / ", vm.Items.Select(i => i.Name))})");
            main.StatusBar.ShowTransient("", 0);
            selects.Clear();
            boxFocus.Clear();
            var refreshesBefore = vm.RefreshRequests;
            var created2 = vm.NewFolderAsync();
            Ui.WaitUntil(() => created2.IsCompleted, 10_000);
            Ui.WaitUntil(() => vm.RefreshRequests > refreshesBefore, 5_000);
            // 読み直しが届いて控えが解かれる (反映) まで待つ。知らせが出るならこの間に出る
            Ui.WaitFor(1500);
            Isolation.Check(string.IsNullOrEmpty(main.StatusBar.TransientText),
                $"(f2) 絞り込みで外れているだけ: 隠し項目の知らせは出ない (状態バー「{main.StatusBar.TransientText}」、期待 なし。読み直しの頼み {vm.RefreshRequests - refreshesBefore} 回)");
            Isolation.Check(selects.Count == 0 && vm.SelectedItems.Count == 0 && !vm.Items.Any(i => i.IsEditing) && boxFocus.Count == 0,
                $"(f2) 作った項目は選ばれず、名前の変更も始まらない (選ばれた {selects.Count}、選択 {vm.SelectedItems.Count}、編集中 {vm.Items.Count(i => i.IsEditing)})");
            vm.FilterText = "";

            // ---- (j) L03 (0.2.5 設計 5.1): 表示する設定でも、隠し属性つきの ~ で始まるファイルは出さない (エクスプローラーと同じ)。
            //      隠し属性の無い ~$ のファイルと、隠し属性つきの ~ のフォルダーは今までどおり薄く出る ----
            if (!Isolation.Check(settings.List.ShowHidden, $"(j) 表示する設定のまま ({settings.List.ShowHidden})"))
            {
                return;
            }
            Directory.CreateDirectory(tildeDir);
            void WriteFile(string dir, string name, bool hidden)
            {
                var p = Path.Combine(dir, name);
                File.WriteAllBytes(p, new byte[8]);
                if (hidden)
                {
                    File.SetAttributes(p, FileAttributes.Hidden);
                }
            }
            WriteFile(tildeDir, TildeHiddenFile, hidden: true);
            WriteFile(tildeDir, TildeHiddenTemp, hidden: true);
            WriteFile(tildeDir, TildePlainFile, hidden: false);
            WriteFile(tildeDir, RenameFrom, hidden: false);
            Directory.CreateDirectory(Path.Combine(tildeDir, TildeHiddenFolder)).Attributes |= FileAttributes.Hidden;
            Directory.CreateDirectory(tildeOnly);
            WriteFile(tildeOnly, TildeHiddenFile, hidden: true);
            if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(tildeDir, TildeHiddenFile), out var tildeWhere)
                                 && ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(tildeOnly, TildeHiddenFile), out _),
                    $"(j) ~ の確認用のフォルダーはハーネスの今回の作業フォルダーの中 ({tildeWhere})"))
            {
                return;
            }
            service.Navigate(tab.Model, tildeDir);
            Ui.WaitUntil(() => Settled(vm, 3) && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(tildeDir), 10_000);
            Ui.WaitFor(300);
            var tildeNames = vm.Items.Select(i => i.Name).ToArray();
            Isolation.Check(FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(tildeDir) && !tildeNames.Contains(TildeHiddenFile) && !tildeNames.Contains(TildeHiddenTemp),
                $"(j) 表示する設定: 隠し属性つきの「{TildeHiddenFile}」と「{TildeHiddenTemp}」は行に無い (Items {string.Join(" / ", tildeNames)})");
            var plainTilde = vm.Items.FirstOrDefault(i => i.Name == TildePlainFile);
            var hiddenFolder = vm.Items.FirstOrDefault(i => i.Name == TildeHiddenFolder);
            Isolation.Check(plainTilde is { IsFaded: true } && hiddenFolder is { IsFaded: true, IsDirectory: true },
                $"(j) 隠し属性の無い「{TildePlainFile}」と、隠し属性つきのフォルダー「{TildeHiddenFolder}」は薄く出る ({(plainTilde is null ? "なし" : $"薄い {plainTilde.IsFaded}")} / {(hiddenFolder is null ? "なし" : $"薄い {hiddenFolder.IsFaded}")})");
            Isolation.Check(vm.Items.Count == 3 && vm.HiddenCount == 2,
                $"(j) 行は 3 つ、出さなかった数は 2 (Items {vm.Items.Count}、隠した数 {vm.HiddenCount})");
            context.Shoot("tilde-on");

            // 表示する設定のまま、ふつうのファイルを隠し属性つきの ~ の名前に変える (差し替えた名前の変更。作業フォルダーの中で名前を変え、隠し属性を付ける)
            ops.RenameOverrideForHarness = (path, newName) =>
            {
                var dest = Path.Combine(Path.GetDirectoryName(path)!, newName);
                File.Move(path, dest);
                File.SetAttributes(dest, FileAttributes.Hidden);
                return dest;
            };
            var renameItem = vm.Items.FirstOrDefault(i => i.Name == RenameFrom);
            if (!Isolation.Check(renameItem is not null, $"(j) 名前を変える「{RenameFrom}」が行にある"))
            {
                return;
            }
            main.StatusBar.ShowTransient("", 0);
            selects.Clear();
            boxFocus.Clear();
            renameItem!.EditName = RenameTo;
            renameItem.IsEditing = true;
            var renamed = vm.CommitRenameAsync(renameItem);
            Ui.WaitUntil(() => renamed.IsCompleted, 10_000);
            Ui.WaitUntil(() => main.StatusBar.TransientText == HiddenNotice || selects.Count > 0, 10_000);
            Ui.WaitFor(300);
            Isolation.Check(main.StatusBar.TransientText == HiddenNotice,
                $"(j) 表示する設定で、名前を変えた項目が隠し属性つきの ~ のファイル: 状態バー「{main.StatusBar.TransientText}」(期待「{HiddenNotice}」)");
            Isolation.Check(selects.Count == 0 && !vm.Items.Any(i => i.Name == RenameTo) && vm.HiddenCount == 3,
                $"(j) 名前を変えた「{RenameTo}」は行に出ず、選ばれない (選ばれた {selects.Count}、Items {string.Join(" / ", vm.Items.Select(i => i.Name))}、隠した数 {vm.HiddenCount})");
            ops.RenameOverrideForHarness = null;

            // 項目が隠し属性つきの ~$ のファイルだけのフォルダー: 表示する設定でも「このフォルダーは空です (隠し項目 1 個)」
            service.Navigate(tab.Model, tildeOnly);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(tildeOnly)
                               && vm.PlaceholderText is not null && vm.PlaceholderText != "読み込み中…", 10_000);
            Ui.WaitFor(300);
            const string tildeOnlyText = "このフォルダーは空です (隠し項目 1 個)";
            Isolation.Check(vm.Items.Count == 0 && vm.HiddenCount == 1 && vm.PlaceholderText == tildeOnlyText,
                $"(j) 隠し属性つきの ~$ のファイルだけのフォルダー (表示する設定): 「{vm.PlaceholderText}」(期待「{tildeOnlyText}」、Items {vm.Items.Count}、隠した数 {vm.HiddenCount})");
            context.Shoot("tilde-only");
        }
        finally
        {
            settingsVm?.Detach();
            vm.ItemsApplied -= OnApplied;
            main.SettingsSaveRequested -= OnSave;
            fileList.EndMarquee(commit: false);
            fileList.MarqueeCaptureOverride = null;
            fileList.FocusRequestOverride = null;
            fileList.FocusRenameBoxOverride = null;
            foreach (var i in vm.Items.Where(i => i.IsEditing))
            {
                vm.CancelRename(i);
            }
            ops.CreateOverrideForHarness = null;
            ops.RenameOverrideForHarness = null;
            services!.UseFileOpsForHarness(null);
            vm.FilterText = "";
            // 後の場面は「表示する」を前提にしている
            settings.List.ShowHidden = true;
            main.ApplyShowHidden();
            var service = main.Service;
            if (!string.Equals(other.Model.IntendedPath, otherHome, StringComparison.Ordinal))
            {
                service.Navigate(other.Model, otherHome);
            }
            if (!ReferenceEquals(pane.ActiveTab, tab))
            {
                service.ActivateTab(tab.Model);
            }
            if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
            {
                service.Navigate(tab.Model, home);
            }
            listView.SelectedItems.Clear();
            main.StatusBar.ShowTransient("", 0);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.Items.Count == rootAll, 10_000);
            Ui.WaitFor(300);
        }
    }
}
