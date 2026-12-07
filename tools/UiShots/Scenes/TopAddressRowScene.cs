using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// top-address-row (R09 Task 2、設計書 2026-12-03 の 5.1・5.3・5.6・8 章の 1・2・5・6・10b): 窓の上のアドレスの行。自分の窓を開き、
/// 設定「ペインごとのアドレス欄も出す」(<c>features.paneAddressRows</c>) をオンにして走らせる (既定に頼らない)。作業場は確認用のフォルダーの 2×2 と、親タブがもう 1 つ。
/// 主張: (1) 見た目 (場所・高さ・面・線なし・並び・左右の端のそろい。OS のタイトルバーの窓でも)、(2) アクティブなタブに付いて行く、(3) 相手が無いとき、
/// (4) 幅が狭いとき、(5) Alt+D・Ctrl+E は上の行へ、(6) 上の行とペインの行は別々の ViewModel、(7) 上の行の頼みはアクティブなペインの一覧へ。
/// フォーカスは差し込み口 (<see cref="FocusSeam.Fallback"/>、<see cref="FilterField.FocusBoxOverride"/>、<see cref="FileListView.FocusRequestOverride"/>) で控えるだけ。
/// </summary>
internal sealed class TopAddressRowScene : IScene
{
    private const string Estimate = "見積";
    private const string Minutes = "議事";

    public string Name => "top-address-row";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, configure: s => s.Features.PaneAddressRows = true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        // 設定は Session ごと。場面の終わりに戻す物は無い
        var previousFallback = FileListView.HarnessFocusFallback;
        try
        {
            Isolation.Check(main.Settings.Features.PaneAddressRows, "設定「ペインごとのアドレス欄も出す」をオンにして窓を作った");
            // 主張 2 の 1 つ目: 窓を作った直後 (何も操作しない)
            CheckFollows(session, "窓を作った直後");
            Step("(1) 見た目", () => CheckLook(context, session));
            Step("(2) 付いて行く", () => CheckFollowing(session));
            Step("(4) 幅が狭いとき", () => CheckNarrow(session));
            // KeyBindingService をつなぐ (5) より前に置く (つなぐと、ペインの切り替えで一覧へのフォーカスの頼みが別に積まれる)
            Step("(8) 離しを待つ戻し", () => CheckPendingReturn(session));
            // (5) でつなぐ KeyBindingService は、そのあとのペインの切り替え (作業場の置き換え) で一覧へフォーカスを頼む。その頼みは、ここから先だけ受けて捨てる
            // (本物のフォーカスは動かさない。SiblingMenuScene の Rig と同じ形。finally で戻す)
            FileListView.HarnessFocusFallback = (_, _, _) => { };
            Step("(5) キー", () => CheckKeys(session));
            Step("(6) 2 つの行", () => CheckTwoRows(session));
            Step("(7) 頼み", () => CheckRequests(session));
            Step("(3) 相手が無いとき", () => CheckNoTarget(context, session));
            context.Shoot(session.Window);
        }
        finally
        {
            FileListView.HarnessFocusFallback = previousFallback;
        }
        Step("(1) OS のタイトルバー", () => CheckClassicTitleBar(context));
    }

    /// <summary>主張のまとまり 1 つ。例外は、そのまとまりの FAIL にして、次のまとまりへ進む (どのまとまりが落ちたかを全部見るため)。</summary>
    private static void Step(string label, Action check)
    {
        try
        {
            check();
        }
        catch (Exception ex)
        {
            Isolation.Check(false, $"{label}: 例外 {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- 道具 ----

    private static bool SamePath(string? a, string? b) => a is not null && b is not null
        && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static void Settle(Session session)
    {
        Ui.WaitUntil(() => Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
    }

    private static PaneView ActiveView(Session session) => ViewOf(session.Window, session.Main.ActivePane!)!;

    private static bool IsInside(DependencyObject? element, DependencyObject root)
    {
        for (var d = element; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, root))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>主張 2 の中身: 上の行のパンくずと絞り込みの欄が、今のアクティブなタブの物。</summary>
    private static bool CheckFollows(Session session, string label)
    {
        var window = session.Window;
        var bar = AddressRows.TopBar(window);
        var filter = AddressRows.TopFilter(window);
        var tab = session.Main.ActivePane?.ActiveTab;
        var vm = bar.DataContext as BreadcrumbViewModel;
        var last = vm?.Crumbs.LastOrDefault()?.Path;
        var expectedFilter = tab?.List?.FilterText ?? "";
        return Isolation.Check(tab is not null && ReferenceEquals(vm, tab.Breadcrumb) && SamePath(last, tab.IntendedPath) && filter.Box.Text == expectedFilter,
            $"(2) {label}: 上の行は今のタブの物 (パンくずの ViewModel が今のタブの Breadcrumb {tab is not null && ReferenceEquals(vm, tab.Breadcrumb)}、" +
            $"最後の段「{last ?? "なし"}」= 今のタブの場所 {SamePath(last, tab?.IntendedPath)}、絞り込みの欄「{filter.Box.Text}」(期待「{expectedFilter}」))");
    }

    // ---- 主張 1: 見た目 ----

    private static void CheckLook(SceneContext context, Session session)
    {
        var window = session.Window;
        var main = session.Main;
        var root = (FrameworkElement)window.Content;
        var row = AddressRows.TopRow(window);
        var bar = AddressRows.TopBar(window);
        var filter = AddressRows.TopFilter(window);
        var toolbar = (FrameworkElement)window.FindName("ToolBarRow")!;
        var favorites = (FrameworkElement)window.FindName("FavoritesRow")!;
        var body = (FrameworkElement)window.FindName("Body")!;
        var start = (ToolBarView)window.FindName("ToolBar")!;
        var end = (ToolBarView)window.FindName("ToolBarEnd")!;
        var savedFavorites = main.Settings.Features.FavoritesBar;
        try
        {
            foreach (var favoritesOn in new[] { false, true })
            {
                main.Settings.Features.FavoritesBar = favoritesOn;
                window.ApplyBarSettings();
                Ui.WaitFor(300);
                var tag = favoritesOn ? "お気に入りバーあり" : "お気に入りバーなし";
                var top = Offset(row, root).Y;
                var bottom = top + row.ActualHeight;
                var toolbarBottom = Offset(toolbar, root).Y + toolbar.ActualHeight;
                var below = favoritesOn ? Offset(favorites, root).Y : Offset(body, root).Y;
                Isolation.Check(row.IsVisible && Math.Abs(top - toolbarBottom) < 0.01 && Math.Abs(bottom - below) < 0.01,
                    $"(1) {tag}: 上端 {top:0.##} = ツールバーの下端 {toolbarBottom:0.##}、下端 {bottom:0.##} = {(favoritesOn ? "お気に入りバー" : "本体")}の上端 {below:0.##} (見えている {row.IsVisible})");
                Isolation.Check(Math.Abs(row.ActualHeight - 36) < 0.01 && Math.Abs(row.ActualWidth - root.ActualWidth) < 0.01,
                    $"(1) {tag}: 高さ 36 ({row.ActualHeight:0.##})、幅 = ルートの幅 {root.ActualWidth:0.##} ({row.ActualWidth:0.##})");

                var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
                var bmp = Ui.RenderWindowContent(window, scale);
                var surface = ColorOf("Tnd.Surface");
                var area = (FrameworkElement)bar.FindName("AddressArea")!;
                var areaMid = Offset(area, row).X + area.ActualWidth / 2;
                var gapX = Offset(area, row).X + area.ActualWidth + 4;
                Isolation.Check(row is Border b && Is(b.Background, "Tnd.Surface") && b.BorderThickness == default,
                    $"(1) {tag}: 行の地は Tnd.Surface、枠なし");
                CheckPixel(bmp, Local(row, root, gapX, 18), surface, $"(1) {tag}: 行の地 (パンくずの欄と絞り込みの欄の間) = Surface");
                CheckPixel(bmp, Local(row, root, areaMid, 35.5), surface, $"(1) {tag}: 行の下の端の画素 = Surface (線が無い)");

                if (!favoritesOn)
                {
                    CheckOrder(window, root, bar, filter, start, end);
                    if (Isolation.CheckOffScreen(window, "top-address-row の絵の前"))
                    {
                        var zoomed = Ui.RenderWindowContent(window, 2);
                        context.WriteImage(new CroppedBitmap(zoomed, new Int32Rect(0, 0, zoomed.PixelWidth, Math.Min(zoomed.PixelHeight, 280))), "top");
                    }
                }
            }
        }
        finally
        {
            main.Settings.Features.FavoritesBar = savedFavorites;
            window.ApplyBarSettings();
            Ui.WaitFor(200);
        }
    }

    /// <summary>並び (戻る・進む・「+」・パンくずの欄・絞り込みの欄) と、左右の端のそろい (ツールバーの最初のボタンの左端、右端のボタンの右端)。</summary>
    private static void CheckOrder(Window window, FrameworkElement root, BreadcrumbBar bar, FilterField filter, ToolBarView start, ToolBarView end)
    {
        FrameworkElement Named(string name) => (FrameworkElement)bar.FindName(name)!;
        var parts = new (string Label, FrameworkElement Element)[]
        {
            ("戻る", Named("BackButton")), ("進む", Named("ForwardButton")), ("+", Named("NewButton")), ("パンくずの欄", Named("AddressArea")), ("絞り込みの欄", filter.FrameBorder),
        };
        var xs = parts.Select(p => Offset(p.Element, root).X).ToList();
        var ordered = xs.Zip(xs.Skip(1)).All(p => p.First < p.Second) && parts.All(p => p.Element.IsVisible);
        Isolation.Check(ordered, $"(1) 並び: {string.Join(" → ", parts.Select((p, i) => $"{p.Label} {xs[i]:0.#}{(p.Element.IsVisible ? "" : " (見えない)")}"))}");
        var startButtons = Descendants<Button>(start).Where(b => b.DataContext is ToolbarItemViewModel && b.IsVisible).ToList();
        var endButtons = Descendants<Button>(end).Where(b => b.DataContext is ToolbarItemViewModel && b.IsVisible).ToList();
        if (!Isolation.Check(startButtons.Count > 0 && endButtons.Count > 0, $"(1) ツールバーのボタンが見つかる (左 {startButtons.Count}、右 {endButtons.Count})"))
        {
            return;
        }
        var firstLeft = startButtons.Min(b => Offset(b, root).X);
        var lastRight = endButtons.Max(b => Offset(b, root).X + b.ActualWidth);
        var backLeft = xs[0];
        var frame = filter.FrameBorder;
        var filterRight = Offset(frame, root).X + frame.ActualWidth;
        Isolation.Check(Math.Abs(backLeft - firstLeft) <= 0.5 && Math.Abs(filterRight - lastRight) <= 0.5,
            $"(1) 左右の端: 戻るの左端 {backLeft:0.##} = ツールバーの最初のボタンの左端 {firstLeft:0.##}、絞り込みの欄の枠の右端 {filterRight:0.##} = 右端のボタンの右端 {lastRight:0.##} (0.5 以内)");
    }

    /// <summary>主張 1 の最後: OS のタイトルバーの窓でも、上の行はツールバーのすぐ下。</summary>
    private static void CheckClassicTitleBar(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, customTitleBar: false, configure: s => s.Features.PaneAddressRows = true);
        if (session is null)
        {
            return;
        }
        // 設定は Session ごと。場面の終わりに戻す物は無い
        Ui.WaitFor(300);
        var window = session.Window;
        var root = (FrameworkElement)window.Content;
        var row = AddressRows.TopRow(window);
        var toolbar = (FrameworkElement)window.FindName("ToolBarRow")!;
        var classic = (FrameworkElement)window.FindName("ClassicGroupRow")!;
        var top = Offset(row, root).Y;
        var toolbarBottom = Offset(toolbar, root).Y + toolbar.ActualHeight;
        Isolation.Check(classic.IsVisible && row.IsVisible && Math.Abs(top - toolbarBottom) < 0.01 && Math.Abs(row.ActualHeight - 36) < 0.01,
            $"(1) OS のタイトルバーの窓: 親タブの行が出ていて ({classic.IsVisible})、上の行の上端 {top:0.##} = ツールバーの下端 {toolbarBottom:0.##}、高さ {row.ActualHeight:0.##}");
    }

    // ---- 主張 2: 付いて行く ----

    private static void CheckFollowing(Session session)
    {
        var main = session.Main;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        var p1 = g1.Panes[0];
        var p2 = g1.Panes[1];
        p1.ActiveTab!.List!.FilterText = Estimate;
        p2.ActiveTab!.List!.FilterText = Minutes;
        Ui.WaitFor(200);
        CheckFollows(session, "絞り込みの文字を入れたあと");

        p2.ActivateCommand.Execute(null);
        Settle(session);
        CheckFollows(session, "ペイン 2 を押した (ActivateCommand)");

        p1.ActivateCommand.Execute(null);
        Settle(session);
        main.Service.ActivateTab(p1.Tabs[1].Model);
        Settle(session);
        CheckFollows(session, "ペイン 1 のタブを替えた");
        main.Service.ActivateTab(p1.Tabs[0].Model);
        Settle(session);
        CheckFollows(session, "ペイン 1 のタブを戻した");

        Switch(session, g2);
        CheckFollows(session, "親タブ 2 へ替えた");
        Switch(session, g1);
        CheckFollows(session, "親タブ 1 へ戻した");

        main.SwapActivePane(+1);
        Settle(session);
        CheckFollows(session, "ペインを入れ替えた (SwapActivePane +1)");
        main.SwapActivePane(-1);
        Settle(session);
        CheckFollows(session, "ペインを入れ替え戻した");

        main.ToggleSpotlight();
        Settle(session);
        // スポットライトの帯の区画は、ボタンの Command に ActivateCommand を結んでいる (MainWindow.xaml の PaneStripPartTemplate)。その同じコマンドを走らせる
        g1.Panes[1].ActivateCommand.Execute(null);
        Settle(session);
        Isolation.Check(main.IsSpotlight && ReferenceEquals(main.ActivePane, g1.Panes[1]), "(2) スポットライトの間に、ペイン 2 へ替えた");
        CheckFollows(session, "スポットライトでペインを替えた");
        main.ToggleSpotlight();
        Settle(session);
        main.ActivatePaneNumber(1);
        Settle(session);
        CheckFollows(session, "スポットライトを切ってペイン 1 へ");
    }

    // ---- 主張 4: 幅が狭いとき ----

    private static void CheckNarrow(Session session)
    {
        var window = session.Window;
        var root = (FrameworkElement)window.Content;
        var row = AddressRows.TopRow(window);
        var filter = AddressRows.TopFilter(window);
        var savedWidth = window.Width;
        try
        {
            foreach (var (width, narrow) in new[] { (500.0, true), (700.0, false) })
            {
                window.Width += width - root.ActualWidth;
                Ui.WaitFor(400);
                Isolation.CheckOffScreen(window, $"窓の幅を {width} にしたあと");
                Isolation.Check(row.ActualWidth < PaneView.FilterNarrowBelow == narrow && filter.IsNarrow == narrow
                        && Math.Abs(filter.FrameBorder.Width - (narrow ? FilterField.NarrowWidth : FilterField.NormalWidth)) < 0.01,
                    $"(4) 上の行の幅 {row.ActualWidth:0.##}: 狭い {filter.IsNarrow} (期待 {narrow})、絞り込みの欄の幅 {filter.FrameBorder.Width:0.##}");
            }
        }
        finally
        {
            window.Width = savedWidth;
            Ui.WaitFor(400);
            Isolation.CheckOffScreen(window, "窓の幅を戻したあと");
        }
    }

    // ---- 主張 5: キーは上の行へ ----

    private static void CheckKeys(Session session)
    {
        var window = session.Window;
        var main = session.Main;
        var keys = new KeyBindingService(Keymap.Default, main.Commands);
        keys.Attach(window, main);
        Settle(session);
        var pane = main.ActivePane!;
        var tab = pane.ActiveTab!;
        var view = ActiveView(session);
        var list = ListOf(view).ListControl;
        var row = AddressRows.TopRow(window);
        var topFilter = AddressRows.TopFilter(window);
        var paneFilter = AddressRows.PaneFilter(view);
        var savedFallback = FocusSeam.Fallback;
        var seam = new List<(string Kind, UIElement Target)>();
        var topCalls = 0;
        var paneCalls = 0;
        FocusSeam.Fallback = (kind, target) => seam.Add((kind, target));
        topFilter.FocusBoxOverride = _ => topCalls++;
        paneFilter.FocusBoxOverride = _ => paneCalls++;
        try
        {
            foreach (var (focusLabel, focused) in new (string, IInputElement)[] { ("一覧", list), ("上の行の絞り込みの欄", topFilter.Box) })
            {
                seam.Clear();
                var alt = keys.HandleKey(Key.D, ModifierKeys.Alt, focused, false);
                Ui.WaitFor(300);
                var edits = seam.Where(s => s.Kind == "breadcrumb-edit").ToList();
                Isolation.Check(alt && tab.Breadcrumb.IsEditing && !tab.PaneBreadcrumb.IsEditing,
                    $"(5) {focusLabel}で Alt+D: 処理 {alt}、上の行の編集 {tab.Breadcrumb.IsEditing} (期待 True)、ペインの行の編集 {tab.PaneBreadcrumb.IsEditing} (期待 False)");
                Isolation.Check(edits.Count == 1 && IsInside(edits[0].Target, row),
                    $"(5) {focusLabel}で Alt+D: 編集の欄へのフォーカスの頼み {edits.Count} 回 (期待 1)、宛先が上の行の中 {edits.Count == 1 && IsInside(edits[0].Target, row)}");
                tab.Breadcrumb.CancelEdit();
                tab.PaneBreadcrumb.CancelEdit();
                Ui.Pump();

                topCalls = paneCalls = 0;
                var box = topFilter.Box;
                var ctrlE = keys.HandleKey(Key.E, ModifierKeys.Control, focused, false);
                Ui.Pump();
                Isolation.Check(ctrlE && topCalls == 1 && paneCalls == 0 && box.SelectionLength == box.Text.Length,
                    $"(5) {focusLabel}で Ctrl+E: 処理 {ctrlE}、上の行の欄への頼み {topCalls} 回 (期待 1)、ペインの行の欄への頼み {paneCalls} 回 (期待 0)、全選択 ({box.SelectionStart}, {box.SelectionLength} / {box.Text.Length})");
            }

            // タブを替えると上の行の欄が付いて行き、古いタブの FocusFilter には反応しない (AddressRowChecks.CheckInteraction から移した)
            var listA = tab.List!;
            var other = pane.Tabs.First(t => !ReferenceEquals(t, tab));
            main.Service.ActivateTab(other.Model);
            Settle(session);
            var listB = other.List!;
            Isolation.Check(ReferenceEquals(topFilter.DataContext, listB) && topFilter.Box.Text == listB.FilterText,
                $"(5) タブを替えると、上の行の絞り込みの欄はそのタブの一覧につながる (文字「{topFilter.Box.Text}」)");
            topCalls = 0;
            listA.FocusFilter();
            Ui.Pump();
            var stale = topCalls;
            listB.FocusFilter();
            Ui.Pump();
            Isolation.Check(stale == 0 && topCalls == 1,
                $"(5) 前のタブの一覧の FocusFilter には反応しない ({stale} 回)、今のタブの一覧の FocusFilter には応える ({topCalls} 回)");
            main.Service.ActivateTab(tab.Model);
            Settle(session);
        }
        finally
        {
            FocusSeam.Fallback = savedFallback;
            topFilter.FocusBoxOverride = null;
            paneFilter.FocusBoxOverride = null;
            tab.Breadcrumb.CancelEdit();
            Ui.Pump();
        }
    }

    // ---- 主張 6: 2 つの行は別々 ----

    private static void CheckTwoRows(Session session)
    {
        var window = session.Window;
        var tab = session.Main.ActivePane!.ActiveTab!;
        var top = tab.Breadcrumb;
        var paneVm = tab.PaneBreadcrumb;
        if (!Isolation.Check(!ReferenceEquals(top, paneVm), "(6) 上の行とペインの行は別々の ViewModel (ReferenceEquals が false)"))
        {
            return;
        }
        var paneBar = AddressRows.PaneBar(ActiveView(session));
        Isolation.Check(ReferenceEquals(paneBar.DataContext, paneVm) && paneVm.IsPaneRow && !top.IsPaneRow,
            $"(6) ペインの行のバーは PaneBreadcrumb に結ばれる ({ReferenceEquals(paneBar.DataContext, paneVm)})、IsPaneRow はペインの行だけ ({paneVm.IsPaneRow} / {top.IsPaneRow})");
        var savedFallback = FocusSeam.Fallback;
        FocusSeam.Fallback = (_, _) => { };
        try
        {
            paneVm.BeginEdit();
            Ui.WaitFor(300);
            var topEdit = (FrameworkElement)AddressRows.TopBar(window).FindName("EditFrame")!;
            Isolation.Check(paneVm.IsEditing && !top.IsEditing && topEdit.Visibility != Visibility.Visible,
                $"(6) ペインの行で編集に入る: ペインの行 {paneVm.IsEditing}、上の行 {top.IsEditing} (期待 False)、上の行の編集の欄 {topEdit.Visibility}");
            paneVm.CancelEdit();
            Ui.Pump();
        }
        finally
        {
            FocusSeam.Fallback = savedFallback;
        }

        var start = tab.IntendedPath;
        if (!Isolation.Check(paneVm.Crumbs.Count >= 2, $"(6) 1 つ上の段が在る (段 {paneVm.Crumbs.Count} 個)"))
        {
            return;
        }
        var parent = paneVm.Crumbs[^2];
        paneVm.NavigateTo(parent);
        Ui.WaitUntil(() => SamePath(tab.IntendedPath, parent.Path), 5_000);
        Settle(session);
        Isolation.Check(SamePath(paneVm.Crumbs[^1].Path, parent.Path) && SamePath(top.Crumbs[^1].Path, parent.Path),
            $"(6) ペインの行で 1 つ上へ: 2 つの行の最後の段がどちらも新しい場所 (ペインの行「{paneVm.Crumbs[^1].Label}」、上の行「{top.Crumbs[^1].Label}」、期待「{parent.Label}」)");
        paneVm.GoBack();
        Ui.WaitUntil(() => SamePath(tab.IntendedPath, start), 5_000);
        Settle(session);
        Isolation.Check(top.CanGoBack == paneVm.CanGoBack && top.CanGoForward == paneVm.CanGoForward && paneVm.CanGoForward,
            $"(6) 続けて戻る: 戻れる {top.CanGoBack} / {paneVm.CanGoBack}、進める {top.CanGoForward} / {paneVm.CanGoForward} (2 つが同じ。進める)");

        var list = tab.List!;
        var saved = list.FilterText;
        list.FilterText = Estimate;
        Ui.Pump();
        var topText = AddressRows.TopFilter(window).Box.Text;
        var paneText = AddressRows.PaneFilter(ActiveView(session)).Box.Text;
        Isolation.Check(topText == Estimate && paneText == Estimate, $"(6) 絞り込みの文字は 2 つの欄に同じ物 (上の行「{topText}」、ペインの行「{paneText}」)");
        list.FilterText = saved;
        Ui.Pump();
    }

    // ---- 主張 7: 上の行の頼みは、アクティブなペインの一覧へ ----

    private static void CheckRequests(Session session)
    {
        var window = session.Window;
        var main = session.Main;
        var group = main.ActiveGroup!;
        var active = main.ActivePane!;
        var bar = AddressRows.TopBar(window);
        var topFilter = AddressRows.TopFilter(window);
        var requests = new List<(int Pane, string Kind)>();
        var lists = group.Panes.Select(p => ListOf(ViewOf(window, p)!)).ToList();
        for (var i = 0; i < lists.Count; i++)
        {
            var index = i;
            lists[i].FocusRequestOverride = (kind, _) => requests.Add((index, kind));
        }
        bar.NewItemFocusOverride = _ => { };
        var activeIndex = group.Panes.IndexOf(active);
        string Describe() => string.Join(", ", requests.Select(r => $"ペイン {r.Pane + 1}:{r.Kind}"));
        try
        {
            ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
            var opened = active.ActiveTab!.Breadcrumb.NewItem.IsOpen;
            OverlayChecks.RaiseKey(bar.NewItemNameInput, window, Keyboard.PreviewKeyDownEvent, Key.Escape);
            Ui.WaitFor(300);
            Isolation.Check(opened && requests.Count == 1 && requests[0].Pane == activeIndex,
                $"(7) 上の行の「+」を開いて Esc: 一覧へのフォーカスの頼みは、アクティブなペイン {activeIndex + 1} だけに 1 回 (開いた {opened}、頼み [{Describe()}])");

            requests.Clear();
            OverlayChecks.RaiseKey(topFilter.Box, window, Keyboard.PreviewKeyDownEvent, Key.Enter);
            Ui.WaitFor(300);
            Isolation.Check(requests.Count == 1 && requests[0].Pane == activeIndex,
                $"(7) 上の行の絞り込みの欄で Enter: 一覧へのフォーカスの頼みは、アクティブなペイン {activeIndex + 1} だけに 1 回 (頼み [{Describe()}])");
        }
        finally
        {
            foreach (var l in lists)
            {
                l.FocusRequestOverride = null;
            }
            bar.NewItemFocusOverride = null;
            active.ActiveTab?.Breadcrumb.NewItem.Close();
            Ui.WaitFor(200);
        }
    }

    // ---- 主張 8 (コントローラーの裁定 1): 離しを待つフォーカスの戻しは、上の行の相手が替わったら捨てる ----

    /// <summary>
    /// 上の行の「+」を、押したままの外側の押下で閉じる (重ね層は離しを待つ。OverlayGroupSwitchScene の型紙)。相手を替えずに離す → アクティブなペインの一覧が 1 回受ける (見張り)。
    /// もう 1 回閉じて、別のペインをアクティブにする → 待ちは捨てられ、離しを知らせても、どの一覧も受けない (設計書 5.2)。
    /// </summary>
    private static void CheckPendingReturn(Session session)
    {
        var window = session.Window;
        var main = session.Main;
        var host = OverlayChecks.Host(window);
        var group = main.ActiveGroup!;
        var first = main.ActivePane!;
        var other = group.Panes.First(p => !ReferenceEquals(p, first));
        var bar = AddressRows.TopBar(window);
        var requests = new List<(int Pane, string Kind)>();
        var lists = group.Panes.Select(p => ListOf(ViewOf(window, p)!)).ToList();
        for (var i = 0; i < lists.Count; i++)
        {
            var index = i;
            lists[i].FocusRequestOverride = (kind, _) => requests.Add((index, kind));
        }
        bar.NewItemFocusOverride = _ => { };
        string Describe() => string.Join(", ", requests.Select(r => $"ペイン {r.Pane + 1}:{r.Kind}"));
        var pressedBefore = OverlayHost.MouseButtonsPressedOverride;
        bool CloseWhilePressed()
        {
            ((Button)bar.FindName("NewButton")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
            var opened = host.IsOpen;
            OverlayHost.MouseButtonsPressedOverride = () => true;
            host.PressOutside();
            Ui.WaitFor(100);
            return opened && !host.IsOpen && host.IsWaitingForRelease;
        }
        try
        {
            // 見張り: 相手を替えずに離す → アクティブなペインの一覧が 1 回受ける
            var waiting = CloseWhilePressed();
            OverlayHost.MouseButtonsPressedOverride = () => false;
            requests.Clear();
            host.NotifyMouseReleased();
            Ui.WaitFor(300);
            var activeIndex = group.Panes.IndexOf(first);
            Isolation.Check(waiting && requests.Count == 1 && requests[0].Pane == activeIndex,
                $"(8) 上の行の「+」を押したままの外側の押下で閉じ (離しを待つ {waiting})、同じペインのまま離す: アクティブなペイン {activeIndex + 1} の一覧が 1 回受ける (頼み [{Describe()}])");

            // 相手を替える → 待ちを捨てる
            waiting = CloseWhilePressed();
            other.ActivateCommand.Execute(null);
            Settle(session);
            var stillWaiting = host.IsWaitingForRelease;
            OverlayHost.MouseButtonsPressedOverride = () => false;
            requests.Clear();
            host.NotifyMouseReleased();
            Ui.WaitFor(300);
            Isolation.Check(waiting && !stillWaiting && requests.Count == 0,
                $"(8) 押したままで閉じたあと、別のペインをアクティブにした: 待ち {waiting} → {stillWaiting} (期待 False)、離しのあとの一覧への頼み [{Describe()}] (期待 なし)");
        }
        finally
        {
            OverlayHost.MouseButtonsPressedOverride = pressedBefore;
            foreach (var l in lists)
            {
                l.FocusRequestOverride = null;
            }
            bar.NewItemFocusOverride = null;
            first.ActivateCommand.Execute(null);
            Settle(session);
        }
    }

    // ---- 主張 3: 相手が無いとき (作業場の置き換えの途中) ----

    private static void CheckNoTarget(SceneContext context, Session session)
    {
        var window = session.Window;
        var main = session.Main;
        var row = AddressRows.TopRow(window);
        var bar = AddressRows.TopBar(window);
        var filter = AddressRows.TopFilter(window);
        Button Named(string name) => (Button)bar.FindName(name)!;
        var crumbs = (ItemsControl)bar.FindName("CrumbItems")!;
        string? during = null;
        var seen = false;
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainViewModel.ActiveGroup) || main.ActiveGroup is not null || seen)
            {
                return;
            }
            seen = true;
            // 置き換えの途中 (ActiveGroup が null)。上の行だけを測る (ほかの所の配置は、まだ作り直しの前)
            row.Measure(new Size(row.ActualWidth, double.PositiveInfinity));
            var height = row.DesiredSize.Height;
            var ok = row.Visibility == Visibility.Visible && Math.Abs(height - 36) < 0.01 && bar.DataContext is null
                && !Named("BackButton").IsEnabled && !Named("ForwardButton").IsEnabled && !Named("NewButton").IsEnabled
                && crumbs.Items.Count == 0 && filter.Visibility != Visibility.Visible;
            during = $"{(ok ? "ok" : "NG")}: 行 {row.Visibility}、高さ {height:0.##}、パンくずの ViewModel {(bar.DataContext is null ? "なし" : "あり")}、" +
                     $"戻る {Named("BackButton").IsEnabled}・進む {Named("ForwardButton").IsEnabled}・「+」{Named("NewButton").IsEnabled} (期待 どれも False)、" +
                     $"段 {crumbs.Items.Count} 個、絞り込みの欄 {filter.Visibility}";
        }
        main.PropertyChanged += OnChanged;
        Exception? thrown = null;
        try
        {
            main.ReloadWorkspace(context.Fixture.Workspace(DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            thrown = ex;
        }
        finally
        {
            main.PropertyChanged -= OnChanged;
        }
        Settle(session);
        Isolation.Check(seen && during is not null && during.StartsWith("ok", StringComparison.Ordinal),
            $"(3) 作業場の置き換えの途中 (ActiveGroup が null): {during ?? "途中を見られなかった"}");
        Isolation.Check(thrown is null, $"(3) 置き換えで例外が出ない ({thrown?.GetType().Name ?? "なし"})");
        Isolation.Check(Math.Abs(row.ActualHeight - 36) < 0.01 && bar.IsEnabled, $"(3) 置き換えのあと: 高さ {row.ActualHeight:0.##}、押せる {bar.IsEnabled}");
        CheckFollows(session, "作業場を置き換えたあと");
    }
}
