using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// 検索の窓の中身 (設計書 2026-11-23 の 5.4)。DataContext は <see cref="PaletteViewModel"/>。操作はすべて ViewModel を呼ぶだけ。
/// 行はフォーカスを取らない (キーボードは欄に残し、↑↓・PageUp/PageDown・Enter・Shift+Enter・Esc・Tab をここで受ける。<see cref="TabOverflowList"/> と同じ作り)。
/// </summary>
public partial class PaletteView : UserControl
{
    public const double PreferredWidth = 640;
    public const double MinimumWidth = 320;

    private PaletteViewModel? _vm;

    public PaletteView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null)
            {
                _vm.PropertyChanged -= OnVmPropertyChanged;
            }
            _vm = e.NewValue as PaletteViewModel;
            if (_vm is not null)
            {
                _vm.PropertyChanged += OnVmPropertyChanged;
            }
        };
    }

    /// <summary>窓の幅: 640。主窓の中身の幅 - 32 がそれより狭ければその幅 (下限 320)。</summary>
    public static double WidthFor(double contentWidth) => Math.Max(MinimumWidth, Math.Min(PreferredWidth, contentWidth - 32));

    /// <summary>欄へフォーカスを入れる代わりに呼ぶ (確認用。確認用ハーネスは本物のフォーカスを動かさない)。null なら本物の <see cref="UIElement.Focus"/>。</summary>
    internal Action<TextBox>? FocusInputOverride { get; set; }

    /// <summary>欄 (確認用)。</summary>
    internal TextBox Input => InputBox;

    /// <summary>行を並べる ItemsControl (確認用)。</summary>
    internal ItemsControl RowsControl => RowsHost;

    /// <summary>開いたとき: 欄へフォーカスを入れる。</summary>
    public void FocusInput()
    {
        if (FocusInputOverride is { } focus)
        {
            focus(InputBox);
        }
        else
        {
            InputBox.Focus();
        }
    }

    /// <summary>欄のキャレットを文字の後ろへ (Ctrl+Shift+P で開いたとき、<c>&gt;</c> の後ろ)。</summary>
    internal void CaretToEnd() => InputBox.CaretIndex = InputBox.Text.Length;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 欄の編集のメニューの中のキーは、メニューに任せる (TabOverflowList と同じ)
        if (OverlayHost.IsInContextMenu(e.OriginalSource))
        {
            return;
        }
        if (HandleKey(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 欄のキー 1 つ (確認用ハーネスも直接呼ぶ: 修飾キーを実キーボードの状態に頼らず渡すため)。処理したら true。
    /// 日本語入力が処理中のキー (<see cref="Key.ImeProcessed"/>。変換の確定の Enter を含む) は何もしないで通す。
    /// </summary>
    internal bool HandleKey(Key key, ModifierKeys modifiers)
    {
        if (_vm is null || key == Key.ImeProcessed)
        {
            return false;
        }
        // 受けるのは設計書 5.3 の表の組み合わせだけ (修飾なしのキーと Shift+Enter)。Ctrl・Alt の和音と、Shift+Enter 以外の Shift は通す
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0
            || (modifiers & ModifierKeys.Shift) != 0 && key != Key.Enter)
        {
            return false;
        }
        switch (key)
        {
            case Key.Down:
                _vm.MoveCursor(+1);
                return true;
            case Key.Up:
                _vm.MoveCursor(-1);
                return true;
            case Key.PageDown:
                _vm.MoveCursor(PaletteViewModel.PageRows);
                return true;
            case Key.PageUp:
                _vm.MoveCursor(-PaletteViewModel.PageRows);
                return true;
            case Key.Enter:
                _vm.ChooseCursor((modifiers & ModifierKeys.Shift) != 0);
                return true;
            case Key.Escape:
                _vm.Close();
                return true;
            case Key.Tab:
                // 何もしない (フォーカスは欄のまま)
                return true;
        }
        return false;
    }

    /// <summary>左ボタンを押した行 (離したときに同じ行なら選ぶ)。</summary>
    private PaletteRow? _pressRow;

    // 根で受ける: 行の外 (欄・下の行) での押下と離しも、押しかけの行を空にする
    private void OnRootLeftDown(object sender, MouseButtonEventArgs e) => PointerDown(e.OriginalSource);

    private void OnRootLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (PointerUp(e.OriginalSource, (Keyboard.Modifiers & ModifierKeys.Shift) != 0))
        {
            e.Handled = true;
        }
    }

    /// <summary>検索の窓の根で左ボタンを押した (<paramref name="source"/> は押した要素。確認用ハーネスも直接呼ぶ)。</summary>
    internal void PointerDown(object? source) => PressRow(RowOf(source));

    /// <summary>検索の窓の根で左ボタンを離した (行の外なら、押しかけの行を空にするだけ)。選んだら true。</summary>
    internal bool PointerUp(object? source, bool shift) => ReleaseRow(RowOf(source), shift);

    /// <summary>行の上で左ボタンを押した (行の外なら null。確認用ハーネスも直接呼ぶ)。</summary>
    internal void PressRow(PaletteRow? row) => _pressRow = row;

    /// <summary>
    /// 左ボタンを離した (確認用ハーネスも直接呼ぶ: Shift を実キーボードの状態に頼らず渡すため)。押した行と同じ行で離したときだけ選んで true
    /// (<paramref name="shift"/> なら Shift+Enter と同じ)。よそで押して行の上で離した・別の行で離した、では選ばない。
    /// </summary>
    internal bool ReleaseRow(PaletteRow? row, bool shift)
    {
        var pressed = _pressRow;
        _pressRow = null;
        if (row is null || !ReferenceEquals(row, pressed))
        {
            return false;
        }
        _vm?.Choose(row, shift);
        return true;
    }

    private PaletteRow? RowOf(object? source) =>
        source is DependencyObject d && RowsHost.ContainerFromElement(d) is FrameworkElement { DataContext: PaletteRow row } ? row : null;

    /// <summary>カーソルが動いたら、その行を見える位置へ (フォーカスは動かさない)。</summary>
    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaletteViewModel.IsOpen) && _vm is { IsOpen: false })
        {
            // 押したまま閉じた行 (と、そのタブ) を、次の押下まで持ち続けない
            _pressRow = null;
        }
        if (e.PropertyName == nameof(PaletteViewModel.Cursor) && _vm?.Cursor is { } cursor)
        {
            ScrollRowIntoView(cursor);
        }
    }

    /// <summary>
    /// 行を見える位置へ (フォーカスは動かさない)。行の並ぶ所は仮想化しているので、器がまだ無い行 (見える範囲の外) は、並べる板に器を作らせてから寄せる。
    /// 行を置き直す前 (欄の文字を直した直後) は、器も板の並びもまだ古いので何もしない (今までどおり)。確認用ハーネスも呼ぶ。
    /// </summary>
    internal void ScrollRowIntoView(PaletteRow row)
    {
        if (RowsHost.ItemContainerGenerator.ContainerFromItem(row) is not FrameworkElement container)
        {
            var index = RowsHost.Items.IndexOf(row);
            if (index < 0 || RowsHost.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated
                || RowsPanel() is not { } panel)
            {
                return;
            }
            panel.BringIndexIntoViewPublic(index);
            if (RowsHost.ItemContainerGenerator.ContainerFromItem(row) is not FrameworkElement made)
            {
                return;
            }
            container = made;
        }
        container.BringIntoView();
    }

    /// <summary>行を並べる板 (型紙を当てたあとだけ在る)。</summary>
    private VirtualizingStackPanel? RowsPanel()
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(RowsHost);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is VirtualizingStackPanel panel)
            {
                return panel;
            }
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                pending.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
            }
        }
        return null;
    }
}
