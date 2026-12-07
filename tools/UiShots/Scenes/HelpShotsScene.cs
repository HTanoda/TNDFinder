using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Clipboard;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;
using TndFinder.Core.Undo;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// help-shots (ヘルプ メニュー 0.3.4 Task 4・5、設計書 2026-11-22 の 5.4): 「使い方」の 11 項目の絵を作る (0.4.0 で「検索の窓」の絵を、0.5.0 でスポットライトの絵 spotlight.png を、0.6.0 で兄弟フォルダーのメニューの絵 sibling-menu.png を足した)。名指ししたときだけ走る
/// (<see cref="SceneCatalog.OnDemand"/>)。ライトの回だけ、<c>--out</c> へ <c>src/TndFinder.App/Assets/Help/</c> と同じ名前の PNG を書く
/// (2 倍で撮り、192 DPI。窓の全体の絵のほかは、幅 720 DIP 以下に切り出す)。<c>Assets/Help/</c> へ写すのは人 (か、実装者) が行う。
/// 写る名前は、この場面が作業フォルダーの下に作る架空の木 (<c>…\本社\…\部内\共有\業務\2026年度</c>。窓の幅の上の行に一時フォルダーの段が見えない深さ。中身は <see cref="Fixture"/> と同じ名前) と、
/// 架空のドライブ (<see cref="BarFixture"/>)、検索の窓の行に出す架空のパス (<c>K:\…</c>。背後に開くだけで読みに行かない) だけ。ペインのタブをその木へ移して撮り、終わりに元の場所へ戻して、作った木を消す
/// (タブの名前とアドレスの行に、一時フォルダーの名前を写さないため。Task 5)。隠しファイルの表示は、撮る間だけ既定 (オフ) にする。
/// ツリーの「デスクトップ」の行は、確認用のフォルダーから読む (利用者のデスクトップは読まない。ツリーの追従は止める)。
/// メニューは開かずに、木につながないメニューに行を並べて描く (<see cref="HiddenPanesMenuScene"/> と同じ)。確認の窓・設定画面・取り込みの画面は、
/// 窓を出さずに中身の根を描く (<see cref="ConfirmChecks"/>、<see cref="BackgroundChecks"/> と同じ)。主張は隔離だけ (絵を作る場面)。
/// </summary>
/// <remarks>
/// <c>readme: true</c> で作ると readme-shots (README.html の絵。<c>docs/readme/</c> へ写すのは人)。
/// 架空の木・ドライブのボタン・後始末は help-shots と同じ物を使い、撮る物だけを <see cref="ReadmeShots"/> に替える。
/// </remarks>
internal sealed class HelpShotsScene(bool readme = false) : IScene
{
    private const double Zoom = 2;

    public string Name => readme ? "readme-shots" : "help-shots";

    public void Run(SceneContext context)
    {
        if (context.Theme != "light" || context.HighContrast)
        {
            Console.WriteLine($"  info {Name} はライトの回だけ絵を書く ({context.Theme}{(context.HighContrast ? "、ハイコントラスト" : "")} は何もしない)");
            return;
        }
        var main = context.Main;
        var window = context.Window;
        var service = main.Service;
        var pane = main.ActiveGroup!.Panes[0];
        var view = ViewOf(context, pane);
        var opened = new List<TabModel>();
        var moved = new List<(TabModel Tab, string Path)>();
        var tree = main.Tree;
        var followBefore = tree.FollowActiveTab;
        var maxRowsBefore = main.Settings.Tabs.MaxRows;
        var sideBefore = main.Settings.Tree.SideMode;
        var desktopBefore = tree.DesktopFolder;
        var showHiddenBefore = main.Settings.List.ShowHidden;
        var marks = main.Services!.CutMarks;
        var stampBefore = marks.StampOverride;
        var importBefore = main.Toolbar.OpenImportExport;
        var restoreBefore = main.Toolbar.OpenRestorePoints;
        var paletteWasRegistered = main.Commands.IsRegistered(CommandIds.PaletteTabs) || main.Commands.IsRegistered(CommandIds.PaletteCommands);
        var renamed = new List<(GroupModel Group, string Name)>();
        var added = new List<GroupModel>();
        var addedFavorites = new List<Favorite>();
        var group = main.ActiveGroup!.Model;
        // 架空の木: 作業フォルダー (TndFinder-UiShots-…) の下。末尾は「共有」「業務」「2026年度」。
        // 窓の幅の上の行 (R09) は段を多く出すので、一時フォルダーの段 (Local・Temp・作業フォルダー) が見えないように深くする
        var work = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "help-shots");
        var office = Path.Combine(work, "全社共通", "東京本部", "第二事業部", "企画推進室", "本社", "東日本支社","管理本部", "総務部", "業務課", "第一係", "部内", "共有", "業務");
        var year = Path.Combine(office, "2026年度");
        var paneRowsBefore = main.Settings.Features.PaneAddressRows;
        try
        {
            // ---- 準備: 架空の木を作り、1 つ目の親タブのタブをそこへ移す。隠しファイルの表示を既定 (オフ) にする ----
            // ペインの行は既定 (オフ) で撮る (共有の窓の設定に頼らない)。アドレスの行は、窓の上部の 1 行だけが写る
            AddressRows.SetPaneRows(main, window, false);
            Fixture.Create(year);
            var fixtureRoot = Path.TrimEndingDirectorySeparator(context.Fixture.Root);
            foreach (var p in main.ActiveGroup!.Panes)
            {
                foreach (var t in p.Tabs.ToList())
                {
                    var from = t.Model.IntendedPath ?? "";
                    if (from.Equals(fixtureRoot, StringComparison.OrdinalIgnoreCase)
                        || from.StartsWith(fixtureRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        moved.Add((t.Model, from));
                        service.Navigate(t.Model, year + from[fixtureRoot.Length..]);
                    }
                }
            }
            main.Settings.List.ShowHidden = false;
            main.ApplyShowHidden();

            // ---- 1. 画面の見かた: 窓の全体 (ドライブのボタンは架空の 7 つ) ----
            // ツールバーの検索のボタンを製品と同じ「使える」見た目で写すため、検索の窓のコマンドを登録して有効・無効を合わせ直す (場面 palette と同じ登録)
            if (!paletteWasRegistered)
            {
                TndFinder.App.App.RegisterPaletteCommands(main.Commands, window.ShowPalette);
                main.Toolbar.Refresh();
                Ui.Pump();
                Isolation.Check(main.Toolbar.Item(CommandIds.PaletteTabs).IsEnabled, "検索のボタンは使える (有効) で写す");
            }
            main.DriveBar.HarnessItems = BarFixture.DriveButtons(new IconProvider());
            main.DriveBar.Sync();
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(600);
            if (readme)
            {
                ReadmeShots(context, work, year, opened, renamed, added, addedFavorites);
                return;
            }
            Isolation.Check(main.ActiveGroup!.Panes.All(p => !AddressRows.PaneRow(ViewOf(context, p)).IsVisible),
                $"{Name}: ペインの中にアドレスの行が出ていない (設定「ペインごとのアドレス欄も出す」はオフ)");
            if (!CrumbsAreFake(context, work, "overview.png", Name) || Full(context) is not { } full)
            {
                return;
            }
            Save(context, full, "overview.png");

            // ---- 8. ネットワーク ドライブ: ツールバーのドライブのボタン (架空の 7 つ。接続・再接続中・切断中・未確認・割り当てない共有) ----
            var root = Root(context);
            var driveBar = (FrameworkElement)window.FindName("DriveBarView")!;
            var d = Offset(driveBar, root);
            Save(context, Crop(full, new Rect(d.X - 6, d.Y - 4, Math.Min(720, driveBar.ActualWidth + 12), driveBar.ActualHeight + 8)), "drive-dots.png");

            // ---- 2. 親タブと分割: タイトルバーの親タブの並び、ツールバーの「分割」のメニュー ----
            var groupBar = (FrameworkElement)window.FindName("GroupBarView")!;
            var titleBar = (FrameworkElement)window.FindName("TitleBar")!;
            var g = Offset(groupBar, root);
            Save(context, Crop(full, new Rect(0, 0, Math.Min(720, g.X + groupBar.ActualWidth + 12), titleBar.ActualHeight)), "groups.png");
            Save(context, RenderMenu(main.Toolbar.BuildSplitMenu().Select(MenuBuilder.ToMenuItem)), "split-menu.png");

            // ---- 2 の続き. スポットライト (0.5.0): 2 × 2 の親タブで入れて、ペインの帯と全面のペインを窓の全体で写す。写したら切る ----
            // 架空の木は深いので (上の準備)、上の行に見える段は架空の名前だけ。写す前に確かめる
            Isolation.Check(!main.IsSpotlight && main.ActiveGroup!.Panes.Count >= 2, $"help-shots: スポットライトは切れていて、親タブのペインは 2 つ以上 ({main.ActiveGroup!.Panes.Count})");
            main.ToggleSpotlight();
            main.Toolbar.Refresh();
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(400);
            Isolation.Check(main.IsSpotlight && main.ShowsPaneStrip, $"help-shots: スポットライトが入り、ペインの帯が出る (IsSpotlight {main.IsSpotlight}、ShowsPaneStrip {main.ShowsPaneStrip})");
            if (CrumbsAreFake(context, work, "spotlight.png", Name) && Full(context) is { } spot)
            {
                Save(context, spot, "spotlight.png");
            }
            main.ToggleSpotlight();
            main.Toolbar.Refresh();
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);

            // ---- 9. 取り込みと復元: 設定 ▾ のメニュー (ハーネスでは口が差し込まれていないので、行を出すための何もしない口を一時に入れる) ----
            main.Toolbar.OpenImportExport ??= () => { };
            main.Toolbar.OpenRestorePoints ??= () => { };
            Save(context, RenderMenu(main.Toolbar.BuildSettingsMenu().Select(MenuBuilder.ToMenuItem)), "settings-menu.png");
            main.Toolbar.OpenImportExport = importBefore;
            main.Toolbar.OpenRestorePoints = restoreBefore;

            // ---- 5. 一覧: サイズでグループ化し、真ん中の「極小」の見出しを畳む (畳んだ見出しと開いた見出しが並んで写る) / 絞り込み ----
            // 種類のグループ化は使わない: 見出しの名前が、この PC に入っているアプリの種類の名前 (シェルが返す実在の名前) になるため。
            // 更新日時も使わない: 確認用のフォルダーの日付は固定なので、今日の日付しだいで見出しが 1 つになる。サイズの見出しの名前は Core の固定の文字
            var list = pane.ActiveTab!.List!;
            list.SetGroupBy(ListingColumns.Size);
            Ui.WaitFor(400);
            var headers = list.Rows.OfType<GroupHeaderRow>().ToList();
            Console.WriteLine($"  info サイズの見出し: {string.Join(" / ", headers.Select(h => $"{h.Title} {h.Count}"))}");
            if ((headers.FirstOrDefault(h => h.Key == "size.tiny") ?? headers.FirstOrDefault()) is { } fold && headers.Count > 1)
            {
                list.ToggleGroup(fold.Key);
            }
            Ui.WaitFor(400);
            if (Full(context) is not { } grouped)
            {
                return;
            }
            var card = Card(view);
            var c = Offset(card, root);
            Save(context, Crop(grouped, new Rect(c.X - 4, c.Y - 4, Math.Min(720, card.ActualWidth + 8), Math.Min(card.ActualHeight + 8, 420))), "list-groups.png");
            list.SetGroupBy(null);
            Ui.WaitFor(300);
            // 絞り込みの欄は窓の上部の行の右端 (R09)。欄と絞り込んだ一覧を幅 720 の中に入れるため、右上のペインをアクティブにして絞り込み、
            // 上の行の上端から、そのペインのカードの上端 + 200 までを、カードの左端から窓の右端まで切る (タブの漏斗の印も写る)
            var filterPane = main.ActiveGroup!.Panes
                .OrderBy(p => Offset(Card(ViewOf(context, p)), root).Y).ThenByDescending(p => Offset(Card(ViewOf(context, p)), root).X).First();
            service.ActivatePane(filterPane.Model);
            Ui.WaitFor(300);
            var filterList = filterPane.ActiveTab!.List!;
            filterList.FilterText = "*.xlsx";
            Ui.WaitFor(500);
            var topRow = AddressRows.TopRow(window);
            var fCard = Card(ViewOf(context, filterPane));
            var fc = Offset(fCard, root);
            var rowTop = Offset(topRow, root).Y;
            if (!CrumbsAreFake(context, work, "list-filter.png", Name) || Full(context) is not { } filtered)
            {
                return;
            }
            Save(context, Crop(filtered, new Rect(fc.X - 4, rowTop, Math.Min(720, root.ActualWidth - fc.X + 4), fc.Y + 200 - rowTop)), "list-filter.png");
            filterList.FilterText = "";
            service.ActivatePane(pane.Model);
            Ui.WaitFor(300);

            // ---- 5 の続き. 兄弟フォルダーのメニュー (0.6.0): 「業務」の「›」のメニュー。製品と同じ行づくり (BuildSiblingRows → SiblingMenuItems) に架空の 4 つを渡し、開かずに描く ----
            Save(context, SiblingMenu(), "sibling-menu.png");

            // ---- 6. ファイルの操作: 切り取った 2 つの項目が薄い一覧 (クリップボードに触れない: 開かずに読む値を差し替えて印を付ける。CutDimScene と同じ) ----
            // 絵の切り出しに入る下の 2 行 (readme.md・メモ.txt) を切り取る
            var cutNames = new[] { "readme.md", "メモ.txt" };
            var cutPaths = list.Items.Where(i => cutNames.Contains(i.Name)).Select(i => i.ParsingName).ToArray();
            marks.StampOverride = () => new ClipboardStamp(101, 0x5150, true, true);
            marks.On(ClipboardEvent.CutSucceeded, 100, cutPaths);
            Ui.WaitFor(400);
            Console.WriteLine($"  info 切り取りの印: {string.Join(" / ", list.Items.Where(i => i.IsCut).Select(i => i.Name))}");
            if (Full(context) is not { } cut)
            {
                return;
            }
            Save(context, Crop(cut, new Rect(c.X - 4, c.Y - 4, Math.Min(720, card.ActualWidth + 8), Math.Min(card.ActualHeight + 8, 420))), "cut-dim.png");
            marks.On(ClipboardEvent.Emptied);
            marks.StampOverride = stampBefore;
            Ui.WaitFor(300);

            // ---- 6・7. 削除の確認の窓 / 戻せない操作の知らせの窓 (窓を出さずに中身の根を描く。名前は架空の木の物、フォルダーは架空のドライブ) ----
            var prompt = DeletePrompt.Build(cutNames.Select(n => new DeleteTarget(n, false, 0)).ToArray(), recyclable: true)!;
            Save(context, RenderDialog(ConfirmRequest.ForDelete(prompt, null) with { Folder = @"K:\業務\2026年度" }), "confirm-delete.png");
            Save(context, RenderDialog(new ConfirmRequest(UndoText.MarkerNotice(UndoRecord.MarkerOf(MarkerReason.ShellPaste))) { CancelLabel = null }),
                "undo-notice.png");

            // ---- 10. 困ったとき: 設定画面の「キー」の頁 / 9. 取り込みの画面の始めの頁 ----
            var settingsVm = BackgroundChecks.SettingsViewModel(context, main, window);
            var settingsWindow = BackgroundChecks.SettingsWindow(context, settingsVm);
            try
            {
                settingsVm.SelectedCategory = settingsVm.Category("キー");
                var settingsRoot = BackgroundChecks.ContentOf(settingsWindow);
                Save(context, BackgroundChecks.RenderDetached(settingsRoot, settingsWindow.Background, 720, 440, Zoom), "settings-keys.png");
            }
            finally
            {
                settingsWindow.Close();
                settingsVm.Detach();
            }
            var import = new ImportService(main, null!, null!, null!, () => Keymap.Default, SystemClock.Instance, context.Log, _ => { });
            var wizard = new ImportWizard(new ImportWizardViewModel(import, ImportWizardMode.Manage, work));
            try
            {
                Isolation.Check(new System.Windows.Interop.WindowInteropHelper(wizard).Handle == IntPtr.Zero && !wizard.IsVisible,
                    "help-shots: 取り込みの画面の窓は HWND を持たず、表示していない");
                var wizardRoot = BackgroundChecks.ContentOf(wizard);
                // 表示しない窓には窓のスタイルが当たらず、文字の色が既定の黒になる (BackgroundScenes と同じく Text1 にしてから描く)
                wizardRoot.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, ThemeService.Text1Key);
                Save(context, BackgroundChecks.RenderDetached(wizardRoot, wizard.Background, BackgroundChecks.WizardWidth, 300, Zoom), "import-wizard.png");
            }
            finally
            {
                wizard.Close();
            }

            // ---- 3. タブ: ピン留め・ロック・ふつうのタブ / 入りきらないタブの「他 N」(既定の 3 行のまま) ----
            TabModel Open(string name)
            {
                var path = Path.Combine(office, name);
                Directory.CreateDirectory(path);
                var t = service.OpenTab(pane.Model, path, activate: false);
                opened.Add(t);
                return t;
            }
            var pinned = Open("企画_01");
            service.SetPinned(pinned, true);
            var locked = Open("報告_02");
            service.SetLocked(locked, true);
            Open("資料_03");
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(400);
            if (Full(context) is not { } tabs)
            {
                return;
            }
            var strip = StripOf(view);
            var s = Offset(strip, root);
            Save(context, Crop(tabs, new Rect(s.X - 4, s.Y - 4, Math.Min(720, strip.ActualWidth + 8), strip.ActualHeight + 8)), "tabs.png");

            for (var i = 4; i <= 30; i++)
            {
                Open($"資料_{i:00}");
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(500);
            if (Full(context) is not { } more)
            {
                return;
            }
            Console.WriteLine($"  info タブの列の最大の行数 {main.Settings.Tabs.MaxRows} (既定のまま)、タブ {pane.Tabs.Count} 個");
            Save(context, Crop(more, new Rect(s.X - 4, s.Y - 4, Math.Min(720, strip.ActualWidth + 8), strip.ActualHeight + 8)), "tabs-more.png");

            // ---- 3 の次. 検索の窓 ----
            if (!PaletteShot(context, opened, margin: 8))
            {
                return;
            }

            // ---- 4. 左ペイン: ツリー (「デスクトップ」の行は確認用のフォルダーから読む。追従は止める) / お気に入り ----
            var side = (FrameworkElement)window.FindName("SidePane")!;
            window.SetSideMode(TreeSettings.SideModeFavorites);
            Ui.WaitFor(300);
            if (Full(context) is not { } favorites)
            {
                return;
            }
            var sAt = Offset(side, root);
            Save(context, Crop(favorites, new Rect(sAt.X, sAt.Y, side.ActualWidth + 4, 150)), "sidebar-favorites.png");

            tree.FollowActiveTab = false;
            tree.DesktopNode.IsExpanded = false;
            tree.DesktopListingForHarness = context.Fixture.Root;
            tree.SetDesktopFolderForHarness(context.Fixture.Root);
            tree.Refresh(tree.DesktopNode);
            window.SetSideMode(TreeSettings.SideModeTree);
            Ui.WaitFor(300);
            tree.DesktopNode.IsExpanded = true;
            Ui.WaitUntil(() => tree.DesktopNode.Children.Any(n => n.Name == "02_文書"), 5_000);
            if (tree.DesktopNode.Children.FirstOrDefault(n => n.Name == "02_文書") is { } documents)
            {
                documents.IsExpanded = true;
                Ui.WaitUntil(() => documents.Children.Any(n => n.Name == "作業中"), 5_000);
            }
            Ui.WaitFor(400);
            if (Full(context) is not { } treeShot)
            {
                return;
            }
            // 下の端はツリーの「お気に入り」の行まで (その下のドライブの行は、この PC の本物のボリュームの名前が出るので写さない)
            var favRow = SidebarChecks.Container(context, tree.FavoritesNode);
            var bottom = Offset(favRow, root).Y + favRow.ActualHeight + 6;
            Save(context, Crop(treeShot, new Rect(sAt.X, sAt.Y, side.ActualWidth + 4, bottom - sAt.Y)), "sidebar-tree.png");
        }
        finally
        {
            // 後始末は 1 つずつ包む: 1 つが投げても、残り (隠しファイルの表示の戻し、作った木の削除) を走らせる
            Cleanup("ツリーと左ペインを戻す", () =>
            {
                tree.DesktopNode.IsExpanded = false;
                tree.DesktopListingForHarness = null;
                tree.SetDesktopFolderForHarness(desktopBefore);
                tree.Refresh(tree.DesktopNode);
                window.SetSideMode(sideBefore);
                tree.FollowActiveTab = followBefore;
            });
            Cleanup("スポットライトを切る", () =>
            {
                if (main.IsSpotlight)
                {
                    main.ToggleSpotlight();
                    main.Toolbar.Refresh();
                }
            });
            Cleanup("タブの行の数を戻す", () =>
            {
                main.Settings.Tabs.MaxRows = maxRowsBefore;
                StripOf(view).ApplyTabSettings();
            });
            Cleanup("親タブの選びとお気に入りを戻す", () =>
            {
                service.ActivateGroup(group);
                foreach (var f in addedFavorites)
                {
                    service.RemoveFavorite(f);
                }
            });
            Cleanup("開いたタブを閉じる", () =>
            {
                foreach (var t in opened)
                {
                    service.SetLocked(t, false);
                    service.SetPinned(t, false);
                    service.CloseTab(t);
                }
            });
            Cleanup("親タブを戻す", () =>
            {
                foreach (var g in added)
                {
                    service.RemoveGroup(g);
                }
                foreach (var (g, name) in renamed)
                {
                    service.RenameGroup(g, name);
                }
            });
            Cleanup("絞り込みとグループ化とアクティブなペインを戻す", () =>
            {
                if (pane.ActiveTab?.List is { } list)
                {
                    list.SetGroupBy(null);
                }
                foreach (var p in main.ActiveGroup?.Panes ?? [])
                {
                    if (p.ActiveTab?.List is { } l)
                    {
                        l.FilterText = "";
                    }
                }
                service.ActivatePane(pane.Model);
            });
            Cleanup("ペインごとのアドレスの行の設定を戻す", () => AddressRows.SetPaneRows(main, window, paneRowsBefore));
            Cleanup("切り取りの印と設定 ▾ の口を戻す", () =>
            {
                main.Toolbar.OpenImportExport = importBefore;
                main.Toolbar.OpenRestorePoints = restoreBefore;
                marks.On(ClipboardEvent.Emptied);
                marks.StampOverride = stampBefore;
            });
            Cleanup("検索の窓のコマンドを戻す", () =>
            {
                if (!paletteWasRegistered)
                {
                    // 登録簿には外す口が無いので、「実行できない」に置き換える (未登録と同じく CanRun は false、Run は何もしない)
                    main.Commands.Register(CommandIds.PaletteTabs, _ => { }, _ => false);
                    main.Commands.Register(CommandIds.PaletteCommands, _ => { }, _ => false);
                    main.Toolbar.Refresh();
                }
            });
            Cleanup("タブを元の場所へ戻す", () =>
            {
                foreach (var (t, path) in moved)
                {
                    service.Navigate(t, path);
                }
            });
            Cleanup("隠しファイルの表示を戻す", () =>
            {
                main.Settings.List.ShowHidden = showHiddenBefore;
                main.ApplyShowHidden();
            });
            Cleanup("ドライブのボタンを戻す", () =>
            {
                main.DriveBar.HarnessItems = null;
                main.DriveBar.Sync();
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
                Ui.WaitFor(300);
            });
            Cleanup("作った木を消す", () => DeleteWork(context, work));
        }
    }

    /// <summary>「業務」の「›」の兄弟フォルダーのメニュー (0.6.0)。製品と同じ行づくり (BuildSiblingRows → SiblingMenuItems) に架空の 4 つを渡し、開かずに描く。</summary>
    private static BitmapSource SiblingMenu()
    {
        var dir = (uint)FileAttributes.Directory;
        var siblings = new[] { "2024年度", "2025年度", "2026年度", "ひな形" }.Select(n => (n, @"K:\業務\" + n, dir)).ToList();
        var rows = BreadcrumbViewModel.BuildSiblingRows(siblings, @"K:\業務\2026年度", showHidden: false, BreadcrumbViewModel.MaxSiblingRows);
        Isolation.Check(rows.Count == 4 && rows.Count(r => r.IsCurrent) == 1 && rows[2] is { Label: "2026年度", IsCurrent: true },
            $"兄弟フォルダーのメニューの行は架空の 4 つで、「2026年度」に印 ([{string.Join(" / ", rows.Select(r => r.Label + (r.IsCurrent ? "(今)" : "")))}])");
        return RenderMenu(BreadcrumbBar.SiblingMenuItems(rows, _ => { }));
    }

    /// <summary>
    /// readme-shots: README.html の絵。架空の仕事の名前の親タブ 4 つに、ペインごとに違う中身の架空のフォルダーとタブを開いて撮る
    /// (hero = 左 1 + 右 2 の「会議の準備」、resume = 2 × 2 の「見積と発注」。残りは 2 × 2 の窓から切り出す)。
    /// 窓の全体か、アドレスの行を写す絵は、見えているパンくずの段が架空の木の名前だけであることを確かめてから書く。
    /// </summary>
    private void ReadmeShots(SceneContext context, string work, string year,
        List<TabModel> opened, List<(GroupModel, string)> renamed, List<GroupModel> added, List<Favorite> favorites)
    {
        var main = context.Main;
        var service = main.Service;
        var root = Root(context);
        string[] names = ["見積と発注", "月次の報告", "会議の準備", "来期の予算"];
        for (var i = 0; i < names.Length; i++)
        {
            if (i < main.Groups.Count)
            {
                renamed.Add((main.Groups[i].Model, main.Groups[i].Model.Name));
                service.RenameGroup(main.Groups[i].Model, names[i]);
            }
            else
            {
                added.Add(service.AddGroup(names[i]));
            }
        }
        var first = main.ActiveGroup!;
        var panes = first.Panes;
        if (!Isolation.Check(panes.Count == 4 && added.Count >= 1, $"{Name}: 1 つ目の親タブは 2 × 2 で、親タブを足した ({panes.Count} ペイン、足した {added.Count})"))
        {
            return;
        }
        // 架空の中身。更新日時は固定にして、撮り直しても同じ絵にする
        var stamp = new DateTime(2026, 11, 2, 9, 12, 0, DateTimeKind.Local);
        string Folder(string path, string[] folders, string[] files)
        {
            Directory.CreateDirectory(path);
            foreach (var f in files)
            {
                File.WriteAllBytes(Path.Combine(path, f), new byte[2048]);
                File.SetLastWriteTime(Path.Combine(path, f), stamp = stamp.AddMinutes(197));
            }
            foreach (var f in folders)
            {
                Directory.CreateDirectory(Path.Combine(path, f)).LastWriteTime = stamp = stamp.AddMinutes(263);
            }
            Directory.SetLastWriteTime(path, stamp = stamp.AddMinutes(41));
            return path;
        }
        void Tabs(PaneModel into, params string[] tabs)
        {
            foreach (var n in tabs)
            {
                opened.Add(service.OpenTab(into, Folder(Path.Combine(year, n), [], []), activate: false));
            }
        }
        void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(600);
        }
        bool CrumbsAreFake(string what) => HelpShotsScene.CrumbsAreFake(context, work, what, Name);
        BitmapSource Overlay(BitmapSource full, Rect area, BitmapSource menu, Point at)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(Crop(full, area), new Rect(0, 0, area.Width, area.Height));
                dc.DrawImage(menu, new Rect(at.X - area.X, at.Y - area.Y, menu.Width, menu.Height));
            }
            var shot = new RenderTargetBitmap((int)Math.Round(area.Width * Zoom), (int)Math.Round(area.Height * Zoom), 96 * Zoom, 96 * Zoom, PixelFormats.Pbgra32);
            shot.Render(visual);
            return shot;
        }

        foreach (var (name, folder) in new[] { ("会議資料", "03_会議資料"), ("写真", "04_写真"), ("アーカイブ", "アーカイブ") })
        {
            if (service.AddFavorite(name, Path.Combine(year, folder)) is { } f)
            {
                favorites.Add(f);
            }
        }

        // ---- resume.png: 2 × 2 の「見積と発注」。下の 2 つのペインは、上と違う中身のフォルダーへ移す ----
        var estimate = Folder(Path.Combine(year, "見積_ABC商事"), ["図面", "旧版"],
            ["見積書_第1版.xlsx", "見積書_第2版.xlsx", "仕様の確認.docx", "打合せメモ.txt", "納期の一覧.csv", "発注書_控え.pdf"]);
        var photos = Folder(Path.Combine(year, "現場の記録"), ["着工前", "施工中", "完成"],
            ["写真の一覧.xlsx", "立会いの記録.docx", "配置図.png", "進み具合.pptx"]);
        service.Navigate(panes[2].ActiveTab!.Model, estimate);
        service.Navigate(panes[3].ActiveTab!.Model, photos);
        Tabs(panes[0].Model, "見積書_提出分", "発注書");
        Tabs(panes[1].Model, "議事録", "報告書");
        Tabs(panes[2].Model, "請求書", "納品書", "契約");
        Tabs(panes[3].Model, "写真", "図面");
        Settle();
        if (!CrumbsAreFake("resume.png") || Full(context) is not { } full)
        {
            return;
        }
        Save(context, full, "resume.png");

        // ---- タイトルバーの親タブ / ドライブのボタン / お気に入り (resume.png と同じ窓から切り出す) ----
        var groupBar = (FrameworkElement)context.Window.FindName("GroupBarView")!;
        var titleBar = (FrameworkElement)context.Window.FindName("TitleBar")!;
        var plus = Descendants<Button>(groupBar).First(b => b.Name == "AddGroupButton");
        Save(context, Crop(full, new Rect(0, 0, Offset(plus, root).X + plus.ActualWidth + 12, titleBar.ActualHeight)), "groups.png");
        var driveBar = (FrameworkElement)context.Window.FindName("DriveBarView")!;
        var drives = Descendants<Button>(driveBar).Where(b => b.Name == "DriveButton" && b.IsVisible).ToList();
        var d0 = Offset(drives[0], root);
        var d1 = Offset(drives[^1], root);
        Save(context, Crop(full, new Rect(d0.X - 8, d0.Y - 8, d1.X + drives[^1].ActualWidth - d0.X + 16, drives[0].ActualHeight + 14)), "drive-dots.png");
        var side = (FrameworkElement)context.Window.FindName("SidePane")!;
        var sAt = Offset(side, root);
        Save(context, Crop(full, new Rect(sAt.X, sAt.Y, side.ActualWidth, 220)), "sidebar-favorites.png");

        // ---- 分割のメニュー: ツールバーの「分割」の下に、開かずに描いたメニューを重ねる ----
        var split = Descendants<Button>(root).FirstOrDefault(b => b.Name == "ItemButton" && b.DataContext is ToolbarItemViewModel { Key: ToolbarViewModel.SplitKey });
        if (!Isolation.Check(split is not null, $"{Name}: ツールバーに「分割」のボタンが見える"))
        {
            return;
        }
        var splitMenu = RenderMenu(main.Toolbar.BuildSplitMenu().Select(MenuBuilder.ToMenuItem));
        var sp = Offset(split!, root);
        var splitAt = new Point(sp.X, sp.Y + split!.ActualHeight);
        Save(context, Overlay(full, new Rect(0, titleBar.ActualHeight, 424, splitAt.Y + splitMenu.Height + 20 - titleBar.ActualHeight), splitMenu, splitAt), "split-menu.png");

        // ---- アドレスの行 + 「›」のメニュー。窓の上部の行 (R09) の「›」。メニューは製品と同じく、押した「›」の下に左端をそろえて置く (PlacementMode.Bottom)。
        // 上の行の幅いっぱいを、行の上端からメニューの下まで切る ----
        var bar = AddressRows.TopBar(context.Window);
        var chevron = Descendants<Button>(bar).FirstOrDefault(b => b.Name == "ChevronButton" && b.IsVisible && b.DataContext is Crumb { Label: "業務" });
        if (!Isolation.Check(ReferenceEquals(main.ActivePane, panes[0]) && chevron is not null, $"{Name}: 左上のペインがアクティブで、上の行のパンくずに「業務」の「›」が見える"))
        {
            return;
        }
        var menu = SiblingMenu();
        var ch = Offset(chevron!, root);
        var menuAt = new Point(ch.X, ch.Y + chevron!.ActualHeight);
        var topRow = AddressRows.TopRow(context.Window);
        var top = Offset(topRow, root).Y;
        Save(context, Overlay(full, new Rect(0, top, topRow.ActualWidth, menuAt.Y + menu.Height + 10 - top), menu, menuAt), "breadcrumb-siblings.png");

        // ---- 検索の窓 (背後の窓は写さない) ----
        PaletteShot(context, opened, margin: -1);

        // ---- スポットライト: 帯と一覧の上のほうだけを写す (架空の木は深いので、上の行に見える段は架空の名前だけ。help-shots と同じ) ----
        main.ToggleSpotlight();
        main.Toolbar.Refresh();
        Settle();
        if (CrumbsAreFake("spotlight.png") && Full(context) is { } spot)
        {
            Save(context, Crop(spot, new Rect(0, 0, 1280, 424)), "spotlight.png");
        }
        main.ToggleSpotlight();
        main.Toolbar.Refresh();
        Settle();

        // ---- hero.png: 左 1 + 右 2 の「会議の準備」 ----
        var meeting = added[0];
        service.ChangeLayout(meeting, SplitKind.Left1Right2);
        service.ActivateGroup(meeting);
        Settle();
        var agenda = Folder(Path.Combine(year, "定例会議"), ["2026_04", "2026_05", "2026_06", "2026_07", "2026_08", "2026_09", "2026_10", "2026_11"],
            ["議題の一覧.xlsx", "議事録_第1回.docx", "議事録_第2回.docx", "議事録_第3回.docx", "出席者.csv", "進行のメモ.txt", "説明資料.pptx", "配布資料.pdf", "会場の図.png"]);
        var budget = Folder(Path.Combine(year, "来期の計画"), ["部門別"], ["予算案.xlsx", "計画の骨子.docx", "工程表.xlsx", "説明用の図.png", "前期との比較.pptx"]);
        var minutes = Folder(Path.Combine(year, "配布用"), ["印刷済み", "確認中"], ["次第.docx", "資料1_実績.pdf", "資料2_計画.pdf", "資料3_課題.pdf", "座席の表.xlsx"]);
        var into = main.ActiveGroup!.Panes;
        foreach (var (p, path) in into.Zip([agenda, budget, minutes]))
        {
            service.Navigate(p.ActiveTab!.Model, path);
        }
        Tabs(into[0].Model, "議事録", "出席の連絡");
        Tabs(into[1].Model, "図面", "見積書_提出分");
        Tabs(into[2].Model, "報告書", "写真");
        service.ActivatePane(into[0].Model);
        Settle();
        if (CrumbsAreFake("hero.png") && Full(context) is { } hero)
        {
            Save(context, hero, "hero.png");
        }
        service.ActivateGroup(first.Model);
        Settle();

        // ---- タブが多いとき: ピン留め、ロック、「他 N」 ----
        for (var i = 1; i <= 24; i++)
        {
            var label = i == 1 ? "企画_01" : i == 2 ? "報告_02" : $"資料_{i:00}";
            Tabs(panes[0].Model, label);
            if (i <= 2)
            {
                (i == 1 ? (Action<TabModel, bool>)service.SetPinned : service.SetLocked)(opened[^1], true);
            }
        }
        Settle();
        if (Full(context) is { } many)
        {
            var strip = StripOf(ViewOf(context, panes[0]));
            Save(context, Crop(many, Rect.Inflate(new Rect(Offset(strip, root), strip.RenderSize), -3, -3)), "tabs-more.png");
        }
    }

    /// <summary>
    /// 検索の窓の絵 palette.png: 「見積 控え」でタブを探している所 (0.4.0。設計書 2026-11-23 の 6 章)。
    /// 行の下の段はパスの全部なので、行に出すタブは架空のパス (K:\…) で、背後に開く (アクティブにしない = 読みに行かない)。
    /// 語は、確認用のフォルダーのタブ (一時フォルダーのパス。「20261106_【ABC】見積」を含む) に当たらない「控え」を含める。
    /// </summary>
    /// <returns>描けたか (窓が画面外に無ければ false)。</returns>
    private static bool PaletteShot(SceneContext context, List<TabModel> opened, double margin)
    {
        var main = context.Main;
        var window = context.Window;
        void OpenFake(PaneViewModel into, string path) => opened.Add(main.Service.OpenTab(into.Model, path, activate: false));
        var active = main.ActiveGroup!;
        OpenFake(active.Panes[1], @"K:\業務\営業\見積_控え");
        OpenFake(active.Panes[2], @"K:\業務\見積\ミツモリ_控え");
        OpenFake(main.Groups.First(gr => !ReferenceEquals(gr, active)).Panes[0], @"K:\共通\見積_控え");
        Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(300);
        var paletteView = window.PaletteContent;
        var palette = window.Palette;
        paletteView.FocusInputOverride = _ => { };
        try
        {
            window.ShowPalette("");
            Ui.WaitFor(300);
            palette.Text = "見積 控え";
            window.UpdateLayout();
            Ui.WaitFor(400);
            var rows = palette.Rows;
            Console.WriteLine($"  info 検索の窓の行: {string.Join(" / ", rows.Select(r => $"{r.Name} ({r.Place})"))}、{palette.CountText}");
            Isolation.Check(rows.Count == 3 && rows.All(r => r.Detail.StartsWith(@"K:\", StringComparison.Ordinal) && !ReferenceEquals(r.Tab, main.ActivePane?.ActiveTab)),
                $"help-shots: 検索の窓の行は架空のパスのタブ 3 つだけ ({rows.Count} 行。今いるタブと一時フォルダーのタブは出ない)");
            if (Full(context) is not { } search)
            {
                return false;
            }
            var at = Offset(paletteView, Root(context));
            Save(context, Crop(search, new Rect(at.X - margin, at.Y - margin, Math.Min(720, paletteView.ActualWidth + (2 * margin)), paletteView.ActualHeight + (2 * margin))), "palette.png");
            return true;
        }
        finally
        {
            palette.Dismiss();
            OverlayChecks.Host(window).Close(paletteView);
            paletteView.FocusInputOverride = null;
        }
    }

    /// <summary>
    /// 絵に写るパンくずの確かめ (R09): 窓の上部の行のパンくずが 1 段以上見えていて、それと、見えているペインの行 (設定で出ていれば) の段の全部が、
    /// 架空の木 (<paramref name="work"/> の下の、見えているペインの今のタブの道) の名前だけか。
    /// </summary>
    private static bool CrumbsAreFake(SceneContext context, string work, string what, string scene)
    {
        var main = context.Main;
        var shown = main.IsSpotlight ? [main.ActivePane!] : main.ActiveGroup!.Panes.ToList();
        var top = VisibleCrumbs(AddressRows.TopBar(context.Window));
        var inPanes = shown.SelectMany(p => VisibleCrumbs(ViewOf(context, p))).ToList();
        var fake = shown.SelectMany(p => Path.GetRelativePath(work, p.ActiveTab!.Model.IntendedPath).Split(Path.DirectorySeparatorChar)).ToHashSet();
        var real = top.Concat(inPanes).Where(t => !fake.Contains(t)).ToList();
        return Isolation.Check(top.Count > 0 && real.Count == 0,
            $"{scene}: {what} のパンくずに見える段は架空の名前だけ (上の行 [{string.Join(" / ", top)}]、ペインの行 [{string.Join(" / ", inPanes)}]、架空でない段 {real.Count} 個)");
    }

    /// <summary>パンくず (ペインの表示か、窓の上部の行) で見えている段 (先頭側の隠した段を除く) の文字。行が出ていなければ空。</summary>
    private static List<string> VisibleCrumbs(FrameworkElement view)
    {
        var panel = Descendants<BreadcrumbPanel>(view).FirstOrDefault(p => p.IsVisible);
        if (panel is null)
        {
            return new List<string>();
        }
        return panel.Children.Cast<UIElement>().Skip(panel.HiddenCount)
            .SelectMany(c => Descendants<TextBlock>(c).Where(t => t.Name == "CrumbText").Select(t => t.Text))
            .ToList();
    }

    /// <summary>後始末の 1 つ。投げたら FAIL の行にして、次の後始末へ進む (飲み込まずに記録する)。</summary>
    private static void Cleanup(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Isolation.Check(false, $"help-shots の後始末「{what}」が失敗した ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>場面が作った架空の木を消す (作業フォルダーの中・確認用のフォルダーの外であることを確かめてから)。消せなければ 1 行知らせる (作業フォルダーごと、終わりに消える)。</summary>
    private static void DeleteWork(SceneContext context, string work)
    {
        if (!Directory.Exists(work))
        {
            return;
        }
        if (!ConfirmChecks.IsInHarnessWorkFolder(context, work, out var detail))
        {
            Isolation.Check(false, $"help-shots: 作った木を消す前の確かめ ({detail})");
            return;
        }
        try
        {
            Directory.Delete(work, recursive: true);
            Isolation.Check(!Directory.Exists(work), "help-shots: 場面が作ったフォルダー (help-shots) を消した");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"  info help-shots: 作ったフォルダーを消せませんでした ({ex.GetType().Name})。作業フォルダーごと、走りの終わりに消えます");
        }
    }

    /// <summary>窓の中身を 2 倍 (192 DPI) で描く。書く前に窓が画面外にあることを確かめ直す (落ちたら null)。</summary>
    private static RenderTargetBitmap? Full(SceneContext context)
    {
        if (!Isolation.CheckOffScreen(context.Window, "help-shots の絵を描く前"))
        {
            return null;
        }
        Ui.Pump();
        return Ui.RenderWindowContent(context.Window, Zoom);
    }

    /// <summary>DIP の矩形で切り出す (絵の外へはみ出す分は切り詰める)。DPI は元のまま (192)。</summary>
    private static BitmapSource Crop(BitmapSource bmp, Rect dip)
    {
        var x = Math.Max(0, (int)Math.Round(dip.X * Zoom));
        var y = Math.Max(0, (int)Math.Round(dip.Y * Zoom));
        var w = Math.Min(bmp.PixelWidth - x, (int)Math.Round(dip.Width * Zoom));
        var h = Math.Min(bmp.PixelHeight - y, (int)Math.Round(dip.Height * Zoom));
        return new CroppedBitmap(bmp, new Int32Rect(x, y, w, h));
    }

    /// <summary>行を並べたメニュー (木につながない。開かない) を 2 倍で描く。</summary>
    private static BitmapSource RenderMenu(IEnumerable<object> items)
    {
        var menu = new ContextMenu();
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
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * Zoom), (int)Math.Ceiling(menu.ActualHeight * Zoom), 96 * Zoom, 96 * Zoom, PixelFormats.Pbgra32);
        bmp.Render(menu);
        return bmp;
    }

    /// <summary>確認・知らせの窓 (HWND を持たせず、表示しない) の中身の根を外して、2 倍で描く (<see cref="ConfirmChecks.Shoot"/> と同じ並べ方)。</summary>
    private static BitmapSource RenderDialog(ConfirmRequest request)
    {
        var dialog = new ConfirmDialog(request);
        try
        {
            Isolation.Check(new System.Windows.Interop.WindowInteropHelper(dialog).Handle == IntPtr.Zero && !dialog.IsVisible,
                "help-shots: 確認の窓は HWND を持たず、表示していない");
            var root = dialog.Root;
            dialog.Content = null;
            root.Measure(new Size(ConfirmChecks.ContentWidth, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, ConfirmChecks.ContentWidth, root.DesiredSize.Height));
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Round(root.ActualWidth * Zoom), (int)Math.Round(root.ActualHeight * Zoom), 96 * Zoom, 96 * Zoom, PixelFormats.Pbgra32);
            bmp.Render(root);
            return bmp;
        }
        finally
        {
            dialog.Close();
        }
    }

    private static void Save(SceneContext context, BitmapSource bmp, string name)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(Path.Combine(context.OutDir, name)))
        {
            enc.Save(fs);
        }
        Console.WriteLine($"  shot  {name} ({bmp.PixelWidth}x{bmp.PixelHeight}、{bmp.DpiX:0} DPI、元の大きさ {bmp.Width:0} × {bmp.Height:0})");
    }
}
