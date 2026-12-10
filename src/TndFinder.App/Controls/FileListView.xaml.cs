using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Input;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Undo;
using TndFinder.Shell;

namespace TndFinder.App.Controls;

/// <summary>
/// ファイルの一覧 (DataContext = <see cref="FileListViewModel"/>)。詳細表示は <see cref="ListView"/> + <see cref="GridView"/> で、
/// 行は仮想化 (Recycling、ピクセル単位のスクロール)。アイコン・タイル表示は <see cref="WrapPanel"/> で仮想化しない
/// (WPF に仮想化する折り返しパネルは無い。phase 1 の既定で、利用者が使うのは詳細表示)。
/// <para>
/// 入力: Enter / ダブルクリック = 開く、中クリック = フォルダーを新しいタブ、F2 = 名前の変更 (行の中の TextBox。拡張子の前まで選択)、
/// Backspace = nav.up、F5 = nav.refresh、Delete = ごみ箱 (Shift+Delete = 完全に削除)、Ctrl+Shift+N = 新しいフォルダー、
/// Ctrl+Shift+C = パスのコピー、Ctrl+C / Ctrl+X / Ctrl+V = コピー / 切り取り / 貼り付け (シェルの verb)、Ctrl+E = 絞り込み、
/// Alt+Enter = プロパティ、文字の入力 = 名前の頭出し (TextSearch)。
/// キーの割り当ては Task 21 の KeyBindingService が持つまでの間、ここで <see cref="Services.CommandRegistry"/> を引く。
/// 右クリック = シェルのメニュー (選択あり / 背景)。ドラッグ = シェルのドラッグ (受け側はウインドウの HWND に登録した
/// <see cref="ShellDropTargetHost"/>。この中のどの要素も AllowDrop を立てない)。空いた所 (行の無い所・最後の列より右・名前の文字より右) からの
/// ドラッグ = 矩形選択 (<see cref="StartsMarqueeAt"/>、設計 5.10)。
/// </para>
/// </summary>
public partial class FileListView : UserControl
{
    private const string Module = "list";

    private static readonly DependencyPropertyDescriptor ColumnWidthDescriptor =
        DependencyPropertyDescriptor.FromProperty(GridViewColumn.WidthProperty, typeof(GridViewColumn));

    private readonly GridView _grid = new() { AllowsColumnReorder = true };
    private readonly DispatcherTimer _saveColumnsTimer;
    private FileListViewModel? _vm;
    private bool _buildingColumns;
    private double _lastOffset;
    private ScrollViewer? _scroller;

    // ドラッグ・選択の後回し
    private Point _pressPoint;
    private FileItemViewModel? _pressItem;
    private FileItemViewModel? _deferredSelect;
    private bool _dragging;
    private FileItemViewModel? _rightClickItem;

    // 選択済みの項目の名前をゆっくりもう 1 回クリックすると名前の編集 (エクスプローラーと同じ)。門は Core、ここは WPF の入力をつなぐだけ。
    private readonly RenameClickGate _renameGate = new();
    private readonly DispatcherTimer _renameClickTimer;
    private Point _renamePressPoint;

    // 名前の変更の欄のカーソルと選択 (打っている間の最後の値)。一覧の差し替えで欄が作り直されたとき、新しい欄へそのまま戻す
    private (FileItemViewModel Item, int Start, int Length)? _renameCaret;

    // 最後にキーボード フォーカスを持っていた行 (ペインがアクティブになったときに、その行へ戻す。複数選択で最後にクリックした行)
    private FileItemViewModel? _lastFocusedItem;

    // 矩形選択 (設計 5.10) の状態と処理は FileListView.Marquee.cs

    public FileListView()
    {
        InitializeComponent();
        _saveColumnsTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => SaveColumns(), Dispatcher);
        _saveColumnsTimer.Stop();
        // ダブルクリックの時間が過ぎても 2 回目が来なければ「ゆっくり 2 回目」(Win32 の GetDoubleClickTime。WPF の ClickCount も同じ値で数える)
        _renameClickTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(DoubleClickTimeMs()), DispatcherPriority.Input, OnRenameClickTimer, Dispatcher);
        _renameClickTimer.Stop();
        InitializeMarquee();
        InitializeRenameWarning();
        InitializeSingleClick();
        _grid.Columns.CollectionChanged += OnGridColumnsChanged;
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        List.AddHandler(UIElement.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnRenameLostFocus), handledEventsToo: true);
        List.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.SelectionChangedEvent, new RoutedEventHandler(OnRenameSelectionChanged), handledEventsToo: true);
        List.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnListGotKeyboardFocus), handledEventsToo: true);
        List.AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnListLostKeyboardFocus), handledEventsToo: true);
        // 一覧がマウスの取り込みを失った (別の窓が出た・Alt+Tab など): 押した見出しの控えを捨てる (放しは来ない)
        List.LostMouseCapture += (_, _) => ForgetPressedHeader();
        List.PreviewKeyDown += OnListPreviewNavigationKey;
        // キーはウィンドウのキー割当が先に処理済みにすることがある (F2・Ctrl+C など)。処理済みのキーでも取りやめる
        List.AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler((_, _) => CancelRenameClick()), handledEventsToo: true);
        List.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                CancelRenameClick();
            }
        };
        Loaded += (_, _) => ApplyMode();
        UpdateVisibility();
    }

    /// <summary>ドラッグ中のドラッグ元のフォルダー (自分の背景へ落とさないため)。ドラッグしていなければ null。</summary>
    internal static string? DragSourceFolder { get; private set; }

    /// <summary>行の高さ: 標準 28、List.Density = "Compact" のとき 24 (<see cref="ListSettings.RowHeightFor"/>。ツリー・お気に入りのリストと同じ値)。</summary>
    internal double RowHeight => ListSettings.RowHeightFor(_vm?.Main.Settings.List.Density);

    /// <summary>
    /// 名前の変更の欄にフォーカスを入れる処理の差し替え口 (確認用ハーネス専用。製品では null)。画面外の窓の欄に本物のキーボード フォーカスを入れると、
    /// その窓が前面になって利用者の入力先を奪うので、ハーネスは呼ばれた欄を控えるだけの処理に差し替える (<see cref="FilterField.FocusBoxOverride"/> と同じ形)。
    /// </summary>
    internal Action<TextBox>? FocusRenameBoxOverride { get; set; }

    /// <summary>
    /// 詳細・一覧表示のセルを行の左から下げる幅 (選択行の縦棒 x 8〜11 の分。<c>RowTemplate</c> の <c>Cells</c> の Margin と同じ値)。
    /// どの列が先頭でも、その列の中身は 10 + セルの余白 6 = 16 から始まる。列見出しの行も同じだけ右へ下げる (<see cref="AlignHeaderRow"/>)。
    /// </summary>
    internal const double CellInset = 10;

    /// <summary>
    /// アイコン・小さいアイコン・タイルの表示の見出しの行の高さ (0.2.4 K03 Task 7)。文字は下の 28 に置き、上の 8 はグループの間の空き
    /// (見出しが下のグループの始まりに見えるように、上を広く取る)。
    /// </summary>
    internal const double WrapGroupHeaderHeight = 36;

    /// <summary>
    /// 見出しの開閉の印の器の幅 (0.2.5 設計 4.3。<c>GroupHeaderTemplate</c> の <c>HeaderChevronBox</c>、印はその中央)。詳細・一覧の表示では
    /// 行の左端から題までの 16 をこの器が埋める (題の位置は 0.2.4 と同じ 16)。アイコン・小さいアイコン・タイルの表示では左の余白 8 のあとに置き、題はそのあと (24)。
    /// </summary>
    public const double HeaderChevronBox = 16;

    internal ListView ListControl => List;

    /// <summary>
    /// 列の幅・並びの保存 (<see cref="SaveColumns"/>) を待っているか。確認用ハーネスが、一覧の差し替えで列の幅を置き換えたときに
    /// 保存の待ちが始まっていないこと (<c>_buildingColumns</c> の中で置き換えたこと) を主張するのに使う。
    /// </summary>
    internal bool ColumnSavePending => _saveColumnsTimer.IsEnabled;

    internal FileListViewModel? ViewModel => _vm;

    /// <summary>
    /// ドロップ先 (ウインドウの folderAtPoint から)。<paramref name="hit"/> がフォルダーの行ならそのフォルダー、それ以外の行・背景なら
    /// この一覧のフォルダー。切断中・不在、ドラッグ元と同じフォルダーの背景は null。
    /// </summary>
    internal string? DropFolderAt(DependencyObject hit)
    {
        if (_vm is not { } vm)
        {
            return null;
        }
        var row = ItemAt(hit) is { IsDirectory: true } r ? r.ParsingName : null;
        return Services.DropTargetRules.FolderFor(vm.FolderParsingName, vm.Status, vm.IsRootDown, DragSourceFolder, row);
    }

    // ---- ViewModel のつなぎ替え ----

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is { } old)
        {
            // 待っている列幅の保存を、前の一覧に対して今すぐ行う (400 ms 以内のタブ切り替えで幅を失わない)
            if (_saveColumnsTimer.IsEnabled)
            {
                SaveColumns();
            }
            old.PropertyChanged -= OnVmPropertyChanged;
            old.ScrollIntoViewRequested -= OnScrollIntoViewRequested;
            old.ItemsApplied -= OnItemsApplied;
            old.IconsStarted -= OnIconsStarted;
            old.SavedOffset = _lastOffset;
        }
        // 前の一覧に対する途中の操作は取りやめる (タブの切り替え、SplitGrid が表示をつなぎ替えた親タブの切り替え、表示を外したとき)
        CancelInProgress(hidden: false, e.OldValue as FileListViewModel);
        _renameCaret = null;
        _lastFocusedItem = null;
        _focusedRowItem = null;
        _vm = e.NewValue as FileListViewModel;
        if (_vm is { } vm)
        {
            vm.PropertyChanged += OnVmPropertyChanged;
            vm.ScrollIntoViewRequested += OnScrollIntoViewRequested;
            vm.ItemsApplied += OnItemsApplied;
            vm.IconsStarted += OnIconsStarted;
            SyncColumns(vm);
            ApplyMode();
            // 前に表示していたときの選択とスクロール位置に戻す (タブを行き来しても位置を失わない)
            var selection = vm.SelectedItems;
            var offset = vm.SavedOffset;
            Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_vm, vm))
                {
                    return;
                }
                using var scope = UiScope.Enter(UiScopes.ListRestore);
                Reselect(selection);
                Scroller?.ScrollToVerticalOffset(offset);
                PrioritizeVisibleIcons();
            }, DispatcherPriority.Loaded);
        }
        else
        {
            DetachWidthListeners();
        }
        UpdateVisibility();
    }

    /// <summary>
    /// 今の一覧に対して途中だった操作を取りやめる: 矩形選択 (始めたときの選択へ戻す)、名前の変更を待つクリック、矩形選択の「待ち」、押下した行、
    /// 複数選択の後回しの選び直し、右クリックの対象。中身ごとの状態 (選択・スクロールの位置・最後にフォーカスのあった行・名前の変更の欄そのもの・
    /// 列の保存・購読) には触れない。
    /// <paramref name="hidden"/> = false: 中身のつなぎ替え (<see cref="OnDataContextChanged"/>)。ListView はこのあと新しい一覧を表示するので、
    /// 矩形選択の始めの選択は <paramref name="previous"/> (前の一覧の ViewModel) にだけ戻す (戻ってきたときに Reselect がそれを選び直す)。
    /// <paramref name="hidden"/> = true: 表示が見えなくなった (<see cref="OnIsVisibleChanged"/>)。同じ一覧を表示したままなので、ListView の選択ごと
    /// 始めの選択へ戻す (<see cref="EndMarquee"/> の取りやめ。ViewModel へも渡る)。
    /// </summary>
    private void CancelInProgress(bool hidden, FileListViewModel? previous = null)
    {
        // 待っている頼み (右クリックのメニューの前の確認、行へのフォーカス) を古くする。A → B → A と戻っても、戻る前の頼みは捨てる (Task 5 F9)
        _showGeneration++;
        if (hidden)
        {
            EndMarquee(commit: false);
        }
        else if (AbortMarquee() is { } marqueeInitial && previous is not null)
        {
            previous.SetSelection(marqueeInitial);
        }
        CancelRenameClick();
        HideRenameWarning();
        _marqueeArmed = false;
        _pressItem = null;
        _pressHeader = null;
        _pressHeaderToggled = false;
        _deferredSelect = null;
        _openOnRelease = null;
        _hoverAnchor = null;
        SetHover(null);
        _rightClickItem = null;
    }

    /// <summary>
    /// 表示の世代 (Task 5 F9): 隠れた・中身をつなぎ替えた (<see cref="CancelInProgress"/>) たびに進む。UI スレッドだけが読み書きする。
    /// 待ちのあと (await・Dispatcher の後回し) に、待つ前と同じ表示か (同じ世代で、今も見えているか) を確かめるのに使う。
    /// </summary>
    private int _showGeneration;

    /// <summary>
    /// 表示が見えなくなった・見えた (feedback-2 H02、設計書 3.3)。SplitGrid は残している親タブへの切り替えで表示を隠す・見せるだけで、
    /// <see cref="OnDataContextChanged"/> は来ない。見えなくなったら途中の操作を取りやめ (<see cref="CancelInProgress"/>)、名前の変更の途中なら確定する
    /// (<see cref="CommitRenameInProgress"/>)。
    /// ほかにも来る: 一覧の ViewModel が空になった (<see cref="UpdateVisibility"/> が Hidden にする。つなぎ替えの後始末は済んでいて、ViewModel が無いので確定もしない)、
    /// 表示を外した (Content = null のあと子から外す。同上)、窓を閉じた (名前の変更の途中なら、欄がフォーカスを失ったときと同じく確定する。前の版でも欄のフォーカス喪失で確定していたはずだが、未確認)。
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            CancelInProgress(hidden: true);
            CommitRenameInProgress();
        }
    }

    /// <summary>名前の変更の欄が出ているか (どれかの項目が編集中)。ペインの入れ替えを断る判定が読む。</summary>
    internal bool IsRenameActive => _vm?.Items.Any(i => i.IsEditing) == true;

    /// <summary>
    /// 名前の変更の途中で表示が見えなくなった: 欄がフォーカスを失ったとき (<see cref="OnRenameLostFocus"/>) と同じく確定する
    /// (<see cref="FileListViewModel.CommitRenameAsync"/>。名前が同じなら何もしない)。本物のフォーカスでは、隠れた欄が少し遅れてフォーカスを失い
    /// <see cref="OnRenameLostFocus"/> も同じ項目を確定しようとするが、CommitRenameAsync は最初の await より前に IsEditing を下ろすので 2 回目は何もしない。
    /// 確定を WPF のフォーカスの見直しに任せない (隠れた欄を編集のまま残さない)。中身のつなぎ替え (タブの切り替え) の経路は変えていない。
    /// </summary>
    private void CommitRenameInProgress()
    {
        if (_vm is { } vm && vm.Items.FirstOrDefault(i => i.IsEditing) is { } item)
        {
            _ = vm.CommitRenameAsync(item);
        }
    }

    /// <summary>
    /// アイコンの読み込みが始まった (一覧の反映のたび。優先は捨ててある): 見えていれば、見えている行を先にする。
    /// 項目が入れ替わらない反映では <see cref="OnItemsApplied"/> が来ないので、残している親タブへ戻ったとき (Activate → 一覧の反映) の優先はここで付ける。
    /// </summary>
    private void OnIconsStarted(object? sender, EventArgs e)
    {
        if (!IsVisible || !ReferenceEquals(sender, _vm))
        {
            return;
        }
        Dispatcher.InvokeAsync(PrioritizeVisibleIcons, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 設定画面の変更 (List.Density・Features.FilterBar・テーマ) をこの一覧に反映する (<see cref="Services.SettingsApplier"/>)。
    /// 行のスタイルを作り直し (高さと自前の行のテンプレート。<see cref="RowStyle"/>)、一覧の表示を合わせる。ファイルには触れない。
    /// </summary>
    internal void ApplyDisplaySettings()
    {
        // 行の高さが変わりうる (矩形選択の番号の範囲の前提が変わる)
        EndMarquee(commit: false);
        ApplyMode();
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        var shown = _vm is not null;
        Visibility = shown ? Visibility.Visible : Visibility.Hidden;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FileListViewModel.Columns):
                if (!ColumnsMatch())
                {
                    BuildColumns();
                }
                break;
            case nameof(FileListViewModel.SortColumn):
            case nameof(FileListViewModel.SortDescending):
                UpdateHeaders();
                break;
            case nameof(FileListViewModel.Mode):
                EndMarquee(commit: false);
                ApplyMode();
                break;
        }
    }

    // ---- 表示形式・列 ----

    private void ApplyMode()
    {
        var mode = _vm?.Mode ?? ViewMode.Details;
        var details = mode is ViewMode.Details or ViewMode.List;
        // 器のスタイルは 1 つ。見出しの行の見た目はその中のトリガーで切り替える (0.2.4 K03、GroupHeaderTrigger)。
        // 毎回新しいスタイルを入れるので、器は作り直される (密度・表示形式の変更)
        List.ItemContainerStyle = RowStyle(details);
        if (mode is ViewMode.Details or ViewMode.List)
        {
            _grid.ColumnHeaderContainerStyle = mode == ViewMode.List ? HiddenHeaderStyle() : HeaderStyle();
            if (!ReferenceEquals(List.View, _grid))
            {
                List.ItemTemplate = null;
                List.ItemsPanel = (ItemsPanelTemplate)FindResource("StackItemsPanel");
                List.View = _grid;
            }
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Auto);
            HeaderLines.Visibility = mode == ViewMode.Details ? Visibility.Visible : Visibility.Collapsed;
            AlignHeaderRow();
            // GridView のスクロールのテンプレート (見出しの行を含む) は配置のときに作られるので、配置のあとにもう一度
            Dispatcher.InvokeAsync(AlignHeaderRow, DispatcherPriority.Loaded);
        }
        else
        {
            HeaderLines.Visibility = Visibility.Collapsed;
            List.View = null;
            List.ItemsPanel = (ItemsPanelTemplate)FindResource("WrapItemsPanel");
            List.ItemTemplate = (DataTemplate)FindResource(mode switch
            {
                ViewMode.SmallIcons => "SmallIconTemplate",
                ViewMode.Tiles => "TileTemplate",
                _ => "IconTileTemplate",
            });
            ScrollViewer.SetHorizontalScrollBarVisibility(List, ScrollBarVisibility.Disabled);
        }
    }

    /// <summary>
    /// 列見出しの行 (GridView のスクロールのテンプレートの中の <see cref="GridViewHeaderRowPresenter"/>) を <see cref="CellInset"/> だけ右へ下げ、
    /// 見出しの文字と幅のつまみをセルの列にそろえる。テンプレートがまだ無ければ何もしない (配置のあとに呼び直す)。
    /// </summary>
    private void AlignHeaderRow()
    {
        if (ReferenceEquals(List.View, _grid) && FindDescendant<GridViewHeaderRowPresenter>(List) is { } header)
        {
            header.Margin = new Thickness(CellInset, 0, 0, 0);
        }
    }

    /// <summary>
    /// 行のスタイル (ui-refresh Task 7、設計 5.8)。詳細・リスト表示は自前の <c>RowTemplate</c> (GridViewRowPresenter、左右 6 の余白の角丸 5 の帯、
    /// 選択の縦棒)、アイコン・小アイコン・タイルは <c>TileItemTemplate</c> (同じ色)。選択・ホバー・フォーカスの見た目は Fluent のものを使わない。
    /// 密度 (行の高さ) が変わったときとテーマが変わったときに作り直す (<see cref="ApplyDisplaySettings"/>)。色は DynamicResource なのでテーマに追従する。
    /// </summary>
    private Style RowStyle(bool details)
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(TemplateProperty, (ControlTemplate)FindResource(details ? "RowTemplate" : "TileItemTemplate")));
        style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(VerticalContentAlignmentProperty, VerticalAlignment.Center));
        style.Setters.Add(new Setter(MinHeightProperty, 0.0));
        style.Setters.Add(new Setter(AllowDropProperty, false));
        style.Setters.Add(new Setter(BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        // キーボードのフォーカスはテンプレートの輪 (AccentRing) で示す。WPF の点線の枠は重ねない
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        if (details)
        {
            style.Setters.Add(new Setter(HeightProperty, RowHeight));
        }
        style.Triggers.Add(GroupHeaderTrigger(details));
        return style;
    }

    /// <summary>
    /// 見出しの行 (<see cref="GroupHeaderRow"/>。0.2.4 K03、設計書 3.3) の器の見た目: <c>GroupHeaderTemplate</c>、フォーカスを受けない、
    /// マウスの当たりから外す (押す・右クリック・ドロップ・矩形選択の始まりは一覧の地へ抜けて「行の無い所」の道を通る)。
    /// 詳細・一覧の表示では項目の行と同じ高さ (<see cref="RowHeight"/>。「行 i の上端 = i × 行の高さ」を保つ)。アイコン・小さいアイコン・タイルの表示では
    /// 折り返しのパネルの幅いっぱい (同じ段に項目が並ばず、次の項目は次の段の左端から) で、高さ <see cref="WrapGroupHeaderHeight"/>。
    /// <para>
    /// 項目のスタイルの中のトリガー (器の DataContext が見出しのとき) にしている理由: 行の種類でスタイルを選ぶ方法 (ItemContainerStyleSelector) は、
    /// 仮想化の Recycling で使い回された器に選び直しが効かない (器に前の行のスタイルが残る。0.2.4 Task 7 の場面 list-groups の (j) で、
    /// 2000 行を途中の見出しまで送ると見出しの行が項目の見た目になった)。トリガーは器の DataContext が変わるたびに評価し直される。
    /// </para>
    /// </summary>
    private DataTrigger GroupHeaderTrigger(bool details)
    {
        var trigger = new DataTrigger { Binding = new Binding { Converter = IsGroupHeaderConverter.Instance }, Value = true };
        trigger.Setters.Add(new Setter(TemplateProperty, (ControlTemplate)FindResource("GroupHeaderTemplate")));
        trigger.Setters.Add(new Setter(FocusableProperty, false));
        trigger.Setters.Add(new Setter(IsTabStopProperty, false));
        trigger.Setters.Add(new Setter(IsHitTestVisibleProperty, false));
        if (details)
        {
            // 題の文字の左端 16 = 項目の行の最初の列の中身の位置 (CellInset 10 + セルの余白 6)。その左の 16 は開閉の印の器 (HeaderChevronBox) が埋める。
            // 高さは項目の行と同じ (スタイルの Height)
            trigger.Setters.Add(new Setter(PaddingProperty, new Thickness(16 - HeaderChevronBox, 0, 6, 0)));
        }
        else
        {
            // 中身は下の 28 に置く (上 8 はグループの間の空き)。左端 8 = タイルのアイコンの左端 (器の余白 2 + 中身の余白 4 + タイルの余白 2)。
            // そこから開閉の印の器 (HeaderChevronBox)、そのあとに題 (印の分だけ右へ)。
            // 幅は折り返しのパネルの幅: 1 段に入りきるので段を 1 つ占め、次の項目は次の段に送られる。窓を狭めた直後の 1 回の測定では古い幅が
            // パネルより広いが、測定は子の望む幅を与えた幅に切り詰めるので、それでも 1 段を占める (パネルが広がり続けることもない)
            trigger.Setters.Add(new Setter(PaddingProperty, new Thickness(8, 8, 6, 0)));
            trigger.Setters.Add(new Setter(HeightProperty, WrapGroupHeaderHeight));
            trigger.Setters.Add(new Setter(WidthProperty, new Binding(nameof(ActualWidth))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(WrapPanel), 1),
            }));
        }
        return trigger;
    }

    /// <summary>器の DataContext が見出しの行か (<see cref="GroupHeaderTrigger"/> の条件)。</summary>
    private sealed class IsGroupHeaderConverter : IValueConverter
    {
        public static readonly IsGroupHeaderConverter Instance = new();

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => value is GroupHeaderRow;

        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    private Style HeaderStyle() => (Style)FindResource("ColumnHeaderStyle");

    private static Style HiddenHeaderStyle()
    {
        var style = new Style(typeof(GridViewColumnHeader));
        style.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        return style;
    }

    private static string HeaderText(string key) => key switch
    {
        ListingColumns.Name => "名前",
        ListingColumns.Modified => "更新日時",
        ListingColumns.Type => "種類",
        ListingColumns.Size => "サイズ",
        _ => key,
    };

    private string TemplateKey(string key) => key switch
    {
        ListingColumns.Modified => "ModifiedCellTemplate",
        ListingColumns.Type => "TypeCellTemplate",
        ListingColumns.Size => "SizeCellTemplate",
        _ => "NameCellTemplate",
    };

    private void BuildColumns()
    {
        _buildingColumns = true;
        try
        {
            ClearColumns();
            var specs = _vm?.Columns ?? ListingColumns.Defaults;
            foreach (var spec in specs)
            {
                var header = new GridViewColumnHeader { Tag = spec.PropertyKey };
                if (spec.PropertyKey == ListingColumns.Size)
                {
                    // サイズのセルは右寄せなので、見出しも右寄せ (セルの文字の右端 = 列の右から 6 にそろう)
                    header.HorizontalContentAlignment = HorizontalAlignment.Right;
                }
                header.Click += OnHeaderClick;
                var col = new GridViewColumn
                {
                    Header = header,
                    Width = spec.Width,
                    CellTemplate = (DataTemplate)FindResource(TemplateKey(spec.PropertyKey)),
                };
                ColumnWidthDescriptor.AddValueChanged(col, OnColumnWidthChanged);
                _grid.Columns.Add(col);
            }
            // 新しい列には今付けた見張りだけがある
            _widthListenersDetached = false;
            UpdateHeaders();
        }
        finally
        {
            _buildingColumns = false;
        }
    }

    /// <summary>
    /// 列の幅の見張り (<see cref="ColumnWidthDescriptor"/> の AddValueChanged) が外れている (<see cref="DetachWidthListeners"/> の後) か。
    /// 外れている間は ViewModel が無い。ViewModel が来たら、列を作り直すときは <see cref="BuildColumns"/> が、列を残すときは
    /// <see cref="AttachWidthListeners"/> が付け直す。見張りは列ごとにいつも 0 本か 1 本 (二重に付けない)。
    /// </summary>
    private bool _widthListenersDetached;

    /// <summary>列の幅の見張りを外して列を空にする (<see cref="BuildColumns"/> の中、<c>_buildingColumns</c> の中で呼ぶ)。</summary>
    private void ClearColumns()
    {
        if (!_widthListenersDetached)
        {
            foreach (var c in _grid.Columns)
            {
                ColumnWidthDescriptor.RemoveValueChanged(c, OnColumnWidthChanged);
            }
        }
        _grid.Columns.Clear();
    }

    /// <summary>
    /// ViewModel が空になったとき (<see cref="OnDataContextChanged"/>) に、列の幅の見張りだけを外す。列は残す。
    /// 空になるのは、SplitGrid がペインの表示を外した (Content を null にした) ときと、ペインのアクティブなタブの一覧の ViewModel がまだ無いとき
    /// (一度も表示していないタブを選んだ・Ctrl+T・残していない親タブへつなぎ替えた直後。一覧は ReconcileActivations の EnsureList で後から作られる)。
    /// 見張りは WPF の静的な表に列とこの View を登録するので、外さないと外した View が回収されない (feedback-2 H02 #24・#46)。
    /// 列を残すので、次の ViewModel の列が同じなら作り直さない (feedback-2 Task 2 の <see cref="ColumnSync.Plan"/>)。
    /// </summary>
    private void DetachWidthListeners()
    {
        if (_widthListenersDetached)
        {
            return;
        }
        foreach (var c in _grid.Columns)
        {
            ColumnWidthDescriptor.RemoveValueChanged(c, OnColumnWidthChanged);
        }
        _widthListenersDetached = true;
    }

    /// <summary>外していた列の幅の見張りを、残っている列に付け直す (ViewModel が来て列を作り直さないとき。<see cref="SyncColumns"/>)。</summary>
    private void AttachWidthListeners()
    {
        if (!_widthListenersDetached)
        {
            return;
        }
        foreach (var c in _grid.Columns)
        {
            ColumnWidthDescriptor.AddValueChanged(c, OnColumnWidthChanged);
        }
        _widthListenersDetached = false;
    }

    /// <summary>
    /// 新しい一覧 (タブ) の列に合わせる (<see cref="OnDataContextChanged"/>)。キーと順が同じなら列 (と実体化した行のセル) を作り直さず、
    /// 違う幅だけを置き換えて並べ替えの印を合わせる (<see cref="ColumnSync.Plan"/>、feedback-2 Task 2)。それ以外は <see cref="BuildColumns"/>。
    /// 幅の置き換えは <see cref="BuildColumns"/> と同じく <c>_buildingColumns</c> の中で行う: 置き換えで来る <see cref="OnColumnWidthChanged"/> が
    /// 保存の待ちを始めると、400 ms 後に新しい一覧の列を (置き換えたばかりの幅で) 書き直してしまうため。
    /// 幅が NaN (自動の幅) の列、端数の幅の列は、<see cref="CurrentSpecs"/> の丸めでは同じでも、ここで新しい一覧の幅 (整数) を入れ直す。
    /// </summary>
    private void SyncColumns(FileListViewModel vm)
    {
        var wanted = vm.Columns;
        if (ColumnSync.Plan(CurrentSpecs(), wanted) == ColumnSyncAction.Rebuild)
        {
            BuildColumns();
            return;
        }
        // 列を残す: ViewModel が空だった間に外した見張りを先に付け直す
        AttachWidthListeners();
        _buildingColumns = true;
        try
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                var col = _grid.Columns[i];
                // NaN != 数 は true なので、自動の幅の列もここで固定の幅に戻る
                if (col.Width != wanted[i].Width)
                {
                    col.Width = wanted[i].Width;
                }
            }
        }
        finally
        {
            _buildingColumns = false;
        }
        UpdateHeaders();
    }

    private bool ColumnsMatch() => _vm is { } vm && CurrentSpecs().SequenceEqual(vm.Columns);

    private List<ColumnSpec> CurrentSpecs() => _grid.Columns
        .Select(c => new ColumnSpec((string)((GridViewColumnHeader)c.Header).Tag, (int)Math.Round(double.IsNaN(c.Width) ? c.ActualWidth : c.Width)))
        .ToList();

    private void UpdateHeaders()
    {
        var vm = _vm;
        foreach (var c in _grid.Columns)
        {
            if (c.Header is GridViewColumnHeader h && h.Tag is string key)
            {
                // 並べ替え中の列だけ Text1 と小さな三角 (U+25B4 / U+25BE)、ほかは Text3 (見出しのスタイルの既定)。
                // 中身は今までどおり文字列 (要素を入れない。列の並べ替えのドラッグは今のまま)
                var sorted = vm is not null && key == vm.SortColumn;
                if (sorted)
                {
                    h.SetResourceReference(ForegroundProperty, Services.ThemeService.Text1Key);
                }
                else
                {
                    h.ClearValue(ForegroundProperty);
                }
                h.Content = HeaderText(key) + (sorted ? (vm!.SortDescending ? " ▾" : " ▴") : "");
            }
        }
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (sender is GridViewColumnHeader { Tag: string key } && _vm is { } vm)
        {
            vm.SortBy(key);
        }
    }

    private void OnColumnWidthChanged(object? sender, EventArgs e)
    {
        if (!_buildingColumns)
        {
            _saveColumnsTimer.Stop();
            _saveColumnsTimer.Start();
        }
    }

    private void OnGridColumnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_buildingColumns && e.Action == NotifyCollectionChangedAction.Move)
        {
            _saveColumnsTimer.Stop();
            _saveColumnsTimer.Start();
        }
    }

    private void SaveColumns()
    {
        _saveColumnsTimer.Stop();
        if (_vm is { } vm && _grid.Columns.Count > 0)
        {
            vm.SetColumns(CurrentSpecs().Select(s => s with { Width = Math.Max(24, s.Width) }).ToList());
        }
    }

    // ---- Items の差し替え・選択 ----

    // 控えた ScrollViewer が List の中に無くなったら (テンプレートの張り直しで作り直された。TabStrip.RowPanel と同じ) 探し直す
    private ScrollViewer? Scroller => _scroller is { } sv && sv.IsDescendantOf(List)
        ? sv
        : _scroller = FindDescendant<ScrollViewer>(List);

    private void OnItemsApplied(object? sender, ItemsAppliedEventArgs e)
    {
        var vm = _vm;
        if (vm is null || !ReferenceEquals(sender, vm))
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.ListRestore);
        // 項目が入れ替わった (読み直し、貼り付け・「新規作成」のあと)。待っているクリックの名前の編集は撃たない
        // (「新規作成」のあとの名前の編集はこのあと ViewModel が自分で始める。その上に重ねない)
        CancelRenameClick();
        // 矩形選択の途中なら取りやめる (番号と項目の対応が変わった)。選び直すのは、途中の選択ではなく始めたときの選択
        var marqueeInitial = AbortMarquee();
        _marqueeArmed = false;
        // 押した見出しが、差し替えた並びに無くなった: 控えを捨てる (K5)。在るなら残す (押した印で開閉した直後の差し替えもここを通る)
        if (_pressHeader is { } pressed && !vm.Rows.OfType<GroupHeaderRow>().Any(h => h.Key == pressed.Key))
        {
            ForgetPressedHeader();
        }
        var offset = _lastOffset;
        if (e.Select is { } select)
        {
            List.SelectedItems.Clear();
            List.SelectedItem = select;
            List.ScrollIntoView(select);
            // 読み直し由来のフォーカスと名前の変更の開始は、フォーカスがよその生きている要素にあれば取らない (最終レビュー B の FB1。選ぶだけ)
            if (e.BeginRename && !FocusIsFree())
            {
                e.RenameDeclined = true;
            }
            FocusItem(select, fromRefresh: true);
        }
        else
        {
            if (marqueeInitial is { Length: 0 })
            {
                List.UnselectAll();
            }
            else
            {
                Reselect(marqueeInitial ?? e.PreviousSelection);
            }
            if (e.SameFolder)
            {
                Scroller?.ScrollToVerticalOffset(offset);
            }
            else
            {
                Scroller?.ScrollToVerticalOffset(0);
            }
        }
        // 名前の変更の途中で項目が入れ替わった (見張りの読み直しなど): 差し替えで行と編集の欄が作り直され、フォーカスは一覧へ落ちている。
        // 同じ項目の新しい欄へ、打った文字・カーソル・選択をそのままにしてフォーカスを戻す (消えた項目の編集は ViewModel が取りやめ済み)
        if (vm.Items.FirstOrDefault(i => i.IsEditing) is { } editing)
        {
            RestoreRenameFocus(editing, retry: true);
        }
        else if (e.Select is null)
        {
            ReturnFocusFromFoldedRow(vm);
        }
        Dispatcher.InvokeAsync(PrioritizeVisibleIcons, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// キーボード フォーカスのあった行の項目 (<see cref="OnListGotKeyboardFocus"/> が控え、フォーカスが行から一覧の外・別の物へ移ると
    /// <see cref="OnListLostKeyboardFocus"/> が消す)。<see cref="_lastFocusedItem"/> は一覧からフォーカスが去っても残るので、こちらで「今もある」を見る。
    /// </summary>
    private FileItemViewModel? _focusedRowItem;

    /// <summary>
    /// 一覧の差し替えのあと (0.2.5 設計 4.3「選択」): キーボード フォーカスのあった行の項目が、一覧には在るが <c>Rows</c> に無い (畳んだグループに入った)
    /// なら、フォーカスを一覧そのものへ頼む (何もない所の押下と同じ呼び方)。消える行にフォーカスを残さない。畳み方 (印・見出しのダブルクリック・
    /// 「すべて折りたたむ」・コマンド・読み直しで畳んだグループへ移った) に依らず、ここ 1 か所で行う。項目が一覧から消えた場合は今までどおり (触らない)。
    /// </summary>
    private void ReturnFocusFromFoldedRow(FileListViewModel vm)
    {
        if (_focusedRowItem is not { } focused || !vm.Items.Contains(focused) || vm.Rows.Contains(focused))
        {
            return;
        }
        _focusedRowItem = null;
        if (!FocusSeam.Redirect("list-press", List))
        {
            List.Focus();
        }
    }

    private void Reselect(IReadOnlyList<FileItemViewModel> previous)
    {
        if (previous.Count == 0 || _vm is not { } vm)
        {
            return;
        }
        // 選び直すのは今の Rows に在る項目だけ (畳んだグループの項目は Items に在っても行が無いので足さない。0.2.5 設計 4.3)
        var rows = vm.Rows.OfType<FileItemViewModel>().ToList();
        var present = new HashSet<FileItemViewModel>(rows, ReferenceEqualityComparer.Instance);
        var keep = previous.Where(present.Contains).ToList();
        if (keep.Count == 0)
        {
            return;
        }
        // R08: 選び直しは、ViewModel へ最後に 1 回だけ渡す。1 個ずつ足して 1 個ごとに渡すと個数の 2 乗の仕事になり、6 万個の選択で UI スレッドが数分止まった。
        // WPF は、並びを差し替えても、新しい並びに在る項目の選択を (順も) 保つ。読み直しのあとは、たいていもう合っているので、選び直さない
        var kept = new HashSet<FileItemViewModel>(keep, ReferenceEqualityComparer.Instance);
        if (List.SelectedItems.Count == keep.Count && List.SelectedItems.Cast<object>().All(o => o is FileItemViewModel f && kept.Contains(f)))
        {
            PushSelection();
            return;
        }
        if (keep.Count == present.Count)
        {
            // 見出しの行も一度は選ばれるが、OnSelectionChanged が最初に外す (DropHeadersFromSelection)
            List.SelectAll();
            return;
        }
        if (present.Count - keep.Count < keep.Count && InRowOrder(rows, keep))
        {
            // 選ばない物のほうが少なく、選んだ順が並びの順と同じ (全選択から幾つか外した選択など。タブを切り替えて戻ったときに通る):
            // 全部を選んでから、選ばない物を外す。WPF は SelectedItems へ 1 個足すたびに並びの全体を探すので、少ない側の数で済ませる。
            // 選んだ順が並びの順と違うときは、この道を通さない (選択の先頭 = F2 の対象が変わるため。下の、順に足す道)
            _marqueeBatch = true;
            try
            {
                List.SelectedItems.Clear();
                // 見出しの行は OnSelectionChanged が外す (DropHeadersFromSelection。まとめの間は ViewModel へ渡さない)
                List.SelectAll();
                foreach (var row in rows)
                {
                    if (!kept.Contains(row))
                    {
                        List.SelectedItems.Remove(row);
                    }
                }
            }
            finally
            {
                _marqueeBatch = false;
            }
            PushSelection();
            return;
        }
        // shortcut: 足す数 × 並びの長さの仕事が WPF の中に残る (数万個を、並びと違う順か、半分ほど選んだまま、タブを切り替えて戻ると、秒の単位で止まりうる)。
        // 困る声が来たら、WPF の選択の中の作りを調べて、まとめて選ぶ道を作る (測ってから)
        SelectItems(keep, add: false);
    }

    /// <summary><paramref name="keep"/> の順が、並び <paramref name="rows"/> の順と同じか (<paramref name="keep"/> は <paramref name="rows"/> の一部)。</summary>
    private static bool InRowOrder(List<FileItemViewModel> rows, List<FileItemViewModel> keep)
    {
        var next = 0;
        foreach (var row in rows)
        {
            if (next < keep.Count && ReferenceEquals(row, keep[next]))
            {
                next++;
            }
        }
        return next == keep.Count;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 見出しの行は選択に残さない (0.2.4 設計書 3.3)。全選択・Shift の範囲選択は選べない行も入れるので、ここで最初に外す
        // (外したあとの選択を 1 回だけ渡す)
        if (DropHeadersFromSelection(e))
        {
            return;
        }
        // 選択が変わったら、待っているクリックの名前の編集は撃たない
        CancelRenameClick();
        // 矩形選択の差分の足し外しの間は 1 項目ごとに ViewModel へ渡さない (まとめて 1 回: SetMarqueeSelection)
        if (_marqueeBatch)
        {
            return;
        }
        PushSelection();
    }

    /// <summary>
    /// 選択に入った見出しの行を外す。外したら true (呼び出し側はそれ以上何もしない。外したあとの選択はここで 1 回だけ渡す)。
    /// 見出しを 1 つずつ外す間に来る選択の変化は、何もせずに true を返す (<see cref="_droppingHeaders"/>)。
    /// <para>
    /// 見出しを外したあとの選択が空のときだけ (見出しが選択の全部を置き換えた) 、進んでいた向きの項目へ移す。これはキーの移動が見出しに落ちた形:
    /// WPF の一覧は Home・PageUp・PageDown で器のまだ無い行を「フォーカスできる」と見なしてそこへ移り、フォーカスに失敗しても (見出しはフォーカス不可)
    /// その行だけを選ぶ (ItemsControl.FindFocusable、ListBox.FocusItem の MakeKeyboardSelection)。外すだけだと選択が空になるので、
    /// <see cref="GroupHeaderLanding.ItemIndexFor"/> の項目を選び、見える位置へ送ってフォーカスを頼む。
    /// それ以外 (外したあとに項目が残る) では見出しを外すだけで、ほかには触らない (選び直し・スクロール・フォーカスの頼みをしない): 全部を選んだ状態の全選択
    /// (見出しだけが足される)、読み直しのあとの <see cref="Reselect"/> の全選択、矩形選択、Shift の範囲の端が見出しに届いたとき (範囲は項目を保ち、見出しを含まない)。
    /// マウスでは見出しを選べない (当たりから外してある)。
    /// 既知の限り: 移したあと、WPF の範囲選択の錨は見出しに残る (錨は公開されていない)。続く Shift+矢印の範囲が 1 行ずれうる (要手動確認)。
    /// </para>
    /// </summary>
    private bool DropHeadersFromSelection(SelectionChangedEventArgs e)
    {
        if (_droppingHeaders)
        {
            return true;
        }
        if (!e.AddedItems.OfType<GroupHeaderRow>().Any())
        {
            return false;
        }
        var headers = List.SelectedItems.OfType<GroupHeaderRow>().ToList();
        FileItemViewModel? landing = null;
        _droppingHeaders = true;
        try
        {
            foreach (var h in headers)
            {
                List.SelectedItems.Remove(h);
            }
            if (List.SelectedItems.Count == 0)
            {
                landing = LandingItem(e.AddedItems.OfType<GroupHeaderRow>().First(), e);
                if (landing is not null)
                {
                    List.SelectedItems.Add(landing);
                }
            }
        }
        finally
        {
            _droppingHeaders = false;
        }
        // 最後に 1 回、外したあとの選択として処理する
        CancelRenameClick();
        if (!_marqueeBatch)
        {
            PushSelection();
        }
        if (landing is not null)
        {
            List.ScrollIntoView(landing);
            List.UpdateLayout();
            if (ContainerOf(landing) is { } row && !FocusSeam.Redirect("list-keys", row))
            {
                row.Focus();
            }
        }
        return true;
    }

    /// <summary>
    /// 見出し <paramref name="header"/> が選択の全部を置き換えたとき、代わりに選ぶ項目。来た行は、キーボード フォーカスのあった行
    /// (<see cref="_lastFocusedItem"/>) が並びにあればその行、無ければ外れた選択の最初の項目、どちらも無ければ無し (下へ動いたとみなす)。
    /// </summary>
    private FileItemViewModel? LandingItem(GroupHeaderRow header, SelectionChangedEventArgs e)
    {
        var rows = List.Items;
        var headerIndex = rows.IndexOf(header);
        if (headerIndex < 0)
        {
            return null;
        }
        var origin = _lastFocusedItem is { } last && rows.IndexOf(last) is var li and >= 0 ? li
            : e.RemovedItems.OfType<FileItemViewModel>().Select(i => rows.IndexOf(i)).Where(i => i >= 0).Cast<int?>().FirstOrDefault();
        var index = GroupHeaderLanding.ItemIndexFor(rows.Count, i => rows[i] is GroupHeaderRow, headerIndex, origin);
        return index >= 0 ? rows[index] as FileItemViewModel : null;
    }

    private bool _droppingHeaders;

    /// <summary>一覧の選択を ViewModel へ渡す (ステータスバーの選択の数もここから)。つなぎ替えの途中 (ItemsSource がまだ前の並び) なら渡さない。</summary>
    private void PushSelection()
    {
        if (_vm is not { } vm || !ReferenceEquals(List.ItemsSource, vm.Rows))
        {
            return;
        }
        vm.SetSelection(List.SelectedItems.OfType<FileItemViewModel>().ToArray());
        SelectionPushes++;
    }

    /// <summary>ViewModel へ選択を渡した回数 (確認用ハーネスが、矩形選択の 1 回の更新で 1 回だけ渡すことを主張する)。</summary>
    internal int SelectionPushes { get; private set; }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0 || e.HorizontalChange != 0)
        {
            CancelRenameClick();
            // 名前の変更の欄のそばの警告は、欄と一緒には動かない: 消す
            HideRenameWarning();
            // 矩形選択の途中: 始点は中身に固定、終点はポインター (表示域の位置) のまま。中身の座標の終点を求め直す
            OnMarqueeScrolled();
        }
        if (_vm is { } vm && ReferenceEquals(List.ItemsSource, vm.Rows))
        {
            _lastOffset = e.VerticalOffset;
            vm.SavedOffset = e.VerticalOffset;
        }
        if (e.VerticalChange != 0 || e.ViewportHeightChange != 0 || e.ExtentHeightChange != 0)
        {
            PrioritizeVisibleIcons();
        }
    }

    /// <summary>実体化している行 (見えている範囲 + 前後のキャッシュ) のアイコンを先に引く。</summary>
    private void PrioritizeVisibleIcons()
    {
        if (_vm is not { } vm)
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.ListIcons);
        var panel = FindDescendant<VirtualizingStackPanel>(List) as Panel ?? FindDescendant<WrapPanel>(List);
        if (panel is null)
        {
            return;
        }
        var visible = new List<FileItemViewModel>();
        foreach (var child in panel.Children)
        {
            if (child is FrameworkElement { DataContext: FileItemViewModel item })
            {
                visible.Add(item);
            }
        }
        vm.PrioritizeIcons(visible);
    }

    // ---- 名前の変更 ----

    private void OnScrollIntoViewRequested(object? sender, FileItemViewModel item)
    {
        List.ScrollIntoView(item);
        Dispatcher.InvokeAsync(() => FocusRenameBox(item), DispatcherPriority.Loaded);
    }

    private void FocusRenameBox(FileItemViewModel item)
    {
        if (!item.IsEditing || List.ItemContainerGenerator.ContainerFromItem(item) is not ListViewItem container)
        {
            return;
        }
        var box = FindDescendant<TextBox>(container, b => b.Name == "RenameBox");
        if (box is null)
        {
            return;
        }
        box.AllowDrop = false;
        FocusRenameBoxCore(box);
        // 日付付きの新しいフォルダー: 頭の後ろから末尾までを選ぶ (名前が頭だけなら選択は空で、キャレットが頭の後ろ)。0 なら今までどおり
        var start = Math.Min(item.RenameSelectionStart, box.Text.Length);
        if (start > 0)
        {
            box.Select(start, box.Text.Length - start);
        }
        else
        {
            box.Select(0, FileItemViewModel.RenameSelectionLength(box.Text, item.IsDirectory));
        }
    }

    /// <summary>名前の変更の欄にキーボード フォーカスを入れる (確認用ハーネスでは <see cref="FocusRenameBoxOverride"/> に差し替わる)。</summary>
    private void FocusRenameBoxCore(TextBox box)
    {
        if (FocusRenameBoxOverride is { } focus)
        {
            focus(box);
            return;
        }
        if (HarnessRenameFocusFallback is { } fallback)
        {
            fallback(this, box);
            return;
        }
        box.Focus();
        Keyboard.Focus(box);
    }

    /// <summary>打っている名前の変更の欄のカーソルと選択を控える (一覧の差し替えで欄が作り直されたときに戻すため)。</summary>
    private void OnRenameSelectionChanged(object sender, RoutedEventArgs e)
    {
        // 捨てられる途中の欄 (DataContext が外れた・文字が束縛から外れた) の変化は控えない
        if (e.OriginalSource is TextBox { Name: "RenameBox", IsKeyboardFocused: true, DataContext: FileItemViewModel { IsEditing: true } item } box
            && string.Equals(box.Text, item.EditName, StringComparison.Ordinal))
        {
            _renameCaret = (item, box.SelectionStart, box.SelectionLength);
        }
    }

    /// <summary>
    /// 一覧の差し替えのあと、編集中の項目の新しい欄にフォーカスを戻す (配置が済んだ Loaded の優先度: 次に積まれたキーより前)。
    /// 文字は ViewModel の EditName のまま。カーソルと選択は控えた値に戻す (選び直さない)。フォーカスが一覧の外 (ほかのペイン・入力欄) へ
    /// 移っていれば取り返さない。行がまだ作られていなければ (見えない位置へ並び替わった) 見える位置へ送って 1 回だけ待ち直す。
    /// </summary>
    private void RestoreRenameFocus(FileItemViewModel item, bool retry)
    {
        var vm = _vm;
        Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_vm, vm) || !item.IsEditing || !FocusIsFree())
            {
                return;
            }
            var box = List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem container
                ? FindDescendant<TextBox>(container, b => b.Name == "RenameBox")
                : null;
            if (box is null)
            {
                if (retry)
                {
                    List.ScrollIntoView(item);
                    RestoreRenameFocus(item, retry: false);
                }
                return;
            }
            if (box.IsKeyboardFocused)
            {
                return;
            }
            var saved = _renameCaret;
            box.AllowDrop = false;
            FocusRenameBoxCore(box);
            var length = box.Text.Length;
            if (saved is { } s && ReferenceEquals(s.Item, item))
            {
                var start = Math.Clamp(s.Start, 0, length);
                box.Select(start, Math.Clamp(s.Length, 0, length - start));
            }
            else
            {
                box.Select(length, 0);
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 今のキーボード フォーカスの持ち主の代わり (本物のフォーカスを動かさずに「持ち主がよそ / どこにも無い / 一覧の中」を作るため。
    /// 最終レビュー B の FB1)。製品のコードは設定しない (既定 null = <see cref="Keyboard.FocusedElement"/>)。
    /// </summary>
    internal Func<IInputElement?>? FocusOwnerOverride { get; set; }

    /// <summary>
    /// 読み直しなど、利用者の操作から来ないフォーカスを取ってよいか: キーボード フォーカスがどこにも無いか、一覧の中にある
    /// (よその生きている要素 (ほかのペイン、「＋」の名前の欄、絞り込みの欄) から取り返さない)。名前の変更の欄を戻すときと同じ決まり。
    /// </summary>
    private bool FocusIsFree()
    {
        if (FocusOwnerOverride is { } owner)
        {
            var element = owner();
            return element is null || ReferenceEquals(element, List) || (element is Visual v && List.IsAncestorOf(v));
        }
        return Keyboard.FocusedElement is null || List.IsKeyboardFocusWithin;
    }

    /// <param name="item">フォーカスを頼む行。</param>
    /// <param name="fromRefresh">一覧の読み直しから (作成・名前の変更のあとの選択)。<see cref="FocusIsFree"/> のときだけ頼む (最終レビュー B の FB1)。
    /// Enter / Esc で名前の変更を終えたとき (利用者の操作) は false。</param>
    private void FocusItem(FileItemViewModel item, bool fromRefresh = false)
    {
        var generation = _showGeneration;
        Dispatcher.InvokeAsync(() =>
        {
            // 待つ間に隠れた・つなぎ替えた表示の行へはフォーカスを頼まない (F9)
            if (generation == _showGeneration && IsVisible && (!fromRefresh || FocusIsFree())
                && List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c && !item.IsEditing)
            {
                FocusElement(FocusItemKind, c);
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>名前の変更の欄がフォーカスを失った: 確定する (エクスプローラーと同じ)。表示が見えなくなったときも同じ確定をする (<see cref="CommitRenameInProgress"/>)。</summary>
    private void OnRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.OriginalSource is TextBox { Name: "RenameBox", DataContext: FileItemViewModel { IsEditing: true } item } && _vm is { } vm)
        {
            _ = vm.CommitRenameAsync(item);
        }
    }

    private bool HandleRenameKey(KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox { Name: "RenameBox", DataContext: FileItemViewModel item } box || _vm is not { } vm)
        {
            return false;
        }
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (item.IsEditing && vm.RenameProblem(item) is { } reason)
                {
                    // 使えない名前 (打った文字と貼り付けのふるいを通らずに入った文字など): 確定せず、欄を開いたまま理由を欄のそばに出す
                    ShowRenameWarning(box, reason);
                    break;
                }
                _ = vm.CommitRenameAsync(item);
                FocusItem(item);
                break;
            case Key.Escape:
                e.Handled = true;
                vm.CancelRename(item);
                FocusItem(item);
                break;
            case Key.Tab when (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.None:
                // 確定して、次 (Shift なら前) の項目の名前の変更へ (V02)。使えない名前は Enter と同じく欄を開いたまま
                e.Handled = true;
                if (!item.IsEditing)
                {
                    break;
                }
                if (vm.RenameProblem(item) is { } tabReason)
                {
                    ShowRenameWarning(box, tabReason);
                    break;
                }
                if (vm.CommitRenameAndMove(item, backward: Keyboard.Modifiers == ModifierKeys.Shift) is { } next)
                {
                    List.SelectedItems.Clear();
                    List.SelectedItem = next;
                }
                else
                {
                    FocusItem(item);
                }
                break;
        }
        // それ以外のキーは TextBox に任せる (一覧のキー操作には回さない)
        return true;
    }

    // ---- キー ----

    /// <summary>
    /// 一覧だけのキー (コマンド ID を持たないもの)。コマンド ID のあるキー (Alt+Enter・F2・Delete・Back・F5・Ctrl+Shift+N・
    /// Ctrl+Shift+C・Ctrl+C / X / V・Ctrl+E) はウィンドウの <see cref="Services.KeyBindingService"/> がキー割当から先に処理する。
    /// </summary>
    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleRenameKey(e) || _vm is not { } vm)
        {
            return;
        }
        var mods = Keyboard.Modifiers;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                e.Handled = true;
                _ = vm.OpenSelectionAsync();
                break;
            case Key.Delete when mods == ModifierKeys.Shift:
                e.Handled = true;
                _ = vm.DeleteAsync(permanent: true);
                break;
            case Key.Apps:
            case Key.F10 when mods == ModifierKeys.Shift:
                e.Handled = true;
                ShowMenuForKeyboard();
                break;
            // 切り取りの取りやめ (0.3.1 P04)。印が無いときは処理済みにしない。重ね層が開いていれば、層の Esc (窓の泡立ち) に任せる。
            // 一覧を置き場所にする WPF のメニュー (代わりのメニュー、名前の欄の編集のメニュー) の中の Esc は、メニューに任せる (閉じるだけ)
            // キーの繰り返しでは取りやめない (押し続けた 1 回目で層を閉じ、2 回目が取りやめる、を防ぐ。Codex 6 の指摘 8)
            case Key.Escape when mods == ModifierKeys.None && !e.IsRepeat && OverlayHost.Find(this)?.IsOpen != true && !OverlayHost.IsInContextMenu(e.OriginalSource):
                if (vm.TryCancelCut())
                {
                    e.Handled = true;
                }
                break;
        }
    }

    /// <summary>一覧にフォーカスを移す (選択中の行、無ければ先頭の行)。アドレスの編集と絞り込み欄を抜けたときにも使う。</summary>
    internal void FocusList()
    {
        if (List.SelectedItem is FileItemViewModel sel && List.ItemContainerGenerator.ContainerFromItem(sel) is ListViewItem c)
        {
            FocusElement(FocusListKind, c);
            return;
        }
        // 先頭の行が見出しのことがある (グループ化): 最初の項目を選ぶ
        if (FirstListItem() is { } firstItem)
        {
            List.SelectedItem = firstItem;
            var generation = _showGeneration;
            // 修正 T12: 一覧の ViewModel とその表示の世代 (同じタブでの移動で進む) も、予約する前に控える
            var vm = _vm;
            var viewGeneration = vm?.ViewGeneration;
            Dispatcher.InvokeAsync(() =>
            {
                // 後回しの間に隠れた・つなぎ替えた・同じタブで別のフォルダーへ移った表示へは頼まない (修正 T5・T12)
                if (generation == _showGeneration && IsVisible && ReferenceEquals(_vm, vm) && vm?.ViewGeneration == viewGeneration
                    && List.ItemContainerGenerator.ContainerFromItem(firstItem) is ListViewItem first)
                {
                    FocusElement(FocusListKind, first);
                }
            }, DispatcherPriority.Loaded);
            return;
        }
        FocusElement(FocusListKind, List);
    }

    /// <summary><see cref="FocusRequestOverride"/> に渡す種類: <see cref="FocusList"/> (選択が無ければ先頭の行を選ぶ)。</summary>
    internal const string FocusListKind = "list";

    /// <summary><see cref="FocusRequestOverride"/> に渡す種類: <see cref="FocusForActivation"/> (選択もスクロールの位置も変えない)。</summary>
    internal const string FocusForActivationKind = "activation";

    /// <summary>
    /// <see cref="FocusRequestOverride"/> に渡す種類: <see cref="FocusForActivation"/> の、ウィンドウの論理フォーカスだけを移す形
    /// (ウィンドウにキーボード フォーカスが無いとき。確認用ハーネスの窓はいつもこれ)。
    /// </summary>
    internal const string FocusForActivationLogicalKind = "activation-logical";

    /// <summary>
    /// <see cref="FocusRequestOverride"/> に渡す種類: 項目の行へのフォーカス (名前の変更を Enter / Esc で抜けた、反映で新しい名前の項目を選んだ)。
    /// </summary>
    internal const string FocusItemKind = "item";

    /// <summary>
    /// 確認用ハーネスだけが設定する: <see cref="FocusList"/> / <see cref="FocusForActivation"/> が本物のフォーカス (論理フォーカスを含む) を動かす代わりに、
    /// 種類と宛先を渡す (本物のフォーカスは利用者の画面の入力を奪うので、ハーネスは動かさない)。製品のコードは設定しない (既定 null = 本物のフォーカス)。
    /// </summary>
    internal Action<string, UIElement>? FocusRequestOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する、すべての一覧に共通の受け口: 一覧の <see cref="FocusRequestOverride"/> が null のとき、本物のフォーカスの代わりに
    /// これへ渡す (差し込み口を入れ忘れた場面が本物の <c>Focus()</c> に落ちないように)。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal static Action<FileListView, string, UIElement>? HarnessFocusFallback { get; set; }

    /// <summary><see cref="FocusRenameBoxOverride"/> の、すべての一覧に共通の受け口 (<see cref="HarnessFocusFallback"/> と同じ)。</summary>
    internal static Action<FileListView, TextBox>? HarnessRenameFocusFallback { get; set; }

    /// <summary>フォーカスの頼みの差し替え先: 一覧の差し込み口、無ければハーネスの共通の受け口、どちらも無ければ null (本物のフォーカス)。</summary>
    private Action<string, UIElement>? FocusRequestSink =>
        FocusRequestOverride ?? (HarnessFocusFallback is { } fallback ? (kind, target) => fallback(this, kind, target) : null);

    private void FocusElement(string kind, UIElement target)
    {
        if (FocusRequestSink is { } over)
        {
            over(kind, target);
            return;
        }
        target.Focus();
    }

    /// <summary>
    /// ペインがアクティブになったときに、キーボードをこの一覧へ移す (<see cref="Services.KeyBindingService"/>)。選択もスクロールの位置も変えない
    /// (<see cref="FocusList"/> と違い先頭の行を選ばない)。受けるのは、最後にフォーカスを持っていた行が今も選ばれていればその行
    /// (複数選択で最後にクリックした行)、そうでなければ選択の先頭の行、どちらの行も作られていなければ (仮想化で見えない遠くにある・選択なし) 一覧そのもの。
    /// 行がフォーカスを得ると WPF はその行を見える位置へ送る (RequestBringIntoView) ので、このフォーカスの間だけその要求を止める
    /// (矢印キーなど利用者自身の操作では今までどおりスクロールする)。<paramref name="logicalScope"/> が null でなければ、キーボードではなく
    /// そのウィンドウの論理フォーカスだけを移す (ウィンドウにキーボード フォーカスが無いとき)。
    /// </summary>
    internal void FocusForActivation(DependencyObject? logicalScope)
    {
        if (!IsVisible)
        {
            // 隠れた表示 (残している親タブ) へは頼まない (F9: 「他 N ▾」を閉じたあと Loaded で呼ばれるまでに親タブが替わることがある)
            return;
        }
        UIElement target = List;
        if (ContainerOf(_lastFocusedItem is { } last && List.SelectedItems.Contains(last) ? last : null) is { } lastRow)
        {
            target = lastRow;
        }
        else if (ContainerOf(List.SelectedItem as FileItemViewModel) is { } selectedRow)
        {
            target = selectedRow;
        }
        RequestBringIntoViewEventHandler keepScroll = (_, e) => e.Handled = true;
        target.AddHandler(RequestBringIntoViewEvent, keepScroll);
        try
        {
            if (logicalScope is not null)
            {
                if (FocusRequestSink is { } over)
                {
                    over(FocusForActivationLogicalKind, target);
                }
                else
                {
                    FocusManager.SetFocusedElement(logicalScope, target);
                }
            }
            else
            {
                FocusElement(FocusForActivationKind, target);
            }
        }
        finally
        {
            target.RemoveHandler(RequestBringIntoViewEvent, keepScroll);
        }
    }

    private ListViewItem? ContainerOf(FileItemViewModel? item) =>
        item is not null && List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c ? c : null;

    /// <summary>一覧に並んでいる最初の項目 (見出しの行を飛ばす)。項目が無ければ null。</summary>
    private FileItemViewModel? FirstListItem()
    {
        var items = List.Items;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is FileItemViewModel item)
            {
                return item;
            }
        }
        return null;
    }

    /// <summary>一覧に並んでいる最後の項目 (見出しの行を飛ばす)。項目が無ければ null。</summary>
    private FileItemViewModel? LastListItem()
    {
        var items = List.Items;
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is FileItemViewModel item)
            {
                return item;
            }
        }
        return null;
    }

    /// <summary>
    /// 一覧そのもの (行ではなく) にキーボードがあるときの矢印・Home / End・PageUp / PageDown (修飾なし)。アクティブになったペインで選択の行が
    /// 遠くにあって作られていなかった・選択が無い・何も無い所を押した、のどれか。WPF に任せると選択は動かず一覧が端まで飛ぶので、
    /// 選択の行から続ける: その行を見える位置へ送ってフォーカスし、キーはそのまま一覧に任せる (選択から 1 つ動く。利用者の操作なのでスクロールする)。
    /// 選択が無ければ先頭 (End は末尾) の行を選ぶ。
    /// </summary>
    private void OnListPreviewNavigationKey(object sender, KeyEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, List) || Keyboard.Modifiers != ModifierKeys.None || List.Items.Count == 0
            || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown))
        {
            return;
        }
        var from = _lastFocusedItem is { } last && List.SelectedItems.Contains(last) ? last : List.SelectedItem as FileItemViewModel;
        if (from is null)
        {
            // 先頭・末尾の行が見出しのことがある (グループ化): 最初 (End は最後) の項目を選ぶ
            e.Handled = true;
            from = e.Key == Key.End ? LastListItem() : FirstListItem();
            if (from is not null)
            {
                List.SelectedItem = from;
            }
        }
        if (from is null)
        {
            return;
        }
        List.ScrollIntoView(from);
        List.UpdateLayout();
        if (ContainerOf(from) is { } row && !FocusSeam.Redirect("list-keys", row))
        {
            row.Focus();
        }
    }

    private void OnListGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is ListViewItem { DataContext: FileItemViewModel item })
        {
            _lastFocusedItem = item;
        }
        // 行 (と、その中の名前の変更の欄) にフォーカスが来たらその項目。一覧そのものなど行でない物なら無し
        _focusedRowItem = (e.NewFocus as FrameworkElement)?.DataContext as FileItemViewModel;
    }

    /// <summary>フォーカスが一覧の中から一覧の外 (または一覧そのもの) へ移った: 行のフォーカスの控えを消す (<see cref="ReturnFocusFromFoldedRow"/>)。</summary>
    private void OnListLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is not DependencyObject next || !List.IsAncestorOf(next))
        {
            _focusedRowItem = null;
        }
    }

    // ---- マウス ----

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            CancelRenameClick();
            if (DoubleClickLeft(e.OriginalSource as DependencyObject))
            {
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// 左ボタンのダブルクリック (MouseDoubleClick の中身。確認用ハーネスも呼ぶ)。<paramref name="source"/> は押された要素。処理済みにすべきとき true
    /// (項目の上で開いた・見出しの開閉で始まった押下の連なりで、何も開かずに捨てた)。
    /// </summary>
    internal bool DoubleClickLeft(DependencyObject? source)
    {
        if (_toggleRunKey is not null)
        {
            // 見出しの開閉で始まった押下の連なり: 何も開かない (畳んで行がずれると、2 回目の押下は押していない項目の上に来る。最終の直し W5)
            return true;
        }
        if (_vm is { } up && up.Main.Settings.List.DoubleClickBlankGoesUp && _pressHeader is null && StartsMarqueeAt(source, _pressPoint))
        {
            // 何も無い所 (矩形選択が始まる所と同じ決まり。見出しの上は除く。文字の空のセルは行の一部で、項目を開く) で、設定がオンなら上のフォルダーへ (Back と同じ道)。
            // 行の上の空き (最後の列より右など) も含むので、項目を開く分かれ道より先に見る
            up.GoToParent();
            return true;
        }
        // シングルクリックで開く設定: 1 回目のクリックでもう開いている (フォルダーなら、2 回目は移った先の項目の上に来る)。重ねて開かない
        if (_vm is { } vm && !SingleClickOpens && ItemAt(source) is { IsEditing: false } item)
        {
            _ = vm.OpenAsync(item);
            return true;
        }
        return false;
    }

    private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // どのボタンでも、押したらポイントでの選択は待たない (次に別の項目の上へ動くまで)
        _hoverTimer.Stop();
        // 右ボタン・中ボタン (と X ボタン) は待っているクリックの名前の編集を取りやめる。左は OnListPreviewLeftDown が判定する
        if (e.ChangedButton != MouseButton.Left)
        {
            CancelRenameClick();
        }
        if (e.ChangedButton == MouseButton.Middle && _vm is { } vm)
        {
            if (ItemAt(e.OriginalSource as DependencyObject) is { IsDirectory: true } item)
            {
                e.Handled = true;
                vm.OpenInNewTab(item, activate: false);
            }
        }
    }

    private void OnListPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (PressLeft(e.OriginalSource as DependencyObject, e.GetPosition(List), e.ClickCount, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 左ボタンを押した (PreviewMouseLeftButtonDown の中身。確認用ハーネスも呼ぶ)。<paramref name="source"/> は押された要素、<paramref name="at"/> は一覧の座標。
    /// 処理済みにすべきとき (複数選択の後回し、見出しの開閉) true。見出しの上 (<see cref="HeaderAt"/>) では、押した見出しと部分を控え、印の押下・2 回目の押下なら
    /// 開閉する (0.2.5 設計 4.3)。何も無い所・見出し・複数選択の後回しではフォーカスを頼むので、ハーネスはその押下では <see cref="FocusSeam"/> を差し替えてから呼ぶ。
    /// </summary>
    internal bool PressLeft(DependencyObject? source, Point at, int clickCount, ModifierKeys mods)
    {
        _pressPoint = at;
        _deferredSelect = null;
        _openOnRelease = null;
        _dragging = false;
        _marqueeArmed = false;
        _pressHeader = null;
        _pressHeaderToggled = false;
        if (clickCount <= 1)
        {
            _toggleRunKey = null;
        }
        if (IsInChrome(source) || IsInRenameBox(source))
        {
            CancelRenameClick();
            _pressItem = null;
            return false;
        }
        if (_toggleRunKey is { } runKey && (HeaderAt(at) is not { } same || same.Row.Key != runKey))
        {
            // 見出しの開閉で始まった押下の連なりの 2 回目からの押下が、同じ見出しの上に無い (畳んで行がずれた): 捨てる。項目を選ばず、別の見出しも開閉しない (最終の直し W5)
            CancelRenameClick();
            _pressItem = null;
            return true;
        }
        // 見出しの行の上 (0.2.5 設計 4.3。器は当たりから外してあるので、位置から求める)。押した見出しと部分を控える (離したときに決める)
        if (_vm is { } headerVm && HeaderAt(at) is { } hit)
        {
            _pressHeader = (hit.Row.Key, hit.Part);
            _pressHeaderMods = mods;
            if (GroupHeaderHit.OnPress(hit.Part, clickCount, hit.Row.CanCollapse) == GroupHeaderAction.Toggle)
            {
                // 印の押下・2 回目の押下: 開閉する。この押下では矩形選択を構えず、離しても何もしない (_pressHeaderToggled)。
                // 待っているクリックの名前の編集はやめる。名前の変更の途中の項目のグループを畳むときの取りやめ (とログの 1 行) は、下でフォーカスを頼む前に行う
                // (CancelRenameBeforeFold。組み立て直しの CancelRenameOfGoneItems は、もう編集中でないので重ねない)
                _pressHeaderToggled = true;
                _pressItem = null;
                if (clickCount <= 1)
                {
                    // 押下の連なりの最初の押下が開閉: 2 回目からの押下は、この見出しの上のときだけ受ける (上の捨てる分かれ道と DoubleClickLeft)
                    _toggleRunKey = hit.Row.Key;
                }
                CancelRenameClick();
                // 畳む向きなら、そのグループの名前の変更を、フォーカスを頼む前に取りやめる (頼みで欄がフォーカスを失うと確定してしまう。設計 4.3、最終の直し W6)
                headerVm.CancelRenameBeforeFold(hit.Row.Key);
                // 見出しの押下は一覧の地の押下なので、0.2.4 の何もない所の押下と同じく、フォーカスを一覧そのものへ頼む。
                // 開閉より先に頼み、行のフォーカスの控えを消す: 畳んで行が消えたときの頼み (ReturnFocusFromFoldedRow、一覧の差し替えのあと) と二重にしない
                if (!FocusSeam.Redirect("list-press", List))
                {
                    List.Focus();
                }
                _focusedRowItem = null;
                headerVm.ToggleGroup(hit.Row.Key);
                return true;
            }
        }
        _pressItem = ItemAt(source);
        ArmOpenOnRelease(source, at, clickCount, mods);
        // 矩形選択の場所か (動かしてから始まる)。押した時点の修飾キーと選択を、下の既定の動き (選ぶ・外す) より前に控える
        if (clickCount == 1 && StartsMarqueeAt(source, _pressPoint))
        {
            _marqueeArmed = true;
            _pressMods = mods;
            _pressSelection = List.SelectedItems.OfType<FileItemViewModel>().ToArray();
        }
        PressForRename(_pressItem, source, _pressPoint, clickCount);
        if (_pressItem is null)
        {
            // 何も無い所を押したら選択を外す (エクスプローラーと同じ)。見出しの上では外さない (離したときに決める: ReleaseLeft)
            if (mods == ModifierKeys.None && _pressHeader is null)
            {
                List.UnselectAll();
            }
            if (!FocusSeam.Redirect("list-press", List))
            {
                List.Focus();
            }
            return false;
        }
        // 複数選択の中の 1 つを押したときは、離すまで選び直さない (そのまま複数をドラッグできるように)
        if (clickCount == 1 && mods == ModifierKeys.None && List.SelectedItems.Count > 1 && List.SelectedItems.Contains(_pressItem))
        {
            _deferredSelect = _pressItem;
            if (List.ItemContainerGenerator.ContainerFromItem(_pressItem) is ListViewItem c && !FocusSeam.Redirect("list-press", c))
            {
                c.Focus();
            }
            return true;
        }
        return false;
    }

    private void OnListPreviewLeftUp(object sender, MouseButtonEventArgs e) => ReleaseLeft(e.GetPosition(List));

    /// <summary>左ボタンを離した (PreviewMouseLeftButtonUp の中身。確認用ハーネスも呼ぶ)。<paramref name="at"/> は一覧の座標。</summary>
    internal void ReleaseLeft(Point at)
    {
        // 動かさずに離した (矩形選択は始まっていない): クリックの動きは今のまま
        _marqueeArmed = false;
        _pressSelection = Array.Empty<FileItemViewModel>();
        ReleaseOnHeader(at);
        ReleaseForRename(at);
        if (_deferredSelect is { } item && !_dragging)
        {
            List.SelectedItems.Clear();
            List.SelectedItem = item;
        }
        _deferredSelect = null;
        OpenOnRelease(at);
        _pressItem = null;
    }

    // 押した見出しのキーと部分 (見出しの上で押したときだけ)、そのときの修飾キー、その押下で開閉したか (0.2.5 設計 4.3)
    private (string Key, GroupHeaderPart Part)? _pressHeader;
    private ModifierKeys _pressHeaderMods;
    private bool _pressHeaderToggled;

    // 押下の連なり (ClickCount が 1 に戻るまで) の最初の押下が見出しの開閉だったら、その見出しのキー (最終の直し W5)。次の 1 回目の押下で消す
    private string? _toggleRunKey;

    /// <summary>
    /// 見出しの上で押した左ボタンを離した (0.2.5 設計 4.3)。その押下で開閉しておらず (印の押下・2 回目の押下は、放しで何もしない: ダブルクリックで
    /// 開いた直後に全選択にならない)、矩形選択が始まっていなければ: 同じ見出しの上なら <see cref="GroupHeaderHit.OnClickRelease"/> の答えで選ぶ
    /// (グループを選ぶ・今の選択に足す・選択を外す)。別の所で離したら、0.2.4 の「何もない所を押した」と同じ (修飾キーなしなら選択を外す。裁定 R7)。
    /// </summary>
    private void ReleaseOnHeader(Point at)
    {
        var pressed = _pressHeader;
        var toggled = _pressHeaderToggled;
        _pressHeader = null;
        _pressHeaderToggled = false;
        if (pressed is not { } header || toggled || _marquee is not null || _vm is not { } vm)
        {
            return;
        }
        if (HeaderAt(at) is not { } now || now.Row.Key != header.Key)
        {
            if (_pressHeaderMods == ModifierKeys.None)
            {
                List.UnselectAll();
            }
            return;
        }
        switch (GroupHeaderHit.OnClickRelease(header.Part, now.Row.Collapsed, (_pressHeaderMods & ModifierKeys.Control) != 0))
        {
            case GroupHeaderAction.SelectGroup:
                SelectItems(vm.ItemsOfGroup(header.Key), add: false);
                break;
            case GroupHeaderAction.AddGroupToSelection:
                SelectItems(vm.ItemsOfGroup(header.Key), add: true);
                break;
            case GroupHeaderAction.ClearSelection:
                List.UnselectAll();
                break;
        }
    }

    /// <summary>
    /// <paramref name="items"/> を選ぶ (<paramref name="add"/> = false なら、ほかの選択を外してから)。1 項目ごとに ViewModel へ渡さず、最後に 1 回だけ渡す
    /// (矩形選択と同じまとめ方。グループの項目は数百になりうる)。
    /// </summary>
    private void SelectItems(IReadOnlyList<FileItemViewModel> items, bool add)
    {
        _marqueeBatch = true;
        try
        {
            if (!add)
            {
                List.SelectedItems.Clear();
            }
            var selected = new HashSet<object>(List.SelectedItems.Cast<object>(), ReferenceEqualityComparer.Instance);
            foreach (var item in items)
            {
                if (selected.Add(item))
                {
                    List.SelectedItems.Add(item);
                }
            }
        }
        finally
        {
            _marqueeBatch = false;
        }
        PushSelection();
    }

    /// <summary>
    /// 一覧の中の点 <paramref name="inList"/> (一覧の座標) が見出しの行の中なら、その行と部分 (印か、印でない所か。<see cref="GroupHeaderHit.PartAt"/>)。
    /// 見出しの行の器はマウスの当たりから外してある (<see cref="GroupHeaderTrigger"/>) ので、作られている器の位置から求める。表示域 (列見出しの下、
    /// スクロールバーの内側) の外は null。印の右端は器の中の印 (<c>HeaderChevron</c>) の位置から取るので、表示形式ごとの印の位置に合う。
    /// </summary>
    internal (GroupHeaderRow Row, GroupHeaderPart Part)? HeaderAt(Point inList)
    {
        if (CurrentScroller() is not { } sv || ViewportOf(sv) is not { } viewport
            || !new Rect(viewport.RenderSize).Contains(List.TranslatePoint(inList, viewport))
            || (FindDescendant<VirtualizingStackPanel>(List) as Panel ?? FindDescendant<WrapPanel>(List)) is not { } panel)
        {
            return null;
        }
        foreach (var child in panel.Children)
        {
            if (child is not ListViewItem { DataContext: GroupHeaderRow row } container || !container.IsVisible)
            {
                continue;
            }
            var bounds = container.TransformToAncestor(List).TransformBounds(new Rect(container.RenderSize));
            if (!bounds.Contains(inList))
            {
                continue;
            }
            return (row, GroupHeaderHit.PartAt(inList.X - bounds.Left, ChevronRightOf(container), row.CanCollapse));
        }
        return null;
    }

    /// <summary>
    /// 見出しの行の器の左端から、開閉の印の右端まで (印の器 <c>HeaderChevronBox</c> の中央に置いた字の幅から。字は回転しているので、回転の前の配置で測る)。
    /// テンプレートがまだ無ければ、器の位置の決まり (詳細 0、折り返し 8) と既定の字の幅 10 から求める。
    /// </summary>
    private double ChevronRightOf(ListViewItem container)
    {
        if (container.Template?.FindName("HeaderChevronBox", container) is FrameworkElement box
            && container.Template.FindName("HeaderChevron", container) is FrameworkElement glyph && glyph.ActualWidth > 0)
        {
            return box.TranslatePoint(new Point(0, 0), container).X + (box.ActualWidth + glyph.ActualWidth) / 2;
        }
        var left = ReferenceEquals(List.View, _grid) ? 0 : 8;
        return left + (HeaderChevronBox + 10) / 2;
    }

    /// <summary>
    /// 押した見出しの控えを捨てる (0.2.5 Task 9 修正 1、K5)。放しが一覧に届かなかった (窓の外で離した・取り込みを失った) とき、
    /// 押下と放しの間に一覧が差し替わってその見出しが無くなったとき。残すと、押下を伴わない放しが古い控えで「グループを選ぶ」を走らせうる。
    /// </summary>
    private void ForgetPressedHeader()
    {
        _pressHeader = null;
        _pressHeaderToggled = false;
    }

    private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        // ボタンを離したまま一覧の上を動いた: 押下は一覧の外で終わっている (放しが届かなかった)
        if (_pressHeader is not null && e.LeftButton != MouseButtonState.Pressed)
        {
            ForgetPressedHeader();
        }
        if (e.LeftButton != MouseButtonState.Pressed && e.RightButton != MouseButtonState.Pressed)
        {
            HoverAt(e.OriginalSource as DependencyObject, e.GetPosition(List));
        }
        if (MoveLeft(e.GetPosition(List), e.LeftButton == MouseButtonState.Pressed))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 押したまま動かした (PreviewMouseMove の中身。確認用ハーネスも呼ぶ)。<paramref name="at"/> は一覧の座標。しきい値を超えたら、矩形選択の場所で
    /// 押していれば矩形選択、そうでなく選択済みの行を押していれば OLE のドラッグ (<see cref="DragDropOverride"/> で差し替えられる)。
    /// 矩形選択を始めたとき true (処理済み)。
    /// </summary>
    internal bool MoveLeft(Point at, bool leftPressed)
    {
        if (_marqueeArmed)
        {
            // 矩形選択の場所で押した: しきい値を超えたら矩形選択を始める (OLE のドラッグにはしない)
            if (!leftPressed || _marquee is not null)
            {
                _marqueeArmed = false;
                return false;
            }
            if (Math.Abs(at.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(at.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return false;
            }
            _marqueeArmed = false;
            var initial = _pressSelection;
            _pressSelection = Array.Empty<FileItemViewModel>();
            if (ContentPointFromList(_pressPoint) is not { } start || !BeginMarqueeCore(start, _pressMods, null, initial))
            {
                // 始められなかった (キャプチャを取れない・名前の編集中): 空いた所を押したので、ドラッグ & ドロップにもしない
                _pressItem = null;
                return false;
            }
            _pressItem = null;
            // 見出しの上から始めた矩形選択: 離しても見出しのクリックにしない (ReleaseOnHeader)
            _pressHeader = null;
            if (ContentPointFromList(at) is { } now)
            {
                UpdateMarqueeTo(now);
            }
            return true;
        }
        if (!leftPressed || _pressItem is null || _dragging || _vm is not { } vm)
        {
            return false;
        }
        var p = at;
        if (Math.Abs(p.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(p.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return false;
        }
        if (!List.SelectedItems.Contains(_pressItem) || _pressItem.IsEditing || vm.IsRootDown)
        {
            return false;
        }
        var names = List.SelectedItems.OfType<FileItemViewModel>().Select(i => i.ParsingName).ToArray();
        if (names.Length == 0)
        {
            return false;
        }
        _dragging = true;
        _deferredSelect = null;
        _openOnRelease = null;
        CancelRenameClick();
        DragStarts++;
        // 「元に戻す」(0.3.0 Task 11。設計書 5.4): ドラッグを始める時に席を取り、戻った時に埋める (落とされた・分からない → 印「ドラッグ」) か捨てる (取りやめた・始めなかった)。
        // TND Finder の中へ落としたときも、ドロップ先の側は 2 つ目の席を取らない (UndoService.ShellDropping がこの席を使う)
        var undo = vm.Services.UndoService;
        undo.BeginDrag();
        // 既定は「分からない」(印を入れる。設計書 5.4 の「迷う場合は入れる」)。「始めなかった」と言えるのは、DoDragDrop (か差し替え) が自分でそう返したときだけ。
        // どこかで投げて戻り値を受け取れなかったときは、ドラッグの入れ子のループの中だったかもしれないので、席を捨てない (レビューの直し 2)
        var outcome = new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true);
        try
        {
            var over = DragDropOverride;
            if (over is null)
            {
                Mouse.Capture(null);
                DragSourceFolder = vm.FolderParsingName;
            }
            try
            {
                if (over is not null)
                {
                    outcome = over(names);
                    return false;
                }
                outcome = ShellDragSource.DoDragDrop(names, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link, vm.Services.Log,
                    skipped: n => vm.Main.StatusBar.ShowTransient($"{n} 個は見つからないため、ドラッグから外しました", 5));
                // 移動で元が消えた可能性がある。効果が None でも読み直す: 最適化された移動ではシェルの先が自分で移動して NONE を返し、
                // 操作は非同期に続きうる。元のフォルダーを表示しているすべてのタブを今と 1.5 秒後に読み直す
                // (落とした先はドロップ受けの DroppedOnFolder が読み直す。見張りのあるフォルダーは変更の通知でも追う)。
                vm.RefreshAfterDragSource(RefreshTargets.ParentsOf(names));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // 始める前の確かめで投げたか、ドラッグの途中で投げたかは見分けられない: 終わり方は「分からない」のまま (印を入れる)
                vm.Services.Log.Warn(Module, $"ドラッグに失敗しました ({ex.GetType().Name})");
            }
            finally
            {
                DragSourceFolder = null;
                _pressItem = null;
            }
            return false;
        }
        finally
        {
            undo.EndDrag(outcome);
        }
    }

    /// <summary>OLE のドラッグを始めた回数 (確認用ハーネスが「始まらなかった」を主張する)。</summary>
    internal int DragStarts { get; private set; }

    /// <summary>
    /// OLE のドラッグの差し替え口 (確認用ハーネス専用。製品では null)。本物の <c>DoDragDrop</c> は OLE の入れ子のループでマウスを奪うので、
    /// ハーネスは渡された項目を控えるだけにし、終わり方 (落とされた・取りやめた・分からない) を返す (「元に戻す」の印。0.3.0 Task 11)。
    /// </summary>
    internal Func<string[], DragOutcome>? DragDropOverride { get; set; }

    private void OnListPreviewRightDown(object sender, MouseButtonEventArgs e)
    {
        _suppressRightUp = false;
        _marqueeArmed = false;
        var source = e.OriginalSource as DependencyObject;
        if (IsInChrome(source) || IsInRenameBox(source))
        {
            _rightClickItem = null;
            return;
        }
        var item = RightClickItemAt(source, e.GetPosition(List));
        _rightClickItem = item;
        if (item is null)
        {
            List.UnselectAll();
        }
        else if (!List.SelectedItems.Contains(item))
        {
            List.SelectedItems.Clear();
            List.SelectedItem = item;
        }
        UIElement target = item is not null && List.ItemContainerGenerator.ContainerFromItem(item) is ListViewItem c ? c : List;
        if (!FocusSeam.Redirect("list-right", target))
        {
            target.Focus();
        }
        e.Handled = true;
    }

    private void OnListRightUp(object sender, MouseButtonEventArgs e)
    {
        // 右ボタンで矩形選択を取りやめた: その右ボタンを離してもメニューは出さない
        if (_suppressRightUp)
        {
            _suppressRightUp = false;
            e.Handled = true;
            return;
        }
        var source = e.OriginalSource as DependencyObject;
        if (IsInChrome(source) || IsInRenameBox(source))
        {
            return;
        }
        e.Handled = true;
        var screen = List.PointToScreen(e.GetPosition(List));
        ShowMenu(screen, _rightClickItem is not null);
    }

    private void ShowMenuForKeyboard()
    {
        Point at;
        var hasItems = List.SelectedItems.Count > 0;
        if (hasItems && List.ItemContainerGenerator.ContainerFromItem(List.SelectedItems[0]) is ListViewItem c)
        {
            at = c.PointToScreen(new Point(24, c.ActualHeight / 2));
        }
        else
        {
            at = List.PointToScreen(new Point(24, 24));
        }
        ShowMenu(at, hasItems);
    }

    // ---- ゆっくり 2 回目のクリックで名前の変更 ----

    /// <summary>
    /// 左ボタンを押した (選択が変わる前。PreviewMouseLeftButtonDown から)。押す前の単独選択・一覧のフォーカス・名前の文字の上かを門に渡す。
    /// 項目は仮想化で使い回されるコンテナーではなく、項目 (ViewModel) のパスで見分ける。
    /// </summary>
    /// <param name="item">押した行の項目 (行の外なら null)。</param>
    /// <param name="source">押された要素。</param>
    /// <param name="pressInList">押した点 (一覧の座標)。</param>
    /// <param name="clickCount">WPF の ClickCount (2 以上はダブルクリックの 2 回目以降)。</param>
    private void PressForRename(FileItemViewModel? item, DependencyObject? source, Point pressInList, int clickCount)
    {
        _renameClickTimer.Stop();
        _renamePressPoint = pressInList;
        // シングルクリックで開く設定では、1 回目のクリックで開くので、ゆっくり 2 回目のクリックでの名前の変更は無い (エクスプローラーと同じ)
        if (item is null || SingleClickOpens)
        {
            _renameGate.Cancel();
            return;
        }
        var wasSole = List.SelectedItems.Count == 1 && ReferenceEquals(List.SelectedItems[0], item);
        _renameGate.Press(
            item.ParsingName,
            wasSoleSelection: wasSole,
            listHadFocus: List.IsKeyboardFocusWithin,
            onNameText: IsOnNameText(source, pressInList),
            modifiers: Keyboard.Modifiers != ModifierKeys.None,
            clickCount: clickCount);
    }

    /// <summary>左ボタンを離した。離した点の項目と、押した点から動いたか (ドラッグの距離) を門に渡し、武装したらタイマーを始める。</summary>
    /// <param name="releaseInList">離した点 (一覧の座標)。</param>
    private void ReleaseForRename(Point releaseInList)
    {
        var p = releaseInList;
        var moved = _dragging
            || Math.Abs(p.X - _renamePressPoint.X) >= SystemParameters.MinimumHorizontalDragDistance
            || Math.Abs(p.Y - _renamePressPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;
        // 押している間は一覧がマウスを捕まえていることがあるので、OriginalSource ではなく離した点の要素から項目を引く
        if (ItemAt(List.InputHitTest(p) as DependencyObject) is not { } item)
        {
            _renameGate.Cancel();
            return;
        }
        if (_renameGate.Release(item.ParsingName, moved))
        {
            _renameClickTimer.Stop();
            _renameClickTimer.Start();
        }
    }

    /// <summary>待っているクリックの名前の編集を取りやめる (ダブルクリック・ドラッグ・選択の変化・スクロール・フォーカスを失った・一覧の差し替え・キー・右 / 中ボタン)。</summary>
    private void CancelRenameClick()
    {
        _renameClickTimer.Stop();
        _renameGate.Cancel();
    }

    private void OnRenameClickTimer(object? sender, EventArgs e)
    {
        _renameClickTimer.Stop();
        var sole = List.SelectedItems.Count == 1 ? List.SelectedItems[0] as FileItemViewModel : null;
        if (_renameGate.Fire(sole?.ParsingName) is null || sole is null || _vm is not { } vm || !ReferenceEquals(List.ItemsSource, vm.Rows))
        {
            return;
        }
        // 別の経路 (F2、「新規作成」のあとの名前の編集) ですでに編集中なら重ねない
        if (vm.Items.Any(i => i.IsEditing))
        {
            return;
        }
        // F2 と同じ経路。変更できない場所 (CanModify が偽)・ファイルシステムでない項目では入らない
        vm.BeginRename(sole);
    }

    /// <summary>
    /// 押した点が詳細表示の名前の文字 (<c>NameText</c>) の上か。<c>NameText</c> は列の幅いっぱいに広がるので、文字の実際の幅
    /// (切り詰められていれば列の幅) より右の余白は数えない。アイコン・タイル表示のテンプレートには <c>NameText</c> が無い (名前の編集の欄も無い)。
    /// </summary>
    internal bool IsOnNameText(DependencyObject? source, Point pressInList)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, List); d = ParentOf(d))
        {
            if (d is TextBlock { Name: "NameText" } text)
            {
                return OnNameText(text, pressInList);
            }
            if (d is ListViewItem row)
            {
                // 詳細表示: 名前の文字の要素の外 (列の右の余白など) で押しても、名前の上の幅 (V01) の中なら名前の上。矩形選択 (StartsMarqueeAt) と同じ求め方。
                // アイコン・タイル表示では、今までどおり文字の要素の上だけ (外部の点検 (V01〜V03) の 2)
                return _vm?.Mode == ViewMode.Details && FindDescendant<TextBlock>(row, t => t.Name == "NameText") is { } rowText
                    && OnNameText(rowText, pressInList);
            }
        }
        return false;
    }

    private bool OnNameText(TextBlock text, Point pressInList)
    {
        if (text.Visibility != Visibility.Visible)
        {
            return false;
        }
        var column = NameColumnFromText(text);
        return MarqueeMath.OnNameText(List.TranslatePoint(pressInList, text).X, NameTextWidth(text), column?.Left, column?.Width ?? 0);
    }

    /// <summary>名前の文字の描かれている幅 (列より長くて切り詰められているときは TextBlock の幅)。</summary>
    internal static double NameTextWidth(TextBlock text)
    {
        return Math.Min(TrimTip.MeasureWidth(text), text.ActualWidth);
    }

    private static int DoubleClickTimeMs()
    {
        var ms = GetDoubleClickTime();
        return ms is > 0 and < 5000 ? (int)ms : 500;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    // ---- 右クリックメニュー ----

    /// <summary>
    /// 確認用ハーネスだけが設定する: 右クリックのメニューの前の確認 (シェルに触れてよいか。<see cref="FileListViewModel.CanTouchShellAsync"/>) の代わり。
    /// 待ちの間に親タブを切り替える、を作るため。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<FileListViewModel, Task<bool>>? MenuCheckOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: メニューを開く代わりに呼ぶ (項目のメニューか、シェルのメニューか)。本物のメニューは開かない (製品のコードは設定しない。既定 null)。
    /// </summary>
    internal Action<bool, bool>? ShowMenuOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: シェルのメニューを作って出す代わりに呼ぶ (引数はメニューの係と、項目のメニューか)。呼ぶのは、メニューの係に
    /// 名前の変更・削除・新規作成の口と、シェルへ渡す直前の知らせをつないだあと (<see cref="ShowMenuOverride"/> より後の段)。ハーネスはこの中で
    /// <c>ChooseShellItemForHarness</c> を呼び、選ばれた項目の振り分けを、本物のメニューを出さずに通す (製品のコードは設定しない。既定 null)。
    /// </summary>
    internal Action<ShellContextMenuHost, bool>? ShellMenuOverride { get; set; }

    /// <summary>右クリック (と Shift+F10) のメニュー。確認用ハーネスは <see cref="MenuCheckOverride"/> / <see cref="ShowMenuOverride"/> を付けて呼ぶ。</summary>
    internal async void ShowMenu(Point screen, bool forItems)
    {
        if (_vm is not { } vm)
        {
            return;
        }
        var pt = new System.Drawing.Point((int)Math.Round(screen.X), (int)Math.Round(screen.Y));
        var services = vm.Services;
        var sel = vm.SelectedItems.ToArray();
        forItems = forItems && sel.Length > 0;

        // シェルの項目を作るだけで共有に問い合わせる (UI スレッドが SMB の待ちに入る)。切断中・不在・未読み込みの場所、
        // Stale / Loading でプローブ (2 秒) が届かなかった場所、ウインドウのハンドルが無いときは、自分の項目だけを WPF のメニューで出す。
        // 待つ前の表示 (F9): 確認を待つ間に、残している別の親タブへ切り替える (この表示は隠れるだけで _vm は同じまま)・別のフォルダーへ移ることがある
        var generation = _showGeneration;
        var folder = vm.FolderParsingName;
        // 修正 T5: 一覧の表示の世代 (同じタブでの行き来で進む) と選択も控える
        var viewGeneration = vm.ViewGeneration;
        bool shellOk;
        try
        {
            shellOk = MenuCheckOverride is { } check
                ? await check(vm)
                : services.OwnerHwnd != IntPtr.Zero && await vm.CanTouchShellAsync();
        }
        catch (Exception ex)
        {
            services.Log.Warn(Module, $"メニューの前の確認に失敗しました ({ex.GetType().Name})");
            shellOk = false;
        }
        if (!ReferenceEquals(_vm, vm) || generation != _showGeneration || !IsVisible
            || !string.Equals(folder, vm.FolderParsingName, StringComparison.Ordinal)
            || viewGeneration != vm.ViewGeneration || !vm.SelectedItems.SequenceEqual(sel, ReferenceEqualityComparer.Instance))
        {
            // 確認の間に別のタブ・別の親タブへ切り替わった (戻ってきた場合も)、別のフォルダーへ移った (戻ってきた場合も)、選択が変わった:
            // 押したときと違う一覧・選択のメニューを開かない
            return;
        }
        // 「貼り付け」の有効 / 無効は、シェルに触れてよく、書き込める場所で、クリップボードにシェルの項目があるとき (開く直前の中身)
        var prepend = forItems ? ItemPrepend(vm, sel) : BackgroundPrepend(vm, canPaste: shellOk && vm.CanPaste);
        if (!shellOk || (!forItems && vm.FolderParsingName is null))
        {
            if (ShowMenuOverride is { } fallback)
            {
                fallback(forItems, false);
                return;
            }
            ShowFallbackMenu(prepend);
            return;
        }
        if (ShowMenuOverride is { } show)
        {
            show(forItems, true);
            return;
        }

        var menus = services.Menus;
        menus.RenameRequested = forItems && vm.CanModify && sel[0].IsFileSystem ? () => vm.BeginRename(sel[0]) : null;
        // シェルの「削除」: 選択がすべてファイルシステムの項目なら、アプリの削除 (テーマに合った確認) へ回す。それ以外はシェルが実行する。
        // 確認はメニューの処理が戻ってから出る (DeleteItemsAsync の先頭の Task.Yield。Shift で見分けの待ちが無いときも同じ順序)
        var appDeletes = forItems && vm.CanModify && sel.All(i => i.IsFileSystem);
        menus.DeleteRequested = appDeletes ? permanent => _ = vm.DeleteItemsAsync(sel, permanent) : null;
        // 「新規作成 ▸ フォルダー」(背景メニュー): シェルに実行させず、Ctrl+Shift+N と同じ自前の新規作成へ回す (作った物を通知で受け取り、「元に戻す」の記録を積める。
        // 名前の編集にも NewFolderAsync が入る。設計書 5.3)
        var appCreatesFolder = !forItems && vm.CanModify && services.FileOps is not null;
        menus.NewFolderRequested = appCreatesFolder ? () => _ = vm.NewFolderAsync() : null;
        // シェルに実行させる直前: ファイルを変えると分かっていない項目なら「元に戻す」の印を入れる (設計書 5.4。自前へ回す項目では呼ばれない)。
        // 「貼り付け」(verb paste) は、その前に一部だけ移った切り取りの覚えで確かめ、当たればシェルに実行させない (設計書 8.2。0.3.0 Task 13)
        // 切り取りの印 (N01、設計書 2026-11-21 の 4.2): シェルに実行させる直前に更新番号を控え、「シェルに実行させる項目だった」印を立てる
        // (自前へ回す項目と止めた貼り付けでは、あとで何もしない)。止めたかどうかは、今までどおり MenuCommandInvoking の答えのまま
        var cutMarks = services.CutMarks;
        var cutBefore = 0u;
        var shellRan = false;
        var pasteInvoking = services.PasteMoves.MenuCommandInvoking;
        menus.CommandInvoking = verb =>
        {
            cutBefore = cutMarks.Before();
            shellRan = true;
            var go = pasteInvoking(verb);
            if (!go)
            {
                shellRan = false;
            }
            return go;
        };
        var invokedOn = forItems ? sel.Select(i => i.ParsingName).ToArray() : Array.Empty<string>();
        // 背景メニュー: 開く直前の項目名を控え、verb のあとに 1 つだけ増えた項目があれば名前の編集に入る (シェルの「新規作成」など)
        var namesBefore = forItems ? null : vm.SnapshotItemNames();
        menus.CommandInvoked = verb =>
        {
            if (shellRan)
            {
                // シェルに実行させた項目のあと (シェルの実行が失敗していても呼ばれる。印を付けるかは、控えた番号から進んだかで決める)。投げない
                shellRan = false;
                cutMarks.On(MenuCutEvent(verb, invokedOn), cutBefore, invokedOn);
            }
            if (appCreatesFolder && string.Equals(verb, ShellContextMenuHost.NewFolderVerb, StringComparison.OrdinalIgnoreCase))
            {
                // アプリの新規作成へ回した (名前の編集・読み直しは NewFolderAsync が行う。増えた項目の待ちを二重に始めない)
                return;
            }
            if (namesBefore is not null && IsNewItemVerb(verb))
            {
                vm.ExpectNewItem(namesBefore);
            }
            if (appDeletes && string.Equals(verb, "delete", StringComparison.OrdinalIgnoreCase))
            {
                // アプリの削除へ回した (読み直しはアプリの削除が行う)
                return;
            }
            OnShellCommandInvoked(vm, verb, invokedOn);
        };
        try
        {
            if (ShellMenuOverride is { } choose)
            {
                choose(menus, forItems);
            }
            else if (forItems)
            {
                _ = menus.ShowForItemsAsync(services.OwnerHwnd, pt, sel.Select(i => i.ParsingName).ToArray(), prepend);
            }
            else
            {
                _ = menus.ShowForBackgroundAsync(services.OwnerHwnd, pt, vm.FolderParsingName!, prepend);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            services.Log.Warn(Module, $"右クリックメニューを出せませんでした ({ex.GetType().Name})");
        }
        finally
        {
            menus.RenameRequested = null;
            menus.DeleteRequested = null;
            menus.NewFolderRequested = null;
            menus.CommandInvoking = null;
            menus.CommandInvoked = null;
        }
    }

    /// <summary>
    /// 右クリックのシェルの項目のあとの、切り取りの印の出来事 (設計書 2026-11-21 の 4.2 の表。verb は大文字と小文字を区別しない)。
    /// <c>cut</c> で項目が 1 つ以上 → 切り取り。<c>copy</c> → コピー。<c>paste</c>・<c>pastelink</c> → 貼り付け。それ以外 (null を含む) → ほかの項目。
    /// </summary>
    private static TndFinder.Core.Clipboard.ClipboardEvent MenuCutEvent(string? verb, string[] items)
    {
        if (string.Equals(verb, "cut", StringComparison.OrdinalIgnoreCase) && items.Length > 0)
        {
            return TndFinder.Core.Clipboard.ClipboardEvent.MenuCut;
        }
        if (string.Equals(verb, "copy", StringComparison.OrdinalIgnoreCase))
        {
            return TndFinder.Core.Clipboard.ClipboardEvent.MenuCopy;
        }
        if (string.Equals(verb, "paste", StringComparison.OrdinalIgnoreCase) || string.Equals(verb, "pastelink", StringComparison.OrdinalIgnoreCase))
        {
            return TndFinder.Core.Clipboard.ClipboardEvent.MenuPaste;
        }
        return TndFinder.Core.Clipboard.ClipboardEvent.MenuOther;
    }

    private static void OnShellCommandInvoked(FileListViewModel vm, string? verb, string[] items)
    {
        if (string.Equals(verb, "rename", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        // シェルの項目は非同期に続くことがある (削除・貼り付け)。少し待ってから、項目のフォルダーとこのフォルダーを
        // 表示しているすべてのタブを読み直す。
        var folders = RefreshTargets.ParentsOf(items);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            vm.RefreshAfterOperation(folders);
        };
        timer.Start();
    }

    private static List<CustomMenuItem> ItemPrepend(FileListViewModel vm, FileItemViewModel[] sel)
    {
        var list = new List<CustomMenuItem>();
        var folders = sel.Where(i => i.IsDirectory).ToArray();
        if (folders.Length > 0)
        {
            list.Add(new CustomMenuItem("新しいタブで開く", () =>
            {
                // メニューからは前面: 全部開いて、実際に開いた最初の 1 枚をアクティブにする (1 つ目が開けなくても全部が背景にならない。中クリックは背景)
                var activated = false;
                foreach (var f in folders)
                {
                    if (vm.OpenInNewTab(f, activate: !activated))
                    {
                        activated = true;
                    }
                }
            }));
        }
        list.Add(new CustomMenuItem("パスをコピー", () => vm.CopyText(string.Join("\r\n", sel.Select(i => i.ParsingName)))));
        return list;
    }

    /// <summary>
    /// 背景メニューの verb のあとに「増えた 1 つの項目の名前の編集」を待つか: 「新規作成」の項目だけ (verb が無い・空か、New で始まる)。
    /// プロパティ・元に戻す・ターミナルなど、ほかの verb のあとでは待たない (見張っている共有で、3 秒以内にほかの人が作った項目に
    /// 編集の欄が開かないように)。
    /// </summary>
    private static bool IsNewItemVerb(string? verb) =>
        string.IsNullOrEmpty(verb) || verb.StartsWith("New", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 背景メニューの先頭の自分の項目: 元に戻す・(区切り)・表示・並べ替え・グループ化・お気に入りに追加・(区切り)・貼り付け・ショートカットの貼り付け・
    /// (区切り)・日付付きの新しいフォルダー。
    /// 貼り付けはエクスプローラーではビュー (DefView) が足す項目で、フォルダーの背景メニュー (CreateViewObject) には無いので、ここで足す。
    /// <paramref name="canPaste"/> が false なら灰色。確認用ハーネスからも呼ぶ (項目の一覧を作るところまで)。
    /// </summary>
    internal static List<CustomMenuItem> BackgroundPrepend(FileListViewModel vm, bool canPaste)
    {
        CustomMenuItem Sort(string text, string key) => new(text, () =>
        {
            if (vm.SortColumn != key)
            {
                vm.SortBy(key);
            }
        }) { Checked = vm.SortColumn == key };
        // グループ化 (0.2.4 K03): 5 つから 1 つ (今の値に丸印)。ファイルシステムでない場所では親の行ごと無効
        CustomMenuItem Group(string text, string? key) => new(text, () => vm.SetGroupBy(key)) { Checked = vm.GroupBy == key };
        // 「元に戻す」(0.3.0。設計書 9.2): 作った時の履歴の先頭を覚え、選ばれたらその記録だけを戻す (先頭が変わっていたら、サービスが何もせずに知らせる)
        var undo = vm.Services.UndoService;
        var top = undo.History.Top;
        var (undoText, undoEnabled) = UndoText.MenuLine(top, undo.History.InProgress || undo.Running);
        return new List<CustomMenuItem>
        {
            new CustomMenuItem(undoText, () => _ = undo.UndoAsync(expected: top)) { Enabled = undoEnabled },
            CustomMenuItem.Separator,
            // 表示形式の 4 つと「隠しファイルを表示」(ツールバーの「表示形式 ▾」と同じ中身)
            CustomMenuItem.Submenu("表示", vm.BuildViewMenu()),
            CustomMenuItem.Submenu("並べ替え", new[]
            {
                Sort("名前", ListingColumns.Name),
                Sort("更新日時", ListingColumns.Modified),
                Sort("種類", ListingColumns.Type),
                Sort("サイズ", ListingColumns.Size),
                CustomMenuItem.Separator,
                new CustomMenuItem("昇順", () => vm.SetSortDirection(false)) { Checked = !vm.SortDescending },
                new CustomMenuItem("降順", () => vm.SetSortDirection(true)) { Checked = vm.SortDescending },
            }),
            CustomMenuItem.Submenu("グループ化", new[]
            {
                Group("(なし)", null),
                Group("名前", ListingColumns.Name),
                Group("更新日時", ListingColumns.Modified),
                Group("種類", ListingColumns.Type),
                Group("サイズ", ListingColumns.Size),
                // 見出しの折りたたみ (0.2.5 設計 4.3)。グループ化が「なし」・特別な場所・絞り込み中は無効
                CustomMenuItem.Separator,
                new CustomMenuItem("すべて折りたたむ", vm.CollapseAllGroups) { Enabled = vm.CanCollapseGroups },
                new CustomMenuItem("すべて展開", vm.ExpandAllGroups) { Enabled = vm.CanCollapseGroups },
            }) with { Enabled = vm.CanGroup },
            // マウスだけで今のフォルダーをお気に入りに足す入口 (Task 20。もう 1 つはお気に入りバーへのドロップ)
            new CustomMenuItem("お気に入りに追加", () => vm.Main.Favorites.AddCurrentFolder(vm.Tab)),
            CustomMenuItem.Separator,
            new CustomMenuItem("貼り付け", () => _ = vm.PasteAsync(link: false)) { Enabled = canPaste },
            new CustomMenuItem("ショートカットの貼り付け", () => _ = vm.PasteAsync(link: true)) { Enabled = canPaste },
            // 日付付きの新しいフォルダー (0.6.0 設計 5.3): シェルの「新規作成」が続く側の端。作れない所では灰色 (キーは右に出さない。CustomMenuItem にその作りが無い)
            CustomMenuItem.Separator,
            new CustomMenuItem("日付付きの新しいフォルダー", () => _ = vm.NewDatedFolderAsync()) { Enabled = vm.CanModify && vm.Services.FileOps is not null },
        };
    }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 代わりのメニュー (シェルのメニューを作れないとき) を開く代わりに、渡す並びを受け取る。本物のメニューは開かない
    /// (製品のコードは設定しない。既定 null)。
    /// </summary>
    internal Action<IReadOnlyList<CustomMenuItem>>? FallbackMenuOverride { get; set; }

    private void ShowFallbackMenu(IReadOnlyList<CustomMenuItem> items)
    {
        if (FallbackMenuOverride is { } capture)
        {
            capture(items);
            return;
        }
        var menu = new ContextMenu { PlacementTarget = List, Placement = PlacementMode.MousePoint };
        foreach (var i in items)
        {
            menu.Items.Add(ToMenuItem(i));
        }
        menu.IsOpen = true;
    }

    private static object ToMenuItem(CustomMenuItem item)
    {
        if (item.IsSeparator)
        {
            return new Separator();
        }
        // アクセスキー扱いを避ける (_ を表示する)
        var mi = new MenuItem { Header = item.Text.Replace("_", "__", StringComparison.Ordinal), IsChecked = item.Checked, IsEnabled = item.Enabled };
        if (item.Children is { } children)
        {
            foreach (var c in children)
            {
                mi.Items.Add(ToMenuItem(c));
            }
        }
        else
        {
            mi.Click += (_, _) => item.Invoke();
        }
        return mi;
    }

    // ---- 帯のボタン ----

    private void OnParentClick(object sender, RoutedEventArgs e) => _vm?.GoToParent();

    private void OnHistoryClick(object sender, RoutedEventArgs e) => _vm?.ChooseFromHistory();

    // ---- 木の探索 ----

    /// <summary>
    /// 右ボタンを押した点の項目。行の上でも、「何もない所」として扱う場所なら null (選択を外して、フォルダーのメニューを出す)。
    /// 「何もない所」の決まりは、左ボタンの矩形選択が始まる場所と同じ 1 つ (<see cref="StartsMarqueeAt"/>): 行の無い所、最後の列より右、
    /// 詳細・リスト表示の名前の列の中で名前の文字より右の空き。エクスプローラーと同じ (0.2.3 の試用フィードバック K12: 行の全体が項目の扱いで、
    /// 項目の多いフォルダーではフォルダーのメニューを出せる場所がほとんど無かった)。
    /// 詳細表示で文字の空のセル (フォルダーの行のサイズなど。<see cref="EmptyCellAt"/>) の上も同じ (0.2.4 の試用フィードバック L07)。
    /// </summary>
    internal FileItemViewModel? RightClickItemAt(DependencyObject? source, Point inList) =>
        StartsMarqueeAt(source, inList) || EmptyCellAt(source, inList) ? null : ItemAt(source);

    /// <summary>押された要素を含む行の項目 (行の外なら null)。</summary>
    internal FileItemViewModel? ItemAt(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, List); d = ParentOf(d))
        {
            if (d is ListViewItem { DataContext: FileItemViewModel item })
            {
                return item;
            }
        }
        return null;
    }

    private bool IsInChrome(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, List); d = ParentOf(d))
        {
            if (d is ScrollBar or GridViewColumnHeader or Thumb)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsInRenameBox(DependencyObject? source)
    {
        for (var d = source; d is not null && !ReferenceEquals(d, List); d = ParentOf(d))
        {
            if (d is TextBox { Name: "RenameBox" })
            {
                return true;
            }
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject d) => VisualTreeUtil.ParentOf(d);

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool>? match = null)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && (match is null || match(t)))
            {
                return t;
            }
            if (FindDescendant(child, match) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
