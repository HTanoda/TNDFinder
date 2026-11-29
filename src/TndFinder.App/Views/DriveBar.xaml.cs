using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>ドライブバー。左クリック = アクティブなタブを移す、中クリック = 背景の新しいタブ。</summary>
public partial class DriveBar : UserControl
{
    public DriveBar()
    {
        InitializeComponent();
        // 中クリックは Button が処理済みにしても受ける
        AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnMouseDownCore), handledEventsToo: true);
    }

    private void OnDriveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DriveButtonViewModel item } && DataContext is DriveBarViewModel vm)
        {
            vm.Open(item);
        }
    }

    private void OnMouseDownCore(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || DataContext is not DriveBarViewModel vm)
        {
            return;
        }
        if ((e.OriginalSource as FrameworkElement)?.DataContext is DriveButtonViewModel item)
        {
            vm.OpenInNewTab(item);
            e.Handled = true;
        }
    }
}
