using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Input;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-groups (0.2.4 Task 5・Task 6、設計書 3.3・3.4): 一覧の ViewModel の、見出しの入った並び <see cref="FileListViewModel.Rows"/>。
/// グループ化が効いていないときは <see cref="FileListViewModel.Items"/> と同じインスタンス。効いているときは見出し (<see cref="GroupHeaderRow"/>) と項目を表示の順に並べる。
/// <see cref="FileListViewModel.Items"/> は項目だけ (= Rows から見出しを除いた順)。グループ化はタブの値で、フォルダーを移っても・複製しても続く。
/// 「PC」(ファイルシステムでない場所) ではグループ化しない (値は残し、メニューの「グループ化」を無効にする)。メニューは組み立てて中身を見るだけで開かない。
/// 画面 (Task 6): 一覧は Rows に結ぶ。詳細と一覧の表示で、見出しの行の器 (高さ = 行の高さ、選ばれない、フォーカスを受けない、マウスの当たりから外す)、
/// 全選択・キー・矩形選択・押下・F2・スクロールの位置の控え・読み直しで項目が別のグループへ移ったときの選択を主張する。
/// キーは自分で作った KeyEventArgs を一覧に流す (合成入力なし)。フォーカスの頼みは <see cref="FocusSeam"/> で控えるだけ、矩形選択のキャプチャは
/// <see cref="FileListView.MarqueeCaptureOverride"/> で控えるだけ。見出しをまたぐ矢印は、WPF の一覧が使う予測 (<see cref="UIElement.PredictFocus"/>。フォーカスは動かさない) で主張する。
/// Task 7: アイコン・小さいアイコン・タイルの表示で見出しが横幅いっぱいの 1 行を使うこと ((i))、項目 2000 個の詳細の表示で器が仮想化され、
/// 使い回されたあとも見出しと項目の見た目が入れ替わらないこと ((j))、グループ化なしでは Rows が Items と同じで器の数も同じ程度なこと ((k))。
/// 日付は走らせた時刻から作る (今日 = 今の 1 分前、昨日 = 今日の日付の前日の 12:00、かなり前 = 400 日前。0 時から 2 分の間に始まったら 0:02 まで待つ)。
/// </summary>
internal sealed class ListGroupsScene : IScene
{
    private const string Today1 = "見積_1_控.txt";
    private const string TodayDir = "見積_2_控";
    private const string Today3 = "見積_3_控.txt";
    private const string Yesterday = "見積_5.txt";
    private const string Old8 = "見積_8_控.txt";
    private const string Old9 = "見積_9_控.txt";

    public string Name => "list-groups";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var settings = main.Settings;
        var service = main.Service;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var root = context.Fixture.Root;
        if (!Isolation.Check(ReferenceEquals(main.ActivePane, pane) && FileListViewModel.KeyOf(home) == FileListViewModel.KeyOf(root) && settings.List.ShowHidden && tab.Model.GroupBy is null,
                $"グループ化: アクティブなペインの 1 つ目のタブが確認用のフォルダーの根、共通の準備は「表示する」({settings.List.ShowHidden})、グループ化なし ({tab.Model.GroupBy ?? "null"})"))
        {
            return;
        }

        // 0 時の直後は「今の 1 分前」が前の日になりうる: 0:02 まで待つ
        var since = DateTime.Now.TimeOfDay;
        if (since < TimeSpan.FromMinutes(2))
        {
            Ui.WaitFor((int)(TimeSpan.FromMinutes(2) - since).TotalMilliseconds + 1000);
        }

        var work = Path.GetDirectoryName(root)!;
        var suffix = context.Theme + (context.HighContrast ? "-hc" : "");
        var dates = Path.Combine(work, "list-groups-" + suffix);
        var other = Path.Combine(work, "list-groups-other-" + suffix);
        var empty = Path.Combine(work, "list-groups-empty-" + suffix);
        var onlyHidden = Path.Combine(work, "list-groups-hidden-" + suffix);
        var now = DateTime.Now;
        var todayTime = now.AddMinutes(-1);
        var yesterdayTime = now.Date.AddDays(-1).AddHours(12);
        var oldTime = now.AddDays(-400);
        Directory.CreateDirectory(dates);
        foreach (var (name, time) in new[] { (Today1, todayTime), (Today3, todayTime), (Yesterday, yesterdayTime), (Old8, oldTime), (Old9, oldTime) })
        {
            var p = Path.Combine(dates, name);
            File.WriteAllBytes(p, new byte[16]);
            File.SetLastWriteTime(p, time);
        }
        var dir = Path.Combine(dates, TodayDir);
        Directory.CreateDirectory(dir);
        Directory.SetLastWriteTime(dir, todayTime);
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(other, "企画_01.txt"), new byte[8]);
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(onlyHidden);
        foreach (var n in new[] { "隠し_01.ini", "隠し_02.ini" })
        {
            var p = Path.Combine(onlyHidden, n);
            File.WriteAllBytes(p, new byte[8]);
            File.SetAttributes(p, FileAttributes.Hidden);
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(dates, Today1), out var where)
                             && ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(onlyHidden, "隠し_01.ini"), out _),
                $"グループ化: 作った項目はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }

        var applied = 0;
        void OnApplied(object? sender, ItemsAppliedEventArgs e) => applied++;
        var rowsChanged = 0;
        void OnProperty(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(FileListViewModel.Rows))
            {
                rowsChanged++;
            }
        }
        vm.ItemsApplied += OnApplied;
        vm.PropertyChanged += OnProperty;
        TabViewModel? duplicate = null;
        TabViewModel? fresh = null;
        try
        {
            static string Describe(System.Collections.IList rows) =>
                string.Join(" ", rows.Cast<object>().Select(r => r switch
                {
                    GroupHeaderRow h => $"[{h.Title} {h.Count}]",
                    FileItemViewModel i => i.Name,
                    _ => "?" + r,
                }));
            bool At(string path, int count) =>
                vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(path) && vm.Items.Count == count;
            bool ItemsMatchRows() =>
                vm.Items.SequenceEqual(vm.Rows.OfType<FileItemViewModel>(), ReferenceEqualityComparer.Instance)
                && vm.Rows.Count == vm.Items.Count + vm.Rows.OfType<GroupHeaderRow>().Count();

            service.Navigate(tab.Model, dates);
            Ui.WaitUntil(() => At(dates, 6), 10_000);
            Ui.WaitFor(300);
            var none = $"{TodayDir} {Today1} {Today3} {Yesterday} {Old8} {Old9}";
            Isolation.Check(At(dates, 6) && Describe(vm.Rows) == none && ReferenceEquals(vm.Rows, vm.Items),
                $"準備: グループ化なしの並び「{Describe(vm.Rows)}」(期待「{none}」。フォルダーが先頭)、Rows は Items と同じインスタンス ({ReferenceEquals(vm.Rows, vm.Items)})");
            Isolation.Check(vm.CanGroup && vm.GroupBy is null, $"準備: ファイルシステムのフォルダーなのでグループ化できる ({vm.CanGroup})、値は null ({vm.GroupBy ?? "null"})");

            // ---- (a) 更新日時でグループ化: 見出し (今日 3 / 昨日 1 / かなり前 2) と項目。今日の中でフォルダーは名前の順 ----
            var byModified = $"[今日 3] {Today1} {TodayDir} {Today3} [昨日 1] {Yesterday} [かなり前 2] {Old8} {Old9}";
            rowsChanged = 0;
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => Describe(vm.Rows) == byModified, 5_000);
            Ui.WaitFor(200);
            Isolation.Check(Describe(vm.Rows) == byModified,
                $"(a) 更新日時: Rows「{Describe(vm.Rows)}」(期待「{byModified}」)");
            Isolation.Check(vm.GroupBy == ListingColumns.Modified && tab.Model.GroupBy == ListingColumns.Modified && rowsChanged >= 1,
                $"(a) 値はタブに入った ({tab.Model.GroupBy ?? "null"})、Rows の変更を知らせた ({rowsChanged} 回)");
            Isolation.Check(!ReferenceEquals(vm.Rows, vm.Items) && ItemsMatchRows() && vm.Items.Count == 6,
                $"(a) Items に見出しは無く、Items の順 = Rows から見出しを除いた順 (Items {vm.Items.Count} 個: {string.Join(" ", vm.Items.Select(i => i.Name))})");
            Isolation.Check(vm.Rows.OfType<GroupHeaderRow>().All(h => !h.Title.Any(char.IsDigit)),
                $"(a) 見出しの文字に数を入れない ({string.Join(" / ", vm.Rows.OfType<GroupHeaderRow>().Select(h => h.Title))})");
            Isolation.Check(main.StatusBar.ItemsText == StatusBarViewModel.FormatCount(6),
                $"(a) 状態バーの件数「{main.StatusBar.ItemsText}」(期待「{StatusBarViewModel.FormatCount(6)}」。見出しは数えない)");
            context.Shoot("modified");

            // ---- (b) 絞り込みで昨日の 1 つを外す → 昨日の見出しが消える ----
            var filtered = $"[今日 3] {Today1} {TodayDir} {Today3} [かなり前 2] {Old8} {Old9}";
            vm.FilterText = "控";
            Ui.WaitUntil(() => Describe(vm.Rows) == filtered, 5_000);
            Isolation.Check(Describe(vm.Rows) == filtered && ItemsMatchRows(),
                $"(b) 絞り込み「控」: Rows「{Describe(vm.Rows)}」(期待「{filtered}」。空のグループは出ない)");
            vm.FilterText = "";
            Ui.WaitUntil(() => Describe(vm.Rows) == byModified, 5_000);

            // ---- (g) 読み直しで並びも見出しも同じなら Rows は替わらず、ItemsApplied も来ない ----
            var rowsBefore = vm.Rows;
            applied = 0;
            rowsChanged = 0;
            var applies = vm.ApplyCount;
            vm.Refresh();
            Ui.WaitUntil(() => vm.ApplyCount > applies, 5_000);
            Ui.WaitFor(300);
            Isolation.Check(vm.ApplyCount > applies && ReferenceEquals(vm.Rows, rowsBefore) && applied == 0 && rowsChanged == 0,
                $"(g) 読み直し (反映 {vm.ApplyCount - applies} 回): Rows は同じインスタンス ({ReferenceEquals(vm.Rows, rowsBefore)})、ItemsApplied {applied} 回、Rows の変更 {rowsChanged} 回 (期待 0)");
            // グループ化だけを変える (名前: 全部「漢字」。項目の並びは更新日時のときと同じ) → 差し替えて ItemsApplied が来る
            var itemsBefore = vm.Items.ToArray();
            var byName = $"[漢字 6] {Today1} {TodayDir} {Today3} {Yesterday} {Old8} {Old9}";
            applied = 0;
            vm.SetGroupBy(ListingColumns.Name);
            Ui.WaitUntil(() => Describe(vm.Rows) == byName, 5_000);
            Ui.WaitFor(200);
            Isolation.Check(Describe(vm.Rows) == byName && vm.Items.SequenceEqual(itemsBefore, ReferenceEqualityComparer.Instance),
                $"(g) 名前でグループ化: Rows「{Describe(vm.Rows)}」(期待「{byName}」)、項目の並びは同じ");
            Isolation.Check(applied == 1, $"(g) グループ化だけを変えると ItemsApplied が来る ({applied} 回、期待 1)");

            // ---- (c) グループ化なしへ戻す → Rows は Items と同じインスタンス、フォルダーが先頭 ----
            vm.SetGroupBy(null);
            Ui.WaitUntil(() => ReferenceEquals(vm.Rows, vm.Items) && Describe(vm.Rows) == none, 5_000);
            Isolation.Check(ReferenceEquals(vm.Rows, vm.Items) && Describe(vm.Rows) == none && vm.GroupBy is null && tab.Model.GroupBy is null,
                $"(c) なし: Rows は Items と同じインスタンス ({ReferenceEquals(vm.Rows, vm.Items)})、並び「{Describe(vm.Rows)}」(期待「{none}」)");

            // ---- (f) 右クリックの「グループ化」: 「並べ替え」の次、子 5 つ、今の値に丸印 ----
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => Describe(vm.Rows) == byModified, 5_000);
            var menu = FileListView.BackgroundPrepend(vm, canPaste: false);
            var sortAt = menu.FindIndex(i => i.Text == "並べ替え");
            var group = menu.FirstOrDefault(i => i.Text == "グループ化");
            var children = group?.Children ?? Array.Empty<CustomMenuItem>();
            var expectedTexts = new[] { "(なし)", "名前", "更新日時", "種類", "サイズ" };
            Isolation.Check(group is not null && menu.IndexOf(group) == sortAt + 1 && group.Enabled,
                $"(f) 「グループ化」は「並べ替え」の次 (位置 {(group is null ? -1 : menu.IndexOf(group))}、並べ替え {sortAt})、有効 ({group?.Enabled})");
            // 0.2.5 (Task 8): 5 つのあとに区切り・「すべて折りたたむ」「すべて展開」が続く (並びは (13) が見る)。ここでは先頭の 5 つを見る
            var choices = children.Take(5).ToList();
            Isolation.Check(choices.Select(c => c.Text).SequenceEqual(expectedTexts)
                            && choices.Select(c => c.Checked).SequenceEqual(new[] { false, false, true, false, false })
                            && choices.All(c => c.CheckKind == MenuCheckKind.Radio),
                $"(f) 子: {string.Join(" / ", choices.Select(c => c.Text + (c.Checked ? " ●" : "") + $"({c.CheckKind})"))} (期待 {string.Join(" / ", expectedTexts)}、更新日時に丸印)");
            if (choices.Count == 5)
            {
                children[0].Invoke();
                Ui.WaitUntil(() => ReferenceEquals(vm.Rows, vm.Items), 5_000);
                Isolation.Check(vm.GroupBy is null && ReferenceEquals(vm.Rows, vm.Items), $"(f) 「(なし)」を押すとグループ化なし ({vm.GroupBy ?? "null"})");
                children[2].Invoke();
                Ui.WaitUntil(() => Describe(vm.Rows) == byModified, 5_000);
                Isolation.Check(vm.GroupBy == ListingColumns.Modified && Describe(vm.Rows) == byModified, $"(f) 「更新日時」を押すと更新日時 ({vm.GroupBy ?? "null"})");
            }

            // ---- コマンド: 5 つ、説明、既定のキーなし、実行で値が変わる ----
            var commands = new[]
            {
                (CommandIds.ListGroupByNone, "list.groupBy.none", "グループ化: なし", (string?)null),
                (CommandIds.ListGroupByName, "list.groupBy.name", "グループ化: 名前", ListingColumns.Name),
                (CommandIds.ListGroupByModified, "list.groupBy.modified", "グループ化: 更新日時", ListingColumns.Modified),
                (CommandIds.ListGroupByType, "list.groupBy.type", "グループ化: 種類", ListingColumns.Type),
                (CommandIds.ListGroupBySize, "list.groupBy.size", "グループ化: サイズ", ListingColumns.Size),
            };
            var keyRows = KeysItem.BuildRows(Keymap.Default).ToList();
            foreach (var (id, literal, text, value) in commands)
            {
                var row = keyRows.FirstOrDefault(r => r.CommandId == id);
                Isolation.Check(id == literal && CommandDescriptions.For(id) == text && row is { GestureText: "(なし)" } && row.Gestures.Count == 0
                                && CommandIds.NoDefaultKey.Contains(id),
                    $"コマンド「{id}」: 説明「{CommandDescriptions.For(id)}」(期待「{text}」)、キーの設定の行 {(row is null ? "なし" : row.GestureText)}、既定のキーなし ({CommandIds.NoDefaultKey.Contains(id)})");
                var ctx = main.CreateContext();
                var canRun = main.Commands.CanRun(id, ctx);
                if (canRun)
                {
                    main.Commands.Run(id, ctx);
                    Ui.Pump();
                }
                Isolation.Check(canRun && vm.GroupBy == value, $"コマンド「{id}」を実行すると値は {value ?? "null"} ({vm.GroupBy ?? "null"}、実行できる {canRun})");
            }

            // ---- (d) 同じタブで別のフォルダーへ移る → 続く。複製 → 同じ値。新しいタブ → null ----
            vm.SetGroupBy(ListingColumns.Modified);
            service.Navigate(tab.Model, other);
            Ui.WaitUntil(() => At(other, 1), 10_000);
            Ui.WaitFor(200);
            Isolation.Check(At(other, 1) && vm.GroupBy == ListingColumns.Modified && vm.Rows.OfType<GroupHeaderRow>().Count() == 1,
                $"(d) 別のフォルダーへ移ってもグループ化が続く ({vm.GroupBy ?? "null"}、Rows「{Describe(vm.Rows)}」)");
            service.Navigate(tab.Model, dates);
            Ui.WaitUntil(() => At(dates, 6) && Describe(vm.Rows) == byModified, 10_000);
            Isolation.Check(Describe(vm.Rows) == byModified, $"(d) 戻ると更新日時で並ぶ (「{Describe(vm.Rows)}」)");

            var before = pane.Tabs.ToList();
            pane.DuplicateTab(tab);
            Ui.WaitUntil(() => pane.Tabs.Count == before.Count + 1, 5_000);
            duplicate = pane.Tabs.FirstOrDefault(t => !before.Contains(t));
            Ui.WaitUntil(() => duplicate?.List is { IsActive: true } d && d.Status is ListingStatus.Live && d.Items.Count == 6, 10_000);
            Ui.WaitFor(200);
            var dupVm = duplicate?.List;
            Isolation.Check(duplicate is not null && duplicate.Model.GroupBy == ListingColumns.Modified && dupVm is not null && dupVm.GroupBy == ListingColumns.Modified
                            && Describe(dupVm.Rows) == byModified,
                $"(d) 複製したタブも更新日時 ({duplicate?.Model.GroupBy ?? "null"}、Rows「{(dupVm is null ? "なし" : Describe(dupVm.Rows))}」)");
            pane.CloseTab(duplicate);
            duplicate = null;
            Ui.WaitUntil(() => pane.Tabs.Count == before.Count, 5_000);

            var before2 = pane.Tabs.ToList();
            pane.NewTab();
            Ui.WaitUntil(() => pane.Tabs.Count == before2.Count + 1, 5_000);
            fresh = pane.Tabs.FirstOrDefault(t => !before2.Contains(t));
            Isolation.Check(fresh is not null && fresh.Model.GroupBy is null, $"(d) 新しいタブはグループ化なし ({fresh?.Model.GroupBy ?? "null"})");
            pane.CloseTab(fresh);
            fresh = null;
            Ui.WaitUntil(() => pane.Tabs.Count == before2.Count, 5_000);
            if (!ReferenceEquals(pane.ActiveTab, tab))
            {
                service.ActivateTab(tab.Model);
            }
            Ui.WaitUntil(() => At(dates, 6) && Describe(vm.Rows) == byModified, 10_000);

            // ---- (e) Review Focus 3: 空のフォルダー・隠し項目だけのフォルダー・「PC」では見出しが出ない ----
            service.Navigate(tab.Model, empty);
            Ui.WaitUntil(() => At(empty, 0) && vm.PlaceholderText is not null && vm.PlaceholderText != "読み込み中…", 10_000);
            Ui.WaitFor(200);
            Isolation.Check(At(empty, 0) && vm.Rows.Count == 0 && vm.PlaceholderText == "このフォルダーは空です",
                $"(e) 空のフォルダー: Rows {vm.Rows.Count} 行 (見出し {vm.Rows.OfType<GroupHeaderRow>().Count()})、案内「{vm.PlaceholderText}」");

            settings.List.ShowHidden = false;
            main.ApplyShowHidden();
            service.Navigate(tab.Model, onlyHidden);
            Ui.WaitUntil(() => At(onlyHidden, 0) && vm.HiddenCount == 2 && vm.PlaceholderText is not null && vm.PlaceholderText != "読み込み中…", 10_000);
            Ui.WaitFor(200);
            const string hiddenText = "このフォルダーは空です (隠し項目 2 個)";
            Isolation.Check(At(onlyHidden, 0) && vm.Rows.Count == 0 && vm.PlaceholderText == hiddenText,
                $"(e) 隠し項目だけのフォルダー (非表示): Rows {vm.Rows.Count} 行、案内「{vm.PlaceholderText}」(期待「{hiddenText}」)");
            settings.List.ShowHidden = true;
            main.ApplyShowHidden();

            service.Navigate(tab.Model, WorkspaceService.PcPath);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(WorkspaceService.PcPath)
                               && vm.FolderParsingName is not null && vm.Items.Count > 0, 10_000);
            Ui.WaitFor(300);
            var pcGroup = FileListView.BackgroundPrepend(vm, canPaste: false).FirstOrDefault(i => i.Text == "グループ化");
            Isolation.Check(vm.Items.Count > 0 && !vm.CanGroup && ReferenceEquals(vm.Rows, vm.Items) && pcGroup is { Enabled: false } && vm.GroupBy == ListingColumns.Modified,
                $"(e) PC: グループ化できない ({vm.CanGroup})、Rows は Items と同じインスタンス ({ReferenceEquals(vm.Rows, vm.Items)}、{vm.Items.Count} 個)、メニューの「グループ化」は無効 ({pcGroup?.Enabled})、値は残る ({vm.GroupBy ?? "null"})");

            // ---- 画面 (Task 6): 項目のフォルダーへ戻り、更新日時でグループ化した詳細と一覧の表示 ----
            service.Navigate(tab.Model, dates);
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => At(dates, 6) && Describe(vm.Rows) == byModified, 10_000);
            Ui.WaitFor(300);
            if (Isolation.Check(At(dates, 6) && Describe(vm.Rows) == byModified, $"画面: 項目のフォルダーへ戻り更新日時で並ぶ (「{Describe(vm.Rows)}」)"))
            {
                var byModifiedAfterTouch = $"[今日 4] {Today1} {TodayDir} {Today3} {Yesterday} [かなり前 2] {Old8} {Old9}";
                CheckScreen(context, pane, vm, Path.Combine(dates, Yesterday), () => Describe(vm.Rows), byModified, byModifiedAfterTouch);
            }

            // ---- 0.2.5 Task 8 (設計書 4.3): 見出しの折りたたみ。項目 12 個・グループ 4 つのフォルダーで (1)〜(13) ----
            CheckCollapse(context, pane, tab, vm, Path.Combine(work, "list-groups-fold-" + suffix), Path.Combine(work, "list-groups-fold2-" + suffix));

            // ---- 0.2.5 Task 9 (設計書 4.3「マウス」「見た目」): 見出しの印と、エクスプローラーに合わせたクリック。(1)〜(12) ----
            CheckHeaderClicks(context, pane, tab, vm, Path.Combine(work, "list-groups-click-" + suffix), Path.Combine(work, "list-groups-chev-many-" + suffix));

            // ---- (j)(k) 仮想化 (Task 7、設計書 3.4): 項目 2000 個のフォルダーの詳細の表示 ----
            CheckVirtualization(context, pane, tab, vm, Path.Combine(work, "list-groups-many-" + suffix));
        }
        finally
        {
            vm.ItemsApplied -= OnApplied;
            vm.PropertyChanged -= OnProperty;
            if (duplicate is not null && pane.Tabs.Contains(duplicate))
            {
                pane.CloseTab(duplicate);
            }
            if (fresh is not null && pane.Tabs.Contains(fresh))
            {
                pane.CloseTab(fresh);
            }
            vm.FilterText = "";
            vm.SetGroupBy(null);
            if (!settings.List.ShowHidden)
            {
                settings.List.ShowHidden = true;
                main.ApplyShowHidden();
            }
            if (!ReferenceEquals(pane.ActiveTab, tab))
            {
                service.ActivateTab(tab.Model);
            }
            if (!string.Equals(tab.Model.IntendedPath, home, StringComparison.Ordinal))
            {
                service.Navigate(tab.Model, home);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.IsActive && vm.Status is ListingStatus.Live
                               && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(home), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>
    /// 画面の部分 (Task 6 の (a)〜(h))。始めは更新日時でグループ化した詳細の表示 (行: [今日] 3 項目、[昨日] 1、[かなり前] 2)。
    /// 終わりに表示形式・差し込み口・一覧の高さを戻す (グループ化と場所は呼び出し側の finally が戻す)。
    /// </summary>
    /// <param name="touch">(f) で更新日時を今にするファイル (昨日の項目)。</param>
    /// <param name="describe">Rows の並びの文字 (呼び出し側の Describe)。</param>
    /// <param name="afterTouch">(f) の読み直しのあとの並び。</param>
    /// <param name="beforeTouch">始めの並び (更新日時のグループ化)。</param>
    private static void CheckScreen(SceneContext context, PaneViewModel pane, FileListViewModel vm, string touch, Func<string> describe, string beforeTouch, string afterTouch)
    {
        var main = context.Main;
        var fileList = FileListOf(ViewOf(context, pane));
        var list = fileList.ListControl;
        if (!Isolation.Check(ReferenceEquals(fileList.ViewModel, vm) && vm.Mode == ViewMode.Details, $"画面: アクティブなペインの一覧で、詳細の表示から始める ({vm.Mode})"))
        {
            return;
        }
        var focused = new List<(string Kind, UIElement Target)>();
        var savedFallback = FocusSeam.Fallback;
        var savedCapture = fileList.MarqueeCaptureOverride;
        FocusSeam.Fallback = (kind, target) => focused.Add((kind, target));
        fileList.MarqueeCaptureOverride = _ => true;
        try
        {
            if (!CheckRows(context, fileList, list, vm, focused, "詳細"))
            {
                return;
            }
            CheckRename(fileList, list, vm, main);
            CheckScrollMemory(fileList, list, vm);
            CheckHeadersOnlyDropped(fileList, list, vm, focused, describe, beforeTouch);

            // ---- (g) 一覧の表示 (列見出しなし) でも (a)〜(d) ----
            vm.SetMode(ViewMode.List);
            Ui.WaitUntil(() => vm.Mode == ViewMode.List, 5_000);
            Ui.WaitFor(300);
            list.UpdateLayout();
            CheckRows(context, fileList, list, vm, focused, "一覧");

            // ---- (i) アイコン・小さいアイコン・タイル (Task 7): 見出しは横幅いっぱいの 1 行 ----
            CheckWrapViews(context, fileList, list, vm);
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);

            // (f) は項目の更新日時を変えるので最後 (並びが変わる)
            CheckMovedToOtherGroup(list, vm, touch, describe, afterTouch);

            // ---- (h) グループ化を「なし」に戻すと、器に見出しは無い (0.2.3 と同じ画素は list-rows の場面が見る) ----
            vm.SetGroupBy(null);
            Ui.WaitUntil(() => ReferenceEquals(vm.Rows, vm.Items), 5_000);
            Ui.WaitFor(300);
            list.UpdateLayout();
            var made = Enumerable.Range(0, list.Items.Count).Select(i => list.ItemContainerGenerator.ContainerFromIndex(i)).ToList();
            Isolation.Check(ReferenceEquals(list.ItemsSource, vm.Items) && list.Items.Count == vm.Items.Count
                            && made.All(c => c is ListViewItem { DataContext: FileItemViewModel }),
                $"(h) なし: 一覧は Items に結び ({ReferenceEquals(list.ItemsSource, vm.Items)})、行 {list.Items.Count} (項目 {vm.Items.Count})、器はみな項目の行 (見出し {made.Count(c => c is ListViewItem { DataContext: GroupHeaderRow })})");
            var first = (ListViewItem)made[0]!;
            Isolation.Check(first.Template?.FindName("Cells", first) is GridViewRowPresenter && Math.Abs(first.ActualHeight - fileList.RowHeight) < 0.01,
                $"(h) なし: 項目の行は今までの行のテンプレート (Cells あり)、高さ {first.ActualHeight:0.##} (期待 {fileList.RowHeight})");
        }
        finally
        {
            fileList.EndMarquee(commit: false);
            FocusSeam.Fallback = savedFallback;
            fileList.MarqueeCaptureOverride = savedCapture;
            list.ClearValue(FrameworkElement.HeightProperty);
            if (vm.Mode != ViewMode.Details)
            {
                vm.SetMode(ViewMode.Details);
            }
            list.UnselectAll();
            Ui.Pump();
        }
    }

    /// <summary>
    /// (i) アイコン・小さいアイコン・タイルの表示 (Task 7、設計書 3.3): 見出しの器はパネルの横幅いっぱい (≧ 見えている幅) で段の左端から始まり、
    /// 高さは <see cref="FileListView.WrapGroupHeaderHeight"/>。見出しの次の項目は次の段の左端から。見出しと同じ段に項目は無い。
    /// 矩形選択 (器の矩形との交差) が見出しをまたいでも、選ぶのは項目だけ。終わりは詳細の表示に戻さない (呼び出し側が戻す)。
    /// </summary>
    private static void CheckWrapViews(SceneContext context, FileListView fileList, ListView list, FileListViewModel vm)
    {
        var sv = ScrollerOf(list);
        foreach (var (mode, part) in new[] { (ViewMode.Icons, "icons"), (ViewMode.SmallIcons, "small"), (ViewMode.Tiles, "tiles") })
        {
            vm.SetMode(mode);
            Ui.WaitUntil(() => vm.Mode == mode, 5_000);
            Ui.WaitFor(300);
            list.UnselectAll();
            sv.ScrollToVerticalOffset(0);
            Ui.Pump();
            var containers = Containers(list);
            var panel = containers.Count > 0 && containers[0] is { } c0 ? VisualTreeHelper.GetParent(c0) as Panel : null;
            if (!Isolation.Check(panel is not null && containers.All(c => c is not null) && containers.Count == vm.Rows.Count,
                    $"{part} (i) 器 {containers.Count(c => c is not null)} / {vm.Rows.Count}、パネル {panel?.GetType().Name ?? "なし"}"))
            {
                return;
            }
            var rects = containers.Select(c => c!.TransformToAncestor(panel!).TransformBounds(new Rect(c!.RenderSize))).ToList();
            string R(int i) => $"{rects[i].Left:0.#},{rects[i].Top:0.#} {rects[i].Width:0.#}x{rects[i].Height:0.#}";
            var headerAt = Enumerable.Range(0, containers.Count).Where(i => containers[i]!.DataContext is GroupHeaderRow).ToList();
            Isolation.Check(headerAt.SequenceEqual(new[] { 0, 4, 6 }), $"{part} (i) 見出しの行 {string.Join(",", headerAt)} (期待 0,4,6)");
            foreach (var k in headerAt)
            {
                var head = containers[k]!;
                var title = ((GroupHeaderRow)head.DataContext).Title;
                var r = rects[k];
                Isolation.Check(r.Width >= sv.ViewportWidth - 1 && r.Width <= panel!.ActualWidth + 0.5 && Math.Abs(r.Left) < 0.01
                                && Math.Abs(r.Height - FileListView.WrapGroupHeaderHeight) < 0.01,
                    $"{part} (i) 見出し「{title}」: 幅 {r.Width:0.##} ≧ 見えている幅 {sv.ViewportWidth:0.##} − 1 (パネル {panel!.ActualWidth:0.##}、縦のスクロールバー {sv.ComputedVerticalScrollBarVisibility})、左端 {r.Left:0.##}、高さ {r.Height:0.##} (期待 {FileListView.WrapGroupHeaderHeight})");
                var sharing = Enumerable.Range(0, containers.Count)
                    .Where(j => j != k && rects[j].Top < r.Bottom - 0.01 && rects[j].Bottom > r.Top + 0.01).ToList();
                Isolation.Check(sharing.Count == 0,
                    $"{part} (i) 見出し「{title}」の段 ({r.Top:0.#}〜{r.Bottom:0.#}) にほかの器が無い ({(sharing.Count == 0 ? "なし" : string.Join(" / ", sharing.Select(j => Names(new[] { containers[j]!.DataContext }) + " " + R(j))))})");
                var next = k + 1;
                Isolation.Check(next < containers.Count && Math.Abs(rects[next].Left) < 0.01 && Math.Abs(rects[next].Top - r.Bottom) < 0.01,
                    $"{part} (i) 見出し「{title}」の次の項目は次の段の左端から ({(next < containers.Count ? Names(new[] { containers[next]!.DataContext }) + " " + R(next) : "なし")}、見出しの下端 {r.Bottom:0.#})");
            }
            var first = containers[0]!;
            var titleBlock = first.Template?.FindName("HeaderTitle", first) as TextBlock;
            var countBlock = first.Template?.FindName("HeaderCount", first) as TextBlock;
            var line = first.Template?.FindName("HeaderLine", first) as Border;
            var lineBottom = line is null ? double.NaN : line.TranslatePoint(new Point(0, line.ActualHeight), first).Y;
            var titleLeft = titleBlock is null ? double.NaN : titleBlock.TranslatePoint(new Point(0, 0), first).X;
            Isolation.Check(titleBlock is { Text: "今日" } && countBlock is { Text: "3" } && Is(titleBlock.Foreground, "Tnd.Text2") && Is(countBlock.Foreground, "Tnd.Text3")
                            && line is not null && Is(line.Background, "Tnd.Stroke") && Math.Abs(lineBottom - FileListView.WrapGroupHeaderHeight) < 0.01
                            && !first.Focusable && !first.IsHitTestVisible && first.Template?.FindName("Strip", first) is null,
                $"{part} (i) 最初の見出しの見た目: 文字「{titleBlock?.Text}」(Text2 {(titleBlock is null ? "なし" : Describe(titleBlock.Foreground))}、左端 {titleLeft:0.##})、数「{countBlock?.Text}」、下端の線 ({(line is null ? "なし" : Describe(line.Background))}、下端 {lineBottom:0.##})、フォーカス不可・当たりなし・帯なし");

            // 矩形選択: 見出し「今日」の右寄りの点から「昨日」の項目の中ほどまで。器の矩形と交わる行から見出しを除いた物が選ばれる
            var start = first.TranslatePoint(new Point(first.ActualWidth - 20, FileListView.WrapGroupHeaderHeight / 2), list);
            var target = containers[5]!;
            var end = target.TranslatePoint(new Point(target.ActualWidth / 2, target.ActualHeight / 2), list);
            var box = new Rect(start, end);
            var touched = Enumerable.Range(0, containers.Count)
                .Where(i => box.IntersectsWith(containers[i]!.TransformToAncestor(list).TransformBounds(new Rect(containers[i]!.RenderSize)))).ToList();
            var expected = touched.Select(i => vm.Rows[i]).OfType<FileItemViewModel>().ToArray();
            var started = fileList.ContentPointFromList(start) is { } a && fileList.BeginMarqueeAt(a, ModifierKeys.None);
            if (started && fileList.ContentPointFromList(end) is { } b)
            {
                fileList.UpdateMarqueeTo(b);
                Ui.Pump();
            }
            fileList.EndMarquee(commit: true);
            Ui.Pump();
            Isolation.Check(started && touched.Any(i => vm.Rows[i] is GroupHeaderRow) && expected.Length > 0 && SelectionIs(list, vm, expected),
                $"{part} (i) 矩形選択 (見出し「今日」から「{Names(new[] { target.DataContext })}」まで): 始まった ({started})、矩形に触れた行「{Names(touched.Select(i => vm.Rows[i]))}」、選択「{Names(list.SelectedItems)}」(期待「{Names(expected)}」、見出しなし)");
            list.UnselectAll();
            Ui.Pump();
            list.SelectAll();
            Ui.Pump();
            Isolation.Check(SelectionIs(list, vm, vm.Items.ToArray()), $"{part} (i) 全選択: 選択 {list.SelectedItems.Count} (見出し {list.SelectedItems.OfType<GroupHeaderRow>().Count()}、期待 {vm.Items.Count})");
            list.UnselectAll();
            Ui.Pump();
            context.Shoot("wrap-" + part);
        }
    }

    /// <summary>
    /// (j)(k) 仮想化 (Task 7、設計書 3.4)。項目 2000 個の一時フォルダーを詳細の表示で開く。
    /// (j) グループ化 = 名前: 作られた器は 200 より少ない。末尾・途中の見出し・先頭へ送ったあと (器が使い回されたあと)、作られている器のうち、
    /// 見出しの行の器だけが見出しの見た目 (<c>GroupHeaderTemplate</c>、高さ = 行の高さ)、項目の行の器だけが項目の見た目 (<c>RowTemplate</c> の Cells)。
    /// (k) グループ化なし: Rows は Items と同じインスタンス、作られた器の数も 200 より少ない (0.2.3 と同じ程度)。
    /// </summary>
    private static void CheckVirtualization(SceneContext context, PaneViewModel pane, TabViewModel tab, FileListViewModel vm, string folder)
    {
        const int Many = 2000;
        // 名前の最初の文字を 5 つの組に分ける (名前でグループ化すると見出しが 5 つ: 0 - 9 / I - P / Q - Z / かな / 漢字)
        var heads = new[] { "企画_", "Plan_", "Report_", "ゆき_", "12_" };
        Directory.CreateDirectory(folder);
        for (var i = 0; i < Many; i++)
        {
            File.WriteAllBytes(Path.Combine(folder, $"{heads[i % heads.Length]}{i:0000}.txt"), Array.Empty<byte>());
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(folder, "企画_0000.txt"), out var where), $"仮想化: 作った項目はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }
        var main = context.Main;
        var fileList = FileListOf(ViewOf(context, pane));
        var list = fileList.ListControl;
        var h = fileList.RowHeight;
        main.Service.Navigate(tab.Model, folder);
        Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder) && vm.Items.Count == Many, 30_000);
        vm.SetGroupBy(ListingColumns.Name);
        Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Count() == heads.Length && vm.Rows.Count == Many + heads.Length, 10_000);
        Ui.WaitFor(300);
        list.UpdateLayout();
        if (!Isolation.Check(vm.Mode == ViewMode.Details && vm.Items.Count == Many && vm.Rows.Count == Many + heads.Length && ReferenceEquals(list.ItemsSource, vm.Rows),
                $"(j) 詳細の表示で項目 {vm.Items.Count} 個 (期待 {Many})、行 {vm.Rows.Count} (見出し {vm.Rows.OfType<GroupHeaderRow>().Count()})、一覧は Rows に結ぶ"))
        {
            return;
        }
        var sv = ScrollerOf(list);

        List<(int Index, ListViewItem Row)> Made()
        {
            list.UpdateLayout();
            var made = new List<(int, ListViewItem)>();
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is ListViewItem c)
                {
                    made.Add((i, c));
                }
            }
            return made;
        }
        void Looks(string where, bool expectHeader)
        {
            var made = Made();
            var wrong = new List<string>();
            var headerRows = 0;
            foreach (var (i, row) in made)
            {
                var data = list.Items[i];
                var isHeader = data is GroupHeaderRow;
                headerRows += isHeader ? 1 : 0;
                var headerLook = row.Template?.FindName("HeaderTitle", row) is TextBlock t && data is GroupHeaderRow g && t.Text == g.Title && !row.Focusable && !row.IsHitTestVisible;
                var itemLook = row.Template?.FindName("Cells", row) is GridViewRowPresenter p && ReferenceEquals(p.Content, data) && row.Focusable && row.IsHitTestVisible;
                var ok = ReferenceEquals(row.DataContext, data) && Math.Abs(row.ActualHeight - h) < 0.01 && (isHeader ? headerLook && !itemLook : itemLook && !headerLook);
                if (!ok)
                {
                    wrong.Add($"{i}:{Names(new[] { data })}({(headerLook ? "見出しの見た目" : itemLook ? "項目の見た目" : "どちらでもない")}、高さ {row.ActualHeight:0.##})");                }
            }
            Isolation.Check(made.Count > 0 && made.Count < 200 && wrong.Count == 0 && (!expectHeader || headerRows > 0),
                $"(j) {where} (スクロール {sv.VerticalOffset:0}): 作られた器 {made.Count} (期待 200 未満)、うち見出し {headerRows}、見た目の食い違い {wrong.Count} ({string.Join(" ", wrong.Take(5))})");
        }

        Looks("先頭", expectHeader: true);
        list.ScrollIntoView(list.Items[^1]);
        Ui.Pump();
        Looks("末尾へ送ったあと", expectHeader: false);
        var middle = vm.Rows.Cast<object>().Select((r, i) => (r, i)).Where(x => x.r is GroupHeaderRow).Select(x => x.i).ElementAt(2);
        list.ScrollIntoView(list.Items[middle]);
        Ui.Pump();
        Looks($"途中の見出し (行 {middle}) へ送ったあと", expectHeader: true);
        list.ScrollIntoView(list.Items[0]);
        sv.ScrollToVerticalOffset(0);
        Ui.Pump();
        Looks("先頭へ戻したあと", expectHeader: true);
        var grouped = Made().Count;

        // ---- (k) グループ化なし: Rows は Items と同じインスタンス、器の数も同じ程度 ----
        vm.SetGroupBy(null);
        Ui.WaitUntil(() => ReferenceEquals(vm.Rows, vm.Items), 5_000);
        Ui.WaitFor(300);
        var none = Made();
        Isolation.Check(ReferenceEquals(vm.Rows, vm.Items) && ReferenceEquals(list.ItemsSource, vm.Items) && none.Count > 0 && none.Count < 200
                        && none.All(x => x.Row.DataContext is FileItemViewModel && x.Row.Template?.FindName("Cells", x.Row) is GridViewRowPresenter),
            $"(k) グループ化なし: Rows は Items と同じインスタンス ({ReferenceEquals(vm.Rows, vm.Items)})、一覧は Items に結ぶ、作られた器 {none.Count} (グループ化ありは {grouped}。期待 200 未満)、どれも項目の見た目");
    }

    /// <summary>
    /// 0.2.5 Task 8 (設計書 4.3、Review Focus 1・3): 見出しの折りたたみ。更新日時でグループ化した項目 12 個 (今日・昨日・先週・かなり前に 3 個ずつ) の詳細の表示で、
    /// 畳んだグループの項目が Rows から外れ (Items には残る)、選択・全選択・コピー・削除・ドラッグの対象に入らないこと、絞り込みの間は全部開くこと、
    /// すべて折りたたむ / すべて展開、グループ化を変えると空になること、作成した項目のグループが開くこと、フォルダーを移っても・複製しても・作業場を
    /// 書いて読み直しても残ること、読み直しの選択の付け直しが Rows に無い項目を足さないこと、メニューの並びと無効の条件を主張する。
    /// コピーは <see cref="FileListViewModel.ItemsVerbOverride"/>、削除は <see cref="ShellFileOps.DeleteOverrideForHarness"/>、ドラッグは
    /// <see cref="FileListView.DragDropOverride"/>、作成は <see cref="ShellFileOps.CreateOverrideForHarness"/> (作業フォルダーの中に作る) で受けるだけ。
    /// 名前の変更の欄へのフォーカスは <see cref="FileListView.FocusRenameBoxOverride"/>、行へのフォーカスは <see cref="FocusSeam"/> で控えるだけ。
    /// 終わりにグループ化は「なし」、場所は <paramref name="folder"/> の外 (呼び出し側の finally が戻す)。
    /// </summary>
    private static void CheckCollapse(SceneContext context, PaneViewModel pane, TabViewModel tab, FileListViewModel vm, string folder, string folder2)
    {
        var main = context.Main;
        var service = main.Service;
        var services = main.Services!;
        var fileList = FileListOf(ViewOf(context, pane));
        var list = fileList.ListControl;
        const string Today = "date.today";
        const string Yesterday = "date.yesterday";
        const string LastWeek = "date.lastWeek";

        // 日付は走らせた時刻から (製品と同じく、この PC の時間帯と週の始まり)
        var now = DateTime.Now;
        var todayTime = now.AddMinutes(-1);
        var yesterdayTime = now.Date.AddDays(-1).AddHours(12);
        var firstDay = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var weekStart = now.Date.AddDays(-((7 + (int)now.DayOfWeek - (int)firstDay) % 7));
        var lastWeekTime = weekStart.AddDays(-3).AddHours(12);
        var oldTime = now.AddDays(-400);
        Directory.CreateDirectory(folder);
        var times = new[] { todayTime, yesterdayTime, lastWeekTime, oldTime };
        for (var i = 0; i < 12; i++)
        {
            var p = Path.Combine(folder, $"企画_{i + 1:00}.txt");
            File.WriteAllBytes(p, new byte[8]);
            File.SetLastWriteTime(p, times[i / 3]);
        }
        Directory.CreateDirectory(folder2);
        foreach (var (name, time) in new[] { ("企画_21.txt", lastWeekTime), ("企画_22.txt", todayTime) })
        {
            var p = Path.Combine(folder2, name);
            File.WriteAllBytes(p, new byte[8]);
            File.SetLastWriteTime(p, time);
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(folder, "企画_01.txt"), out var where)
                             && ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(folder2, "企画_21.txt"), out _)
                             && services.FileOps is null,
                $"折りたたみ: 作った項目はハーネスの今回の作業フォルダーの中 ({where})、窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }

        static string Rows(System.Collections.IList rows) =>
            string.Join(" ", rows.Cast<object>().Select(r => r switch
            {
                GroupHeaderRow h => $"[{h.Title} {h.Count}{(h.Collapsed ? " 畳" : "")}]",
                FileItemViewModel i => i.Name,
                _ => "?",
            }));
        string Group(string title, int from, bool collapsed = false) =>
            $"[{title} 3{(collapsed ? " 畳" : "")}]" + (collapsed ? "" : string.Concat(Enumerable.Range(from, 3).Select(n => $" 企画_{n:00}.txt")));
        var full = string.Join(" ", Group("今日", 1), Group("昨日", 4), Group("先週", 7), Group("かなり前", 10));
        var lastWeekFolded = string.Join(" ", Group("今日", 1), Group("昨日", 4), Group("先週", 7, collapsed: true), Group("かなり前", 10));
        bool At(string path, int count) =>
            vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(path) && vm.Items.Count == count;
        FileItemViewModel Named(string name) => vm.Items.Single(i => i.Name == name);
        string Keys(TabModel m) => m.CollapsedGroups is null ? "null" : "[" + string.Join(",", m.CollapsedGroups) + "]";
        var rowItems = () => vm.Rows.OfType<FileItemViewModel>().ToList();

        var changes = 0;
        void OnChanged() => changes++;
        var scrolls = new List<string>();
        void OnScroll(object? sender, FileItemViewModel e) => scrolls.Add(e.Name);
        var focused = new List<(string Kind, UIElement Target)>();
        var boxes = new List<TextBox>();
        var dragged = new List<string[]>();
        var savedFallback = FocusSeam.Fallback;
        var savedCapture = fileList.MarqueeCaptureOverride;
        var savedBox = fileList.FocusRenameBoxOverride;
        var savedRequest = fileList.FocusRequestOverride;
        FocusSeam.Fallback = (kind, target) => focused.Add((kind, target));
        // 作成・名前の変更のあとに選んだ行へのフォーカスの頼み (「item」) も控えるだけ (共通の受け口に落とさない)
        fileList.FocusRequestOverride = (kind, target) => focused.Add((kind, target));
        fileList.MarqueeCaptureOverride = _ => true;
        fileList.FocusRenameBoxOverride = boxes.Add;
        // 控えるだけ。終わり方は「取りやめた」(「元に戻す」の印を入れない)
        fileList.DragDropOverride = names =>
        {
            dragged.Add(names);
            return default;
        };
        service.Changed += OnChanged;
        vm.ScrollIntoViewRequested += OnScroll;
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker);
        services.UseFileOpsForHarness(ops);
        TabViewModel? duplicate = null;
        try
        {
            service.Navigate(tab.Model, folder);
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => At(folder, 12) && Rows(vm.Rows) == full, 10_000);
            Ui.WaitFor(300);
            if (!Isolation.Check(At(folder, 12) && Rows(vm.Rows) == full && vm.Mode == ViewMode.Details && tab.Model.CollapsedGroups is null,
                    $"折りたたみの準備: 更新日時で「{Rows(vm.Rows)}」(期待「{full}」)、詳細の表示 ({vm.Mode})、畳んだ物なし ({Keys(tab.Model)})"))
            {
                return;
            }
            Isolation.Check(vm.CanCollapseGroups, $"折りたたみの準備: 更新日時でグループ化したフォルダーなので畳める ({vm.CanCollapseGroups})");
            var before = vm.Rows.Cast<object>().ToList();

            // ---- (1) 「先週」を畳む: 見出しは残り (数はそのまま、Collapsed)、項目の行は無い。Items と状態バーの数は 12 のまま ----
            changes = 0;
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            Ui.WaitFor(200);
            var header = vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(h => h.Key == LastWeek);
            Isolation.Check(Rows(vm.Rows) == lastWeekFolded && header is { Count: 3, Collapsed: true, CanCollapse: true } && vm.Items.Count == 12
                            && !vm.Rows.OfType<FileItemViewModel>().Any(i => i.Name is "企画_07.txt" or "企画_08.txt" or "企画_09.txt"),
                $"(1) 「先週」を畳む: Rows「{Rows(vm.Rows)}」(期待「{lastWeekFolded}」)、見出し {header}、Items {vm.Items.Count} (期待 12)");
            Isolation.Check(main.StatusBar.ItemsText == StatusBarViewModel.FormatCount(12) && Keys(tab.Model) == "[date.lastWeek]" && changes == 1,
                $"(1) 状態バー「{main.StatusBar.ItemsText}」(期待「{StatusBarViewModel.FormatCount(12)}」。畳んだ中も数える)、タブのキー {Keys(tab.Model)}、作業場の変更 {changes} 回 (期待 1)");
            Isolation.Check(vm.IsGroupCollapsed(LastWeek) && !vm.IsGroupCollapsed(Today) && vm.ItemsOfGroup(LastWeek).Count == 0
                            && vm.ItemsOfGroup(Today).Select(i => i.Name).SequenceEqual(new[] { "企画_01.txt", "企画_02.txt", "企画_03.txt" }),
                $"(1) IsGroupCollapsed 先週 {vm.IsGroupCollapsed(LastWeek)} / 今日 {vm.IsGroupCollapsed(Today)}、ItemsOfGroup 先週 {vm.ItemsOfGroup(LastWeek).Count} 個 / 今日「{string.Join(" ", vm.ItemsOfGroup(Today).Select(i => i.Name))}」");
            context.Shoot("fold-lastweek");

            // ---- (2) もう一度 → 元の並びに戻る (項目の行は同じインスタンス) ----
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == full, 5_000);
            Ui.WaitFor(200);
            var after = vm.Rows.Cast<object>().ToList();
            Isolation.Check(Rows(vm.Rows) == full && tab.Model.CollapsedGroups is null && after.Count == before.Count
                            && after.Zip(before).All(x => x.First is GroupHeaderRow ? x.First.Equals(x.Second) : ReferenceEquals(x.First, x.Second)),
                $"(2) もう一度で元の並び「{Rows(vm.Rows)}」、キー {Keys(tab.Model)}、項目の行は同じインスタンス");

            // ---- (3) 畳むグループの項目を選んでいたら、選択から外れる。ほかのグループの選択は残る ----
            Select(list, Named("企画_02.txt"), Named("企画_08.txt"));
            var selectedBefore = vm.SelectedCount;
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            Ui.WaitFor(300);
            Isolation.Check(selectedBefore == 2 && SelectionIs(list, vm, new[] { Named("企画_02.txt") }) && vm.SelectedCount == 1,
                $"(3) 「企画_02」「企画_08」を選んで「先週」を畳む: 選択「{Names(list.SelectedItems)}」(期待「企画_02.txt」)、ViewModel {vm.SelectedItems.Count}、選択の数 {selectedBefore} → {vm.SelectedCount}");

            // ---- (4) Review Focus 1: 畳んだまま全選択 → 選択の数 = Rows の中の項目の数。コピー・削除・ドラッグの対象に畳んだ中の項目が無い ----
            var hiddenPaths = new[] { "企画_07.txt", "企画_08.txt", "企画_09.txt" }.Select(n => Named(n).ParsingName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            list.SelectAll();
            Ui.Pump();
            var visible = rowItems();
            Isolation.Check(visible.Count == 9 && SelectionIs(list, vm, visible) && vm.SelectedCount == 9,
                $"(4) 全選択: 一覧 {list.SelectedItems.Count}・ViewModel {vm.SelectedItems.Count}・選択の数 {vm.SelectedCount} (期待 = Rows の項目 {visible.Count} = 9)");
            string[]? copied = null;
            vm.ItemsVerbOverride = (names, _) =>
            {
                copied = names;
                return Task.FromResult(true);
            };
            vm.ClipboardSequenceOverride = () => 7u;
            var copy = vm.CopyToClipboardAsync(cut: false);
            Ui.WaitUntil(() => copy.IsCompleted, 10_000);
            vm.ItemsVerbOverride = null;
            vm.ClipboardSequenceOverride = null;
            Isolation.Check(copy.IsCompletedSuccessfully && copied is { Length: 9 } && !copied.Any(hiddenPaths.Contains),
                $"(4) コピーの対象 {copied?.Length ?? 0} 個 (期待 9)、畳んだ中の項目 {copied?.Count(hiddenPaths.Contains) ?? -1} 個 (期待 0)");
            string[]? deleted = null;
            ops.DeleteOverrideForHarness = (paths, _) => deleted = paths.ToArray();
            HarnessDialogs.Instance.AnswerYesOnce = true;
            var delete = vm.DeleteAsync(permanent: true);
            Ui.WaitUntil(() => delete.IsCompleted, 10_000);
            HarnessDialogs.Instance.AnswerYesOnce = false;
            ops.DeleteOverrideForHarness = null;
            Isolation.Check(delete.IsCompletedSuccessfully && deleted is { Length: 9 } && !deleted.Any(hiddenPaths.Contains),
                $"(4) 削除の対象 {deleted?.Length ?? 0} 個 (期待 9。差し替えたシェルの削除に渡っただけで何も消さない)、畳んだ中の項目 {deleted?.Count(hiddenPaths.Contains) ?? -1} 個 (期待 0)");
            list.SelectAll();
            Ui.Pump();
            var pressRow = Row(list, Named("企画_01.txt"));
            var nameText = CellPart<TextBlock>(pressRow, "NameText");
            var press = nameText.TranslatePoint(new Point(4, nameText.ActualHeight / 2), list);
            var dx = SystemParameters.MinimumHorizontalDragDistance + 10;
            var dy = SystemParameters.MinimumVerticalDragDistance + 10;
            dragged.Clear();
            fileList.PressLeft(list.InputHitTest(press) as DependencyObject, press, 1, ModifierKeys.None);
            fileList.MoveLeft(new Point(press.X + dx, press.Y + dy), leftPressed: true);
            fileList.ReleaseLeft(new Point(press.X + dx, press.Y + dy));
            Ui.Pump();
            Isolation.Check(dragged.Count == 1 && dragged[0].Length == visible.Count && !dragged[0].Any(hiddenPaths.Contains),
                $"(4) ドラッグ ({dragged.Count} 回): 名前 {(dragged.Count == 0 ? 0 : dragged[0].Length)} 個 (期待 = Rows の項目 {visible.Count})、畳んだ中の項目 {(dragged.Count == 0 ? -1 : dragged[0].Count(hiddenPaths.Contains))} 個 (期待 0)");
            list.UnselectAll();
            Ui.Pump();

            // ---- (5) 絞り込みの間は全部開く (一致した物)。印なし・開閉は効かない。欄を空にすると畳んだ状態に戻る ----
            var filtered = string.Join(" ", Group("今日", 1), Group("昨日", 4), Group("先週", 7));
            vm.FilterText = "企画_0";
            Ui.WaitUntil(() => Rows(vm.Rows) == filtered, 5_000);
            Ui.WaitFor(200);
            var keysBefore = Keys(tab.Model);
            vm.ToggleGroup(Today);
            Ui.WaitFor(300);
            Isolation.Check(Rows(vm.Rows) == filtered && vm.Rows.OfType<GroupHeaderRow>().All(h => !h.CanCollapse && !h.Collapsed) && !vm.CanCollapseGroups
                            && Keys(tab.Model) == keysBefore && keysBefore == "[date.lastWeek]",
                $"(5) 絞り込み「企画_0」: Rows「{Rows(vm.Rows)}」(期待「{filtered}」)、見出しは印なし、畳める {vm.CanCollapseGroups} (期待 False)、ToggleGroup のあともキー {Keys(tab.Model)} (期待 {keysBefore})");
            vm.FilterText = "";
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            Isolation.Check(Rows(vm.Rows) == lastWeekFolded && vm.CanCollapseGroups, $"(5) 欄を空にすると畳んだ状態に戻る (「{Rows(vm.Rows)}」)");

            // ---- (6) すべて折りたたむ (2 回目は何も変えず保存も頼まない) / すべて展開。コマンドからも ----
            var allFolded = string.Join(" ", Group("今日", 1, true), Group("昨日", 4, true), Group("先週", 7, true), Group("かなり前", 10, true));
            changes = 0;
            vm.CollapseAllGroups();
            Ui.WaitUntil(() => Rows(vm.Rows) == allFolded, 5_000);
            Ui.WaitFor(200);
            var firstChanges = changes;
            var applies = vm.ApplyCount;
            var keysObject = tab.Model.CollapsedGroups;
            changes = 0;
            vm.CollapseAllGroups();
            var secondChanges = changes;
            Ui.WaitFor(300);
            Isolation.Check(Rows(vm.Rows) == allFolded && vm.Rows.Count == 4 && Keys(tab.Model) == "[date.lastWeek,date.today,date.yesterday,date.older]"
                            && firstChanges == 1 && secondChanges == 0 && ReferenceEquals(keysObject, tab.Model.CollapsedGroups) && vm.ApplyCount == applies,
                $"(6) すべて折りたたむ: Rows「{Rows(vm.Rows)}」(見出し 4 行だけ)、キー {Keys(tab.Model)} (今のキーのあとに行の順)、作業場の変更 1 回目 {firstChanges}・2 回目 {secondChanges} (期待 1・0)、2 回目はキーの一覧を替えず ({ReferenceEquals(keysObject, tab.Model.CollapsedGroups)})、組み立て直さない (反映 +{vm.ApplyCount - applies}。待つ間のほかの変更 {changes - secondChanges} 回)");
            vm.ExpandAllGroups();
            Ui.WaitUntil(() => Rows(vm.Rows) == full, 5_000);
            Isolation.Check(Rows(vm.Rows) == full && tab.Model.CollapsedGroups is null, $"(6) すべて展開: 「{Rows(vm.Rows)}」、キー {Keys(tab.Model)}");
            var keyRows = KeysItem.BuildRows(Keymap.Default).ToList();
            foreach (var (id, text, expected) in new[] { (CommandIds.ListGroupsCollapseAll, "グループをすべて折りたたむ", allFolded), (CommandIds.ListGroupsExpandAll, "グループをすべて展開", full) })
            {
                var row = keyRows.FirstOrDefault(r => r.CommandId == id);
                var ctx = main.CreateContext();
                var canRun = main.Commands.CanRun(id, ctx);
                if (canRun)
                {
                    main.Commands.Run(id, ctx);
                }
                Ui.WaitUntil(() => Rows(vm.Rows) == expected, 5_000);
                Isolation.Check(canRun && Rows(vm.Rows) == expected && CommandDescriptions.For(id) == text && row is { GestureText: "(なし)" } && CommandIds.NoDefaultKey.Contains(id),
                    $"(6) コマンド「{id}」: 実行できる {canRun}、Rows「{Rows(vm.Rows)}」、説明「{CommandDescriptions.For(id)}」(期待「{text}」)、キーの設定の行 {(row is null ? "なし" : row.GestureText)}");
            }

            // ---- (7) グループ化を変えると畳んだ物は無くなる。戻しても無い ----
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            vm.SetGroupBy(ListingColumns.Name);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Count() == 1, 5_000);
            Ui.WaitFor(200);
            var byNameOk = tab.Model.CollapsedGroups is null && vm.Rows.OfType<GroupHeaderRow>().All(h => !h.Collapsed) && vm.Rows.Count == 13;
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => Rows(vm.Rows) == full, 5_000);
            Isolation.Check(byNameOk && Rows(vm.Rows) == full && tab.Model.CollapsedGroups is null,
                $"(7) 名前に変える → 畳んだ物なし ({byNameOk})。更新日時に戻しても無い (「{Rows(vm.Rows)}」、キー {Keys(tab.Model)})");

            // ---- (8) 作った項目が畳んだグループ (今日) に入る → 「今日」が開き、その項目が選ばれる。タブのキーから「今日」が外れる ----
            vm.ToggleGroup(Today);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == Today && h.Collapsed), 5_000);
            Ui.WaitFor(200);
            var made = Path.Combine(folder, "新しいフォルダー");
            ops.CreateOverrideForHarness = (dir, name, _) =>
            {
                var p = Path.Combine(dir, name);
                Directory.CreateDirectory(p);
                return new ShellOpResult(ShellOpOutcome.Done, p);
            };
            scrolls.Clear();
            boxes.Clear();
            var create = vm.NewFolderAsync();
            Ui.WaitUntil(() => create.IsCompleted, 10_000);
            Ui.WaitUntil(() => vm.SelectedItems.Any(i => i.Name == "新しいフォルダー"), 10_000);
            Ui.WaitFor(300);
            ops.CreateOverrideForHarness = null;
            var newItem = vm.Items.FirstOrDefault(i => i.Name == "新しいフォルダー");
            Isolation.Check(newItem is not null && vm.Rows.Contains(newItem) && SelectionIs(list, vm, new[] { newItem })
                            && vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == Today && !h.Collapsed) && !(tab.Model.CollapsedGroups?.Contains(Today) ?? false),
                $"(8) 作った「新しいフォルダー」: Rows にある ({newItem is not null && vm.Rows.Contains(newItem)})、選択「{Names(list.SelectedItems)}」、「今日」は開いた、キー {Keys(tab.Model)}");
            Isolation.Check(newItem is { IsEditing: true } && scrolls.Contains("新しいフォルダー") && boxes.Count >= 1,
                $"(8) 名前の変更が始まり ({newItem?.IsEditing})、見える位置へ送る頼みが来た ({string.Join(" / ", scrolls)})、欄へのフォーカスの頼み {boxes.Count} 回 (控えるだけ)");
            if (newItem is not null)
            {
                vm.CancelRename(newItem);
            }
            Directory.Delete(made);
            vm.Refresh();
            Ui.WaitUntil(() => At(folder, 12) && Rows(vm.Rows) == full, 5_000);
            list.UnselectAll();
            Ui.Pump();
            // 見える位置へ送る頼み (ScrollIntoViewRequested) の前の確かめ: 畳んだ「先週」の項目の名前の変更を始める → 開いてから頼みが出る
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            scrolls.Clear();
            var renamed = Named("企画_08.txt");
            vm.BeginRename(renamed);
            var scrolledAtOnce = scrolls.Count;
            Ui.WaitUntil(() => scrolls.Count > 0, 5_000);
            Ui.WaitFor(200);
            Isolation.Check(scrolledAtOnce == 0 && scrolls.SequenceEqual(new[] { "企画_08.txt" }) && vm.Rows.Contains(renamed) && tab.Model.CollapsedGroups is null,
                $"(8) 畳んだ「先週」の「企画_08」の名前の変更を始める: その場の頼み {scrolledAtOnce} 回 (期待 0)、開いたあとの頼み「{string.Join(" / ", scrolls)}」、Rows にある ({vm.Rows.Contains(renamed)})、キー {Keys(tab.Model)}");
            vm.CancelRename(renamed);
            Ui.Pump();
            // 名前の変更のあと (名前の変更を始めない「その項目を選ぶ」の控え): 畳んだ「昨日」の「企画_06」の名前を変える (差し替えた名前の変更。作業フォルダーの中で File.Move)
            // → 「昨日」が開き、変えた項目が選ばれる (作成の道は名前の変更を始めるので、BeginRename の確かめでも開く。この道は控えの分かれ道だけが開く)
            vm.ToggleGroup(Yesterday);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == Yesterday && h.Collapsed), 5_000);
            Ui.WaitFor(200);
            var renameFrom = Path.Combine(folder, "企画_06.txt");
            var renameTo = Path.Combine(folder, "企画_06_改.txt");
            ops.RenameOverrideForHarness = (path, newName) =>
            {
                var dest = Path.Combine(Path.GetDirectoryName(path)!, newName);
                File.Move(path, dest);
                return dest;
            };
            var target = Named("企画_06.txt");
            target.EditName = "企画_06_改.txt";
            target.IsEditing = true;
            var commit = vm.CommitRenameAsync(target);
            Ui.WaitUntil(() => commit.IsCompleted, 10_000);
            Ui.WaitUntil(() => vm.SelectedItems.Any(i => i.Name == "企画_06_改.txt"), 10_000);
            Ui.WaitFor(300);
            ops.RenameOverrideForHarness = null;
            var renamedItem = vm.Items.FirstOrDefault(i => i.Name == "企画_06_改.txt");
            Isolation.Check(renamedItem is not null && vm.Rows.Contains(renamedItem) && SelectionIs(list, vm, new[] { renamedItem })
                            && vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == Yesterday && !h.Collapsed) && tab.Model.CollapsedGroups is null,
                $"(8) 畳んだ「昨日」の項目の名前を変えた: Rows にある ({renamedItem is not null && vm.Rows.Contains(renamedItem)})、選択「{Names(list.SelectedItems)}」、「昨日」は開いた、キー {Keys(tab.Model)}");
            File.Move(renameTo, renameFrom);
            vm.Refresh();
            Ui.WaitUntil(() => At(folder, 12) && Rows(vm.Rows) == full, 5_000);
            list.UnselectAll();
            Ui.Pump();

            // ---- (9) 同じタブで別のフォルダーへ移っても「先週」は畳まれている ----
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Rows(vm.Rows) == lastWeekFolded, 5_000);
            service.Navigate(tab.Model, folder2);
            const string other = "[今日 1] 企画_22.txt [先週 1 畳]";
            Ui.WaitUntil(() => At(folder2, 2) && Rows(vm.Rows) == other, 10_000);
            Isolation.Check(Rows(vm.Rows) == other && Keys(tab.Model) == "[date.lastWeek]", $"(9) 別のフォルダー: 「{Rows(vm.Rows)}」(期待「{other}」)、キー {Keys(tab.Model)}");
            service.Navigate(tab.Model, folder);
            Ui.WaitUntil(() => At(folder, 12) && Rows(vm.Rows) == lastWeekFolded, 10_000);

            // ---- (10) 複製も同じグループが畳まれている。作業場を書いて読み直しても残る ----
            var tabsBefore = pane.Tabs.ToList();
            pane.DuplicateTab(tab);
            Ui.WaitUntil(() => pane.Tabs.Count == tabsBefore.Count + 1, 5_000);
            duplicate = pane.Tabs.FirstOrDefault(t => !tabsBefore.Contains(t));
            Ui.WaitUntil(() => duplicate?.List is { IsActive: true } d && d.Status is ListingStatus.Live && d.Items.Count == 12 && Rows(d.Rows) == lastWeekFolded, 10_000);
            var dupRows = duplicate?.List is { } dl ? Rows(dl.Rows) : "なし";
            Isolation.Check(duplicate is not null && Keys(duplicate.Model) == "[date.lastWeek]" && dupRows == lastWeekFolded && !ReferenceEquals(duplicate.Model.CollapsedGroups, tab.Model.CollapsedGroups),
                $"(10) 複製: キー {(duplicate is null ? "なし" : Keys(duplicate.Model))}、Rows「{dupRows}」(期待「{lastWeekFolded}」)、一覧は写し");
            pane.CloseTab(duplicate);
            duplicate = null;
            Ui.WaitUntil(() => pane.Tabs.Count == tabsBefore.Count, 5_000);
            if (!ReferenceEquals(pane.ActiveTab, tab))
            {
                service.ActivateTab(tab.Model);
            }
            Ui.WaitUntil(() => At(folder, 12) && Rows(vm.Rows) == lastWeekFolded, 10_000);
            var json = WorkspaceJson.Serialize(service.Workspace);
            var check = WorkspaceCheck.Prepare(WorkspaceJson.Deserialize(json));
            var reloaded = check.Workspace?.Groups.SelectMany(g => g.Panes).SelectMany(p => p.Tabs).FirstOrDefault(t => t.Id == tab.Model.Id);
            Isolation.Check(reloaded is not null && Keys(reloaded) == "[date.lastWeek]" && reloaded.GroupBy == ListingColumns.Modified,
                $"(10) 作業場を書いて読み直す (JSON → 起動時の検査): キー {(reloaded is null ? "タブなし" : Keys(reloaded))}、グループ化 {reloaded?.GroupBy ?? "null"}");

            // ---- (12) Review Focus 3: 読み直しの選択の付け直し (Reselect) は、Rows に無い項目を足さない ----
            // 下の 1 つ目・2 つ目と J2 (1 つだけ選んだ項目が畳んだ中へ移る) は見張り: WPF の一覧は並びに無い項目を選択に足す頼みを黙って無視するので、
            // Reselect が Items から選び直しても結果は同じになる。Reselect の直しを固定するのは J1 (全部を選んだまま並びを差し替えると、全選択の近道を通る:
            // 選択を渡す回数が項目の数ではなく小さい定数)。
            // 畳んだ中の項目を ViewModel の選択に持ったまま (タブを行き来したときの控えと同じ形)、並びが替わる読み直し (ファイルを 1 つ足す)
            vm.SetSelection(new[] { Named("企画_02.txt"), Named("企画_08.txt") });
            var extra = Path.Combine(folder, "企画_13.txt");
            File.WriteAllBytes(extra, new byte[8]);
            File.SetLastWriteTime(extra, oldTime);
            vm.Refresh();
            Ui.WaitUntil(() => At(folder, 13), 5_000);
            Ui.WaitFor(300);
            Isolation.Check(At(folder, 13) && SelectionIs(list, vm, new[] { Named("企画_02.txt") }) && !list.SelectedItems.Contains(Named("企画_08.txt")),
                $"(12) 畳んだ「企画_08」を選択に持ったまま読み直す: 選択「{Names(list.SelectedItems)}」(期待「企画_02.txt」)、ViewModel {vm.SelectedItems.Count}");
            // 選んでいた項目が、読み直しで畳んだグループへ移る (更新日時を先週に変える)
            Select(list, Named("企画_02.txt"), Named("企画_05.txt"));
            File.SetLastWriteTime(Path.Combine(folder, "企画_05.txt"), lastWeekTime);
            vm.Refresh();
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(h => h.Key == Yesterday)?.Count == 2, 5_000);
            Ui.WaitFor(300);
            var movedHeader = vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(h => h.Key == LastWeek);
            Isolation.Check(movedHeader is { Count: 4, Collapsed: true } && SelectionIs(list, vm, new[] { Named("企画_02.txt") }) && vm.SelectedCount == 1,
                $"(12) 選んでいた「企画_05」が畳んだ「先週」へ移った (見出し {movedHeader}): 選択「{Names(list.SelectedItems)}」(期待「企画_02.txt」)、選択の数 {vm.SelectedCount}");

            // J1 (Reselect の直しを固定する): 「先週」を畳んだまま全選択 → 並びを差し替える (降順。ItemsApplied → Reselect)。
            // 選び直す項目の数 = Rows の項目の数なので全選択の近道 (SelectAll) を通り、選択を渡す回数は小さい定数。
            // Items から選び直す形では近道を通らず (Items の数と合わない)、1 つずつ足すので項目の数だけ渡す
            list.SelectAll();
            Ui.Pump();
            var visibleNow = rowItems();
            var pushesBefore = fileList.SelectionPushes;
            var appliesBefore = vm.ApplyCount;
            vm.SetSortDirection(true);
            // 降順でもグループの順は変わらず、グループの中の項目が逆になる (「今日」の先頭が企画_03)
            bool Descended() => vm.ItemsOfGroup(Today).FirstOrDefault()?.Name == "企画_03.txt";
            Ui.WaitUntil(() => vm.ApplyCount > appliesBefore && Descended(), 5_000);
            Ui.WaitFor(300);
            var pushed = fileList.SelectionPushes - pushesBefore;
            Isolation.Check(Descended() && visibleNow.Count == 9 && pushed is >= 1 and <= 2
                            && SelectionIs(list, vm, visibleNow) && vm.SelectedCount == rowItems().Count,
                $"(12) J1 「先週」を畳んだまま全部を選んで並びを差し替える (降順): 選択を渡した回数 +{pushed} (期待 1〜2。項目 1 つずつなら {visibleNow.Count} 以上)、選択の数 {vm.SelectedCount} (期待 = Rows の項目 {rowItems().Count})、一覧 {list.SelectedItems.Count}、選択は全選択のときの項目と同じ ({SelectionIs(list, vm, visibleNow)})、降順になった ({Descended()})");
            vm.SetSortDirection(false);
            Ui.WaitUntil(() => vm.ItemsOfGroup(Today).FirstOrDefault()?.Name == "企画_01.txt", 5_000);
            Ui.WaitFor(200);

            // J2: 1 つだけ選んだ項目が、読み直しで畳んだグループへ移る (選び直す物が 0 個) → ViewModel の選択は空、選択の数 0
            Select(list, Named("企画_04.txt"));
            File.SetLastWriteTime(Path.Combine(folder, "企画_04.txt"), lastWeekTime);
            vm.Refresh();
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(h => h.Key == Yesterday)?.Count == 1, 5_000);
            Ui.WaitFor(300);
            Isolation.Check(vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(h => h.Key == LastWeek) is { Count: 5, Collapsed: true }
                            && vm.SelectedItems.Count == 0 && vm.SelectedCount == 0 && list.SelectedItems.Count == 0
                            && main.StatusBar.SelectionText == StatusBarViewModel.FormatSelection(0, 0),
                $"(12) J2 1 つだけ選んでいた「企画_04」が畳んだ「先週」へ移った: ViewModel の選択 {vm.SelectedItems.Count}、選択の数 {vm.SelectedCount}、一覧 {list.SelectedItems.Count}、状態バー「{main.StatusBar.SelectionText}」(期待 0)");

            // J3: 名前の変更中の項目のグループを畳む → 編集は取りやめ、欄も残らない。ログの理由は「グループを畳んだため」
            var editing = Named("企画_02.txt");
            var reasonBefore = HiddenPanesChecks.LogLines("名前の変更を取りやめました (グループを畳んだため)");
            vm.BeginRename(editing);
            Ui.Pump();
            var wasEditing = editing.IsEditing;
            vm.ToggleGroup(Today);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == Today && h.Collapsed), 5_000);
            Ui.WaitUntil(() => HiddenPanesChecks.LogLines("名前の変更を取りやめました (グループを畳んだため)") > reasonBefore, 5_000);
            Ui.WaitFor(200);
            list.UpdateLayout();
            var boxesLeft = Descendants<TextBox>(list).Count(t => t.IsVisible && ReferenceEquals(t.DataContext, editing));
            var reasonLines = HiddenPanesChecks.LogLines("名前の変更を取りやめました (グループを畳んだため)") - reasonBefore;
            Isolation.Check(wasEditing && !editing.IsEditing && !vm.Rows.Contains(editing) && list.ItemContainerGenerator.ContainerFromItem(editing) is null && boxesLeft == 0 && reasonLines == 1,
                $"(12) J3 名前の変更中の「企画_02」のグループ「今日」を畳む: 始めは編集中 ({wasEditing})、畳んだあと編集 {editing.IsEditing} (期待 False)、行の器 {(list.ItemContainerGenerator.ContainerFromItem(editing) is null ? "なし" : "あり")}、編集の欄 {boxesLeft} 個、ログ「グループを畳んだため」+{reasonLines} 行 (期待 1)");
            vm.ToggleGroup(Today);
            Ui.WaitUntil(() => vm.Rows.Contains(editing), 5_000);
            list.UnselectAll();
            Ui.Pump();

            // ---- (13) メニューの「グループ化」の子: 5 つ・区切り・すべて折りたたむ・すべて展開。押すと効く ----
            var menu = FileListView.BackgroundPrepend(vm, canPaste: false);
            var children = menu.FirstOrDefault(i => i.Text == "グループ化")?.Children ?? Array.Empty<CustomMenuItem>();
            var texts = new[] { "(なし)", "名前", "更新日時", "種類", "サイズ", "", "すべて折りたたむ", "すべて展開" };
            Isolation.Check(children.Select(c => c.Text).SequenceEqual(texts) && children[5].IsSeparator && children[6].Enabled && children[7].Enabled,
                $"(13) 「グループ化」の子: {string.Join(" / ", children.Select(c => c.IsSeparator ? "―" : c.Text + (c.Enabled ? "" : " (無効)")))}");
            if (children.Count == 8)
            {
                children[6].Invoke();
                Ui.WaitUntil(() => vm.Rows.Count == 4, 5_000);
                var foldedByMenu = vm.Rows.Count == 4 && vm.Rows.OfType<GroupHeaderRow>().All(h => h.Collapsed);
                children[7].Invoke();
                Ui.WaitUntil(() => vm.Rows.Count == 4 + 13, 5_000);
                Isolation.Check(foldedByMenu && vm.Rows.Count == 17 && tab.Model.CollapsedGroups is null,
                    $"(13) 「すべて折りたたむ」で見出しだけ ({foldedByMenu})、「すべて展開」で全部 (行 {vm.Rows.Count}、キー {Keys(tab.Model)})");
            }

            // ---- (11) グループ化「なし」・「PC」では畳めない。メニューの 2 行は無効 ----
            vm.SetGroupBy(null);
            Ui.WaitUntil(() => ReferenceEquals(vm.Rows, vm.Items), 5_000);
            var noneChildren = FileListView.BackgroundPrepend(vm, canPaste: false).FirstOrDefault(i => i.Text == "グループ化")?.Children ?? Array.Empty<CustomMenuItem>();
            Isolation.Check(!vm.CanCollapseGroups && noneChildren.Count == 8 && !noneChildren[6].Enabled && !noneChildren[7].Enabled,
                $"(11) なし: 畳める {vm.CanCollapseGroups}、メニューの 2 行 {(noneChildren.Count == 8 ? $"{noneChildren[6].Enabled}/{noneChildren[7].Enabled}" : "なし")} (期待 False/False)");
            vm.SetGroupBy(ListingColumns.Modified);
            service.Navigate(tab.Model, WorkspaceService.PcPath);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(WorkspaceService.PcPath)
                               && vm.FolderParsingName is not null && vm.Items.Count > 0, 10_000);
            Ui.WaitFor(300);
            var pcChildren = FileListView.BackgroundPrepend(vm, canPaste: false).FirstOrDefault(i => i.Text == "グループ化")?.Children ?? Array.Empty<CustomMenuItem>();
            vm.ToggleGroup(Today);
            Isolation.Check(!vm.CanCollapseGroups && pcChildren.Count == 8 && !pcChildren[6].Enabled && !pcChildren[7].Enabled && tab.Model.CollapsedGroups is null,
                $"(11) PC: 畳める {vm.CanCollapseGroups}、メニューの 2 行 {(pcChildren.Count == 8 ? $"{pcChildren[6].Enabled}/{pcChildren[7].Enabled}" : "なし")} (期待 False/False)、ToggleGroup のあとのキー {Keys(tab.Model)}");
        }
        finally
        {
            service.Changed -= OnChanged;
            vm.ScrollIntoViewRequested -= OnScroll;
            foreach (var i in vm.Items.Where(i => i.IsEditing))
            {
                vm.CancelRename(i);
            }
            if (duplicate is not null && pane.Tabs.Contains(duplicate))
            {
                pane.CloseTab(duplicate);
            }
            if (!ReferenceEquals(pane.ActiveTab, tab))
            {
                service.ActivateTab(tab.Model);
            }
            vm.ItemsVerbOverride = null;
            vm.ClipboardSequenceOverride = null;
            HarnessDialogs.Instance.AnswerYesOnce = false;
            ops.DeleteOverrideForHarness = null;
            ops.CreateOverrideForHarness = null;
            ops.RenameOverrideForHarness = null;
            services.UseFileOpsForHarness(null);
            fileList.DragDropOverride = null;
            fileList.FocusRenameBoxOverride = savedBox;
            fileList.FocusRequestOverride = savedRequest;
            fileList.MarqueeCaptureOverride = savedCapture;
            FocusSeam.Fallback = savedFallback;
            vm.FilterText = "";
            vm.SetGroupBy(null);
            list.UnselectAll();
            Ui.Pump();
        }
    }

    /// <summary>
    /// 0.2.5 Task 9 (設計書 4.3「マウス」「見た目」、裁定 R7): 見出しの開閉の印と、エクスプローラーに合わせたクリック。押下と放しは製品の入口
    /// (<see cref="FileListView.PressLeft"/> / <see cref="FileListView.ReleaseLeft"/> / <see cref="FileListView.MoveLeft"/>) を直接呼ぶ (本物のマウスは使わない)。
    /// 項目 12 個 (今日・昨日・先週・かなり前に 3 個ずつ) のフォルダーを更新日時でグループ化して: (1) 印の見た目と位置・当たりの範囲 (表示形式ごと)、
    /// (2) 印の押下で開閉、(3) 見出しのクリックでグループの選択・Ctrl で足す・畳んだ見出しは選択を外すだけ (ここまで詳細・アイコン・小さいアイコン・タイル)、
    /// (4)〜(9) 詳細の表示で、ダブルクリック・印の連続の押下・押して動かすと矩形選択・別の所で離す (R7)・右クリックとドロップ (見張り)・名前の変更の取りやめ・
    /// フォーカスを一覧へ戻す頼み、見本の画像 (詳細とアイコン)、(10)(11) 項目 2000 個・グループ 8 つの一覧で、畳む・開く・端まで送ったあとの行の見た目と印の向き
    /// (詳細・アイコン・タイル)、(12) 印の色と背景の色が違う (ハイコントラストを含む)。
    /// フォーカスの頼みは <see cref="FocusSeam"/>、矩形選択のキャプチャは <see cref="FileListView.MarqueeCaptureOverride"/>、名前の変更の欄へのフォーカスは
    /// <see cref="FileListView.FocusRenameBoxOverride"/> で控えるだけ。終わりにグループ化は「なし」・詳細の表示 (場所は呼び出し側の finally が戻す)。
    /// </summary>
    private static void CheckHeaderClicks(SceneContext context, PaneViewModel pane, TabViewModel tab, FileListViewModel vm, string folder, string many)
    {
        var main = context.Main;
        var service = main.Service;
        var view = ViewOf(context, pane);
        var fileList = FileListOf(view);
        var list = fileList.ListControl;
        const string Today = "date.today";
        const string Yesterday = "date.yesterday";
        const string LastWeek = "date.lastWeek";
        const string Older = "date.older";

        var now = DateTime.Now;
        var firstDay = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var weekStart = now.Date.AddDays(-((7 + (int)now.DayOfWeek - (int)firstDay) % 7));
        var times = new[] { now.AddMinutes(-1), now.Date.AddDays(-1).AddHours(12), weekStart.AddDays(-3).AddHours(12), now.AddDays(-400) };
        Directory.CreateDirectory(folder);
        for (var i = 0; i < 12; i++)
        {
            var p = Path.Combine(folder, $"企画_{i + 1:00}.txt");
            File.WriteAllBytes(p, new byte[8]);
            File.SetLastWriteTime(p, times[i / 3]);
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(folder, "企画_01.txt"), out var where),
                $"見出しのクリック: 作った項目はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }

        static string RowsText(System.Collections.IList rows) =>
            string.Join(" ", rows.Cast<object>().Select(r => r switch
            {
                GroupHeaderRow h => $"[{h.Title} {h.Count}{(h.Collapsed ? " 畳" : "")}]",
                FileItemViewModel i => i.Name,
                _ => "?",
            }));
        var full = string.Join(" ", new[] { ("今日", 1), ("昨日", 4), ("先週", 7), ("かなり前", 10) }
            .Select(g => $"[{g.Item1} 3]" + string.Concat(Enumerable.Range(g.Item2, 3).Select(n => $" 企画_{n:00}.txt"))));
        FileItemViewModel Named(string name) => vm.Items.Single(i => i.Name == name);
        bool Folded(string key) => vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == key && h.Collapsed);
        bool Opened(string key) => vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == key && !h.Collapsed);
        bool Wrap() => vm.Mode is not (ViewMode.Details or ViewMode.List);
        ListViewItem? HeaderRow(string key)
        {
            list.UpdateLayout();
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (list.Items[i] is GroupHeaderRow h && h.Key == key)
                {
                    return list.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem;
                }
            }
            return null;
        }
        // 見出しの行の中の点 (行の左端から x)。高さは、詳細では行の中ほど、折り返しの表示では中身の置かれる下の 28 の中ほど
        Point HeaderPoint(string key, double x)
        {
            // 見出しを表示域の中へ (タイルの表示では 1 段に 1 つで、「昨日」の見出しが一覧の高さの外に出る。表示域の外の点は見出しとして扱わない)
            if (vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(g => g.Key == key) is { } data)
            {
                list.ScrollIntoView(data);
                Ui.Pump();
            }
            var head = HeaderRow(key)!;
            var y = Wrap() ? 8 + (FileListView.WrapGroupHeaderHeight - 8) / 2 : head.ActualHeight / 2;
            return head.TranslatePoint(new Point(x, y), list);
        }
        Point ChevronPoint(string key) => HeaderPoint(key, Wrap() ? 16 : 8);
        Point BodyPoint(string key) => HeaderPoint(key, 200);
        DependencyObject? HitAt(Point p) => list.InputHitTest(p) as DependencyObject;
        void Press(Point p, int count, ModifierKeys mods = ModifierKeys.None)
        {
            fileList.PressLeft(HitAt(p), p, count, mods);
            Ui.Pump();
        }
        void Release(Point p)
        {
            fileList.ReleaseLeft(p);
            Ui.Pump();
        }
        void Click(Point p, ModifierKeys mods = ModifierKeys.None)
        {
            Press(p, 1, mods);
            Release(p);
        }

        var focused = new List<(string Kind, UIElement Target)>();
        // (8) W6: フォーカスの頼みが来た瞬間に名前の変更が続いていたか (控えるだけ。主張は外で)
        Func<bool>? editingProbe = null;
        var editingAtFocus = new List<(string Kind, bool Editing)>();
        void Record(string kind, UIElement target)
        {
            focused.Add((kind, target));
            if (editingProbe is { } probe)
            {
                editingAtFocus.Add((kind, probe()));
            }
        }
        var boxes = new List<TextBox>();
        var savedFallback = FocusSeam.Fallback;
        var savedCapture = fileList.MarqueeCaptureOverride;
        var savedBox = fileList.FocusRenameBoxOverride;
        var savedRequest = fileList.FocusRequestOverride;
        var savedLaunch = vm.LaunchOverride;
        FocusSeam.Fallback = Record;
        fileList.FocusRequestOverride = Record;
        fileList.MarqueeCaptureOverride = _ => true;
        fileList.FocusRenameBoxOverride = boxes.Add;
        var layoutBefore = main.ActiveGroup!.Model.Layout.Kind;
        try
        {
            service.Navigate(tab.Model, folder);
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder)
                               && vm.Items.Count == 12 && RowsText(vm.Rows) == full, 10_000);
            Ui.WaitFor(300);
            if (!Isolation.Check(RowsText(vm.Rows) == full && vm.CanCollapseGroups && tab.Model.CollapsedGroups is null,
                    $"見出しのクリックの準備: 「{RowsText(vm.Rows)}」(期待「{full}」)、畳める ({vm.CanCollapseGroups})、畳んだ物なし"))
            {
                return;
            }

            foreach (var (mode, part) in new[] { (ViewMode.Details, "詳細"), (ViewMode.List, "一覧"), (ViewMode.Icons, "アイコン"), (ViewMode.SmallIcons, "小さいアイコン"), (ViewMode.Tiles, "タイル") })
            {
                vm.SetMode(mode);
                Ui.WaitUntil(() => vm.Mode == mode, 5_000);
                Ui.WaitFor(300);
                list.UnselectAll();
                ScrollerOf(list).ScrollToVerticalOffset(0);
                Ui.Pump();
                list.UpdateLayout();
                var wrap = Wrap();

                // ---- (1) 印の見た目と位置。当たりの範囲は、この表示の印の右 4 px まで ----
                var head = HeaderRow(Today);
                var chev = head?.Template?.FindName("HeaderChevron", head) as TextBlock;
                var title = head?.Template?.FindName("HeaderTitle", head) as TextBlock;
                if (!Isolation.Check(head is not null && chev is not null && title is not null, $"{part} (1) 見出し「今日」の器に印 (HeaderChevron) と題がある"))
                {
                    return;
                }
                // 字は回転しているので、回転の前の配置 (印の器の中の位置) で測る
                var box = (FrameworkElement)head!.Template.FindName("HeaderChevronBox", head);
                var chevLeft = box.TranslatePoint(new Point(0, 0), head).X + VisualTreeHelper.GetOffset(chev!).X;
                var chevCenter = chevLeft + chev!.ActualWidth / 2;
                var chevRight = chevLeft + chev.ActualWidth;
                var titleLeft = title!.TranslatePoint(new Point(0, 0), head).X;
                double Angle(TextBlock t) => t.RenderTransform is RotateTransform r ? r.Angle : double.NaN;
                var expectedCenter = wrap ? 8 + FileListView.HeaderChevronBox / 2 : FileListView.HeaderChevronBox / 2;
                // 詳細: 題の左端は 0.2.4 と同じ 16 (CellInset 10 + セルの余白 6。(a) の項目の行の最初の列の中身と同じ位置)。折り返し: 余白 8 + 印の器 16
                var expectedTitle = wrap ? 8 + FileListView.HeaderChevronBox : FileListView.CellInset + 6;
                Isolation.Check(chev.Text == char.ConvertFromUtf32(0xE76C) && Math.Abs(chev.FontSize - 10) < 0.01 && Is(chev.Foreground, "Tnd.Text3") && chev.IsVisible
                                && Math.Abs(Angle(chev) - 90) < 0.01 && Math.Abs(chevCenter - expectedCenter) < 0.5 && Math.Abs(titleLeft - expectedTitle) < 0.01
                                && chevRight < titleLeft,
                    $"{part} (1) 開いた「今日」の印: 字 U+{(chev.Text.Length > 0 ? char.ConvertToUtf32(chev.Text, 0) : 0):X4}、大きさ {chev.FontSize}、色 {Describe(chev.Foreground)} (Tnd.Text3)、向き {Angle(chev)} 度 (期待 90)、中心の x {chevCenter:0.##} (期待 {expectedCenter})、右端 {chevRight:0.##}、題の左端 {titleLeft:0.##} (期待 {expectedTitle})");
                vm.ToggleGroup(LastWeek);
                Ui.WaitUntil(() => Folded(LastWeek), 5_000);
                Ui.WaitFor(200);
                var folded = HeaderRow(LastWeek);
                var foldedChev = folded?.Template?.FindName("HeaderChevron", folded) as TextBlock;
                var foldedCount = folded?.Template?.FindName("HeaderCount", folded) as TextBlock;
                Isolation.Check(foldedChev is not null && Math.Abs(Angle(foldedChev) - 0) < 0.01 && foldedChev.IsVisible && foldedCount is { Text: "3" },
                    $"{part} (1) 畳んだ「先週」の印: 向き {(foldedChev is null ? double.NaN : Angle(foldedChev))} 度 (期待 0)、見える ({foldedChev?.IsVisible})、数「{foldedCount?.Text}」(期待「3」)");
                vm.ToggleGroup(LastWeek);
                Ui.WaitUntil(() => Opened(LastWeek), 5_000);
                Ui.WaitFor(200);
                var hits = new[] { 0.5, chevRight + GroupHeaderHitSlop - 0.5, chevRight + GroupHeaderHitSlop + 1, 200 }
                    .Select(x => (x, hit: fileList.HeaderAt(HeaderPoint(Today, x)))).ToList();
                var expectedRight = wrap ? 8 + 3 + 10 : 3 + 10;
                Isolation.Check(Math.Abs(chevRight - expectedRight) < 0.5
                                && hits[0].hit is { Part: GroupHeaderPart.Chevron } h0 && h0.Row.Key == Today
                                && hits[1].hit is { Part: GroupHeaderPart.Chevron } && hits[2].hit is { Part: GroupHeaderPart.Body } && hits[3].hit is { Part: GroupHeaderPart.Body },
                    $"{part} (1) 当たり: 印の右端 {chevRight:0.##} (期待 {expectedRight})、{string.Join(" / ", hits.Select(t => $"x {t.x:0.#} → {t.hit?.Part.ToString() ?? "null"}"))} (期待 印・印・本体・本体)");
                var itemPoint = Row(list, Named("企画_01.txt")).TranslatePoint(new Point(10, 10), list);
                Isolation.Check(fileList.HeaderAt(itemPoint) is null, $"{part} (1) 項目の行の上の点は見出しではない ({fileList.HeaderAt(itemPoint)?.Part.ToString() ?? "null"})");
                vm.FilterText = "企画_0";
                Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Count() == 3 && vm.Rows.OfType<GroupHeaderRow>().All(x => !x.CanCollapse), 5_000);
                Ui.WaitFor(200);
                var fhead = HeaderRow(Today);
                var fchev = fhead?.Template?.FindName("HeaderChevron", fhead) as TextBlock;
                var ftitle = fhead?.Template?.FindName("HeaderTitle", fhead) as TextBlock;
                var ftitleLeft = ftitle is null ? double.NaN : ftitle.TranslatePoint(new Point(0, 0), fhead).X;
                var fhit = fhead is null ? null : fileList.HeaderAt(HeaderPoint(Today, 0.5));
                Isolation.Check(fchev is { Visibility: Visibility.Hidden } && Math.Abs(ftitleLeft - expectedTitle) < 0.01 && fhit is { Part: GroupHeaderPart.Body },
                    $"{part} (1) 絞り込み中: 印 {fchev?.Visibility} (期待 Hidden)、題の左端 {ftitleLeft:0.##} (期待 {expectedTitle}、印があるときと同じ)、行の左端の点 → {fhit?.Part.ToString() ?? "null"} (期待 Body)");
                vm.FilterText = "";
                Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
                Ui.WaitFor(200);

                // ---- (12) 印の色と背景の色が違う (ハイコントラストでも見える) ----
                var card = (Border)Card(view);
                Isolation.Check(chev.Foreground is SolidColorBrush fg && card.Background is SolidColorBrush bg && Rgb(fg.Color) != Rgb(bg.Color),
                    $"{part} (12) 印の色 {Describe(chev.Foreground)} と、カードの背景 {Describe(card.Background)} が違う");

                // ---- (2) 印の押下で畳む・開く。選択は畳んだ中の分のほかは変わらない。矩形選択は構えない ----
                Select(list, Named("企画_02.txt"), Named("企画_05.txt"));
                var c = ChevronPoint(Yesterday);
                Press(c, 1);
                Ui.WaitUntil(() => Folded(Yesterday), 5_000);
                Ui.WaitFor(200);
                var moved = fileList.MoveLeft(new Point(c.X + 40, c.Y + 40), leftPressed: true);
                var marquee = fileList.IsMarqueeActive;
                Release(c);
                Isolation.Check(Folded(Yesterday) && SelectionIs(list, vm, new[] { Named("企画_02.txt") }) && !moved && !marquee && !fileList.IsMarqueeActive,
                    $"{part} (2) 「昨日」の印を押す: 畳んだ ({Folded(Yesterday)})、選択「{Names(list.SelectedItems)}」(期待「企画_02.txt」。畳んだ「企画_05」だけ外れる)、押したまま動かしても矩形選択にならない (始めた {moved}、途中 {marquee})");
                c = ChevronPoint(Yesterday);
                Press(c, 1);
                Ui.WaitUntil(() => Opened(Yesterday), 5_000);
                Ui.WaitFor(200);
                Release(c);
                Isolation.Check(Opened(Yesterday) && RowsText(vm.Rows) == full && SelectionIs(list, vm, new[] { Named("企画_02.txt") }),
                    $"{part} (2) もう一度押す: 開いた (「{RowsText(vm.Rows)}」)、選択「{Names(list.SelectedItems)}」(期待「企画_02.txt」)");

                // ---- (3) 印でない所のクリック: グループを選ぶ (ほかは外す)。Ctrl で足す。畳んだ見出しは選択を外すだけ ----
                Click(BodyPoint(Today));
                var today = vm.ItemsOfGroup(Today).ToArray();
                Isolation.Check(today.Length == 3 && SelectionIs(list, vm, today),
                    $"{part} (3) 「今日」の見出しをクリック: 選択「{Names(list.SelectedItems)}」(期待「{Names(today)}」。「企画_02」だけの選択から)");
                Click(BodyPoint(Yesterday), ModifierKeys.Control);
                var both = today.Concat(vm.ItemsOfGroup(Yesterday)).ToArray();
                Isolation.Check(both.Length == 6 && SelectionIs(list, vm, both),
                    $"{part} (3) Ctrl を押しながら「昨日」の見出しをクリック: 選択「{Names(list.SelectedItems)}」(期待「{Names(both)}」。今の選択に足す)");
                vm.ToggleGroup(LastWeek);
                Ui.WaitUntil(() => Folded(LastWeek), 5_000);
                Ui.WaitFor(200);
                Click(BodyPoint(LastWeek));
                Isolation.Check(Folded(LastWeek) && list.SelectedItems.Count == 0 && vm.SelectedItems.Count == 0,
                    $"{part} (3) 畳んだ「先週」の見出しをクリック: 選択を外すだけ (一覧 {list.SelectedItems.Count}、ViewModel {vm.SelectedItems.Count})、畳んだまま ({Folded(LastWeek)})");
                vm.ToggleGroup(LastWeek);
                Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
                list.UnselectAll();
                Ui.Pump();
                if (mode == ViewMode.Details)
                {
                    CheckDetailsClicks();
                }
            }

            vm.SetMode(ViewMode.Details);
            Ui.WaitUntil(() => vm.Mode == ViewMode.Details, 5_000);

            CheckManyRows();

            CheckChevronShift();

            ShootSamples();
        }
        finally
        {
            if (main.ActiveGroup is { } g && g.Model.Layout.Kind != layoutBefore)
            {
                g.ChangeLayout(layoutBefore);
                Ui.WaitFor(300);
            }
            foreach (var i in vm.Items.Where(i => i.IsEditing))
            {
                vm.CancelRename(i);
            }
            fileList.EndMarquee(commit: false);
            fileList.FocusRenameBoxOverride = savedBox;
            fileList.FocusRequestOverride = savedRequest;
            fileList.MarqueeCaptureOverride = savedCapture;
            FocusSeam.Fallback = savedFallback;
            vm.LaunchOverride = savedLaunch;
            editingProbe = null;
            vm.FilterText = "";
            if (vm.Mode != ViewMode.Details)
            {
                vm.SetMode(ViewMode.Details);
            }
            vm.SetGroupBy(null);
            list.UnselectAll();
            Ui.Pump();
        }

        // (4)〜(9): 詳細の表示だけ
        void CheckDetailsClicks()
        {
            // ---- (4) 見出しのダブルクリック: 1 回目のクリックでグループを選び、2 回目の押下で畳む (選択は外れる)。もう一度で開き、選択は空のまま ----
            var b = BodyPoint(Today);
            Press(b, 1);
            Release(b);
            var firstClick = SelectionIs(list, vm, vm.ItemsOfGroup(Today).ToArray()) && list.SelectedItems.Count == 3;
            Press(b, 2);
            Ui.WaitUntil(() => Folded(Today), 5_000);
            Ui.WaitFor(200);
            Release(b);
            var afterFold = (Folded(Today), list.SelectedItems.Count, vm.SelectedItems.Count);
            Isolation.Check(firstClick && afterFold == (true, 0, 0),
                $"(4) 「今日」の見出しのダブルクリック: 1 回目で「今日」を選ぶ ({firstClick})、2 回目の押下で畳み選択は空 (畳んだ {afterFold.Item1}、一覧 {afterFold.Item2}、ViewModel {afterFold.Item3})");
            b = BodyPoint(Today);
            Press(b, 1);
            Release(b);
            var stillEmpty = list.SelectedItems.Count == 0 && Folded(Today);
            Press(b, 2);
            Ui.WaitUntil(() => Opened(Today), 5_000);
            Ui.WaitFor(200);
            Release(b);
            Isolation.Check(stillEmpty && Opened(Today) && list.SelectedItems.Count == 0 && vm.SelectedItems.Count == 0,
                $"(4) もう一度ダブルクリック: 1 回目は畳んだ見出しなので選択は空のまま ({stillEmpty})、2 回目で開き ({Opened(Today)})、開いた直後の放しで全選択にならない (一覧 {list.SelectedItems.Count}、ViewModel {vm.SelectedItems.Count})");

            // ---- (5) 印の上のダブルクリック (1 回目・2 回目と続けて押す) = 2 回の開閉で元の状態 ----
            var c = ChevronPoint(Yesterday);
            Press(c, 1);
            Ui.WaitUntil(() => Folded(Yesterday), 5_000);
            Ui.WaitFor(200);
            Release(c);
            var foldedFirst = Folded(Yesterday);
            Press(c, 2);
            Ui.WaitUntil(() => Opened(Yesterday), 5_000);
            Ui.WaitFor(200);
            Release(c);
            Isolation.Check(foldedFirst && RowsText(vm.Rows) == full && list.SelectedItems.Count == 0,
                $"(5) 「昨日」の印のダブルクリック: 1 回目で畳み ({foldedFirst})、2 回目で開く (「{RowsText(vm.Rows)}」)、選択 {list.SelectedItems.Count}");

            // ---- (6) 見出しで押して 8 px 以上動かす → 矩形選択。離しても全選択にならず、開閉もしない ----
            Select(list, Named("企画_05.txt"));
            b = BodyPoint(Today);
            Press(b, 1);
            var dx = Math.Max(8, SystemParameters.MinimumHorizontalDragDistance) + 12;
            var started = fileList.MoveLeft(new Point(b.X + dx, b.Y), leftPressed: true);
            var active = fileList.IsMarqueeActive;
            Release(new Point(b.X + dx, b.Y));
            fileList.EndMarquee(commit: true);
            Ui.Pump();
            Isolation.Check(started && active && RowsText(vm.Rows) == full && list.SelectedItems.Count == 0 && vm.SelectedItems.Count == 0,
                $"(6) 「今日」の見出しで押して {dx:0} px 動かす: 矩形選択が始まった ({started}、途中 {active})、離したあと選択「{Names(list.SelectedItems)}」(期待 空: 矩形は見出しの行だけに触れた)、開閉なし (「{RowsText(vm.Rows)}」)");

            // ---- (6b) 裁定 R7: 見出しで押して、矩形選択なしに別の所で離す → 0.2.4 の「何もない所のクリック」と同じ (修飾キーなしなら選択を外す) ----
            // 離す点は見出し「今日」と同じ画面の中の項目の行 (遠い行を Row で作ると一覧が送られ、見出しの器が無くなる)
            Select(list, Named("企画_05.txt"));
            var elsewhere = Row(list, Named("企画_03.txt")).TranslatePoint(new Point(40, 10), list);
            Press(BodyPoint(Today), 1);
            Release(elsewhere);
            var clearedPlain = list.SelectedItems.Count == 0 && vm.SelectedItems.Count == 0;
            Select(list, Named("企画_05.txt"));
            Press(BodyPoint(Today), 1, ModifierKeys.Control);
            Release(elsewhere);
            Isolation.Check(clearedPlain && SelectionIs(list, vm, new[] { Named("企画_05.txt") }) && RowsText(vm.Rows) == full,
                $"(6b) R7 見出しで押して「企画_03」の行で離す: 修飾キーなしは選択を外す ({clearedPlain})、Ctrl つきは残す (選択「{Names(list.SelectedItems)}」)、開閉なし");
            list.UnselectAll();
            Ui.Pump();

            // ---- (7) 見張り: 見出しの上の点で、右クリックの項目は null、ドロップは今のフォルダー (0.2.4 の主張のまま) ----
            var p = BodyPoint(Yesterday);
            var hit = HitAt(p);
            Isolation.Check(hit is not null && fileList.RightClickItemAt(hit, p) is null && fileList.DropFolderAt(hit) == vm.FolderParsingName,
                $"(7) 見出し「昨日」の上: 右クリックの項目 {fileList.RightClickItemAt(hit, p)?.Name ?? "null"} (期待 null)、ドロップ先は今のフォルダー ({(hit is null ? "当たりなし" : fileList.DropFolderAt(hit) == vm.FolderParsingName)})");
            var pc = ChevronPoint(Yesterday);
            var hitC = HitAt(pc);
            Isolation.Check(hitC is not null && fileList.RightClickItemAt(hitC, pc) is null && fileList.DropFolderAt(hitC) == vm.FolderParsingName,
                $"(7) 「昨日」の印の上も同じ (右クリックの項目 {(hitC is null ? "当たりなし" : fileList.RightClickItemAt(hitC, pc)?.Name ?? "null")})");

            // ---- (8) 名前の変更中の項目のグループを印で畳む → 編集は取りやめ、欄は残らない。ログの理由は 1 行だけ ----
            // 最終の直し W6: 取りやめは、一覧へのフォーカスの頼みより先 (本物のマウスでは、頼みで欄がフォーカスを失うと確定するため)。打ち替えた名前は確定しない
            // (名前の変更の口は呼ばれない)。本物のフォーカスを失って確定する道はハーネスでは作れない (手動確認 #110)
            const string reason = "名前の変更を取りやめました (グループを畳んだため)";
            var editing = Named("企画_02.txt");
            var reasonBefore = HiddenPanesChecks.LogLines(reason);
            var renameCalls = new List<string>();
            var wasEditing = false;
            var boxesLeft = -1;
            var lines = -1;
            using (var renameWorker = new ShellStaWorker())
            {
                var renameOps = new ShellFileOps(IntPtr.Zero, context.Log, renameWorker)
                {
                    // 名前の変更の口: 控えるだけ (何も変えない)
                    RenameOverrideForHarness = (path, newName) =>
                    {
                        renameCalls.Add(newName);
                        return null;
                    },
                };
                main.Services!.UseFileOpsForHarness(renameOps);
                try
                {
                    vm.BeginRename(editing);
                    Ui.Pump();
                    wasEditing = editing.IsEditing;
                    editing.EditName = "企画_02_改.txt";
                    editingAtFocus.Clear();
                    editingProbe = () => editing.IsEditing;
                    c = ChevronPoint(Today);
                    Press(c, 1);
                    editingProbe = null;
                    Ui.WaitUntil(() => Folded(Today), 5_000);
                    Ui.WaitUntil(() => HiddenPanesChecks.LogLines(reason) > reasonBefore, 5_000);
                    Ui.WaitFor(300);
                    Release(c);
                    list.UpdateLayout();
                    boxesLeft = Descendants<TextBox>(list).Count(t => t.IsVisible && ReferenceEquals(t.DataContext, editing));
                    lines = HiddenPanesChecks.LogLines(reason) - reasonBefore;
                }
                finally
                {
                    editingProbe = null;
                    main.Services!.UseFileOpsForHarness(null);
                }
            }
            var atPress = editingAtFocus.Where(f => f.Kind == "list-press").ToList();
            Isolation.Check(wasEditing && !editing.IsEditing && Folded(Today) && boxesLeft == 0 && lines == 1,
                $"(8) 名前の変更中の「企画_02」のグループ「今日」を印で畳む: 始めは編集中 ({wasEditing})、畳んだあと編集 {editing.IsEditing} (期待 False)、編集の欄 {boxesLeft} 個、ログ「グループを畳んだため」+{lines} 行 (期待 1)");
            Isolation.Check(atPress.Count == 1 && !atPress[0].Editing && renameCalls.Count == 0,
                $"(8) W6: 一覧へのフォーカスの頼み {atPress.Count} 回 (期待 1)、その瞬間の編集 {(atPress.Count > 0 ? atPress[0].Editing.ToString() : "-")} (期待 False: 先に取りやめる)、" +
                $"名前の変更の口 {renameCalls.Count} 回 (期待 0: 打ち替えた名前は確定しない)");
            vm.ToggleGroup(Today);
            Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            Ui.WaitFor(200);

            // ---- (9) 畳むグループの行にキーボードのフォーカスがあった → フォーカスの頼みは一覧そのものへ 1 回。本物のフォーカスは動かない ----
            RaiseRowFocused(list, Row(list, Named("企画_05.txt")));
            var window = Window.GetWindow(list);
            var keyboard = Keyboard.FocusedElement;
            var logical = window is null ? null : FocusManager.GetFocusedElement(window);
            focused.Clear();
            c = ChevronPoint(Yesterday);
            Press(c, 1);
            Ui.WaitUntil(() => Folded(Yesterday), 5_000);
            Ui.WaitFor(200);
            Release(c);
            var requests = focused.ToList();
            Isolation.Check(Folded(Yesterday) && requests.Count == 1 && requests[0].Kind == "list-press" && ReferenceEquals(requests[0].Target, list)
                            && ReferenceEquals(Keyboard.FocusedElement, keyboard) && window is not null && ReferenceEquals(FocusManager.GetFocusedElement(window), logical),
                $"(9) 「企画_05」の行にフォーカスがある「昨日」を印で畳む: フォーカスの頼み {requests.Count} 回 ({string.Join(" / ", requests.Select(r => r.Kind + " " + r.Target.GetType().Name))}、期待 list-press ListView 1 回)、本物のキーボード フォーカス・窓の論理フォーカスは変わらない");
            vm.ToggleGroup(Yesterday);
            Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            list.UnselectAll();
            Ui.Pump();

            // ---- (9b) 修正 1 (K1): 「すべて折りたたむ」(メニューとコマンドの道。印を通らない) でも、フォーカスのあった行が畳まれたら一覧へ 1 回頼む ----
            RaiseRowFocused(list, Row(list, Named("企画_05.txt")));
            keyboard = Keyboard.FocusedElement;
            logical = window is null ? null : FocusManager.GetFocusedElement(window);
            focused.Clear();
            vm.CollapseAllGroups();
            Ui.WaitUntil(() => Folded(Today) && Folded(Yesterday) && Folded(LastWeek) && Folded(Older), 5_000);
            Ui.WaitFor(200);
            var all = focused.ToList();
            Isolation.Check(all.Count == 1 && all[0].Kind == "list-press" && ReferenceEquals(all[0].Target, list)
                            && ReferenceEquals(Keyboard.FocusedElement, keyboard) && window is not null && ReferenceEquals(FocusManager.GetFocusedElement(window), logical),
                $"(9b) 「企画_05」の行にフォーカスがある状態で「すべて折りたたむ」: フォーカスの頼み {all.Count} 回 ({string.Join(" / ", all.Select(r => r.Kind + " " + r.Target.GetType().Name))}、期待 list-press ListView 1 回)、本物のキーボード フォーカス・窓の論理フォーカスは変わらない");
            // 頼んだあとは控えが消えている: 全部を開いて、もう一度畳んでも頼みは出ない (同じ行の控えで二度頼まない)
            vm.ExpandAllGroups();
            Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            focused.Clear();
            vm.CollapseAllGroups();
            Ui.WaitUntil(() => Folded(Today) && Folded(Older), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(focused.Count == 0, $"(9b) 控えを使ったあと、もう一度「すべて折りたたむ」: フォーカスの頼み {focused.Count} 回 (期待 0)");
            // フォーカスのあった行が畳まれないとき (別のグループだけを畳む) は頼まない
            vm.ExpandAllGroups();
            Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            RaiseRowFocused(list, Row(list, Named("企画_02.txt")));
            focused.Clear();
            vm.ToggleGroup(LastWeek);
            Ui.WaitUntil(() => Folded(LastWeek), 5_000);
            Ui.WaitFor(200);
            Isolation.Check(focused.Count == 0, $"(9b) フォーカスのある「企画_02」(今日) と別の「先週」を畳む: フォーカスの頼み {focused.Count} 回 (期待 0)");
            vm.ExpandAllGroups();
            Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            list.UnselectAll();
            Ui.Pump();
        }

        // ---- (W5) 最終の直し: 一覧を送った状態で、最後のグループ「かなり前」を印で畳むと行がずれる (残りが表示域より短い)。同じ点への 2 回目の押下は、
        // ずれて来た項目の上でも (開かない)、別の見出しの印の上でも (開閉しない) 何もしない。ダブルクリックの口も何も開かない。
        // 同じ見出しの上に残る 2 回目の押下は、今までどおり開閉する (上の (5)) ----
        void CheckChevronShift()
        {
            var shiftFolder = folder + "-shift";
            Directory.CreateDirectory(shiftFolder);
            const int OlderCount = 40;
            var total = 9 + OlderCount;
            for (var i = 0; i < total; i++)
            {
                var p = Path.Combine(shiftFolder, $"企画_{i + 1:00}.txt");
                File.WriteAllBytes(p, new byte[8]);
                File.SetLastWriteTime(p, times[Math.Min(i / 3, 3)]);
            }
            if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(shiftFolder, "企画_01.txt"), out var at),
                    $"(W5) 作った項目はハーネスの今回の作業フォルダーの中 ({at})"))
            {
                return;
            }
            service.Navigate(tab.Model, shiftFolder);
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(shiftFolder)
                               && vm.Items.Count == total && vm.Rows.OfType<GroupHeaderRow>().Count() == 4, 10_000);
            Ui.WaitFor(300);
            var launched = new List<string>();
            vm.LaunchOverride = launched.Add;
            FileItemViewModel? ItemUnder(Point p)
            {
                for (DependencyObject? d = HitAt(p); d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                {
                    if (d is ListViewItem { DataContext: FileItemViewModel f })
                    {
                        return f;
                    }
                }
                return null;
            }
            foreach (var (onItem, what) in new[] { (true, "ずれて来た項目の上"), (false, "ずれて来た別の見出しの印の上") })
            {
                // 「かなり前」の見出しを表示域の上から k 行目に置いて印を押し、畳んだあとに押した点の下が狙いの物 (項目か、別の見出しの印) になる k を探す
                // (ずれの量は表示域の高さで決まるので、置き場所を 1 行ずつ下げて試す。狙いに当たらなかった押下は、放して次へ)
                var ready = false;
                var shifted = false;
                var p = new Point(-1, -1);
                var offsetAtPress = -1.0;
                (GroupHeaderRow Row, GroupHeaderPart Part)? headerNow = null;
                FileItemViewModel? itemNow = null;
                var sv = ScrollerOf(list);
                var folderBefore = vm.FolderParsingName;
                for (var k = 0; k < 10 && !shifted; k++)
                {
                    vm.ExpandAllGroups();
                    Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().All(h => !h.Collapsed) && vm.Rows.Count == total + 4, 5_000);
                    Ui.WaitFor(200);
                    list.UnselectAll();
                    list.UpdateLayout();
                    sv = ScrollerOf(list);
                    // 末尾から見出しへ戻すと、見出しが表示域のいちばん上に合う。そこから k 行上へ送る (見出しは k + 1 行目)
                    sv.ScrollToEnd();
                    Ui.Pump();
                    var olderHeader = vm.Rows.OfType<GroupHeaderRow>().Single(h => h.Key == Older);
                    list.ScrollIntoView(olderHeader);
                    Ui.Pump();
                    list.UpdateLayout();
                    // 送りの単位は一覧の設定 (行ごとなら 1、画素なら行の高さ)
                    var step = VirtualizingPanel.GetScrollUnit(list) == ScrollUnit.Item ? 1 : fileList.RowHeight;
                    sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - k * step));
                    Ui.Pump();
                    list.UpdateLayout();
                    var head = HeaderRow(Older);
                    p = head is null ? new Point(-1, -1) : head.TranslatePoint(new Point(8, head.ActualHeight / 2), list);
                    offsetAtPress = sv.VerticalOffset;
                    ready = head is not null && fileList.HeaderAt(p) is { Part: GroupHeaderPart.Chevron } h0 && h0.Row.Key == Older && sv.VerticalOffset > 0;
                    if (!ready)
                    {
                        break;
                    }
                    launched.Clear();
                    Press(p, 1);
                    Ui.WaitUntil(() => Folded(Older), 5_000);
                    Ui.WaitFor(200);
                    list.UpdateLayout();
                    headerNow = fileList.HeaderAt(p);
                    itemNow = ItemUnder(p);
                    shifted = onItem
                        ? headerNow is null && itemNow is not null
                        : headerNow is { Part: GroupHeaderPart.Chevron } hn && hn.Row.Key != Older;
                    if (!shifted)
                    {
                        Release(p);
                    }
                }
                var rowsBefore = RowsText(vm.Rows);
                Press(p, 2);
                // ダブルクリックの口 (MouseDoubleClick の中身)。true は「処理済み」で、開いたかどうかは開く口の控え (launched) で見る
                var handled = fileList.DoubleClickLeft(HitAt(p));
                Ui.WaitFor(300);
                Release(p);
                Ui.Pump();
                Isolation.Check(ready && shifted && launched.Count == 0 && RowsText(vm.Rows) == rowsBefore && Folded(Older)
                                && vm.FolderParsingName == folderBefore,
                    $"(W5) 送った一覧で「かなり前」の印を押す (準備 {ready}、押したときのスクロール {offsetAtPress:0} → 畳んだあと {sv.VerticalOffset:0}): 畳んで行がずれ、押した点は{what} ({shifted}: 見出し {headerNow?.Row.Title ?? "なし"}・項目 {itemNow?.Name ?? "なし"})。" +
                    $"同じ点の 2 回目の押下とダブルクリック (処理済み {handled}): 開いた {launched.Count} 個 (期待 0)、開閉なし ({RowsText(vm.Rows) == rowsBefore})、場所は変わらない ({vm.FolderParsingName == folderBefore})");
            }
            vm.LaunchOverride = savedLaunch;
            vm.ExpandAllGroups();
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().All(h => !h.Collapsed), 5_000);
            list.UnselectAll();
            ScrollerOf(list).ScrollToVerticalOffset(0);
            Ui.Pump();
        }

        // 見本 (Step 6): 開いた「今日」と、畳んだ「昨日」「先週」「かなり前」(一覧の高さに収まるように開くのは 1 つ)。アイコンは今の分割のまま撮る。
        // 詳細は、列が全部入る幅 (横のスクロールバーが出ない) で撮るために、親タブを 1 ペインにしてから撮る (分割は finally で戻す。修正 1)
        void ShootSamples()
        {
            service.Navigate(tab.Model, folder);
            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder)
                               && vm.Items.Count == 12 && RowsText(vm.Rows) == full, 10_000);
            Ui.WaitFor(300);
            foreach (var (mode, part, single) in new[] { (ViewMode.Icons, "icons", false), (ViewMode.Details, "details", true) })
            {
                if (single)
                {
                    main.ActiveGroup!.ChangeLayout(SplitKind.Single);
                    Ui.WaitFor(500);
                }
                var sampleList = FileListOf(ViewOf(context, pane)).ListControl;
                vm.SetMode(mode);
                Ui.WaitUntil(() => vm.Mode == mode, 5_000);
                vm.ToggleGroup(Yesterday);
                vm.ToggleGroup(LastWeek);
                vm.ToggleGroup(Older);
                Ui.WaitUntil(() => Folded(Yesterday) && Folded(LastWeek) && Folded(Older), 5_000);
                Ui.WaitFor(300);
                sampleList.UnselectAll();
                sampleList.UpdateLayout();
                var ssv = ScrollerOf(sampleList);
                ssv.ScrollToVerticalOffset(0);
                Ui.Pump();
                var origin = Offset(sampleList, Root(context));
                if (single)
                {
                    Isolation.Check(ssv.ComputedHorizontalScrollBarVisibility != Visibility.Visible,
                        $"見本 (詳細): 1 ペインの幅 {sampleList.ActualWidth:0} で横のスクロールバーは出ない ({ssv.ComputedHorizontalScrollBarVisibility}、中身の幅 {ssv.ExtentWidth:0} / 見える幅 {ssv.ViewportWidth:0})");
                    context.ShootRegion(new Rect(origin.X, origin.Y, sampleList.ActualWidth, Math.Min(sampleList.ActualHeight, 28 + fileList.RowHeight * 8)), 2, "sample-" + part);
                }
                else
                {
                    context.ShootRegion(new Rect(origin.X, origin.Y, Math.Min(sampleList.ActualWidth, 640), sampleList.ActualHeight), 2, "sample-" + part);
                }
                vm.ExpandAllGroups();
                Ui.WaitUntil(() => RowsText(vm.Rows) == full, 5_000);
            }
            main.ActiveGroup!.ChangeLayout(layoutBefore);
            Ui.WaitFor(500);
            vm.SetMode(ViewMode.Details);
            Ui.WaitUntil(() => vm.Mode == ViewMode.Details, 5_000);
        }

        // (10)(11): 項目 2000 個・グループ 8 つ (種類: 架空の拡張子 8 つ) の一覧で、3 つ目のグループを畳む → 開く、それぞれ末尾まで送って先頭へ戻す
        void CheckManyRows()
        {
            const int Many = 2000;
            var exts = new[] { "t9a", "t9b", "t9c", "t9d", "t9e", "t9f", "t9g", "t9h" };
            Directory.CreateDirectory(many);
            for (var i = 0; i < Many; i++)
            {
                File.WriteAllBytes(Path.Combine(many, $"企画_{i:0000}.{exts[i % exts.Length]}"), Array.Empty<byte>());
            }
            if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(many, "企画_0000.t9a"), out var at), $"(10) 作った項目はハーネスの今回の作業フォルダーの中 ({at})"))
            {
                return;
            }
            service.Navigate(tab.Model, many);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(many) && vm.Items.Count == Many, 30_000);
            vm.SetGroupBy(ListingColumns.Type);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Count() == exts.Length && vm.Rows.Count == Many + exts.Length, 10_000);
            Ui.WaitFor(300);
            if (!Isolation.Check(vm.Items.Count == Many && vm.Rows.OfType<GroupHeaderRow>().Count() == exts.Length && vm.Rows.OfType<GroupHeaderRow>().All(x => x.Count == Many / exts.Length),
                    $"(10) 項目 {vm.Items.Count} 個 (期待 {Many})、見出し {vm.Rows.OfType<GroupHeaderRow>().Count()} (期待 {exts.Length}、各 {Many / exts.Length})"))
            {
                return;
            }
            var third = vm.Rows.OfType<GroupHeaderRow>().ElementAt(2).Key;
            var h = fileList.RowHeight;
            foreach (var (mode, part) in new[] { (ViewMode.Details, "詳細"), (ViewMode.Icons, "アイコン"), (ViewMode.Tiles, "タイル") })
            {
                vm.SetMode(mode);
                Ui.WaitUntil(() => vm.Mode == mode, 5_000);
                Ui.WaitFor(300);
                var wrap = Wrap();
                // 表示形式を変えると一覧のテンプレートごと作り直されるので、ScrollViewer は表示形式ごとに引き直す
                list.UpdateLayout();
                var sv = ScrollerOf(list);
                void Looks(string when)
                {
                    list.UpdateLayout();
                    var wrong = new List<string>();
                    var made = 0;
                    var headers = 0;
                    for (var i = 0; i < list.Items.Count; i++)
                    {
                        if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListViewItem row)
                        {
                            continue;
                        }
                        made++;
                        var data = list.Items[i];
                        var t = row.Template?.FindName("HeaderTitle", row) as TextBlock;
                        var ch = row.Template?.FindName("HeaderChevron", row) as TextBlock;
                        bool ok;
                        if (data is GroupHeaderRow g)
                        {
                            headers++;
                            ok = t is not null && t.Text == g.Title && ch?.RenderTransform is RotateTransform r && Math.Abs(r.Angle - (g.Collapsed ? 0 : 90)) < 0.01
                                 && !row.IsHitTestVisible && (wrap || Math.Abs(row.ActualHeight - h) < 0.01);
                        }
                        else
                        {
                            ok = t is null && row.IsHitTestVisible && (wrap ? row.Template?.FindName("Strip", row) is Border : row.Template?.FindName("Cells", row) is GridViewRowPresenter);
                        }
                        if (!ok || !ReferenceEquals(row.DataContext, data))
                        {
                            wrong.Add($"{i}:{Names(new[] { data })}");
                        }
                    }
                    // 末尾へ送ったあとは、最後のグループ (250 個) の項目だけが見えていて見出しの器が無いことがある
                    Isolation.Check(made > 0 && (wrap || made < 200) && wrong.Count == 0 && (headers > 0 || when.Contains("末尾")),
                        $"{part} (10) {when} (スクロール {sv.VerticalOffset:0}): 作られた器 {made}{(wrap ? "" : " (期待 200 未満)")}、うち見出し {headers}、見た目か印の向きの食い違い {wrong.Count} ({string.Join(" ", wrong.Take(5))})");
                    HitsOnVisibleRows(when);
                }
                // 修正 1 (K4): 表示域に見えている器の中ほどの点に HeaderAt を当てる。項目の行は null、見出しの行はその見出し (使い回された器でも)
                void HitsOnVisibleRows(string when)
                {
                    var viewport = new Rect(0, 0, list.ActualWidth, list.ActualHeight);
                    var itemHits = 0;
                    var headerHits = 0;
                    var wrongHits = new List<string>();
                    for (var i = 0; i < list.Items.Count; i++)
                    {
                        if (list.ItemContainerGenerator.ContainerFromIndex(i) is not ListViewItem row || !row.IsVisible)
                        {
                            continue;
                        }
                        var p = row.TranslatePoint(new Point(Math.Min(60, row.ActualWidth / 2), row.ActualHeight - 6), list);
                        if (!viewport.Contains(p) || HitAt(p) is null || (!wrap && p.Y < 30))
                        {
                            continue;
                        }
                        var got = fileList.HeaderAt(p);
                        if (list.Items[i] is GroupHeaderRow g)
                        {
                            headerHits++;
                            if (got is not { } gh || gh.Row.Key != g.Key)
                            {
                                wrongHits.Add($"{i}:[{g.Title}]→{got?.Row.Title ?? "null"}");
                            }
                        }
                        else
                        {
                            itemHits++;
                            if (got is not null)
                            {
                                wrongHits.Add($"{i}:{Names(new[] { list.Items[i] })}→[{got.Value.Row.Title}]");
                            }
                        }
                        if (itemHits + headerHits >= 40)
                        {
                            break;
                        }
                    }
                    Isolation.Check(itemHits > 0 && wrongHits.Count == 0,
                        $"{part} (K4) {when}: 見えている項目の行 {itemHits} 個の点は見出しではない、見出しの行 {headerHits} 個の点はその見出し (食い違い {wrongHits.Count}: {string.Join(" ", wrongHits.Take(5))})");
                }
                void ToEnd()
                {
                    list.ScrollIntoView(list.Items[^1]);
                    Ui.Pump();
                    list.UpdateLayout();
                    sv.ScrollToVerticalOffset(sv.ScrollableHeight);
                    Ui.Pump();
                    Isolation.Check(sv.ScrollableHeight > 0 && sv.VerticalOffset > 0 && Math.Abs(sv.VerticalOffset - sv.ScrollableHeight) < 1,
                        $"{part} (10) 末尾へ送った (位置 {sv.VerticalOffset:0} / {sv.ScrollableHeight:0})");
                }
                void ToTop()
                {
                    list.ScrollIntoView(list.Items[0]);
                    sv.ScrollToVerticalOffset(0);
                    Ui.Pump();
                }
                // 3 つ目の見出しの辺り (畳んでいれば、畳んだ見出しと次の開いた見出しが並ぶ) へ送る。先頭や末尾から来るので、器は使い回される
                void ToThird(string when)
                {
                    if (vm.Rows.OfType<GroupHeaderRow>().FirstOrDefault(g => g.Key == third) is { } data)
                    {
                        list.ScrollIntoView(data);
                        Ui.Pump();
                    }
                    Looks(when);
                }
                ToTop();
                Looks("始め");
                if (!wrap)
                {
                    // 修正 1 (K4): 横に送った詳細の表示。見出しの器は行ごと左へ送られるので、表示域の左端の点は印ではなく本体。項目の行は null のまま
                    sv.ScrollToHorizontalOffset(60);
                    Ui.Pump();
                    list.UpdateLayout();
                    var scrolled = sv.HorizontalOffset;
                    var head0 = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                    var atLeft = new Point(4, head0.TranslatePoint(new Point(0, head0.ActualHeight / 2), list).Y);
                    var leftHit = fileList.HeaderAt(atLeft);
                    var headerX = head0.TranslatePoint(new Point(0, 0), list).X;
                    HitsOnVisibleRows("横に " + scrolled.ToString("0") + " 送ったあと");
                    Isolation.Check(scrolled > 0 && leftHit is { Part: GroupHeaderPart.Body } && Math.Abs(headerX + scrolled) < 0.5,
                        $"{part} (K4) 横に {scrolled:0} 送った: 見出しの器の左端 {headerX:0.#}、表示域の左端 (x 4) の点 → {leftHit?.Part.ToString() ?? "null"} (期待 Body: 印は表示域の外)");
                    sv.ScrollToHorizontalOffset(0);
                    Ui.Pump();
                }
                vm.ToggleGroup(third);
                Ui.WaitUntil(() => Folded(third) && vm.Rows.Count == Many + exts.Length - Many / exts.Length, 10_000);
                Ui.WaitFor(300);
                Looks("3 つ目を畳んだ直後");
                ToEnd();
                Looks("畳んだまま末尾へ送ったあと");
                ToThird("畳んだまま末尾から 3 つ目の見出しへ戻したあと");
                ToTop();
                Looks("畳んだまま先頭へ戻したあと");
                ToThird("畳んだまま先頭から 3 つ目の見出しへ送ったあと");
                vm.ToggleGroup(third);
                Ui.WaitUntil(() => Opened(third) && vm.Rows.Count == Many + exts.Length, 10_000);
                Ui.WaitFor(300);
                Looks("開いた直後");
                ToEnd();
                Looks("開いて末尾へ送ったあと");
                ToThird("開いて末尾から 3 つ目の見出しへ戻したあと");
                ToTop();
                Looks("開いて先頭へ戻したあと");
            }
            vm.SetMode(ViewMode.Details);
            Ui.WaitUntil(() => vm.Mode == ViewMode.Details, 5_000);
        }
    }

    /// <summary>印の当たりを印の右端から広げる幅 (<see cref="GroupHeaderHit.ChevronSlop"/>)。</summary>
    private const double GroupHeaderHitSlop = GroupHeaderHit.ChevronSlop;

    /// <summary>今の行 (Rows) の器を全部作って返す (9 行なので全部が見える範囲にある)。作られていない行は null。</summary>
    private static List<ListViewItem?> Containers(ListView list)
    {
        list.UpdateLayout();
        return Enumerable.Range(0, list.Items.Count).Select(i => list.ItemContainerGenerator.ContainerFromIndex(i) as ListViewItem).ToList();
    }

    private static string Names(System.Collections.IEnumerable items) =>
        string.Join(" ", items.Cast<object>().Select(o => o switch { GroupHeaderRow h => $"[{h.Title}]", FileItemViewModel i => i.Name, _ => "?" }));

    /// <summary>一覧の選択と ViewModel の選択が <paramref name="expected"/> (項目) と同じで、見出しが入っていない。</summary>
    private static bool SelectionIs(ListView list, FileListViewModel vm, IReadOnlyCollection<FileItemViewModel> expected) =>
        list.SelectedItems.Count == expected.Count && list.SelectedItems.Cast<object>().All(o => o is FileItemViewModel i && expected.Contains(i))
        && vm.SelectedItems.Count == expected.Count && vm.SelectedItems.All(i => expected.Contains(i));

    /// <summary>(a)〜(d)。<paramref name="mode"/> は表示形式の名前 (主張の文に付ける)。</summary>
    private static bool CheckRows(SceneContext context, FileListView fileList, ListView list, FileListViewModel vm, List<(string Kind, UIElement Target)> focused, string mode)
    {
        var h = fileList.RowHeight;
        list.UnselectAll();
        Ui.Pump();
        var rows = vm.Rows;
        var containers = Containers(list);
        var headers = containers.Where(c => c?.DataContext is GroupHeaderRow).Select(c => c!).ToList();

        // ---- (a) 見出しの行の器: 3 つ、高さ = 行の高さ、文字と数、色、線、選ばれない・フォーカスを受けない・当たりから外す ----
        if (!Isolation.Check(ReferenceEquals(list.ItemsSource, vm.Rows) && containers.All(c => c is not null) && containers.Count == rows.Count && headers.Count == 3,
                $"{mode} (a) 一覧は Rows に結ぶ ({ReferenceEquals(list.ItemsSource, vm.Rows)})、行の器 {containers.Count(c => c is not null)} / {rows.Count}、見出しの器 {headers.Count} 個 (期待 3。器の中身「{Names(containers.Select(c => c?.DataContext ?? "?"))}」)"))
        {
            return false;
        }
        var top0 = containers[0]!.TranslatePoint(new Point(0, 0), list).Y;
        var tops = containers.Select((c, i) => (i, y: c!.TranslatePoint(new Point(0, 0), list).Y - top0)).ToList();
        Isolation.Check(tops.All(t => Math.Abs(t.y - t.i * h) < 0.01) && containers.All(c => Math.Abs(c!.ActualHeight - h) < 0.01),
            $"{mode} (a) 行 i の上端 = i × {h}、どの行も高さ {h} (上端 {string.Join(" ", tops.Select(t => t.y.ToString("0.##")))}、高さ {string.Join(" ", containers.Select(c => c!.ActualHeight.ToString("0.##")))})");
        var head = headers[0];
        var title = head.Template?.FindName("HeaderTitle", head) as TextBlock;
        var count = head.Template?.FindName("HeaderCount", head) as TextBlock;
        var line = head.Template?.FindName("HeaderLine", head) as Border;
        Isolation.Check(title is { Text: "今日" } && count is { Text: "3" } && Is(title.Foreground, "Tnd.Text2") && Is(count.Foreground, "Tnd.Text3"),
            $"{mode} (a) 最初の見出し: 文字「{title?.Text}」(期待「今日」、Text2 {(title is null ? "なし" : Describe(title.Foreground))})、数「{count?.Text}」(期待「3」、Text3 {(count is null ? "なし" : Describe(count.Foreground))})");
        var lineBottom = line is null ? double.NaN : line.TranslatePoint(new Point(0, line.ActualHeight), head).Y;
        Isolation.Check(line is not null && Is(line.Background, "Tnd.Stroke") && Math.Abs(line.ActualHeight - 1) < 0.01 && Math.Abs(lineBottom - h) < 0.01,
            $"{mode} (a) 見出しの下端に Stroke の 1 の線 (色 {(line is null ? "なし" : Describe(line.Background))}、太さ {line?.ActualHeight:0.##}、下端 {lineBottom:0.##})");
        Isolation.Check(headers.All(x => !x.Focusable && !x.IsHitTestVisible && !x.IsSelected && x.Template?.FindName("Strip", x) is null && x.Template?.FindName("AccentBar", x) is null),
            $"{mode} (a) 見出しの器: フォーカス不可・当たりなし・選ばれていない・ホバーと選択の帯を持たない (Focusable {string.Join(",", headers.Select(x => x.Focusable))}、IsHitTestVisible {string.Join(",", headers.Select(x => x.IsHitTestVisible))})");
        Isolation.Check(Math.Abs(head.ActualWidth - containers[1]!.ActualWidth) < 0.01 && Math.Abs(head.TranslatePoint(new Point(0, 0), containers[1]!).X) < 0.01,
            $"{mode} (a) 見出しは項目の行と同じ幅で列をまたぐ ({head.ActualWidth:0.##} / {containers[1]!.ActualWidth:0.##})");
        Isolation.Check(TextSearch.GetTextPath(list) == "Name" && typeof(GroupHeaderRow).GetProperty("Name") is null,
            $"{mode} (a) 頭文字の検索は Name を引く ({TextSearch.GetTextPath(list)})。見出しの行に Name は無いので当たらない");
        context.Shoot("screen-" + (mode == "詳細" ? "details" : "list"));
        var origin = Offset(list, Root(context));
        context.ShootRegion(new Rect(origin.X, origin.Y, 420, h * 10 + 30), 2, "screen-" + (mode == "詳細" ? "details" : "list") + "-zoom");

        // ---- (b) 全選択 (Review Focus 1): 見出しは選択に残らず、選択の数 = 項目の数 ----
        var pushes = fileList.SelectionPushes;
        focused.Clear();
        list.SelectAll();
        Ui.Pump();
        Isolation.Check(SelectionIs(list, vm, vm.Items.ToArray()) && vm.SelectedCount == vm.Items.Count && headers.All(x => !x.IsSelected) && fileList.SelectionPushes > pushes,
            $"{mode} (b) 全選択: 一覧の選択 {list.SelectedItems.Count} (見出し {list.SelectedItems.OfType<GroupHeaderRow>().Count()})、ViewModel の選択 {vm.SelectedItems.Count}・状態バー {vm.SelectedCount} (期待 {vm.Items.Count})、渡した回数 +{fileList.SelectionPushes - pushes}");
        Isolation.Check(focused.Count == 0,
            $"{mode} (b) 全選択は見出しと項目を一緒に足すので、見出しに落ちたときの移し替えは働かない (フォーカスの頼み {focused.Count} 回)");
        list.UnselectAll();
        Ui.Pump();

        // ---- (c) キー: 選択なしの矢印・Home / End は最初 / 最後の項目。選択ありの矢印は WPF の予測で見出しを飛ばす ----
        var source = PresentationSource.FromVisual(list)!;
        KeyEventArgs Press(Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            list.RaiseEvent(args);
            Ui.Pump();
            return args;
        }
        var firstItem = vm.Items[0];
        var lastItem = vm.Items[^1];
        foreach (var (key, expected) in new[] { (Key.Down, firstItem), (Key.Home, firstItem), (Key.End, lastItem), (Key.Up, firstItem) })
        {
            list.UnselectAll();
            Ui.Pump();
            focused.Clear();
            var args = Press(key);
            var target = focused.LastOrDefault();
            Isolation.Check(args.Handled && SelectionIs(list, vm, new[] { expected }) && target.Kind == "list-keys" && target.Target is ListViewItem { DataContext: var d } && ReferenceEquals(d, expected),
                $"{mode} (c) 選択なしで {key}: 「{expected.Name}」を選ぶ (選択「{Names(list.SelectedItems)}」、処理済み {args.Handled})、フォーカスの頼みはその行 ({target.Kind ?? "なし"} {(target.Target as FrameworkElement)?.DataContext switch { FileItemViewModel i => i.Name, GroupHeaderRow g => "[" + g.Title + "]", _ => "?" }})");
        }
        var lastToday = (ListViewItem)containers[3]!;
        var yesterday = (ListViewItem)containers[5]!;
        Select(list, (FileItemViewModel)lastToday.DataContext);
        focused.Clear();
        var down = Press(Key.Down);
        Isolation.Check(!down.Handled && focused.LastOrDefault().Target is ListViewItem { DataContext: FileItemViewModel { } f } && ReferenceEquals(f, lastToday.DataContext),
            $"{mode} (c) 選択ありの Down: 一覧は選択の行 (「{((FileItemViewModel)lastToday.DataContext).Name}」) にフォーカスを頼み、移動は WPF に任せる (処理済み {down.Handled})");
        var below = lastToday.PredictFocus(FocusNavigationDirection.Down);
        var above = yesterday.PredictFocus(FocusNavigationDirection.Up);
        Isolation.Check(ReferenceEquals(below, yesterday) && ReferenceEquals(above, lastToday),
            $"{mode} (c) 見出しをまたぐ矢印: 「{((FileItemViewModel)lastToday.DataContext).Name}」の下は「{(below as FrameworkElement)?.DataContext switch { FileItemViewModel i => i.Name, GroupHeaderRow g => "[" + g.Title + "]", _ => below?.GetType().Name ?? "なし" }}」、「{((FileItemViewModel)yesterday.DataContext).Name}」の上は「{(above as FrameworkElement)?.DataContext switch { FileItemViewModel i => i.Name, GroupHeaderRow g => "[" + g.Title + "]", _ => above?.GetType().Name ?? "なし" }}」(見出しは飛ばす)");
        list.UnselectAll();
        Ui.Pump();

        // ---- (c2) キーの移動が見出しだけを選んだ (修正 1: Home・PageUp・PageDown が器の無い見出しの行へ移り、WPF の一覧が
        // MakeKeyboardSelection でその行を選ぶ形)。同じ状態を、一覧の選択に見出しの行を入れて作る (同じ SelectionChanged が製品へ届く)。
        // 進んでいた向きの項目が選ばれ、フォーカスの頼みはその行へ 1 回。見出しは選択に残らない ----
        var landings = new[]
        {
            (From: 3, Header: 0, Expected: 1, What: "先頭の見出しへ下から (Home)"),
            (From: 5, Header: 4, Expected: 3, What: "途中の見出しへ下から (↑・PageUp)"),
            (From: 3, Header: 4, Expected: 5, What: "途中の見出しへ上から (↓・PageDown)"),
        };
        // 来た行: 詳細では外れた選択 (代わりの道。一覧のフォーカスのあった行はまだ控えられていない)、一覧の表示では
        // フォーカスのあった行 (第一の道。行の器に GotKeyboardFocus のルーティング イベントを流して控えさせる。本物のフォーカスは動かさない)
        var viaFocus = mode != "詳細";
        foreach (var (from, header, expectedRow, what) in landings)
        {
            var fromItem = (FileItemViewModel)rows[from]!;
            var expectedItem = (FileItemViewModel)rows[expectedRow]!;
            Select(list, fromItem);
            if (viaFocus)
            {
                RaiseRowFocused(list, (ListViewItem)containers[from]!);
            }
            focused.Clear();
            list.SelectedItem = rows[header];
            Ui.Pump();
            var requests = focused.Where(f => f.Kind == "list-keys").ToList();
            Isolation.Check(SelectionIs(list, vm, new[] { expectedItem }) && requests.Count == 1
                            && requests[0].Target is ListViewItem { DataContext: var t } && ReferenceEquals(t, expectedItem),
                $"{mode} (c2) {what} [{(viaFocus ? "フォーカスの行" : "外れた選択")}から]: 「{fromItem.Name}」から見出し「{((GroupHeaderRow)rows[header]!).Title}」だけが選ばれた → 選択「{Names(list.SelectedItems)}」(期待「{expectedItem.Name}」、ViewModel {vm.SelectedItems.Count})、フォーカスの頼み {requests.Count} 回 ({string.Join(" ", requests.Select(r => (r.Target as FrameworkElement)?.DataContext is FileItemViewModel i ? i.Name : "?"))})");
        }
        if (!viaFocus)
        {
            // フォーカスの行と外れた選択の最初の項目が違う形 (複数選択で、最後にフォーカスのあった行から動く): 第一の道が勝つ。
            // 選択 { 見積_1 (行 1)、見積_5 (行 5) }、フォーカスは見積_5。見出し「昨日」(行 4) だけが選ばれた → 上へ動いた: 見積_3 (行 3)。
            // (外れた選択の最初の見積_1 から決めると、下へ動いたことになり見積_5)
            var first = (FileItemViewModel)rows[1]!;
            var fifth = (FileItemViewModel)rows[5]!;
            var expectedItem = (FileItemViewModel)rows[3]!;
            Select(list, first, fifth);
            RaiseRowFocused(list, (ListViewItem)containers[5]!);
            focused.Clear();
            list.SelectedItem = rows[4];
            Ui.Pump();
            var requests = focused.Where(f => f.Kind == "list-keys").ToList();
            Isolation.Check(SelectionIs(list, vm, new[] { expectedItem }) && requests.Count == 1,
                $"{mode} (c2) フォーカスの行 (「{fifth.Name}」) が外れた選択の最初 (「{first.Name}」) より先: 見出し「昨日」だけが選ばれた → 選択「{Names(list.SelectedItems)}」(期待「{expectedItem.Name}」)、フォーカスの頼み {requests.Count} 回");
        }
        list.UnselectAll();
        Ui.Pump();

        // ---- (d) 見出しの上の点は「何もない所」: 当たりは一覧の地へ抜ける。押すと選択の解除、矩形選択は見出しをまたいでも項目だけ ----
        // (c) の End で一覧がスクロールしていることがある (ペインが低い): 先頭へ戻す (見出し「今日」の行を列見出しの下に出す)
        ScrollerOf(list).ScrollToVerticalOffset(0);
        Ui.Pump();
        list.UpdateLayout();
        var onHeader = head.TranslatePoint(new Point(120, h / 2), list);
        var hit = list.InputHitTest(onHeader) as DependencyObject;
        var inRow = false;
        for (var d = hit; d is not null && !ReferenceEquals(d, list); d = VisualTreeHelper.GetParent(d))
        {
            inRow |= d is ListViewItem;
        }
        Isolation.Check(hit is not null && !inRow,
            $"{mode} (d) 見出しの上の点の当たりは行の器の外 (当たり {hit?.GetType().Name ?? "なし"}、行の中 {inRow})");
        Isolation.Check(fileList.StartsMarqueeAt(hit, onHeader) && fileList.RightClickItemAt(hit, onHeader) is null,
            $"{mode} (d) 見出しの上: 矩形選択の場所 ({fileList.StartsMarqueeAt(hit, onHeader)})、右クリックの項目なし ({fileList.RightClickItemAt(hit, onHeader)?.Name ?? "null"})");
        Isolation.Check(hit is not null && fileList.DropFolderAt(hit) is { } drop && drop == vm.FolderParsingName,
            $"{mode} (d) 見出しの上へのドロップは今のフォルダーへ ({(hit is null ? "なし" : fileList.DropFolderAt(hit) == vm.FolderParsingName)})");
        // 0.2.5 Task 9 (設計書 4.3): 見出しの、印でない所のクリック (押して、動かさずに離す) はグループの全選択。0.2.4 は選択を外していた
        Select(list, vm.Items[^1]);
        fileList.PressLeft(hit, onHeader, 1, ModifierKeys.None);
        fileList.ReleaseLeft(onHeader);
        Ui.Pump();
        var todayGroup = vm.ItemsOfGroup("date.today").ToArray();
        Isolation.Check(todayGroup.Length == 3 && SelectionIs(list, vm, todayGroup),
            $"{mode} (d) 見出し「今日」の印でない所のクリックは「今日」の項目を全部選ぶ (選択「{Names(list.SelectedItems)}」、期待「{Names(todayGroup)}」、ViewModel {vm.SelectedItems.Count})");
        var endPoint = containers[7]!.TranslatePoint(new Point(120, h / 2), list);
        var started = fileList.ContentPointFromList(onHeader) is { } a && fileList.BeginMarqueeAt(a, ModifierKeys.None);
        if (started && fileList.ContentPointFromList(endPoint) is { } b)
        {
            fileList.UpdateMarqueeTo(b);
            Ui.Pump();
        }
        fileList.EndMarquee(commit: true);
        Ui.Pump();
        var marqueeExpected = vm.Items.Take(5).ToArray();
        Isolation.Check(started && SelectionIs(list, vm, marqueeExpected),
            $"{mode} (d) 矩形選択 (見出し「今日」から 8 行目まで): 始まった ({started})、選択「{Names(list.SelectedItems)}」(期待「{Names(marqueeExpected)}」、見出しなし)");
        list.UnselectAll();
        Ui.Pump();
        return true;
    }

    /// <summary>
    /// 行の器にキーボード フォーカスが来た知らせ (GotKeyboardFocus のルーティング イベント) だけを流す。一覧はこれで「フォーカスのあった行」を控える
    /// (製品の OnListGotKeyboardFocus)。本物のフォーカスは動かさない (場面の終わりの FocusGuard が主張する)。
    /// </summary>
    private static void RaiseRowFocused(ListView list, ListViewItem row)
    {
        // 処理済みにして流す: WPF の論理フォーカスの記録 (FocusManager の受け口) は処理済みの知らせを受けない。製品の受け口は処理済みも受ける
        // (handledEventsToo)。流す前とあとで、窓の論理フォーカスとキーボード フォーカスが変わっていないことを主張する
        var window = Window.GetWindow(list);
        var logical = window is null ? null : FocusManager.GetFocusedElement(window);
        var keyboard = Keyboard.FocusedElement;
        var args = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, list, row) { RoutedEvent = Keyboard.GotKeyboardFocusEvent, Handled = true };
        row.RaiseEvent(args);
        Ui.Pump();
        Isolation.Check(window is not null && ReferenceEquals(FocusManager.GetFocusedElement(window), logical) && ReferenceEquals(Keyboard.FocusedElement, keyboard),
            "フォーカスの知らせを流しても、窓の論理フォーカスとキーボード フォーカスは変わらない");
    }

    /// <summary>
    /// (b2) 修正 2: 見出しを外したあとに項目が残る選択の変化では、見出しを外すだけ (選び直し・スクロール・フォーカスの頼みをしない)。
    /// グループが 1 つの並び (名前でグループ化: 全部「漢字」) で全部を選んだ状態から、全選択をもう一度 (見出しだけが足される)・並べ替えで並びを差し替える
    /// (読み直しと同じ ItemsApplied → Reselect の全選択)。更新日時の並びで、2 項目を選んだ状態に見出しだけを足す (Shift の範囲の端が見出しに届いた形)。
    /// </summary>
    private static void CheckHeadersOnlyDropped(FileListView fileList, ListView list, FileListViewModel vm, List<(string Kind, UIElement Target)> focused,
        Func<string> describe, string byModified)
    {
        var h = fileList.RowHeight;
        var sv = ScrollerOf(list);
        try
        {
            vm.SetGroupBy(ListingColumns.Name);
            Ui.WaitUntil(() => vm.Rows.OfType<GroupHeaderRow>().Count() == 1 && vm.Rows.Count == vm.Items.Count + 1, 5_000);
            Ui.WaitFor(300);
            // 一覧を 4 行の高さにして末尾へ送る (選び直しがあれば先頭へ戻るので、位置で分かる)
            list.Height = 28 + h * 4;
            list.UpdateLayout();
            void ScrollToEnd()
            {
                sv.ScrollToVerticalOffset(sv.ScrollableHeight);
                Ui.Pump();
            }
            bool Same(IEnumerable<FileItemViewModel> before) =>
                SelectionIs(list, vm, before.ToArray()) && vm.SelectedItems.Count == vm.Items.Count;

            list.SelectAll();
            Ui.Pump();
            ScrollToEnd();
            var offset = sv.VerticalOffset;
            var before = vm.SelectedItems.ToArray();
            focused.Clear();
            list.SelectAll();
            Ui.Pump();
            Isolation.Check(vm.Rows.OfType<GroupHeaderRow>().Count() == 1 && offset > 0 && Same(before) && focused.Count == 0 && Math.Abs(sv.VerticalOffset - offset) < 0.01,
                $"(b2) グループ 1 つ・全部を選んだ状態で全選択をもう一度: 選択 {list.SelectedItems.Count} (期待 {vm.Items.Count}、見出し {list.SelectedItems.OfType<GroupHeaderRow>().Count()})、ViewModel {vm.SelectedItems.Count}、フォーカスの頼み {focused.Count} 回、スクロール {offset:0.##} → {sv.VerticalOffset:0.##}");

            ScrollToEnd();
            offset = sv.VerticalOffset;
            before = vm.SelectedItems.ToArray();
            focused.Clear();
            var applies = vm.ApplyCount;
            var firstName = vm.Items[0].Name;
            var lastName = vm.Items[^1].Name;
            vm.SetSortDirection(true);
            Ui.WaitUntil(() => vm.ApplyCount > applies && vm.Items.Count > 0 && vm.Items[0].Name == lastName, 5_000);
            Ui.WaitFor(300);
            Isolation.Check(Same(before) && focused.Count == 0 && Math.Abs(sv.VerticalOffset - offset) < 0.01,
                $"(b2) 全部を選んだまま並びを差し替える (降順。ItemsApplied → Reselect の全選択): 選択 {list.SelectedItems.Count} (期待 {vm.Items.Count})、ViewModel {vm.SelectedItems.Count}、フォーカスの頼み {focused.Count} 回、スクロール {offset:0.##} → {sv.VerticalOffset:0.##}");
            Isolation.Check(vm.Items.Count > 0 && vm.Items[0].Name == lastName, $"(b2) 降順で並びが差し替わった (先頭「{(vm.Items.Count > 0 ? vm.Items[0].Name : "")}」、期待「{lastName}」)");
            vm.SetSortDirection(false);
            Ui.WaitUntil(() => vm.Items.Count > 0 && vm.Items[0].Name == firstName, 5_000);
            list.UnselectAll();
            list.ClearValue(FrameworkElement.HeightProperty);
            Ui.Pump();

            vm.SetGroupBy(ListingColumns.Modified);
            Ui.WaitUntil(() => describe() == byModified, 5_000);
            Ui.WaitFor(300);
            var rows = vm.Rows;
            var a = (FileItemViewModel)rows[3]!;
            var b = (FileItemViewModel)rows[5]!;
            Select(list, a, b);
            focused.Clear();
            list.SelectedItems.Add(rows[4]);
            Ui.Pump();
            Isolation.Check(describe() == byModified && SelectionIs(list, vm, new[] { a, b }) && focused.Count == 0,
                $"(b2) 2 項目 (「{a.Name}」「{b.Name}」) を選んだ状態に見出し「昨日」だけが足された (Shift の範囲の端): 選択「{Names(list.SelectedItems)}」(期待「{a.Name} {b.Name}」)、フォーカスの頼み {focused.Count} 回");
            list.UnselectAll();
            Ui.Pump();
        }
        finally
        {
            list.ClearValue(FrameworkElement.HeightProperty);
            if (vm.SortDescending)
            {
                vm.SetSortDirection(false);
            }
            if (vm.GroupBy != ListingColumns.Modified)
            {
                vm.SetGroupBy(ListingColumns.Modified);
            }
            Ui.WaitUntil(() => describe() == byModified, 5_000);
            Ui.WaitFor(200);
        }
    }

    /// <summary>(e) 選択が ViewModel に渡り、F2 の道 (コマンド list.rename) で名前の変更が始まる。</summary>
    private static void CheckRename(FileListView fileList, ListView list, FileListViewModel vm, MainViewModel main)
    {
        var item = vm.Items[0];
        var pushes = fileList.SelectionPushes;
        Select(list, item);
        Isolation.Check(fileList.SelectionPushes > pushes && vm.SelectedItems.Count == 1 && ReferenceEquals(vm.SelectedItems[0], item),
            $"(e) 選んだ「{item.Name}」が ViewModel に渡る (渡した回数 +{fileList.SelectionPushes - pushes}、ViewModel の選択 {vm.SelectedItems.Count})");
        // 名前の変更の欄へのフォーカスは控えるだけ (ListRenameScene と同じ)
        var boxes = new List<TextBox>();
        var savedBoxFocus = fileList.FocusRenameBoxOverride;
        fileList.FocusRenameBoxOverride = boxes.Add;
        bool editing;
        try
        {
            var ctx = main.CreateContext();
            if (main.Commands.CanRun(CommandIds.ListRename, ctx))
            {
                main.Commands.Run(CommandIds.ListRename, ctx);
            }
            Ui.Pump();
            Ui.WaitFor(200);
            editing = item.IsEditing;
            if (editing)
            {
                vm.CancelRename(item);
                Ui.Pump();
            }
        }
        finally
        {
            fileList.FocusRenameBoxOverride = savedBoxFocus;
        }
        Isolation.Check(editing && !item.IsEditing && boxes.Count == 1 && ReferenceEquals(boxes[0].DataContext, item),
            $"(e) F2 (list.rename) で「{item.Name}」の名前の変更が始まり、欄へのフォーカスを 1 回頼んだ (編集 {editing}、頼み {boxes.Count} 回)。取りやめた");
        list.UnselectAll();
        Ui.Pump();
    }

    /// <summary>(e) スクロールの位置の控え: 一覧の高さを 4 行に縮めてスクロールすると、ViewModel に位置が入る。</summary>
    private static void CheckScrollMemory(FileListView fileList, ListView list, FileListViewModel vm)
    {
        var h = fileList.RowHeight;
        // 詳細の表示: 列見出しの行 (28) の下に 4 行
        list.Height = 28 + h * 4;
        list.UpdateLayout();
        var sv = ScrollerOf(list);
        sv.ScrollToVerticalOffset(h * 2);
        Ui.Pump();
        var saved = vm.SavedOffset;
        sv.ScrollToVerticalOffset(0);
        Ui.Pump();
        list.ClearValue(FrameworkElement.HeightProperty);
        list.UpdateLayout();
        Isolation.Check(Math.Abs(saved - h * 2) < 0.01, $"(e) スクロールの位置を控える (スクロール {h * 2} → 控え {saved:0.##})");
    }

    /// <summary>(f) Review Focus 2: 選んでいた昨日の項目の更新日時を今にして読み直す → 「今日」へ移り、選択はその項目のまま、見出しは選ばれない。</summary>
    private static void CheckMovedToOtherGroup(ListView list, FileListViewModel vm, string touch, Func<string> describe, string afterTouch)
    {
        var name = Path.GetFileName(touch);
        var item = vm.Items.Single(i => i.Name == name);
        Select(list, item);
        File.SetLastWriteTime(touch, DateTime.Now.AddMinutes(-1));
        vm.Refresh();
        Ui.WaitUntil(() => describe() == afterTouch, 5_000);
        Ui.WaitFor(300);
        var now = vm.Items.SingleOrDefault(i => i.Name == name);
        Isolation.Check(describe() == afterTouch && now is not null && SelectionIs(list, vm, new[] { now }),
            $"(f) 選んでいた「{name}」が「今日」へ移った (並び「{describe()}」、期待「{afterTouch}」)。選択はその項目のまま (一覧「{Names(list.SelectedItems)}」、ViewModel {vm.SelectedItems.Count})");
        list.UnselectAll();
        Ui.Pump();
    }
}
