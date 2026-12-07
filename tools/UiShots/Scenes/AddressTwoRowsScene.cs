using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// address-two-rows (R09 Task 4、設計書 2026-12-03 の 5.3・5.4・8 章の 3・6、計画の Review Focus 2・4): 設定「ペインごとのアドレス欄も出す」をオンにして、
/// 上の行とペインの行が同じタブを出すとき・行の結び付く相手が替わるときの決まりを見る。自分の窓を開く (作業場は確認用のフォルダーの 2×2 と、親タブがもう 1 つ)。
/// 主張: (1) 替わるときの取りやめ、(2) メニューを開いたまま替えると、メニューが閉じ、前のタブへの操作が走らない、(3) 編集と候補は行ごと、
/// (4) 「+」の箱は同時に 1 つ、(5) 「履歴から選ぶ」は上の行の 1 つ、(6) タブが閉じる・移る、(7) 見えなくなる行は自分の編集だけを取りやめる。
/// <b>本物のメニューは開かない</b>: 4 つのメニューは <see cref="BreadcrumbBar.MenuOpenOverride"/>、兄弟フォルダーは <see cref="BreadcrumbBar.SiblingMenuOpenOverride"/> で受けて控えるだけ。
/// 候補の一覧の Popup は、画面外の窓でも利用者の画面に出うるので、束縛を外して出さない (候補の有無は、その Popup が結ぶ ViewModel の IsSuggestionsOpen で見る)。
/// フォーカスは差し込み口で控えるだけ (<see cref="FocusSeam.Fallback"/>、<see cref="FileListView.HarnessFocusFallback"/>、<see cref="BreadcrumbBar.NewItemFocusOverride"/>)。
/// </summary>
internal sealed class AddressTwoRowsScene : IScene
{
    public string Name => "address-two-rows";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, configure: s => s.Features.PaneAddressRows = true);
        if (session is null)
        {
            return;
        }
        // 設定は Session ごと。場面の終わりに戻す物は無い
        var previousFallback = FileListView.HarnessFocusFallback;
        var previousSeam = FocusSeam.Fallback;
        var previousPressed = OverlayHost.MouseButtonsPressedOverride;
        var previousActive = OverlayHost.WindowActiveOverride;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        OverlayHost.MouseButtonsPressedOverride = () => false;
        OverlayHost.WindowActiveOverride = () => true;
        var rig = new Rig(context, session);
        try
        {
            Isolation.Check(session.Main.Settings.Features.PaneAddressRows && session.Main.ActiveGroup!.Panes.Count == 4 && session.Main.Groups.Count >= 2,
                $"設定「ペインごとのアドレス欄も出す」をオンにして、2×2 の窓を作った (ペイン {session.Main.ActiveGroup!.Panes.Count}、親タブ {session.Main.Groups.Count})");
            Step("(3) 編集は行ごと", rig.CheckEditPerRow);
            Step("(4) 「+」の箱は同時に 1 つ", rig.CheckOneBox);
            Step("(5) 「履歴から選ぶ」は上の行の 1 つ", rig.CheckChooseFromHistory);
            Step("(2) メニューを開いたまま替える", rig.CheckMenus);
            Step("(7) 見えなくなる行", rig.CheckHiddenRow);
            Step("(6) タブが閉じる・移る", rig.CheckCloseAndMove);
            Step("(8) 片方の行の移動が、もう片方の編集を取りやめる", rig.CheckNavigationCancelsOtherEdit);
            // 作業場を置き換えるので最後
            Step("(1) 替わるときの取りやめ", rig.CheckCancelOnRebind);
            Isolation.CheckOffScreen(session.Window, "address-two-rows の終わり");
        }
        finally
        {
            rig.Dispose();
            FileListView.HarnessFocusFallback = previousFallback;
            FocusSeam.Fallback = previousSeam;
            OverlayHost.MouseButtonsPressedOverride = previousPressed;
            OverlayHost.WindowActiveOverride = previousActive;
        }
    }

    /// <summary>主張のまとまり 1 つ。例外は、そのまとまりの FAIL にして、次のまとまりへ進む。</summary>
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

    private sealed class Rig : IDisposable
    {
        private readonly SceneContext _context;
        private readonly Session _session;
        private readonly TndFinder.App.MainWindow _window;
        private readonly MainViewModel _main;
        private readonly KeyBindingService _keys;
        private readonly OverlayHost _host;
        // 差し込み口の控え (口の中では控えるだけ。主張は外で)
        private readonly List<(BreadcrumbBar Bar, ContextMenu Menu)> _opened = new();
        private readonly List<UIElement> _editTargets = new();
        private readonly List<BreadcrumbBar> _hooked = new();

        public Rig(SceneContext context, Session session)
        {
            _context = context;
            _session = session;
            _window = session.Window;
            _main = session.Main;
            _host = OverlayChecks.Host(_window);
            FocusSeam.Fallback = (kind, target) =>
            {
                if (kind == "breadcrumb-edit")
                {
                    _editTargets.Add(target);
                }
            };
            Hook(Top);
            _keys = new KeyBindingService(Keymap.Default, _main.Commands);
            _keys.Attach(_window, _main);
            _keys.TopAddressRow = AddressRows.TopRow(_window);
            _keys.FocusedElementSource = () => null;
            Settle();
        }

        public void Dispose()
        {
            foreach (var bar in _hooked)
            {
                bar.MenuOpenOverride = null;
                bar.SiblingMenuOpenOverride = null;
                bar.NewItemFocusOverride = null;
                bar.FocusListRequestOverride = null;
                if (bar.DataContext is BreadcrumbViewModel vm)
                {
                    vm.CancelEdit();
                    vm.NewItem.Close();
                }
                Ui.Pump();
                var popup = (Popup)bar.FindName("SuggestPopup")!;
                popup.ClearValue(Popup.IsOpenProperty);
                popup.SetBinding(Popup.IsOpenProperty, new Binding(nameof(BreadcrumbViewModel.IsSuggestionsOpen)) { Mode = BindingMode.OneWay });
            }
            _main.Services?.UseFileOpsForHarness(null);
        }

        private BreadcrumbBar Top => AddressRows.TopBar(_window);

        private GroupViewModel Group => _main.ActiveGroup!;

        private PaneView View(PaneViewModel pane) => ViewOf(_window, pane)!;

        /// <summary>バーの差し込み口を付ける (メニューは控えるだけ、フォーカスは捨てる、候補の Popup は出さない)。同じバーには 1 回。</summary>
        private BreadcrumbBar Hook(BreadcrumbBar bar)
        {
            if (_hooked.Contains(bar))
            {
                return bar;
            }
            _hooked.Add(bar);
            bar.MenuOpenOverride = (_, menu) => _opened.Add((bar, menu));
            bar.SiblingMenuOpenOverride = (_, menu) => _opened.Add((bar, menu));
            bar.NewItemFocusOverride = _ => { };
            bar.FocusListRequestOverride = () => { };
            var popup = (Popup)bar.FindName("SuggestPopup")!;
            BindingOperations.ClearBinding(popup, Popup.IsOpenProperty);
            popup.IsOpen = false;
            return bar;
        }

        private BreadcrumbBar PaneBar(PaneViewModel pane) => Hook(AddressRows.PaneBar(View(pane)));

        private void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.WaitFor(300);
        }

        private void Activate(PaneViewModel pane)
        {
            pane.ActivateCommand.Execute(null);
            Settle();
        }

        private static bool SamePath(string? a, string? b) => a is not null && b is not null
            && string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        private static bool EditShown(BreadcrumbBar bar) => ((FrameworkElement)bar.FindName("EditFrame")!).IsVisible;

        private static Button Named(BreadcrumbBar bar, string name) => (Button)bar.FindName(name)!;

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

        private void PressPlus(BreadcrumbBar bar)
        {
            Named(bar, "NewButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Ui.WaitFor(300);
        }

        private UIElement ListControl(PaneViewModel pane) => ListOf(View(pane)).ListControl;

        // ---- 主張 3: 編集は行ごと (見張り。Task 2 で通る) ----

        public void CheckEditPerRow()
        {
            var pane = Group.Panes[0];
            Activate(pane);
            var tab = pane.ActiveTab!;
            var top = Top;
            var paneBar = PaneBar(pane);
            var prefix = tab.Model.IntendedPath![..^1];
            try
            {
                _keys.HandleKey(Key.D, ModifierKeys.Alt, ListControl(pane), false);
                Ui.WaitFor(300);
                Isolation.Check(tab.Breadcrumb.IsEditing && !tab.PaneBreadcrumb.IsEditing && EditShown(top) && !EditShown(paneBar),
                    $"(3) Alt+D: 編集の欄が見えるのは上の行だけ (上の行 {EditShown(top)}、ペインの行 {EditShown(paneBar)}。編集中 {tab.Breadcrumb.IsEditing} / {tab.PaneBreadcrumb.IsEditing})");
                tab.Breadcrumb.EditText = prefix;
                Ui.WaitFor(500);
                Isolation.Check(tab.Breadcrumb.IsSuggestionsOpen && !tab.PaneBreadcrumb.IsSuggestionsOpen,
                    $"(3) 上の行で頭の文字を打つ: 候補が開くのは上の行だけ (上の行 {tab.Breadcrumb.IsSuggestionsOpen}、ペインの行 {tab.PaneBreadcrumb.IsSuggestionsOpen})");
                tab.Breadcrumb.CancelEdit();
                Ui.Pump();

                var area = (UIElement)paneBar.FindName("AddressArea")!;
                area.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Ui.WaitFor(300);
                Isolation.Check(tab.PaneBreadcrumb.IsEditing && !tab.Breadcrumb.IsEditing && EditShown(paneBar) && !EditShown(top),
                    $"(3) ペインの行の余白を押す: 編集の欄が見えるのはペインの行だけ (上の行 {EditShown(top)}、ペインの行 {EditShown(paneBar)})");
                tab.PaneBreadcrumb.EditText = prefix;
                Ui.WaitFor(500);
                Isolation.Check(tab.PaneBreadcrumb.IsSuggestionsOpen && !tab.Breadcrumb.IsSuggestionsOpen,
                    $"(3) ペインの行で頭の文字を打つ: 候補が開くのはペインの行だけ (上の行 {tab.Breadcrumb.IsSuggestionsOpen}、ペインの行 {tab.PaneBreadcrumb.IsSuggestionsOpen})");
            }
            finally
            {
                tab.Breadcrumb.CancelEdit();
                tab.PaneBreadcrumb.CancelEdit();
                Ui.Pump();
            }
        }

        // ---- 主張 4: 「+」の箱は、同時に 1 つ ----

        public void CheckOneBox()
        {
            var pane = Group.Panes[0];
            Activate(pane);
            var tab = pane.ActiveTab!;
            var top = Top;
            var paneBar = PaneBar(pane);
            var px = OverlayChecks.Px(_window);
            try
            {
                PressPlus(top);
                var plus = OverlayChecks.RectIn(Named(top, "NewButton"), _host);
                var box = _host.ContentRect;
                Isolation.Check(tab.Breadcrumb.NewItem.IsOpen && _host.IsShowing(top.NewItemContent) && ReferenceEquals(top.NewItemContent.DataContext, tab.Breadcrumb.NewItem)
                        && Math.Abs(box.Left - plus.Left) < px,
                    $"(4) 上の行の「+」: 重ね層の中身は上の行の箱 ({_host.IsShowing(top.NewItemContent)})、DataContext は Breadcrumb.NewItem、箱の左端 {box.Left:0.##} = 「+」の左端 {plus.Left:0.##}");

                tab.PaneBreadcrumb.NewItem.Open();
                Ui.WaitFor(300);
                plus = OverlayChecks.RectIn(Named(paneBar, "NewButton"), _host);
                box = _host.ContentRect;
                var topGone = VisualTreeHelper.GetParent(top.NewItemContent) is null && top.NewItemContent.ReadLocalValue(FrameworkElement.DataContextProperty) == DependencyProperty.UnsetValue;
                Isolation.Check(!tab.Breadcrumb.NewItem.IsOpen && tab.PaneBreadcrumb.NewItem.IsOpen && _host.IsShowing(paneBar.NewItemContent) && !_host.IsShowing(top.NewItemContent)
                        && topGone && _host.ChildCount == 1 && ReferenceEquals(paneBar.NewItemContent.DataContext, tab.PaneBreadcrumb.NewItem) && Math.Abs(box.Left - plus.Left) < px,
                    $"(4) 続けてペインの行の「+」: 上の行の箱は閉じ ({tab.Breadcrumb.NewItem.IsOpen} → 期待 False、中身が外れた {topGone})、重ね層の中身はペインの行の箱 ({_host.IsShowing(paneBar.NewItemContent)})、" +
                    $"DataContext は PaneBreadcrumb.NewItem、箱の左端 {box.Left:0.##} = ペインの行の「+」の左端 {plus.Left:0.##}");
            }
            finally
            {
                tab.Breadcrumb.NewItem.Close();
                tab.PaneBreadcrumb.NewItem.Close();
                Ui.WaitFor(200);
            }
        }

        // ---- 主張 5: 「履歴から選ぶ」は、上の行の 1 つ ----

        public void CheckChooseFromHistory()
        {
            var first = Group.Panes[0];
            var third = Group.Panes[2];
            Activate(first);
            var top = Top;
            var bar1 = PaneBar(first);
            var bar3 = PaneBar(third);
            try
            {
                var before = _opened.Count;
                first.ActiveTab!.List!.ChooseFromHistory();
                Ui.Pump();
                var made = _opened.Skip(before).ToList();
                Isolation.Check(top.OpenHistoryMenu is not null && bar1.OpenHistoryMenu is null && made.Count == 1 && ReferenceEquals(made[0].Bar, top),
                    $"(5) アクティブなタブの一覧で「履歴から選ぶ」: 開いたメニュー {made.Count} 個 (期待 1、上の行 {made.Count(m => ReferenceEquals(m.Bar, top))})、ペインの行の控え {(bar1.OpenHistoryMenu is null ? "なし" : "あり")}");

                // アクティブでないペイン: 帯のボタンを押すと、先にペインがアクティブになる。同じ順で
                Activate(third);
                before = _opened.Count;
                third.ActiveTab!.List!.ChooseFromHistory();
                Ui.Pump();
                made = _opened.Skip(before).ToList();
                Isolation.Check(top.OpenHistoryMenu is not null && bar3.OpenHistoryMenu is null && made.Count == 1 && ReferenceEquals(made[0].Bar, top),
                    $"(5) ペイン 3 をアクティブにしてから「履歴から選ぶ」: 開いたメニュー {made.Count} 個 (期待 1、上の行 {made.Count(m => ReferenceEquals(m.Bar, top))})、ペインの行の控え {(bar3.OpenHistoryMenu is null ? "なし" : "あり")}");
            }
            finally
            {
                Activate(first);
            }
        }

        // ---- 主張 2: メニューを開いたまま替える ----

        public void CheckMenus()
        {
            var aPane = Group.Panes[1];
            var other = Group.Panes[0];
            var a = aPane.ActiveTab!;
            var home = a.Model.IntendedPath!;
            // 履歴のメニューに、今の位置でない行を作る (1 つ上へ移って、戻ってくる)
            _main.Service.Navigate(a.Model, Path.GetDirectoryName(home.TrimEnd('\\'))!);
            Settle();
            _main.Service.Navigate(a.Model, home);
            Settle();
            var top = Top;

            MenuCase("履歴", aPane, a, other, () => top.ShowHistoryMenu(), () => top.OpenHistoryMenu,
                m => m.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled));
            MenuCase("祖先", aPane, a, other, () => top.ShowAncestorMenu(Named(top, "BackButton")), () => top.OpenAncestorMenu,
                m => m.Items.OfType<MenuItem>().FirstOrDefault());
            MenuCase("右クリック (アドレスを編集)", aPane, a, other, top.ShowAddressMenu, () => top.OpenAddressMenu,
                m => m.Items.OfType<MenuItem>().FirstOrDefault(i => (i.Header as string)?.StartsWith("アドレスを編集", StringComparison.Ordinal) == true));
            MenuCase("兄弟フォルダー", aPane, a, other, () =>
                {
                    var parent = a.Breadcrumb.Crumbs[^2];
                    var chevron = Probe.Descendants<Button>(top).First(b => b.Name == "ChevronButton" && ReferenceEquals(b.DataContext, parent));
                    top.OnChevronClick(chevron, new RoutedEventArgs(ButtonBase.ClickEvent, chevron));
                }, () => top.OpenSiblingMenu,
                m =>
                {
                    Ui.WaitUntil(() => a.Breadcrumb.SiblingRows.Count > 0 && a.Breadcrumb.SiblingRows[0].Label != BreadcrumbViewModel.SiblingLoadingText, 5_000);
                    Ui.Pump();
                    return m.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsEnabled && !i.IsChecked);
                });

            // あふれ: 窓の幅を狭めて「…」を出す。終わりに戻す
            var root = (FrameworkElement)_window.Content;
            var savedWidth = _window.Width;
            try
            {
                Activate(aPane);
                _window.Width += 500 - root.ActualWidth;
                Ui.WaitFor(400);
                Isolation.CheckOffScreen(_window, "窓の幅を狭めたあと");
                var hidden = Ui.WaitUntil(() => top.CrumbPanel is { HiddenCount: > 0 }, 3_000);
                if (Isolation.Check(hidden, $"(2) あふれ: 窓を狭めて、上の行のパンくずに隠れた段が出た (隠れた段 {top.CrumbPanel?.HiddenCount})"))
                {
                    MenuCase("あふれ", aPane, a, other, top.ShowOverflowMenu, () => top.OpenOverflowMenu,
                        m => m.Items.OfType<MenuItem>().FirstOrDefault());
                }
            }
            finally
            {
                _window.Width = savedWidth;
                Ui.WaitFor(400);
                Isolation.CheckOffScreen(_window, "窓の幅を戻したあと");
                if (!SamePath(a.Model.IntendedPath, home))
                {
                    _main.Service.Navigate(a.Model, home);
                }
                Activate(other);
            }
        }

        /// <summary>
        /// 上の行でタブ A のメニューを受け、別のペインをアクティブにする → 控えは消え、メニューは閉じている。控えておいた行の Click を上げる →
        /// A の場所・履歴の位置は変わらず、編集にも入らない (積まれた仕事のあとで見る)。
        /// </summary>
        private void MenuCase(string label, PaneViewModel aPane, TabViewModel a, PaneViewModel other, Action open, Func<ContextMenu?> control, Func<ContextMenu, MenuItem?> pick)
        {
            Activate(aPane);
            var path = a.Model.IntendedPath;
            var index = a.Model.HistoryIndex;
            var before = _opened.Count;
            open();
            var menu = _opened.Count > before && ReferenceEquals(_opened[^1].Bar, Top) ? _opened[^1].Menu : null;
            var item = menu is null ? null : pick(menu);
            if (!Isolation.Check(menu is not null && item is not null && ReferenceEquals(control(), menu),
                    $"(2) {label}: 上の行がメニューを開こうとし ({menu is not null})、控えはそのメニュー、押せる行が在る ({item is not null})"))
            {
                return;
            }
            try
            {
                Activate(other);
                var left = control();
                item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ui.WaitFor(400);
                // メニューは差し込み口で受けたので一度も開いていない (IsOpen は見ても落ちない)。本物のメニューが閉じることは、手動確認
                Isolation.Check(left is null && SamePath(a.Model.IntendedPath, path) && a.Model.HistoryIndex == index && !a.Breadcrumb.IsEditing,
                    $"(2) {label}: 別のペインをアクティブにしたら控えは {(left is null ? "消えた" : "残る")}、" +
                    $"行の Click を上げたあと、タブ A の場所「{Path.GetFileName(a.Model.IntendedPath?.TrimEnd('\\'))}」(期待「{Path.GetFileName(path?.TrimEnd('\\'))}」)、履歴の位置 {a.Model.HistoryIndex} (期待 {index})、編集中 {a.Breadcrumb.IsEditing} (期待 False)");
            }
            finally
            {
                a.Breadcrumb.CancelEdit();
                if (!SamePath(a.Model.IntendedPath, path))
                {
                    _main.Service.Navigate(a.Model, path!);
                    Settle();
                }
            }
        }

        // ---- 主張 7: 見えなくなる行は、自分の編集だけを取りやめる (見張り) ----

        public void CheckHiddenRow()
        {
            var g1 = Group;
            var g2 = _main.Groups.First(g => !ReferenceEquals(g, g1));
            var pane = g1.Panes[2];
            PaneBar(pane);
            var paneVm = pane.ActiveTab!.PaneBreadcrumb;
            var notes = 0;
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(BreadcrumbViewModel.IsEditing))
                {
                    notes++;
                }
            }
            paneVm.BeginEdit();
            Ui.WaitFor(200);
            var started = paneVm.IsEditing;
            paneVm.PropertyChanged += OnChanged;
            try
            {
                var switched = Switch(_session, g2);
                Isolation.Check(started && switched && !paneVm.IsEditing && notes == 1,
                    $"(7) ペインの行で編集中に親タブを替える: 編集 {started} → {paneVm.IsEditing} (期待 False)、IsEditing の知らせ {notes} 回 (期待 1)");
            }
            finally
            {
                paneVm.PropertyChanged -= OnChanged;
                paneVm.CancelEdit();
                Switch(_session, g1);
            }

            var top = _main.ActivePane!.ActiveTab!.Breadcrumb;
            try
            {
                top.BeginEdit();
                Ui.WaitFor(200);
                _main.ToggleSpotlight();
                Settle();
                Isolation.Check(_main.IsSpotlight && top.IsEditing && ReferenceEquals(Top.DataContext, top),
                    $"(7) 上の行で編集中にスポットライトを入れる: 上の行の編集は続く ({top.IsEditing})、上の行の相手は同じ ({ReferenceEquals(Top.DataContext, top)})");
            }
            finally
            {
                top.CancelEdit();
                if (_main.IsSpotlight)
                {
                    _main.ToggleSpotlight();
                }
                Settle();
            }
        }

        // ---- 主張 6: タブが閉じる・移る (Review Focus 4) ----

        public void CheckCloseAndMove()
        {
            var g = Group;
            var first = g.Panes[0];
            var second = g.Panes[1];
            Activate(first);
            _main.Service.OpenTab(first.Model, _context.Fixture.Estimate, activate: true);
            Settle();
            var closing = first.ActiveTab!;
            var folder = closing.Model.IntendedPath!;
            var entries = Directory.GetFileSystemEntries(folder).Length;
            using var worker = new ShellStaWorker();
            var creates = 0;
            var ops = new ShellFileOps(IntPtr.Zero, _context.Log, worker)
            {
                // 何も作らない。呼ばれた回数だけ数える
                CreateOverrideForHarness = (dir, name, _) =>
                {
                    creates++;
                    return new ShellOpResult(ShellOpOutcome.Done, Path.Combine(dir, name));
                },
            };
            try
            {
                _main.Services!.UseFileOpsForHarness(ops);
                PressPlus(Top);
                var opened = closing.Breadcrumb.NewItem.IsOpen && _host.IsShowing(Top.NewItemContent);
                _main.Service.CloseTab(closing.Model);
                Settle();
                var after = Directory.GetFileSystemEntries(folder).Length;
                Isolation.Check(opened && !closing.Breadcrumb.NewItem.IsOpen && !_host.IsOpen && creates == 0 && after == entries,
                    $"(6) 上の行の「+」を開いたまま、そのタブを閉じる: 箱は閉じ ({opened} → {closing.Breadcrumb.NewItem.IsOpen}、重ね層 {_host.IsOpen})、作成 {creates} 回、フォルダーの中身 {entries} → {after}");
            }
            finally
            {
                _main.Services!.UseFileOpsForHarness(null);
            }

            Activate(first);
            var moving = first.ActiveTab!;
            var paneVm = moving.PaneBreadcrumb;
            try
            {
                first.MoveTabToPane(moving, second);
                Settle();
                var bar1 = PaneBar(first);
                var bar2 = PaneBar(second);
                Isolation.Check(ReferenceEquals(bar2.DataContext, paneVm) && first.ActiveTab is { } next && ReferenceEquals(bar1.DataContext, next.PaneBreadcrumb) && !ReferenceEquals(next, moving),
                    $"(6) ペイン 1 のアクティブなタブをペイン 2 へ移す: ペイン 2 の行は移したタブの PaneBreadcrumb (移す前と同じ物 {ReferenceEquals(bar2.DataContext, paneVm)})、" +
                    $"ペイン 1 の行はペイン 1 の次のタブの物 ({first.ActiveTab is { } n && ReferenceEquals(bar1.DataContext, n.PaneBreadcrumb)})");

                _editTargets.Clear();
                var active = _main.ActivePane!;
                _keys.HandleKey(Key.D, ModifierKeys.Alt, ListControl(active), false);
                Ui.WaitFor(300);
                var paneEditing = g.Panes.Where(p => p.ActiveTab is not null).Count(p => p.ActiveTab!.PaneBreadcrumb.IsEditing);
                Isolation.Check(active.ActiveTab!.Breadcrumb.IsEditing && paneEditing == 0 && _editTargets.Count == 1 && IsInside(_editTargets[0], AddressRows.TopRow(_window)),
                    $"(6) 移したあとの Alt+D: 上の行が編集に入る ({active.ActiveTab.Breadcrumb.IsEditing})、編集中のペインの行 {paneEditing} (期待 0)、編集の欄への頼み {_editTargets.Count} 回で上の行の中");
                active.ActiveTab.Breadcrumb.CancelEdit();
            }
            finally
            {
                if (second.Tabs.Contains(moving))
                {
                    second.MoveTabToPane(moving, first);
                }
                Activate(first);
            }
        }

        // ---- 主張 8: 片方の行の移動が、もう片方の行の打ちかけの編集を取りやめる (Task 7b の直し 3) ----

        public void CheckNavigationCancelsOtherEdit()
        {
            var pane = Group.Panes[0];
            Activate(pane);
            PaneBar(pane);
            var tab = pane.ActiveTab!;
            var home = tab.Model.IntendedPath!;
            var parent = Path.GetDirectoryName(home.TrimEnd('\\'))!;
            var top = tab.Breadcrumb;
            var row = tab.PaneBreadcrumb;
            var notes = new Dictionary<BreadcrumbViewModel, int> { [top] = 0, [row] = 0 };
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(BreadcrumbViewModel.IsEditing) && sender is BreadcrumbViewModel vm)
                {
                    notes[vm]++;
                }
            }
            void Reset()
            {
                top.CancelEdit();
                row.CancelEdit();
                if (!SamePath(tab.Model.IntendedPath, home))
                {
                    _main.Service.Navigate(tab.Model, home);
                }
                Settle();
                notes[top] = notes[row] = 0;
            }
            top.PropertyChanged += OnChanged;
            row.PropertyChanged += OnChanged;
            try
            {
                // (i) 履歴を作る (親へ移って戻る)。ペインの行で編集中に、上の行の ViewModel で戻る
                _main.Service.Navigate(tab.Model, parent);
                Settle();
                _main.Service.Navigate(tab.Model, home);
                Settle();
                notes[top] = notes[row] = 0;
                row.BeginEdit();
                Ui.WaitFor(200);
                var started = row.IsEditing;
                notes[row] = 0;
                top.GoBack();
                Settle();
                Isolation.Check(started && SamePath(tab.Model.IntendedPath, parent) && !row.IsEditing && notes[row] == 1,
                    $"(8-i) ペインの行で編集中に、上の行で戻る: 戻った ({SamePath(tab.Model.IntendedPath, parent)})、ペインの行の編集 {started} → {row.IsEditing} (期待 False)、" +
                    $"ペインの行の IsEditing の知らせ {notes[row]} 回 (期待 1)");
                Reset();

                // (ii) 上の行で編集中に、ペインの行の ViewModel で 1 つ上の段へ移る
                top.BeginEdit();
                Ui.WaitFor(200);
                started = top.IsEditing;
                notes[top] = 0;
                var up = row.Crumbs.Count >= 2 ? row.Crumbs[^2] : null;
                if (up is not null)
                {
                    row.NavigateTo(up);
                }
                Settle();
                Isolation.Check(started && up is not null && SamePath(tab.Model.IntendedPath, parent) && !top.IsEditing && notes[top] == 1,
                    $"(8-ii) 上の行で編集中に、ペインの行で 1 つ上の段へ: 移った ({SamePath(tab.Model.IntendedPath, parent)})、上の行の編集 {started} → {top.IsEditing} (期待 False)、" +
                    $"上の行の IsEditing の知らせ {notes[top]} 回 (期待 1)");
                Reset();

                // (iii) 見張り: 編集中の行自身で確定すると移る。もう片方は編集中でないので、知らせは増えない
                row.BeginEdit();
                Ui.WaitFor(200);
                row.EditText = parent;
                var committed = row.CommitEdit();
                Settle();
                Isolation.Check(committed && SamePath(tab.Model.IntendedPath, parent) && !row.IsEditing && notes[top] == 0,
                    $"(8-iii) ペインの行で編集して確定: 移った ({committed}、{SamePath(tab.Model.IntendedPath, parent)})、上の行の IsEditing の知らせ {notes[top]} 回 (期待 0)");
            }
            finally
            {
                top.PropertyChanged -= OnChanged;
                row.PropertyChanged -= OnChanged;
                Reset();
            }
        }

        // ---- 主張 1: 替わるときの取りやめ (見張り。Review Focus 2) ----

        public void CheckCancelOnRebind()
        {
            var g = Group;
            var first = g.Panes[0];
            Activate(first);
            var a = first.ActiveTab!;
            a.Breadcrumb.BeginEdit();
            Ui.WaitFor(200);
            var editing = a.Breadcrumb.IsEditing;
            Activate(g.Panes[1]);
            Isolation.Check(editing && !a.Breadcrumb.IsEditing, $"(1) 上の行で編集中にペインを替える: 替える前のタブの編集 {editing} → {a.Breadcrumb.IsEditing} (期待 False)");
            a.Breadcrumb.CancelEdit();
            Activate(first);

            var otherTab = first.Tabs.First(t => !ReferenceEquals(t, a));
            BoxCase("タブを替える", a, () => _main.Service.ActivateTab(otherTab.Model));
            _main.Service.ActivateTab(a.Model);
            Settle();
            var g2 = _main.Groups.First(x => !ReferenceEquals(x, g));
            BoxCase("親タブを替える", a, () => Switch(_session, g2));
            Switch(_session, g);
            BoxCase("作業場を置き換える", a, () => _main.ReloadWorkspace(_context.Fixture.Workspace(DateTimeOffset.UtcNow)));
        }

        private void BoxCase(string label, TabViewModel a, Action change)
        {
            var ready = ReferenceEquals(Top.DataContext, a.Breadcrumb);
            PressPlus(Top);
            var opened = a.Breadcrumb.NewItem.IsOpen && _host.IsShowing(Top.NewItemContent);
            try
            {
                change();
                Settle();
                Isolation.Check(ready && opened && !a.Breadcrumb.NewItem.IsOpen && !_host.IsOpen,
                    $"(1) 上の行の「+」を開いたまま{label}: 替える前のタブの箱 {opened} → {a.Breadcrumb.NewItem.IsOpen} (期待 False)、重ね層に箱 {(_host.IsOpen ? "あり" : "なし")}");
            }
            finally
            {
                a.Breadcrumb.NewItem.Close();
                Ui.WaitFor(200);
            }
        }
    }
}
