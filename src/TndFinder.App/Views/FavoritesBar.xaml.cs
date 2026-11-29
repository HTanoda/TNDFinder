using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Shell;

namespace TndFinder.App.Views;

/// <summary>
/// お気に入りバー。押した瞬間に押下の色、離したときに開く (押したまま動かすと並べ替え)。中クリック = 背景の新しいタブ。
/// 右クリック = 新しいタブで開く (前面) / 名前の変更 / 削除。並べ替えはマウスのキャプチャで行う (OLE のドラッグは使わない。タブバーと同じ)。
/// 入りきらない項目はホイールで横に送る (スクロールバーは出さない)。並べ替えの枠 (<see cref="ItemRects"/>) は Surface 基準なので、送った分も反映される。
/// </summary>
public partial class FavoritesBar : UserControl
{
    /// <summary>項目の押下中 (押した瞬間から離すまで)。テンプレートのトリガーが背景を変える。</summary>
    public static readonly DependencyProperty IsPressedProperty = DependencyProperty.RegisterAttached(
        "IsPressed", typeof(bool), typeof(FavoritesBar), new FrameworkPropertyMetadata(false));

    /// <summary>ホイール 1 段 (120) で横に送る量 (px)。</summary>
    internal const double WheelStep = 60;

    private FavoriteItemViewModel? _pressItem;
    private FrameworkElement? _pressRoot;
    private Point _pressPoint;
    private bool _dragging;
    private int _dropIndex = -1;
    private int _wheelAccum;
    private double? _pendingScroll;

    public FavoritesBar()
    {
        InitializeComponent();
        AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnMouseDownCore), handledEventsToo: true);
        Scroller.ScrollChanged += (_, _) => _pendingScroll = null;
        LostMouseCapture += (_, _) =>
        {
            if (_dragging)
            {
                CancelDrag();
            }
        };
    }

    public static bool GetIsPressed(DependencyObject d) => (bool)d.GetValue(IsPressedProperty);

    public static void SetIsPressed(DependencyObject d, bool value) => d.SetValue(IsPressedProperty, value);

    /// <summary>ドラッグ中の挿入位置 (移動前の並び)。ドラッグしていなければ -1。確認用。</summary>
    internal int DropIndex => _dragging ? _dropIndex : -1;

    private FavoritesViewModel? Vm => DataContext as FavoritesViewModel;

    // ---- 押下・クリック・並べ替え ----

    private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (source is null || VisualTreeUtil.IsInside<TextBox>(source))
        {
            return;
        }
        var (item, root) = HitItem(source);
        if (item is null || root is null || FavoriteRename.IsEditingIn(item, this))
        {
            return;
        }
        // 名前を変えている最中の項目 (この画面か左ペインのリスト) があれば確定する (項目はフォーカスを取らないので、入力欄の LostKeyboardFocus は来ない)
        if (Vm is { } vm)
        {
            foreach (var editing in vm.Items.Where(i => i.IsRenaming).ToList())
            {
                vm.CommitRename(editing);
            }
        }
        ClearPress();
        _pressItem = item;
        _pressRoot = root;
        _pressPoint = e.GetPosition(this);
        SetIsPressed(root, true);
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressItem is null)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelDrag();
            return;
        }
        var p = e.GetPosition(this);
        if (!_dragging)
        {
            if (Math.Abs(p.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(p.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            if (_pressRoot is not null)
            {
                SetIsPressed(_pressRoot, false);
            }
            _dragging = true;
            CaptureMouse();
        }
        UpdateDropIndicator(e.GetPosition(Surface));
        e.Handled = true;
    }

    private void OnPreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressItem is not { } item)
        {
            return;
        }
        var wasDragging = _dragging;
        var index = _dropIndex;
        var (released, _) = HitItem(e.OriginalSource as DependencyObject);
        CancelDrag();
        e.Handled = true;
        if (wasDragging)
        {
            if (index >= 0)
            {
                Vm?.Move(item, index);
            }
            return;
        }
        if (ReferenceEquals(released, item))
        {
            Vm?.Open(item);
        }
    }

    private void OnMouseDownCore(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || Vm is not { } vm)
        {
            return;
        }
        var (item, _) = HitItem(e.OriginalSource as DependencyObject);
        if (item is not null && !FavoriteRename.IsEditingIn(item, this))
        {
            vm.OpenInNewTab(item, activate: false);
            e.Handled = true;
        }
    }

    /// <summary>
    /// ホイールで横に送る (下へ回すと右の項目が見える)。入りきっているときは何もしない。タブバーと同じ流儀で、高分解能のホイールは
    /// 120 たまるごとに 1 段 (<see cref="WheelStep"/>) 動かし、向きが変わったらたまった分を捨てる。
    /// </summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0 || Scroller.ScrollableWidth <= 0)
        {
            return;
        }
        e.Handled = true;
        if (Math.Sign(e.Delta) != Math.Sign(_wheelAccum))
        {
            _wheelAccum = 0;
        }
        _wheelAccum += e.Delta;
        var steps = _wheelAccum / Mouse.MouseWheelDeltaForOneLine;
        if (steps == 0)
        {
            return;
        }
        _wheelAccum -= steps * Mouse.MouseWheelDeltaForOneLine;
        // ScrollToHorizontalOffset は次のレイアウトまで HorizontalOffset に反映されないので、続けて来たホイールは反映待ちの目標から数える
        var from = _pendingScroll ?? Scroller.HorizontalOffset;
        var target = Math.Clamp(from - steps * WheelStep, 0, Scroller.ScrollableWidth);
        _pendingScroll = target;
        Scroller.ScrollToHorizontalOffset(target);
    }

    private void OnRightUp(object sender, MouseButtonEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }
        var (item, root) = HitItem(e.OriginalSource as DependencyObject);
        if (item is null || root is null || FavoriteRename.IsEditingIn(item, this))
        {
            return;
        }
        e.Handled = true;
        OpenItemMenu(vm, item, root);
    }

    /// <summary>右クリックのメニュー (名前の変更の持ち主はこの画面。確認用に返す)。</summary>
    internal ContextMenu OpenItemMenu(FavoritesViewModel vm, FavoriteItemViewModel item, UIElement anchor)
    {
        var menu = MenuBuilder.AtMouse(anchor, MenuFor(vm, item, this));
        menu.IsOpen = true;
        return menu;
    }

    /// <summary>お気に入りの項目のメニュー (バーとリストで共通)。<paramref name="owner"/> = 「名前の変更」で入力欄を出す画面。</summary>
    internal static IReadOnlyList<CustomMenuItem> MenuFor(FavoritesViewModel vm, FavoriteItemViewModel item, object owner) => new[]
    {
        new CustomMenuItem("新しいタブで開く", () => vm.OpenInNewTab(item, activate: true)),
        CustomMenuItem.Separator,
        new CustomMenuItem("名前の変更", () => vm.BeginRename(item, owner)),
        new CustomMenuItem("削除", () => vm.Remove(item)),
    };

    private void CancelDrag()
    {
        var wasDragging = _dragging;
        _dragging = false;
        _dropIndex = -1;
        DropIndicator.Visibility = Visibility.Collapsed;
        ClearPress();
        if (wasDragging && IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
    }

    private void ClearPress()
    {
        if (_pressRoot is not null)
        {
            SetIsPressed(_pressRoot, false);
        }
        _pressRoot = null;
        _pressItem = null;
    }

    /// <summary>マウスの位置 (Surface 基準) から挿入位置を決め、線を出す。</summary>
    internal void UpdateDropIndicator(Point p)
    {
        var rects = ItemRects();
        if (rects.Count == 0)
        {
            return;
        }
        var hit = TabDropMath.Hit(rects, p);
        _dropIndex = hit.Index;
        var (x, top, height) = TabDropMath.IndicatorAt(rects, hit.Anchor, hit.After);
        Canvas.SetLeft(DropIndicator, Math.Max(0, x));
        Canvas.SetTop(DropIndicator, top);
        DropIndicator.Height = height;
        DropIndicator.Visibility = Visibility.Visible;
    }

    /// <summary>各項目の枠 (Surface 基準、Items と同じ並び)。</summary>
    internal IReadOnlyList<Rect> ItemRects()
    {
        var list = new List<Rect>(ItemsHost.Items.Count);
        for (var i = 0; i < ItemsHost.Items.Count; i++)
        {
            if (RootOf(ItemsHost.ItemContainerGenerator.ContainerFromIndex(i)) is not { } root)
            {
                return Array.Empty<Rect>();
            }
            list.Add(root.TransformToAncestor(Surface).TransformBounds(new Rect(root.RenderSize)));
        }
        return list;
    }

    /// <summary>項目の見た目の枠 (確認用)。</summary>
    internal FrameworkElement? RootFor(FavoriteItemViewModel item) =>
        RootOf(ItemsHost.ItemContainerGenerator.ContainerFromItem(item));

    private static FrameworkElement? RootOf(DependencyObject? container)
    {
        if (container is null || VisualTreeHelper.GetChildrenCount(container) == 0)
        {
            return null;
        }
        return VisualTreeHelper.GetChild(container, 0) as FrameworkElement;
    }

    private (FavoriteItemViewModel? Item, FrameworkElement? Root) HitItem(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, ItemsHost); d = VisualTreeUtil.ParentOf(d))
        {
            if (d is ContentPresenter { DataContext: FavoriteItemViewModel item } cp && ReferenceEquals(VisualTreeHelper.GetParent(cp), ItemsPanelOf()))
            {
                return (item, RootOf(cp));
            }
        }
        return (null, null);
    }

    private Panel? ItemsPanelOf() =>
        ItemsHost.Items.Count > 0 && ItemsHost.ItemContainerGenerator.ContainerFromIndex(0) is DependencyObject c
            ? VisualTreeHelper.GetParent(c) as Panel
            : null;

    // ---- 名前の変更 (左ペインのリストと共通の FavoriteRename。持ち主 = この画面) ----

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => FavoriteRename.OnBoxVisibleChanged(sender);

    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e) => FavoriteRename.OnBoxKeyDown(Vm, sender, e);

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e) => FavoriteRename.OnBoxLostFocus(Vm, this, sender);
}
