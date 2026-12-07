using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// sibling-menu (0.6.0 Task 3、設計書 2026-11-28-dated-folder-sibling-list-design.md の 5.5・5.6・7 章): パンくずの段の右の「›」で出す、兄弟フォルダーのメニュー。
/// 自分の窓を画面外にもう 1 つ開く。今回の作業フォルダーの下の <c>sibling-&lt;テーマ&gt;\01_総務</c> に、架空のフォルダー
/// (「2024年度」「2025年度」「2026年度」「ひな形」「見積_控え&amp;写し」、隠し属性の「.作業」、「2026年度\見積」) を作る。
/// 作業場: 親タブ「総務」= 1 ペイン (タブ 2 つ)、「会議」= 2 × 2 (主張 10 のスポットライト)。<c>list.showHidden</c> は切で始める。
/// <b>本物のメニューは開かない</b> (開くと実画面に窓が出て、利用者のマウスとキーボードを取る): 「›」の押下は <see cref="BreadcrumbBar.OnChevronClick"/> を直に呼び、
/// 開く所は <see cref="BreadcrumbBar.SiblingMenuOpenOverride"/> で、置き場所と作られたメニューを控えるだけにする。行の選択は、控えたメニューの行に Click を起こす。
/// 読み込みの遅さ・失敗は <see cref="BreadcrumbViewModel.SiblingReadForHarness"/> で作る。キーは <see cref="KeyBindingService.HandleKey"/> を直に呼ぶ。
/// 主張の番号は計画の Task 3 の Step 2 の番号。主張は差し替え口の外で行う (口の中では控えるだけ)。
/// </summary>
internal sealed class SiblingMenuScene : IScene
{
    private const int Wait = 5_000;
    private const string Parent = "01_総務";
    private const string HiddenName = ".作業";
    private const string General = "総務";
    private const string Meeting = "会議";

    private static readonly string[] Children = { "2024年度", "2025年度", "2026年度", "ひな形", "見積_控え&写し" };

    public string Name => "sibling-menu";

    public void Run(SceneContext context)
    {
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var parent = Path.Combine(work, "sibling-" + context.Theme + (context.HighContrast ? "-hc" : ""), Parent);
        var deepest = Path.Combine(parent, "2026年度", "見積");
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, deepest, out var where),
                $"兄弟フォルダーのメニュー: 作るフォルダーはハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }
        foreach (var n in Children)
        {
            Directory.CreateDirectory(Path.Combine(parent, n));
        }
        Directory.CreateDirectory(deepest);
        var hidden = Path.Combine(parent, HiddenName);
        Directory.CreateDirectory(hidden);
        // 隠し属性は、作業フォルダーの中と確かめたフォルダーにだけ付ける
        if (ConfirmChecks.IsInHarnessWorkFolder(context, hidden, out _))
        {
            File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        }

        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(now, parent),
            configure: s => s.List.ShowHidden = false);
        if (session is null)
        {
            return;
        }
        var rig = new Rig(context, session, parent);
        try
        {
            if (!rig.Start())
            {
                return;
            }
            CheckChevron(rig);
            CheckOpenAndRows(rig);
            CheckChoose(rig);
            CheckChooseCurrent(rig);
            CheckHidden(rig);
            CheckLocked(rig);
            CheckSlowRead(rig);
            CheckNotices(rig);
            CheckLimit();
            CheckSpotlight(rig);
            CheckExisting(rig);
            Shoot(rig);
        }
        finally
        {
            rig.Stop();
        }
    }

    private static Workspace Workspace(DateTimeOffset now, string parent)
    {
        TabModel Tab(params string[] parts)
        {
            var path = Path.Combine(new[] { parent }.Concat(parts).ToArray());
            return new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now.AddDays(-1) };
        }
        PaneModel Pane(params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = 0 };
        var general = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = General,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { Pane(Tab("2026年度", "見積"), Tab("2025年度")) },
        };
        var meeting = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Meeting,
            Layout = PaneLayout.Default(SplitKind.Grid2x2),
            Panes = new List<PaneModel> { Pane(Tab("2026年度", "見積")), Pane(Tab("2024年度")), Pane(Tab("ひな形")), Pane(Tab("2025年度")) },
        };
        return new Workspace { Groups = new List<GroupModel> { general, meeting }, Favorites = new List<Favorite>() };
    }

    private static string Labels(IEnumerable<SiblingRow> rows) => string.Join(" / ", rows.Select(r => r.Label + (r.IsCurrent ? "(今)" : "") + (r.Path is null ? "(押せない)" : "")));

    private static string? HeaderText(MenuItem item) => (item.Header as TextBlock)?.Text;

    private static MenuItem? ItemOf(ContextMenu? menu, string label) => menu?.Items.OfType<MenuItem>().FirstOrDefault(i => HeaderText(i) == label);

    private static bool SamePath(string? a, string? b) => a is not null && b is not null
        && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static (string Name, string ParsingName, uint Attributes) Fake(string dir, string name, uint attributes = 0x10) => (name, Path.Combine(dir, name), attributes);

    // ---- 主張 1: 「›」が押せる、名前とツールチップ ----

    private static void CheckChevron(Rig rig)
    {
        var chevron = rig.Chevron(rig.Bar, Parent);
        var name = chevron is null ? null : AutomationProperties.GetName(chevron);
        var tip = chevron?.ToolTip as string;
        var expected = Parent + " の中のフォルダー";
        Isolation.Check(chevron is { IsEnabled: true } && name == expected && tip == expected,
            $"(1) 「{Parent}」の「›」: IsEnabled {chevron?.IsEnabled.ToString() ?? "ボタンが無い"} (期待 True)、名前「{name}」、ツールチップ「{tip}」(期待「{expected}」)");
    }

    // ---- 主張 2: 押すと開こうとし、行は直下のフォルダー (自然順、隠しは出ない)、今いる経路に印と太字 ----

    private static void CheckOpenAndRows(Rig rig)
    {
        var vm = rig.Vm;
        var chevron = rig.Chevron(rig.Bar, Parent);
        var before = rig.Opened.Count;
        var menu = rig.Click(rig.Bar, Parent);
        var opens = rig.Opened.Count - before;
        var ms = rig.OpenedAfter?.TotalMilliseconds;
        Console.WriteLine($"  measure sibling-open: {(ms is { } m ? m.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "-")} ms (「›」を押してから開こうとするまで)");
        Isolation.Check(opens == 1 && chevron is not null && ReferenceEquals(rig.Opened.LastOrDefault().Anchor, chevron) && vm.SiblingCrumb?.Label == Parent,
            $"(2) 「›」の押下: 開こうとした印 {opens} 回 (期待 1)、置き場所はその「›」({(opens > 0 && ReferenceEquals(rig.Opened[^1].Anchor, chevron))})、開いている段「{vm.SiblingCrumb?.Label}」");
        Isolation.Check(ms is <= 100, $"(2) 押してから開こうとするまで {ms?.ToString("0.0") ?? "-"} ms (100 ms 以内)");
        if (menu is null)
        {
            return;
        }
        rig.AwaitRows(vm);
        var rows = vm.SiblingRows;
        var current = rows.Where(r => r.IsCurrent).Select(r => r.Label).ToList();
        Isolation.Check(rows.Select(r => r.Label).SequenceEqual(Children) && current.SequenceEqual(new[] { "2026年度" }),
            $"(2) 行: {Labels(rows)} (期待 {string.Join(" / ", Children)}、今いる経路は「2026年度」だけ。「{HiddenName}」は出ない)");
        var checkedItem = ItemOf(menu, "2026年度");
        var amp = ItemOf(menu, "見積_控え&写し");
        Isolation.Check(menu.Items.Count == rows.Count && checkedItem is { IsChecked: true } && (checkedItem.Header as TextBlock)?.FontWeight == FontWeights.SemiBold
                        && menu.Items.OfType<MenuItem>().Count(i => i.IsChecked) == 1,
            $"(2) 控えたメニュー: 行 {menu.Items.Count} (期待 {rows.Count})、「2026年度」の印 {checkedItem?.IsChecked} と太字 {(checkedItem?.Header as TextBlock)?.FontWeight}");
        Isolation.Check(amp?.Header is TextBlock { Text: "見積_控え&写し" },
            $"(2) 「見積_控え&写し」の見出しは TextBlock で、文字がそのまま ({amp?.Header?.GetType().Name ?? "行が無い"}「{HeaderText(amp!) }」)");
        rig.Bar.CloseSiblingMenu();
    }

    // ---- 主張 3: 行を選ぶと、そのフォルダーへ移る ----

    private static void CheckChoose(Rig rig)
    {
        var menu = rig.Click(rig.Bar, Parent);
        rig.AwaitRows(rig.Vm);
        var item = ItemOf(menu, "ひな形");
        item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var expected = Path.Combine(rig.ParentDir, "ひな形");
        Isolation.Check(item is not null && SamePath(rig.Tab.Model.IntendedPath, expected),
            $"(3) 「ひな形」の行を選ぶ: タブの場所「{Path.GetFileName(rig.Tab.Model.IntendedPath)}」(期待「ひな形」)");
        rig.Bar.CloseSiblingMenu();
        rig.Navigate(rig.Tab, rig.Home);
    }

    // ---- 主張 4 (見張り): 今いるフォルダーそのものの行は、何もしない。サービスの側 (WorkspaceService.NavigateCore) も同じパスなら止まるので、
    // ViewModel の比べを消しても落ちない (直しの 1 回目 F5) ----

    private static void CheckChooseCurrent(Rig rig)
    {
        var here = Path.Combine(rig.ParentDir, "2026年度");
        rig.Navigate(rig.Tab, here);
        var history = rig.Tab.Model.History.Count;
        var menu = rig.Click(rig.Bar, Parent);
        rig.AwaitRows(rig.Vm);
        var item = ItemOf(menu, "2026年度");
        item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Ui.Pump();
        Isolation.Check(item is not null && SamePath(rig.Tab.Model.IntendedPath, here) && rig.Tab.Model.History.Count == history,
            $"(4) 見張り: 今いるフォルダー「2026年度」の行を選ぶ: 場所「{Path.GetFileName(rig.Tab.Model.IntendedPath)}」(変わらない)、履歴 {history} → {rig.Tab.Model.History.Count} (増えない)");
        rig.Bar.CloseSiblingMenu();
        rig.Navigate(rig.Tab, rig.Home);
    }

    // ---- 主張 5: 隠しフォルダー ----

    private static void CheckHidden(Rig rig)
    {
        var settings = rig.Main.Settings.List;
        var was = settings.ShowHidden;
        try
        {
            // 今いる経路が隠しフォルダー: その行だけは出て、今いる経路
            rig.Navigate(rig.Tab, Path.Combine(rig.ParentDir, HiddenName));
            rig.Click(rig.Bar, Parent);
            rig.AwaitRows(rig.Vm);
            var rows = rig.Vm.SiblingRows;
            Isolation.Check(rows.Count == Children.Length + 1 && rows.Single(r => r.Label == HiddenName) is { IsCurrent: true }
                            && rows.Count(r => r.IsCurrent) == 1,
                $"(5) showHidden 切で、今いる経路が「{HiddenName}」: {Labels(rows)} (期待 「{HiddenName}」が今いる経路で出て、ほかの 5 つも出る)");
            rig.Bar.CloseSiblingMenu();
            rig.Navigate(rig.Tab, rig.Home);

            settings.ShowHidden = true;
            rig.Click(rig.Bar, Parent);
            rig.AwaitRows(rig.Vm);
            rows = rig.Vm.SiblingRows;
            Isolation.Check(rows.Any(r => r.Label == HiddenName && !r.IsCurrent) && rows.Count == Children.Length + 1,
                $"(5) showHidden 入で開き直す: {Labels(rows)} (期待 「{HiddenName}」が出る)");
            rig.Bar.CloseSiblingMenu();
        }
        catch (InvalidOperationException ex)
        {
            Isolation.Check(false, $"(5) 隠しフォルダー: 行が期待の形でない ({ex.Message})");
            rig.Bar.CloseSiblingMenu();
        }
        finally
        {
            settings.ShowHidden = was;
        }

        // 行を作る関数を直に呼ぶ: 同じ 3 つの答え
        var dir = rig.ParentDir;
        var folders = new[] { Fake(dir, HiddenName, 0x12), Fake(dir, "2024年度"), Fake(dir, "2026年度") };
        var off = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, "2026年度"), false, 300);
        var offHere = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, HiddenName), false, 300);
        var on = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, "2026年度"), true, 300);
        Isolation.Check(!off.Any(r => r.Label == HiddenName) && off.Count == 2
                        && offHere.Count == 3 && offHere.Single(r => r.IsCurrent).Label == HiddenName
                        && on.Count == 3 && on.Any(r => r.Label == HiddenName && !r.IsCurrent),
            $"(5) BuildSiblingRows を直に: 切 [{Labels(off)}]、切で今いる経路が隠し [{Labels(offHere)}]、入 [{Labels(on)}]");
    }

    // ---- 主張 6: ロックしたタブ (Review Focus 4) ----

    private static void CheckLocked(Rig rig)
    {
        var service = rig.Main.Service;
        var tabs = rig.Pane.Tabs.Select(t => t.Model).ToList();
        service.SetLocked(rig.Tab.Model, true);
        try
        {
            var menu = rig.Click(rig.Bar, Parent);
            rig.AwaitRows(rig.Vm);
            var item = ItemOf(menu, "ひな形");
            item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            rig.Settle();
            var added = rig.Pane.Tabs.Select(t => t.Model).Where(m => !tabs.Contains(m)).ToList();
            Isolation.Check(item is not null && added.Count == 1 && SamePath(added[0].IntendedPath, Path.Combine(rig.ParentDir, "ひな形"))
                            && SamePath(rig.Tab.Model.IntendedPath, rig.Home),
                $"(6) ロックしたタブで「ひな形」を選ぶ: 増えたタブ {added.Count} 枚 (期待 1)「{Path.GetFileName(added.FirstOrDefault()?.IntendedPath)}」、ロックしたタブの場所「{Path.GetFileName(rig.Tab.Model.IntendedPath)}」(期待 変わらない)");
            foreach (var t in added)
            {
                service.CloseTab(t);
            }
        }
        finally
        {
            rig.Bar.CloseSiblingMenu();
            service.SetLocked(rig.Tab.Model, false);
            service.ActivateTab(rig.Tab.Model);
            rig.Settle();
        }
    }

    // ---- 主張 7: 読み込みが遅いとき ----

    private static void CheckSlowRead(Rig rig)
    {
        var vm = rig.Vm;
        var dir = rig.ParentDir;
        var three = new FolderReadResult(true, new[] { Fake(dir, "2024年度"), Fake(dir, "2025年度"), Fake(dir, "2026年度") }, null, null);
        var changes = 0;
        void OnChanged(object? sender, EventArgs e) => changes++;
        rig.UsePendingRead(vm);
        try
        {
            var menu = rig.Click(rig.Bar, Parent);
            var loading = vm.SiblingRows;
            Isolation.Check(menu is not null && loading.Count == 1 && loading[0] is { Label: BreadcrumbViewModel.SiblingLoadingText, Path: null }
                            && menu.Items.Count == 1 && menu.Items[0] is MenuItem { IsEnabled: false },
                $"(7) 遅い読み込み: 行 [{Labels(loading)}] (期待「{BreadcrumbViewModel.SiblingLoadingText}」の 1 行で押せない)、メニューの行 {menu?.Items.Count}");
            vm.SiblingsChanged += OnChanged;
            rig.Pending?.SetResult(three);
            Ui.WaitUntil(() => vm.SiblingRows.Count == 3, Wait);
            Ui.Pump();
            Isolation.Check(menu is not null && ReferenceEquals(rig.Bar.OpenSiblingMenu, menu) && menu.Items.Count == 3 && changes == 1,
                $"(7) 結果を流す: 開いたままのメニューの行 {menu?.Items.Count} (期待 3)、SiblingsChanged {changes} 回 (期待 1)");
            vm.SiblingsChanged -= OnChanged;
            rig.Bar.CloseSiblingMenu();

            // 直しの 1 回目 F6 (a): 開く → 閉じる → 開き直す → 1 つ目の結果を流す → 行は「読み込み中…」のまま。2 つ目を流す → フォルダーの行
            rig.Click(rig.Bar, Parent);
            var first = rig.Pending;
            rig.Bar.CloseSiblingMenu();
            var reopened = rig.Click(rig.Bar, Parent);
            var second = rig.Pending;
            changes = 0;
            vm.SiblingsChanged += OnChanged;
            first?.TrySetResult(three);
            Ui.WaitFor(200);
            Isolation.Check(first is not null && !ReferenceEquals(first, second) && vm.SiblingRows is [{ Label: BreadcrumbViewModel.SiblingLoadingText }]
                            && changes == 0 && reopened is { Items.Count: 1 },
                $"(7) 開き直したあとに 1 つ目の結果が済む: 行 [{Labels(vm.SiblingRows)}] (期待「{BreadcrumbViewModel.SiblingLoadingText}」のまま)、SiblingsChanged {changes} 回 (期待 0)");
            second?.TrySetResult(three);
            Ui.WaitUntil(() => vm.SiblingRows.Count == 3, Wait);
            Ui.Pump();
            Isolation.Check(vm.SiblingRows.Count == 3 && changes == 1 && reopened is { Items.Count: 3 },
                $"(7) 2 つ目の結果を流す: 行 {vm.SiblingRows.Count} (期待 3)、SiblingsChanged {changes} 回 (期待 1)、メニューの行 {reopened?.Items.Count}");
            vm.SiblingsChanged -= OnChanged;
            rig.Bar.CloseSiblingMenu();

            // F6 (b): 段 A (「01_総務」) を開く → 段 B (「2026年度」) を開く → A の結果を流す → B のメニューは「読み込み中…」のまま
            rig.Click(rig.Bar, Parent);
            var forA = rig.Pending;
            var menuB = rig.Click(rig.Bar, "2026年度");
            forA?.TrySetResult(three);
            Ui.WaitFor(200);
            Isolation.Check(forA is not null && menuB is not null && ReferenceEquals(rig.Bar.OpenSiblingMenu, menuB) && vm.SiblingCrumb?.Label == "2026年度"
                            && vm.SiblingRows is [{ Label: BreadcrumbViewModel.SiblingLoadingText }] && menuB.Items.Count == 1,
                $"(7) 段 B を開いたあとに段 A の結果が済む: 段「{vm.SiblingCrumb?.Label}」、行 [{Labels(vm.SiblingRows)}] (期待「{BreadcrumbViewModel.SiblingLoadingText}」のまま)、B のメニューの行 {menuB?.Items.Count}");
            rig.Bar.CloseSiblingMenu();

            // 待たせたまま閉じる
            var c0 = rig.Cancels;
            rig.Click(rig.Bar, Parent);
            rig.Bar.CloseSiblingMenu();
            Isolation.Check(rig.Cancels == c0 + 1 && rig.Bar.OpenSiblingMenu is null && vm.SiblingCrumb is null,
                $"(7) 待たせたまま CloseSiblingMenu: 取り消し {rig.Cancels - c0} 回 (期待 1)、開いている印 {(rig.Bar.OpenSiblingMenu is null ? "なし" : "残る")}、段 {vm.SiblingCrumb?.Label ?? "なし"}");

            // 待たせたまま、ペインの別のタブへ替える
            c0 = rig.Cancels;
            rig.Click(rig.Bar, Parent);
            var other = rig.Pane.Tabs.First(t => !ReferenceEquals(t, rig.Tab));
            rig.Main.Service.ActivateTab(other.Model);
            rig.Settle();
            Isolation.Check(rig.Cancels == c0 + 1 && rig.Bar.OpenSiblingMenu is null && vm.SiblingCrumb is null,
                $"(7) 待たせたまま別のタブへ: 取り消し {rig.Cancels - c0} 回 (期待 1)、開いている印 {(rig.Bar.OpenSiblingMenu is null ? "なし" : "残る")}、段 {vm.SiblingCrumb?.Label ?? "なし"}");
            rig.Main.Service.ActivateTab(rig.Tab.Model);
            rig.Settle();

            // 待たせたまま、同じタブで別のフォルダーへ移る。取り消されたあとに結果を流しても、行は替わらない
            c0 = rig.Cancels;
            rig.Click(rig.Bar, Parent);
            var late = rig.Pending;
            rig.Main.Service.Navigate(rig.Tab.Model, Path.Combine(dir, "ひな形"));
            Ui.Pump();
            Isolation.Check(rig.Cancels == c0 + 1 && rig.Bar.OpenSiblingMenu is null && vm.SiblingCrumb is null,
                $"(7) 待たせたまま同じタブで別のフォルダーへ: 取り消し {rig.Cancels - c0} 回 (期待 1)、開いている印 {(rig.Bar.OpenSiblingMenu is null ? "なし" : "残る")}、段 {vm.SiblingCrumb?.Label ?? "なし"}");
            changes = 0;
            vm.SiblingsChanged += OnChanged;
            late?.TrySetResult(three);
            Ui.WaitFor(200);
            Isolation.Check(late is not null && vm.SiblingRows.Count == 0 && changes == 0,
                $"(7) 取り消されたあとに結果を流す: 行 {vm.SiblingRows.Count} (期待 0)、SiblingsChanged {changes} 回 (期待 0)");
            vm.SiblingsChanged -= OnChanged;
            rig.Navigate(rig.Tab, rig.Home);
        }
        finally
        {
            vm.SiblingsChanged -= OnChanged;
            rig.Bar.CloseSiblingMenu();
            vm.SiblingReadForHarness = null;
        }
    }

    // ---- 主張 8: 失敗・切断・0 個 ----

    private static void CheckNotices(Rig rig)
    {
        var vm = rig.Vm;
        var calls = 0;
        FolderReadResult answer = new(false, Array.Empty<(string, string, uint)>(), "IOException", 5);
        vm.SiblingReadForHarness = (_, _) =>
        {
            calls++;
            return Task.FromResult(answer);
        };
        var notices = HarnessDialogs.Instance.NotifyCalls + HarnessDialogs.Instance.ConfirmCalls;
        try
        {
            bool One(string text, ContextMenu? menu) =>
                vm.SiblingRows.Count == 1 && vm.SiblingRows[0] is { Path: null } r && r.Label == text && menu is { Items.Count: 1 } && menu.Items[0] is MenuItem { IsEnabled: false };

            var menu = rig.Click(rig.Bar, Parent);
            Ui.Pump();
            Isolation.Check(One(BreadcrumbViewModel.SiblingFailedText, menu) && HarnessDialogs.Instance.NotifyCalls + HarnessDialogs.Instance.ConfirmCalls == notices,
                $"(8) 失敗: 行 [{Labels(vm.SiblingRows)}] (期待「{BreadcrumbViewModel.SiblingFailedText}」の 1 行で押せない)、知らせの窓 {HarnessDialogs.Instance.NotifyCalls + HarnessDialogs.Instance.ConfirmCalls - notices} 回 (期待 0)");
            rig.Bar.CloseSiblingMenu();

            answer = new(true, Array.Empty<(string, string, uint)>(), null, null);
            menu = rig.Click(rig.Bar, Parent);
            Ui.Pump();
            Isolation.Check(One(BreadcrumbViewModel.SiblingEmptyText, menu),
                $"(8) 0 個: 行 [{Labels(vm.SiblingRows)}] (期待「{BreadcrumbViewModel.SiblingEmptyText}」の 1 行で押せない)");
            rig.Bar.CloseSiblingMenu();

            var before = calls;
            vm.IsDisconnected = true;
            menu = rig.Click(rig.Bar, Parent);
            Ui.Pump();
            Isolation.Check(One(BreadcrumbViewModel.SiblingDisconnectedText, menu) && calls == before,
                $"(8) 切断: 行 [{Labels(vm.SiblingRows)}] (期待「{BreadcrumbViewModel.SiblingDisconnectedText}」の 1 行で押せない)、読み込みが呼ばれた回数 {calls - before} (期待 0)");
            rig.Bar.CloseSiblingMenu();
        }
        finally
        {
            rig.Bar.CloseSiblingMenu();
            vm.SiblingReadForHarness = null;
            vm.Refresh();
        }
    }

    // ---- 主張 9: 400 個 (上限 300) と、行を作る時間 ----

    private static void CheckLimit()
    {
        const string dir = @"K:\架空";
        var folders = Enumerable.Range(1, 400).Select(i => Fake(dir, i.ToString("000", System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var more = BreadcrumbViewModel.SiblingMoreText(100);
        var late = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, "380"), false, 300);
        Isolation.Check(late.Count == 301 && late[0] is { Label: var m0, Path: null } && m0 == more && late[1].Label == "101" && late[^1].Label == "400"
                        && late.Single(r => r.IsCurrent).Label == "380",
            $"(9) 400 個で今いる経路が「380」: 行 {late.Count} (期待 301)、先頭「{late.FirstOrDefault()?.Label}」(期待「{more}」)、2 つ目「{(late.Count > 1 ? late[1].Label : "")}」(期待「101」)、末尾「{late.LastOrDefault()?.Label}」");
        var early = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, "010"), false, 300);
        Isolation.Check(early.Count == 301 && early[0].Label == "001" && early[^1] is { Label: var m1, Path: null } && m1 == more,
            $"(9) 今いる経路が「010」: 行 {early.Count} (期待 301)、先頭「{early.FirstOrDefault()?.Label}」(期待「001」)、末尾「{early.LastOrDefault()?.Label}」(期待「{more}」)");

        var times = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var rows = BreadcrumbViewModel.BuildSiblingRows(folders, Path.Combine(dir, "380"), false, 300);
            var items = BreadcrumbBar.SiblingMenuItems(rows, _ => { });
            sw.Stop();
            GC.KeepAlive(items);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        // 直しの 1 回目 F2: 10 万個 (名前は連番) でも行は上限の分だけ。時間は測るだけ
        var many = Enumerable.Range(1, 100_000).Select(i => Fake(dir, i.ToString("000000", System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var swMany = Stopwatch.StartNew();
        var manyRows = BreadcrumbViewModel.BuildSiblingRows(many, Path.Combine(dir, "099990"), false, 300);
        swMany.Stop();
        Console.WriteLine($"  measure sibling-rows-100k: {swMany.Elapsed.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} ms (10 万個から行を作る時間、1 回)");
        Isolation.Check(manyRows.Count <= 301 && manyRows.Count(r => r.IsCurrent) == 1,
            $"(9) 10 万個: 行 {manyRows.Count} (期待 301 以下)、今いる経路の行 {manyRows.Count(r => r.IsCurrent)} (期待 1)");

        times.Sort();
        Console.WriteLine($"  measure sibling-rows: {times[2].ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} ms (300 行を作る時間、5 回の中央の値。{string.Join(" / ", times.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))})");
    }

    // ---- 主張 10: スポットライトで、メニューを開いたペインが畳まれる (Review Focus 3) ----

    private static void CheckSpotlight(Rig rig)
    {
        var main = rig.Main;
        // ペインの行が見えなくなったときの取りやめ (R09 の既定はオフ。この主張の間だけ設定をオンにする)
        var savedPaneRows = AddressRows.SetPaneRows(main, rig.Session.Window, true);
        var meeting = main.Groups.Single(g => g.Name == Meeting);
        main.Service.ActivateGroup(meeting.Model);
        rig.Settle();
        var p1 = meeting.Panes[0];
        main.Guard(() => main.Service.ActivatePane(p1.Model));
        rig.Settle();
        // 見えなくなった行の取りやめ: ペインの中の行とその ViewModel (R09。窓の上の行は、スポットライトでも見え続ける)
        var bar = AddressRows.PaneBar(ViewOf(rig.Window, p1)!);
        var vm = AddressRows.PaneVm(p1.ActiveTab!);
        bar.FocusListRequestOverride = () => { };
        bar.SiblingMenuOpenOverride = rig.OnOpen;
        rig.UsePendingRead(vm);
        try
        {
            var menu = rig.Click(bar, Parent);
            main.ToggleSpotlight();
            rig.Settle();
            var stillOpen = bar.OpenSiblingMenu is not null;
            var c0 = rig.Cancels;
            rig.Keys.HandleKey(Key.D2, ModifierKeys.Control, ListOf(ViewOf(rig.Window, main.ActivePane!)!).ListControl, isRepeat: false);
            rig.Settle();
            Isolation.Check(menu is not null && main.IsSpotlight && ReferenceEquals(main.ActivePane, meeting.Panes[1]) && !bar.IsVisible
                            && bar.OpenSiblingMenu is null && rig.Cancels == c0 + 1,
                $"(10) スポットライトで Ctrl+2: ペイン 1 のバーが見える {bar.IsVisible} (期待 False)、開いている印 {(bar.OpenSiblingMenu is null ? "なし" : "残る")}、取り消し {rig.Cancels - c0} 回 (期待 1)。入れた直後は開いたまま ({stillOpen})");
        }
        finally
        {
            bar.CloseSiblingMenu();
            vm.SiblingReadForHarness = null;
            if (main.IsSpotlight)
            {
                main.ToggleSpotlight();
            }
            bar.SiblingMenuOpenOverride = null;
            bar.FocusListRequestOverride = null;
            main.Service.ActivateGroup(main.Groups.Single(g => g.Name == General).Model);
            AddressRows.SetPaneRows(main, rig.Session.Window, savedPaneRows);
            rig.Settle();
        }
    }

    // ---- 主張 11: 既存の動き (最後の段に「›」が無い、右クリックの振り分け) ----

    private static void CheckExisting(Rig rig)
    {
        var bar = rig.Bar;
        var vm = rig.Vm;
        var crumbs = vm.Crumbs;
        var last = crumbs[^1];
        var parent = crumbs[^2];
        var lastArea = Probe.Descendants<Border>(bar).FirstOrDefault(b => b.Name == "ChevronArea" && Equals(b.DataContext, last));
        Isolation.Check(lastArea is { Visibility: Visibility.Collapsed },
            $"(11) 最後の段「{last.Label}」の「›」の枠は Collapsed ({lastArea?.Visibility.ToString() ?? "枠が無い"})");
        var crumbButton = Probe.Descendants<Button>(bar).FirstOrDefault(b => b.Name == "CrumbButton" && Equals(b.DataContext, parent));
        var chevron = Probe.Descendants<Button>(bar).FirstOrDefault(b => b.Name == "ChevronButton" && Equals(b.DataContext, parent));
        var area = (DependencyObject)bar.FindName("AddressArea")!;
        var onCrumb = BreadcrumbBar.RoutesToAncestorMenu(crumbButton, vm);
        var onChevron = BreadcrumbBar.RoutesToAncestorMenu(chevron, vm);
        var onArea = BreadcrumbBar.RoutesToAncestorMenu(area, vm);
        Isolation.Check(crumbButton is not null && chevron is not null && onCrumb && !onChevron && !onArea,
            $"(11) 右クリックの振り分け: 親の段のボタン {onCrumb} (期待 True)、親の段の「›」{onChevron} (期待 False)、余白 {onArea} (期待 False)");
    }

    // ---- 主張 12: 絵 ----

    private static void Shoot(Rig rig)
    {
        var context = rig.Context;
        var menu = rig.Click(rig.Bar, Parent);
        rig.AwaitRows(rig.Vm);
        var rows = rig.Vm.SiblingRows;
        rig.Bar.CloseSiblingMenu();
        if (menu is not null)
        {
            context.WriteImage(RenderMenu(BreadcrumbBar.SiblingMenuItems(rows, _ => { })), "menu");
        }
        // 押せない行の色の見本 (知らせの行と、印の付いた行)
        var dir = rig.ParentDir;
        var sample = new List<SiblingRow>
        {
            new(BreadcrumbViewModel.SiblingMoreText(12), null, false),
            new("2025年度", Path.Combine(dir, "2025年度"), false),
            new("2026年度", Path.Combine(dir, "2026年度"), true),
            new("ひな形", Path.Combine(dir, "ひな形"), false),
        };
        context.WriteImage(RenderMenu(BreadcrumbBar.SiblingMenuItems(sample, _ => { })), "menu-notice");

        // 行の絵はペインの中の行 (R09 の既定はオフ。この 2 枚の間だけ設定をオンにする)
        var savedPaneRows = AddressRows.SetPaneRows(rig.Main, rig.Session.Window, true);
        rig.Settle();
        try
        {
            ShootRow(rig, "row");
            // 「›」のホバー: トリガーが入れるのと同じ FieldHover を塗りの部品に入れて描き、戻す (本物のマウスは使わない)
            // 絵はペインの中の行なので、ホバーもその行の「›」に入れる (R09)
            if (rig.Chevron(AddressRows.PaneBar(ViewOf(rig.Window, rig.Pane)!), Parent) is { } chevron && Probe.Descendants<Border>(chevron).FirstOrDefault(b => b.Name == "Bg") is { } fill)
            {
                fill.SetResourceReference(Border.BackgroundProperty, "Tnd.FieldHover");
                Ui.Pump();
                try
                {
                    ShootRow(rig, "row-hover");
                }
                finally
                {
                    fill.ClearValue(Border.BackgroundProperty);
                    Ui.Pump();
                }
            }
        }
        finally
        {
            AddressRows.SetPaneRows(rig.Main, rig.Session.Window, savedPaneRows);
            rig.Settle();
        }
    }

    /// <summary>アドレスの行を 2 倍で <c>sibling-menu-&lt;part&gt;-&lt;テーマ&gt;.png</c> に書く (この場面の窓)。</summary>
    private static void ShootRow(Rig rig, string part)
    {
        var window = rig.Window;
        if (!Isolation.CheckOffScreen(window, $"sibling-menu の {part} の絵の前"))
        {
            return;
        }
        var root = (FrameworkElement)window.Content;
        // ペインの中の行の絵 (R09)
        var row = AddressRows.PaneRow(ViewOf(window, rig.Pane)!);
        var at = row.TransformToAncestor(root).TransformBounds(new Rect(row.RenderSize));
        const double zoom = 2;
        Ui.Pump();
        var bmp = Ui.RenderWindowContent(window, zoom);
        var rect = new Int32Rect((int)Math.Round(at.X * zoom), (int)Math.Round(at.Y * zoom),
            Math.Min(bmp.PixelWidth - (int)Math.Round(at.X * zoom), (int)Math.Round(at.Width * zoom)), (int)Math.Round(at.Height * zoom));
        rig.Context.WriteImage(new CroppedBitmap(bmp, rect), part);
    }

    /// <summary>行を並べたメニュー (木につながない。開かない) を 2 倍で描く (<c>HelpShotsScene.RenderMenu</c> と同じ形。文字のフォントは製品のメニューと同じく明示する)。</summary>
    private static BitmapSource RenderMenu(IEnumerable<object> items)
    {
        const double zoom = 2;
        var menu = new ContextMenu();
        menu.SetResourceReference(Control.FontFamilyProperty, SystemFonts.MessageFontFamilyKey);
        menu.BeginInit();
        menu.EndInit();
        foreach (var item in items)
        {
            menu.Items.Add(item);
        }
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * zoom), (int)Math.Ceiling(menu.ActualHeight * zoom), 96 * zoom, 96 * zoom, PixelFormats.Pbgra32);
        bmp.Render(menu);
        return bmp;
    }

    /// <summary>場面の道具: 窓・バー・差し替え・控え。主張は場面のメソッドが行う (差し替えの中では控えるだけ)。</summary>
    private sealed class Rig
    {
        private Action<FileListView, string, UIElement>? _previousFallback;
        private Stopwatch? _sw;

        public Rig(SceneContext context, Session session, string parentDir)
        {
            Context = context;
            Session = session;
            ParentDir = parentDir;
            Home = Path.Combine(parentDir, "2026年度", "見積");
        }

        public SceneContext Context { get; }

        public Session Session { get; }

        public MainViewModel Main => Session.Main;

        public Window Window => Session.Window;

        public string ParentDir { get; }

        public string Home { get; }

        public PaneViewModel Pane { get; private set; } = null!;

        public TabViewModel Tab { get; private set; } = null!;

        public BreadcrumbViewModel Vm => Tab.Breadcrumb;

        public BreadcrumbBar Bar { get; private set; } = null!;

        public KeyBindingService Keys { get; private set; } = null!;

        /// <summary>開こうとした控え (置き場所と、作られたメニュー)。</summary>
        public List<(UIElement Anchor, ContextMenu Menu)> Opened { get; } = new();

        /// <summary>最後の押下から、開こうとするまでの時間。</summary>
        public TimeSpan? OpenedAfter { get; private set; }

        /// <summary>待たせている読み込み (<see cref="UsePendingRead"/>)。</summary>
        public TaskCompletionSource<FolderReadResult>? Pending { get; private set; }

        /// <summary>読み込みの取り消しの印が立った回数。</summary>
        public int Cancels { get; private set; }

        public bool Start()
        {
            _previousFallback = FileListView.HarnessFocusFallback;
            FileListView.HarnessFocusFallback = (_, _, _) => { };
            var registry = new CommandRegistry();
            TndFinder.App.App.RegisterTabCommands(registry);
            TndFinder.App.App.RegisterListCommands(registry);
            TndFinder.App.App.RegisterViewCommands(registry);
            // ペインの切り替え (製品では App の非公開の登録 RegisterSkeletonCommands。同じ中身。SpotlightScene と同じ)
            for (var n = 1; n <= 6; n++)
            {
                var number = n;
                registry.Register(CommandIds.Pane(number), c => c.Main.ActivatePaneNumber(number));
            }
            Keys = new KeyBindingService(Keymap.Default, registry);
            Keys.Attach(Window, Main);
            Settle();
            var group = Main.Groups.Single(g => g.Name == General);
            if (!Isolation.Check(ReferenceEquals(Main.ActiveGroup, group), "兄弟フォルダーのメニュー: 親タブ「総務」がアクティブ"))
            {
                return false;
            }
            Pane = group.Panes[0];
            Tab = Pane.Tabs[0];
            // アクティブなタブの行の働き: 窓の上の行 (R09。ViewModel は Tab.Breadcrumb)
            Bar = AddressRows.TopBar(Window);
            Bar.FocusListRequestOverride = () => { };
            Bar.SiblingMenuOpenOverride = OnOpen;
            var ok = Ui.WaitUntil(() => Vm.Crumbs.Count > 2 && SamePath(Vm.Crumbs[^1].Path, Home) && Chevron(Bar, Parent) is not null, 10_000);
            Ui.WaitFor(300);
            return Isolation.Check(ok && ReferenceEquals(Pane.ActiveTab, Tab),
                $"兄弟フォルダーのメニュー: タブが「見積」を表示し、「01_総務」の「›」が在る (段 {Vm.Crumbs.Count} 個、最後「{Vm.Crumbs.LastOrDefault()?.Label}」、「›」{Probe.Descendants<Button>(Bar).Count(b => b.Name == "ChevronButton")} 個)");
        }

        public void Stop()
        {
            if (Bar is not null)
            {
                Bar.CloseSiblingMenu();
                Bar.SiblingMenuOpenOverride = null;
                Bar.FocusListRequestOverride = null;
            }
            if (Tab is not null)
            {
                Vm.SiblingReadForHarness = null;
            }
            FileListView.HarnessFocusFallback = _previousFallback;
        }

        public void OnOpen(UIElement anchor, ContextMenu menu)
        {
            Opened.Add((anchor, menu));
            OpenedAfter ??= _sw?.Elapsed;
        }

        public void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(Main), 10_000);
            Ui.WaitFor(300);
        }

        public Button? Chevron(BreadcrumbBar bar, string label) =>
            Probe.Descendants<Button>(bar).FirstOrDefault(b => b.Name == "ChevronButton" && b.DataContext is Crumb c && c.Label == label);

        /// <summary>段の「›」を押す (<see cref="BreadcrumbBar.OnChevronClick"/> を、その「›」を sender にして直に呼ぶ)。開こうとしたら、そのメニュー。</summary>
        public ContextMenu? Click(BreadcrumbBar bar, string label)
        {
            if (Chevron(bar, label) is not { } chevron)
            {
                return null;
            }
            var before = Opened.Count;
            OpenedAfter = null;
            _sw = Stopwatch.StartNew();
            bar.OnChevronClick(chevron, new RoutedEventArgs(ButtonBase.ClickEvent, chevron));
            _sw.Stop();
            _sw = null;
            return Opened.Count > before ? Opened[^1].Menu : null;
        }

        /// <summary>読み込みが済む (「読み込み中…」でなくなる) まで待つ。</summary>
        public bool AwaitRows(BreadcrumbViewModel vm)
        {
            var ok = Ui.WaitUntil(() => vm.SiblingRows.Count > 0 && vm.SiblingRows[0].Label != BreadcrumbViewModel.SiblingLoadingText, Wait);
            Ui.Pump();
            return ok;
        }

        /// <summary>読み込みを、場面が終わらせるまで待たせる口に替える (取り消しの印に数えを付ける)。</summary>
        public void UsePendingRead(BreadcrumbViewModel vm) =>
            vm.SiblingReadForHarness = (_, ct) =>
            {
                ct.Register(() => Cancels++);
                Pending = new TaskCompletionSource<FolderReadResult>();
                return Pending.Task;
            };

        public void Navigate(TabViewModel tab, string path)
        {
            Main.Service.Navigate(tab.Model, path);
            Ui.WaitUntil(() => tab.Breadcrumb.Crumbs.Count > 0 && SamePath(tab.Breadcrumb.Crumbs[^1].Path, path) && Session.VisibleTabsSettled(Main), 10_000);
            Ui.WaitFor(300);
        }
    }
}
