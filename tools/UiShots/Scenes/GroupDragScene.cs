using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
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
/// group-drag (0.2.3 Task 13、J04、設計書 5.3): 親タブ (タイトルバーのグループのタブ) をドラッグで並べ替える。自分の窓を画面外にもう 1 つ開く。
/// 作業場 (フォルダーは架空。今回の作業フォルダーの下の <c>group-drag</c>): 親タブ 5 つ「並べ替え_1」〜「並べ替え_5」、どれも 1 ペイン 1 タブ。アクティブは 1 番目。
/// 本物のマウスは使わない: 押下 (<see cref="GroupBar.LeftDownCore"/>) → <see cref="GroupBar.StartDrag"/> → <see cref="GroupBar.DragTo"/> →
/// <see cref="GroupBar.DropAt"/> / <see cref="GroupBar.CancelDrag"/> / <see cref="GroupBar.LeftUpCore"/> を直接呼ぶ。マウスの取り込みは <see cref="MouseCaptureSeam"/> の記録だけ。
/// 取り込みの喪失は <see cref="GroupBar.OnLostCaptureCore"/>、ドラッグ中のホイールは <see cref="GroupBar.WheelCore"/> を直接呼ぶ。メニュー・名前の欄のフォーカスは本物を使わない。
/// (a) 2 番目を 4 番目と 5 番目の間で離す → 並び、アクティブな親タブ・各親タブのペイン・表示が同じ物、何も残らない。(a2) 動きあり: 写しは移った先の親タブへ落ち着く。
/// (b) つかんでいる間: 写し・取り込み、ほかの親タブの中身が DragDimOpacity、つかんだ親タブは枠だけ (幅は同じ)。ハイコントラストでは薄くしない。WM_NCHITTEST は変わらない。
/// (c) 同じ位置 (自分の左半分・右半分) で離す → 並びも変更の知らせの数も、アクティブな親タブも変わらない。
/// (d) 帯の上下 24 を超えた所・窓の外・「+」・タイトルバーの空き で離す → 取りやめ。帯の 20 下は帯の中。
/// (e) しきい値の手前で離す → ドラッグにならず、離しを呑まない (ボタンの Click で切り替わる)。(f) ドラッグのあとの離しは処理済み (Click にしない)。アクティブは変わらない。
/// (g) 名前の変更の欄が出ている親タブはつかめない。(h) 入りきらない数で、ドラッグ中のホイール → 帯が流れ、線が計算し直される。先頭の前・最後の後ろ。
/// 流して元の場所が見えなくなったら、取りやめの写しは帯の端へ戻る。(i) 途中でつかんだ親タブが消える・親タブが増える・作業場が入れ替わる → 取りやめで何も残らない。
/// ほか: Esc の経路 (CancelDrag)・取り込みの喪失・取り込みの失敗。
/// 画像: 動かしている途中 (<c>moving</c>: 窓の全体、<c>moving-bar</c>: タイトルバーとその下の 3 倍の切り抜き)。
/// </summary>
internal sealed class GroupDragScene : IScene
{
    public string Name => "group-drag";

    private static readonly string[] GroupNames = { "並べ替え_1", "並べ替え_2", "並べ替え_3", "並べ替え_4", "並べ替え_5" };

    public void Run(SceneContext context)
    {
        using var session = Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now, "group-drag", GroupNames));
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

    private static Workspace Workspace(SceneContext context, DateTimeOffset now, string folder, IEnumerable<string> names)
    {
        var root = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(context.Fixture.Root)!, folder);
        GroupModel Group(string name, int i)
        {
            var path = System.IO.Path.Combine(root, $"G{i}_見積");
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
                File.WriteAllBytes(System.IO.Path.Combine(path, "資料_01.txt"), new byte[64]);
            }
            var tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = new List<string> { path }, HistoryIndex = 0, LastActivated = now };
            return new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = name,
                Layout = PaneLayout.Default(SplitKind.Single),
                Panes = new List<PaneModel> { new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { tab }, ActiveTabIndex = 0 } },
            };
        }
        return new Workspace { Groups = names.Select((n, i) => Group(n, i + 1)).ToList(), Favorites = new List<Favorite>() };
    }

    private sealed class Runner(SceneContext context, Session session)
    {
        private readonly MainViewModel _main = session.Main;
        private readonly Window _window = session.Window;
        private readonly bool _hc = context.HighContrast;
        private int _changes;

        private GroupBar Bar => (GroupBar)_window.FindName("GroupBarView")!;
        private FrameworkElement Host => (FrameworkElement)Bar.FindName("GroupsHost")!;
        private DragLiftLayer? Layer => DragLiftLayer.Find(_window);
        private GroupViewModel G(int i) => _main.Groups[i];

        public void All()
        {
            _main.Service.Changed += () => _changes++;
            if (!Isolation.Check(_main.Groups.Count == 5 && ReferenceEquals(_main.ActiveGroup, G(0)) && Bar.RowPanel is { CanScroll: false },
                    $"始め: 親タブ 5 つ ({_main.Groups.Count})、アクティブは 1 番目、帯は流れない ({Bar.RowPanel?.CanScroll})"))
            {
                return;
            }
            if (!Isolation.Check(Layer is { IsHitTestVisible: false } && !MouseCaptureSeam.IsReal,
                    "持ち上げの重ね層があり当たりを取らない、マウスの取り込みの差し込み口はハーネスの記録だけ"))
            {
                return;
            }
            ClickBelowThreshold();
            LiftAndLook();
            Reorder();
            SamePosition();
            Cancels();
            NoClickAfterDrag();
            OtherEnds();
            RenameCannotGrab();
            WithMotion();
            WheelWhileDragging();
            Interruptions();
        }

        public void CancelAll()
        {
            Bar.CancelDrag();
            Layer?.Clear();
            Ui.Pump();
        }

        // ---- 道具 ----

        private List<Button> Buttons() => Descendants<Button>(Host).Where(b => b.DataContext is GroupViewModel).ToList();

        private Button ButtonOf(GroupViewModel g) => Buttons().First(b => ReferenceEquals(b.DataContext, g));

        private static FrameworkElement? Part(Button b, string name) => b.Template.FindName(name, b) as FrameworkElement;

        /// <summary>テンプレートの部品の不透明度 (部品が無ければ NaN)。</summary>
        private static double OpacityOf(Button b, string name) => Part(b, name)?.Opacity ?? double.NaN;

        private Point InWindow(FrameworkElement e, Point p) => e.TranslatePoint(p, _window);

        /// <summary>帯の縦の中央 (窓の座標)。</summary>
        private double RowY => InWindow(Host, new Point(0, Host.ActualHeight / 2)).Y;

        /// <summary>親タブ <paramref name="g"/> の左から <paramref name="fraction"/> の点 (縦は中央、窓の座標)。</summary>
        private Point At(GroupViewModel g, double fraction)
        {
            var b = ButtonOf(g);
            return InWindow(b, new Point(b.ActualWidth * fraction, b.ActualHeight / 2));
        }

        private List<string> Order() => _main.Groups.Select(g => g.Name).ToList();

        private static string Join(IEnumerable<string> names) => string.Join(",", names);

        /// <summary>親タブの中央を押す。返すのはボタンと押した点 (ボタンの中)。</summary>
        private (Button Button, Point Grab) Press(GroupViewModel g)
        {
            var b = ButtonOf(g);
            var grab = new Point(b.ActualWidth / 2, b.ActualHeight / 2);
            Bar.LeftDownCore(g, b.TranslatePoint(grab, Bar));
            return (b, grab);
        }

        /// <summary>押して StartDrag し、少し右へ動かす。</summary>
        private (Button Button, Point Grab) Lift(GroupViewModel g)
        {
            var pressed = Press(g);
            Bar.StartDrag();
            Bar.DragTo(InWindow(pressed.Button, new Point(pressed.Grab.X + 10, pressed.Grab.Y)));
            Ui.Pump();
            return pressed;
        }

        private Rectangle? Line => Bar.FindName("DropLine") as Rectangle;

        /// <summary>線の左 (GroupBar の座標。線が無ければ NaN)。</summary>
        private double LineLeft => Line is { } l ? Canvas.GetLeft(l) : double.NaN;

        /// <summary>何も残っていない: 写し・薄さ・つかんだ印・線・取り込みが 1 つも無く、どの親タブも中身の不透明度 1・枠なし。</summary>
        private void Nothing(string label)
        {
            Ui.Pump();
            var layer = Layer!;
            var sources = _main.Groups.Count(g => g.IsDragSource);
            var buttons = Buttons();
            var faded = buttons.Count(b => Math.Abs(OpacityOf(b, "Content") - 1) > 0.001);
            var framed = buttons.Count(b => Part(b, "DragFrame") is Border f && !PaneChecks.IsTransparent(f.BorderBrush));
            Isolation.Check(!layer.IsActive && layer.Children.Count == 0 && !_main.GroupDragDim && sources == 0 && !Bar.IsDropLineVisible && Bar.DropIndex == -1
                    && !Bar.IsDragging && faded == 0 && framed == 0 && HarnessCapture.Held == 0 && !layer.IsDropLineShown,
                $"{label}: 何も残らない (写し {(layer.IsActive ? "あり" : "なし")}・子 {layer.Children.Count}、薄さ {_main.GroupDragDim}、つかんだ印 {sources}、線 {Bar.IsDropLineVisible}、層の線 {layer.IsDropLineShown}、" +
                $"挿入位置 {Bar.DropIndex}、ドラッグ中 {Bar.IsDragging}、中身が薄い親タブ {faded}、枠の出た親タブ {framed}、取り込んだまま {HarnessCapture.Held})");
        }

        // ---- (e) しきい値の手前 (見張り: 修正前もドラッグの処理が無いので通る) ----

        private void ClickBelowThreshold()
        {
            var g = G(2);
            var captures = HarnessCapture.Captures;
            var (b, grab) = Press(g);
            var near = new Point(grab.X + 1, grab.Y + 1);
            var moved = Bar.MoveCore(true, b.TranslatePoint(near, Bar), InWindow(b, near));
            var copy = Layer!.Children.Count;
            var dim = _main.GroupDragDim || g.IsDragSource;
            var swallowed = Bar.LeftUpCore(InWindow(b, near));
            // 離しを呑んでいないので、本物のボタンは Click を出す。ここではボタンの自動化の入口 (OnClick → Command) で同じ Click を起こす (マウスもフォーカスも動かさない)
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(b)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
            Ui.WaitUntil(() => ReferenceEquals(_main.ActiveGroup, g) && Session.VisibleTabsSettled(_main), 10_000);
            Isolation.Check(!moved && !swallowed && HarnessCapture.Captures == captures && copy == 0 && !dim && ReferenceEquals(_main.ActiveGroup, g),
                $"(e) しきい値の手前で離す: ドラッグにならず (動かす {moved}・離しを呑む {swallowed})、取り込みの記録 {HarnessCapture.Captures - captures} 回、写し {copy}、" +
                $"薄さ {(dim ? "あり" : "なし")}、Click で 3 番目がアクティブ ({_main.ActiveGroup?.Name})");
            Nothing("(e)");
            G(0).ActivateCommand.Execute(null);
            Isolation.Check(Ui.WaitUntil(() => ReferenceEquals(_main.ActiveGroup, G(0)) && Session.VisibleTabsSettled(_main), 10_000), "(e) 1 番目へ戻した");
        }

        // ---- (b) つかんでいる間の見た目と画像 ----

        private void LiftAndLook()
        {
            var g = G(1);
            var layer = Layer!;
            var captures = HarnessCapture.Captures;
            var b0 = ButtonOf(g);
            var width0 = b0.ActualWidth;
            var (b, grab) = Lift(g);
            Isolation.Check(Bar.IsDragging && layer.IsActive && layer.Children.Count == 1 && ReferenceEquals(layer.SourceElement, b)
                    && HarnessCapture.Captures == captures + 1 && ReferenceEquals(HarnessCapture.LastTarget, Bar) && MouseCaptureSeam.RealCalls == 0,
                $"(b) つかむ: ドラッグ中 {Bar.IsDragging}、写しが 1 つ (子 {layer.Children.Count}、元は 2 番目のボタン {ReferenceEquals(layer.SourceElement, b)})、" +
                $"取り込みの記録 {HarnessCapture.Captures - captures} 回で宛先は GroupBar ({HarnessCapture.LastTarget?.GetType().Name})、本物の呼び出し {MouseCaptureSeam.RealCalls} 回");
            var others = Buttons().Where(x => !ReferenceEquals(x.DataContext, g)).ToList();
            var dimmed = others.Count(x => Math.Abs(OpacityOf(x, "Content") - DesignTokens.DragDimOpacity) < 0.001);
            var plain = others.Count(x => Math.Abs(OpacityOf(x, "Content") - 1) < 0.001);
            var frame = Part(b, "DragFrame") as Border;
            var bg = Part(b, "Bg") as Border;
            Isolation.Check(g.IsDragSource && Math.Abs(OpacityOf(b, "Content")) < 0.001 && Math.Abs(OpacityOf(b, "ColorMark")) < 0.001
                    && PaneChecks.Is(frame?.BorderBrush, ThemeService.StrokeKey) && PaneChecks.IsTransparent(bg?.Background) && Math.Abs(b.ActualWidth - width0) < 0.01,
                $"(b) つかんだ親タブは枠だけ: IsDragSource {g.IsDragSource}、中身 {OpacityOf(b, "Content"):0.##}・色の印 {OpacityOf(b, "ColorMark"):0.##} (見えない)、" +
                $"枠 {PaneChecks.Describe(frame?.BorderBrush)} (Tnd.Stroke)、地 {PaneChecks.Describe(bg?.Background)} (透明)、幅 {b.ActualWidth:0.##} (つかむ前 {width0:0.##})");
            if (_hc)
            {
                Isolation.Check(!_main.GroupDragDim && plain == others.Count,
                    $"(b) ハイコントラスト: 薄くしない (GroupDragDim {_main.GroupDragDim})、ほかの親タブ {others.Count} 個の中身はどれも不透明度 1 ({plain} 個)");
            }
            else
            {
                Isolation.Check(_main.GroupDragDim && others.Count == 4 && dimmed == others.Count,
                    $"(b) ほかの親タブ {others.Count} 個の中身の不透明度が {DesignTokens.DragDimOpacity} ({dimmed} 個、GroupDragDim {_main.GroupDragDim})");
            }
            // ドラッグ中も、タイトルバーの当たりの規則 (親タブ = 窓の中身、「+」の右の空き = 窓の移動) は変わらない
            var root = (FrameworkElement)_window.Content;
            var tabCode = NcHitTest(_window, b, b.ActualWidth / 2, b.ActualHeight / 2);
            var add = (FrameworkElement)Bar.FindName("AddGroupButton")!;
            var min = (FrameworkElement)_window.FindName("MinimizeButton")!;
            var freeX = (Offset(add, root).X + add.ActualWidth + Offset(min, root).X) / 2;
            var freeCode = NcHitTest(_window, root, freeX, 20);
            Isolation.Check(tabCode == 1 && freeCode == 2,
                $"(b) ドラッグ中の WM_NCHITTEST: 親タブ = {HitName(tabCode)} (期待 HTCLIENT)、「+」の右の空き = {HitName(freeCode)} (期待 HTCAPTION)");

            // 4 番目と 5 番目の間へ動かして画像 (線・写し・枠・薄さ)
            var between = At(G(4), 0.1);
            Bar.DragTo(between);
            Ui.Pump();
            var line = Line;
            var expected = ButtonOf(G(4)).TranslatePoint(new Point(0, 0), Bar).X - 2;
            Isolation.Check(Bar.DropIndex == 4 && Bar.IsDropLineVisible && line is { Width: 2, IsHitTestVisible: false } && PaneChecks.Is(line.Fill, ThemeService.AccentKey)
                    && Math.Abs(Canvas.GetLeft(line) - expected) < 0.01,
                $"(b) 4 番目と 5 番目の間: 挿入位置 {Bar.DropIndex} (期待 4)、線は幅 {line?.Width} の {PaneChecks.Describe(line?.Fill)} (Tnd.Accent) で当たりを取らず、" +
                $"左 {(line is null ? double.NaN : Canvas.GetLeft(line)):0.##} (期待 {expected:0.##} = 5 番目の左の隙間)");
            LiftLineChecks.OnTop(_window, layer, line!, "(b) 4 番目と 5 番目の間");
            var expectedCopy = _window.TranslatePoint(between, layer) - (Vector)grab;
            var copy = layer.CopyBounds;
            Isolation.Check(Math.Abs(copy.X - expectedCopy.X) < 0.01 && Math.Abs(copy.Y - expectedCopy.Y) < 0.01,
                $"(b) 写しの左上 = ポインター − つかんだ位置のずれ ({copy.X:0.##}, {copy.Y:0.##}) = ({expectedCopy.X:0.##}, {expectedCopy.Y:0.##})");
            Shoot("moving");
            // 同じ間で、ポインターを 16 下げる (帯の中): 写しが下へずれて、線が写しの上に見える
            var lower = new Point(between.X, between.Y + 16);
            Bar.DragTo(lower);
            Ui.Pump();
            Isolation.Check(Bar.DropIndex == 4 && Bar.IsDropLineVisible && Math.Abs(LineLeft - expected) < 0.01,
                $"(b) 16 下げても同じ間: 挿入位置 {Bar.DropIndex} (期待 4)、線の左 {LineLeft:0.##}");
            LiftLineChecks.OnTop(_window, layer, Line!, "(b) 16 下げても同じ間");
            Shoot("moving-low");
            Bar.CancelDrag();
            Nothing("(b) 取りやめのあと");
        }

        // ---- (a) 並べ替え ----

        private void Reorder()
        {
            var g = G(1);
            var before = Order();
            var active = _main.ActiveGroup;
            var panes = _main.Groups.ToDictionary(x => x, x => x.Panes.ToList());
            var hidden = _main.Groups.ToDictionary(x => x, x => x.HiddenPanes.ToList());
            var views = _main.Groups.SelectMany(x => x.Panes).ToDictionary(p => p, p => GroupViewsChecks.ViewOf(_window, p));
            var changes = _changes;
            Lift(g);
            var at = At(G(4), 0.1);
            Bar.DragTo(at);
            var index = Bar.DropIndex;
            Bar.DropAt(at);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.Pump();
            var expected = before.ToList();
            expected.Remove(g.Name);
            expected.Insert(3, g.Name);
            var after = Order();
            Isolation.Check(index == 4 && after.SequenceEqual(expected) && _changes == changes + 1,
                $"(a) 2 番目を 4 番目と 5 番目の間で離す: 挿入位置 {index} (期待 4)、並び {Join(after)} (期待 {Join(expected)})、変更の知らせ {_changes - changes} 回 (期待 1)");
            var samePanes = _main.Groups.All(x => panes.TryGetValue(x, out var list) && x.Panes.SequenceEqual(list) && x.HiddenPanes.SequenceEqual(hidden[x]));
            var sameViews = views.All(kv => ReferenceEquals(GroupViewsChecks.ViewOf(_window, kv.Key), kv.Value));
            var shown = GroupViewsChecks.PaneViews(_window).Where(v => v.IsVisible).Select(v => v.DataContext).ToList();
            Isolation.Check(ReferenceEquals(_main.ActiveGroup, active) && active!.IsActive && samePanes && sameViews && shown.Count == active.Panes.Count
                    && shown.All(p => active.Panes.Contains(p)),
                $"(a) アクティブな親タブは同じ物 ({_main.ActiveGroup?.Name})、各親タブのペイン (見える・非表示) は同じ物 ({samePanes})、ペインの表示も同じ物 ({sameViews})、" +
                $"見えている表示 {shown.Count} 個はどれもアクティブな親タブのペイン");
            Nothing("(a) 落としたあと");
            // 元の並びへ戻す (テスト用の入口でなく、製品の入口で)
            _main.MoveGroup(g, 1);
            Ui.Pump();
            Isolation.Check(Order().SequenceEqual(before), $"(a) 元の並びへ戻した ({Join(Order())})");
        }

        // ---- (c) 同じ位置 ----

        private void SamePosition()
        {
            var g = G(2);
            var before = Order();
            var active = _main.ActiveGroup;
            foreach (var (label, fraction, expectedIndex) in new[] { ("左半分", 0.25, 2), ("右半分", 0.75, 3) })
            {
                var changes = _changes;
                Lift(g);
                var at = At(g, fraction);
                Bar.DragTo(at);
                var index = Bar.DropIndex;
                Bar.DropAt(at);
                Ui.Pump();
                Isolation.Check(index == expectedIndex && Order().SequenceEqual(before) && _changes == changes && ReferenceEquals(_main.ActiveGroup, active),
                    $"(c) 自分の{label}で離す: 挿入位置 {index} (期待 {expectedIndex} = 動かない)、並び {Join(Order())}、変更の知らせ {_changes - changes} 回 (期待 0)、" +
                    $"アクティブ {_main.ActiveGroup?.Name}");
                Nothing($"(c) {label}のあと");
            }
        }

        // ---- (d) 取りやめになる所 ----

        private void Cancels()
        {
            var g = G(1);
            var before = Order();
            var box = Host.TransformToAncestor(_window).TransformBounds(new Rect(Host.RenderSize));
            var x = At(G(3), 0.25).X;
            var add = (FrameworkElement)Bar.FindName("AddGroupButton")!;
            var root = (FrameworkElement)_window.Content;
            var min = (FrameworkElement)_window.FindName("MinimizeButton")!;
            var free = InWindow(root, new Point((Offset(add, root).X + add.ActualWidth + Offset(min, root).X) / 2, RowY));

            // 帯の 20 下 (上下 24 の内) は帯の中: 線が出る
            Lift(g);
            Bar.DragTo(new Point(x, box.Bottom + 20));
            var inside = Bar.DropIndex;
            Bar.CancelDrag();
            Nothing("(d) 帯の 20 下を見たあと");
            Isolation.Check(inside == 3, $"(d) 帯の 20 下は帯の中: 挿入位置 {inside} (期待 3)");

            var places = new (string Label, Point At)[]
            {
                ("帯の 30 下", new Point(x, box.Bottom + 30)),
                ("窓の外 (左)", new Point(-40, RowY)),
                ("窓の外 (上)", new Point(x, -40)),
                ("「+」の上", InWindow(add, new Point(add.ActualWidth / 2, add.ActualHeight / 2))),
                ("「+」の右の空き", free),
            };
            foreach (var (label, at) in places)
            {
                var changes = _changes;
                Lift(g);
                Bar.DragTo(at);
                var index = Bar.DropIndex;
                var line = Bar.IsDropLineVisible;
                LiftLineChecks.None(Layer!, $"(d) {label}");
                Bar.DropAt(at);
                Ui.Pump();
                Isolation.Check(index == -1 && !line && Order().SequenceEqual(before) && _changes == changes,
                    $"(d) {label} ({at.X:0}, {at.Y:0}) で離す: 取りやめ (挿入位置 {index}、線 {line})、並び {Join(Order())}、変更の知らせ {_changes - changes} 回");
                Nothing($"(d) {label}のあと");
            }
        }

        // ---- (f) ドラッグのあとの離しは Click にしない ----

        private void NoClickAfterDrag()
        {
            var g = G(3);
            var active = _main.ActiveGroup;
            var before = Order();
            var (b, grab) = Press(g);
            var far = new Point(grab.X + 30, grab.Y);
            var moved = Bar.MoveCore(true, b.TranslatePoint(far, Bar), InWindow(b, far));
            var dragging = Bar.IsDragging;
            var at = At(G(1), 0.25);
            Bar.MoveCore(true, _window.TranslatePoint(at, Bar), at);
            var swallowed = Bar.LeftUpCore(at);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            var expected = before.ToList();
            expected.Remove(g.Name);
            expected.Insert(1, g.Name);
            Isolation.Check(moved && dragging && swallowed && ReferenceEquals(_main.ActiveGroup, active) && !g.IsActive && Order().SequenceEqual(expected),
                $"(f) しきい値を超えて動かし (処理 {moved}、ドラッグ中 {dragging})、離しを呑む ({swallowed}: ボタンへ Click を出させない)、" +
                $"アクティブは変わらない ({_main.ActiveGroup?.Name})、並び {Join(Order())} (期待 {Join(expected)})");
            Nothing("(f) 離したあと");
            _main.MoveGroup(g, 4);
            Ui.Pump();
            Isolation.Check(Order().SequenceEqual(before), $"(f) 元の並びへ戻した ({Join(Order())})");
        }

        // ---- Esc・取り込みの喪失・取り込みの失敗 ----

        private void OtherEnds()
        {
            var before = Order();
            Lift(G(1));
            Bar.DragTo(At(G(3), 0.25));
            Bar.CancelDrag();
            Ui.Pump();
            Isolation.Check(Order().SequenceEqual(before), $"Esc の経路 (CancelDrag): 並びは変わらない ({Join(Order())})");
            Nothing("Esc の経路のあと");

            Lift(G(1));
            Bar.DragTo(At(G(3), 0.25));
            Bar.OnLostCaptureCore();
            Ui.Pump();
            Isolation.Check(Order().SequenceEqual(before), $"取り込みの喪失: 並びは変わらない ({Join(Order())})");
            Nothing("取り込みの喪失のあと");

            var captures = HarnessCapture.Captures;
            var failed = HarnessCapture.Failed;
            try
            {
                HarnessCapture.FailNext = true;
                var (b, grab) = Press(G(2));
                var far = new Point(grab.X + 30, grab.Y);
                var moved = Bar.MoveCore(true, b.TranslatePoint(far, Bar), InWindow(b, far));
                var shown = Layer!.IsActive || _main.GroupDragDim || G(2).IsDragSource;
                var movedAgain = Bar.MoveCore(true, b.TranslatePoint(new Point(grab.X + 60, grab.Y), Bar), InWindow(b, new Point(grab.X + 60, grab.Y)));
                var swallowed = Bar.LeftUpCore(InWindow(b, far));
                Isolation.Check(HarnessCapture.Failed == failed + 1 && HarnessCapture.Captures == captures && !moved && !movedAgain && !shown && !Bar.IsDragging && !swallowed,
                    $"取り込みに失敗: 答えた失敗 {HarnessCapture.Failed - failed} 回・記録した取り込み {HarnessCapture.Captures - captures} 回、写し・薄さ・つかんだ印 {(shown ? "あり" : "なし")}、" +
                    $"移動を処理しない ({moved} / {movedAgain})、離しを呑まない ({swallowed}: ふつうのクリックのまま)");
            }
            finally
            {
                HarnessCapture.FailNext = false;
            }
            Nothing("取り込みに失敗したあと");
        }

        // ---- (g) 名前の変更の欄が出ている親タブはつかめない ----

        private void RenameCannotGrab()
        {
            var g = G(1);
            var focused = new List<string>();
            var fallback = FocusSeam.Fallback;
            var captures = HarnessCapture.Captures;
            try
            {
                // 名前の欄へのフォーカスは、場面の受け口で控えるだけ (本物のフォーカスは動かさない)
                FocusSeam.Fallback = (kind, _) => focused.Add(kind);
                g.BeginRenameCommand.Execute(null);
                Ui.Pump();
                var box = Descendants<TextBox>(ButtonOf(g)).FirstOrDefault(t => t.Name == "RenameBox");
                var (b, grab) = Press(g);
                Bar.StartDrag();
                var far = new Point(grab.X + 30, grab.Y);
                var moved = Bar.MoveCore(true, b.TranslatePoint(far, Bar), InWindow(b, far));
                Isolation.Check(g.IsEditing && box is { IsVisible: true } && focused.SequenceEqual(new[] { "group-rename" }) && !Bar.IsDragging && !moved
                        && HarnessCapture.Captures == captures && !Layer!.IsActive,
                    $"(g) 名前の欄が出ている親タブ (編集中 {g.IsEditing}、欄 {box?.IsVisible}、欄へのフォーカスの頼み [{string.Join(",", focused)}]) はつかめない: " +
                    $"ドラッグ中 {Bar.IsDragging}、移動を処理しない ({moved})、取り込みの記録 {HarnessCapture.Captures - captures} 回");
                Bar.LeftUpCore(InWindow(b, far));
            }
            finally
            {
                g.CancelRenameCommand.Execute(null);
                Ui.Pump();
                FocusSeam.Fallback = fallback;
            }
            Isolation.Check(!g.IsEditing && ReferenceEquals(FocusSeam.Fallback, fallback), "(g) 名前の変更を取りやめ、フォーカスの受け口を戻した");
            Nothing("(g) のあと");
        }

        // ---- (a2) 動きありで落とす ----

        private void WithMotion()
        {
            var layer = Layer!;
            DragLiftLayer.MotionEnabled = () => true;
            var g = G(0);
            var before = Order();
            try
            {
                Lift(g);
                var copy = layer.CopyBounds;
                var w = ButtonOf(g).ActualWidth;
                Isolation.Check(Math.Abs(copy.Width - w * DesignTokens.DragLiftScale) < 0.01,
                    $"(a2) 動きあり: 写しは元の親タブの {DesignTokens.DragLiftScale} 倍 ({copy.Width:0.##}、元 {w:0.##})");
                Shoot("moving-motion");
                var at = At(G(3), 0.25);
                Bar.DropAt(at);
                var active = layer.IsActive;
                var source = g.IsDragSource;
                var target = layer.AnimationTarget;
                Ui.Pump();
                // 落ち着く先 (配置のあと、移った先の本物の親タブの左上) を待つ
                Ui.WaitUntil(() => layer.AnimationTarget is not null || !layer.IsActive, 2000);
                target = layer.AnimationTarget;
                var slot = ButtonOf(g).TranslatePoint(new Point(0, 0), layer);
                Isolation.Check(active && source && !_main.GroupDragDim && !Bar.IsDropLineVisible && HarnessCapture.Held == 0
                        && target is { } t && Math.Abs(t.X - slot.X) < 0.5 && Math.Abs(t.Y - slot.Y) < 0.5,
                    $"(a2) 落とした直後: 写しは出ていて ({active})、つかんだ親タブは枠だけのまま ({source})。薄さ・線・取り込みは無い。" +
                    $"写しは移った先の親タブ ({slot.X:0.#}, {slot.Y:0.#}) へ向かう ({target?.X:0.#}, {target?.Y:0.#})");
                var gone = Ui.WaitUntil(() => !layer.IsActive, 1000);
                var expected = before.ToList();
                expected.Remove(g.Name);
                expected.Insert(2, g.Name);
                Isolation.Check(gone && !g.IsDragSource && Order().SequenceEqual(expected) && ReferenceEquals(_main.ActiveGroup, g),
                    $"(a2) 1000 ms 以内に写しが消え ({gone})、枠だけでなくなる ({!g.IsDragSource})、並び {Join(Order())} (期待 {Join(expected)})、アクティブは同じ 1 番目だった親タブ");
                Nothing("(a2) 落ち着いたあと");
            }
            finally
            {
                DragLiftLayer.MotionEnabled = () => false;
                _main.MoveGroup(g, 0);
                Ui.Pump();
            }
            Isolation.Check(Order().SequenceEqual(before), $"(a2) 元の並びへ戻した ({Join(Order())})");
        }

        // ---- (h) 入りきらない数でのホイール ----

        private void WheelWhileDragging()
        {
            var service = _main.Service;
            var root = (FrameworkElement)_window.Content;
            var oldWidth = _window.Width;
            var added = new List<GroupModel>();
            var layer = Layer!;
            try
            {
                _window.Width = oldWidth - (root.ActualWidth - 900);
                for (var i = 6; i <= 14; i++)
                {
                    added.Add(service.AddGroup($"並べ替え_{i}"));
                }
                Ui.WaitUntil(() => Bar.RowPanel is { CanScroll: true } && _main.Groups.Count == 14, 10_000);
                var panel = Bar.RowPanel!;
                if (!Isolation.Check(panel.CanScroll && _main.Groups.Count == 14 && Math.Abs(panel.RowOffset) < 0.01,
                        $"(h) 準備: 中身の幅 900 で親タブ 14 個 ({_main.Groups.Count}) は帯に収まらず流せる ({panel.CanScroll})、送り {panel.RowOffset:0.#}"))
                {
                    return;
                }
                var g = G(1);
                Lift(g);
                // 3 番目の左の 4 分の 1 (挿入位置 2)。送ると、その点は 1 つ右の親タブの左半分になる
                var pointer = At(G(2), 0.25);
                Bar.DragTo(pointer);
                var index0 = Bar.DropIndex;
                var line0 = LineLeft;
                var copy0 = layer.CopyBounds;
                var offset0 = panel.RowOffset;
                var handled = Bar.WheelCore(-120);
                Ui.Pump();
                var expected = ExpectedIndex(pointer);
                var expectedLine = ButtonOf(_main.Groups[expected]).TranslatePoint(new Point(0, 0), Bar).X - 2;
                var copy1 = layer.CopyBounds;
                Isolation.Check(handled && panel.RowOffset > offset0 + 1 && index0 == 2 && Bar.DropIndex == expected && expected == 3
                        && Math.Abs(LineLeft - expectedLine) < 0.01 && Math.Abs(LineLeft - line0) > 1,
                    $"(h) ドラッグ中のホイール (下へ 1 段): 処理 {handled}、送り {offset0:0.#} → {panel.RowOffset:0.#}、同じ点の挿入位置 {index0} → {Bar.DropIndex} (期待 {expected})、" +
                    $"線の左 {line0:0.#} → {LineLeft:0.#} (期待 {expectedLine:0.#})");
                Isolation.Check(Math.Abs(copy1.X - copy0.X) < 0.01 && Math.Abs(copy1.Y - copy0.Y) < 0.01,
                    $"(h) 写しはポインターに付いたまま (ポインターは動いていない: ({copy0.X:0.#}, {copy0.Y:0.#}) → ({copy1.X:0.#}, {copy1.Y:0.#}))");
                // 層の線も、流したあとの帯の線と同じ所へ動いた
                LiftLineChecks.OnTop(_window, layer, Line!, "(h) ホイールで流したあと");

                // 先頭の前・最後の後ろ: 帯の左端・右端の点は、見えている最初の親タブ (左端で切れていても) の前・見えている最後の親タブ (右端で切れていても) の後ろ
                var box = Host.TransformToAncestor(_window).TransformBounds(new Rect(Host.RenderSize));
                var visible = VisibleIndices();
                var firstLeft = ButtonOf(_main.Groups[visible[0]]).TranslatePoint(new Point(0, 0), Host).X;
                Bar.DragTo(new Point(box.Left + 1, RowY));
                var first = Bar.DropIndex;
                var firstLine = LineLeft;
                Bar.DragTo(new Point(box.Right - 1, RowY));
                var last = Bar.DropIndex;
                var lastLine = LineLeft;
                var hostInBar = Host.TranslatePoint(new Point(0, 0), Bar).X;
                Isolation.Check(visible.Count > 0 && firstLeft < 0 && first == visible[0] && last == visible[^1] + 1
                        && firstLine >= hostInBar - 0.01 && lastLine <= hostInBar + Host.ActualWidth - 2 + 0.01,
                    $"(h) 帯の左端は見えている最初の親タブ ({visible.FirstOrDefault() + 1} 番目、左端で切れている: 左 {firstLeft:0.#}) の前 ({first})、" +
                    $"右端は見えている最後の親タブ ({visible.LastOrDefault() + 1} 番目) の後ろ ({last})。線は帯の中 ({firstLine:0.#} / {lastLine:0.#}、帯 {hostInBar:0.#}〜{hostInBar + Host.ActualWidth:0.#})");

                // 流して、つかんだ親タブを帯の外へ。動きありで取りやめると、写しは帯の左端 (元の場所に近い側) へ戻る
                for (var i = 0; i < 4 && ButtonOf(g).TranslatePoint(new Point(0, 0), Host).X + ButtonOf(g).ActualWidth > 0; i++)
                {
                    Bar.WheelCore(-120);
                    Ui.Pump();
                }
                var slot = ButtonOf(g);
                var slotLeft = slot.TranslatePoint(new Point(0, 0), Host).X;
                var outOfView = slotLeft + slot.ActualWidth <= 0;
                DragLiftLayer.MotionEnabled = () => true;
                try
                {
                    Bar.CancelDrag();
                    var target = layer.AnimationTarget;
                    var edge = Host.TranslatePoint(new Point(0, 0), layer);
                    var top = slot.TranslatePoint(new Point(0, 0), layer).Y;
                    Isolation.Check(outOfView && target is { } t && Math.Abs(t.X - edge.X) < 0.5 && Math.Abs(t.Y - top) < 0.5,
                        $"(h) つかんだ親タブが帯の外 (左 {slotLeft:0.#}、送り {panel.RowOffset:0.#}) のときの取りやめ: 写しは帯の左端 ({edge.X:0.#}, {top:0.#}) へ戻る ({target?.X:0.#}, {target?.Y:0.#})");
                    Ui.WaitUntil(() => !layer.IsActive, 1000);
                }
                finally
                {
                    DragLiftLayer.MotionEnabled = () => false;
                }
                Nothing("(h) 取りやめのあと");
            }
            finally
            {
                Bar.CancelDrag();
                foreach (var g in added)
                {
                    service.RemoveGroup(g);
                }
                _window.Width = oldWidth;
                Ui.WaitUntil(() => _main.Groups.Count == 5 && Bar.RowPanel is { CanScroll: false }, 10_000);
            }
            Isolation.Check(_main.Groups.Count == 5, $"(h) 足した親タブを消した ({_main.Groups.Count})");
        }

        /// <summary>見えている (帯の中に一部でも入っている) 親タブの番号。</summary>
        private List<int> VisibleIndices()
        {
            var list = new List<int>();
            for (var i = 0; i < _main.Groups.Count; i++)
            {
                var b = ButtonOf(_main.Groups[i]);
                var left = b.TranslatePoint(new Point(0, 0), Host).X;
                if (left + b.ActualWidth > 0 && left < Host.ActualWidth)
                {
                    list.Add(i);
                }
            }
            return list;
        }

        /// <summary>
        /// 窓の点の挿入位置を、場面の側で親タブの今の位置から求める: 見えている親タブの、帯の中に見えている部分の中央より左なら、その親タブの前。
        /// どの中央よりも右なら、見えている最後の親タブの後ろ。
        /// </summary>
        private int ExpectedIndex(Point inWindow)
        {
            var x = _window.TranslatePoint(inWindow, Host).X;
            var visible = VisibleIndices();
            foreach (var i in visible)
            {
                var b = ButtonOf(_main.Groups[i]);
                var left = Math.Max(0, b.TranslatePoint(new Point(0, 0), Host).X);
                var right = Math.Min(Host.ActualWidth, b.TranslatePoint(new Point(b.ActualWidth, 0), Host).X);
                if (x < (left + right) / 2)
                {
                    return i;
                }
            }
            return visible[^1] + 1;
        }

        // ---- (i) 途中で親タブが消える・増える・作業場が入れ替わる ----

        private void Interruptions()
        {
            var service = _main.Service;

            // つかんだ親タブそのものが消える
            var victim = G(1);
            Lift(victim);
            var dragging = Bar.IsDragging && victim.IsDragSource;
            service.RemoveGroup(victim.Model);
            Ui.Pump();
            Isolation.Check(dragging && !_main.Groups.Contains(victim) && !victim.IsDragSource,
                $"(i) ドラッグの途中でつかんだ親タブを削除: ドラッグ中だった ({dragging})、親タブは消え、消えた親タブの印も下りた ({!victim.IsDragSource})");
            Nothing("(i) つかんだ親タブを削除したあと");

            // 親タブが増える
            Lift(G(1));
            dragging = Bar.IsDragging;
            var added = service.AddGroup("並べ替え_追加");
            Ui.Pump();
            Isolation.Check(dragging && _main.Groups.Count == 5, $"(i) ドラッグの途中で親タブを追加: ドラッグ中だった ({dragging})、親タブ {_main.Groups.Count} 個");
            Nothing("(i) 親タブを追加したあと");
            service.RemoveGroup(added);
            Ui.Pump();

            // 作業場が入れ替わる (復元・取り込みと同じ入口)
            var dragged = G(2);
            Lift(dragged);
            dragging = Bar.IsDragging;
            _main.ReloadWorkspace(Workspace(context, DateTimeOffset.UtcNow, "group-drag-swap", new[] { "入れ替え_1", "入れ替え_2", "入れ替え_3" }));
            Ui.WaitUntil(() => Session.VisibleTabsSettled(_main), 10_000);
            Ui.Pump();
            Isolation.Check(dragging && _main.Groups.Count == 3 && _main.Groups[0].Name == "入れ替え_1" && !dragged.IsDragSource,
                $"(i) ドラッグの途中で作業場を入れ替え: ドラッグ中だった ({dragging})、親タブ {_main.Groups.Count} 個 ({_main.Groups.FirstOrDefault()?.Name} …)、前の作業場の親タブの印も下りた ({!dragged.IsDragSource})");
            Nothing("(i) 作業場を入れ替えたあと");
        }

        // ---- 画像 ----

        private void Shoot(string part)
        {
            context.Shoot(_window, part);
            if (!Isolation.CheckOffScreen(_window, part + " の切り抜きを書く前"))
            {
                return;
            }
            // タイトルバーと、その下 (写しが出る所) の 3 倍の切り抜き
            var root = (FrameworkElement)_window.Content;
            var at = Offset(Bar, root);
            var region = new Rect(Math.Max(0, at.X - 8), 0, Math.Min(root.ActualWidth - Math.Max(0, at.X - 8), 560), at.Y + Bar.ActualHeight + 40);
            const double zoom = 3;
            var bmp = Ui.RenderWindowContent(_window, zoom);
            var rect = new Int32Rect((int)Math.Round(region.X * zoom), (int)Math.Round(region.Y * zoom),
                Math.Min((int)Math.Round(region.Width * zoom), bmp.PixelWidth - (int)Math.Round(region.X * zoom)), (int)Math.Round(region.Height * zoom));
            context.WriteImage(new CroppedBitmap(bmp, rect), part + "-bar");
        }
    }
}
