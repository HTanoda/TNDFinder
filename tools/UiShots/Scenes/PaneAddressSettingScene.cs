using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// pane-address-setting (R09 Task 5、設計書 2026-12-03 の 5.4・6 章・8 章の 7・8・10): 設定「ペインごとのアドレス欄も出す」(features.paneAddressRows) で、
/// ペインの行を出し入れする。オフでは、行を出さないだけでなく、タブにも結び付けない (ペインの行のための ViewModel を作らない)。切り替えは、全部の親タブの全部のペイン
/// (表示を残して隠している物を含む) に、すぐ反映する。自分の窓を開く (作業場は group-views と同じフォルダーの 2×2 の親タブ 2 つ。tabs.keptGroups は 3)。
/// 設定は、設定画面の項目に書いて切り替える (SettingsApplier の道。設定画面の窓は作らない)。設定は Session ごと。場面の終わりに戻す物は無い。
/// 主張: (1) オフ、(2) 切り替え、(3) 切り替えの時の取りやめ、(4) オフでもキーは上の行へ、(5) 設定画面の文字、(6) features.filterBar をオフ (見張り)、
/// (7) タブのドラッグの落とし先 (オフ)。本物のドラッグ・マウスの捕まえ・合成入力・本物のフォーカス・本物のメニューは使わない。
/// </summary>
internal sealed class PaneAddressSettingScene : IScene
{
    public string Name => "pane-address-setting";

    private const string RowLabel = "ペインごとのアドレス欄も出す";
    private const string RowNote = "オンにすると、分割した各ペインの中にも、アドレスと絞り込みの行を出します。上の行は、いつも出ます。";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => GroupViewsChecks.Workspace(context, now, groups: 2),
            configure: s =>
            {
                s.Tabs.KeptGroups = 3;
                s.Features.PaneAddressRows = true;
            });
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var previousFallback = FileListView.HarnessFocusFallback;
        var previousSeam = FocusSeam.Fallback;
        var previousPressed = OverlayHost.MouseButtonsPressedOverride;
        var previousActive = OverlayHost.WindowActiveOverride;
        var previousMotion = DragLiftLayer.MotionEnabled;
        FileListView.HarnessFocusFallback = (_, _, _) => { };
        FocusSeam.Fallback = (_, _) => { };
        OverlayHost.MouseButtonsPressedOverride = () => false;
        OverlayHost.WindowActiveOverride = () => true;
        DragLiftLayer.MotionEnabled = () => false;
        var vm = new SettingsViewModel(main.Settings, new SettingsApplier(main.Settings, main, session.Window, context.ThemeService, null), session.Saver, main,
            () => Keymap.Default, null, new SettingsActions());
        var rig = new Rig(context, session, vm);
        try
        {
            Settle(session);
            var g1 = main.Groups[0];
            var g2 = main.Groups[1];
            // 親タブ 2 の表示を作って残す (表示を残して隠している親タブを作る)
            var kept = Switch(session, g2) && Switch(session, g1) && ViewsOf(session.Window, g2).All(v => v is { IsVisible: false });
            if (!Isolation.Check(main.Settings.Features.PaneAddressRows && main.Groups.Count == 2 && g1.Panes.Count == 4 && kept,
                    $"始め: 設定オン、親タブ 2 つ、今の親タブは 2×2 ({g1.Panes.Count})、親タブ 2 の表示が隠れて残っている ({kept})"))
            {
                return;
            }
            Step("(5) 設定画面の文字", rig.CheckSettingsRow);
            Step("(1) オフ", rig.CheckOff);
            Step("(2) 切り替え", rig.CheckSwitching);
            Step("(3) 切り替えの時の取りやめ", rig.CheckCancelOnSwitch);
            Step("(4) オフでもキーは上の行へ", rig.CheckKeysOff);
            Step("(6) features.filterBar をオフ", rig.CheckFilterBarOff);
            Step("(7) タブのドラッグの落とし先", rig.CheckDropZonesOff);
            Isolation.CheckOffScreen(session.Window, "pane-address-setting の終わり");
            context.Shoot(session.Window);
        }
        finally
        {
            rig.Dispose();
            vm.Detach();
            FileListView.HarnessFocusFallback = previousFallback;
            FocusSeam.Fallback = previousSeam;
            OverlayHost.MouseButtonsPressedOverride = previousPressed;
            OverlayHost.WindowActiveOverride = previousActive;
            DragLiftLayer.MotionEnabled = previousMotion;
        }
    }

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

    private static void Settle(Session session)
    {
        Ui.WaitUntil(() => Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
    }

    private sealed class Rig(SceneContext context, Session session, SettingsViewModel vm) : IDisposable
    {
        private readonly MainViewModel _main = session.Main;
        private readonly Window _window = session.Window;
        private readonly List<BreadcrumbBar> _hooked = new();

        public void Dispose()
        {
            foreach (var bar in _hooked)
            {
                bar.NewItemFocusOverride = null;
                bar.FocusListRequestOverride = null;
            }
            foreach (var view in PaneViews(_window))
            {
                PaneChecks.StripOf(view).CancelDrag();
            }
            DragLiftLayer.Find(_window)?.Clear();
            Ui.Pump();
        }

        private GroupViewModel G1 => _main.Groups[0];

        private GroupViewModel G2 => _main.Groups[1];

        private ToggleItem Row => vm.Category("機能").Items.OfType<ToggleItem>().Single(t => t.Label == RowLabel);

        private void Set(bool on)
        {
            Row.Value = on;
            Ui.WaitFor(150);
            Ui.Pump();
        }

        private PaneView View(PaneViewModel pane) => ViewOf(_window, pane)!;

        private BreadcrumbBar Hook(BreadcrumbBar bar)
        {
            if (!_hooked.Contains(bar))
            {
                _hooked.Add(bar);
                bar.NewItemFocusOverride = _ => { };
                bar.FocusListRequestOverride = () => { };
            }
            return bar;
        }

        private static double ListTop(PaneView view) => ListOf(view).TranslatePoint(new Point(0, 0), view).Y;

        /// <summary>オフの形: 行は Collapsed、2 つの DataContext は null (親の PaneViewModel を受け継がない)。<paramref name="visible"/> なら高さ 0 も見る。</summary>
        private static bool OffShape(PaneView view, bool visible) =>
            AddressRows.PaneRow(view).Visibility == Visibility.Collapsed
            && AddressRows.PaneBar(view).DataContext is null && AddressRows.PaneFilter(view).DataContext is null
            && (!visible || AddressRows.PaneRow(view).ActualHeight == 0);

        /// <summary>オンの形: 行が出ていて、バーは今のタブの PaneBreadcrumb、欄は今のタブの一覧。<paramref name="visible"/> なら高さ 36 も見る。</summary>
        private static bool OnShape(PaneView view, bool visible)
        {
            var tab = (view.DataContext as PaneViewModel)?.ActiveTab;
            return AddressRows.PaneRow(view).Visibility == Visibility.Visible
                && ReferenceEquals(AddressRows.PaneBar(view).DataContext, tab?.PaneBreadcrumb)
                && ReferenceEquals(AddressRows.PaneFilter(view).DataContext, tab?.List)
                && (!visible || Math.Abs(AddressRows.PaneRow(view).ActualHeight - 36) < 0.01);
        }

        private static string Describe(PaneView view) =>
            $"[{AddressRows.PaneRow(view).Visibility} 高さ {AddressRows.PaneRow(view).ActualHeight:0.##}、バー {Type(AddressRows.PaneBar(view).DataContext)}、欄 {Type(AddressRows.PaneFilter(view).DataContext)}]";

        private static string Type(object? o) => o?.GetType().Name ?? "null";

        private List<PaneView> Visible(GroupViewModel g) => ViewsOf(_window, g).Select(v => v!).ToList();

        // ---- 主張 5: 設定画面の文字 ----

        public void CheckSettingsRow()
        {
            var items = vm.Category("機能").Items.ToList();
            var filterIndex = items.FindIndex(i => i.Label.StartsWith("フィルターバー", StringComparison.Ordinal));
            var row = items.OfType<ToggleItem>().SingleOrDefault(t => t.Label == RowLabel);
            Isolation.Check(row is not null && row.Note == RowNote && items.IndexOf(row) == filterIndex + 1 && row.Value,
                $"(5) 「機能」の頁に「{RowLabel}」の行が在り (在る {row is not null})、説明の文が設計どおり (「{row?.Note}」)、「フィルターバー」の行の次 (位置 {(row is null ? -1 : items.IndexOf(row))}、フィルターバー {filterIndex})、値はオン");
        }

        // ---- 主張 1: オフ ----

        public void CheckOff()
        {
            var views = Visible(G1);
            var topsOn = views.Select(ListTop).ToList();
            try
            {
                Set(false);
                var topsOff = views.Select(ListTop).ToList();
                for (var i = 0; i < views.Count; i++)
                {
                    Isolation.Check(OffShape(views[i], visible: true) && Math.Abs(topsOn[i] - topsOff[i] - 36) < 0.01,
                        $"(1) オフ: ペイン {i + 1} の行 {Describe(views[i])}、一覧の上端 {topsOn[i]:0.##} → {topsOff[i]:0.##} (期待 36 上)");
                }

                var pane = G1.Panes[0];
                pane.ActivateCommand.Execute(null);
                _main.Service.OpenTab(pane.Model, context.Fixture.Estimate, activate: true);
                Settle(session);
                var opened = pane.ActiveTab!;
                Isolation.Check(opened.List is not null && !opened.HasPaneBreadcrumb,
                    $"(1) オフにしたあとで開いたタブ: 表示した ({opened.List is not null})、ペインの行の ViewModel は作られていない (HasPaneBreadcrumb {opened.HasPaneBreadcrumb})");
                _main.Service.CloseTab(opened.Model);
                Settle(session);
            }
            finally
            {
                Set(true);
            }
        }

        // ---- 主張 2: 切り替え ----

        public void CheckSwitching()
        {
            try
            {
                foreach (var on in new[] { false, true })
                {
                    var word = on ? "オン" : "オフ";
                    Set(on);
                    var shown = Visible(G1);
                    Isolation.Check(shown.All(v => on ? OnShape(v, true) : OffShape(v, true)),
                        $"(2) {word}にした直後、今の親タブの全部のペイン: {string.Join(" ", shown.Select(Describe))}");
                    var hidden = ViewsOf(_window, G2);
                    var allHidden = hidden.All(v => v is { IsVisible: false });
                    Isolation.Check(allHidden && hidden.All(v => on ? OnShape(v!, false) : OffShape(v!, false)),
                        $"(2) {word}にした直後、隠れたままの親タブ 2 の全部のペイン (隠れている {allHidden}): {string.Join(" ", hidden.Select(v => v is null ? "[無い]" : Describe(v)))}");
                    Switch(session, G2);
                    var after = Visible(G2);
                    Isolation.Check(after.All(v => v.IsVisible && (on ? OnShape(v, true) : OffShape(v, true))),
                        $"(2) {word}: 親タブ 2 へ移ったあとの高さ: {string.Join(" ", after.Select(Describe))}");
                    Switch(session, G1);
                }

                // あとから作られた表示 (新しい親タブと、分割を増やして増えたペイン) は、その時の設定を読む
                foreach (var on in new[] { false, true })
                {
                    var word = on ? "オン" : "オフ";
                    Set(on);
                    _main.AddGroupCommand.Execute(null);
                    Settle(session);
                    var added = _main.ActiveGroup!;
                    var single = Visible(added);
                    Isolation.Check(single.Count == 1 && single.All(v => on ? OnShape(v, true) : OffShape(v, true)),
                        $"(2) {word}の間に作った親タブ: {string.Join(" ", single.Select(Describe))}");
                    added.ChangeLayout(SplitKind.Grid2x2);
                    Settle(session);
                    var grown = Visible(added);
                    Isolation.Check(grown.Count == 4 && grown.All(v => on ? OnShape(v, true) : OffShape(v, true)),
                        $"(2) {word}の間に分割を増やしたペイン ({grown.Count}): {string.Join(" ", grown.Select(Describe))}");
                    Switch(session, G1);
                }
            }
            finally
            {
                Set(true);
                if (!ReferenceEquals(_main.ActiveGroup, G1))
                {
                    Switch(session, G1);
                }
            }
        }

        // ---- 主張 3: 切り替えの時の取りやめ ----

        public void CheckCancelOnSwitch()
        {
            var pane = G1.Panes[0];
            pane.ActivateCommand.Execute(null);
            Settle(session);
            var tab = pane.ActiveTab!;
            var top = Hook(AddressRows.TopBar(_window));
            Hook(AddressRows.PaneBar(View(pane)));
            try
            {
                tab.PaneBreadcrumb.BeginEdit();
                Ui.WaitFor(200);
                var started = tab.PaneBreadcrumb.IsEditing;
                Set(false);
                Isolation.Check(started && !tab.PaneBreadcrumb.IsEditing,
                    $"(3) ペインの行で編集中にオフ: ペインの行の編集 {started} → {tab.PaneBreadcrumb.IsEditing} (期待 False)");
                tab.PaneBreadcrumb.CancelEdit();
                Set(true);

                // ペインの行の「+」を開いたままオフ → 取りやめる (設計書 5.4。開き方は下の上の行の「+」と同じ。バーの差し込み口は Hook 済み)
                var paneVm = tab.PaneBreadcrumb;
                paneVm.NewItem.Open();
                Ui.WaitFor(300);
                var paneOpened = paneVm.NewItem.IsOpen;
                Set(false);
                var paneOffOpen = paneVm.NewItem.IsOpen;
                paneVm.NewItem.Close();
                Set(true);
                Isolation.Check(paneOpened && !paneOffOpen,
                    $"(3) ペインの行の「+」を開いたままオフ: 箱は閉じる ({paneOpened} → オフ {paneOffOpen} (期待 False))");

                tab.Breadcrumb.BeginEdit();
                Ui.WaitFor(200);
                var editing = tab.Breadcrumb.IsEditing;
                Set(false);
                var offEditing = tab.Breadcrumb.IsEditing;
                Set(true);
                Isolation.Check(editing && offEditing && tab.Breadcrumb.IsEditing && ReferenceEquals(top.DataContext, tab.Breadcrumb),
                    $"(3) 上の行で編集中にオフ・オン: 上の行の編集は続く ({editing} → オフ {offEditing} → オン {tab.Breadcrumb.IsEditing})");
                tab.Breadcrumb.CancelEdit();
                Ui.Pump();

                tab.Breadcrumb.NewItem.Open();
                Ui.WaitFor(300);
                var opened = tab.Breadcrumb.NewItem.IsOpen;
                Set(false);
                var offOpen = tab.Breadcrumb.NewItem.IsOpen;
                Set(true);
                Isolation.Check(opened && offOpen && tab.Breadcrumb.NewItem.IsOpen,
                    $"(3) 上の行の「+」を開いたままオフ・オン: 箱は開いたまま ({opened} → オフ {offOpen} → オン {tab.Breadcrumb.NewItem.IsOpen})");
            }
            finally
            {
                tab.Breadcrumb.CancelEdit();
                tab.Breadcrumb.NewItem.Close();
                if (tab.HasPaneBreadcrumb)
                {
                    tab.PaneBreadcrumb.CancelEdit();
                    tab.PaneBreadcrumb.NewItem.Close();
                }
                Set(true);
                Ui.WaitFor(200);
            }
        }

        // ---- 主張 4: オフでも、キーは上の行へ (Task 2 の主張 5 を、オフで) ----

        public void CheckKeysOff()
        {
            var pane = G1.Panes[1];
            pane.ActivateCommand.Execute(null);
            Settle(session);
            var tab = pane.ActiveTab!;
            var view = View(pane);
            var list = ListOf(view).ListControl;
            var row = AddressRows.TopRow(_window);
            var topFilter = AddressRows.TopFilter(_window);
            var paneFilter = AddressRows.PaneFilter(view);
            var keys = new KeyBindingService(Keymap.Default, _main.Commands);
            keys.Attach(_window, _main);
            var seam = new List<UIElement>();
            var topCalls = 0;
            var paneCalls = 0;
            FocusSeam.Fallback = (kind, target) =>
            {
                if (kind == "breadcrumb-edit")
                {
                    seam.Add(target);
                }
            };
            topFilter.FocusBoxOverride = _ => topCalls++;
            paneFilter.FocusBoxOverride = _ => paneCalls++;
            try
            {
                Set(false);
                var alt = keys.HandleKey(Key.D, ModifierKeys.Alt, list, false);
                Ui.WaitFor(300);
                Isolation.Check(alt && tab.Breadcrumb.IsEditing && seam.Count == 1 && IsInside(seam[0], row),
                    $"(4) オフで Alt+D: 処理 {alt}、上の行の編集 {tab.Breadcrumb.IsEditing}、編集の欄への頼み {seam.Count} 回 (期待 1) で上の行の中 ({seam.Count == 1 && IsInside(seam[0], row)})");
                tab.Breadcrumb.CancelEdit();
                Ui.Pump();
                var ctrlE = keys.HandleKey(Key.E, ModifierKeys.Control, list, false);
                Ui.Pump();
                Isolation.Check(ctrlE && topCalls == 1 && paneCalls == 0,
                    $"(4) オフで Ctrl+E: 処理 {ctrlE}、上の行の欄への頼み {topCalls} 回 (期待 1)、ペインの欄への頼み {paneCalls} 回 (期待 0)");
            }
            finally
            {
                FocusSeam.Fallback = (_, _) => { };
                topFilter.FocusBoxOverride = null;
                paneFilter.FocusBoxOverride = null;
                tab.Breadcrumb.CancelEdit();
                Set(true);
            }
        }

        private static bool IsInside(DependencyObject? element, DependencyObject root)
        {
            for (var d = element; d is not null; d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (ReferenceEquals(d, root))
                {
                    return true;
                }
            }
            return false;
        }

        // ---- 主張 6: features.filterBar をオフ (見張り) ----

        public void CheckFilterBarOff()
        {
            var bar = vm.Category("機能").Items.OfType<ToggleItem>().Single(t => t.Label.StartsWith("フィルターバー", StringComparison.Ordinal));
            var views = Visible(G1);
            try
            {
                bar.Value = false;
                Ui.WaitFor(150);
                var top = AddressRows.TopFilter(_window).IsVisible;
                var panes = views.Count(v => AddressRows.PaneFilter(v).IsVisible);
                Isolation.Check(!top && panes == 0, $"(6) フィルターバーをオフ: 上の行の欄 {top} (期待 False)、見えるペインの欄 {panes} (期待 0)");
                bar.Value = true;
                Ui.WaitFor(150);
                top = AddressRows.TopFilter(_window).IsVisible;
                panes = views.Count(v => AddressRows.PaneFilter(v).IsVisible);
                Isolation.Check(top && panes == views.Count, $"(6) フィルターバーをオンに戻す: 上の行の欄 {top}、見えるペインの欄 {panes} (期待 {views.Count})");
            }
            finally
            {
                bar.Value = true;
                Ui.WaitFor(150);
            }
        }

        // ---- 主張 7: タブのドラッグの落とし先 (オフ。TabDropZonesScene と同じ、ドラッグの内側の口) ----

        public void CheckDropZonesOff()
        {
            var placed = G1.Panes.Select(p => (Pane: p, At: View(p).TranslatePoint(new Point(0, 0), _window))).OrderBy(x => Math.Round(x.At.Y)).ThenBy(x => x.At.X).ToList();
            var (a, b) = (placed[0].Pane, placed[1].Pane);
            try
            {
                Set(false);
                a.ActivateCommand.Execute(null);

                // 相手 (B) の一覧の上端の 30 下 (オンならペインの行が在った所) → B の末尾。
                // 20 下は、タブの列の下 24 (DragBandMargin) の帯に入り、列の落とし先になる (帯の扱いは変えない。設計書 5.4)
                var tab = OpenExtra(a);
                var list = ListOf(View(b));
                var at = list.TranslatePoint(new Point(list.ActualWidth / 2, 30), _window);
                var end = b.Tabs.Count;
                var shown = Lift(a, tab, at);
                Drop(a, at);
                Isolation.Check(ReferenceEquals(shown.Frame, b) && shown.Lines == 0 && b.Tabs.IndexOf(tab) == end && ReferenceEquals(b.ActiveTab, tab),
                    $"(7) オフ: 相手の一覧の上端の 30 下: 枠は B ({ReferenceEquals(shown.Frame, b)})、線 {shown.Lines}、離すと B の末尾 (位置 {b.Tabs.IndexOf(tab)}、期待 {end})");
                Nothing("(7) 一覧の上端の 30 下で離したあと");

                // 見張り: 相手 (B) の一覧の上端の 20 下 → オフでは、一覧の上 24 は列の落とし先 (タブの列の下 24 の帯。DesignTokens.DragBandMargin)。
                // 線は B の列に 1 本、「ペインの末尾へ移す」の枠は出ない
                tab = OpenExtra(a);
                at = list.TranslatePoint(new Point(list.ActualWidth / 2, 20), _window);
                shown = Lift(a, tab, at);
                Drop(a, at);
                Isolation.Check(ReferenceEquals(shown.Line, PaneChecks.StripOf(View(b))) && shown.Lines == 1 && shown.Frame is null && b.Tabs.Contains(tab),
                    $"(7) 見張り: オフで相手の一覧の上端の 20 下 (一覧の上 24 は列の落とし先): 線は B の列 ({ReferenceEquals(shown.Line, PaneChecks.StripOf(View(b)))}、線 {shown.Lines})、枠 {(shown.Frame is null ? "なし" : "あり")} (期待 なし)、離すと B へ移る ({b.Tabs.Contains(tab)})");
                Nothing("(7) 一覧の上端の 20 下で離したあと");

                // 上の行の中央 → 落とし先にならない
                tab = OpenExtra(a);
                var row = AddressRows.TopRow(_window);
                at = row.TranslatePoint(new Point(row.ActualWidth / 2, row.ActualHeight / 2), _window);
                var before = Orders();
                shown = Lift(a, tab, at);
                Drop(a, at);
                Isolation.Check(shown.Frame is null && shown.Lines == 0 && Orders() == before,
                    $"(7) オフ: 上の行の中央: 線も枠も無い (線 {shown.Lines}、枠 {(shown.Frame is null ? "なし" : "あり")})、離しても並びは変わらない ({Orders() == before})");
                Nothing("(7) 上の行の中央で離したあと");

                // タブの列の上端の 20 上 (上の行の下の端に掛かる点) → 列の落とし先 (見張り)
                var strip = PaneChecks.StripOf(View(b));
                at = strip.TranslatePoint(new Point(strip.ActualWidth / 2, -20), _window);
                var inRow = at.Y >= row.TranslatePoint(new Point(0, 0), _window).Y && at.Y <= row.TranslatePoint(new Point(0, row.ActualHeight), _window).Y;
                shown = Lift(a, tab, at);
                Drop(a, at);
                Isolation.Check(inRow && ReferenceEquals(shown.Line, strip) && shown.Lines == 1 && shown.Frame is null && b.Tabs.Contains(tab),
                    $"(7) 見張り: B のタブの列の上端の 20 上 (上の行の中 {inRow}): 線は B の列 ({ReferenceEquals(shown.Line, strip)}、線 {shown.Lines})、離すと B へ移る ({b.Tabs.Contains(tab)})");
                Nothing("(7) 列の上端の 20 上で離したあと");
            }
            finally
            {
                Set(true);
            }
        }

        private readonly record struct Shown(TabStrip? Line, PaneViewModel? Frame, int Lines);

        private string Orders() => string.Join("|", G1.Panes.Select(p => string.Join(",", p.Tabs.Select(t => t.Model.Id))));

        private TabViewModel OpenExtra(PaneViewModel pane)
        {
            _main.Service.OpenTab(pane.Model, context.Fixture.Estimate, activate: true);
            Settle(session);
            return pane.ActiveTab!;
        }

        private Shown Lift(PaneViewModel from, TabViewModel tab, Point at)
        {
            var strip = PaneChecks.StripOf(View(from));
            var root = PaneChecks.RootOf(strip, tab);
            var title = PaneChecks.Part<TextBlock>(root, "TitleText");
            var surface = (FrameworkElement)strip.FindName("Surface")!;
            var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
            strip.LeftDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
            Ui.Pump();
            strip.StartDrag();
            strip.DragTo(root.TranslatePoint(new Point(grab.X + 10, grab.Y), _window));
            strip.DragTo(at);
            Ui.Pump();
            var strips = G1.Panes.Select(p => PaneChecks.StripOf(View(p))).ToList();
            var lines = strips.Where(s => s.IsDropLineVisible).ToList();
            return new Shown(lines.FirstOrDefault(), G1.Panes.FirstOrDefault(p => p.IsTabDropTarget), lines.Count);
        }

        private void Drop(PaneViewModel from, Point at)
        {
            PaneChecks.StripOf(View(from)).DropAt(at);
            Ui.Pump();
        }

        private void Nothing(string label)
        {
            Ui.Pump();
            var layer = DragLiftLayer.Find(_window);
            var frames = G1.Panes.Count(p => p.IsTabDropTarget);
            var lines = G1.Panes.Select(p => PaneChecks.StripOf(View(p))).Count(s => s.IsDropLineVisible);
            Isolation.Check(layer is { IsActive: false } && frames == 0 && lines == 0 && HarnessCapture.Held == 0,
                $"{label}: 何も残らない (写し {layer?.IsActive}、枠 {frames}、線 {lines}、取り込んだまま {HarnessCapture.Held})");
        }
    }
}
