using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// アドレス行の右端の絞り込み欄 (ui-refresh Task 6、設計書 5.7)。DataContext はペインのアクティブなタブの <see cref="FileListViewModel"/>
/// (<see cref="Views.PaneView"/> が <c>ActiveTab.List</c> に束縛する。左隣のパンくず欄は <c>ActiveTab.Breadcrumb</c>)。
/// 文字のバインド先 (<see cref="FileListViewModel.FilterText"/>) と Ctrl+E の経路 (<c>list.filter</c> → <c>FocusFilter()</c> →
/// <see cref="FileListViewModel.FocusFilterRequested"/>) は <c>FileListView</c> にあったときのまま。タブが替わると前の一覧の通知は外し、
/// 新しい一覧の通知を受ける (欄の文字はバインドで新しいタブのものに替わる)。
/// <para>
/// 欄の中のキー: Esc = 文字があれば消す (欄に残る)、無ければ一覧へ戻る。Enter / ↓ = 一覧へ戻る (FileListView にあったときと同じ)。
/// 消去の × は文字を消して、欄にフォーカスを戻す (× はフォーカスを取らない)。
/// 幅: ふだん 230、<see cref="IsNarrow"/> のとき 150 でプレースホルダーは「絞り込み」だけ。
/// </para>
/// </summary>
public partial class FilterField : UserControl
{
    /// <summary>ふだんの幅 (設計書 5.7)。</summary>
    internal const double NormalWidth = 230;

    /// <summary>ペインが狭いときの幅。</summary>
    internal const double NarrowWidth = 150;

    internal const string NormalPlaceholder = "絞り込み  例: 見積 *.xlsx";

    internal const string NarrowPlaceholder = "絞り込み";

    public static readonly DependencyProperty IsNarrowProperty = DependencyProperty.Register(
        nameof(IsNarrow), typeof(bool), typeof(FilterField), new PropertyMetadata(false, (d, _) => ((FilterField)d).ApplyWidth()));

    private FileListViewModel? _vm;

    public FilterField()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        UpdateVisibility();
    }

    /// <summary>絞り込みの欄から出る (Esc・Enter・↓)。ペインが一覧にフォーカスを渡す。</summary>
    public event EventHandler? FocusListRequested;

    /// <summary>アドレス行が狭い (幅 150、プレースホルダーは「絞り込み」だけ)。</summary>
    public bool IsNarrow
    {
        get => (bool)GetValue(IsNarrowProperty);
        set => SetValue(IsNarrowProperty, value);
    }

    internal TextBox Box => FilterBox;

    internal Border FrameBorder => Frame;

    internal TextBlock PlaceholderText => Placeholder;

    internal TextBlock HintText => ShortcutHint;

    internal Button ClearButtonControl => ClearButton;

    /// <summary>設定画面の変更 (Features.FilterBar) を反映する (<see cref="Services.SettingsApplier"/>)。</summary>
    internal void ApplyDisplaySettings() => UpdateVisibility();

    private void ApplyWidth()
    {
        Frame.Width = IsNarrow ? NarrowWidth : NormalWidth;
        Placeholder.Text = IsNarrow ? NarrowPlaceholder : NormalPlaceholder;
    }

    /// <summary>絞り込み欄が出ているか: 一覧があり、設定 (Features.FilterBar) が入っている。切ると欄だけが消え、パンくず欄が幅いっぱいになる。</summary>
    private void UpdateVisibility()
    {
        var on = _vm is not null && _vm.Main.Settings.Features.FilterBar;
        Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
        {
            _vm.FocusFilterRequested -= OnFocusFilterRequested;
        }
        _vm = e.NewValue as FileListViewModel;
        if (_vm is not null)
        {
            _vm.FocusFilterRequested += OnFocusFilterRequested;
        }
        UpdateVisibility();
    }

    /// <summary>
    /// 欄にフォーカスを入れる処理の差し替え口 (確認用ハーネス専用。製品では null)。画面外の窓の欄に本物のキーボード フォーカスを入れると、
    /// その窓が前面になって利用者の入力先を奪うので、ハーネスは論理フォーカスだけを入れる処理に差し替える。
    /// </summary>
    internal Action<TextBox>? FocusBoxOverride { get; set; }

    /// <summary>
    /// Ctrl+E (<see cref="FileListViewModel.FocusFilterRequested"/>) を受けるか (R09)。ペインの行の欄は false: Ctrl+E は窓の上の行の欄だけが受ける。
    /// </summary>
    public bool AcceptsFocusRequest { get; set; } = true;

    /// <summary>
    /// 欄の枠の中を押した (漏斗・「Ctrl+E」・文字の欄の外): 欄にキャレットを入れる。文字の欄そのものと × のボタンは自分で処理済みなのでここへは来ない。
    /// </summary>
    private void OnFrameMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        FocusFilterBox();
    }

    private void FocusFilterBox()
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

    private void OnFocusFilterRequested(object? sender, EventArgs e)
    {
        if (!AcceptsFocusRequest)
        {
            return;
        }
        FocusFilterBox();
        FilterBox.SelectAll();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (!string.IsNullOrEmpty(vm.FilterText))
                {
                    vm.FilterText = "";
                }
                else
                {
                    FocusListRequested?.Invoke(this, EventArgs.Empty);
                }
                break;
            case Key.Enter:
            case Key.Down:
                e.Handled = true;
                FocusListRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    /// <summary>消去の ×: 文字を消し、欄にフォーカスを戻す (× のボタンはフォーカスを取らない)。</summary>
    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_vm is { } vm)
        {
            vm.FilterText = "";
        }
        FocusFilterBox();
    }
}
