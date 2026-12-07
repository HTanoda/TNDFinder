using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// タブの最大行数と「他 N ▾」の場面 (tabs-overflow-*、ui-refresh Task 13、設計書 8 章) が共有する準備と主張。
/// 左上のペインにタブを足して 60 個にする (名前は架空: <c>03_会議資料</c> … <c>60_議事録_2026年度第3四半期</c>。フォルダーは確認用の一時フォルダーに作る)。
/// ペインの幅を約 640 にするため左ペインを隠す。どちらも <see cref="Dispose"/> で元に戻す。本物の Popup は開かない (TabStrip.PopupOpenOverride)。
/// </summary>
internal sealed class TabsOverflowSetup : IDisposable
{
    public const int TabCount = 60;

    private static readonly string[] Names =
    {
        "総務", "文書", "会議資料", "写真", "見積_ABC商事", "アーカイブ", "契約書", "予算案_来期", "報告書_月次", "共有_サンプル課", "図面",
        "議事録_2026年度第3四半期",
    };

    private readonly SceneContext _context;
    private readonly List<TabModel> _opened = new();
    private readonly TabModel _first;
    private readonly int _maxRowsBefore;
    private readonly bool _treeBefore;
    private readonly PaneViewModel? _activePaneBefore;

    /// <param name="paneIndex">タブを足すペイン (今の親タブの並びの位置。既定は左上)。</param>
    public TabsOverflowSetup(SceneContext context, int paneIndex = 0)
    {
        _context = context;
        var main = context.Main;
        Pane = main.ActiveGroup!.Panes[paneIndex];
        _first = Pane.Model.Tabs[0];
        _maxRowsBefore = main.Settings.Tabs.MaxRows;
        _treeBefore = main.Settings.Tree.Visible;
        _activePaneBefore = main.ActivePane;
        main.Settings.Tree.Visible = false;
        context.Window.ApplyTreeSettings();

        var dir = Path.Combine(context.Fixture.Root, paneIndex == 0 ? "タブ60" : $"タブ60_ペイン{paneIndex + 1}");
        for (var i = Pane.Tabs.Count + 1; i <= TabCount; i++)
        {
            var path = Path.Combine(dir, $"{i:00}_{Names[(i - 1) % Names.Length]}");
            Directory.CreateDirectory(path);
            _opened.Add(main.Service.OpenTab(Pane.Model, path, activate: false));
        }
        Strip = StripOf(ViewOf(context, Pane));
        Strip.PopupOpenOverride = open => PopupCalls.Add(open);
        // PaneView はフォーカスの依頼で本物のフォーカスを動かすので、数えるだけにする
        Strip.FocusListRequestOverride = () => FocusRequests++;
        Strip.FocusListLogicalRequestOverride = () => LogicalRequests++;
        Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(400);
        Isolation.Check(Pane.Tabs.Count == TabCount, $"{(paneIndex == 0 ? "左上の" : $"{paneIndex + 1} 番目の")}ペインのタブ {TabCount} 個 ({Pane.Tabs.Count})");
        Console.WriteLine($"  info タブの列の幅 {Strip.ActualWidth:0.##}");
    }

    public PaneViewModel Pane { get; }

    public TabStrip Strip { get; }

    public TabRowPanel Panel => Strip.RowPanel!;

    /// <summary>差し込み口が受けた Popup の開け閉め (本物の Popup は開いていない)。</summary>
    public List<bool> PopupCalls { get; } = new();

    /// <summary>一覧が閉じたときのフォーカスの依頼の回数 (差し込み口。本物のフォーカスは動かしていない)。</summary>
    public int FocusRequests { get; set; }

    /// <summary>窓の論理フォーカスだけの依頼の回数 (非アクティブ化で閉じたとき。差し込み口。修正 S4)。</summary>
    public int LogicalRequests { get; set; }

    public void SetMaxRows(int rows)
    {
        _context.Main.Settings.Tabs.MaxRows = rows;
        Strip.ApplyTabSettings();
        Ui.WaitFor(300);
    }

    /// <summary>
    /// タブの列のスクロールする所 (Scroller)。位置の決まりはこの中の物で、ペインのつかむ印の列 (R06) はその外なので、測りの原点はここにする。
    /// </summary>
    public ScrollViewer Area => Scroller(Strip);

    /// <summary>表示しているタブの見た目の枠 (TabRoot、タブの列のスクロールする所の基準) と本当の位置 (表示の順)。</summary>
    public List<(Border Root, Rect Rect, int Real)> Shown()
    {
        var list = new List<(Border, Rect, int)>();
        foreach (var child in Panel.DisplayOrder)
        {
            var container = (ContentPresenter)Panel.ChildAt(child)!;
            var root = Descendants<Border>(container).First(b => b.Name == "TabRoot");
            list.Add((root, root.TransformToAncestor(Area).TransformBounds(new Rect(root.RenderSize)), Pane.Tabs.IndexOf((TabViewModel)container.Content)));
        }
        return list;
    }

    /// <summary>隠れているタブの入れ物 (大きさ 0 で置いたもの)。</summary>
    public List<ContentPresenter> HiddenContainers()
    {
        var shown = Panel.DisplayOrder.ToHashSet();
        var list = new List<ContentPresenter>();
        for (var i = 0; Panel.ChildAt(i) is { } child; i++)
        {
            if (!shown.Contains(i))
            {
                list.Add((ContentPresenter)child);
            }
        }
        return list;
    }

    private static object? AncestorDataContext(DependencyObject d)
    {
        for (var x = d; x is not null; x = VisualTreeHelper.GetParent(x))
        {
            if (x is Border { Name: "TabRoot" } b)
            {
                return b.DataContext;
            }
        }
        return null;
    }

    public static int Rows(IEnumerable<(Border Root, Rect Rect, int Real)> shown) => shown.Select(s => Math.Round(s.Rect.Top, 1)).Distinct().Count();

    /// <summary>
    /// 行の数の上限 (<paramref name="maxRows"/>) で止まり、最後の行の末尾に「他 N ▾」があることを主張する: 行の数、N = 隠れた数、表示 + 隠れた = 全部、
    /// 隠れたタブの入れ物は大きさ 0、ボタンは最後の行の最後のタブの右にタブの間 (<see cref="TabStrip.TabGap"/>。区切り線ありで 9、なしで 2) を空けて、列の右端から 8 以上内側・
    /// 高さ 26・角丸 6・Stroke の 1 px の枠・文字 12 の Text1、縦のスクロールバーなし。
    /// </summary>
    public void CheckLimited(int maxRows, string label)
    {
        var shown = Shown();
        var rows = Rows(shown);
        var hidden = Panel.HiddenCount;
        Isolation.Check(rows == maxRows && hidden > 0 && shown.Count + hidden == Pane.Tabs.Count,
            $"{label}: {rows} 行で止まる (上限 {maxRows})、表示 {shown.Count} + 隠れた {hidden} = {Pane.Tabs.Count}");
        // 隠れたタブは大きさ 0 の枠に置く (WPF は中身をその枠で切り取る)。左上 (最初のタブの上) に重なるので、そこへの当たりが最初のタブに届くことも見る
        var zero = HiddenContainers();
        var badSlots = zero.Count(c => LayoutInformation.GetLayoutSlot(c) is var s && (s.Width != 0 || s.Height != 0));
        var clipped = zero.Count(c => LayoutInformation.GetLayoutClip(c) is { } g && g.Bounds.Width <= 0 && g.Bounds.Height <= 0);
        Isolation.Check(zero.Count == hidden && badSlots == 0 && clipped == hidden,
            $"{label}: 隠れたタブ {zero.Count} 個は大きさ 0 の枠に置き、中身は切り取られる (枠が 0 でないもの {badSlots}、切り取られたもの {clipped})");
        var first = shown[0];
        var firstCenter = first.Root.TranslatePoint(new Point(first.Rect.Width / 2, 13), Strip);
        var hit = Strip.InputHitTest(firstCenter) as DependencyObject;
        var hitTab = hit is null ? null : AncestorDataContext(hit);
        Isolation.Check(ReferenceEquals(hitTab, first.Root.DataContext),
            $"{label}: 左上の当たりは最初のタブ ({(first.Root.DataContext as TabViewModel)?.Title}) に届く (当たったもの {(hitTab as TabViewModel)?.Title ?? "なし"})");
        Isolation.Check(shown.All(s => Math.Abs(s.Rect.Height - 26) < 0.01), $"{label}: 表示しているタブはどれも高さ 26");

        var more = Strip.MoreButton;
        // 位置の決まりは、スクロールする所の中の物 (Shown と同じ原点)
        var moreRect = more.TransformToAncestor(Area).TransformBounds(new Rect(more.RenderSize));
        var lastRowTop = shown.Max(s => s.Rect.Top);
        var lastOfRow = shown.Where(s => Math.Abs(s.Rect.Top - lastRowTop) < 0.5).MaxBy(s => s.Rect.Right);
        var bg = Descendants<Border>(more).First(b => b.Name == "Bg");
        Isolation.Check(Panel.IsMoreShown && more.IsHitTestVisible && Equals(more.Content, $"他 {hidden}"),
            $"{label}: 「他 N ▾」の N が隠れた数と同じ (文字 {more.Content}、隠れた {hidden})");
        var gap = Strip.TabGap;
        Isolation.Check(Math.Abs(moreRect.Top - lastRowTop) < 0.01 && Math.Abs(moreRect.Left - (lastOfRow.Rect.Right + gap)) < 0.01
                && moreRect.Right <= Area.ActualWidth - 8 + 0.01,
            $"{label}: ボタンは最後の行の最後のタブの右 {gap}、スクロールする所の右端から 8 以上内側 (タブ {lastOfRow.Rect.Right:0.##}、ボタン {moreRect.Left:0.##}〜{moreRect.Right:0.##}、上端 {moreRect.Top:0.##} / 行 {lastRowTop:0.##}、スクロールする所の幅 {Area.ActualWidth:0.##})");
        Isolation.Check(Math.Abs(moreRect.Height - 26) < 0.01 && bg.CornerRadius == new CornerRadius(6) && bg.BorderThickness == new Thickness(1)
                && Is(bg.BorderBrush, "Tnd.Stroke") && Is(more.Foreground, "Tnd.Text1") && more.FontSize == 12 && IsTransparent(bg.Background),
            $"{label}: ボタンは高さ 26・角丸 6・Stroke の 1 px の枠・文字 12 の Text1・地なし (高さ {moreRect.Height:0.##}、枠 {Describe(bg.BorderBrush)}、文字 {Describe(more.Foreground)})");
        var scroller = Scroller(Strip);
        Isolation.Check(scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible && Math.Abs(Strip.ActualHeight - (5 + maxRows * 28 + 3)) < 0.01,
            $"{label}: 縦のスクロールバーなし、タブの列の高さ {5 + maxRows * 28 + 3} ({Strip.ActualHeight:0.##}、バー {scroller.ComputedVerticalScrollBarVisibility})");
        Isolation.Check(shown.Any(s => ReferenceEquals(s.Root.DataContext, Pane.ActiveTab)), $"{label}: アクティブなタブ ({Pane.ActiveTab?.Title}) が見えている");
    }

    public void Dispose()
    {
        var main = _context.Main;
        // 差し込み口を外す前に閉じる (利用者の操作としては閉じない: フォーカスの依頼を出さない)
        Pane.TabList.Dismiss();
        Strip.PopupOpenOverride = null;
        Strip.FocusListRequestOverride = null;
        Strip.FocusListLogicalRequestOverride = null;
        main.Service.ActivateTab(Pane.Model.Tabs.Contains(_first) ? _first : Pane.Model.Tabs[0]);
        foreach (var t in _opened)
        {
            if (Pane.Model.Tabs.Contains(t))
            {
                main.Service.CloseTab(t);
            }
        }
        main.Settings.Tabs.MaxRows = _maxRowsBefore;
        Strip.ApplyTabSettings();
        main.Settings.Tree.Visible = _treeBefore;
        _context.Window.ApplyTreeSettings();
        // 上の ActivateTab は、このペインをアクティブにする (左上でないペインを使った場面のあと、アクティブなペインが替わったまま残っていた)
        if (_activePaneBefore is not null && !ReferenceEquals(main.ActivePane, _activePaneBefore))
        {
            main.Service.ActivatePane(_activePaneBefore.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        }
        Ui.WaitFor(300);
        // 後の場面は、作る前のアクティブなペインを前提にする (R09: 窓の上のアドレスの行は、アクティブなペインに付いて行く)
        Isolation.Check(ReferenceEquals(main.ActivePane, _activePaneBefore),
            $"後片付け: アクティブなペインは作る前のまま (ペイン {(main.ActiveGroup?.Panes.IndexOf(main.ActivePane!) ?? -1) + 1}、作る前 {(main.ActiveGroup?.Panes.IndexOf(_activePaneBefore!) ?? -1) + 1})");
    }
}

/// <summary>
/// tabs-overflow-3rows: 既定 (tabs.maxRows = 3) でタブ 60 個。3 行で止まり、最後の行の末尾に「他 N ▾」(N = 隠れた数)。
/// 「他 N ▾」を押すと一覧の開け閉めが ViewModel (IsOpen) と差し込み口に届く (本物の Popup は開かない)。
/// 並べ替えの線は表示しているタブの間だけで、最後のタブの後ろは本当の並びでそのタブの次 (末尾ではない)。
/// </summary>
internal sealed class TabsOverflow3RowsScene : IScene
{
    public string Name => "tabs-overflow-3rows";

    public void Run(SceneContext context)
    {
        Isolation.Check(context.Main.Settings.Tabs.MaxRows == 3, $"tabs.maxRows の既定は 3 ({context.Main.Settings.Tabs.MaxRows})");
        using var setup = new TabsOverflowSetup(context);
        var strip = setup.Strip;
        setup.CheckLimited(3, "既定 3 行");
        context.Shoot();
        var at = strip.MoreButton.TransformToAncestor(Root(context)).Transform(new Point(0, 0));
        context.ShootRegion(new Rect(at.X - 120, at.Y - 6, 200, 38), 3, "more");

        // ---- 「他 N ▾」を押す: 開く → もう一度で閉じる (本物の Popup は開かない) ----
        var list = setup.Pane.TabList;
        strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var opened = list.IsOpen && list.Rows.Count == TabsOverflowSetup.TabCount;
        strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var overlay = OverlayHost.Find(strip)!;
        Isolation.Check(opened && !list.IsOpen && setup.PopupCalls.SequenceEqual(new[] { true, false }) && !overlay.IsOpen,
            $"「他 N ▾」で一覧が開き (行 {TabsOverflowSetup.TabCount})、もう一度で閉じる (差し込み口 [{string.Join(", ", setup.PopupCalls)}]、窓の重ね層は {(overlay.IsOpen ? "開いた" : "閉じたまま")})");
        Isolation.Check(setup.FocusRequests == 1, $"もう一度押して閉じた (利用者の操作): フォーカスの依頼 1 回 ({setup.FocusRequests})");

        // ---- 測り直しても「他 N」の文字を書き換えない (幅は桁ごとの控え。文字は最後の値で 1 回だけ) ----
        var panel = setup.Panel;
        var writes = panel.MoreContentWrites;
        for (var k = 0; k < 3; k++)
        {
            panel.InvalidateMeasure();
            panel.UpdateLayout();
        }
        Isolation.Check(panel.MoreContentWrites == writes && Equals(strip.MoreButton.Content, $"他 {panel.HiddenCount}"),
            $"測り直し 3 回で「他 N」の書き換え 0 回 (前 {writes} / 後 {panel.MoreContentWrites}、文字 {strip.MoreButton.Content})");

        // ---- 並べ替えの線: 表示の最後のタブの後ろ = 本当の並びでそのタブの次 (位置は Surface 基準) ----
        var (rects, real) = strip.VisibleTabRects();
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        var lastRect = rects[^1];
        var index = strip.ShowDropLine(new Point(lastRect.Right - 3, lastRect.Top + 13), pinnedTab: false);
        var line = (FrameworkElement)strip.FindName("DropIndicator")!;
        // 線 (幅 2) の中心は、タブの右端からタブの間の半分 (間 9 なら 4.5、間 2 なら線の左端がちょうどタブの右端)
        var lineCenter = Canvas.GetLeft(line) + line.Width / 2;
        Isolation.Check(rects.Count == setup.Shown().Count && index == real[^1] + 1 && index < setup.Pane.Tabs.Count && strip.IsDropLineVisible
                && Math.Abs(lineCenter - (lastRect.Right + strip.TabGap / 2)) < 0.01,
            $"最後のタブ ({real[^1]} 番) の後ろに落とす位置は {real[^1] + 1} (末尾 {setup.Pane.Tabs.Count} ではない) ({index}、線の中心 {lineCenter:0.##} / タブの右端 {lastRect.Right:0.##} + 間の半分 {strip.TabGap / 2})");
        // 「他 N ▾」の上でも、表示の最後のタブの後ろ (ボタンは落とす先ではない)
        var more = strip.MoreButton.TransformToAncestor(surface).TransformBounds(new Rect(strip.MoreButton.RenderSize));
        var onMore = strip.ShowDropLine(new Point(more.Left + more.Width / 2, more.Top + 13), pinnedTab: false);
        Isolation.Check(onMore == real[^1] + 1, $"「他 N ▾」の上: 表示の最後のタブの後ろ ({onMore})");
        // 2 行目の途中: 表示しているタブの前 = そのタブの本当の位置
        var second = Enumerable.Range(0, rects.Count).First(i => rects[i].Top > rects[0].Top + 1) + 1;
        var mid = strip.ShowDropLine(new Point(rects[second].Left + 3, rects[second].Top + 13), pinnedTab: false);
        Isolation.Check(mid == real[second], $"2 行目の {second} 番目のタブの前 = 本当の位置 {real[second]} ({mid})");
        strip.HideDropLine();
    }
}

/// <summary>
/// tabs-overflow-active-hidden: 60 個目 (隠れる側) をアクティブにすると、表示の最後の場所に出る (本当の並びは変えない)。
/// 落とす位置はそのタブの前 = 本当の位置 59、後ろ = 60。別のタブをアクティブに戻すと、元の並びから計算し直して隠れる。
/// </summary>
internal sealed class TabsOverflowActiveHiddenScene : IScene
{
    public string Name => "tabs-overflow-active-hidden";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var pane = setup.Pane;
        var last = pane.Tabs[^1];
        var before = setup.Shown().Select(s => s.Real).ToList();
        Isolation.Check(!before.Contains(TabsOverflowSetup.TabCount - 1), $"60 個目 ({last.Title}) は既定では隠れる側 (表示 {before.Count} 個)");

        context.Main.Service.ActivateTab(last.Model);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(400);
        var shown = setup.Shown();
        var order = shown.Select(s => s.Real).ToList();
        Isolation.Check(order[^1] == TabsOverflowSetup.TabCount - 1 && order.Take(order.Count - 1).SequenceEqual(before.Take(order.Count - 1))
                && pane.Tabs.IndexOf(last) == TabsOverflowSetup.TabCount - 1,
            $"60 個目が表示の最後に入る (表示の最後 {order[^1]}、その前は元の並びのまま {order.Count - 1} 個、本当の位置は {pane.Tabs.IndexOf(last)} のまま)");
        setup.CheckLimited(3, "60 個目がアクティブ");

        var strip = setup.Strip;
        var (vr, vreal) = strip.VisibleTabRects();
        var r = vr[^1];
        var prevReal = vreal[^2];
        var beforeIndex = setup.Strip.ShowDropLine(new Point(r.Left + 3, r.Top + 13), pinnedTab: false);
        var line = (FrameworkElement)strip.FindName("DropIndicator")!;
        var lineLeft = Canvas.GetLeft(line);
        var afterIndex = setup.Strip.ShowDropLine(new Point(r.Right - 3, r.Top + 13), pinnedTab: false);
        // 表示の最後へ回したタブの前の隙間は、見た目どおり「前の表示のタブの後ろ」(隠れたタブの後ろではない)
        Isolation.Check(beforeIndex == prevReal + 1 && afterIndex == TabsOverflowSetup.TabCount && lineLeft < r.Left && lineLeft > vr[^2].Right - 2.01,
            $"表示の最後へ回したタブの前に落とす = 前の表示のタブ ({prevReal} 番) の後ろ {prevReal + 1}、後ろ = {TabsOverflowSetup.TabCount} ({beforeIndex} / {afterIndex}、線 {lineLeft:0.##})");
        strip.HideDropLine();
        context.Shoot();

        // ---- 別のペインからその隙間へ落とす (DropAt と同じ MoveTabToPane を、ShowDropLine の位置で呼ぶ。実マウスのドラッグは要手動確認) ----
        var other = context.Main.ActiveGroup!.Panes[1];
        var incomingPath = Path.Combine(context.Fixture.Root, "タブ60", "移ってきたタブ");
        Directory.CreateDirectory(incomingPath);
        var incomingModel = context.Main.Service.OpenTab(other.Model, incomingPath, activate: false);
        Ui.WaitFor(200);
        var incoming = VmOf(other, incomingModel);
        try
        {
            var dropIndex = strip.ShowDropLine(new Point(r.Left + 3, r.Top + 13), pinnedTab: false);
            strip.HideDropLine();
            other.MoveTabToPane(incoming, pane, dropIndex);
            Ui.WaitFor(300);
            var landed = pane.Tabs.ToList().FindIndex(t => ReferenceEquals(t.Model, incomingModel));
            context.Main.Service.ActivateTab(pane.Tabs[0].Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
            Ui.WaitFor(400);
            var shownAfter = setup.Shown();
            var visibleAfter = shownAfter.Any(s => ReferenceEquals(((TabViewModel)s.Root.DataContext).Model, incomingModel));
            Isolation.Check(landed == prevReal + 1 && visibleAfter,
                $"別のペインのタブをその隙間へ: 本当の位置 {prevReal + 1} に入り ({landed})、最初のタブをアクティブにしても見えている ({visibleAfter})");
        }
        finally
        {
            if (pane.Model.Tabs.Contains(incomingModel) || other.Model.Tabs.Contains(incomingModel))
            {
                context.Main.Service.CloseTab(incomingModel);
            }
            Ui.WaitFor(300);
        }

        context.Main.Service.ActivateTab(pane.Tabs[0].Model);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(400);
        var again = setup.Shown().Select(s => s.Real).ToList();
        Isolation.Check(again.SequenceEqual(before), $"最初のタブに戻すと元の並びから計算し直す (60 個目は隠れる。表示 {again.Count} 個、元と同じ {again.SequenceEqual(before)})");
    }
}

/// <summary>
/// tabs-overflow-unlimited: tabs.maxRows = 0 は今までどおり (全部を折り返し、5 行が見えて 6 行目から縦のスクロールバー。pane-tabs-6rows と同じ並び)。
/// 設定を 3 に戻すと、その場で 3 行と「他 N ▾」に並べ直す。
/// </summary>
internal sealed class TabsOverflowUnlimitedScene : IScene
{
    public string Name => "tabs-overflow-unlimited";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        setup.SetMaxRows(0);
        var strip = setup.Strip;
        var scroller = Scroller(strip);
        var rects = strip.TabRects();
        var rows = rects.Select(rc => Math.Round(rc.Top, 1)).Distinct().Count();
        var moreSlot = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(strip.MoreButton);
        Isolation.Check(setup.Panel.HiddenCount == 0 && !setup.Panel.IsMoreShown && moreSlot.Width == 0 && moreSlot.Height == 0 && !strip.MoreButton.IsHitTestVisible
                && setup.HiddenContainers().Count == 0 && rects.Count == TabsOverflowSetup.TabCount && rects.All(rc => rc.Width > 0),
            $"制限なし: 60 個とも配置し、「他 N ▾」は出さない (隠れた {setup.Panel.HiddenCount}、ボタンの配置 {moreSlot})");
        Isolation.Check(rows >= 6 && scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible && Math.Abs(scroller.ViewportHeight - 141) < 0.01,
            $"制限なし: {rows} 行、縦のスクロールバーが出て、見える高さは 5 行分 140 + 余り 1 ({scroller.ComputedVerticalScrollBarVisibility}、{scroller.ViewportHeight:0.##})");
        CheckGeometry(strip, "制限なし");
        // 並びは WrapPanel と同じ (元の順に左から詰め、入らなければ次の行)
        var wrapOk = true;
        for (var i = 1; i < rects.Count; i++)
        {
            var sameRow = Math.Abs(rects[i].Top - rects[i - 1].Top) < 0.5;
            wrapOk &= sameRow ? rects[i].Left > rects[i - 1].Left : Math.Abs(rects[i].Left - rects[0].Left) < 0.01 && rects[i].Top > rects[i - 1].Top;
        }
        Isolation.Check(wrapOk, "制限なし: 元の順に左から詰めて折り返す (pane-tabs-6rows と同じ並び)");
        CheckWrapIsTight(strip, "制限なし (間 9)");
        context.Shoot();

        // ---- 区切り線をオフ (間 2) × 制限なし (修正 W3) ----
        SeparatorChecks.ApplySeparators(context.Window, context.Main, on: false);
        Isolation.Check(strip.TabGap == 2 && setup.Panel.HiddenCount == 0 && strip.TabRects().Count == TabsOverflowSetup.TabCount,
            $"制限なし × 間 2: 60 個とも配置 (間 {strip.TabGap}、隠れた {setup.Panel.HiddenCount})");
        CheckGeometry(strip, "制限なし (間 2)");
        CheckWrapIsTight(strip, "制限なし (間 2)");
        context.Shoot("off");

        // ---- 末尾のタブを選んで送ってから間を変えても、アクティブなタブは見える位置 (修正 W6。修正前のコードでも通った見張り) ----
        var last = setup.Pane.Model.Tabs[^1];
        context.Main.Service.ActivateTab(last);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(300);
        SeparatorChecks.ApplySeparators(context.Window, context.Main, on: true);
        var lastRoot = RootOf(strip, VmOf(setup.Pane, last));
        var lastTop = lastRoot.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
        Isolation.Check(lastTop >= -0.01 && lastTop + lastRoot.ActualHeight <= scroller.ActualHeight + 0.01,
            $"制限なし: 末尾のタブを選んで送ったあと間を 9 に変えても、アクティブなタブは見える位置 (上端 {lastTop:0.##} / 見える高さ {scroller.ActualHeight:0.##}、送り {scroller.VerticalOffset:0.##})");
        SeparatorChecks.ApplySeparators(context.Window, context.Main, on: false);
        lastTop = lastRoot.TransformToAncestor(scroller).Transform(new Point(0, 0)).Y;
        Isolation.Check(lastTop >= -0.01 && lastTop + lastRoot.ActualHeight <= scroller.ActualHeight + 0.01,
            $"制限なし: 間を 2 に変えても、アクティブなタブは見える位置 (上端 {lastTop:0.##}、送り {scroller.VerticalOffset:0.##})");
        SeparatorChecks.ApplySeparators(context.Window, context.Main, on: true);
        context.Main.Service.ActivateTab(setup.Pane.Model.Tabs[0]);
        Ui.WaitUntil(() => Session.VisibleTabsSettled(context.Main), 10_000);
        Ui.WaitFor(300);

        setup.SetMaxRows(3);
        setup.CheckLimited(3, "設定を 3 に戻した");
    }

    /// <summary>
    /// 折り返しが最大に詰めてあることを、要素の幅から主張する (パネルの計算を使わない。スクロールバーがあっても見る): どの行の右端も使える幅 (ScrollViewer の見える幅) 以内、
    /// 次の行の先頭のタブは前の行に「間 + 幅」で入らなかった。
    /// </summary>
    private static void CheckWrapIsTight(TabStrip strip, string label)
    {
        var surface = (FrameworkElement)strip.FindName("Surface")!;
        var rects = strip.TabRects();
        var available = surface.ActualWidth;
        var gap = strip.TabGap;
        var tooWide = 0;
        var notTight = new List<string>();
        for (var i = 0; i < rects.Count; i++)
        {
            if (rects[i].Right > available + 0.01)
            {
                tooWide++;
            }
            if (i > 0 && rects[i].Top > rects[i - 1].Top + 0.5 && rects[i - 1].Right + gap + rects[i].Width <= available + 0.01)
            {
                notTight.Add($"{i} 番 (前の行の右端 {rects[i - 1].Right:0.##} + {gap} + {rects[i].Width:0.##} ≤ {available:0.##})");
            }
        }
        Isolation.Check(tooWide == 0 && notTight.Count == 0,
            $"{label}: どの行の右端も使える幅 {available:0.##} 以内 (超えた {tooWide})、次の行の先頭のタブは前の行に入らなかった (入ったはずの {notTight.Count}{(notTight.Count > 0 ? ": " + string.Join("; ", notTight.Take(3)) : "")})");
    }
}

/// <summary>
/// tabs-overflow-list: 「他 N ▾」の一覧 (Popup の中身の TabOverflowList) を単独で測って並べて画像にする (本物の Popup は開かない)。
/// 60 行と絞り込みの入力、アクティブなタブの行の地 (Tnd.SelectedRow)、面 (Surface・Stroke の 1 px・角丸 8・最大の高さ 420)、
/// 絞り込み (大文字と小文字を区別しない部分一致) の行数、開いたときのフォーカスの宛先 (差し込み口)、↑↓ と Enter、行の中クリックでタブを閉じても開いたまま。
/// </summary>
internal sealed class TabsOverflowListScene : IScene
{
    public string Name => "tabs-overflow-list";

    public void Run(SceneContext context)
    {
        using var setup = new TabsOverflowSetup(context);
        var pane = setup.Pane;
        var list = pane.TabList;
        setup.Strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Isolation.Check(list.IsOpen && setup.PopupCalls.SequenceEqual(new[] { true }), "「他 N ▾」で一覧を開いた (差し込み口だけ。本物の Popup は開かない)");

        var view = new TabOverflowList { DataContext = list, Width = 320 };
        TextBox? focused = null;
        view.FocusBoxOverride = box => focused = box;
        void Layout()
        {
            view.Measure(new Size(320, double.PositiveInfinity));
            view.Arrange(new Rect(0, 0, 320, view.DesiredSize.Height));
            view.UpdateLayout();
        }
        Layout();
        view.FocusFilter();
        Isolation.Check(ReferenceEquals(focused, view.FilterInput), "開いたときのフォーカスの宛先は絞り込みの入力 (本物のフォーカスは要手動確認)");

        var frame = (Border)view.FindName("Frame")!;
        var placeholder = (TextBlock)view.FindName("Placeholder")!;
        var filterFrame = (Border)view.FindName("FilterFrame")!;
        var rows = view.RowsControl.Items.Count;
        Isolation.Check(rows == TabsOverflowSetup.TabCount && list.Rows.Count == TabsOverflowSetup.TabCount,
            $"一覧に 60 行 (行 {rows}、ViewModel {list.Rows.Count})");
        Isolation.Check(placeholder.Text == "タブを絞り込み" && placeholder.Visibility == Visibility.Visible && Is(filterFrame.Background, "Tnd.Subtle")
                && Math.Abs(filterFrame.ActualHeight - 28) < 0.01 && filterFrame.CornerRadius == new CornerRadius(6),
            $"上に絞り込みの入力 (Subtle、高さ {filterFrame.ActualHeight:0.##}、角丸 6、プレースホルダー「{placeholder.Text}」)");
        var frameEdge = (Border)view.FindName("FrameEdge")!;
        Isolation.Check(Is(frame.Background, "Tnd.Surface") && ReferenceEquals(frame.Child, frameEdge) && Is(frameEdge.BorderBrush, "Tnd.Stroke")
                && frameEdge.BorderThickness == new Thickness(1)
                && frame.CornerRadius == new CornerRadius(8.5) && frameEdge.CornerRadius == new CornerRadius(8) && frame.MaxHeight == 420 && view.ActualHeight <= 420.01 && view.ActualHeight > 400,
            $"面: Surface の上に Stroke の 1 px、角丸 8、最大の高さ 420 (高さ {view.ActualHeight:0.##})");
        var activeRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab, pane.ActiveTab)));
        var otherRow = RowRoot(view, list.Rows.First(r => !ReferenceEquals(r.Tab, pane.ActiveTab) && !r.IsCursor));
        Isolation.Check(Is(activeRow.Background, "Tnd.SelectedRow") && IsTransparent(otherRow.Background) && Math.Abs(activeRow.ActualHeight - 28) < 0.01,
            $"アクティブなタブの行は Tnd.SelectedRow ({Describe(activeRow.Background)})、ほかは地なし ({Describe(otherRow.Background)})、行の高さ 28");
        context.WriteImage(Render(view));

        // ---- ピン・ロックの印 (タブと同じ。ピン留めは先頭へまとまる) ----
        var pinModel = pane.Tabs[4].Model;
        var lockModel = pane.Tabs[6].Model;
        context.Main.Service.SetPinned(pinModel, true);
        context.Main.Service.SetLocked(lockModel, true);
        Ui.WaitFor(200);
        Layout();
        var pinRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab.Model, pinModel)));
        var lockRow = RowRoot(view, list.Rows.First(r => ReferenceEquals(r.Tab.Model, lockModel)));
        var plainRow = RowRoot(view, list.Rows.First(r => !r.Tab.IsPinned && !r.Tab.IsLocked));
        static Visibility Mark(Border row, string name) => Descendants<FrameworkElement>(row).First(e => e.Name == name).Visibility;
        Isolation.Check(list.Rows[0].Tab.Model == pinModel && Mark(pinRow, "PinGlyph") == Visibility.Visible && Mark(pinRow, "LockGlyph") == Visibility.Collapsed
                && Mark(lockRow, "LockGlyph") == Visibility.Visible && Mark(lockRow, "PinGlyph") == Visibility.Collapsed
                && Mark(plainRow, "PinGlyph") == Visibility.Collapsed && Mark(plainRow, "LockGlyph") == Visibility.Collapsed,
            "ピン留めの行にピンの印 (先頭の行)、ロックの行にロックの印、ほかは印なし");
        context.WriteImage(Render(view), "marks");
        context.Main.Service.SetLocked(lockModel, false);
        context.Main.Service.SetPinned(pinModel, false);
        Ui.WaitFor(200);

        // ---- 絞り込み: 大文字と小文字を区別しない部分一致 ----
        list.FilterText = "abc";
        Layout();
        var expected = pane.Tabs.Count(t => t.Title.Contains("abc", StringComparison.OrdinalIgnoreCase));
        Isolation.Check(expected == 5 && list.Rows.Count == expected && view.RowsControl.Items.Count == expected
                && list.Rows.All(r => r.Tab.Title.Contains("ABC", StringComparison.Ordinal)),
            $"「abc」で絞り込むと「ABC」を含む {expected} 行 (行 {list.Rows.Count})");
        context.WriteImage(Render(view), "filtered");

        // ---- ↑↓ と Enter: カーソルの行のタブをアクティブにして閉じる ----
        list.MoveCursor(+1);
        var target = list.Cursor!.Tab;
        list.ChooseCursor();
        Ui.WaitFor(200);
        Isolation.Check(ReferenceEquals(pane.ActiveTab, target) && !list.IsOpen && setup.PopupCalls.SequenceEqual(new[] { true, false })
                && setup.FocusRequests == 1,
            $"↓ と Enter で 2 行目 ({target.Title}) がアクティブになり、一覧は閉じる (フォーカスの依頼 {setup.FocusRequests} 回)");

        // ---- タブバーの付け替え (グループの切り替えで View を使い回す) で閉じたときは、フォーカスの依頼を出さない ----
        var strip = setup.Strip;
        strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var openedAgain = list.IsOpen;
        var focusBefore = setup.FocusRequests;
        strip.DataContext = context.Main.ActiveGroup!.Panes[1];
        Ui.WaitFor(200);
        var closedByAttach = !list.IsOpen && setup.PopupCalls[^1] == false;
        var focusAfterAttach = setup.FocusRequests - focusBefore;
        strip.ClearValue(FrameworkElement.DataContextProperty);
        Ui.WaitFor(300);
        Isolation.Check(openedAgain && closedByAttach && focusAfterAttach == 0 && ReferenceEquals(strip.DataContext, pane),
            $"付け替えで一覧は閉じ (差し込み口 {setup.PopupCalls[^1]})、フォーカスの依頼は 0 回 ({focusAfterAttach})。元のペインに戻した");

        // ---- 行の左クリック: 押した行と同じ行で離したときだけ選ぶ (WPF のルーティング イベントを行に直接流す。合成入力は使わない) ----
        strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout();
        var rowA = list.Rows.First(r => !ReferenceEquals(r.Tab, pane.ActiveTab));
        var rowB = list.Rows.Last(r => !ReferenceEquals(r.Tab, pane.ActiveTab));
        var elemA = RowRoot(view, rowA);
        var elemB = RowRoot(view, rowB);
        // PreviewMouseLeftButtonDown / Up は各要素が PreviewMouseDown / Up から出し直す直接の出来事なので、元の PreviewMouseDown / Up (左ボタン) を行に流す
        void Press(UIElement on, RoutedEvent ev) =>
            on.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = ev });
        var activeBefore = pane.ActiveTab;
        Press(elemA, UIElement.PreviewMouseUpEvent);
        var upOnly = list.IsOpen && ReferenceEquals(pane.ActiveTab, activeBefore);
        Press(elemA, UIElement.PreviewMouseDownEvent);
        Press(elemB, UIElement.PreviewMouseUpEvent);
        var otherRowUp = list.IsOpen && ReferenceEquals(pane.ActiveTab, activeBefore);
        var focusBeforeClick = setup.FocusRequests;
        Press(elemA, UIElement.PreviewMouseDownEvent);
        Press(elemA, UIElement.PreviewMouseUpEvent);
        Ui.WaitFor(200);
        Isolation.Check(upOnly && otherRowUp && ReferenceEquals(pane.ActiveTab, rowA.Tab) && !list.IsOpen && setup.FocusRequests == focusBeforeClick + 1,
            $"行の左クリック: 押さずに離した → 何もしない ({upOnly})、A で押して B で離した → 何もしない ({otherRowUp})、A で押して A で離した → A ({rowA.Tab.Title}) を選んで閉じる");

        // ---- 行の中クリック: そのタブを閉じ、一覧は開いたまま ----
        setup.Strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var victim = list.Rows.Last(r => !r.Tab.IsPinned && !r.Tab.IsLocked && !ReferenceEquals(r.Tab, pane.ActiveTab)).Tab;
        list.CloseRow(victim);
        Ui.WaitFor(200);
        Isolation.Check(list.IsOpen && !pane.Tabs.Contains(victim) && list.Rows.Count == pane.Tabs.Count && list.Rows.All(r => !ReferenceEquals(r.Tab, victim)),
            $"行の中クリックでタブ ({victim.Title}) を閉じ、一覧は開いたまま ({list.Rows.Count} 行)");
        list.Close();

        CheckChoosingKeepsTheTabsList(context, setup);
    }

    /// <summary>
    /// final F3: 一覧から隠れたタブを選ぶと、そのタブの一覧の選択もスクロールの位置も変えずに、キーボードを「アクティブになったときと同じ」形で一覧へ戻す
    /// (FocusForActivation。選択の戻しのあと = Loaded で)。FocusList (選択が無ければ先頭の行を選んで上端へ飛ぶ) は呼ばない。
    /// タブバーの差し込み口は外し、PaneView までの本物の経路を通す。一覧の最後のフォーカスだけを差し込み口 (<see cref="FileListView.FocusRequestOverride"/>) で受ける
    /// (本物のフォーカスは動かさない)。モーダルの確認が開いている間 (ComponentDispatcher.IsThreadModal) に閉じたときは、フォーカスを頼まない。
    /// </summary>
    private static void CheckChoosingKeepsTheTabsList(SceneContext context, TabsOverflowSetup setup)
    {
        var main = context.Main;
        var pane = setup.Pane;
        var list = pane.TabList;
        var shownTabs = setup.Shown().Select(s => s.Root.DataContext).ToHashSet();
        var hidden = pane.Tabs.Last(t => !shownTabs.Contains(t) && !t.IsPinned);
        for (var i = 1; i <= 80; i++)
        {
            File.WriteAllBytes(Path.Combine(hidden.IntendedPath, $"{i:000}_議事録.txt"), new byte[16]);
        }
        var fileList = ListChecks.FileListOf(ViewOf(context, pane));
        var requests = new List<string>();
        fileList.FocusRequestOverride = (kind, _) => requests.Add(kind);
        setup.Strip.FocusListRequestOverride = null;
        try
        {
            // 隠れたタブを一度開いて、選択なし・上端から 2 画面ほど下へスクロールした状態にしてから、最初のタブへ戻す
            main.Service.ActivateTab(hidden.Model);
            var loaded = Ui.WaitUntil(() => hidden.List is { Items.Count: 80 } && Session.VisibleTabsSettled(main), 15_000);
            Ui.WaitFor(300);
            var sv = ListChecks.ScrollerOf(fileList.ListControl);
            fileList.ListControl.SelectedItems.Clear();
            sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.ViewportHeight * 1.5));
            Ui.WaitFor(300);
            var offset = sv.VerticalOffset;
            main.Service.ActivateTab(pane.Tabs[0].Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            if (!Isolation.Check(loaded && offset > 0 && hidden.List!.SelectedItems.Count == 0 && !setup.Shown().Any(s => ReferenceEquals(s.Root.DataContext, hidden)),
                    $"一覧から選ぶタブ ({hidden.Title}) は隠れていて、選択なし・スクロールの位置 {offset:0.##} (80 行)"))
            {
                return;
            }

            requests.Clear();
            setup.Strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            list.Choose(hidden);
            Ui.WaitFor(400);
            var vm = hidden.List!;
            Isolation.Check(ReferenceEquals(pane.ActiveTab, hidden) && !list.IsOpen && ReferenceEquals(fileList.ViewModel, vm),
                $"一覧から選んだタブ ({hidden.Title}) がアクティブになり、一覧は閉じた");
            Isolation.Check(vm.SelectedItems.Count == 0 && fileList.ListControl.SelectedItems.Count == 0,
                $"選んだタブの一覧の選択は空のまま (ViewModel {vm.SelectedItems.Count} 個、一覧 {fileList.ListControl.SelectedItems.Count} 個)");
            Isolation.Check(Math.Abs(sv.VerticalOffset - offset) < 0.01, $"選んだタブの一覧のスクロールの位置は変わらない ({offset:0.##} → {sv.VerticalOffset:0.##})");
            Isolation.Check(requests.SequenceEqual(new[] { FileListView.FocusForActivationKind }),
                $"キーボードは「アクティブになったとき」の形で一覧へ (依頼 [{string.Join(", ", requests)}]。FocusList は呼ばない。本物のフォーカスは要手動確認)");

            // Esc (利用者の操作で閉じる): 同じ形
            requests.Clear();
            setup.Strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            list.Close();
            Ui.WaitFor(300);
            Isolation.Check(requests.SequenceEqual(new[] { FileListView.FocusForActivationKind }) && vm.SelectedItems.Count == 0,
                $"Esc で閉じた: 依頼 [{string.Join(", ", requests)}]、選択は空のまま ({vm.SelectedItems.Count} 個)");

            // モーダルの確認が開いている間に閉じた (ピン留めのタブを中クリックで閉じる確認など): フォーカスを頼まない
            requests.Clear();
            setup.Strip.MoreButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            System.Windows.Interop.ComponentDispatcher.PushModal();
            try
            {
                list.Close();
                Ui.WaitFor(300);
            }
            finally
            {
                System.Windows.Interop.ComponentDispatcher.PopModal();
            }
            Ui.WaitFor(200);
            Isolation.Check(requests.Count == 0, $"モーダルの確認が開いている間に閉じた: フォーカスの依頼なし ([{string.Join(", ", requests)}])");
        }
        finally
        {
            fileList.FocusRequestOverride = null;
            setup.Strip.FocusListRequestOverride = () => setup.FocusRequests++;
            main.Service.ActivateTab(pane.Tabs[0].Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        }
    }

    private static Border RowRoot(TabOverflowList view, TabOverflowRow row)
    {
        var container = (FrameworkElement)view.RowsControl.ItemContainerGenerator.ContainerFromItem(row);
        return Descendants<Border>(container).First(b => b.Name == "RowRoot");
    }

    private static System.Windows.Media.Imaging.RenderTargetBitmap Render(FrameworkElement root)
    {
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(Math.Max(1, (int)Math.Round(root.ActualWidth)), Math.Max(1, (int)Math.Round(root.ActualHeight)),
            96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        return bmp;
    }
}
