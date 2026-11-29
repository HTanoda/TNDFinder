using System.Windows;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>「復元ポイントから戻す」の小さなモーダル画面 (設定ボタンの ▾ から開く)。戻し終えたら閉じる。</summary>
public partial class RestorePointsWindow : Window
{
    private readonly RestorePointsViewModel _vm;

    public RestorePointsWindow(RestorePointsViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.Finished += OnFinished;
        Loaded += OnLoaded;
        Closed += (_, _) => vm.Finished -= OnFinished;
    }

    /// <summary>戻し終えて閉じたか (確認用)。</summary>
    internal bool Restored { get; private set; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await _vm.LoadAsync();
        PointsList.Focus();
    }

    private void OnFinished(object? sender, bool restored)
    {
        Restored = restored;
        if (IsLoaded)
        {
            Close();
        }
    }

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.RestoreCommand.CanExecute(null))
        {
            _vm.RestoreCommand.Execute(null);
        }
    }
}
