using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;

namespace TndFinder.App.Views;

/// <summary>
/// 設定画面 (Task 24)。メインウインドウが持ち主のモードレスの画面で、同時に 1 つだけ (<see cref="MainWindow.ShowSettings"/>)。
/// 画面に戻るたびに項目を動いている設定から読み直す (Ctrl+B や取り込みで変わった値を見せる)。閉じたら待っている保存をすぐ書く。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly SettingsSaver _saver;

    public SettingsWindow(SettingsViewModel vm, SettingsSaver saver)
    {
        _vm = vm;
        _saver = saver;
        InitializeComponent();
        DataContext = vm;
        Activated += (_, _) => vm.RefreshAll();
        Closed += (_, _) =>
        {
            _saver.Flush();
            vm.Detach();
        };
    }

    internal SettingsViewModel ViewModel => _vm;

    /// <summary>中身の根 (テンプレートとスタイルを持つ。確認用ハーネスが窓から外さずに、窓を出さないまま画像にする)。</summary>
    internal Grid ContentRoot => Root;

    /// <summary>
    /// 確認用ハーネスだけが設定する、見本の列の矢印キーで動かすフォーカスの差し込み口 (null なら本物の <see cref="UIElement.Focus"/>。
    /// ハーネスの共通の受け口 <see cref="FocusSeam"/> があればそちら)。製品のコードは設定しない。
    /// </summary>
    internal static Action<ListBoxItem>? SwatchFocusOverride { get; set; }

    /// <summary>
    /// 背景の色の見本の列の ←→ (U-C の修正 X4): ラジオボタンの組と同じく、並びの前 / 次へ選択とフォーカスを動かし、端で反対の端へ回る
    /// (<see cref="RadioRow.Step"/>)。見本は折り返して 2 行になるが、WPF の方向の移動 (2 次元) と違い ←→ だけで全部に届く。↑↓ は ListBox の決まりのまま。
    /// </summary>
    internal void OnSwatchPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Left or Key.Right) || sender is not ListBox list)
        {
            return;
        }
        var next = RadioRow.Step(list.SelectedIndex, list.Items.Count, e.Key == Key.Right);
        if (next < 0)
        {
            return;
        }
        list.SelectedIndex = next;
        if (list.ItemContainerGenerator.ContainerFromIndex(next) is ListBoxItem item)
        {
            if (SwatchFocusOverride is { } focus)
            {
                focus(item);
            }
            else if (!FocusSeam.Redirect("settings-swatch", item))
            {
                item.Focus();
            }
        }
        e.Handled = true;
    }

    /// <summary>
    /// 選択中の見本を Ctrl+クリック / Ctrl+Space で外しても、外さない (U-C の修正 X5。ラジオボタンの組と同じく、いつも 1 つ選ばれている)。
    /// ListBox は見本の選択を外し、束縛は VM の選択 (null は受けない) を列へ書き戻すが、見本の入れ物の選択は外れたままになり、輪と印が消える。
    /// そこで、選択が外れただけの変更のあとに、VM の選択の見本の入れ物を選び直す (束縛の書き込みが終わってから)。
    /// </summary>
    internal void OnSwatchSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 || e.RemovedItems.Count == 0 || sender is not ListBox list)
        {
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (list.DataContext is BackgroundSwatchesItem item
                && list.ItemContainerGenerator.ContainerFromItem(item.Selected) is ListBoxItem container && !container.IsSelected)
            {
                container.IsSelected = true;
            }
        });
    }
}
