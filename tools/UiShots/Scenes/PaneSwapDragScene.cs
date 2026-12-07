using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// pane-swap-drag (R06 のドラッグ、設計書 2026-12-02-pane-swap-side-per-group-design.md の 6.5、計画の Task 3B): タブの列の左端のつかむ印か、タブの列の余白を
/// つかんで、同じ親タブの別のペインの上で離すと、2 つのペインの位置が入れ替わる。
/// 作業場 (フォルダーは group-views と同じ。名前は架空): 親タブ「確認の作業_1」= 2 × 2 (<c>p0..p3</c>)、「資料」= 1 ペイン。
/// 合成入力・本物のマウス・本物のフォーカスは使わない。タブのドラッグの場面 (tab-drag-lift) と同じく、<see cref="TabStrip"/> の内側の口に点を渡す。
/// マウスの取り込みは、ハーネスの記録だけの口 (<see cref="MouseCaptureSeam"/>)。キーは <see cref="KeyBindingService.HandleKey"/> を直に呼ぶ。
/// 主張の番号は、計画の Task 3B の Step 2 の番号。
/// </summary>
internal sealed class PaneSwapDragScene : IScene
{
    public string Name => "pane-swap-drag";

    private const string Single = "資料";
    private const string Tip = "ドラッグして、ペインを入れ替える";

    public void Run(SceneContext context)
    {
        MainChecks(context);
        CheckGroupSwitchKeptOne(context);
    }

    private static void MainChecks(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now),
            configure: s =>
            {
                s.Tabs.KeptGroups = 3;
                // (4) は、別のペインのアドレスの行を狙う (R09 の既定はオフ。この場面の窓だけで設定をオンにする)
                s.Features.PaneAddressRows = true;
            });
        if (session is null)
        {
            return;
        }
        using var rig = new Rig(session);
        var g = rig.Main.Groups[0];
        if (!Isolation.Check(g.Panes.Count == 4 && ReferenceEquals(rig.Main.ActiveGroup, g), $"始め: 「{g.Name}」がアクティブで 4 ペイン ({g.Panes.Count})"))
        {
            return;
        }
        CheckGrip(rig, g);
        CheckInnerPosition(rig, g);
        CheckDragFromGrip(rig, g);
        CheckNoHooksLeft(rig, g, "離して入れ替え");
        CheckDragFromBackground(rig, g);
        CheckPressTracking(rig, g);
        CheckTabsAndButtons(rig, g);
        CheckCancel(rig, g);
        CheckNoHooksLeft(rig, g, "やめる・相手の無い所で離す");
        CheckChangesMidway(rig, g);
        CheckNoHooksLeft(rig, g, "途中の親タブ・分割・スポットライトの変化");
        CheckKeysRefused(rig, g);
        CheckNotStarting(rig, g);
        CheckFullRow(rig, g);
        CheckUnchanged(rig, g);
        CheckNoHooksLeft(rig, g, "余白の押下と離す・ダブルクリック");
    }

    /// <summary>(9a) を、表示を残す親タブの数が 1 のときにも (切り替えで表示がつなぎ替わる。親タブの IsActive の見張りの枝)。</summary>
    private static void CheckGroupSwitchKeptOne(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now),
            configure: s =>
            {
                s.Tabs.KeptGroups = 1;
                s.Features.PaneAddressRows = true;
            });
        if (session is null)
        {
            return;
        }
        using var rig = new Rig(session);
        var g = rig.Main.Groups[0];
        var panes = g.Panes.ToList();
        var strip = rig.Strip(panes[0]);
        var started = BeginFromGrip(rig, panes[0]);
        rig.Main.NextGroup();
        rig.Settle();
        Isolation.Check(started && !strip.IsPaneDragging && !strip.IsPaneDragHooked && panes.All(x => !x.IsSwapDragSource && !x.IsTabDropTarget) && SameOrder(g, panes.ToArray()),
            $"(9a) 残す親タブ 1: 途中で親タブを切り替える: 始まっていた {started}、途中でなくなる ({strip.IsPaneDragging})、購読が残らない ({strip.IsPaneDragHooked})、印が残らず、並びは同じ");
    }

    // ---- 道具 ----

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var ws = GroupViewsChecks.Workspace(context, now, 1);
        var path = ws.Groups[0].Panes[1].Tabs[0].IntendedPath;
        ws.Groups.Add(new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Single,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel>
            {
                new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { new() { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now } } },
            },
        });
        return ws;
    }

    private static CommandRegistry Registry()
    {
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterTabCommands(registry);
        TndFinder.App.App.RegisterListCommands(registry);
        TndFinder.App.App.RegisterViewCommands(registry);
        TndFinder.App.App.RegisterPaneSwapCommands(registry);
        return registry;
    }

    private sealed class Rig : IDisposable
    {
        private readonly Action<FileListView, string, UIElement>? _previous = FileListView.HarnessFocusFallback;

        public Rig(Session session)
        {
            Session = session;
            FileListView.HarnessFocusFallback = (_, _, _) => { };
            Keys = new KeyBindingService(Keymap.Default, Registry());
            Keys.Attach(session.Window, session.Main);
            Settle();
        }

        public Session Session { get; }
        public KeyBindingService Keys { get; }
        public Window Window => Session.Window;
        public MainViewModel Main => Session.Main;

        public void Settle()
        {
            Ui.WaitUntil(() => Session.VisibleTabsSettled(Main), 10_000);
            Ui.WaitFor(300);
        }

        public PaneView View(PaneViewModel pane) => ViewOf(Window, pane)!;
        public TabStrip Strip(PaneViewModel pane) => PaneChecks.StripOf(View(pane));
        public Point InWindow(FrameworkElement e, Point p) => e.TranslatePoint(p, Window);
        public Point Center(FrameworkElement e) => InWindow(e, new Point(e.ActualWidth / 2, e.ActualHeight / 2));

        public void Dispose() => FileListView.HarnessFocusFallback = _previous;
    }

    private static FrameworkElement Grip(TabStrip strip) => (FrameworkElement)strip.FindName("PaneGrip")!;
    private static FrameworkElement Surface(TabStrip strip) => (FrameworkElement)strip.FindName("Surface")!;

    /// <summary>印の中の点 (印の基準。1 行目のタブの高さの中央)。</summary>
    private static readonly Point GripPoint = new(9, 19);

    /// <summary>印の中で押す (押した点の控えを作るか)。</summary>
    private static bool PressGrip(TabStrip strip)
    {
        var grip = Grip(strip);
        return strip.PaneDragDownCore(grip, grip.TranslatePoint(GripPoint, Surface(strip)), grip.TranslatePoint(GripPoint, strip));
    }

    /// <summary>タブの列の余白の点 (Surface 基準): 最後のタブの右、1 行目の真ん中の高さ。</summary>
    private static Point BackgroundPoint(TabStrip strip)
    {
        var last = strip.TabRects().Last();
        return new Point(Math.Min(last.Right + 30, Surface(strip).ActualWidth - 4), last.Top + last.Height / 2);
    }

    private static DependencyObject HitIn(TabStrip strip, Point inSurface) =>
        Surface(strip).InputHitTest(inSurface) as DependencyObject ?? Surface(strip);

    private static bool PressBackground(TabStrip strip)
    {
        var p = BackgroundPoint(strip);
        return strip.PaneDragDownCore(HitIn(strip, p), p, Surface(strip).TranslatePoint(p, strip));
    }

    /// <summary>押した点 (印の点) から、strip 基準で dx だけ横に動かす (窓の点も同じ所)。</summary>
    private static bool MoveBy(Rig rig, TabStrip strip, Point fromInStrip, double dx, double dy) =>
        strip.PaneDragMoveCore(true, new Point(fromInStrip.X + dx, fromInStrip.Y + dy), rig.InWindow(strip, new Point(fromInStrip.X + dx, fromInStrip.Y + dy)));

    private static Point GripInStrip(TabStrip strip) => Grip(strip).TranslatePoint(GripPoint, strip);

    private static double Opacity(Rig rig, PaneViewModel p) => PaneChecks.Card(rig.View(p)).Opacity;

    private static bool NoMarks(GroupViewModel g, Rig rig) =>
        g.Panes.All(p => !p.IsSwapDragSource && !p.IsTabDropTarget && Opacity(rig, p) >= 0.999);

    private static bool SameOrder(GroupViewModel g, params PaneViewModel[] expected) => g.Panes.SequenceEqual(expected);

    private static string Order(GroupViewModel g, IReadOnlyList<PaneViewModel> reference) =>
        string.Join(",", g.Panes.Select(p => reference.ToList().IndexOf(p)));

    private static Rect FrameOf(Window window, PaneView view)
    {
        var grid = (FrameworkElement)window.FindName("PaneGrid")!;
        var presenter = (FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(view);
        return presenter.TransformToAncestor(grid).TransformBounds(new Rect(presenter.RenderSize));
    }

    private static bool Near(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(a.Width - b.Width) < 0.5 && Math.Abs(a.Height - b.Height) < 0.5;

    /// <summary>p の印からドラッグを始める (押す → しきい値を超えて動かす)。始まったか。</summary>
    private static bool BeginFromGrip(Rig rig, PaneViewModel p)
    {
        var strip = rig.Strip(p);
        return PressGrip(strip) && MoveBy(rig, strip, GripInStrip(strip), 20, 0) && strip.IsPaneDragging;
    }

    /// <summary>知らせ (Service.Changed) を数えながら act を行う。</summary>
    private static int Counting(Rig rig, Action act)
    {
        var changes = 0;
        void OnChanged() => changes++;
        rig.Main.Service.Changed += OnChanged;
        try
        {
            act();
            rig.Settle();
        }
        finally
        {
            rig.Main.Service.Changed -= OnChanged;
        }
        return changes;
    }

    // ---- 1: つかむ印 ----

    private static void CheckGrip(Rig rig, GroupViewModel g)
    {
        foreach (var (p, i) in g.Panes.Select((p, i) => (p, i)))
        {
            var grip = Grip(rig.Strip(p));
            Isolation.Check(grip.IsVisible && Math.Abs(grip.ActualWidth - 18) < 0.01 && !grip.Focusable && grip is not System.Windows.Controls.Primitives.ButtonBase
                    && grip.ToolTip as string == Tip && grip.Cursor == Cursors.SizeAll,
                $"(1) 4 ペインの p{i}: 印が見えていて (見えている {grip.IsVisible})、幅 18 ({grip.ActualWidth:0.##})、フォーカスを取らず、ヒントが「{Tip}」({grip.ToolTip})");
        }
    }

    /// <summary>印が出ていないペイン (1 ペインの親タブ・スポットライト) の印と、Scroller の幅。</summary>
    private static void CheckGripHidden(Rig rig, PaneViewModel p, string label)
    {
        var strip = rig.Strip(p);
        var grip = Grip(strip);
        var scroller = PaneChecks.Scroller(strip);
        Isolation.Check(grip.Visibility == Visibility.Collapsed && Math.Abs(scroller.ActualWidth - strip.ActualWidth) < 0.01,
            $"(1) {label}: 印は Collapsed ({grip.Visibility})、Scroller の幅がタブの列の幅と同じ ({scroller.ActualWidth:0.##} / {strip.ActualWidth:0.##})");
    }

    // ---- 2: 中の位置 (見張り) ----

    private static void CheckInnerPosition(Rig rig, GroupViewModel g)
    {
        var shown = rig.Strip(g.Panes[0]).TabRects()[0].TopLeft;
        var single = rig.Main.Groups.Single(x => x.Name == Single);
        Switch(rig.Session, single);
        var hidden = rig.Strip(single.Panes[0]).TabRects()[0].TopLeft;
        CheckGripHidden(rig, single.Panes[0], "1 ペインの親タブ");
        Switch(rig.Session, g);
        Isolation.Check(Math.Abs(shown.X - hidden.X) < 0.01 && Math.Abs(shown.Y - hidden.Y) < 0.01,
            $"(2) 見張り: Surface 基準の 1 つ目のタブの左上が、印が在るペイン ({shown}) と無いペイン ({hidden}) で同じ");
    }

    // ---- 3・4・5: 印から始めて、相手の枠、離して入れ替え ----

    private static void CheckDragFromGrip(Rig rig, GroupViewModel g)
    {
        var window = rig.Window;
        var main = rig.Main;
        var panes = g.Panes.ToList();
        var (p0, p1, p2, p3) = (panes[0], panes[1], panes[2], panes[3]);
        var strip = rig.Strip(p0);
        var cursorBefore = strip.Cursor;

        // 押した時のアクティブ化 (今の決まり: PaneView の押下)
        main.ActivatePaneNumber(2);
        rig.Settle();
        var grip = Grip(strip);
        rig.View(p0).MouseDownCore(MouseButton.Left, grip, grip.TranslatePoint(GripPoint, Surface(strip)));
        var down = PressGrip(strip);
        rig.Settle();
        Isolation.Check(down && ReferenceEquals(main.ActivePane, p0), $"(3) p0 の印で押す: PaneDragDownCore が true ({down})、p0 がアクティブになる ({ReferenceEquals(main.ActivePane, p0)})");

        // (3) しきい値の手前・超えたあと
        var from = GripInStrip(strip);
        var near = MoveBy(rig, strip, from, 1, 1);
        Isolation.Check(!near && !strip.IsPaneDragging && !p0.IsSwapDragSource, $"(3) しきい値の手前: 始まらない (処理 {near}、途中 {strip.IsPaneDragging}、薄い {p0.IsSwapDragSource})");
        var far = MoveBy(rig, strip, from, 20, 0);
        Ui.Pump();
        Isolation.Check(far && strip.IsPaneDragging && p0.IsSwapDragSource && Opacity(rig, p0) < 1 && panes.Skip(1).All(p => Opacity(rig, p) >= 0.999),
            $"(3) しきい値を超えた: 始まる (処理 {far}、途中 {strip.IsPaneDragging}、薄い {p0.IsSwapDragSource})、p0 のカードの Opacity {Opacity(rig, p0):0.##}、ほかは 1 ([{string.Join(", ", panes.Skip(1).Select(p => Opacity(rig, p).ToString("0.##")))}])");
        Isolation.Check(strip.Cursor == Cursors.SizeAll, $"(3) 途中のポインターの絵は SizeAll ({strip.Cursor})");

        // (4) 相手の枠
        var list2 = ListOf(rig.View(p2));
        strip.PaneDragMoveCore(true, window.TranslatePoint(rig.Center(list2), strip), rig.Center(list2));
        Ui.Pump();
        var frame2 = (FrameworkElement)rig.View(p2).FindName("DropTargetFrame")!;
        Isolation.Check(ReferenceEquals(strip.PaneDragTarget, p2) && panes.Count(p => p.IsTabDropTarget) == 1 && p2.IsTabDropTarget && frame2.IsVisible,
            $"(4) p2 の一覧の上: 相手が p2 ({ReferenceEquals(strip.PaneDragTarget, p2)})、枠は p2 だけ ([{string.Join(", ", panes.Select(p => p.IsTabDropTarget))}])、p2 の枠が見える ({frame2.IsVisible})");
        var address3 = AddressRows.PaneRow(rig.View(p3));
        strip.PaneDragMoveCore(true, window.TranslatePoint(rig.Center(address3), strip), rig.Center(address3));
        Isolation.Check(ReferenceEquals(strip.PaneDragTarget, p3) && panes.Count(p => p.IsTabDropTarget) == 1 && p3.IsTabDropTarget,
            $"(4) p3 のアドレスの行の上: 相手が p3 だけ ([{string.Join(", ", panes.Select(p => p.IsTabDropTarget))}])");
        foreach (var (label, at) in new[]
                 {
                     ("自分 (p0) の一覧", rig.Center(ListOf(rig.View(p0)))),
                     ("左ペイン", rig.Center(Probe.Descendants<FolderTree>(window).First())),
                     ("ツールバー", rig.Center(Probe.Descendants<ToolBarView>(window).First())),
                     // R09 (設計書 2026-12-03 の 8 章の 10。見張り): 窓の上の行はペインの外
                     ("上の行の中央", rig.Center(AddressRows.TopRow(window))),
                 })
        {
            strip.PaneDragMoveCore(true, window.TranslatePoint(at, strip), at);
            Isolation.Check(strip.PaneDragTarget is null && panes.All(p => !p.IsTabDropTarget),
                $"(4) {label} の上: 相手は無く、どのペインにも枠が無い ([{string.Join(", ", panes.Select(p => p.IsTabDropTarget))}])");
        }

        // (5) p2 の上で離す
        var views = panes.Select(rig.View).ToList();
        var cells = views.Select(v => FrameOf(window, v)).ToList();
        var listings = panes.Select(p => main.Services!.Listing.Current(p.ActiveTab!.Model.Id)).ToList();
        strip.PaneDragMoveCore(true, window.TranslatePoint(rig.Center(list2), strip), rig.Center(list2));
        var up = false;
        var changes = Counting(rig, () => up = strip.PaneDragUpCore(rig.Center(list2)));
        Isolation.Check(up && SameOrder(g, p2, p1, p0, p3), $"(5) p2 の上で離す: true ({up})、並びが [p2, p1, p0, p3] ([{Order(g, panes)}])");
        var after = panes.Select(rig.View).ToList();
        Isolation.Check(SameObjects(after, views) && Near(FrameOf(window, after[0]), cells[2]) && Near(FrameOf(window, after[2]), cells[0]),
            "(5) p0・p2 の表示は前と同じインスタンスで、相手の区画に出ている");
        var listingsAfter = panes.Select(p => main.Services!.Listing.Current(p.ActiveTab!.Model.Id)).ToList();
        Isolation.Check(SameObjects(listingsAfter, listings), "(5) 各ペインの一覧の写しが前と同じ (読み直していない)");
        Isolation.Check(!strip.IsPaneDragging && NoMarks(g, rig) && changes == 1,
            $"(5) 終わったあと: 途中でない ({strip.IsPaneDragging})、薄い表示と枠が無い ({NoMarks(g, rig)})、知らせは 1 回 ({changes})");
        Isolation.Check(Equals(strip.Cursor, cursorBefore), $"(5) ポインターの絵が元に戻る ({strip.Cursor} / 前 {cursorBefore})");
    }

    // ---- 6: 余白から ----

    private static void CheckDragFromBackground(Rig rig, GroupViewModel g)
    {
        var panes = g.Panes.ToList();
        var pa = panes[1];
        var pb = panes[3];
        var strip = rig.Strip(pa);
        var down = PressBackground(strip);
        var p = Surface(strip).TranslatePoint(BackgroundPoint(strip), strip);
        var near = MoveBy(rig, strip, p, 1, 1);
        var started = MoveBy(rig, strip, p, 0, 20) && strip.IsPaneDragging;
        var target = rig.Center(ListOf(rig.View(pb)));
        strip.PaneDragMoveCore(true, rig.Window.TranslatePoint(target, strip), target);
        var marked = pb.IsTabDropTarget && pa.IsSwapDragSource;
        var up = strip.PaneDragUpCore(target);
        rig.Settle();
        var expected = panes.ToArray();
        (expected[1], expected[3]) = (expected[3], expected[1]);
        Isolation.Check(down && !near && started && marked && up && SameOrder(g, expected) && NoMarks(g, rig),
            $"(6) 余白から: 押す {down}、手前 {near}、始まる {started}、枠と薄い表示 {marked}、離す {up}、位置 2 と 4 が入れ替わる ([{Order(g, panes)}])");
    }

    // ---- 直しのラウンド 1 の A: 押した時から追う ----

    private static void CheckPressTracking(Rig rig, GroupViewModel g)
    {
        var panes = g.Panes.ToList();
        var p = panes[0];
        var strip = rig.Strip(p);
        var listCenter = rig.Center(ListOf(rig.View(panes[2])));

        // (a) 押した時から窓に購読し、列の外 (相手の一覧の上) の点で、しきい値を超える移動を受けて始まる (窓のハンドラーは PaneDragMoveCore を呼ぶ)
        var down = PressGrip(strip);
        var hookedAtPress = strip.IsPaneDragHooked;
        var moved = strip.PaneDragMoveCore(true, rig.Window.TranslatePoint(listCenter, strip), listCenter);
        Isolation.Check(down && hookedAtPress && moved && strip.IsPaneDragging && ReferenceEquals(strip.PaneDragTarget, panes[2]),
            $"(A-a) 印で押す → 押した時から窓に購読している ({hookedAtPress})。列の外の点の移動で始まり ({moved}・{strip.IsPaneDragging})、相手は p2 ({ReferenceEquals(strip.PaneDragTarget, panes[2])})");
        strip.CancelPaneDrag();
        Isolation.Check(!strip.IsPaneDragHooked && !strip.IsPanePressed, $"(A-e) やめたあと: 購読が残らない ({strip.IsPaneDragHooked})、控えが無い ({strip.IsPanePressed})");

        // (b) 押して、動かさずに離す
        PressGrip(strip);
        var up = strip.PaneDragUpCore(rig.InWindow(Grip(strip), GripPoint));
        Isolation.Check(!up && !strip.IsPanePressed && !strip.IsPaneDragHooked && SameOrder(g, panes.ToArray()),
            $"(A-b) 押して動かさずに離す: 控えが無い ({strip.IsPanePressed})、購読が残らない ({strip.IsPaneDragHooked})、並びは同じ");

        // (c) 押して、ボタンの押されていない移動 → 控えを捨てる。そのあと、タブを押して動かすとタブのドラッグ
        PressGrip(strip);
        strip.PaneDragMoveCore(false, rig.Window.TranslatePoint(listCenter, strip), listCenter);
        var pressedAfter = strip.IsPanePressed;
        var hookedAfter = strip.IsPaneDragHooked;
        var root = PaneChecks.RootOf(strip, p.ActiveTab!);
        var title = PaneChecks.Part<TextBlock>(root, "TitleText");
        var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
        var motion = DragLiftLayer.MotionEnabled;
        DragLiftLayer.MotionEnabled = () => false;
        bool tabDragging, paneDragging;
        try
        {
            strip.LeftDownCore(title, root.TranslatePoint(grab, Surface(strip)), root.TranslatePoint(grab, strip));
            strip.PaneDragDownCore(title, root.TranslatePoint(grab, Surface(strip)), root.TranslatePoint(grab, strip));
            var far = new Point(grab.X + 30, grab.Y);
            strip.PaneDragMoveCore(true, root.TranslatePoint(far, strip), rig.InWindow(root, far));
            strip.MoveCore(true, root.TranslatePoint(far, strip), rig.InWindow(root, far));
            tabDragging = strip.IsDragging;
            paneDragging = strip.IsPaneDragging;
        }
        finally
        {
            strip.CancelDrag();
            strip.CancelPaneDrag();
            DragLiftLayer.MotionEnabled = motion;
            Ui.Pump();
        }
        Isolation.Check(!pressedAfter && !hookedAfter && tabDragging && !paneDragging,
            $"(A-c) 押して、ボタンの無い移動: 控えが無い ({pressedAfter})、購読が残らない ({hookedAfter})。そのあとのタブの押下と移動はタブのドラッグ ({tabDragging})、ペインのドラッグでない ({paneDragging})");

        // (d) 押して (しきい値の前)、Ctrl+F6 → 入れ替わり、控えを捨てる。そのあとの移動では始まらない
        rig.Main.ActivatePaneNumber(1);
        rig.Settle();
        var before = g.Panes.ToList();
        var active = rig.Main.ActivePane!;
        var activeStrip = rig.Strip(active);
        PressGrip(activeStrip);
        var handled = rig.Keys.HandleKey(Key.F6, ModifierKeys.Control, ListOf(rig.View(active)).ListControl, false);
        rig.Settle();
        var swapped = !SameOrder(g, before.ToArray());
        var pressedAfterKey = activeStrip.IsPanePressed;
        var hookedAfterKey = activeStrip.IsPaneDragHooked;
        var startedAfterKey = MoveBy(rig, activeStrip, GripInStrip(activeStrip), 30, 0) && activeStrip.IsPaneDragging;
        activeStrip.CancelPaneDrag();
        Isolation.Check(handled && swapped && !pressedAfterKey && !hookedAfterKey && !startedAfterKey,
            $"(A-d) 押して Ctrl+F6: 入れ替わる ({handled}・{swapped})、控えが残っている {pressedAfterKey}、購読が残っている {hookedAfterKey}、そのあとの移動で始まった {startedAfterKey}");
        // 並びを戻す
        rig.Keys.HandleKey(Key.F6, ModifierKeys.Control | ModifierKeys.Shift, ListOf(rig.View(active)).ListControl, false);
        rig.Settle();

        // (A-f) 押して (しきい値の前)、Esc の道 → 控えを捨てる (Esc は処理済みにしない)。そのあと、しきい値を超える移動でも始まらず、相手の上で離しても変わらない
        var order = g.Panes.ToList();
        var escStrip = rig.Strip(order[0]);
        var pressedEsc = PressGrip(escStrip) && escStrip.IsPanePressed;
        var escHandled = escStrip.PaneDragEscapeCore();
        var pressedAfterEsc = escStrip.IsPanePressed;
        var hookedAfterEsc = escStrip.IsPaneDragHooked;
        var escTarget = rig.Center(ListOf(rig.View(order[2])));
        var startedAfterEsc = escStrip.PaneDragMoveCore(true, rig.Window.TranslatePoint(escTarget, escStrip), escTarget) || escStrip.IsPaneDragging;
        var upAfterEsc = escStrip.PaneDragUpCore(escTarget);
        escStrip.CancelPaneDrag();
        rig.Settle();
        Isolation.Check(pressedEsc && !escHandled && !pressedAfterEsc && !hookedAfterEsc && !startedAfterEsc && !upAfterEsc && SameOrder(g, order.ToArray()),
            $"(A-f) 押して (しきい値の前) Esc: 控えが残っている {pressedAfterEsc}、購読が残っている {hookedAfterEsc}、Esc を処理済みにした {escHandled}、そのあとの移動で始まった {startedAfterEsc}、離して入れ替わった {upAfterEsc} ([{Order(g, order)}])");
    }

    /// <summary>(A-e): どの終わり方のあとも、全部のペインの列に購読と控えが残っていない。</summary>
    private static void CheckNoHooksLeft(Rig rig, GroupViewModel g, string after)
    {
        var left = g.Panes.Select(rig.Strip).Count(s => s.IsPaneDragHooked || s.IsPanePressed);
        Isolation.Check(left == 0, $"(A-e) {after}のあと: 購読か控えが残っている列は 0 ({left})");
    }

    // ---- 7: タブ・ボタンからは始まらない (見張り) ----

    private static void CheckTabsAndButtons(Rig rig, GroupViewModel g)
    {
        var pane = g.Panes[0];
        rig.Main.ActivatePaneNumber(1);
        rig.Settle();
        var strip = rig.Strip(pane);
        var root = PaneChecks.RootOf(strip, pane.ActiveTab!);
        var title = PaneChecks.Part<TextBlock>(root, "TitleText");
        var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
        var surface = Surface(strip);
        var onTab = strip.PaneDragDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
        var motion = DragLiftLayer.MotionEnabled;
        DragLiftLayer.MotionEnabled = () => false;
        try
        {
            strip.LeftDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
            var far = new Point(grab.X + 30, grab.Y);
            strip.PaneDragMoveCore(true, root.TranslatePoint(far, strip), rig.InWindow(root, far));
            strip.MoveCore(true, root.TranslatePoint(far, strip), rig.InWindow(root, far));
            Isolation.Check(!onTab && strip.IsDragging && !strip.IsPaneDragging,
                $"(7) 見張り: タブの上で押す → PaneDragDownCore は false ({onTab})。タブのドラッグの口で動かすと IsDragging {strip.IsDragging}、IsPaneDragging {strip.IsPaneDragging}");
        }
        finally
        {
            strip.CancelDrag();
            strip.CancelPaneDrag();
            DragLiftLayer.MotionEnabled = motion;
            Ui.Pump();
        }
        // ボタン: タブの閉じるボタン (ペインのタブの列に「＋」は無い。ボタンの代わりに使う)
        var close = Probe.Descendants<Button>(root).FirstOrDefault(b => b.Name == "CloseButton");
        var onButton = close is not null && strip.PaneDragDownCore(close, close.TranslatePoint(new Point(4, 4), surface), close.TranslatePoint(new Point(4, 4), strip));
        strip.PaneDragUpCore(new Point(0, 0));
        Isolation.Check(close is not null && !onButton, $"(7) 見張り: 閉じるボタンの上で押す → false (ボタン {close is not null}、{onButton})");
    }

    // ---- 8: やめる ----

    private static void CheckCancel(Rig rig, GroupViewModel g)
    {
        var panes = g.Panes.ToList();
        var p = panes[0];
        var strip = rig.Strip(p);
        var target = rig.Center(ListOf(rig.View(panes[2])));
        foreach (var (label, stop) in new (string, Action)[]
                 {
                     ("CancelPaneDrag", strip.CancelPaneDrag),
                     ("取り込みを失う (OnLostCaptureCore)", strip.OnLostCaptureCore),
                 })
        {
            var started = BeginFromGrip(rig, p);
            if (!Isolation.Check(started, $"(8) {label}: 先にドラッグが始まっている ({started})"))
            {
                strip.CancelPaneDrag();
                continue;
            }
            strip.PaneDragMoveCore(true, rig.Window.TranslatePoint(target, strip), target);
            var changes = Counting(rig, stop);
            Isolation.Check(!strip.IsPaneDragging && SameOrder(g, panes.ToArray()) && changes == 0 && NoMarks(g, rig),
                $"(8) {label}: 途中でなくなり ({strip.IsPaneDragging})、並びは変わらず、知らせ 0 回 ({changes})、薄い表示と枠が残らない ({NoMarks(g, rig)})");
        }
        foreach (var (label, at) in new[]
                 {
                     ("左ペインの上", rig.Center(Probe.Descendants<FolderTree>(rig.Window).First())),
                     ("自分の上", rig.Center(ListOf(rig.View(p)))),
                 })
        {
            var started = BeginFromGrip(rig, p);
            strip.PaneDragMoveCore(true, rig.Window.TranslatePoint(at, strip), at);
            var up = true;
            var changes = Counting(rig, () => up = strip.PaneDragUpCore(at));
            Isolation.Check(started && !up && SameOrder(g, panes.ToArray()) && changes == 0 && NoMarks(g, rig) && !strip.IsPaneDragging,
                $"(8) {label}で離す: 始まっていた {started}、PaneDragUpCore は false ({up})、並びは変わらず、知らせ {changes} 回");
        }
    }

    // ---- 9: 途中の変化 ----

    private static void CheckChangesMidway(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        var panes = g.Panes.ToList();
        var p = panes[0];
        var strip = rig.Strip(p);

        // (a) 親タブの切り替え
        var started = BeginFromGrip(rig, p);
        main.NextGroup();
        rig.Settle();
        Isolation.Check(started && !strip.IsPaneDragging && panes.All(x => !x.IsSwapDragSource && !x.IsTabDropTarget) && SameOrder(g, panes.ToArray()),
            $"(9a) 途中で親タブを切り替える: 始まっていた {started}、途中でなくなる ({strip.IsPaneDragging})、印が残らず、並びは同じ");
        Switch(rig.Session, g);

        // (b) 分割を 4 → 2
        started = BeginFromGrip(rig, p);
        g.ChangeLayout(SplitKind.Cols2);
        rig.Settle();
        Isolation.Check(started && !strip.IsPaneDragging && panes.All(x => !x.IsSwapDragSource && !x.IsTabDropTarget) && SameOrder(g, panes[0], panes[1]),
            $"(9b) 途中で分割を 2 に: 始まっていた {started}、途中でなくなる ({strip.IsPaneDragging})、印が残らず、見えているのは前の 1・2 番目 ([{Order(g, panes)}])");
        g.ChangeLayout(SplitKind.Grid2x2);
        rig.Settle();

        // (c) スポットライト
        main.ActivatePaneNumber(1);
        rig.Settle();
        started = BeginFromGrip(rig, p);
        main.ToggleSpotlight();
        rig.Settle();
        var stopped = !strip.IsPaneDragging && panes.All(x => !x.IsSwapDragSource && !x.IsTabDropTarget) && SameOrder(g, panes.ToArray());
        main.ToggleSpotlight();
        rig.Settle();
        Isolation.Check(started && stopped && NoMarks(g, rig), $"(9c) 途中でスポットライトを入れる: 始まっていた {started}、やめて印が残らず、並びは同じ ({stopped})");
    }

    // ---- 10: 途中は、キーとメニューを断る ----

    private static void CheckKeysRefused(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        main.ActivatePaneNumber(1);
        rig.Settle();
        var panes = g.Panes.ToList();
        var p = panes[0];
        var strip = rig.Strip(p);
        var row = TabStrip.BuildTabMenu(panes[1], panes[1].ActiveTab!).Items.OfType<MenuItem>()
            .First(m => m.Header as string == "このペインを入れ替える(_W)").Items.OfType<MenuItem>().First();
        var started = BeginFromGrip(rig, p);
        try
        {
            if (!Isolation.Check(started, $"(10) 先にドラッグが始まっている ({started})"))
            {
                return;
            }
            var handled = false;
            var list = ListOf(rig.View(p)).ListControl;
            var changes = Counting(rig, () => handled = rig.Keys.HandleKey(Key.F6, ModifierKeys.Control, list, false));
            Isolation.Check(handled && SameOrder(g, panes.ToArray()) && changes == 0 && strip.IsPaneDragging,
                $"(10) 途中の Ctrl+F6: 処理 true ({handled})、並びは変わらず、知らせ {changes} 回、ドラッグは続く ({strip.IsPaneDragging})");
            changes = Counting(rig, () => row.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
            Isolation.Check(SameOrder(g, panes.ToArray()) && changes == 0 && strip.IsPaneDragging,
                $"(10) 途中にメニューの「{row.Header}」: 何も起きない (知らせ {changes} 回、ドラッグは続く {strip.IsPaneDragging})");
        }
        finally
        {
            strip.CancelPaneDrag();
            rig.Settle();
        }
    }

    // ---- 11: 始まらないとき (見張り) ----

    private static void CheckNotStarting(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        var single = main.Groups.Single(x => x.Name == Single);
        Switch(rig.Session, single);
        var only = single.Panes[0];
        NotStarting(rig, only, "1 ペインの親タブ");
        Switch(rig.Session, g);

        main.ActivatePaneNumber(1);
        rig.Settle();
        main.ToggleSpotlight();
        rig.Settle();
        var active = main.ActivePane!;
        CheckGripHidden(rig, active, "スポットライトの間");
        NotStarting(rig, active, "スポットライトの間");
        main.ToggleSpotlight();
        rig.Settle();
    }

    private static void NotStarting(Rig rig, PaneViewModel pane, string label)
    {
        var strip = rig.Strip(pane);
        var down = PressBackground(strip);
        var p = Surface(strip).TranslatePoint(BackgroundPoint(strip), strip);
        var moved = MoveBy(rig, strip, p, 0, 30);
        strip.PaneDragUpCore(rig.InWindow(strip, new Point(p.X, p.Y + 30)));
        Isolation.Check(!down && !moved && !strip.IsPaneDragging && !pane.IsSwapDragSource,
            $"(11) 見張り: {label}の余白で押す → false ({down})、動かしても何も起きない ({moved}・{strip.IsPaneDragging})");
    }

    // ---- 12: タブが行を埋めたペイン ----

    private static void CheckFullRow(Rig rig, GroupViewModel g)
    {
        var main = rig.Main;
        var panes = g.Panes.ToList();
        var p = panes[0];
        var rows = main.Settings.Tabs.MaxRows;
        try
        {
            main.Settings.Tabs.MaxRows = 1;
            for (var i = 0; i < 12; i++)
            {
                p.NewTab();
            }
            rig.Settle();
            foreach (var s in Probe.Descendants<TabStrip>(rig.Window))
            {
                s.ApplyTabSettings();
            }
            rig.Settle();
            var strip = rig.Strip(p);
            var grip = Grip(strip);
            if (!Isolation.Check(strip.MoreButton.IsVisible && grip.IsVisible,
                    $"(12) 行の上限 1 でタブ {p.Tabs.Count} 個: 「他 N ▾」が出て行が埋まり ({strip.MoreButton.IsVisible})、印が見えている ({grip.IsVisible})"))
            {
                return;
            }
            var started = BeginFromGrip(rig, p);
            var target = rig.Center(ListOf(rig.View(panes[1])));
            strip.PaneDragMoveCore(true, rig.Window.TranslatePoint(target, strip), target);
            var up = strip.PaneDragUpCore(target);
            rig.Settle();
            Isolation.Check(started && up && SameOrder(g, panes[1], panes[0], panes[2], panes[3]),
                $"(12) 行が埋まったペインの印から: 始まる {started}、離して入れ替わる {up} ([{Order(g, panes)}])");
        }
        finally
        {
            main.Settings.Tabs.MaxRows = rows;
            foreach (var s in Probe.Descendants<TabStrip>(rig.Window))
            {
                s.ApplyTabSettings();
            }
            rig.Settle();
        }
    }

    // ---- 13: 今までどおり (見張り) と、印のダブルクリック ----

    private static void CheckUnchanged(Rig rig, GroupViewModel g)
    {
        var panes = g.Panes.ToList();
        var p = panes[2];
        var strip = rig.Strip(p);
        var tabs = p.Tabs.Count;

        // 余白を押して、動かさずに離す
        var down = PressBackground(strip);
        var up = strip.PaneDragUpCore(rig.InWindow(Surface(strip), BackgroundPoint(strip)));
        rig.Settle();
        Isolation.Check(down && !up && SameOrder(g, panes.ToArray()) && p.Tabs.Count == tabs && NoMarks(g, rig),
            $"(13) 見張り: 余白を押して動かさずに離す → 何も変わらない (押す {down}、離す {up}、タブ {p.Tabs.Count} / {tabs})");

        // 余白のダブルクリック
        var bg = BackgroundPoint(strip);
        strip.StripMouseDownCore(HitIn(strip, bg), bg, MouseButton.Left, 1);
        strip.StripMouseDownCore(HitIn(strip, bg), bg, MouseButton.Left, 2);
        rig.Settle();
        Isolation.Check(p.Tabs.Count == tabs + 1, $"(13) 見張り: 余白のダブルクリックで新しいタブが 1 つ開く ({tabs} → {p.Tabs.Count})");

        // 余白の中クリック: 閉じたタブを戻す
        p.CloseTab(p.Tabs.Last());
        rig.Settle();
        var closed = p.Tabs.Count;
        bg = BackgroundPoint(strip);
        strip.StripMouseDownCore(HitIn(strip, bg), bg, MouseButton.Middle, 1);
        rig.Settle();
        Isolation.Check(p.Tabs.Count == closed + 1, $"(13) 見張り: 余白の中クリックで閉じたタブが戻る ({closed} → {p.Tabs.Count})");

        // 印のダブルクリック (コントローラーの裁定 1): 新しいタブを開かない
        var before = p.Tabs.Count;
        var grip = Grip(strip);
        var inSurface = grip.TranslatePoint(GripPoint, Surface(strip));
        strip.StripMouseDownCore(grip, inSurface, MouseButton.Left, 1);
        strip.StripMouseDownCore(grip, inSurface, MouseButton.Left, 2);
        rig.Settle();
        Isolation.Check(p.Tabs.Count == before, $"(13) 印の上のダブルクリックでは、タブの数が増えない ({before} → {p.Tabs.Count})");
    }
}
