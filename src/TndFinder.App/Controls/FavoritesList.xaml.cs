using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;

namespace TndFinder.App.Controls;

/// <summary>
/// 左ペインのお気に入りの縦リスト (Task 20d、DataContext = <see cref="FavoritesViewModel"/>。お気に入りバーと同じ項目・同じ操作)。
/// 押した瞬間に押下の色、離したときに開く (押したまま動かすと並べ替え)。中クリック = 背景の新しいタブ。
/// 右クリック = 新しいタブで開く (前面) / 名前の変更 / 削除 (<see cref="FavoritesBar.MenuFor"/> と同じ)。
/// 並べ替えはマウスのキャプチャで行い (OLE のドラッグは使わない)、挿入位置に横の線を出すだけで、離したときに 1 回だけ並べ替える。
/// 行の高さは標準 28 px、List.Density = "Compact" で 24 px (<see cref="ApplyDensity"/>)。
/// </summary>
public partial class FavoritesList : UserControl
{
    /// <summary>項目の押下中 (押した瞬間から離すまで)。テンプレートのトリガーが背景を変える。</summary>
    public static readonly DependencyProperty IsPressedProperty = DependencyProperty.RegisterAttached(
        "IsPressed", typeof(bool), typeof(FavoritesList), new FrameworkPropertyMetadata(false));

    /// <summary>行の高さ (標準 28、詰める 24)。</summary>
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(
        nameof(RowHeight), typeof(double), typeof(FavoritesList), new FrameworkPropertyMetadata(ListSettings.NormalRowHeight));

    private FavoriteItemViewModel? _pressItem;
    private FrameworkElement? _pressRoot;
    private Point _pressPoint;
    private bool _dragging;
    private int _dropIndex = -1;

    public FavoritesList()
    {
        InitializeComponent();
        AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnMouseDownCore), handledEventsToo: true);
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

    public double RowHeight
    {
        get => (double)GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    /// <summary>密度 (List.Density) を行の高さへ。"Compact" (大小無視) なら 24、それ以外は 28 (<see cref="ListSettings.RowHeightFor"/>。一覧と同じ値)。</summary>
    public void ApplyDensity(string? density) => RowHeight = ListSettings.RowHeightFor(density);

    /// <summary>ドラッグ中の挿入位置 (Items の並び)。ドラッグしていなければ -1。確認用。</summary>
    internal int DropIndex => _dragging ? _dropIndex : -1;

    private FavoritesViewModel? Vm => DataContext as FavoritesViewModel;

    // ---- 押下・クリック・並べ替え ----

    private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (source is null || VisualTreeUtil.IsInside<TextBox>(source) || VisualTreeUtil.IsInside<System.Windows.Controls.Primitives.ScrollBar>(source))
        {
            return;
        }
        var (item, root) = HitItem(source);
        if (item is null || root is null || FavoriteRename.IsEditingIn(item, this))
        {
            return;
        }
        // 名前を変えている最中の項目 (この画面かお気に入りバー) があれば確定する (項目はフォーカスを取らないので、入力欄の LostKeyboardFocus は来ない)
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
        UpdateDropIndicator(e.GetPosition(ListSurface));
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

    /// <summary>右クリックのメニュー (お気に入りバーと同じ項目。名前の変更の持ち主はこの画面。確認用に返す)。</summary>
    internal ContextMenu OpenItemMenu(FavoritesViewModel vm, FavoriteItemViewModel item, UIElement anchor)
    {
        var menu = MenuBuilder.AtMouse(anchor, FavoritesBar.MenuFor(vm, item, this));
        menu.IsOpen = true;
        return menu;
    }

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

    /// <summary>マウスの位置 (ListSurface 基準) から挿入位置を決め、横の線を出す。</summary>
    internal void UpdateDropIndicator(Point p)
    {
        var rects = ItemRects();
        if (rects.Count == 0)
        {
            return;
        }
        _dropIndex = InsertIndex(rects, p.Y);
        var y = _dropIndex < rects.Count ? rects[_dropIndex].Top : rects[^1].Bottom;
        var first = rects[0];
        Canvas.SetLeft(DropIndicator, first.Left);
        Canvas.SetTop(DropIndicator, Math.Max(0, y - 1));
        DropIndicator.Width = first.Width;
        DropIndicator.Visibility = Visibility.Visible;
    }

    /// <summary>縦の並びの挿入位置: 行の中ほどより上なら その行の前、どの行の中ほどより下なら末尾 (Items の並びの位置)。</summary>
    internal static int InsertIndex(IReadOnlyList<Rect> rects, double y)
    {
        for (var i = 0; i < rects.Count; i++)
        {
            if (y < rects[i].Top + rects[i].Height / 2)
            {
                return i;
            }
        }
        return rects.Count;
    }

    /// <summary>各項目の枠 (ListSurface 基準、Items と同じ並び)。</summary>
    internal IReadOnlyList<Rect> ItemRects()
    {
        var list = new List<Rect>(ItemsHost.Items.Count);
        for (var i = 0; i < ItemsHost.Items.Count; i++)
        {
            if (RootOf(ItemsHost.ItemContainerGenerator.ContainerFromIndex(i)) is not { } root)
            {
                return Array.Empty<Rect>();
            }
            list.Add(root.TransformToAncestor(ListSurface).TransformBounds(new Rect(root.RenderSize)));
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

    // ---- 名前の変更 (お気に入りバーと共通の FavoriteRename。持ち主 = この画面) ----

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => FavoriteRename.OnBoxVisibleChanged(sender);

    private void OnRenameBoxKeyDown(object sender, KeyEventArgs e) => FavoriteRename.OnBoxKeyDown(Vm, sender, e);

    private void OnRenameBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e) => FavoriteRename.OnBoxLostFocus(Vm, this, sender);
}
