using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;

namespace TndFinder.App.Controls;

/// <summary>
/// ペインのドラッグでの入れ替え (R06、設計書 2026-12-02 の 6.5)。つかむ印 (<c>PaneGrip</c>) か、タブの列の余白を押して、タブのドラッグと同じしきい値を超えて動かすと始まる。
/// 同じ親タブの、自分以外の見えているペインの上で離すと、2 つのペインの位置を入れ替える (<see cref="PaneViewModel.SwapWith"/>)。
/// 入口は <c>TabStrip.xaml.cs</c> のマウスのハンドラー (押した・動いた・離した・取り込みを失った) と、やめる所 (<see cref="CancelInProgress"/>)。
/// マウスはタブのドラッグと同じく取り込みで追う (<see cref="Services.MouseCaptureSeam"/>)。<c>AllowDrop</c>・OLE のドラッグ・写しの層は使わない。
/// 確認用ハーネスは、マウスを動かさずに点を渡して内側の口 (<see cref="PaneDragDownCore"/> など) を呼ぶ (場面 <c>pane-swap-drag</c>)。
/// </summary>
public partial class TabStrip
{
    // 押した (印か余白で、まだしきい値を超えていない) ・途中 (しきい値を超えた)
    private bool _panePressed;
    private Point _panePressPoint;
    private bool _paneDragging;
    private bool _paneCaptured;
    private PaneViewModel? _paneDragSource;
    private PaneViewModel? _paneDragTarget;
    private GroupViewModel? _paneDragGroup;
    private Window? _paneDragWindow;
    private object? _paneCursorBefore;

    /// <summary>ペインのドラッグの途中か (しきい値を超えて始まり、まだ終わっていない)。窓の「途中か」の判定と、確認用。</summary>
    internal bool IsPaneDragging => _paneDragging;

    /// <summary>ペインのドラッグの途中に、ポインターの下に在る相手のペイン (無ければ null)。確認用。</summary>
    internal PaneViewModel? PaneDragTarget => _paneDragging ? _paneDragTarget : null;

    /// <summary>押した点を控えている (しきい値の前)。確認用。</summary>
    internal bool IsPanePressed => _panePressed;

    /// <summary>押下かドラッグのために、窓か親タブへ購読している。確認用 (どの終わり方のあとも false)。</summary>
    internal bool IsPaneDragHooked => _paneDragWindow is not null || _paneDragGroup is not null;

    /// <summary>
    /// 左ボタンの押下: 押した所がつかむ印か、タブの列の余白 (<see cref="StripMouseDownCore"/> の余白と同じ決まり: タブでもボタンでも一覧でもない。スクロールバーの上は除く) で、
    /// つかむ印を出しているペインなら、押した点 (<paramref name="inStrip"/>、このタブバー基準) を控えて true。それ以外は何も控えずに false。
    /// </summary>
    internal bool PaneDragDownCore(DependencyObject? source, Point inSurface, Point inStrip)
    {
        // 古い控え (離した知らせを取りこぼした押下など) は、false を返す道でも残さない
        CancelPaneDrag();
        if (_pane is not { ShowsSwapGrip: true } || source is null)
        {
            return false;
        }
        var startsHere = IsInPaneGrip(source)
            || (!IsInsideButton(source) && !IsInOverflowList(source) && !IsInScrollBar(source) && HitTabAt(source, inSurface).Tab is null);
        if (!startsHere || !HookPaneDrag())
        {
            return false;
        }
        _panePressed = true;
        _panePressPoint = inStrip;
        return true;
    }

    /// <summary>
    /// マウスの移動: 押した点からタブのドラッグと同じしきい値を超えたら始め (つかんだペインを薄くし、マウスを取り込む)、途中なら <paramref name="inWindow"/> (窓基準) の下の相手に枠を出す。
    /// 途中なら true。ボタンが離れていたら (離したのを取りこぼした) やめる。
    /// </summary>
    internal bool PaneDragMoveCore(bool leftPressed, Point inStrip, Point inWindow)
    {
        if (!_panePressed && !_paneDragging)
        {
            return false;
        }
        if (!leftPressed)
        {
            CancelPaneDrag();
            return false;
        }
        if (!_paneDragging)
        {
            if (Math.Abs(inStrip.X - _panePressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(inStrip.Y - _panePressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return false;
            }
            if (!StartPaneDrag())
            {
                return false;
            }
        }
        SetPaneDragTarget(PaneUnder(inWindow));
        return true;
    }

    /// <summary>
    /// 左ボタンを離した: 始まっていなければ控えを捨てて false。始まっていれば、先にドラッグを終わらせ (取り込み・薄い表示・枠を下ろす)、そのあとで、
    /// 離した点 (<paramref name="inWindow"/>) の下に相手が在れば入れ替えを頼む (先に終わらせるので、窓の「途中か」に自分が断られない)。頼んだら true。
    /// </summary>
    internal bool PaneDragUpCore(Point inWindow)
    {
        if (!_paneDragging)
        {
            CancelPaneDrag();
            return false;
        }
        var target = PaneUnder(inWindow);
        var source = _paneDragSource;
        CancelPaneDrag();
        if (target is null || source is null)
        {
            return false;
        }
        source.SwapWith(target);
        return true;
    }

    /// <summary>
    /// ペインのドラッグの控えと途中をやめる (何も入れ替えない。2 回呼んでもよい)。Esc・取り込みを失った・窓が非アクティブ・親タブ・分割・並びが変わった・
    /// つかむ印を出さなくなった (スポットライト)・中身のつなぎ替え・隠れた・外された、から呼ぶ。状態を先に下ろしてから取り込みを放す
    /// (本物の取り込みの喪失の知らせが来ても何もしない)。
    /// </summary>
    internal void CancelPaneDrag()
    {
        _panePressed = false;
        var wasDragging = _paneDragging;
        _paneDragging = false;
        UnhookPaneDrag();
        if (!wasDragging)
        {
            return;
        }
        SetPaneDragTarget(null);
        if (_paneDragSource is { } source)
        {
            _paneDragSource = null;
            source.IsSwapDragSource = false;
        }
        if (_paneCursorBefore == DependencyProperty.UnsetValue)
        {
            ClearValue(CursorProperty);
        }
        else
        {
            SetValue(CursorProperty, _paneCursorBefore);
        }
        _paneCursorBefore = null;
        if (_paneCaptured)
        {
            _paneCaptured = false;
            Services.MouseCaptureSeam.Release(this);
        }
    }

    /// <summary>しきい値を超えた: 取り込み、つかんだペインを薄くし、移動の印のポインターにする。取り込めなければ始めない (false。控えと購読も捨てる)。</summary>
    private bool StartPaneDrag()
    {
        if (_pane is not { } pane || !Services.MouseCaptureSeam.Capture(this))
        {
            CancelPaneDrag();
            return false;
        }
        _panePressed = false;
        _paneDragging = true;
        _paneCaptured = true;
        _paneDragSource = pane;
        pane.IsSwapDragSource = true;
        _paneCursorBefore = ReadLocalValue(CursorProperty);
        Cursor = Cursors.SizeAll;
        return true;
    }

    // 窓のトンネルの知らせへの購読 (外すときに同じ物を渡す)
    private MouseEventHandler? _paneWindowMove;
    private MouseButtonEventHandler? _paneWindowLeftUp;
    private KeyEventHandler? _paneWindowKey;

    /// <summary>
    /// 押した時 (しきい値の前) から、窓と親タブを見張る: 窓の中の移動と左ボタンを離したことを、タブの列の外でも受ける (速く引くと、列が移動を 1 回も受けずにポインターが
    /// ペインの中へ出るため)。しきい値の前はマウスを取り込まない (余白のダブルクリックと中クリックの届き方を変えない)。Esc は処理済みの知らせも受ける
    /// (利用者が Esc をキーの割り当てに付けていても届く)。窓が無ければ控えない (false)。外すのは <see cref="UnhookPaneDrag"/> (<see cref="CancelPaneDrag"/> が必ず呼ぶ)。
    /// </summary>
    private bool HookPaneDrag()
    {
        if (_pane is not { } pane || Window.GetWindow(this) is not { } window)
        {
            return false;
        }
        _paneDragWindow = window;
        _paneWindowMove ??= OnPaneWindowMouseMove;
        _paneWindowLeftUp ??= OnPaneWindowLeftUp;
        _paneWindowKey ??= OnPaneDragKeyDown;
        window.PreviewMouseMove += _paneWindowMove;
        window.PreviewMouseLeftButtonUp += _paneWindowLeftUp;
        window.AddHandler(Keyboard.PreviewKeyDownEvent, _paneWindowKey, handledEventsToo: true);
        window.Deactivated += OnPaneDragWindowDeactivated;
        _paneDragGroup = pane.Group;
        if (_paneDragGroup is { } group)
        {
            group.PropertyChanged += OnPaneDragGroupChanged;
            group.Panes.CollectionChanged += OnPaneDragPanesChanged;
        }
        return true;
    }

    private void UnhookPaneDrag()
    {
        if (_paneDragGroup is { } group)
        {
            _paneDragGroup = null;
            group.PropertyChanged -= OnPaneDragGroupChanged;
            group.Panes.CollectionChanged -= OnPaneDragPanesChanged;
        }
        if (_paneDragWindow is { } window)
        {
            _paneDragWindow = null;
            window.PreviewMouseMove -= _paneWindowMove;
            window.PreviewMouseLeftButtonUp -= _paneWindowLeftUp;
            window.RemoveHandler(Keyboard.PreviewKeyDownEvent, _paneWindowKey);
            window.Deactivated -= OnPaneDragWindowDeactivated;
        }
    }

    /// <summary>窓の移動 (押した時から): <see cref="PaneDragMoveCore"/>。タブの列のハンドラーは、ペインのドラッグを扱わない (同じ移動を 2 回処理しない)。</summary>
    private void OnPaneWindowMouseMove(object sender, MouseEventArgs e)
    {
        if (_paneDragWindow is { } window && PaneDragMoveCore(e.LeftButton == MouseButtonState.Pressed, e.GetPosition(this), e.GetPosition(window)))
        {
            e.Handled = true;
        }
    }

    /// <summary>窓で左ボタンを離した (押した時から): <see cref="PaneDragUpCore"/>。途中だったなら処理済みにする。</summary>
    private void OnPaneWindowLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_paneDragWindow is not { } window)
        {
            return;
        }
        var wasDragging = _paneDragging;
        PaneDragUpCore(e.GetPosition(window));
        if (wasDragging)
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 窓の点の下の相手のペイン: 窓へのヒット テストで当たった要素の祖先の <see cref="PaneView"/> (タブのドラッグの <see cref="ClassifyDrop"/> と同じ求め方) が、
    /// 同じ親タブの、自分以外の見えているペインなら、そのペイン。ほか (自分・左ペイン・ツールバー・窓の外) は null。
    /// </summary>
    private PaneViewModel? PaneUnder(Point inWindow)
    {
        if (_pane is not { } mine || _paneDragWindow is not { } window)
        {
            return null;
        }
        var root = VisualTreeHelper.GetChildrenCount(window) > 0 ? VisualTreeHelper.GetChild(window, 0) as UIElement : null;
        if (root is null || !new Rect(root.RenderSize).Contains(inWindow))
        {
            return null;
        }
        for (var d = HitVisible(window, inWindow); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is PaneView { DataContext: PaneViewModel p })
            {
                return !ReferenceEquals(p, mine) && mine.OtherPanes.Contains(p) ? p : null;
            }
        }
        return null;
    }

    /// <summary>枠を出す相手を替える (<see cref="PaneViewModel.IsTabDropTarget"/>。前の相手で下ろしてから立てる。null で下ろすだけ)。</summary>
    private void SetPaneDragTarget(PaneViewModel? pane)
    {
        if (ReferenceEquals(pane, _paneDragTarget))
        {
            return;
        }
        if (_paneDragTarget is { } previous)
        {
            _paneDragTarget = null;
            previous.IsTabDropTarget = false;
        }
        if (pane is not null)
        {
            _paneDragTarget = pane;
            pane.IsTabDropTarget = true;
        }
    }

    private void OnPaneDragKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && PaneDragEscapeCore())
        {
            e.Handled = true;
        }
    }

    /// <summary>Esc の中身。ドラッグが始まっていたときだけ true (処理済みにする)。押しただけの控えは捨てるが、Esc は止めない (切り取りの取りやめなど)。</summary>
    internal bool PaneDragEscapeCore()
    {
        var wasDragging = _paneDragging;
        if (wasDragging || _panePressed)
        {
            CancelPaneDrag();
        }
        return wasDragging;
    }

    private void OnPaneDragWindowDeactivated(object? sender, EventArgs e) => CancelPaneDrag();

    /// <summary>途中に、親タブの分割が変わった・親タブがアクティブでなくなった: やめる。</summary>
    private void OnPaneDragGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GroupViewModel.Layout) or nameof(GroupViewModel.IsActive) or null)
        {
            CancelPaneDrag();
        }
    }

    /// <summary>途中に、見えているペインが増えた・減った・並びが変わった: やめる。</summary>
    private void OnPaneDragPanesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => CancelPaneDrag();

    private bool IsInPaneGrip(DependencyObject source) => ReferenceEquals(source, PaneGrip) || (source is Visual v && PaneGrip.IsAncestorOf(v));

    /// <summary>要素がスクロールバーの中か (このタブバーまで上る)。</summary>
    private static bool IsInScrollBar(DependencyObject? d)
    {
        for (; d is not null and not TabStrip; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ScrollBar)
            {
                return true;
            }
        }
        return false;
    }
}
