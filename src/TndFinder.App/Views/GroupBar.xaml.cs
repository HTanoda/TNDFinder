using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>
/// 最上部のグループのタブ (親タブ)。クリックで切り替え、ダブルクリックで名前をその場で変更、右クリックでメニュー。
/// タブの間の線 (<see cref="TabRowPanel"/>) がホバー中のタブの左右に出ないように、マウスの下のタブをパネルに知らせる。
/// 自前のタイトルバーではタイトルバーの行に、OS 標準のタイトルバーではその下の行に置かれる (<c>MainWindow</c> が決める)。
/// 入りきらないときは名前を縮め、それでも入らなければホイールで横に送る (<see cref="OnPreviewMouseWheel"/>)。
/// 親タブはドラッグで並べ替えられる (0.2.3 Task 13、設計書 5.3。子タブの <see cref="TabStrip"/> と同じ作り: 写しは <see cref="DragLiftLayer"/>、取り込みは
/// <see cref="Services.MouseCaptureSeam"/>、後始末は <see cref="EndDrag"/> の 1 つ)。落とせるのは帯の見えている範囲 (上下 24 まで) だけで、ほかは取りやめ。
/// </summary>
public partial class GroupBar : UserControl
{
    private TabRowPanel? _rowPanel;

    public GroupBar()
    {
        InitializeComponent();
        // ボタンが押下中に処理済みにした移動も受ける
        AddHandler(MouseMoveEvent, new MouseEventHandler((_, e) => RowPanel?.TrackHover(e.OriginalSource as DependencyObject)), handledEventsToo: true);
        MouseLeave += (_, _) => RowPanel?.TrackHover(null);
        UpdateMarkHeight();
        Loaded += (_, _) => UpdateMarkHeight();
        // 親タブの並べ替えのドラッグ (0.2.3 Task 13)。押下はボタンより先に受ける (ボタンは押下を処理済みにして自分で取り込む)
        PreviewMouseLeftButtonDown += OnPreviewLeftDown;
        PreviewMouseMove += OnPreviewDragMove;
        PreviewMouseLeftButtonUp += OnPreviewLeftUp;
        PreviewMouseWheel += OnPreviewDragWheel;
        LostMouseCapture += OnLostMouseCapture;
        // 外された (標準のタイトルバーとの付け替え・窓を閉じる): 写しは戻さずにすぐ消す
        Unloaded += (_, _) => EndDrag(DragEnd.Remove);
    }

    // いま Resources に入れているハイコントラストの下線の高さ (DIP)。まだなら NaN
    private double _markHeight = double.NaN;

    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateMarkHeight();
    }

    /// <summary>ハイコントラストでのアクティブなグループの下線 (2 DIP) を、いまの DPI のデバイス ピクセルの整数にする (修正 2)。</summary>
    private void UpdateMarkHeight()
    {
        var h = Core.Layout.DeviceRounding.Round(2, System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY);
        if (h == _markHeight)
        {
            return;
        }
        _markHeight = h;
        Resources["Tnd.GroupMarkHeight"] = h;
    }

    // 控えたパネルが GroupsHost の中に無くなったら (テンプレートの張り直しで作り直された。TabStrip.RowPanel と同じ) 探し直す
    internal TabRowPanel? RowPanel => _rowPanel is { } panel && panel.IsDescendantOf(GroupsHost)
        ? panel
        : _rowPanel = VisualTreeUtil.FindDescendant<TabRowPanel>(GroupsHost);

    /// <summary>ホイール 1 段 (120) で横に送る量 (px)。お気に入りバーと同じ。</summary>
    internal const double WheelStep = FavoritesBar.WheelStep;

    private int _wheelAccum;

    /// <summary>
    /// 入りきらない親タブをホイールで横に送る (下へ回すと右の親タブが見える)。入りきっているときは何もしない。お気に入りバーと同じ流儀で、
    /// 高分解能のホイールは 120 たまるごとに 1 段 (<see cref="WheelStep"/>) 動かし、向きが変わったらたまった分を捨てる。
    /// </summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ScrollByWheel(e.Delta))
        {
            e.Handled = true;
        }
    }

    /// <summary>ホイールの <paramref name="delta"/> で帯を送る (<see cref="OnPreviewMouseWheel"/> の中身)。送れる帯なら true (知らせを処理済みにする)。</summary>
    private bool ScrollByWheel(int delta)
    {
        if (delta == 0 || RowPanel is not { CanScroll: true } panel)
        {
            return false;
        }
        if (Math.Sign(delta) != Math.Sign(_wheelAccum))
        {
            _wheelAccum = 0;
        }
        _wheelAccum += delta;
        var steps = _wheelAccum / Mouse.MouseWheelDeltaForOneLine;
        if (steps != 0)
        {
            _wheelAccum -= steps * Mouse.MouseWheelDeltaForOneLine;
            panel.ScrollBy(-steps * WheelStep);
        }
        return true;
    }

    // ---- 並べ替えのドラッグ (0.2.3 Task 13、設計書 5.3) ----
    //
    // 子タブ (TabStrip) と同じ作り: 押す → しきい値を超えたら始める (GroupBar が MouseCaptureSeam で取り込む) → 動かす → 離す。
    // 親タブはボタンで、Click (離したとき) で切り替わる。押下はボタンより先に (Preview で) 控えるだけで、しきい値の手前ではボタンの押下・Click・ダブルクリック・
    // 右クリックのメニューに何もしない。始めたら GroupBar が取り込みを取るので、ボタンは取り込みを失って押下を解き (ButtonBase.OnLostMouseCapture)、離しはボタンへ届かない
    // (取り込んだ GroupBar へ届く)。念のため、ドラッグのあとの離しは Preview で処理済みにする (ボタンの OnMouseLeftButtonUp が走らず、Click にならない)。
    // 「ドラッグ中か」はドラッグ自身の状態 (_dragging) で決める (記録だけの差し込み口では IsMouseCaptured が立たない)。後始末はどの出口も EndDrag の 1 つ。

    private GroupViewModel? _pressGroup;
    private Point _pressPoint;
    private bool _dragging;
    private bool _captured;
    private int _dropIndex = -1;
    private Window? _dragWindow;
    // 始めに控えた物: つかんだ親タブ (枠だけにした)、薄くした MainViewModel、見張っている親タブの並び
    private GroupViewModel? _dragSource;
    private MainViewModel? _dimmed;
    private MainViewModel? _watched;
    private DragLiftLayer? _lift;
    private int _liftGeneration;
    // 最後に DragTo した点 (窓の左上基準)。ホイールで帯を流したあと、同じ点で線を計算し直す
    private Point? _lastPointer;

    /// <summary>ドラッグ中の挿入位置 (移動前の並びでの位置。<see cref="MainViewModel.MoveGroup"/> と同じ意味)。落とせる所でなければ・ドラッグしていなければ -1。確認用。</summary>
    internal int DropIndex => _dragging ? _dropIndex : -1;

    /// <summary>挿入位置の線が出ているか。確認用。</summary>
    internal bool IsDropLineVisible => DropLine.Visibility == Visibility.Visible;

    /// <summary>ドラッグ中か (しきい値を超えて始まり、まだ終わっていない)。確認用。</summary>
    internal bool IsDragging => _dragging;

    private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        // ダブルクリックの 2 回目 (名前の変更) ではつかまない
        if (e.ClickCount != 1 || GroupOf(e.OriginalSource as DependencyObject) is not { } group)
        {
            return;
        }
        LeftDownCore(group, e.GetPosition(this));
    }

    /// <summary>
    /// 親タブの左ボタンの押下 (<see cref="OnPreviewLeftDown"/>): 押した親タブと点 (この GroupBar 基準) を控えるだけ (切り替えは今までどおりボタンの Click)。
    /// 名前の変更の欄が出ている親タブはつかめない。ドラッグの途中なら何もしない。確認用ハーネスは、マウスを動かさずにこれを呼ぶ。
    /// </summary>
    internal void LeftDownCore(GroupViewModel group, Point inBar)
    {
        if (_dragging || group.IsEditing || DataContext is not MainViewModel main || !main.Groups.Contains(group) || ButtonOf(group) is null)
        {
            return;
        }
        _pressGroup = group;
        _pressPoint = inBar;
    }

    private void OnPreviewDragMove(object sender, MouseEventArgs e)
    {
        if (_pressGroup is null)
        {
            return;
        }
        var window = _dragWindow ?? Window.GetWindow(this);
        if (MoveCore(e.LeftButton == MouseButtonState.Pressed, e.GetPosition(this), window is null ? null : e.GetPosition(window)))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// マウスの移動 (<see cref="OnPreviewDragMove"/>): 押したままで、押した点からしきい値 (<see cref="SystemParameters.MinimumHorizontalDragDistance"/> /
    /// <see cref="SystemParameters.MinimumVerticalDragDistance"/>) を超えたらドラッグを始め、ドラッグ中なら <see cref="DragTo"/>。処理した (ドラッグ中) なら true。
    /// <paramref name="inBar"/> はこの GroupBar 基準、<paramref name="inWindow"/> は窓基準。
    /// </summary>
    internal bool MoveCore(bool leftPressed, Point inBar, Point? inWindow)
    {
        if (_pressGroup is null)
        {
            return false;
        }
        if (!leftPressed)
        {
            // 離したのを取りこぼした
            CancelDrag();
            return false;
        }
        if (!_dragging)
        {
            if (Math.Abs(inBar.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(inBar.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return false;
            }
            StartDrag();
            if (!_dragging)
            {
                // 取り込めなかった: ふつうの押下のまま (ボタンが取り込んでいて、離すと Click になる)。この移動は処理していない
                return false;
            }
        }
        if (inWindow is { } p)
        {
            DragTo(p);
        }
        return true;
    }

    private void OnPreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressGroup is null)
        {
            return;
        }
        if (LeftUpCore(_dragWindow is { } window ? e.GetPosition(window) : null))
        {
            // ボタンの OnMouseLeftButtonUp を走らせない (Click にしない)
            e.Handled = true;
        }
    }

    /// <summary>
    /// 左ボタンを離した (<see cref="OnPreviewLeftUp"/>): ドラッグ中なら離した位置 (窓基準) で <see cref="DropAt"/>、そうでなければ控えを外すだけ (ボタンの Click がそのまま切り替える)。
    /// ドラッグ中だったら true (離しを処理済みにする)。
    /// </summary>
    internal bool LeftUpCore(Point? inWindow)
    {
        if (_pressGroup is null)
        {
            return false;
        }
        var wasDragging = _dragging;
        if (wasDragging && inWindow is { } p)
        {
            DropAt(p);
        }
        else
        {
            CancelDrag();
        }
        return wasDragging;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        // ボタンが取り込みを GroupBar へ渡したときの知らせ (元はボタン) も上がってくる。自分の取り込みの喪失だけを見る
        if (ReferenceEquals(e.OriginalSource, this))
        {
            OnLostCaptureCore();
        }
    }

    /// <summary>
    /// 取り込みを失った (窓が非アクティブになった、ほかが取り込んだ): ドラッグ中なら取りやめ (写しは元の場所へ戻る)。自分で放したとき (後始末の中) は、
    /// ドラッグの状態を先に下ろしてあるので何もしない。記録だけの差し込み口では本物の知らせが来ないので、確認用ハーネスはこれを直接呼ぶ。
    /// </summary>
    internal void OnLostCaptureCore()
    {
        if (_dragging)
        {
            CancelDrag();
        }
    }

    private void OnDragKeyDown(object sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            CancelDrag();
            e.Handled = true;
        }
    }

    private void OnDragWindowDeactivated(object? sender, EventArgs e) => OnLostCaptureCore();

    private void OnPreviewDragWheel(object sender, MouseWheelEventArgs e)
    {
        // ドラッグしていなければ帯の ItemsControl の OnPreviewMouseWheel が受ける (取り込み中のホイールは GroupBar へ来て、そこへは届かない)
        if (_dragging && WheelCore(e.Delta))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// ドラッグ中のホイール (設計書 5.3 の最後の段落): 帯を流し (<see cref="RowPanel"/> の <see cref="TabRowPanel.ScrollBy"/>。ふだんのホイールと同じ量)、
    /// 最後の点で線を計算し直す (写しはポインターに付いたまま)。端へ寄せたときの自動の送りはしない。ドラッグ中で、流せる帯なら true。
    /// </summary>
    internal bool WheelCore(int delta)
    {
        if (!_dragging || !ScrollByWheel(delta))
        {
            return false;
        }
        // 送りは配置で効く。流したあとの位置で線を出すため、ここで配置を済ませる (流したときだけ。動かしているだけでは配置をやり直さない)
        RowPanel?.UpdateLayout();
        if (_lastPointer is { } p)
        {
            DragTo(p);
        }
        return true;
    }

    /// <summary>
    /// ドラッグを始める (しきい値を超えた。<see cref="MoveCore"/>): 窓の Esc と非アクティブ化を受け、GroupBar がマウスを取り込む (<see cref="Services.MouseCaptureSeam"/>)。
    /// 取り込めなければ何も出さずに控えごと外す (ふつうのクリックのまま)。取り込めたら持ち上げる (<see cref="Lift"/>)。押下が無ければ何もしない。
    /// </summary>
    internal void StartDrag()
    {
        if (_pressGroup is null || _dragging || DataContext is not MainViewModel)
        {
            return;
        }
        _dragging = true;
        RowPanel?.TrackHover(null);
        _dragWindow = Window.GetWindow(this);
        if (_dragWindow is not null)
        {
            _dragWindow.PreviewKeyDown += OnDragKeyDown;
            _dragWindow.Deactivated += OnDragWindowDeactivated;
        }
        _captured = Services.MouseCaptureSeam.Capture(this);
        if (!_captured || _dragWindow is null)
        {
            EndDrag(DragEnd.Remove);
            return;
        }
        Lift();
    }

    /// <summary>
    /// 持ち上げる表示 (設計書 5.3 の 1・2): つかんだ親タブの写しを窓の重ね層に出し (先に、今の見た目のまま写す)、つかんだ親タブを「枠だけ」にし、
    /// ほかの親タブを薄くする (ハイコントラストでは薄くしない)。親タブの並びを見張り、増えた・減った・入れ替わった (作業場の入れ替えを含む) らドラッグを取りやめる。
    /// </summary>
    private void Lift()
    {
        if (_pressGroup is not { } group || DataContext is not MainViewModel main)
        {
            return;
        }
        _lift = DragLiftLayer.Find(this);
        if (_lift is not null && ButtonOf(group) is { } button)
        {
            _lift.Begin(button, TranslatePoint(_pressPoint, button));
            _liftGeneration = _lift.Generation;
        }
        _dragSource = group;
        group.IsDragSource = true;
        if (!Services.ThemeService.HighContrastInEffect)
        {
            _dimmed = main;
            main.GroupDragDim = true;
        }
        _watched = main;
        main.Groups.CollectionChanged += OnDragGroupsChanged;
    }

    /// <summary>ドラッグ中に親タブが増えた・減った・並びが変わった・作業場が入れ替わった: 取りやめ (位置が変わるので写しは戻さずに消す)。</summary>
    private void OnDragGroupsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => EndDrag(DragEnd.Remove);

    /// <summary>
    /// ドラッグ中の点 (窓の左上基準): 写しをポインターに付け、落とせる所 (<see cref="DropIndexAt"/>) なら線を出し、そうでなければ線を消す。
    /// 離したとき (<see cref="DropAt"/>) は同じ点でこれを呼んでから、ここで出した線のとおりにする。
    /// </summary>
    internal void DragTo(Point inWindow)
    {
        if (!_dragging || _dragWindow is null)
        {
            return;
        }
        _lastPointer = inWindow;
        _lift?.MoveTo(inWindow);
        var (index, x, top, height) = DropIndexAt(_dragWindow, inWindow);
        _dropIndex = index;
        if (index < 0)
        {
            HideDropLine();
            return;
        }
        Canvas.SetLeft(DropLine, x);
        Canvas.SetTop(DropLine, top);
        DropLine.Height = height;
        DropLine.Visibility = Visibility.Visible;
        // 同じ線を持ち上げの層にも出す (写しより上。この帯の線は層の下にあり、写しに隠れる。0.2.3 最終の直し F1)。層は線を出したときに控え、消すときも同じ層で消す (_lift は離すと外れるので別に控える)
        _lineLayer ??= DragLiftLayer.Find(this);
        _lineLayer?.ShowDropLine(this, new Rect(DropLayer.TranslatePoint(new Point(x, top), _dragWindow), new Size(DropLine.Width, height)));
    }

    // 線を出した持ち上げの層 (消すときに同じ層で消す)
    private DragLiftLayer? _lineLayer;

    /// <summary>
    /// 窓の点の挿入位置と線の位置 (この GroupBar 基準)。落とせるのは、帯 (親タブの並び <c>GroupsHost</c>) の見えている範囲の横の中で、縦が帯の上下
    /// <see cref="Core.Theme.DesignTokens.DragBandMargin"/> まで (<see cref="Core.Layout.TabDropRules.InBand"/>) の所だけ。「+」・タイトル・窓の移動の空き・窓の外は -1。
    /// 位置は見えている親タブ (帯の中に一部でも入っている物) の間で、見えている部分の中央より左ならその親タブの前 (<see cref="TabDropMath.Hit"/>)。見えている最初の親タブより左は
    /// その前、見えている最後の親タブより右はその後ろ (流れて隠れた親タブの間には落とさない)。窓へのヒット テストは使わない (位置だけで決める)。
    /// </summary>
    private (int Index, double X, double Top, double Height) DropIndexAt(Window window, Point inWindow)
    {
        var none = (-1, 0.0, 0.0, 0.0);
        if (DataContext is not MainViewModel main || VisualTreeHelper.GetChildrenCount(window) == 0
            || VisualTreeHelper.GetChild(window, 0) is not UIElement root || !new Rect(root.RenderSize).Contains(inWindow)
            || !window.IsAncestorOf(GroupsHost))
        {
            return none;
        }
        var band = GroupsHost.TransformToAncestor(window).TransformBounds(new Rect(GroupsHost.RenderSize));
        if (inWindow.X < band.Left || inWindow.X > band.Right || !Core.Layout.TabDropRules.InBand(band.Top, band.Bottom, inWindow.Y))
        {
            return none;
        }
        var rects = new List<Rect>();
        var real = new List<int>();
        for (var i = 0; i < main.Groups.Count; i++)
        {
            if (ButtonOf(main.Groups[i]) is not { IsVisible: true } button)
            {
                continue;
            }
            var r = button.TransformToAncestor(GroupsHost).TransformBounds(new Rect(button.RenderSize));
            if (r.Right > 0 && r.Left < GroupsHost.ActualWidth)
            {
                // 見えている部分だけ (流れて端で切れている親タブは、見えている部分の中央で前・後ろを分ける)
                rects.Add(Rect.Intersect(r, new Rect(0, r.Top, GroupsHost.ActualWidth, r.Height)));
                real.Add(i);
            }
        }
        if (rects.Count == 0)
        {
            return none;
        }
        var p = window.TranslatePoint(inWindow, GroupsHost);
        // 帯は 1 行: 縦は帯の中に置いて行を選ぶ (上下の余白の点も同じ行)
        var hit = TabDropMath.Hit(rects, new Point(p.X, rects[0].Top + rects[0].Height / 2));
        var index = hit.Index >= real.Count ? real[^1] + 1 : real[hit.Index];
        var (x, top, height) = TabDropMath.IndicatorAt(rects, hit.Anchor, hit.After, TabGap);
        // 見えている範囲の中に収める (流れて端で切れている親タブの外側の線を、帯の外に出さない)
        x = Math.Clamp(x, 0, Math.Max(0, GroupsHost.ActualWidth - DropLine.Width));
        var at = GroupsHost.TranslatePoint(new Point(x, top), this);
        return (index, at.X, at.Y, height);
    }

    /// <summary>親タブの間隔 (GroupBar.xaml の TabRowPanel の ItemGap と、ボタンの右の余白 2)。線は間の中央に出る。</summary>
    private const double TabGap = 2;

    /// <summary>
    /// 離した位置 (窓の左上基準) で確定する: 同じ点で <see cref="DragTo"/> を呼び、線が出ていればその位置へ並べ替える (<see cref="MainViewModel.MoveGroup"/>。
    /// 同じ位置なら動かず、何も知らせない)。線が無ければ取りやめ (写しは元の場所へ戻る)。アクティブな親タブは変えない。
    /// </summary>
    internal void DropAt(Point inWindow)
    {
        if (_pressGroup is not { } group)
        {
            return;
        }
        var wasDragging = _dragging;
        if (wasDragging)
        {
            DragTo(inWindow);
        }
        var index = _dropIndex;
        var main = DataContext as MainViewModel;
        var drops = wasDragging && index >= 0 && main is not null;
        // 落とすなら写しは後で落ちる先へ動かす (つかんだ親タブを枠だけから戻す終わりは写しに預ける)。落とさないなら元の場所へ戻す
        var lift = EndDrag(drops ? DragEnd.Drop : DragEnd.Return);
        try
        {
            if (!drops)
            {
                return;
            }
            main!.MoveGroup(group, index);
            if (lift is not null)
            {
                SettleLift(lift, group);
                // 写しの始末は SettleLift へ渡した
                lift = null;
            }
        }
        finally
        {
            // 移動が投げた・途中で戻った: 写しを残さない (預けた終わりがつかんだ親タブを枠だけから戻す)
            lift?.Clear();
        }
    }

    /// <summary>
    /// 落とした親タブの写しを、移った先の本物の親タブの位置へ落ち着かせる (設計書 5.3 の 4)。動きなしなら同期で消す。動きありなら、並びが変わった後の配置を待ってから
    /// (Loaded) 本物の親タブの左上 (帯の見えている範囲に収めた位置) へ動かす。待つ間に次のドラッグが写しを替えていたら何もしない。親タブが見つからなければ写しを消す。
    /// </summary>
    private void SettleLift(DragLiftLayer lift, GroupViewModel group)
    {
        if (!DragLiftLayer.MotionEnabled())
        {
            lift.Settle(default, static () => { });
            return;
        }
        var generation = lift.Generation;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (lift.Generation != generation || !lift.IsActive)
            {
                return;
            }
            if (SlotInWindow(group) is not { } at)
            {
                lift.Clear();
                return;
            }
            lift.Settle(at, static () => { });
        });
    }

    /// <summary>
    /// 親タブの今の左上 (窓の左上基準) を、帯の見えている範囲に収めた位置 (流れて帯の外にあれば、近い側の帯の端)。写しの落ち着く先・戻る先。見つからなければ null。
    /// </summary>
    private Point? SlotInWindow(GroupViewModel group)
    {
        if (ButtonOf(group) is not { IsVisible: true } button || Window.GetWindow(button) is not { } window || !window.IsAncestorOf(GroupsHost))
        {
            return null;
        }
        var left = button.TranslatePoint(new Point(0, 0), GroupsHost);
        var x = Math.Clamp(left.X, 0, Math.Max(0, GroupsHost.ActualWidth - button.ActualWidth));
        return GroupsHost.TranslatePoint(new Point(x, left.Y), window);
    }

    /// <summary>ドラッグの終わり方 (<see cref="EndDrag"/>): 写しをどうするか。TabStrip と同じ 3 つ。</summary>
    private enum DragEnd
    {
        /// <summary>取りやめ (Esc・取り込みの喪失・非アクティブ化・落とす先が無い): 写しは元の場所の今の位置 (帯の外なら帯の端) へ戻る (動きなしなら消える)。</summary>
        Return,

        /// <summary>落とした: 写しは呼び出し側が落ちる先へ動かす (<see cref="SettleLift"/>)。</summary>
        Drop,

        /// <summary>元の場所が当てにならない取りやめ (親タブの増減・作業場の入れ替え・外された・取り込めなかった): 写しはすぐ消す。</summary>
        Remove,
    }

    /// <summary>ドラッグをやめる (Esc・取り込みの喪失・離した)。並びは変えない。後始末は <see cref="EndDrag"/>。</summary>
    internal void CancelDrag() => EndDrag(DragEnd.Return);

    /// <summary>
    /// ドラッグの後始末 (どの出口もここを通す。2 回呼んでもよい): 線を消し、窓の Esc と非アクティブ化の購読と親タブの並びの見張りを外し、薄さを下ろし
    /// (始めに控えた MainViewModel で)、控えを外し、取り込んでいれば差し込み口で放す (放す前にドラッグの状態を下ろすので、本物の喪失の知らせが来ても何もしない)。
    /// つかんだ印 (<see cref="GroupViewModel.IsDragSource"/>。始めに控えた親タブで) は、写しを戻す・落とすときは写しが消えるときに、ほかはすぐ下ろす
    /// (親タブが消えていても印を下ろすだけなので害はない)。写しは <paramref name="how"/> のとおり: 戻す・すぐ消す・<see cref="DragEnd.Drop"/> なら残して返す。
    /// </summary>
    private DragLiftLayer? EndDrag(DragEnd how)
    {
        var wasDragging = _dragging;
        _dragging = false;
        _dropIndex = -1;
        _lastPointer = null;
        HideDropLine();
        if (_dragWindow is not null)
        {
            _dragWindow.PreviewKeyDown -= OnDragKeyDown;
            _dragWindow.Deactivated -= OnDragWindowDeactivated;
            _dragWindow = null;
        }
        if (_watched is { } watched)
        {
            _watched = null;
            watched.Groups.CollectionChanged -= OnDragGroupsChanged;
        }
        if (_dimmed is { } dimmed)
        {
            _dimmed = null;
            dimmed.GroupDragDim = false;
        }
        var source = _dragSource;
        _dragSource = null;
        // 戻る先は、控えを外す前の今の位置で決める (流れて帯の外なら帯の端)
        var back = how == DragEnd.Return && source is not null ? SlotInWindow(source) : null;
        _pressGroup = null;
        if (_captured)
        {
            _captured = false;
            Services.MouseCaptureSeam.Release(this);
        }
        var lift = _lift;
        _lift = null;
        if (!wasDragging && lift is null)
        {
            EndSource(source);
            return null;
        }
        // 写しがこのドラッグの物で、まだ出ているときだけ写しに任せる (別のドラッグの Begin が替えていれば、前の写しの終わりはもう呼ばれている)
        if (lift is null || lift.Generation != _liftGeneration || !lift.IsActive || how == DragEnd.Remove)
        {
            if (lift is not null && lift.Generation == _liftGeneration)
            {
                lift.Clear();
            }
            EndSource(source);
            return null;
        }
        // つかんだ親タブは、写しが落ち着く (戻る) まで枠だけのまま (設計書 5.3 の 4)。終わりは写しが消えるときにちょうど 1 回呼ばれる
        void Done() => EndSource(source);
        if (how == DragEnd.Return)
        {
            if (back is { } to)
            {
                lift.Return(to, Done);
            }
            else
            {
                lift.Return(Done);
            }
            return null;
        }
        lift.Land(Done);
        return lift;
    }

    private static void EndSource(GroupViewModel? source)
    {
        if (source is not null)
        {
            source.IsDragSource = false;
        }
    }

    /// <summary>挿入位置の線を消す (持ち上げの層に出した同じ線も)。</summary>
    private void HideDropLine()
    {
        DropLine.Visibility = Visibility.Collapsed;
        _lineLayer?.HideDropLine(this);
        _lineLayer = null;
    }

    /// <summary>親タブのボタン (帯の項目の入れ物の中の Button)。まだ作られていなければ null。</summary>
    private Button? ButtonOf(GroupViewModel group) =>
        GroupsHost.ItemContainerGenerator.ContainerFromItem(group) is DependencyObject container ? VisualTreeUtil.FindDescendant<Button>(container) : null;

    /// <summary>要素を含む親タブ (帯のボタンの中の要素なら、その親タブ。名前の変更の欄の中・「+」・帯の外は null)。</summary>
    private GroupViewModel? GroupOf(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, GroupsHost); d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is TextBox)
            {
                return null;
            }
            if (d is Button { DataContext: GroupViewModel group })
            {
                return group;
            }
        }
        return null;
    }

    private void OnGroupDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && sender is FrameworkElement { DataContext: GroupViewModel vm } && !vm.IsEditing)
        {
            vm.BeginRenameCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox box && box.IsVisible)
        {
            // 表示が確定してからフォーカスする (同じ描画パスでは Focus が効かない)
            box.Dispatcher.BeginInvoke(() =>
            {
                if (!Controls.FocusSeam.Redirect("group-rename", box))
                {
                    box.Focus();
                }
                box.SelectAll();
            });
        }
    }

    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: GroupViewModel vm })
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                vm.CommitRenameCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape:
                vm.CancelRenameCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: GroupViewModel { IsEditing: true } vm })
        {
            vm.CommitRenameCommand.Execute(null);
        }
    }
}
