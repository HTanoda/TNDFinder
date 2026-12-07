using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// tab-drag-lift (0.2.3 Task 11、J05、設計書 5.3): 子タブをつかむと、写しが窓の中の重ね層 (<see cref="DragLiftLayer"/>) に出てポインターに付き、
/// ほかのタブが薄くなり、離す・取りやめで何も残らないことを主張する。自分の窓を画面外にもう 1 つ開く。
/// 作業場 (フォルダーは架空。今回の作業フォルダーの下の <c>tab-drag-lift</c>): 親タブ 1「持ち上げの確認_1」= 左右 2 分割、ペイン A・B (各 4 タブ)。
/// 親タブ 2「持ち上げの確認_2」= 1 ペイン (2 タブ)。
/// 本物のマウスは使わない: 押下 (<see cref="TabStrip.LeftDownCore"/>) → <see cref="TabStrip.StartDrag"/> → <see cref="TabStrip.DragTo"/> →
/// <see cref="TabStrip.DropAt"/> / <see cref="TabStrip.CancelDrag"/> を直接呼ぶ。マウスの取り込みは <see cref="MouseCaptureSeam"/> の記録だけ
/// (<see cref="HarnessCapture"/>。窓を作る前に Session が主張する)。取り込みの喪失は <see cref="TabStrip.OnLostCaptureCore"/> を直接呼ぶ。
/// 動きは <see cref="DragLiftLayer.MotionEnabled"/> を差し替える: ほとんどの主張は「動きなし」(拡大なし・離すと同期で消える)、(a2)(g)(g2) だけ「動きあり」。
/// (0) しきい値の手前で離す: 取り込み・写し・薄さが無く、タブはアクティブになる (クリックのまま)。
/// (a) つかむ: 写しが出る (動きなしは元のタブと同じ大きさ)、取り込みの記録が 1 回で、差し込み口は本物でない。
/// (b) つかんだタブは IsDragSource (中身が見えず薄い枠、幅は同じ)、親タブの見える全部のペインが TabDragDim、ほかのタブの中身の不透明度が DragDimOpacity。
/// (h) ハイコントラスト (--high-contrast) では TabDragDim を立てない (つかんだタブの枠だけ)。
/// (c) 動かす: 写しの左上が「ポインター − つかんだ位置のずれ」。動かしてもタブの列とペインの配置の計算は有効のまま。
/// (i) 写しの上の点への窓のヒット テストは、写し (重ね層) に当たらない。
/// (d) 自分のタブの帯の別の位置へ落とす: 並びが期待どおり、何も残らない。(e) 取りやめ (Esc の経路): 並びは変わらず、何も残らない。
/// (f) ドラッグの途中で、分割を変える・別の親タブへ切り替える・取り込みを失う: どれも取りやめになり何も残らない (隠れたペインにも薄さが残らない)。
/// (a2) 動きあり: 写しは DragLiftScale 倍。(g) 動きありで落とす: 1000 ms 以内に写しが消え、何も残らない。
/// (g2) 動きありで落とした直後 (写しが落ち着く途中) に次のタブをつかむ: 写しは 1 つだけ、前の落としの結果は入っている。
/// 画像: 動かしている途中 (動きなし <c>moving</c>、動きあり <c>moving-motion</c>。窓の全体と、タブの帯の 2 倍の切り抜き)。
/// </summary>
internal sealed class TabDragLiftScene : IScene
{
    public const string Group1 = "持ち上げの確認_1";
    public const string Group2 = "持ち上げの確認_2";

    public string Name => "tab-drag-lift";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now));
        if (session is null)
        {
            return;
        }
        var defaultMotion = DragLiftLayer.MotionEnabled;
        var run = new Runner(context, session);
        try
        {
            DragLiftLayer.MotionEnabled = () => false;
            run.All();
        }
        finally
        {
            DragLiftLayer.MotionEnabled = defaultMotion;
            run.CancelAll();
        }
        Isolation.Check(ReferenceEquals(DragLiftLayer.MotionEnabled, defaultMotion), "動きの差し込み口を既定に戻した");
    }

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var root = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "tab-drag-lift");
        TabModel Tab(string name)
        {
            var path = Path.Combine(root, name);
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, "資料_01.txt"), new byte[64]);
            }
            return new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now };
        }
        PaneModel Pane(params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = 0 };
        var g1 = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Group1,
            Layout = PaneLayout.Default(SplitKind.Cols2),
            Panes = new List<PaneModel>
            {
                Pane(Tab("A1_見積"), Tab("A2_見積"), Tab("A3_見積"), Tab("A4_見積")),
                Pane(Tab("B1_報告書"), Tab("B2_報告書"), Tab("B3_報告書"), Tab("B4_報告書")),
            },
        };
        var g2 = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Group2,
            Layout = PaneLayout.Default(SplitKind.Single),
            Panes = new List<PaneModel> { Pane(Tab("C1_図面"), Tab("C2_図面")) },
        };
        return new Workspace { Groups = new List<GroupModel> { g1, g2 }, Favorites = new List<Favorite>() };
    }

    private sealed class Runner(SceneContext context, Session session)
    {
        private readonly MainViewModel _main = session.Main;
        private readonly Window _window = session.Window;
        private readonly bool _hc = context.HighContrast;
        private GroupViewModel G1 => _main.Groups[0];
        private GroupViewModel G2 => _main.Groups[1];
        private PaneViewModel A => G1.Panes[0];
        private PaneViewModel B => G1.Panes[1];
        private TabStrip StripA => PaneChecks.StripOf(GroupViewsChecks.ViewOf(_window, A)!);
        private TabStrip StripB => PaneChecks.StripOf(GroupViewsChecks.ViewOf(_window, B)!);
        private DragLiftLayer? Layer => DragLiftLayer.Find(_window);

        public void All()
        {
            if (!Isolation.Check(G1.Panes.Count == 2 && A.Tabs.Count == 4 && B.Tabs.Count == 4 && G2.Panes.Count == 1,
                    $"始め: 親タブ 1 は 2 ペイン・各 4 タブ、親タブ 2 は 1 ペイン ({G1.Panes.Count} / {A.Tabs.Count} / {B.Tabs.Count} / {G2.Panes.Count})"))
            {
                return;
            }
            if (!Isolation.Check(Layer is { IsHitTestVisible: false }, "持ち上げの重ね層 (DragLiftLayer) が主窓の中にあり、ヒット テストを取らない"))
            {
                return;
            }
            Isolation.Check(!MouseCaptureSeam.IsReal, "マウスの取り込みの差し込み口はハーネスの記録だけ (ドラッグの前)");
            ClickBelowThreshold();
            if (!LiftAndMove())
            {
                return;
            }
            DropOnOwnStrip();
            ExitsWithLine();
            WheelWhileDragging();
            CancelEsc();
            CancelBySplit();
            CancelByGroupSwitch();
            CancelByLostCapture();
            CaptureFails();
            WithMotion();
            MiddleAndCloseStillWork();
        }

        // ---- (k) 取り込みに失敗する ----

        private void CaptureFails()
        {
            var tab = A.Tabs[1];
            var captures = HarnessCapture.Captures;
            var failed = HarnessCapture.Failed;
            try
            {
                HarnessCapture.FailNext = true;
                var (root, grab) = Press(StripA, tab);
                // しきい値を超える最初の移動が StartDrag を呼び、取り込みに失敗する: その移動は処理していない (false。知らせを呑まない。0.2.3 Task 12 で直した)
                var first = new Point(grab.X + 20, grab.Y);
                var firstMove = StripA.MoveCore(true, root.TranslatePoint(first, StripA), InWindow(root, first));
                Isolation.Check(!firstMove, $"(k) 取り込みに失敗した最初の移動は処理済みにしない (MoveCore {firstMove})");
                var layer = Layer!;
                var shown = layer.IsActive || layer.Children.Count > 0 || G1.Panes.Any(p => p.TabDragDim) || tab.IsDragSource;
                // 押下ごと外れている: 続けて動かしてもドラッグにならない
                var far = new Point(grab.X + 40, grab.Y + 40);
                var movedAfter = StripA.MoveCore(true, root.TranslatePoint(far, StripA), InWindow(root, far));
                Isolation.Check(HarnessCapture.Failed == failed + 1 && HarnessCapture.Captures == captures && !shown && !StripA.IsDragging && !movedAfter && !layer.IsActive,
                    $"(k) 取り込みに失敗: 答えた失敗 {HarnessCapture.Failed - failed} 回・記録した取り込み {HarnessCapture.Captures - captures} 回、写し・薄さ・つかんだ印 {(shown ? "あり" : "なし")}、" +
                    $"ドラッグ中 {StripA.IsDragging}、続けて動かしてもドラッグにならない ({!movedAfter})");
            }
            finally
            {
                HarnessCapture.FailNext = false;
            }
            Nothing("(k) 取り込みに失敗したあと");
        }

        // ---- (m) 中クリックと × は今までどおり ----

        private void MiddleAndCloseStillWork()
        {
            var surface = (FrameworkElement)StripA.FindName("Surface")!;
            var captures = HarnessCapture.Captures;
            var count = A.Tabs.Count;

            // 中クリック: 本物の処理 (OnStripMouseDownCore) と同じ入口で、当たったタブを閉じる
            var middle = A.Tabs[3];
            var root = PaneChecks.RootOf(StripA, middle);
            var title = PaneChecks.Part<TextBlock>(root, "TitleText");
            var handled = StripA.StripMouseDownCore(title, root.TranslatePoint(new Point(root.ActualWidth / 2, root.ActualHeight / 2), surface), System.Windows.Input.MouseButton.Middle, 1);
            Ui.WaitUntil(() => !A.Tabs.Contains(middle), 2000);
            Isolation.Check(handled && !A.Tabs.Contains(middle) && A.Tabs.Count == count - 1,
                $"(m) 中クリックでタブ ({middle.Title}) を閉じる (処理 {handled}、タブ {count} → {A.Tabs.Count})");

            // ×: ボタンの Click (本物の押下で出る知らせ) を出す。マウスもフォーカスも動かさない
            var closing = A.Tabs[0];
            var closeRoot = PaneChecks.RootOf(StripA, closing);
            var button = PaneChecks.Part<Button>(closeRoot, "CloseButton");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
            Ui.WaitUntil(() => !A.Tabs.Contains(closing), 2000);
            Isolation.Check(!A.Tabs.Contains(closing) && A.Tabs.Count == count - 2,
                $"(m) × でタブ ({closing.Title}) を閉じる (タブ {count - 1} → {A.Tabs.Count})");
            Isolation.Check(HarnessCapture.Captures == captures, $"(m) 中クリックと × は取り込まない (記録 {HarnessCapture.Captures - captures} 回)");
            Nothing("(m) 閉じたあと");
        }

        public void CancelAll()
        {
            foreach (var pane in _main.Groups.SelectMany(g => g.Panes))
            {
                if (GroupViewsChecks.ViewOf(_window, pane) is { } view)
                {
                    PaneChecks.StripOf(view).CancelDrag();
                }
            }
            Layer?.Clear();
            Ui.Pump();
        }

        // ---- 道具 ----

        /// <summary>タブ <paramref name="tab"/> の中央を押す (本物の押下と同じく、当たった要素は名前の TextBlock)。返すのはタブの枠と、枠の中の押した点。</summary>
        private (Border Root, Point Grab) Press(TabStrip strip, TabViewModel tab)
        {
            var root = PaneChecks.RootOf(strip, tab);
            var title = PaneChecks.Part<TextBlock>(root, "TitleText");
            var surface = (FrameworkElement)strip.FindName("Surface")!;
            var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
            strip.LeftDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
            return (root, grab);
        }

        /// <summary>タブの枠の中の点の、窓の座標 (DragTo / DropAt に渡す)。</summary>
        private Point InWindow(FrameworkElement e, Point p) => e.TranslatePoint(p, _window);

        /// <summary>ペインの一覧の中央 (窓の座標)。</summary>
        private Point ListCenter(PaneViewModel pane)
        {
            var list = GroupViewsChecks.ListOf(GroupViewsChecks.ViewOf(_window, pane)!);
            return InWindow(list, new Point(list.ActualWidth / 2, list.ActualHeight / 2));
        }

        private static List<string> Names(PaneViewModel pane) => pane.Tabs.Select(t => Path.GetFileName(t.IntendedPath)).ToList();

        private static StackPanel ContentOf(Border root) => PaneChecks.Part<StackPanel>(root, "Content");

        /// <summary>何も残っていない: 写し・薄さ・つかんだ印・線・取り込みが 1 つも無い。</summary>
        private void Nothing(string label)
        {
            Ui.Pump();
            var layer = Layer!;
            var dimmed = _main.Groups.SelectMany(g => g.AllPanes).Where(p => p.TabDragDim).ToList();
            var sources = _main.Groups.SelectMany(g => g.AllPanes).SelectMany(p => p.Tabs).Where(t => t.IsDragSource).ToList();
            var strips = new[] { StripA, StripB };
            var lines = strips.Count(s => s.IsDropLineVisible || s.DropTarget is not null || s.DropIndex >= 0);
            var faded = strips.SelectMany(PaneChecks.TabRoots).Count(r => Math.Abs(ContentOf(r).Opacity - 1) > 0.001);
            var frames = _main.Groups.SelectMany(g => g.AllPanes).Count(p => p.IsTabDropTarget);
            Isolation.Check(!layer.IsActive && layer.Children.Count == 0 && dimmed.Count == 0 && sources.Count == 0 && lines == 0 && faded == 0 && frames == 0 && HarnessCapture.Held == 0
                    && !layer.IsDropLineShown,
                $"{label}: 何も残らない (写し {(layer.IsActive ? "あり" : "なし")}・子 {layer.Children.Count}、薄いペイン {dimmed.Count}、つかんだ印 {sources.Count}、" +
                $"線 {lines}、層の線 {layer.IsDropLineShown}、中身が薄いタブ {faded}、落ちる先の枠 {frames}、取り込んだまま {HarnessCapture.Held})");
        }

        /// <summary>押して StartDrag し、一覧の上へ動かす。返すのは押したタブの枠と押した点。</summary>
        private (Border Root, Point Grab) Lift(TabStrip strip, TabViewModel tab, PaneViewModel over)
        {
            var pressed = Press(strip, tab);
            strip.StartDrag();
            strip.DragTo(ListCenter(over));
            Ui.Pump();
            return pressed;
        }

        // ---- (0) しきい値の手前 ----

        private void ClickBelowThreshold()
        {
            var tab = A.Tabs[1];
            var captures = HarnessCapture.Captures;
            var (root, grab) = Press(StripA, tab);
            var inStrip = root.TranslatePoint(new Point(grab.X + 1, grab.Y + 1), StripA);
            var moved = StripA.MoveCore(true, inStrip, InWindow(root, new Point(grab.X + 1, grab.Y + 1)));
            var copyWhilePressed = Layer!.Children.Count;
            var dimWhilePressed = A.TabDragDim || B.TabDragDim || tab.IsDragSource;
            var dragged = StripA.LeftUpCore(InWindow(root, grab));
            Ui.Pump();
            Isolation.Check(!moved && !dragged && HarnessCapture.Captures == captures && copyWhilePressed == 0 && !dimWhilePressed && ReferenceEquals(A.ActiveTab, tab),
                $"(0) しきい値の手前で離す: ドラッグにならず (動かす {moved}・離す {dragged})、取り込みの記録 {HarnessCapture.Captures - captures} 回、写し {copyWhilePressed}、" +
                $"薄さ・つかんだ印 {(dimWhilePressed ? "あり" : "なし")}、押したタブ ({tab.Title}) がアクティブ ({A.ActiveTab?.Title})");
            Nothing("(0)");
        }

        // ---- (a)(b)(h)(c)(i) と画像 ----

        private bool LiftAndMove()
        {
            var tab = A.Tabs[0];
            var layer = Layer!;
            var captures = HarnessCapture.Captures;
            var (root, grab) = Press(StripA, tab);
            // 押したタブはアクティブになる: その配置のあとの幅 (つかむ前に利用者が見ている幅)
            Ui.Pump();
            var width0 = root.ActualWidth;
            var height0 = root.ActualHeight;
            StripA.StartDrag();
            var bounds = layer.CopyBounds;
            var ok = Isolation.Check(layer.IsActive && layer.Children.Count == 1 && Math.Abs(bounds.Width - width0) < 0.01 && Math.Abs(bounds.Height - height0) < 0.01,
                $"(a) つかむ: 写しが重ね層に 1 つ出る (子 {layer.Children.Count})、動きなしでは拡大しない: 写し {bounds.Width:0.##}×{bounds.Height:0.##} = 元のタブ {width0:0.##}×{height0:0.##}");
            ok &= Isolation.Check(HarnessCapture.Captures == captures + 1 && ReferenceEquals(HarnessCapture.LastTarget, StripA) && !MouseCaptureSeam.IsReal && MouseCaptureSeam.RealCalls == 0,
                $"(a) 取り込みの記録が 1 回 ({HarnessCapture.Captures - captures} 回、宛先 {HarnessCapture.LastTarget?.GetType().Name})、差し込み口は本物でない、本物の呼び出し {MouseCaptureSeam.RealCalls} 回");
            if (!ok)
            {
                return false;
            }
            var effect = layer.Copy?.Effect;
            if (_hc)
            {
                Isolation.Check(effect is null, $"(h) ハイコントラスト: 写しに影を付けない ({effect?.GetType().Name ?? "なし"})");
            }
            else
            {
                Isolation.Check(effect is System.Windows.Media.Effects.DropShadowEffect { BlurRadius: DesignTokens.DragShadowBlur } shadow
                        && shadow.Color == new System.Windows.Media.Effects.DropShadowEffect().Color && layer.Effect is null && _window.Effect is null,
                    $"(a) 写しの影は写しだけに付く既定の色の DropShadowEffect (写し {effect?.GetType().Name ?? "なし"}、層 {layer.Effect?.GetType().Name ?? "なし"}、窓 {_window.Effect?.GetType().Name ?? "なし"})");
            }
            var start = root.TranslatePoint(new Point(0, 0), layer);
            Isolation.Check(Math.Abs(bounds.X - start.X) < 0.01 && Math.Abs(bounds.Y - start.Y) < 0.01,
                $"(a) 写しは元のタブと同じ位置に出る ({bounds.X:0.##}, {bounds.Y:0.##}) = ({start.X:0.##}, {start.Y:0.##})");
            Ui.Pump();

            var others = new[] { StripA, StripB }.SelectMany(PaneChecks.TabRoots).Where(r => !ReferenceEquals(r.DataContext, tab)).ToList();
            var dimmedContents = others.Count(r => Math.Abs(ContentOf(r).Opacity - DesignTokens.DragDimOpacity) < 0.001);
            var plainContents = others.Count(r => Math.Abs(ContentOf(r).Opacity - 1) < 0.001);
            Isolation.Check(tab.IsDragSource && Math.Abs(ContentOf(root).Opacity) < 0.001 && PaneChecks.Is(root.BorderBrush, ThemeService.StrokeKey)
                    && PaneChecks.IsTransparent(root.Background) && Math.Abs(root.ActualWidth - width0) < 0.01,
                $"(b) つかんだタブ: IsDragSource {tab.IsDragSource}、中身の不透明度 {ContentOf(root).Opacity:0.##} (見えない)、枠 {PaneChecks.Describe(root.BorderBrush)} (Tnd.Stroke)、" +
                $"地 {PaneChecks.Describe(root.Background)} (透明)、幅 {root.ActualWidth:0.##} (つかむ前 {width0:0.##})");
            if (_hc)
            {
                Isolation.Check(!A.TabDragDim && !B.TabDragDim && plainContents == others.Count,
                    $"(h) ハイコントラスト: TabDragDim を立てない (A {A.TabDragDim} / B {B.TabDragDim})、ほかのタブ {others.Count} 個の中身はどれも不透明度 1 ({plainContents} 個)");
            }
            else
            {
                Isolation.Check(A.TabDragDim && B.TabDragDim && G1.Panes.All(p => p.TabDragDim) && !G2.Panes.Any(p => p.TabDragDim),
                    $"(b) 親タブ 1 の見える全部のペインが TabDragDim (A {A.TabDragDim} / B {B.TabDragDim})、親タブ 2 のペインは立たない");
                Isolation.Check(others.Count == 7 && dimmedContents == others.Count,
                    $"(b) ほかのタブ {others.Count} 個 (A の 3 + B の 4) の中身の不透明度が {DesignTokens.DragDimOpacity} ({dimmedContents} 個)");
            }

            // (c) 動かす: 一覧の上 (ペイン B) へ。動かしたあと、配置の計算をやり直していない (無効になっていない)
            var pointer = ListCenter(B);
            StripA.DragTo(pointer);
            var layouts = new FrameworkElement[] { StripA.RowPanel!, StripB.RowPanel!, StripA, StripB, GroupViewsChecks.ViewOf(_window, A)!, GroupViewsChecks.ViewOf(_window, B)! };
            var invalid = layouts.Count(e => !e.IsMeasureValid || !e.IsArrangeValid);
            var expected = _window.TranslatePoint(pointer, layer) - (Vector)grab;
            var moved = layer.CopyBounds;
            Isolation.Check(Math.Abs(moved.X - expected.X) < 0.01 && Math.Abs(moved.Y - expected.Y) < 0.01,
                $"(c) 写しの左上 = ポインター − つかんだ位置のずれ ({moved.X:0.##}, {moved.Y:0.##}) = ({expected.X:0.##}, {expected.Y:0.##})");
            Isolation.Check(invalid == 0, $"(c) 写しを動かしても、タブの列・タブバー・ペインの配置の計算は有効のまま (無効 {invalid} 個)");

            // (i) 写しの中央への窓のヒット テストは重ね層に当たらない
            var center = layer.TranslatePoint(new Point(moved.X + moved.Width / 2, moved.Y + moved.Height / 2), _window);
            var hit = VisualTreeHelper.HitTest(_window, center)?.VisualHit;
            var onLayer = hit is not null && (ReferenceEquals(hit, layer) || layer.IsAncestorOf(hit));
            Isolation.Check(hit is not null && !onLayer,
                $"(i) 写しの中央 ({center.X:0}, {center.Y:0}) への窓のヒット テストは写しに当たらない (当たったのは {hit?.GetType().Name ?? "なし"})");

            Shoot("moving");
            StripA.CancelDrag();
            Nothing("(a)-(c) のあと取りやめ");
            return true;
        }

        // ---- (d) 自分のタブの帯の別の位置へ落とす ----

        private void DropOnOwnStrip()
        {
            var tab = A.Tabs[0];
            var before = Names(A);
            Lift(StripA, tab, B);
            // 4 枚目の左の 4 分の 1 (挿入位置 3 = 4 枚目の前)
            var fourth = PaneChecks.RootOf(StripA, A.Tabs[3]);
            var at = InWindow(fourth, new Point(fourth.ActualWidth / 4, fourth.ActualHeight / 2));
            StripA.DragTo(at);
            var index = StripA.DropIndex;
            var target = StripA.DropTarget;
            Ui.Pump();
            // (n1) 線は写しより上: 帯の線と同じ所に、層が写しの後に線を描く (0.2.3 最終の直し F1)
            LiftLineChecks.OnTop(_window, Layer!, StripLine(StripA), "(n1) 自分の帯の上");
            Shoot("own-strip");
            StripA.DropAt(at);
            Ui.Pump();
            var expected = before.ToList();
            expected.Remove(Path.GetFileName(tab.IntendedPath));
            expected.Insert(2, Path.GetFileName(tab.IntendedPath));
            var after = Names(A);
            Isolation.Check(index == 3 && ReferenceEquals(target, StripA) && after.SequenceEqual(expected),
                $"(d) 自分の帯の 4 枚目の前へ落とす: 挿入位置 {index} (期待 3)、落とす先は自分の帯 {ReferenceEquals(target, StripA)}、並び {string.Join(",", after)} (期待 {string.Join(",", expected)})");
            Nothing("(d) 落としたあと");
        }

        // ---- (p) 子タブのドラッグ中のホイール (0.2.3 最終の直し F5): どのタブバーでも何もしない。終われば今までどおり ----

        private void WheelWhileDragging()
        {
            var tabs = A.Settings.Tabs;
            var oldWheel = tabs.WheelOnTabBar;
            var scrollerA = (System.Windows.Controls.ScrollViewer)StripA.FindName("Scroller")!;
            try
            {
                // 切り替えの設定で確かめる (タブ 4 つは 1 行に収まり、送りでは変化が見えない)
                tabs.WheelOnTabBar = "Switch";
                var tab = A.Tabs[1];
                Lift(StripA, tab, B);
                var activeA = A.ActiveTab;
                var activeB = B.ActiveTab;
                var offset = scrollerA.VerticalOffset;
                var handledA = StripA.WheelCore(-120, StripA);
                var handledB = StripB.WheelCore(-120, StripB);
                Ui.Pump();
                Isolation.Check(StripA.IsDragging && handledA && handledB && ReferenceEquals(A.ActiveTab, activeA) && ReferenceEquals(activeA, tab) && ReferenceEquals(B.ActiveTab, activeB)
                        && Math.Abs(scrollerA.VerticalOffset - offset) < 0.01,
                    $"(p) ドラッグ中のホイール (切り替えの設定、下へ 1 段): 処理済み (A {handledA} / B {handledB})、アクティブなタブは変わらない (A {A.ActiveTab?.Title}、期待 {tab.Title} / B {B.ActiveTab?.Title})、" +
                    $"行の送り {offset:0.#} → {scrollerA.VerticalOffset:0.#}");
                StripA.CancelDrag();
                Nothing("(p) ドラッグ中のホイールのあと");
                var after = StripA.WheelCore(-120, StripA);
                Ui.Pump();
                var next = A.Tabs[2];
                Isolation.Check(after && ReferenceEquals(A.ActiveTab, next),
                    $"(p) ドラッグが終わったあとのホイール (下へ 1 段) は今までどおり次のタブへ切り替える (処理 {after}、アクティブ {A.ActiveTab?.Title}、期待 {next.Title})");
            }
            finally
            {
                tabs.WheelOnTabBar = oldWheel;
                A.ActivateTab(A.Tabs[0]);
                Ui.Pump();
            }
        }

        private static FrameworkElement StripLine(TabStrip strip) => (FrameworkElement)strip.FindName("DropIndicator")!;

        // ---- (n2) 線が出ている間の出口 (0.2.3 最終の直し F1): 層の線も同時に消える ----

        private void ExitsWithLine()
        {
            void LineOnOwnStrip(string label)
            {
                Lift(StripA, A.Tabs[0], B);
                var third = PaneChecks.RootOf(StripA, A.Tabs[2]);
                StripA.DragTo(InWindow(third, new Point(third.ActualWidth / 4, third.ActualHeight / 2)));
                Ui.Pump();
                LiftLineChecks.OnTop(_window, Layer!, StripLine(StripA), label);
            }
            var before = Names(A);
            LineOnOwnStrip("(n2) 取り込みの喪失の前");
            StripA.OnLostCaptureCore();
            Nothing("(n2) 線が出ている間に取り込みを失ったあと");
            LineOnOwnStrip("(n2) Esc の前");
            StripA.CancelDrag();
            Nothing("(n2) 線が出ている間の Esc のあと");
            Isolation.Check(Names(A).SequenceEqual(before), $"(n2) 取りやめ 2 回: 並びは変わらない ({string.Join(",", Names(A))})");
            var bPane = B;
            LineOnOwnStrip("(n2) 分割を変える前");
            var settled = HiddenPanesChecks.ChangeSplit(session, G1, SplitKind.Single, 1);
            Isolation.Check(settled, "(n2) 線が出ている間に 1 ペインへ変えた");
            NothingOne("(n2) 線が出ている間に分割を変えたあと");
            Isolation.Check(HiddenPanesChecks.ChangeSplit(session, G1, SplitKind.Cols2, 2) && ReferenceEquals(B, bPane), "(n2) 左右 2 分割へ戻した (ペイン B は同じ物)");
            Nothing("(n2) 戻したあと");
        }

        // ---- (e) 取りやめ (Esc の経路) ----

        private void CancelEsc()
        {
            var before = Names(A);
            Lift(StripA, A.Tabs[1], B);
            StripA.DragTo(InWindow(PaneChecks.RootOf(StripA, A.Tabs[3]), new Point(2, 13)));
            StripA.CancelDrag();
            Ui.Pump();
            Isolation.Check(Names(A).SequenceEqual(before), $"(e) 取りやめ: 並びは変わらない ({string.Join(",", Names(A))})");
            Nothing("(e) 取りやめのあと");
        }

        // ---- (f) 途中で分割・親タブの切り替え・取り込みの喪失 ----

        private void CancelBySplit()
        {
            var bPane = B;
            Lift(StripA, A.Tabs[0], B);
            var dimmedBefore = _hc || bPane.TabDragDim;
            // ポインターは B の一覧の上: 落ちる先の枠が B に立っている (0.2.3 Task 12)
            var framedBefore = bPane.IsTabDropTarget;
            var settled = HiddenPanesChecks.ChangeSplit(session, G1, SplitKind.Single, 1);
            Isolation.Check(settled && dimmedBefore && framedBefore && G1.HiddenPanes.Contains(bPane) && !bPane.TabDragDim && !bPane.IsTabDropTarget,
                $"(f1) ドラッグの途中で 1 ペインへ: ペイン B は非表示になり ({G1.HiddenPanes.Contains(bPane)})、その薄さも枠も残らない (薄さ 前 {dimmedBefore} → {bPane.TabDragDim}、枠 前 {framedBefore} → {bPane.IsTabDropTarget})");
            NothingOne("(f1) 分割を変えたあと");
            Isolation.Check(HiddenPanesChecks.ChangeSplit(session, G1, SplitKind.Cols2, 2) && ReferenceEquals(B, bPane), "(f1) 左右 2 分割へ戻した (ペイン B は同じ物)");
            Nothing("(f1) 戻したあと");
        }

        /// <summary>1 ペインのとき (B の表示が無い) の「何も残らない」。</summary>
        private void NothingOne(string label)
        {
            Ui.Pump();
            var layer = Layer!;
            var dimmed = _main.Groups.SelectMany(g => g.AllPanes).Count(p => p.TabDragDim);
            var sources = _main.Groups.SelectMany(g => g.AllPanes).SelectMany(p => p.Tabs).Count(t => t.IsDragSource);
            var frames = _main.Groups.SelectMany(g => g.AllPanes).Count(p => p.IsTabDropTarget);
            var strip = StripA;
            Isolation.Check(!layer.IsActive && layer.Children.Count == 0 && dimmed == 0 && sources == 0 && frames == 0 && !strip.IsDropLineVisible && strip.DropTarget is null && HarnessCapture.Held == 0
                    && !layer.IsDropLineShown,
                $"{label}: 何も残らない (写し {layer.Children.Count}、薄いペイン {dimmed}、つかんだ印 {sources}、落ちる先の枠 {frames}、線 {strip.IsDropLineVisible}、層の線 {layer.IsDropLineShown}、取り込んだまま {HarnessCapture.Held})");
        }

        private void CancelByGroupSwitch()
        {
            Lift(StripA, A.Tabs[0], B);
            Isolation.Check(B.IsTabDropTarget, $"(f2) 切り替えの前: B の一覧の上で、B に落ちる先の枠が立っている ({B.IsTabDropTarget})");
            G2.ActivateCommand.Execute(null);
            // 切り替えのあと、親タブ 1 の表示が隠れる (隠れたタブバーが後始末をする) まで待つ
            var switched = Ui.WaitUntil(() => ReferenceEquals(_main.ActiveGroup, G2) && Session.VisibleTabsSettled(_main)
                                              && GroupViewsChecks.ViewOf(_window, A) is not { IsVisible: true }, 10_000);
            var layer = Layer!;
            var dimmed = _main.Groups.SelectMany(g => g.AllPanes).Count(p => p.TabDragDim);
            var sources = _main.Groups.SelectMany(g => g.AllPanes).SelectMany(p => p.Tabs).Count(t => t.IsDragSource);
            var frames = _main.Groups.SelectMany(g => g.AllPanes).Count(p => p.IsTabDropTarget);
            Isolation.Check(switched && !layer.IsActive && layer.Children.Count == 0 && dimmed == 0 && sources == 0 && frames == 0 && HarnessCapture.Held == 0 && !layer.IsDropLineShown,
                $"(f2) ドラッグの途中で親タブ 2 へ切り替え: 何も残らない (写し {layer.Children.Count}、薄いペイン {dimmed}、つかんだ印 {sources}、落ちる先の枠 {frames}、層の線 {layer.IsDropLineShown}、取り込んだまま {HarnessCapture.Held})");
            G1.ActivateCommand.Execute(null);
            Isolation.Check(Ui.WaitUntil(() => ReferenceEquals(_main.ActiveGroup, G1) && Session.VisibleTabsSettled(_main)
                                               && GroupViewsChecks.ViewOf(_window, A) is { IsVisible: true } && GroupViewsChecks.ViewOf(_window, B) is { IsVisible: true }, 10_000),
                "(f2) 親タブ 1 へ戻した (両方のペインの表示が見える)");
            Nothing("(f2) 戻したあと");
        }

        private void CancelByLostCapture()
        {
            var before = Names(A);
            Lift(StripA, A.Tabs[0], B);
            var framed = B.IsTabDropTarget;
            StripA.OnLostCaptureCore();
            Ui.Pump();
            // 親タブ 2 へ切り替えて戻したあと (f2) なので、B のセルには親タブ 2 のペインの表示が隠れて重なっている。それに当たらず B の一覧と判定される (0.2.3 Task 12 で直した)
            var hiddenOverlap = GroupViewsChecks.PaneViews(_window).Count(v => !v.IsVisible && v.DataContext is PaneViewModel p && ReferenceEquals(p.Group, G2));
            // 測るだけ (主張しない): フィルター無しの窓のヒット テスト (0.2.2 までの判定と同じ呼び方) が、B のタブの上で何に当たるか
            var bTab = PaneChecks.RootOf(StripB, B.Tabs[1]);
            var raw = VisualTreeHelper.HitTest(_window, InWindow(bTab, new Point(bTab.ActualWidth / 2, bTab.ActualHeight / 2)))?.VisualHit;
            TabStrip? rawStrip = null;
            for (DependencyObject? d = raw; d is not null && rawStrip is null; d = VisualTreeHelper.GetParent(d))
            {
                rawStrip = d as TabStrip;
            }
            Console.WriteLine($"  info (f3) 測定: フィルター無しのヒット テストは B のタブの上で {(rawStrip is null ? "タブバーに当たらない" : ReferenceEquals(rawStrip, StripB) ? "B のタブバー" : $"別のタブバー (見えている {rawStrip.IsVisible}、親タブ {((rawStrip.DataContext as PaneViewModel)?.Group?.Name ?? "?")})")}");
            Isolation.Check(Names(A).SequenceEqual(before) && framed && !B.IsTabDropTarget,
                $"(f3) 取り込みの喪失: 並びは変わらない、B の枠は (隠れた親タブ 2 の表示 {hiddenOverlap} 個が残っていても) 立っていて ({framed}) 下りた ({!B.IsTabDropTarget})");
            Nothing("(f3) 取り込みを失ったあと");
        }

        // ---- 動きあり (a2)(g)(g2) ----

        private void WithMotion()
        {
            var layer = Layer!;
            DragLiftLayer.MotionEnabled = () => true;
            try
            {
                // (a2) 拡大と画像
                var tab = A.Tabs[0];
                var (root, _) = Lift(StripA, tab, B);
                var bounds = layer.CopyBounds;
                var w = root.ActualWidth;
                var h = root.ActualHeight;
                Isolation.Check(Math.Abs(bounds.Width - w * DesignTokens.DragLiftScale) < 0.01 && Math.Abs(bounds.Height - h * DesignTokens.DragLiftScale) < 0.01,
                    $"(a2) 動きあり: 写しは元のタブの {DesignTokens.DragLiftScale} 倍 ({bounds.Width:0.##}×{bounds.Height:0.##}、元 {w:0.##}×{h:0.##})");
                Shoot("moving-motion");

                // (g) 3 枚目の前へ落とす → 1000 ms 以内に写しが消える
                var before = Names(A);
                var third = PaneChecks.RootOf(StripA, A.Tabs[2]);
                var at = InWindow(third, new Point(third.ActualWidth / 4, third.ActualHeight / 2));
                StripA.DropAt(at);
                var activeRightAfter = layer.IsActive;
                var sourceRightAfter = tab.IsDragSource;
                var indexRightAfter = A.Tabs.IndexOf(tab);
                var dimRightAfter = G1.Panes.Any(p => p.TabDragDim);
                var heldRightAfter = HarnessCapture.Held;
                Isolation.Check(activeRightAfter && sourceRightAfter && indexRightAfter == 1 && !dimRightAfter && heldRightAfter == 0
                        && !StripA.IsDropLineVisible && !StripB.IsDropLineVisible && !layer.IsDropLineShown,
                    $"(g) 落とした直後: 写しはまだ出ていて ({activeRightAfter})、つかんだタブは新しい位置 ({indexRightAfter}、期待 1) で枠だけのまま ({sourceRightAfter})。" +
                    $"薄さ ({dimRightAfter})・線・取り込み ({heldRightAfter}) はもう無い");
                var gone = Ui.WaitUntil(() => !layer.IsActive, 1000);
                var expected = before.ToList();
                expected.Remove(Path.GetFileName(tab.IntendedPath));
                expected.Insert(1, Path.GetFileName(tab.IntendedPath));
                Isolation.Check(gone && !tab.IsDragSource && Names(A).SequenceEqual(expected),
                    $"(g) 動きありで落とす: 写しは 1000 ms 以内に消え ({gone})、そのあとタブは枠だけでない ({!tab.IsDragSource})、並び {string.Join(",", Names(A))} (期待 {string.Join(",", expected)})");
                Nothing("(g) 落ち着いたあと");

                // (g1) 動きありの取りやめ: 戻る間はつかんだタブが元の位置で枠だけ、戻ったら普通のタブ
                var cancelTab = A.Tabs[2];
                var cancelIndex = A.Tabs.IndexOf(cancelTab);
                Lift(StripA, cancelTab, B);
                StripA.CancelDrag();
                var returning = layer.IsActive;
                var frameWhileReturning = cancelTab.IsDragSource && A.Tabs.IndexOf(cancelTab) == cancelIndex;
                var returned1 = Ui.WaitUntil(() => !layer.IsActive, 1000);
                Isolation.Check(returning && frameWhileReturning && returned1 && !cancelTab.IsDragSource,
                    $"(g1) 動きありの取りやめ: 直後は写しが戻る途中 ({returning}) で、つかんだタブは元の位置で枠だけ ({frameWhileReturning})。1000 ms 以内に消え ({returned1})、枠だけでなくなる ({!cancelTab.IsDragSource})");
                Nothing("(g1) 戻ったあと");

                // (g2) 落とした直後 (動いている途中) に次のタブをつかむ
                var first = A.Tabs[0];
                Lift(StripA, first, B);
                var last = PaneChecks.RootOf(StripA, A.Tabs[3]);
                var lastAt = InWindow(last, new Point(last.ActualWidth / 4, last.ActualHeight / 2));
                var beforeDrop = Names(A);
                StripA.DropAt(lastAt);
                var settling = layer.IsActive;
                var dropped = Names(A);
                var next = A.Tabs[0];
                var (nextRoot, _) = Press(StripA, next);
                StripA.StartDrag();
                var copies = layer.Children.Count;
                var source = layer.SourceElement;
                Isolation.Check(settling && !dropped.SequenceEqual(beforeDrop) && copies == 1 && ReferenceEquals(source, nextRoot) && next.IsDragSource && !first.IsDragSource,
                    $"(g2) 落とした写しが動いている途中 ({settling}) に次のタブ ({next.Title}) をつかむ: 写しは {copies} つで次のタブの物 ({ReferenceEquals(source, nextRoot)})、" +
                    $"前の落としの結果は入っている ({string.Join(",", dropped)})");
                StripA.CancelDrag();
                var returned = Ui.WaitUntil(() => !layer.IsActive, 1000);
                Isolation.Check(returned, "(g2) 取りやめの写しは 1000 ms 以内に元の場所へ戻って消える");
                Nothing("(g2) 戻ったあと");
            }
            finally
            {
                DragLiftLayer.MotionEnabled = () => false;
            }
        }

        // ---- 画像 ----

        private void Shoot(string part)
        {
            context.Shoot(_window, part);
            // タブの帯の 2 倍の切り抜き (両方のペインのタブの列と、その下の写し)
            var root = (FrameworkElement)_window.Content;
            var a = Offset(StripA, root);
            var b = Offset(StripB, root);
            var region = new Rect(a.X, a.Y, b.X + StripB.ActualWidth - a.X, 90);
            if (!Isolation.CheckOffScreen(_window, part + " の切り抜きを書く前"))
            {
                return;
            }
            const double zoom = 2;
            var bmp = Ui.RenderWindowContent(_window, zoom);
            var rect = new Int32Rect((int)Math.Round(region.X * zoom), (int)Math.Round(region.Y * zoom),
                Math.Min((int)Math.Round(region.Width * zoom), bmp.PixelWidth - (int)Math.Round(region.X * zoom)), (int)Math.Round(region.Height * zoom));
            context.WriteImage(new CroppedBitmap(bmp, rect), part + "-strips");

            // 写しのまわりの 3 倍の切り抜き (大きさ・影・ポインターとの位置を目で見る)
            if (Layer is { IsActive: true } layer)
            {
                const double near = 3;
                var copy = layer.CopyBounds;
                var at = layer.TranslatePoint(copy.TopLeft, root);
                var box = new Rect(at.X - 12, at.Y - 12, copy.Width + 24, copy.Height + 24);
                var big = Ui.RenderWindowContent(_window, near);
                var crop = new Int32Rect((int)Math.Round(box.X * near), (int)Math.Round(box.Y * near), (int)Math.Round(box.Width * near), (int)Math.Round(box.Height * near));
                context.WriteImage(new CroppedBitmap(big, crop), part + "-copy");
            }
        }
    }
}

/// <summary>
/// tab-drag-drop-zones (0.2.3 Task 12、J02、設計書 5.3 の 3〜5): 子タブを離す所ごとの決まり。自分の窓を画面外にもう 1 つ開く。
/// 作業場 (フォルダーは架空。今回の作業フォルダーの下の <c>tab-drag-drop-zones</c>): 親タブ 1 つ「落ちる先の確認」= 2×2、ペイン A (左上)・B (右上)・C (左下)・D (右下)。
/// A: A1 (ピン留め)・A2〜A8 (移す場合が多いので多めに)。B: B1 (ピン留め)・B2〜B4。C・D は 2 タブずつ。
/// 本物のマウスは使わない (<see cref="TabDragLiftScene"/> と同じ。押下 → StartDrag → DragTo → DropAt を直接呼ぶ。取り込みは記録だけ)。
/// (a) 相手の帯の上 → 線が相手に出て、線の位置へ移る。(b) 相手の一覧の上 → 線は出ず、相手の IsTabDropTarget。離すと相手の末尾へ移り、そのタブがアクティブ。
/// (c) 自分の一覧の上 → 線も枠も無く、並びは変わらない。(d) タイトルバー・サイドバーの上 → 変わらない。(e) 窓の外 → 変わらない。
/// (f) 相手の帯の 20 px 下 (帯の扱い) → 線が相手に出る。(g) ピン留めのタブを相手の一覧の上で離す → 相手のピン留めの範囲の末尾。
/// (h) 2×2 の帯の重なり: 上のペインの一覧の下の端 (下のペインの帯の 24 px 以内) は下のペインの帯、それより上は自分の一覧 (取りやめ)。
/// (i) 枠は 1 つのペインにだけ立ち、ポインターに付いて B → D へ移り、帯の上へ出ると消える。(j) 枠が出ている間の Esc・取り込みの喪失で枠が消える。
/// (k) 動きあり: 相手の一覧の上で離すと、写しは移った後のタブの位置 (相手の帯の中) へ落ち着く。取りやめなら元の位置へ戻る。
/// どの場合も「最後の DragTo で出ていた印 (線のある帯 / 枠のあるペイン / なし) が、同じ点の DropAt で起きたことを言い当てる」ことと、離したあと何も残らないことを主張する。
/// 画像: 相手の帯の線 (<c>line-other</c>)、相手の一覧の上の枠 (<c>frame-other</c>)、自分の一覧の上の取りやめ (<c>cancel-own</c>)。
/// </summary>
internal sealed class TabDropZonesScene : IScene
{
    public const string GroupName = "落ちる先の確認";

    public string Name => "tab-drag-drop-zones";

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now));
        if (session is null)
        {
            return;
        }
        var defaultMotion = DragLiftLayer.MotionEnabled;
        var run = new Runner(context, session);
        try
        {
            DragLiftLayer.MotionEnabled = () => false;
            run.All();
        }
        finally
        {
            DragLiftLayer.MotionEnabled = defaultMotion;
            run.CancelAll();
        }
        Isolation.Check(ReferenceEquals(DragLiftLayer.MotionEnabled, defaultMotion), "動きの差し込み口を既定に戻した");
    }

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var root = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "tab-drag-drop-zones");
        TabModel Tab(string name, bool pinned = false)
        {
            var path = Path.Combine(root, name);
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(Path.Combine(path, "資料_01.txt"), new byte[64]);
            }
            return new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now, Pinned = pinned };
        }
        PaneModel Pane(params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = tabs.Length - 1 };
        var g = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = GroupName,
            Layout = PaneLayout.Default(SplitKind.Grid2x2),
            Panes = new List<PaneModel>
            {
                Pane(Tab("A1_見積", pinned: true), Tab("A2_見積"), Tab("A3_見積"), Tab("A4_見積"), Tab("A5_見積"), Tab("A6_見積"), Tab("A7_見積"), Tab("A8_見積")),
                Pane(Tab("B1_報告書", pinned: true), Tab("B2_報告書"), Tab("B3_報告書"), Tab("B4_報告書")),
                Pane(Tab("C1_図面"), Tab("C2_図面")),
                Pane(Tab("D1_議事録"), Tab("D2_議事録")),
            },
        };
        return new Workspace { Groups = new List<GroupModel> { g }, Favorites = new List<Favorite>() };
    }

    /// <summary>最後の DragTo のときに出ていた印。</summary>
    private readonly record struct Shown(TabStrip? LineOn, int Index, PaneViewModel? FrameOn, int Frames, int Lines);

    private sealed class Runner(SceneContext context, Session session)
    {
        private readonly MainViewModel _main = session.Main;
        private readonly Window _window = session.Window;
        private GroupViewModel G => _main.Groups[0];
        private PaneViewModel? _a, _b, _c, _d;
        private PaneViewModel A => _a!;
        private PaneViewModel B => _b!;
        private PaneViewModel C => _c!;
        private PaneViewModel D => _d!;
        private DragLiftLayer? Layer => DragLiftLayer.Find(_window);
        private PaneView View(PaneViewModel pane) => GroupViewsChecks.ViewOf(_window, pane)!;
        private TabStrip Strip(PaneViewModel pane) => PaneChecks.StripOf(View(pane));
        private IEnumerable<PaneViewModel> All4 => new[] { A, B, C, D };

        public void All()
        {
            if (!Isolation.Check(G.Panes.Count == 4 && G.Panes.All(p => GroupViewsChecks.ViewOf(_window, p) is { IsVisible: true }),
                    $"始め: 親タブは 2×2 の 4 ペインで、どれも表示が見える ({G.Panes.Count})"))
            {
                return;
            }
            // 位置で A (左上)・B (右上)・C (左下)・D (右下) を決める
            var placed = G.Panes.Select(p => (Pane: p, At: View(p).TranslatePoint(new Point(0, 0), _window))).OrderBy(x => Math.Round(x.At.Y)).ThenBy(x => x.At.X).ToList();
            (_a, _b, _c, _d) = (placed[0].Pane, placed[1].Pane, placed[2].Pane, placed[3].Pane);
            var ok = Isolation.Check(Math.Abs(placed[0].At.Y - placed[1].At.Y) < 1 && placed[1].At.X > placed[0].At.X + 50
                    && Math.Abs(placed[0].At.X - placed[2].At.X) < 1 && placed[2].At.Y > placed[0].At.Y + 50 && A.Tabs.Count == 8 && B.Tabs.Count == 4,
                $"始め: A 左上 {placed[0].At}・B 右上 {placed[1].At}・C 左下 {placed[2].At}・D 右下 {placed[3].At}、A {A.Tabs.Count} タブ・B {B.Tabs.Count} タブ");
            ok &= Isolation.Check(Layer is { IsHitTestVisible: false } && !MouseCaptureSeam.IsReal, "持ち上げの重ね層があり、取り込みの差し込み口はハーネスの記録だけ");
            // 枠の有無は止める理由にしない (無くても落ちる先の決まりは確かめられる)
            Isolation.Check(All4.All(p => FrameOf(p) is { IsHitTestVisible: false, Visibility: Visibility.Collapsed }),
                "どのペインにも落ちる先の枠 (DropTargetFrame) があり、当たりを取らず、ふだんは出ていない");
            if (!ok)
            {
                return;
            }
            OnOtherStrip();
            OnOtherBody();
            OnOwnBody();
            OnChrome();
            OutsideWindow();
            BelowOtherStrip();
            PinnedToOtherBody();
            StackedBands();
            FrameFollows();
            FrameCancelled();
            WithMotion();
        }

        public void CancelAll()
        {
            foreach (var pane in G.Panes)
            {
                if (GroupViewsChecks.ViewOf(_window, pane) is { } view)
                {
                    PaneChecks.StripOf(view).CancelDrag();
                }
            }
            Layer?.Clear();
            Ui.Pump();
        }

        // ---- 道具 ----

        private static Border? FrameOf(PaneView view) => view.FindName("DropTargetFrame") as Border;

        private Border? FrameOf(PaneViewModel pane) => FrameOf(View(pane));

        private Point InWindow(FrameworkElement e, Point p) => e.TranslatePoint(p, _window);

        private Point ListCenter(PaneViewModel pane)
        {
            var list = GroupViewsChecks.ListOf(View(pane));
            return InWindow(list, new Point(list.ActualWidth / 2, list.ActualHeight / 2));
        }

        private static List<string> Names(PaneViewModel pane) => pane.Tabs.Select(t => Path.GetFileName(t.IntendedPath)).ToList();

        private Dictionary<PaneViewModel, List<string>> Orders() => All4.ToDictionary(p => p, Names);

        private static string Join(IEnumerable<string> names) => string.Join(",", names);

        private (Border Root, Point Grab) Press(TabStrip strip, TabViewModel tab)
        {
            var root = PaneChecks.RootOf(strip, tab);
            var title = PaneChecks.Part<TextBlock>(root, "TitleText");
            var surface = (FrameworkElement)strip.FindName("Surface")!;
            var grab = new Point(root.ActualWidth / 2, root.ActualHeight / 2);
            strip.LeftDownCore(title, root.TranslatePoint(grab, surface), root.TranslatePoint(grab, strip));
            Ui.Pump();
            return (root, grab);
        }

        /// <summary>押して StartDrag し、<paramref name="at"/> へ動かす (動かす前に一度、自分の帯の上を通す)。</summary>
        private void LiftTo(PaneViewModel from, TabViewModel tab, Point at)
        {
            var strip = Strip(from);
            var (root, grab) = Press(strip, tab);
            strip.StartDrag();
            strip.DragTo(InWindow(root, new Point(grab.X + 10, grab.Y)));
            strip.DragTo(at);
            Ui.Pump();
        }

        /// <summary>今出ている印 (線のある帯・枠のあるペイン)。</summary>
        private Shown Indication(TabStrip source)
        {
            var strips = All4.Select(Strip).ToList();
            var lines = strips.Where(s => s.IsDropLineVisible).ToList();
            var frames = All4.Where(p => p.IsTabDropTarget).ToList();
            return new Shown(lines.FirstOrDefault(), source.DropIndex, frames.FirstOrDefault(), frames.Count, lines.Count);
        }

        private static string Describe(Shown s, Func<TabStrip, string> nameOf, Func<PaneViewModel, string> paneName) =>
            s.LineOn is { } l ? $"線 {nameOf(l)} の {s.Index}" : s.FrameOn is { } f ? $"枠 {paneName(f)}" : "なし";

        private string NameOf(TabStrip s) => PaneName((PaneViewModel)s.DataContext);

        private string PaneName(PaneViewModel p) => ReferenceEquals(p, A) ? "A" : ReferenceEquals(p, B) ? "B" : ReferenceEquals(p, C) ? "C" : ReferenceEquals(p, D) ? "D" : "?";

        /// <summary>
        /// 同じ点で離し、最後の DragTo の印が起きたことを言い当てるかを主張する: 線なら線のペインのその位置 (同じペインなら並べ替え)、枠ならそのペインの末尾
        /// (ピン留めはピン留めの範囲の末尾) へ移ってアクティブ、なしなら全部のペインの並びが変わらない。
        /// </summary>
        private void DropAndPredict(string label, PaneViewModel from, TabViewModel tab, Point at, Shown shown)
        {
            var before = Orders();
            var name = Path.GetFileName(tab.IntendedPath);
            Dictionary<PaneViewModel, List<string>> expected = before.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            PaneViewModel? landedIn = null;
            if (shown.LineOn is { } line)
            {
                var to = (PaneViewModel)line.DataContext;
                landedIn = to;
                var index = shown.Index;
                var fromIndex = expected[from].IndexOf(name);
                expected[from].RemoveAt(fromIndex);
                if (ReferenceEquals(to, from) && index > fromIndex)
                {
                    index--;
                }
                expected[to].Insert(Math.Clamp(index, 0, expected[to].Count), name);
            }
            else if (shown.FrameOn is { } frame)
            {
                landedIn = frame;
                expected[from].Remove(name);
                var pinnedCount = frame.Tabs.Count(t => t.IsPinned);
                expected[frame].Insert(tab.IsPinned ? pinnedCount : expected[frame].Count, name);
            }
            Strip(from).DropAt(at);
            Ui.Pump();
            var after = Orders();
            var same = All4.All(p => after[p].SequenceEqual(expected[p]));
            var active = landedIn is null || landedIn == from || ReferenceEquals(landedIn.ActiveTab, tab);
            Isolation.Check(same && active,
                $"{label}: 印 ({Describe(shown, NameOf, PaneName)}) のとおりになる: " +
                string.Join(" / ", All4.Select(p => $"{PaneName(p)} {Join(after[p])}" + (after[p].SequenceEqual(expected[p]) ? "" : $" (期待 {Join(expected[p])})"))) +
                (landedIn is not null && landedIn != from ? $"、移ったタブが {PaneName(landedIn)} のアクティブ ({ReferenceEquals(landedIn.ActiveTab, tab)})" : ""));
            Nothing(label + " のあと");
        }

        /// <summary>離したあと、どのペインの並びも <paramref name="before"/> のまま。</summary>
        private void Unchanged(string label, Dictionary<PaneViewModel, List<string>> before)
        {
            var changed = All4.Where(p => !Names(p).SequenceEqual(before[p])).ToList();
            Isolation.Check(changed.Count == 0,
                $"{label}: 並びは変わらない" + (changed.Count == 0 ? "" : " (" + string.Join(" / ", changed.Select(p => $"{PaneName(p)} {Join(before[p])} → {Join(Names(p))}")) + ")"));
        }

        /// <summary>離したあと、<paramref name="tab"/> が <paramref name="pane"/> の <paramref name="index"/> の位置にある。</summary>
        private void EndsIn(string label, PaneViewModel pane, TabViewModel tab, int index, bool active)
        {
            var where = All4.FirstOrDefault(p => p.Tabs.Contains(tab));
            Isolation.Check(ReferenceEquals(where, pane) && pane.Tabs.IndexOf(tab) == index && (!active || ReferenceEquals(pane.ActiveTab, tab)),
                $"{label}: タブ ({tab.Title}) は {(where is null ? "?" : PaneName(where))} の {where?.Tabs.IndexOf(tab)} (期待 {PaneName(pane)} の {index}" +
                (active ? $"、{PaneName(pane)} のアクティブ {ReferenceEquals(pane.ActiveTab, tab)}" : "") + ")");
        }

        private void Nothing(string label)
        {
            Ui.Pump();
            var layer = Layer!;
            var frames = All4.Count(p => p.IsTabDropTarget);
            var shownFrames = All4.Count(p => FrameOf(p)?.Visibility == Visibility.Visible);
            var dimmed = All4.Count(p => p.TabDragDim);
            var sources = All4.SelectMany(p => p.Tabs).Count(t => t.IsDragSource);
            var lines = All4.Select(Strip).Count(s => s.IsDropLineVisible || s.DropTarget is not null);
            Isolation.Check(!layer.IsActive && layer.Children.Count == 0 && frames == 0 && shownFrames == 0 && dimmed == 0 && sources == 0 && lines == 0 && HarnessCapture.Held == 0
                    && !layer.IsDropLineShown,
                $"{label}: 何も残らない (写し {layer.Children.Count}、IsTabDropTarget {frames}、出ている枠 {shownFrames}、薄いペイン {dimmed}、つかんだ印 {sources}、線 {lines}、" +
                $"層の線 {layer.IsDropLineShown}、取り込んだまま {HarnessCapture.Held})");
        }

        // ---- (a) 相手の帯の上 ----

        private void OnOtherStrip()
        {
            var tab = A.Tabs[2];
            var second = PaneChecks.RootOf(Strip(B), B.Tabs[2]);
            var at = InWindow(second, new Point(second.ActualWidth / 4, second.ActualHeight / 2));
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            Isolation.Check(ReferenceEquals(shown.LineOn, Strip(B)) && shown.Lines == 1 && shown.Frames == 0 && shown.Index == 2,
                $"(a) 相手 (B) の帯の上: 線は B の帯だけ ({Describe(shown, NameOf, PaneName)}、線 {shown.Lines}・枠 {shown.Frames}、期待 B の 2)");
            LiftLineChecks.OnTop(_window, Layer!, (FrameworkElement)Strip(B).FindName("DropIndicator")!, "(a) 相手 (B) の帯の上");
            Shoot("line-other");
            DropAndPredict("(a) 相手の帯の上で離す", A, tab, at, shown);
            EndsIn("(a) 相手の帯の上で離した", B, tab, 2, active: true);
        }

        // ---- (b) 相手の一覧の上 ----

        private void OnOtherBody()
        {
            var tab = A.Tabs[2];
            var at = ListCenter(B);
            var end = B.Tabs.Count;
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            var frame = FrameOf(B);
            Isolation.Check(shown.LineOn is null && shown.Lines == 0 && ReferenceEquals(shown.FrameOn, B) && shown.Frames == 1 && frame?.Visibility == Visibility.Visible,
                $"(b) 相手 (B) の一覧の上: 線は出ず ({shown.Lines})、枠は B だけ ({Describe(shown, NameOf, PaneName)}、枠 {shown.Frames})、B の枠の表示 {frame?.Visibility}");
            LiftLineChecks.None(Layer!, "(b) 相手 (B) の一覧の上 (枠)");
            // 枠は内容を動かさない (重ねるだけ): 一覧の位置と大きさは枠が出る前と同じ
            Shoot("frame-other");
            DropAndPredict("(b) 相手の一覧の上で離す", A, tab, at, shown);
            EndsIn("(b) 相手の一覧の上で離した", B, tab, end, active: true);
            Isolation.Check(ReferenceEquals(_main.ActiveGroup?.ActivePane, B), $"(b) 移したあと、アクティブなペインは B ({PaneName(_main.ActiveGroup!.ActivePane!)})");
        }

        // ---- (c) 自分の一覧の上 ----

        private void OnOwnBody()
        {
            var tab = A.Tabs[1];
            var at = ListCenter(A);
            var before = Orders();
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            Isolation.Check(shown.Lines == 0 && shown.Frames == 0,
                $"(c) 自分 (A) の一覧の上: 線も枠も無い (線 {shown.Lines}・枠 {shown.Frames}、{Describe(shown, NameOf, PaneName)})");
            LiftLineChecks.None(Layer!, "(c) 自分 (A) の一覧の上");
            Shoot("cancel-own");
            DropAndPredict("(c) 自分の一覧の上で離す", A, tab, at, shown);
            Unchanged("(c) 自分の一覧の上で離した", before);
        }

        // ---- (d) タイトルバー・サイドバー ----

        private void OnChrome()
        {
            var title = (FrameworkElement)_window.FindName("TitleText")!;
            var side = (FrameworkElement)_window.FindName("SidePane")!;
            foreach (var (what, element) in new[] { ("タイトルバー", title), ("サイドバー", side) })
            {
                var tab = A.Tabs[1];
                var at = InWindow(element, new Point(element.ActualWidth / 2, element.ActualHeight / 2));
                var before = Orders();
                LiftTo(A, tab, at);
                var shown = Indication(Strip(A));
                Isolation.Check(shown.Lines == 0 && shown.Frames == 0, $"(d) {what}の上: 線も枠も無い (線 {shown.Lines}・枠 {shown.Frames})");
                LiftLineChecks.None(Layer!, $"(d) {what}の上");
                DropAndPredict($"(d) {what}の上で離す", A, tab, at, shown);
                Unchanged($"(d) {what}の上で離した", before);
            }
        }

        // ---- (e) 窓の外 ----

        private void OutsideWindow()
        {
            var tab = A.Tabs[1];
            var root = (FrameworkElement)_window.Content;
            var at = new Point(root.ActualWidth + 40, root.ActualHeight / 2);
            var before = Orders();
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            Isolation.Check(shown.Lines == 0 && shown.Frames == 0, $"(e) 窓の外: 線も枠も無い (線 {shown.Lines}・枠 {shown.Frames})");
            LiftLineChecks.None(Layer!, "(e) 窓の外");
            DropAndPredict("(e) 窓の外で離す", A, tab, at, shown);
            Unchanged("(e) 窓の外で離した", before);
        }

        // ---- (f) 相手の帯の 20 px 下 (帯の扱い) ----

        private void BelowOtherStrip()
        {
            var tab = A.Tabs[1];
            var strip = Strip(B);
            var at = InWindow(strip, new Point(strip.ActualWidth / 2, strip.ActualHeight + 20));
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            Isolation.Check(ReferenceEquals(shown.LineOn, strip) && shown.Lines == 1 && shown.Frames == 0,
                $"(f) 相手 (B) の帯の 20 px 下: 帯の扱いで線が B に出る ({Describe(shown, NameOf, PaneName)}、線 {shown.Lines}・枠 {shown.Frames})");
            LiftLineChecks.OnTop(_window, Layer!, (FrameworkElement)strip.FindName("DropIndicator")!, "(f) 相手 (B) の帯の 20 px 下");
            DropAndPredict("(f) 帯の 20 px 下で離す", A, tab, at, shown);
            Isolation.Check(B.Tabs.Contains(tab), $"(f) 帯の 20 px 下で離したタブは B へ移った ({B.Tabs.Contains(tab)})");
        }

        // ---- (g) ピン留めのタブを相手の一覧の上で ----

        private void PinnedToOtherBody()
        {
            var tab = A.Tabs.First(t => t.IsPinned);
            var pinnedInB = B.Tabs.Count(t => t.IsPinned);
            var at = ListCenter(B);
            LiftTo(A, tab, at);
            var shown = Indication(Strip(A));
            Isolation.Check(ReferenceEquals(shown.FrameOn, B) && shown.Frames == 1 && shown.Lines == 0,
                $"(g) ピン留めのタブ ({tab.Title}) を B の一覧の上へ: 枠は B ({Describe(shown, NameOf, PaneName)})");
            DropAndPredict("(g) ピン留めのタブを相手の一覧の上で離す", A, tab, at, shown);
            Isolation.Check(B.Tabs.IndexOf(tab) == pinnedInB && tab.IsPinned,
                $"(g) ピン留めのタブは B のピン留めの範囲の末尾 (位置 {B.Tabs.IndexOf(tab)}、期待 {pinnedInB}。ピン留めのまま {tab.IsPinned})");
        }

        // ---- (h) 2×2 の帯の重なり ----

        private void StackedBands()
        {
            var below = Strip(C);
            var top = InWindow(below, new Point(below.ActualWidth / 2, 0)).Y;
            var x = InWindow(below, new Point(below.ActualWidth / 2, 0)).X;
            var listA = GroupViewsChecks.ListOf(View(A));
            var listBottom = InWindow(listA, new Point(0, listA.ActualHeight)).Y;
            // 上のペイン (A) の一覧の中で、下のペイン (C) の帯の上 10 px (A の一覧の下の端の中にあることを確かめる)
            var near = new Point(x, top - 10);
            var nearInList = near.Y < listBottom;
            var tab = A.Tabs[1];
            LiftTo(A, tab, near);
            var shown = Indication(Strip(A));
            Isolation.Check(nearInList && ReferenceEquals(shown.LineOn, below) && shown.Frames == 0,
                $"(h) A の一覧の下の端 (C の帯の 10 px 上。A の一覧の中 {nearInList}): 近い C の帯の扱いで線が C に出る ({Describe(shown, NameOf, PaneName)})");
            DropAndPredict("(h) C の帯の 10 px 上で離す", A, tab, near, shown);
            Isolation.Check(C.Tabs.Contains(tab), $"(h) C の帯の 10 px 上で離したタブは C へ移った ({C.Tabs.Contains(tab)})");

            // C の帯の 30 px 上 (帯の余白の外): A の一覧の上なので取りやめ
            var far = new Point(x, top - 30);
            tab = A.Tabs[1];
            var before = Orders();
            LiftTo(A, tab, far);
            shown = Indication(Strip(A));
            Isolation.Check(shown.Lines == 0 && shown.Frames == 0, $"(h) C の帯の 30 px 上 (A の一覧): 線も枠も無い (線 {shown.Lines}・枠 {shown.Frames})");
            LiftLineChecks.None(Layer!, "(h) C の帯の 30 px 上 (A の一覧)");
            DropAndPredict("(h) C の帯の 30 px 上で離す", A, tab, far, shown);
            Unchanged("(h) C の帯の 30 px 上で離した", before);
        }

        // ---- (i) 枠はポインターに付いて移り、2 つに立たない ----

        private void FrameFollows()
        {
            var tab = A.Tabs[1];
            LiftTo(A, tab, ListCenter(B));
            var onB = Indication(Strip(A));
            Strip(A).DragTo(ListCenter(D));
            Ui.Pump();
            var onD = Indication(Strip(A));
            var second = PaneChecks.RootOf(Strip(B), B.Tabs[1]);
            Strip(A).DragTo(InWindow(second, new Point(second.ActualWidth / 4, second.ActualHeight / 2)));
            Ui.Pump();
            var onStrip = Indication(Strip(A));
            Isolation.Check(ReferenceEquals(onB.FrameOn, B) && onB.Frames == 1 && ReferenceEquals(onD.FrameOn, D) && onD.Frames == 1 && !B.IsTabDropTarget
                    && onStrip.Frames == 0 && ReferenceEquals(onStrip.LineOn, Strip(B)),
                $"(i) 枠は B ({onB.Frames} つ) → D ({onD.Frames} つ、B は {B.IsTabDropTarget}) へ移り、B の帯の上では消えて線になる (枠 {onStrip.Frames}、{Describe(onStrip, NameOf, PaneName)})");
            Strip(A).CancelDrag();
            Nothing("(i) 取りやめのあと");
        }

        // ---- (j) 枠が出ている間の Esc・取り込みの喪失 ----

        private void FrameCancelled()
        {
            var before = Orders();
            LiftTo(A, A.Tabs[1], ListCenter(B));
            var framed = B.IsTabDropTarget;
            Strip(A).CancelDrag();
            Isolation.Check(framed && All4.All(p => Names(p).SequenceEqual(before[p])), $"(j) 枠が出ている間の取りやめ (Esc の経路): 枠は出ていた ({framed})、並びは変わらない");
            Nothing("(j) Esc のあと");
            LiftTo(A, A.Tabs[1], ListCenter(B));
            framed = B.IsTabDropTarget;
            Strip(A).OnLostCaptureCore();
            Isolation.Check(framed && All4.All(p => Names(p).SequenceEqual(before[p])), $"(j) 枠が出ている間の取り込みの喪失: 枠は出ていた ({framed})、並びは変わらない");
            Nothing("(j) 取り込みの喪失のあと");
        }

        // ---- (k) 動きあり: 落ち着く先 ----

        private void WithMotion()
        {
            var layer = Layer!;
            DragLiftLayer.MotionEnabled = () => true;
            try
            {
                var tab = A.Tabs[1];
                var at = ListCenter(B);
                LiftTo(A, tab, at);
                Strip(A).DropAt(at);
                // 移したあとの配置を待ってから落ち着き始める (SettleLift)
                var started = Ui.WaitUntil(() => layer.AnimationTarget is not null || !layer.IsActive, 2000);
                var target = layer.AnimationTarget;
                Ui.Pump();
                var inB = B.Tabs.Contains(tab);
                var root = inB ? PaneChecks.RootOf(Strip(B), tab) : null;
                var real = root?.TranslatePoint(new Point(0, 0), layer);
                Isolation.Check(started && inB && target is { } t && real is { } r && Math.Abs(t.X - r.X) < 0.5 && Math.Abs(t.Y - r.Y) < 0.5,
                    $"(k) 動きありで B の一覧の上で離す: 写しは B の帯の中の移ったタブの位置へ落ち着く (行き先 {target?.ToString() ?? "なし"}、本物のタブ {real?.ToString() ?? "なし"})");
                var gone = Ui.WaitUntil(() => !layer.IsActive, 1000);
                Isolation.Check(gone && !tab.IsDragSource, $"(k) 写しは 1000 ms 以内に消え ({gone})、そのあとタブは枠だけでない ({!tab.IsDragSource})");
                Nothing("(k) 落ち着いたあと");

                // 取りやめ (自分の一覧の上で離す): 写しは元の位置へ戻る
                var cancel = A.Tabs[1];
                var cancelRoot = PaneChecks.RootOf(Strip(A), cancel);
                var start = cancelRoot.TranslatePoint(new Point(0, 0), layer);
                var own = ListCenter(A);
                LiftTo(A, cancel, own);
                Strip(A).DropAt(own);
                var back = layer.AnimationTarget;
                var returning = layer.IsActive && cancel.IsDragSource;
                var returned = Ui.WaitUntil(() => !layer.IsActive, 1000);
                Isolation.Check(back is { } bk && Math.Abs(bk.X - start.X) < 0.5 && Math.Abs(bk.Y - start.Y) < 0.5 && returning && returned && !cancel.IsDragSource,
                    $"(k) 動きありの取りやめ (自分の一覧の上で離す): 写しは元の位置 ({start}) へ戻り (行き先 {back?.ToString() ?? "なし"})、戻る間はつかんだタブが枠だけ ({returning})、1000 ms 以内に消える ({returned})");
                Nothing("(k) 戻ったあと");
            }
            finally
            {
                DragLiftLayer.MotionEnabled = () => false;
            }
        }

        // ---- 画像 ----

        private void Shoot(string part)
        {
            context.Shoot(_window, part);
            // 上の 2 ペイン (A・B) の全体の 2 倍の切り抜き: 帯・一覧と、その上の写し (一覧の中央の写しも入る。R09 の既定のオフでは、ペインの中にアドレスの行は無い)
            var root = (FrameworkElement)_window.Content;
            var a = Offset(View(A), root);
            var b = Offset(View(B), root);
            var region = new Rect(a.X, a.Y, b.X + View(B).ActualWidth - a.X, View(A).ActualHeight);
            if (!Isolation.CheckOffScreen(_window, part + " の切り抜きを書く前"))
            {
                return;
            }
            const double zoom = 2;
            var bmp = Ui.RenderWindowContent(_window, zoom);
            var rect = new Int32Rect((int)Math.Round(region.X * zoom), (int)Math.Round(region.Y * zoom),
                Math.Min((int)Math.Round(region.Width * zoom), bmp.PixelWidth - (int)Math.Round(region.X * zoom)),
                Math.Min((int)Math.Round(region.Height * zoom), bmp.PixelHeight - (int)Math.Round(region.Y * zoom)));
            context.WriteImage(new CroppedBitmap(bmp, rect), part + "-panes");
        }
    }
}
