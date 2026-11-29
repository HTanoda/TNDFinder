using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Views;

/// <summary>
/// 「使い方」の窓 (設計書 2026-11-22 の 5.3)。メインの窓が持ち主のモードレスの窓で、同時に 1 つだけ (<see cref="MainWindow.ShowHelp"/>)。
/// 項目を変えたら、右のスクロールを先頭へ戻す。Esc で閉じる。
/// </summary>
public partial class HelpWindow : Window
{
    private readonly HelpViewModel _vm;

    public HelpWindow(HelpViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        vm.PropertyChanged += OnViewModelChanged;
        Closed += (_, _) => vm.PropertyChanged -= OnViewModelChanged;
        // Loaded ではなく ContentRendered: 確認用ハーネスは窓を出さないので、ここは走らず、利用者の入力フォーカスを奪わない
        ContentRendered += OnFirstRendered;
    }

    private void OnFirstRendered(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstRendered;
        FocusSelectedTopic();
    }

    /// <summary>目次の、選んでいる項目の行へキーボード フォーカスを入れる (開いた直後に ↑↓ で項目が変わるように)。受け口があればそちらへ渡す (確認用ハーネス)。</summary>
    internal void FocusSelectedTopic()
    {
        if (TopicList.ItemContainerGenerator.ContainerFromItem(TopicList.SelectedItem) is not ListBoxItem item)
        {
            return;
        }
        if (!FocusSeam.Redirect("help-topic", item))
        {
            item.Focus();
        }
    }

    internal HelpViewModel ViewModel => _vm;

    /// <summary>中身の根 (テンプレートとスタイルを持つ。確認用ハーネスが、窓を出さないまま画像にする)。</summary>
    internal Grid ContentRoot => Root;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HelpViewModel.SelectedTopic))
        {
            ContentScroll.ScrollToTop();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
