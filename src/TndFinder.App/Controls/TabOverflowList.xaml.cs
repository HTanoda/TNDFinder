using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// 「他 N ▾」で開くタブの一覧の中身 (ui-refresh Task 13)。DataContext は <see cref="TabOverflowListViewModel"/>。
/// 操作はすべて ViewModel を呼ぶだけ。行はフォーカスを取らない (キーボードは絞り込みの入力に残し、↑↓・Enter・Esc をここで受ける)。
/// </summary>
public partial class TabOverflowList : UserControl
{
    private TabOverflowListViewModel? _vm;

    public TabOverflowList()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null)
            {
                _vm.PropertyChanged -= OnVmPropertyChanged;
            }
            _vm = e.NewValue as TabOverflowListViewModel;
            if (_vm is not null)
            {
                _vm.PropertyChanged += OnVmPropertyChanged;
            }
        };
    }

    /// <summary>
    /// 絞り込みの入力へフォーカスを入れる代わりに呼ぶ (確認用。確認用ハーネスは本物のフォーカスを動かさない)。null なら本物の <see cref="UIElement.Focus"/>。
    /// </summary>
    internal Action<TextBox>? FocusBoxOverride { get; set; }

    /// <summary>絞り込みの入力 (確認用)。</summary>
    internal TextBox FilterInput => FilterBox;

    /// <summary>行を並べる ItemsControl (確認用)。</summary>
    internal ItemsControl RowsControl => RowsHost;

    /// <summary>開いたとき: 絞り込みの入力へフォーカスを入れる。</summary>
    public void FocusFilter()
    {
        if (FocusBoxOverride is { } focus)
        {
            focus(FilterBox);
        }
        else
        {
            FilterBox.Focus();
        }
    }

    internal void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 絞り込み欄の編集のメニューの中のキー (↓↑・Enter・Esc) は、メニューに任せる (最終レビュー C の 2)
        if (_vm is null || OverlayHost.IsInContextMenu(e.OriginalSource))
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Down:
                _vm.MoveCursor(+1);
                e.Handled = true;
                break;
            case Key.Up:
                _vm.MoveCursor(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                _vm.ChooseCursor();
                e.Handled = true;
                break;
            case Key.Escape:
                _vm.Close();
                e.Handled = true;
                break;
        }
    }

    /// <summary>左ボタンを押した行 (離したときに同じ行なら選ぶ)。行の外で押したら null。</summary>
    private TabOverflowRow? _pressRow;

    private void OnRowsLeftDown(object sender, MouseButtonEventArgs e) => _pressRow = RowOf(e.OriginalSource);

    /// <summary>押した行と同じ行で離したときだけ選ぶ (よそで押して行の上で離した・別の行で離した、では選ばない)。</summary>
    private void OnRowsLeftUp(object sender, MouseButtonEventArgs e)
    {
        var pressed = _pressRow;
        _pressRow = null;
        if (RowOf(e.OriginalSource) is { } row && ReferenceEquals(row, pressed))
        {
            e.Handled = true;
            _vm?.Choose(row.Tab);
        }
    }

    private void OnRowsMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle && RowOf(e.OriginalSource) is { } row)
        {
            e.Handled = true;
            _vm?.CloseRow(row.Tab);
        }
    }

    private TabOverflowRow? RowOf(object source) =>
        source is DependencyObject d && RowsHost.ContainerFromElement(d) is FrameworkElement { DataContext: TabOverflowRow row } ? row : null;

    /// <summary>カーソルが動いたら、その行を見える位置へ (フォーカスは動かさない)。</summary>
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabOverflowListViewModel.Cursor) && _vm?.Cursor is { } cursor
            && RowsHost.ItemContainerGenerator.ContainerFromItem(cursor) is FrameworkElement container)
        {
            container.BringIntoView();
        }
    }
}
