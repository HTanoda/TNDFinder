using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>ツールバーのどの部分を並べるか。</summary>
public enum ToolBarRegion
{
    Start,
    End,
}

/// <summary>ツールバー。ボタンは <see cref="ToolbarViewModel.Execute"/>、▾ の項目はボタンの下にメニューを出す。</summary>
public partial class ToolBarView : UserControl
{
    public static readonly DependencyProperty RegionProperty = DependencyProperty.Register(
        nameof(Region), typeof(ToolBarRegion), typeof(ToolBarView),
        new PropertyMetadata(ToolBarRegion.Start, (d, _) => ((ToolBarView)d).BindItems()));

    public ToolBarView()
    {
        InitializeComponent();
        BindItems();
    }

    /// <summary>この view が並べるボタン: <see cref="ToolBarRegion.Start"/> = 設定以外、<see cref="ToolBarRegion.End"/> = 行の右端の設定。XAML で指定する。</summary>
    public ToolBarRegion Region
    {
        get => (ToolBarRegion)GetValue(RegionProperty);
        set => SetValue(RegionProperty, value);
    }

    private void BindItems() =>
        ItemsHost.SetBinding(ItemsControl.ItemsSourceProperty,
            new System.Windows.Data.Binding(Region == ToolBarRegion.End ? nameof(ToolbarViewModel.EndItems) : nameof(ToolbarViewModel.StartItems)));

    /// <summary>最後に開いたメニュー (確認用)。</summary>
    internal ContextMenu? LastMenu { get; private set; }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ToolbarItemViewModel item } button || DataContext is not ToolbarViewModel vm)
        {
            return;
        }
        if (item.IsMenu)
        {
            OpenMenu(vm, item, button);
            return;
        }
        vm.Execute(item);
    }

    internal ContextMenu? OpenMenu(ToolbarViewModel vm, ToolbarItemViewModel item, UIElement anchor)
    {
        var items = vm.BuildMenu(item);
        if (items.Count == 0)
        {
            return null;
        }
        var menu = MenuBuilder.Below(anchor, items);
        menu.Closed += (_, _) => vm.Refresh();
        LastMenu = menu;
        menu.IsOpen = true;
        return menu;
    }

    /// <summary>項目のボタン (確認用)。</summary>
    internal Button? ButtonFor(ToolbarItemViewModel item) =>
        ItemsHost.ItemContainerGenerator.ContainerFromItem(item) is ContentPresenter cp && VisualTreeUtilFind(cp) is Button b ? b : null;

    private static Button? VisualTreeUtilFind(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is Button b)
            {
                return b;
            }
            if (VisualTreeUtilFind(c) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
