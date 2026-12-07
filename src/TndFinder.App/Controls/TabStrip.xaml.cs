using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;
using TndFinder.Core.Workspaces;

namespace TndFinder.App.Controls;

/// <summary>
/// ペインのタブバー。DataContext は <see cref="PaneViewModel"/>。タブは <see cref="TabRowPanel"/> で折り返し、<c>tabs.maxRows</c> 行までにして
/// 入りきらないタブは最後の行の末尾の「他 N ▾」にまとめる (押すとペインの全部のタブの一覧 <see cref="TabOverflowList"/>。ui-refresh Task 13)。
/// 操作はすべて PaneViewModel / TabViewModel のメソッドを呼ぶだけで、モデルには触れない。
/// 並べ替えは OLE のドラッグではなくマウスのキャプチャで行う (AllowDrop はどこも false のまま。シェルのドロップ受けと衝突させない)。
/// ドラッグ中はタブを動かさず、挿入位置に 2px の線を出す。つかんだタブの写しが窓の重ね層 (<see cref="DragLiftLayer"/>) でポインターに付き、
/// つかんだタブは枠だけ、親タブの見えるペインのほかのタブは薄くなる (0.2.3 Task 11)。離したときに 1 回だけ MoveTab する。
/// マウスの取り込みは <see cref="Services.MouseCaptureSeam"/> を通す (確認用ハーネスは記録だけ)。どの出口も後始末は <see cref="EndDrag"/> の 1 つ。
/// 同じグループの別のペインのタブバーの上で離すと、そのペインのその位置へ移す (feedback-1 Task 7。線は相手のタブバーに出す)。
/// 帯は上下 24 px までを含む。相手のペインの一覧・アドレスの行の上で離すと、そのペインの末尾へ移す (枠を強調する)。自分の一覧の上・ペインでない所・窓の外は取りやめ
/// (0.2.3 Task 12。区画の判定は <see cref="ClassifyDrop"/> の 1 か所、区画から何をするかは Core の <see cref="TabDropRules"/>)。
/// キャプチャ中は Mouse.DirectlyOver がこのタブバーのままなので、カーソルの下のタブバーは窓へのヒットテストで探す。
/// </summary>
public partial class TabStrip : UserControl
{
    /// <summary>タブの押下中 (マウスのボタンを押した瞬間から離すまで)。テンプレートのトリガーが背景を変える。</summary>
    public static readonly DependencyProperty IsPressedProperty = DependencyProperty.RegisterAttached(
        "IsPressed", typeof(bool), typeof(TabStrip), new FrameworkPropertyMetadata(false));

    /// <summary>
    /// 選択中のタブの背景 (ui-refresh Task 5、設計 5.6): ペインがアクティブなら AccentTint、そうでなければ Subtle。
    /// テーマに追従するようにリソースの参照で入れる。選択中のタブのトリガーだけがこれを束縛する (タブごとの束縛を増やさない)。
    /// </summary>
    public static readonly DependencyProperty SelectedTabBackgroundProperty = DependencyProperty.Register(
        nameof(SelectedTabBackground), typeof(Brush), typeof(TabStrip), new FrameworkPropertyMetadata(null));

    /// <summary>
    /// 選択中のタブの内側の 1 px の枠: ペインがアクティブなら AccentRing、そうでなければ <see cref="Services.ThemeService.InactiveSelectionRingKey"/>
    /// (ふだんは透明。ハイコントラストでは WindowText)。
    /// </summary>
    public static readonly DependencyProperty SelectedTabBorderProperty = DependencyProperty.Register(
        nameof(SelectedTabBorder), typeof(Brush), typeof(TabStrip), new FrameworkPropertyMetadata(null));

    /// <summary>
    /// タブの列の最大の行数 (<c>tabs.maxRows</c>、ui-refresh Task 13)。並べるパネル (<see cref="TabRowPanel.MaxRows"/>) が束縛する。
    /// 0 は制限なし。<see cref="ApplyTabSettings"/> が設定から入れる。
    /// </summary>
    public static readonly DependencyProperty MaxRowsProperty = DependencyProperty.Register(
        nameof(MaxRows), typeof(int), typeof(TabStrip), new FrameworkPropertyMetadata(0));

    /// <summary>
    /// タブどうしの横の間隔 (Task U-B、UI 仕様書「ペインのタブ」): <c>tabs.separators</c> がオンなら 9、オフなら 2 (<see cref="TabSeparatorMath.Gap"/>)。
    /// 並べるパネル (<see cref="TabRowPanel.ItemGap"/>) が束縛し、並べ替えの線 (<see cref="ShowDropLine"/>) も同じ値を使う。<see cref="ApplyTabSettings"/> が入れる。
    /// </summary>
    public static readonly DependencyProperty TabGapProperty = DependencyProperty.Register(
        nameof(TabGap), typeof(double), typeof(TabStrip), new FrameworkPropertyMetadata(TabSeparatorMath.GapWithLines));

    /// <summary>
    /// タブの間の区切り線の色: <c>tabs.separators</c> がオンなら <c>Tnd.TabSeparator</c> (リソースの参照。テーマ・ハイコントラストに追従)、オフなら null (線を描かない)。
    /// 並べるパネル (<see cref="TabRowPanel.SeparatorBrush"/>) が束縛する。<see cref="ApplyTabSettings"/> が入れる。
    /// </summary>
    public static readonly DependencyProperty TabSeparatorBrushProperty = DependencyProperty.Register(
        nameof(TabSeparatorBrush), typeof(Brush), typeof(TabStrip), new FrameworkPropertyMetadata(null));

    /// <summary>ホイール 1 段で送る量 = 1 行 (タブの高さ 26 + 行の間 2。TabStrip.xaml の TabRoot の Height と上下の Margin)。</summary>
    private const double WheelRowStep = 28;

    /// <summary>制限なし (<c>tabs.maxRows</c> = 0) のときのタブの列の最大の高さ (5 行。TabStrip.xaml の Scroller の MaxHeight と同じ値)。</summary>
    private const double UnlimitedMaxHeight = 149;

    /// <summary>タブの一覧の幅 (ペインより広ければペインの幅)。</summary>
    private const double ListWidth = 320;

    private PaneViewModel? _pane;
    private TabViewModel? _pressTab;
    private FrameworkElement? _pressRoot;
    private Point _pressPoint;
    private bool _dragging;
    private int _dropIndex = -1;
    // 線を出しているタブバー (このタブバーか、同じグループの別のペインのタブバー)。線が無ければ null。
    private TabStrip? _dropStrip;
    // 枠を出しているペイン (IsTabDropTarget を立てたペイン。離すとその末尾へ移す) とそのタブバー (落ち着く先)。無ければ null。立てるのはいつも 1 つだけ (0.2.3 Task 12)
    private PaneViewModel? _dropPane;
    private TabStrip? _dropPaneStrip;
    // ドラッグ中に Esc を受けるために購読している窓 (このタブバーはフォーカスを持たない)
    private Window? _dragWindow;
    // ドラッグの始めに差し込み口で取り込んだ (放すのは取り込んだときだけ。IsMouseCaptured は記録だけの口では立たないので見ない)
    private bool _captured;
    // 持ち上げる表示 (0.2.3 Task 11): 写しを出した層とその世代、つかんだタブ、薄くしたペイン (始めの控え)、見張っている親タブ
    private DragLiftLayer? _lift;
    private int _liftGeneration;
    private TabViewModel? _dragSource;
    private readonly List<PaneViewModel> _dimmed = new();
    private GroupViewModel? _dragGroup;
    private bool _lastLeftOnBackground;
    private int _wheelAccum;
    private double? _pendingScroll;
    private TabRowPanel? _rowPanel;
    private TabOverflowListViewModel? _list;

    /// <summary>一覧と「他 N ▾」のすき間 (ボタンの下 +2。0.2.0 の Popup の自前の配置と同じ)。</summary>
    private const double ListGap = 2;

    public TabStrip()
    {
        InitializeComponent();
        // 一覧は窓の重ね層に出す (feedback-3 H10)。XAML の入れ物から外しておき、開いている間だけ層の子にする (名前と DataContext はこのタブバーが持つ)
        ListHolder.Child = null;
        OverflowList.LostKeyboardFocus += OnOverflowListLostFocus;
        MoreButton = new Button { Style = (Style)Resources["TabMoreButtonStyle"] };
        MoreButton.Click += OnMoreClick;
        UpdateSelectedTabLook();
        // 中クリック・ダブルクリックは、子 (ScrollViewer など) が処理済みにしても受ける
        AddHandler(MouseDownEvent, new MouseButtonEventHandler(OnStripMouseDownCore), handledEventsToo: true);
        // 区切り線をホバー中のタブの左右に出さないよう、マウスの下のタブをパネルに知らせる (Task U-B。グループのタブの GroupBar と同じ形)
        AddHandler(MouseMoveEvent, new MouseEventHandler((_, e) => TrackTabHover(e.OriginalSource as DependencyObject, e.GetPosition(Surface))), handledEventsToo: true);
        MouseLeave += (_, _) => TrackTabHover(null);
        AddHandler(TabRowPanel.FramesChangedEvent, new RoutedEventHandler((_, _) => RetrackHoverAfterLayout()));
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        Scroller.ScrollChanged += (_, _) => _pendingScroll = null;
        Unloaded += (_, _) =>
        {
            CancelInProgress();
            Attach(null);
        };
        Loaded += (_, _) => Attach(DataContext as PaneViewModel);
    }

    public int MaxRows
    {
        get => (int)GetValue(MaxRowsProperty);
        private set => SetValue(MaxRowsProperty, value);
    }

    public double TabGap
    {
        get => (double)GetValue(TabGapProperty);
        private set => SetValue(TabGapProperty, value);
    }

    public Brush? TabSeparatorBrush => (Brush?)GetValue(TabSeparatorBrushProperty);

    /// <summary>「他 N ▾」のボタン (並べるパネルが見た目の子として持つ。押すとタブの一覧を開け閉めする)。</summary>
    public Button MoreButton { get; }

    /// <summary>
    /// タブの一覧を窓の重ね層に出す・閉じる代わりに呼ぶ (確認用。0.2.0 の Popup の頃からの場面が、開け閉めの知らせだけを数えるのに使う)。
    /// null なら本物の重ね層に出す (重ね層は窓の中なので、ハーネスの場面も本物を開いてよい)。
    /// </summary>
    internal Action<bool>? PopupOpenOverride { get; set; }

    /// <summary>タブの一覧の中身 (確認用)。</summary>
    internal TabOverflowList OverflowListControl => OverflowList;

    /// <summary>利用者の操作で一覧が閉じたあと、キーボードをペインの一覧へ戻す (PaneView が受ける)。付け替え・画面から外れたときの閉じでは出さない。</summary>
    public event EventHandler? FocusListRequested;

    /// <summary>
    /// <see cref="FocusListRequested"/> を出す代わりに呼ぶ (確認用。PaneView は本物のフォーカスを動かすので、確認用ハーネスは数えるだけにする)。
    /// </summary>
    internal Action? FocusListRequestOverride { get; set; }

    /// <summary>
    /// 窓が非アクティブのとき (非アクティブ化で一覧が閉じた): 窓の論理フォーカスだけをペインの一覧へ移すよう頼む (PaneView が受ける。本物のフォーカスは取らない)。
    /// </summary>
    public event EventHandler? FocusListLogicalRequested;

    /// <summary><see cref="FocusListLogicalRequested"/> を出す代わりに呼ぶ (確認用)。</summary>
    internal Action? FocusListLogicalRequestOverride { get; set; }

    public Brush? SelectedTabBackground => (Brush?)GetValue(SelectedTabBackgroundProperty);

    public Brush? SelectedTabBorder => (Brush?)GetValue(SelectedTabBorderProperty);

    /// <summary>
    /// タブを並べるパネル。テンプレートが作られる前は null。確認用。
    /// 控えたパネルが TabsHost の中に無くなったら (テンプレートや ItemsPanel の張り直しで作り直された。tabs-more-reparent) 探し直す。
    /// </summary>
    internal TabRowPanel? RowPanel => _rowPanel is { } panel && panel.IsDescendantOf(TabsHost)
        ? panel
        : _rowPanel = VisualTreeUtil.FindDescendant<TabRowPanel>(TabsHost);

    public static bool GetIsPressed(DependencyObject d) => (bool)d.GetValue(IsPressedProperty);

    public static void SetIsPressed(DependencyObject d, bool value) => d.SetValue(IsPressedProperty, value);

    /// <summary>ドラッグ中の挿入位置 (移動先の、移動前の並びでの位置)。ドラッグしていなければ -1。確認用。</summary>
    public int DropIndex => _dragging ? _dropIndex : -1;

    /// <summary>ドラッグ中か (しきい値を超えて始まり、まだ終わっていない)。確認用。</summary>
    internal bool IsDragging => _dragging;

    /// <summary>ドラッグ中に線を出しているタブバー (このタブバーか、別のペインのタブバー)。確認用。</summary>
    internal TabStrip? DropTarget => _dragging ? _dropStrip : null;

    /// <summary>このタブバーに挿入位置の線が出ているか。確認用。</summary>
    internal bool IsDropLineVisible => DropIndicator.Visibility == Visibility.Visible;

    /// <summary>
    /// マウスの下のタブ (<see cref="HitTabAt"/>: 要素 <paramref name="source"/> を含むタブか、<paramref name="inSurface"/> がタブとタブの間ならその半分の側のタブ) を、
    /// 並べるパネルのホバー中の項目にする (その左右に区切り線を出さない。間の上でもどちらかのタブがホバー中なので、タブからタブへ動かしても線がちらつかない)。
    /// 並べ替えのドラッグ中と、「他 N ▾」の一覧を開いている間は、ホバー中のタブを持たない (線を消すのは選択中のタブの左右だけ。Task U-B の決め)。
    /// MouseMove (処理済みも) と MouseLeave から呼ぶ。確認用ハーネスはマウスを動かさず、これを直接呼ぶ。
    /// </summary>
    /// <summary>
    /// 確認用ハーネスだけが設定する、今のマウスの位置 (Surface 基準。タブの列の外なら null) の差し込み口。null なら本物のマウスを読む
    /// (<see cref="RetrackHoverAfterLayout"/>)。製品のコードは設定しない。
    /// </summary>
    internal static Func<TabStrip, Point?>? PointerInSurfaceOverride { get; set; }

    /// <summary>
    /// 並べるパネルの配置で枠が変わったとき (<see cref="TabRowPanel.FramesChangedEvent"/>): 今のマウスの位置でホバー中のタブを取り直す (最終レビュー C の 6)。
    /// マウスを動かさずにタブを閉じると、ポインターの下へ詰まってきたタブの左右に線が残っていた (MouseMove が来るまで、ホバー中は閉じたタブのままだったため)。
    /// マウスが列の上に無ければホバー中のタブを外す。マウスの位置を読むだけで、マウスもフォーカスも動かさない。
    /// </summary>
    private void RetrackHoverAfterLayout()
    {
        Point? at = PointerInSurfaceOverride is { } read ? read(this) : IsMouseOver ? Mouse.GetPosition(Surface) : null;
        if (at is not { } p)
        {
            TrackTabHover(null);
            return;
        }
        TrackTabHover(Surface.InputHitTest(p) as DependencyObject ?? Surface, p);
    }

    internal void TrackTabHover(DependencyObject? source, Point? inSurface = null)
    {
        if (RowPanel is not { } panel)
        {
            return;
        }
        var item = _dragging || _list?.IsOpen == true || source is null ? null : HitTabAt(source, inSurface).Tab;
        if (!ReferenceEquals(panel.HoverItem, item))
        {
            panel.HoverItem = item;
        }
    }

    // ---- ViewModel の購読 (アクティブなタブを見える位置へ) ----

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 同じタブバーが別のペインを表示する (SplitGrid が表示をつなぎ替えた: 表示を残していない親タブへの切り替え、tabs.keptGroups = 1 の切り替え。
        // 残している親タブへの切り替えでは表示を隠すだけでここは来ない。そのときは OnIsVisibleChanged が同じ後始末をする) か、表示が外された (null):
        // 前のペインの途中の操作は取りやめる
        CancelInProgress();
        Attach(e.NewValue as PaneViewModel);
        // 前のペインのスクロール位置が残るので、新しいペインのアクティブなタブを見える位置へ (新しいコンテナーはまだ無いことがある)
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BringActiveIntoView);
    }

    /// <summary>
    /// 表示が見えなくなった・見えた (feedback-2 H02、設計書 3.3)。SplitGrid は残している親タブへの切り替えで表示を隠す・見せるだけで、
    /// <see cref="OnDataContextChanged"/> は来ない。見えなくなったら、中身のつなぎ替えと同じ後始末 (<see cref="CancelInProgress"/>) をする
    /// (隠れたタブバーにドラッグ・「他 N ▾」の一覧を残さない)。見えたら、行の上限 0 (スクロールあり) のときだけアクティブなタブを見える位置へ送る
    /// (隠れている間にアクティブなタブが変わっても、Collapsed の要素の BringIntoView は効かない。上限 1 以上では、アクティブなタブを最後の行へ回すのは
    /// TabRowPanel の Measure で、見せたときに走る)。
    /// 窓を閉じたとき (見えなくなる) と最初に出したとき (見える) にも来る: 閉じるときの取りやめは Unloaded と同じこと、出したときの送りは
    /// つないだときと同じことなので、どちらも害はない。
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            CancelInProgress();
        }
        else if (MaxRows == 0)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BringActiveIntoView);
        }
    }

    /// <summary>
    /// 今のペインに対して途中だった操作を取りやめる: 並べ替えのドラッグ、ホイールの端数と反映待ちの送り先、「他 N ▾」の一覧
    /// (利用者の操作ではないので、閉じてもフォーカスの依頼は出さない)。中身のつなぎ替え (<see cref="OnDataContextChanged"/>)・表示が見えなくなったとき
    /// (<see cref="OnIsVisibleChanged"/>)・外されたとき (Unloaded) に呼ぶ。中身ごとの状態 (購読・スクロールの位置) には触れない。
    /// </summary>
    private void CancelInProgress()
    {
        // 元の場所が無くなる (隠れる・外される・別のペインにつなぎ替わる): 写しは戻さずにすぐ消す
        EndDrag(DragEnd.Remove);
        CancelPaneDrag();
        TrackTabHover(null);
        _wheelAccum = 0;
        _pendingScroll = null;
        // 一覧が開いていれば、Dismiss の IsOpen = false を受ける OnListPropertyChanged が重ね層の一覧を 1 回だけ閉じる
        // (_list がある間はいつも購読している: Attach が _list を入れると同時に購読し、外すときに購読を外す。呼び出し側はどれも Attach の前に呼ぶ)
        _list?.Dismiss();
    }

    private void Attach(PaneViewModel? pane)
    {
        if (ReferenceEquals(_pane, pane))
        {
            return;
        }
        if (_pane is not null)
        {
            _pane.PropertyChanged -= OnPanePropertyChanged;
        }
        if (_list is not null)
        {
            // 前のペインの一覧は呼び出し側 (CancelInProgress) が閉じてある
            _list.PropertyChanged -= OnListPropertyChanged;
            _list.UserClosed -= OnListUserClosed;
        }
        _pane = pane;
        _list = pane?.TabList;
        OverflowList.DataContext = _list;
        if (_pane is not null)
        {
            _pane.PropertyChanged += OnPanePropertyChanged;
        }
        if (_list is not null)
        {
            _list.PropertyChanged += OnListPropertyChanged;
            _list.UserClosed += OnListUserClosed;
        }
        UpdateSelectedTabLook();
        ApplyTabSettings();
    }

    /// <summary>
    /// タブの設定 (<c>tabs.maxRows</c>、<c>tabs.separators</c>) を反映する (ペインをつないだとき、設定画面で変えたとき: <see cref="Services.SettingsApplier"/>。
    /// SettingsApplier は窓の見た目の木のタブバーを全部たどるので、表示を残して隠している親タブのタブバーにも届く)。
    /// 行の数: 1 以上ならパネルがその行数までに並べ、縦のスクロールバーは出さない (高さの上限も外す)。0 なら今までどおり 5 行まで見せて 6 行目からスクロールバー。
    /// 区切り線: オンなら間隔 9 と <c>Tnd.TabSeparator</c> の線、オフなら間隔 2 で線なし (Task U-B)。
    /// </summary>
    internal void ApplyTabSettings()
    {
        var separators = _pane?.Settings.Tabs.Separators ?? true;
        TabGap = TabSeparatorMath.Gap(separators);
        if (separators)
        {
            SetResourceReference(TabSeparatorBrushProperty, Services.ThemeService.TabSeparatorKey);
        }
        else
        {
            SetValue(TabSeparatorBrushProperty, null);
        }
        var rows = Math.Clamp(_pane?.Settings.Tabs.MaxRows ?? 0, 0, TndFinder.Core.Settings.TabSettings.MaxRowsLimit);
        MaxRows = rows;
        if (rows > 0)
        {
            Scroller.ScrollToVerticalOffset(0);
            Scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Scroller.MaxHeight = double.PositiveInfinity;
        }
        else
        {
            Scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Scroller.MaxHeight = UnlimitedMaxHeight;
            // 制限なし: 間が変わると行が組み直され、送ってあった位置ではアクティブなタブが見える 5 行の外へ出ることがある。並べ直したあとに見える位置へ (修正 W6)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BringActiveIntoView);
        }
        // 「他 N」が要るかどうかはタブの幅で決まる (アイコンの有無も)。並べ直させる
        RowPanel?.InvalidateMeasure();
    }

    // ---- タブの一覧 (「他 N ▾」) ----

    /// <summary>
    /// 「他 N ▾」: 一覧を開け閉めする。一覧が開いている間は重ね層の外側の面がボタンを覆うので、マウスでの押下は外側の押下として一覧を閉じるだけ
    /// (0.2.0 の Popup の「押した時点で開いていたら開き直さない」の控えは要らなくなった)。
    /// </summary>
    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (_list is null)
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.TabsOverflow);
        _list.ToggleCommand.Execute(null);
    }

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabOverflowListViewModel.IsOpen) && sender is TabOverflowListViewModel list)
        {
            SetPopupOpen(list.IsOpen);
        }
    }

    /// <summary>
    /// 一覧を窓の重ね層に出す・閉じる (幅は 320、ペインより広ければペインの幅。「他 N ▾」の下 +2 に右端をそろえる)。確認用の差し込み口があればそれだけを呼ぶ。
    /// 開いたら、配置のあと (Loaded) に絞り込みの入力へフォーカスを入れる (重ね層が直前に確かめる。入れ方は <see cref="TabOverflowList.FocusFilter"/> の差し込み口)。
    /// 窓に重ね層が無ければ (この窓の外で作ったタブバー) 開かずに閉じる。
    /// </summary>
    private void SetPopupOpen(bool open)
    {
        using var scope = UiScope.Enter(UiScopes.TabsOverflow);
        if (open)
        {
            // 一覧を開いている間はホバー中のタブを持たない (TrackTabHover。開いた時点のホバーも外す)
            TrackTabHover(null);
        }
        if (PopupOpenOverride is { } over)
        {
            over(open);
            return;
        }
        var host = OverlayHost.Find(this);
        if (!open)
        {
            host?.Close(OverflowList);
            return;
        }
        if (host is null)
        {
            _list?.Dismiss();
            return;
        }
        OverflowList.Width = Math.Max(0, Math.Min(ListWidth, ActualWidth));
        host.Show(OverflowList, MoreButton, OverlayAlign.BottomRight, ListGap, OnListOverlayClosed);
        if (host.IsShowing(OverflowList))
        {
            host.FocusContent(OverflowList, OverflowList.FocusFilter, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// 重ね層が一覧を閉じた。ViewModel がまだ開いているなら (層の側の理由)、利用者が窓の中で閉じた (外側の押下・Esc・タイトルバー・大きさの変更) なら
    /// 利用者の操作として閉じ (UserClosed → キーボードはペインの一覧へ)、ほか (非アクティブ化・基準が消えた・差し替え・窓を閉じる) はフォーカスを動かさずに閉じる。
    /// ViewModel が先に閉じていた (選んだ・Esc・付け替え) なら何もしない。
    /// </summary>
    private void OnListOverlayClosed(OverlayCloseReason reason)
    {
        if (_list is not { IsOpen: true } list)
        {
            return;
        }
        if (OverlayRules.IsUserDismiss(reason))
        {
            // UserClosed → OnListUserClosed が、この理由で戻し方を決める
            _closingReason = reason;
            try
            {
                list.Close();
            }
            finally
            {
                _closingReason = null;
            }
        }
        else
        {
            list.Dismiss();
            if (reason == OverlayCloseReason.WindowDeactivated)
            {
                // 非アクティブ化: 窓の論理フォーカスだけを一覧へ (戻ってきたときにキーが一覧に効く。修正 S4)
                ReturnFocusToList(reason);
            }
        }
    }

    /// <summary>重ね層が利用者の閉じで閉じたときの理由 (<see cref="OnListUserClosed"/> が読む)。持ち主の経路 (選んだ・中身の Esc) では null。</summary>
    private OverlayCloseReason? _closingReason;

    /// <summary>
    /// 一覧へキーボードを戻すよう頼む (重ね層が確かめと形を決める: <see cref="OverlayHost.ReturnFocus"/>)。本物は <see cref="FocusListRequested"/>、
    /// 窓が非アクティブのときは論理フォーカスだけの <see cref="FocusListLogicalRequested"/>。
    /// </summary>
    private void ReturnFocusToList(OverlayCloseReason? reason)
    {
        void Request()
        {
            if (FocusListRequestOverride is { } over)
            {
                over();
                return;
            }
            FocusListRequested?.Invoke(this, EventArgs.Empty);
        }
        void RequestLogical()
        {
            if (FocusListLogicalRequestOverride is { } over)
            {
                over();
                return;
            }
            FocusListLogicalRequested?.Invoke(this, EventArgs.Empty);
        }
        if (OverlayHost.Find(this) is { } host)
        {
            host.ReturnFocus(this, OverflowList, reason, Request, RequestLogical);
        }
        else
        {
            Request();
        }
    }

    /// <summary>
    /// 一覧の中からキーボードのフォーカスが、中身の外の生きた要素 (下のペインの一覧など) へ移った: 閉じる (フォーカスは移った先のまま。「＋」の名前の欄と同じ規則。
    /// Task 2 の修正 S3)。開いたまま残ると、外側の面が覆ったまま、キーは下の要素へ行く。中身の中 (絞り込み欄 ↔ 行) の移動、絞り込み欄の編集のメニュー (貼り付けなど。<see cref="OverlayHost.IsOwnedByContent"/>、修正 S14)、行き先が無い・窓そのもの、では閉じない。
    /// 日本語入力の変換中・候補の窓では WPF のキーボードのフォーカスは動かない、が前提 (実機は要手動確認)。
    /// </summary>
    private void OnOverflowListLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_list is not { IsOpen: true } list || e.NewFocus is not DependencyObject to || to is Window || OverlayHost.IsOwnedByContent(to, OverflowList))
        {
            return;
        }
        if (to is Visual v && PresentationSource.FromVisual(v) is null)
        {
            // 外れた要素 (生きていない)
            return;
        }
        list.Dismiss();
    }

    /// <summary>
    /// 利用者の操作で一覧が閉じた: キーボードをペインの一覧へ戻すよう頼む (付け替え・画面から外れたときの閉じでは来ない)。
    /// 頼む前に重ね層が確かめる (<see cref="OverlayHost.ReturnFocus"/>: タブバーが見えている・フォーカスがよそへ移っていない・マウスのボタンが離れている)。
    /// </summary>
    private void OnListUserClosed(object? sender, EventArgs e) => ReturnFocusToList(_closingReason);

    private void OnPanePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PaneViewModel.ActiveTab))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, BringActiveIntoView);
        }
        else if (e.PropertyName == nameof(PaneViewModel.IsActive))
        {
            UpdateSelectedTabLook();
        }
        else if (e.PropertyName == nameof(PaneViewModel.ShowsSwapGrip) && _pane is { ShowsSwapGrip: false })
        {
            // 見えているペインが 1 つになった・スポットライトに入った: ペインのドラッグをやめる (設計書 2026-12-02 の 6.5)
            CancelPaneDrag();
        }
    }

    /// <summary>選択中のタブの背景と枠を、ペインの状態 (アクティブかどうか) に合わせる (設計 5.6 の表)。</summary>
    private void UpdateSelectedTabLook()
    {
        var active = _pane?.IsActive == true;
        SetResourceReference(SelectedTabBackgroundProperty, active ? Services.ThemeService.AccentTintKey : Services.ThemeService.SubtleKey);
        SetResourceReference(SelectedTabBorderProperty, active ? Services.ThemeService.AccentRingKey : Services.ThemeService.InactiveSelectionRingKey);
    }

    private void BringActiveIntoView()
    {
        if (_pane?.ActiveTab is { } tab && RootOf(TabsHost.ItemContainerGenerator.ContainerFromItem(tab)) is { } root)
        {
            root.BringIntoView();
        }
    }

    // ---- 左ボタン: アクティブ化・押下・並べ替え ----

    private void OnPreviewLeftDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        LeftDownCore(source, e.GetPosition(Surface), e.GetPosition(this));
        // ペインのドラッグ (つかむ印か余白。タブの押下とは重ならない)。処理済みにしない (余白のダブルクリック・中クリックは今までどおり)
        PaneDragDownCore(source, e.GetPosition(Surface), e.GetPosition(this));
    }

    /// <summary>
    /// 左ボタンの押下 (<see cref="OnPreviewLeftDown"/>): 当たったタブ (<see cref="HitTabAt"/>。タブとタブの間はその半分の側のタブ) を押下中にして、すぐアクティブにする
    /// (ドラッグはこの押下から始まる)。確認用ハーネスは、マウスを動かさずに点を渡してこれを呼ぶ。
    /// </summary>
    internal void LeftDownCore(DependencyObject? source, Point inSurface, Point inStrip)
    {
        var (tab, root) = HitSwitchTab(source, inSurface);
        if (_pane is null || tab is null || root is null)
        {
            return;
        }
        ClearPress();
        _pressTab = tab;
        _pressRoot = root;
        _pressPoint = inStrip;
        SetIsPressed(root, true);
        // 押した瞬間に切り替える (離すまで待たない)
        _pane.ActivateTab(tab);
    }

    /// <summary>
    /// 左ボタンの押下が「タブを切り替える押下」に当たるなら、そのタブと枠。ボタン・「他 N ▾」の一覧の中・タブの無い所は (null, null)。
    /// <see cref="LeftDownCore"/> と、ペインの押下 (PaneView。この押下ではペインのアクティブ化を飛ばして、ActivateTab に任せる) が同じ判定を使う。
    /// タブと枠の両方がそろったときだけ返す (片方だけだと、ペインはアクティブ化を飛ばし、タブバーは切り替えずに戻るので、押したペインがアクティブにならない)。
    /// </summary>
    internal (TabViewModel? Tab, FrameworkElement? Root) HitSwitchTab(DependencyObject? source, Point inSurface)
    {
        if (_pane is null || IsInsideButton(source) || IsInOverflowList(source))
        {
            return (null, null);
        }
        var (tab, root) = HitTabAt(source, inSurface);
        return tab is null || root is null ? (null, null) : (tab, root);
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        // ペインのドラッグの移動は、押した時から窓のトンネルの知らせで受ける (TabStrip.PaneDrag.cs の OnPaneWindowMouseMove)。ここでは扱わない
        if (_pressTab is null)
        {
            return;
        }
        var window = _dragWindow ?? Window.GetWindow(this);
        if (MoveCore(e.LeftButton == MouseButtonState.Pressed, e.GetPosition(this), window is null ? null : e.GetPosition(window)))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// マウスの移動 (<see cref="OnPreviewMouseMove"/>): 押したままで、押した点からしきい値 (<see cref="SystemParameters.MinimumHorizontalDragDistance"/> /
    /// <see cref="SystemParameters.MinimumVerticalDragDistance"/>) を超えたらドラッグを始め、ドラッグ中なら <see cref="DragTo"/>。
    /// <paramref name="inStrip"/> はこのタブバー基準、<paramref name="inWindow"/> は窓基準。処理した (ドラッグ中) なら true。
    /// 確認用ハーネスは、マウスを動かさずに点を渡してこれを呼ぶ (しきい値の手前では何も出ないことの確かめ)。
    /// </summary>
    internal bool MoveCore(bool leftPressed, Point inStrip, Point? inWindow)
    {
        if (_pressTab is null)
        {
            return false;
        }
        if (!leftPressed)
        {
            // 離したのを取りこぼした (ウィンドウの外で離したなど)
            CancelDrag();
            return false;
        }
        if (!_dragging)
        {
            if (Math.Abs(inStrip.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(inStrip.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return false;
            }
            StartDrag();
            if (!_dragging)
            {
                // 取り込めずにドラッグにならなかった (押下ごと外れた): この移動は処理していない (知らせを呑まない)
                return false;
            }
        }
        if (_dragWindow is not null && inWindow is { } p)
        {
            DragTo(p);
        }
        return true;
    }

    private void OnPreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        // ペインのドラッグの離しは、押した時から窓のトンネルの知らせで受ける (TabStrip.PaneDrag.cs の OnPaneWindowLeftUp)。ここでは扱わない
        if (_pressTab is null)
        {
            return;
        }
        if (LeftUpCore(_dragWindow is { } window ? e.GetPosition(window) : null))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 左ボタンを離した (<see cref="OnPreviewLeftUp"/>): ドラッグ中なら離した位置 (窓基準) で <see cref="DropAt"/>、そうでなければ押下を外すだけ (クリック)。
    /// ドラッグ中だったら true。確認用ハーネスは点を渡してこれを呼ぶ。
    /// </summary>
    internal bool LeftUpCore(Point? inWindow)
    {
        if (_pressTab is null)
        {
            return false;
        }
        var wasDragging = _dragging;
        if (_dragWindow is not null && inWindow is { } p)
        {
            DropAt(p);
        }
        else
        {
            CancelDrag();
        }
        return wasDragging;
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e) => OnLostCaptureCore();

    /// <summary>
    /// マウスの取り込みを失った (窓が非アクティブになった、ほかが取り込んだ。<see cref="OnLostMouseCapture"/>): ドラッグ中なら取りやめ (写しは元の場所へ戻る)。
    /// 自分で放したとき (後始末の中) は、ドラッグの状態を先に下ろしてあるので何もしない。記録だけの差し込み口では本物の知らせが来ないので、確認用ハーネスはこれを直接呼ぶ。
    /// </summary>
    internal void OnLostCaptureCore()
    {
        if (_dragging)
        {
            CancelDrag();
        }
        // ペインのドラッグも同じ入口でやめる (自分で放したときは、状態を先に下ろしてあるので何もしない)
        CancelPaneDrag();
    }

    private void OnDragKeyDown(object sender, KeyEventArgs e)
    {
        if (_dragging && e.Key == Key.Escape)
        {
            CancelDrag();
            e.Handled = true;
        }
    }

    /// <summary>
    /// ドラッグを始める (しきい値を超えた。<see cref="MoveCore"/>)。押下の見た目を外し、窓の Esc を受け、マウスを取り込む (<see cref="Services.MouseCaptureSeam"/> を通す)。
    /// 確認用ハーネスは押下 (<see cref="LeftDownCore"/>) のあとにこれを直接呼ぶ。押下が無ければ何もしない。
    /// </summary>
    internal void StartDrag()
    {
        if (_pressTab is null || _dragging)
        {
            return;
        }
        if (_pressRoot is not null)
        {
            SetIsPressed(_pressRoot, false);
        }
        _dragging = true;
        s_dragStrip = this;
        // ドラッグ中はホバー中のタブを持たない (TrackTabHover)
        TrackTabHover(null);
        _dragWindow = Window.GetWindow(this);
        if (_dragWindow is not null)
        {
            _dragWindow.PreviewKeyDown += OnDragKeyDown;
        }
        _captured = Services.MouseCaptureSeam.Capture(this);
        if (!_captured)
        {
            // 取り込めなかった (窓が非アクティブ・見えていない): 離したのがこのタブバーへ届かないので、ドラッグにしない。
            // 写しも薄さも出さずに、同じ後始末で押下ごと外す (ドラッグは始まらなかった扱い)
            EndDrag(DragEnd.Remove);
            return;
        }
        Lift();
    }

    /// <summary>
    /// 持ち上げる表示 (0.2.3 Task 11、設計書 5.3 の 1・2): つかんだタブの写しを窓の重ね層に出し (写しは先に、つかんだ見た目のまま写す)、
    /// つかんだタブを「枠だけ」にし、つかんだタブの親タブの見えるペイン (<see cref="GroupViewModel.Panes"/>) を薄くする (ハイコントラストでは薄くしない)。
    /// 薄くしたペインは控えておき、後始末 (<see cref="EndDrag"/>) は今見えているペインではなく控えたペインを戻す (途中で分割が変わっても残さない)。
    /// 分割の変更・親タブの切り替え・ペインの増減を見張り、来たらドラッグを取りやめる。
    /// </summary>
    private void Lift()
    {
        if (_pressTab is not { } tab || _pane is not { } pane)
        {
            return;
        }
        _lift = DragLiftLayer.Find(this);
        if (_lift is not null && _pressRoot is { } root)
        {
            _lift.Begin(root, TranslatePoint(_pressPoint, root));
            _liftGeneration = _lift.Generation;
        }
        _dragSource = tab;
        tab.IsDragSource = true;
        _dragGroup = pane.Group;
        if (_dragGroup is { } group)
        {
            if (!Services.ThemeService.HighContrastInEffect)
            {
                foreach (var p in group.Panes)
                {
                    p.TabDragDim = true;
                    _dimmed.Add(p);
                }
            }
            group.PropertyChanged += OnDragGroupChanged;
            group.Panes.CollectionChanged += OnDragPanesChanged;
        }
    }

    /// <summary>ドラッグ中に、つかんだタブの親タブの分割が変わった・親タブがアクティブでなくなった: 取りやめ (写しは残さない)。</summary>
    private void OnDragGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GroupViewModel.Layout) or nameof(GroupViewModel.IsActive) or null)
        {
            EndDrag(DragEnd.Remove);
        }
    }

    /// <summary>ドラッグ中に、親タブの見えるペインが増えた・減った・入れ替わった: 取りやめ (写しは残さない)。</summary>
    private void OnDragPanesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => EndDrag(DragEnd.Remove);

    /// <summary>
    /// ドラッグ中のカーソルの位置 (窓の左上基準) を区画に分け (<see cref="ClassifyDrop"/>)、区画で決まること (<see cref="TabDropRules.ActionFor"/>) の印を出す
    /// (0.2.3 Task 12、設計書 5.3 の 3・5): 帯の上 (自分・相手。上下の余白を含む) なら、その帯に挿入位置の線 (行は上下の端の行に収める)。
    /// 相手のペインの帯以外の所なら、線を消してそのペインの枠 (<see cref="PaneViewModel.IsTabDropTarget"/>)。ほか (自分の一覧・ペインでない所・窓の外) は線も枠も消す。
    /// 離したとき (<see cref="DropAt"/>) は、同じ点でこれを呼んでから、ここで出した印のとおりにする (見えている印と起きることが食い違わない)。
    /// </summary>
    internal void DragTo(Point inWindow)
    {
        if (_pane is null || _pressTab is null || _dragWindow is null)
        {
            return;
        }
        if (!_pane.Tabs.Contains(_pressTab))
        {
            // ドラッグ中にタブが閉じられた (キー操作など): 線を出さずにやめる (離したときに消えたタブを動かそうとしない。写しは戻す先も無いので消す)
            EndDrag(DragEnd.Remove);
            return;
        }
        // 写しはポインターに 1 対 1 で付く (位置の変形だけ。配置の計算はやり直さない)
        _lift?.MoveTo(inWindow);
        var (zone, strip, pane) = ClassifyDrop(_dragWindow, inWindow);
        var action = TabDropRules.ActionFor(zone);
        var target = action == TabDropAction.MoveToLine ? strip : null;
        if (!ReferenceEquals(target, _dropStrip))
        {
            _dropStrip?.HideDropLine();
            _dropStrip = null;
        }
        _dropIndex = -1;
        // 枠は線と同時に出さない (帯の上へ出たら消える)。別のペインへ移ったら前のペインの枠を下ろしてから立てる
        if (action == TabDropAction.MoveToEndOfPane)
        {
            SetDropPane(pane, strip);
        }
        else
        {
            SetDropPane(null, null);
        }
        if (target is null)
        {
            return;
        }
        var index = target.ShowDropLine(_dragWindow.TranslatePoint(inWindow, target.Surface), _pressTab.IsPinned);
        if (index >= 0)
        {
            _dropStrip = target;
            _dropIndex = index;
        }
    }

    /// <summary>
    /// 離した位置 (窓の左上基準) で確定する。まず同じ点で <see cref="DragTo"/> を呼び、出た印のとおりにする: 線なら線の位置へ (自分のペインなら並べ替え、
    /// 同じグループの別のペインならそのペインのその位置へ移す)、枠ならそのペインの末尾へ移す (2 引数の <see cref="PaneViewModel.MoveTabToPane(TabViewModel, PaneViewModel)"/>:
    /// ピン留めはピン留めの範囲の末尾。押したタブはアクティブなので、移った先でもアクティブ)。どちらでもなければ取りやめ (写しは元の場所へ戻る)。
    /// どの場合も線と枠は後始末 (<see cref="EndDrag"/>) が消す。
    /// </summary>
    internal void DropAt(Point inWindow)
    {
        if (_pressTab is null)
        {
            return;
        }
        var tab = _pressTab;
        var wasDragging = _dragging;
        if (wasDragging)
        {
            DragTo(inWindow);
        }
        var targetStrip = _dropStrip;
        var target = targetStrip?._pane;
        var index = _dropIndex;
        var endPane = _dropPane;
        var endStrip = _dropPaneStrip;
        var toLine = wasDragging && index >= 0 && target is not null && _pane is not null;
        var toEnd = wasDragging && !toLine && endPane is not null && endStrip is not null && _pane is not null && !ReferenceEquals(endPane, _pane);
        var drops = toLine || toEnd;
        // 落とすなら写しは後で落ちる先へ動かす (後始末は写しだけを残し、つかんだタブを枠だけから戻す終わりを写しに預ける)。落とさないなら元の場所へ戻す
        var lift = EndDrag(drops ? DragEnd.Drop : DragEnd.Return);
        try
        {
            if (!drops || _pane is not { } from)
            {
                return;
            }
            TabStrip settleOn;
            if (toEnd)
            {
                from.MoveTabToPane(tab, endPane!);
                settleOn = endStrip!;
            }
            else if (ReferenceEquals(target, from))
            {
                from.MoveTab(tab, index);
                settleOn = targetStrip!;
            }
            else
            {
                from.MoveTabToPane(tab, target!, index);
                settleOn = targetStrip!;
            }
            if (lift is not null)
            {
                SettleLift(lift, settleOn, tab);
                // 写しの始末は SettleLift へ渡した
                lift = null;
            }
        }
        finally
        {
            // 移動が投げた・途中で戻った: 写しを残さない (預けた終わりがつかんだタブを枠だけから戻す)
            lift?.Clear();
        }
    }

    /// <summary>
    /// 落としたタブの写しを、動いた先の本物のタブの位置へ落ち着かせる (設計書 5.3 の 4)。動きなしなら同期で消す。
    /// 動きありなら、並びが変わった後の配置を待ってから (Loaded) 本物のタブの左上を引いて動かす。待つ間に次のドラッグが写しを替えていたら何もしない
    /// (新しい Begin が前の写しを消し、預けた終わりを呼んである)。本物のタブが見つからなければ写しを消す (預けた終わりが呼ばれる)。
    /// </summary>
    private static void SettleLift(DragLiftLayer lift, TabStrip strip, TabViewModel tab)
    {
        if (!DragLiftLayer.MotionEnabled())
        {
            lift.Settle(default, static () => { });
            return;
        }
        var generation = lift.Generation;
        strip.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (lift.Generation != generation || !lift.IsActive)
            {
                return;
            }
            // 移った後の本物のタブ (末尾へ移したときは、そのペインの最後のタブの右 = タブの今の位置)。行の数の上限で隠れていれば「他 N ▾」の位置
            var root = RootOf(strip.TabsHost.ItemContainerGenerator.ContainerFromItem(tab));
            FrameworkElement? at = root is { IsVisible: true } ? root : strip.MoreButton.IsVisible ? strip.MoreButton : null;
            if (at is null || Window.GetWindow(at) is not { } window)
            {
                lift.Clear();
                return;
            }
            lift.Settle(at.TranslatePoint(new Point(0, 0), window), static () => { });
        });
    }

    /// <summary>ドラッグの終わり方 (<see cref="EndDrag"/>): 写しをどうするか。</summary>
    private enum DragEnd
    {
        /// <summary>取りやめ (Esc・取り込みの喪失・落とす先が無い): 写しは元の場所へ戻る (動きなしなら消える)。</summary>
        Return,

        /// <summary>落とした: 写しは呼び出し側が落ちる先へ動かす (<see cref="SettleLift"/>)。</summary>
        Drop,

        /// <summary>元の場所が無くなる取りやめ (隠れた・外された・中身のつなぎ替え・分割の変更・親タブの切り替え・タブが閉じた): 写しはすぐ消す。</summary>
        Remove,
    }

    /// <summary>ドラッグをやめる (Esc・取り込みを失った・離した。<see cref="DragEnd.Return"/>)。タブは動かさない。後始末は <see cref="EndDrag"/>。</summary>
    internal void CancelDrag() => EndDrag(DragEnd.Return);

    /// <summary>
    /// ドラッグの後始末 (どの出口もここを通す。2 回呼んでもよい): 自分と相手のタブバーの線と、立てたペインの枠 (<see cref="PaneViewModel.IsTabDropTarget"/>) を消し、窓の Esc の購読と親タブの見張りを外し、
    /// 始めに薄くしたペイン (控え) を全部戻し、つかんだ印を下ろし、押下を外し、取り込んでいれば差し込み口で放す (放す前にドラッグの状態を下ろすので、
    /// 本物の取り込みの喪失の知らせが来ても何もしない)。写しは <paramref name="how"/> のとおり: 戻す・すぐ消す・<see cref="DragEnd.Drop"/> なら残して返す。
    /// </summary>
    private DragLiftLayer? EndDrag(DragEnd how)
    {
        _dragging = false;
        if (ReferenceEquals(s_dragStrip, this))
        {
            s_dragStrip = null;
        }
        _dropIndex = -1;
        HideDropLine();
        _dropStrip?.HideDropLine();
        _dropStrip = null;
        // 枠は立てたペインで下ろす (今見えているペインを探さない。途中で分割が変わって隠れたペインにも残さない)
        SetDropPane(null, null);
        if (_dragWindow is not null)
        {
            _dragWindow.PreviewKeyDown -= OnDragKeyDown;
            _dragWindow = null;
        }
        if (_dragGroup is { } group)
        {
            _dragGroup = null;
            group.PropertyChanged -= OnDragGroupChanged;
            group.Panes.CollectionChanged -= OnDragPanesChanged;
        }
        foreach (var pane in _dimmed)
        {
            pane.TabDragDim = false;
        }
        _dimmed.Clear();
        var source = _dragSource;
        _dragSource = null;
        ClearPress();
        if (_captured)
        {
            _captured = false;
            Services.MouseCaptureSeam.Release(this);
        }
        var lift = _lift;
        _lift = null;
        // 写しがこのドラッグの物で、まだ出ているときだけ写しに任せる (別のドラッグの Begin が替えていれば、前の写しの終わりはもう呼ばれている)
        if (lift is null || lift.Generation != _liftGeneration || !lift.IsActive || how == DragEnd.Remove)
        {
            if (lift is not null && lift.Generation == _liftGeneration)
            {
                lift.Clear();
            }
            EndSource(source);
            return null;
        }
        // つかんだタブは、写しが落ち着く (戻る) まで枠だけのまま (設計書 5.3 の 4: 写しが消えてから本物のタブが出る)。
        // 終わりは写しが消えるときにちょうど 1 回呼ばれる (落ち着いた・戻った・次の Begin・Clear・層が外れた)
        void Done() => EndSource(source);
        if (how == DragEnd.Return)
        {
            lift.Return(Done);
            return null;
        }
        lift.Land(Done);
        return lift;
    }

    /// <summary>つかんだ印を下ろす (タブがもう閉じた・別のペインへ移った後でも、印を下ろすだけなので害はない)。</summary>
    private static void EndSource(TabViewModel? source)
    {
        if (source is not null)
        {
            source.IsDragSource = false;
        }
    }

    /// <summary>
    /// 窓の左上基準の点 <paramref name="inWindow"/> の区画 (0.2.3 Task 12、設計書 5.3 の 5)。<see cref="DragTo"/> (印を出す) と <see cref="DropAt"/> (同じ点で DragTo を呼ぶ) が
    /// 使う唯一の判定。返すのは区画と、その区画のタブバーとペイン (帯なら線を出す帯、相手の一覧なら枠を出すペインとそのタブバー、自分の一覧なら自分)。
    /// 1. 窓の根の外 → <see cref="TabDropZone.OutsideWindow"/>。
    /// 2. 帯: 自分のタブバーと、同じ親タブのほかの見えるペインのタブバーのうち、点がそのペインの横の幅の中にあり、縦が帯の上下 <see cref="Core.Theme.DesignTokens.DragBandMargin"/> までに
    ///    入る物 (<see cref="TabDropRules.InBand"/>)。いくつも入れば、帯までの縦の距離が一番近い物、同じなら自分 (<see cref="TabDropRules.PickBand"/>。自分を先頭に置く)。
    /// 3. 帯でなければ、窓へのヒット テストで当たった要素の祖先の <see cref="PaneView"/>: 自分のペイン → <see cref="TabDropZone.OwnPaneBody"/>、同じ親タブのほかのペイン → <see cref="TabDropZone.OtherPaneBody"/>。
    ///    どのペインでもない (タイトルバー・サイドバーなど) → <see cref="TabDropZone.Elsewhere"/>。
    /// キャプチャ中なので Mouse.DirectlyOver ではなく窓へのヒット テストで探す (写し・枠は当たりを取らない)。非表示のペインと、ほかの親タブのペイン (隠れている) は対象にならない。
    /// </summary>
    private (TabDropZone Zone, TabStrip? Strip, PaneViewModel? Pane) ClassifyDrop(Window window, Point inWindow)
    {
        var root = VisualTreeHelper.GetChildrenCount(window) > 0 ? VisualTreeHelper.GetChild(window, 0) as UIElement : null;
        if (root is null || _pane is not { } mine || !new Rect(root.RenderSize).Contains(inWindow))
        {
            return (TabDropZone.OutsideWindow, null, null);
        }
        var others = mine.OtherPanes;
        var candidates = new List<(TabStrip Strip, PaneViewModel Pane)> { (this, mine) };
        foreach (var view in PeerPaneViews())
        {
            if (view.DataContext is PaneViewModel p && !ReferenceEquals(p, mine) && others.Contains(p) && view.TabBar is { IsVisible: true } strip)
            {
                candidates.Add((strip, p));
            }
        }
        var bands = new List<(double Top, double Bottom)>();
        var inReach = new List<(TabStrip Strip, PaneViewModel Pane)>();
        foreach (var c in candidates)
        {
            if (!c.Strip.IsVisible || !window.IsAncestorOf(c.Strip))
            {
                continue;
            }
            // 横は、その帯のペインの幅の中だけ (帯は縦にだけ広げる)
            FrameworkElement host = FindPaneView(c.Strip) is { } pv ? pv : c.Strip;
            var span = host.TransformToAncestor(window).TransformBounds(new Rect(host.RenderSize));
            if (inWindow.X < span.Left || inWindow.X > span.Right)
            {
                continue;
            }
            var box = c.Strip.TransformToAncestor(window).TransformBounds(new Rect(c.Strip.RenderSize));
            bands.Add((box.Top, box.Bottom));
            inReach.Add(c);
        }
        var k = TabDropRules.PickBand(bands, inWindow.Y);
        if (k >= 0)
        {
            var (strip, pane) = inReach[k];
            return (ReferenceEquals(strip, this) ? TabDropZone.OwnStrip : TabDropZone.OtherStrip, strip, pane);
        }
        for (DependencyObject? d = HitVisible(window, inWindow); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is PaneView { DataContext: PaneViewModel p } view)
            {
                if (ReferenceEquals(p, mine))
                {
                    return (TabDropZone.OwnPaneBody, this, mine);
                }
                return others.Contains(p) && view.TabBar is { IsVisible: true } strip
                    ? (TabDropZone.OtherPaneBody, strip, p)
                    : (TabDropZone.Elsewhere, null, null);
            }
        }
        return (TabDropZone.Elsewhere, null, null);
    }

    /// <summary>
    /// 窓の点に見えている要素 (無ければ null)。<see cref="VisualTreeHelper.HitTest(Visual, Point)"/> は Visibility と IsHitTestVisible を見ないので、
    /// 隠れた要素 (表示を残して隠している別の親タブのペインの表示。同じセルに重なっている) と当たりを取らない要素は、子ごと飛ばす。
    /// 0.2.3 Task 12 で見つけた: 親タブを切り替えて戻ったあと、相手のペインの一覧の上の点が、隠れた別の親タブのペインの表示に当たっていた
    /// (それまでの判定では、そこは「自分のタブバー」扱いになり、自分の帯の並べ替えになっていた)。
    /// </summary>
    private static DependencyObject? HitVisible(Visual window, Point inWindow)
    {
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(window,
            d => d is UIElement { IsVisible: false } or UIElement { IsHitTestVisible: false }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren
                : HitTestFilterBehavior.Continue,
            r =>
            {
                hit = r.VisualHit;
                return HitTestResultBehavior.Stop;
            },
            new PointHitTestParameters(inWindow));
        return hit;
    }

    /// <summary>このタブバーを含むペインの表示 (無ければ null)。</summary>
    private static PaneView? FindPaneView(DependencyObject from)
    {
        for (var d = VisualTreeHelper.GetParent(from); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is PaneView view)
            {
                return view;
            }
        }
        return null;
    }

    /// <summary>
    /// このタブバーのペインと同じ並べ方の入れ物 (<see cref="SplitGrid"/>) の、見えているペインの表示 (自分を含む)。窓の見た目の木を全部たどらない
    /// (一覧の行まで含むので、動かすたびにたどるには重い)。SplitGrid の子はペインごとの ContentPresenter → PaneView と、分割線のつかみ。
    /// </summary>
    private IEnumerable<PaneView> PeerPaneViews()
    {
        var d = VisualTreeHelper.GetParent(this);
        while (d is not null and not SplitGrid)
        {
            d = VisualTreeHelper.GetParent(d);
        }
        if (d is not SplitGrid grid)
        {
            yield break;
        }
        foreach (UIElement child in grid.Children)
        {
            if (child.IsVisible && VisualTreeUtil.FindDescendant<PaneView>(child) is { } view)
            {
                yield return view;
            }
        }
    }

    /// <summary>
    /// 枠を出すペインを替える (<see cref="PaneViewModel.IsTabDropTarget"/>): 前のペインで下ろしてから、新しいペインで立てる (2 つに立てない)。null で下ろすだけ。
    /// <paramref name="strip"/> はそのペインのタブバー (離したときに写しを落ち着かせる先)。
    /// </summary>
    private void SetDropPane(PaneViewModel? pane, TabStrip? strip)
    {
        _dropPaneStrip = pane is null ? null : strip;
        if (ReferenceEquals(pane, _dropPane))
        {
            return;
        }
        if (_dropPane is { } previous)
        {
            _dropPane = null;
            previous.IsTabDropTarget = false;
        }
        if (pane is not null)
        {
            _dropPane = pane;
            pane.IsTabDropTarget = true;
        }
    }

    private void ClearPress()
    {
        if (_pressRoot is not null)
        {
            SetIsPressed(_pressRoot, false);
        }
        _pressRoot = null;
        _pressTab = null;
    }

    /// <summary>
    /// このタブバーへタブを落とすときの挿入位置を、位置 p (このタブバーの Surface 基準) から決めて線を出す。
    /// ピン留めの範囲を崩す位置には出さない (このペインの並びで <see cref="WorkspaceService.ClampMoveIndex(bool, int, int, int)"/>。
    /// PaneViewModel.MoveTab / MoveTabToPane と同じ丸め)。挿入位置を返す。タブの枠が取れなければ線を消して -1。
    /// 別のペインのタブバーからも呼ばれる (ドラッグ元は自分のタブバーのまま)。
    /// </summary>
    internal int ShowDropLine(Point p, bool pinnedTab)
    {
        var (rects, real) = _pane is null ? (Array.Empty<Rect>(), Array.Empty<int>()) : VisibleTabRects();
        if (_pane is null || rects.Count == 0)
        {
            HideDropLine();
            return -1;
        }
        // 落とす位置は表示しているタブの間だけ (行の数の上限で隠れたタブの間には出さない)。表示の位置を本当の並びの位置へ:
        // あるタブの前 = そのタブの本当の位置、表示の最後のタブの後ろ = そのタブの本当の位置の次 (コレクションの末尾ではない)。
        // 表示の最後へ回したアクティブなタブ (前の表示のタブと本当の位置が続いていない) の前は、見た目どおり「前の表示のタブの後ろ」にする
        // (そのタブの本当の位置の前に入れると、隠れたタブの後ろに入り、別のタブをアクティブにすると隠れてしまう)
        var hit = TabDropMath.Hit(rects, p);
        var hitReal = hit.Index >= real.Count ? real[^1] + 1
            : hit.Index > 0 && real[hit.Index] != real[hit.Index - 1] + 1 ? real[hit.Index - 1] + 1
            : real[hit.Index];
        var pinned = _pane.Tabs.Count(t => t.IsPinned);
        var index = WorkspaceService.ClampMoveIndex(pinnedTab, pinned, _pane.Tabs.Count, hitReal);

        // 線は隙間の中央: 隙間はこのタブバーのタブの間隔 (tabs.separators で 9 か 2。並べるパネルの ItemGap と同じ値)
        var gap = TabGap;
        double x, top, height;
        if (index == hitReal)
        {
            (x, top, height) = TabDropMath.IndicatorAt(rects, hit.Anchor, hit.After, gap);
        }
        else if (IndexIn(real, index) is var before and >= 0)
        {
            // ピン留めの範囲に丸めた: 丸めた位置のタブの前
            (x, top, height) = TabDropMath.IndicatorFor(rects, before, gap);
        }
        else if (IndexIn(real, index - 1) is var after and >= 0)
        {
            (x, top, height) = TabDropMath.IndicatorAt(rects, after, true, gap);
        }
        else
        {
            // 丸めた位置の両側が隠れている: 落とせる場所を示せないので、落とさない
            HideDropLine();
            return -1;
        }
        // 線を描く面 (Surface。ScrollViewer の中身で、外は切り取られる) の中に収める: 左は行の先頭の前、右は行がちょうど埋まったときの行の末尾
        // (タブには右の余白が無いので、行の末尾の線は面の右端の外へ出ることがある。Task U-B の修正 W1)
        var maxLeft = Math.Max(0, Surface.ActualWidth - DropIndicator.Width);
        var left = Math.Clamp(x, 0, maxLeft);
        Canvas.SetLeft(DropIndicator, left);
        Canvas.SetTop(DropIndicator, top);
        DropIndicator.Height = height;
        DropIndicator.Visibility = Visibility.Visible;
        // 同じ線を持ち上げの層にも出す (写しより上。この帯の線は層の下にあり、写しに隠れる。0.2.3 最終の直し F1)
        _lineLayer ??= DragLiftLayer.Find(this);
        if (_lineLayer is not null && Window.GetWindow(this) is { } window)
        {
            _lineLayer.ShowDropLine(this, new Rect(DropLayer.TranslatePoint(new Point(left, top), window), new Size(DropIndicator.Width, height)));
        }
        return index;
    }

    // 線を出した持ち上げの層 (消すときに同じ層で消す。帯が窓から外れたあとでも探し直さない)
    private DragLiftLayer? _lineLayer;

    private static int IndexIn(IReadOnlyList<int> list, int value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>このタブバーの挿入位置の線を消す (持ち上げの層に出した同じ線も)。</summary>
    internal void HideDropLine()
    {
        DropIndicator.Visibility = Visibility.Collapsed;
        _lineLayer?.HideDropLine(this);
        _lineLayer = null;
    }

    /// <summary>
    /// 表示しているタブの見た目の枠 (余白を除く。Surface 基準) と、その本当の並び (Tabs) での位置。並びは表示の順 (行の数の上限で
    /// アクティブなタブを最後に回したときはその順)。上限が無ければ <see cref="TabRects"/> と同じ枠と 0, 1, 2…。
    /// </summary>
    internal (IReadOnlyList<Rect> Rects, IReadOnlyList<int> RealIndices) VisibleTabRects()
    {
        if (RowPanel is not { } panel)
        {
            return (Array.Empty<Rect>(), Array.Empty<int>());
        }
        var rects = new List<Rect>();
        var real = new List<int>();
        foreach (var childIndex in panel.DisplayOrder)
        {
            if (panel.ChildAt(childIndex) is not { } child)
            {
                continue;
            }
            var itemIndex = TabsHost.ItemContainerGenerator.IndexFromContainer(child);
            if (itemIndex < 0 || RootOf(child) is not { } root)
            {
                return (Array.Empty<Rect>(), Array.Empty<int>());
            }
            rects.Add(root.TransformToAncestor(Surface).TransformBounds(new Rect(root.RenderSize)));
            real.Add(itemIndex);
        }
        return (rects, real);
    }

    /// <summary>各タブの見た目の枠 (余白を除く)。Surface 基準。並びは Tabs と同じ。</summary>
    internal IReadOnlyList<Rect> TabRects()
    {
        var list = new List<Rect>(TabsHost.Items.Count);
        for (var i = 0; i < TabsHost.Items.Count; i++)
        {
            if (RootOf(TabsHost.ItemContainerGenerator.ContainerFromIndex(i)) is not { } root)
            {
                return Array.Empty<Rect>();
            }
            list.Add(root.TransformToAncestor(Surface).TransformBounds(new Rect(root.RenderSize)));
        }
        return list;
    }

    // ---- 閉じるボタン・中クリック・ダブルクリック ----

    private void OnCloseButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TabViewModel tab })
        {
            _pane?.CloseTab(tab);
        }
    }

    // コンストラクターで handledEventsToo 付きで登録する (XAML の MouseDown 属性は使わない)
    private void OnStripMouseDownCore(object sender, MouseButtonEventArgs e)
    {
        if (StripMouseDownCore(e.OriginalSource as DependencyObject, e.GetPosition(Surface), e.ChangedButton, e.ClickCount))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// タブの列の押下 (<see cref="OnStripMouseDownCore"/>): 中クリック = 当たったタブを閉じる (タブに当たらなければ閉じたタブを戻す)、
    /// 余白のダブルクリック = 新しいタブ。当たりは <see cref="HitTabAt"/> (同じ行のタブとタブの間は、その半分の側のタブ。余白ではない。Task U-B の修正 W2)。
    /// 処理したら true。確認用ハーネスは、マウスを動かさずに点を渡してこれを呼ぶ。
    /// </summary>
    internal bool StripMouseDownCore(DependencyObject? source, Point inSurface, MouseButton button, int clickCount)
    {
        if (_pane is null || IsInOverflowList(source))
        {
            return false;
        }
        var inButton = IsInsideButton(source);
        var (tab, _) = inButton ? (null, null) : HitTabAt(source, inSurface);
        // つかむ印 (ペインのドラッグ) は押せない絵で、余白ではない (ダブルクリックで新しいタブを開かない。中クリックで閉じたタブを戻さない)
        var onGrip = source is not null && IsInPaneGrip(source);
        var onBackground = !inButton && !onGrip && tab is null;

        // WPF の ClickCount は位置と時間だけで数える。タブを閉じた直後の 2 回目の押下は、詰まって空いた
        // 余白に落ちて「余白の 2 回目」に数えられる。余白の操作は、押下の始まりから余白だったときだけにする。
        var previousLeftOnBackground = _lastLeftOnBackground;
        if (button == MouseButton.Left)
        {
            _lastLeftOnBackground = onBackground;
        }
        if (inButton || onGrip)
        {
            return false;
        }

        if (button == MouseButton.Middle)
        {
            if (tab is not null)
            {
                _pane.CloseTab(tab);
            }
            else if (clickCount == 1)
            {
                // 中クリックでタブを素早く 2 回閉じたとき、2 回目 (ClickCount 2) で戻さない
                _pane.ReopenClosed();
            }
            return true;
        }
        if (button == MouseButton.Left && clickCount == 2 && onBackground && previousLeftOnBackground)
        {
            _pane.NewTab();
            return true;
        }
        return false;
    }

    // ---- ホイール ----

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (WheelCore(e.Delta, e.OriginalSource))
        {
            e.Handled = true;
        }
    }

    // ドラッグ中の子タブのタブバー (どれか 1 つ。ドラッグしていなければ null。0.2.3 最終の直し F5)
    private static TabStrip? s_dragStrip;

    /// <summary>
    /// ホイール (<see cref="OnPreviewMouseWheel"/> の中身。<paramref name="source"/> は知らせの OriginalSource): 設定 (<c>tabs.wheelOnTabBar</c>) で、タブを切り替えるか折り返した行を送る。
    /// 子タブのドラッグ中は、どのタブバーでも何もしない (処理済みにするだけ。切り替えや送りで、つかんだタブの位置や戻る先がずれないように。ドラッグ中のホイールで流せるのは親タブの帯だけ。設計書 5.3)。
    /// 処理済みにするなら true。確認用ハーネスは点の代わりに知らせの元を渡してこれを呼ぶ。
    /// </summary>
    internal bool WheelCore(int delta, object? source)
    {
        if (_pane is null || delta == 0 || IsInOverflowList(source))
        {
            return false;
        }
        if (s_dragStrip is not null)
        {
            return true;
        }

        // 高分解能のホイール・タッチパッドは 120 未満の Delta を何度も送る。120 たまるごとに 1 回だけ動かす。
        // 向きが変わったら、たまった分は捨てる。
        if (Math.Sign(delta) != Math.Sign(_wheelAccum))
        {
            _wheelAccum = 0;
        }
        _wheelAccum += delta;
        var steps = _wheelAccum / Mouse.MouseWheelDeltaForOneLine;
        if (steps == 0)
        {
            return true;
        }
        _wheelAccum -= steps * Mouse.MouseWheelDeltaForOneLine;

        if (string.Equals(_pane.Settings.Tabs.WheelOnTabBar?.Trim(), "Switch", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = 0; i < Math.Abs(steps); i++)
            {
                if (steps > 0)
                {
                    _pane.PrevTab();
                }
                else
                {
                    _pane.NextTab();
                }
            }
        }
        else
        {
            // 折り返した行を縦に送る (120 で 1 行)。ScrollToVerticalOffset は次のレイアウトまで VerticalOffset に
            // 反映されないので、続けて来たホイールは反映待ちの目標から数える (ScrollChanged で目標を捨てる)。
            var from = _pendingScroll ?? Scroller.VerticalOffset;
            var target = Math.Clamp(from - steps * WheelRowStep, 0, Math.Max(0, Scroller.ScrollableHeight));
            _pendingScroll = target;
            Scroller.ScrollToVerticalOffset(target);
        }
        return true;
    }

    // ---- 右クリック ----

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (IsInOverflowList(e.OriginalSource))
        {
            // 一覧の中 (絞り込みの入力の右クリックメニューなど) はそのまま
            return;
        }
        e.Handled = true;
        if (_pane is null)
        {
            return;
        }
        // マウスで開いたとき (CursorLeft が 0 以上) は、タブとタブの間もその半分の側のタブのメニュー (HitTabAt。キーボードで開いたときは要素だけで決める)
        Point? at = e.CursorLeft >= 0 ? Mouse.GetPosition(Surface) : null;
        var (tab, root) = HitTabAt(e.OriginalSource as DependencyObject, at);
        if (tab is null || root is null)
        {
            return;
        }
        var menu = BuildTabMenu(_pane, tab);
        menu.PlacementTarget = root;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>タブの右クリックメニュー (項目の並びは仕様どおり)。</summary>
    public static ContextMenu BuildTabMenu(PaneViewModel pane, TabViewModel tab)
    {
        var tabs = pane.Tabs;
        var at = tabs.IndexOf(tab);
        bool Closable(TabViewModel t) => !ReferenceEquals(t, tab) && !t.IsPinned && !t.IsLocked;

        var menu = new ContextMenu();
        menu.Items.Add(Item("閉じる(_C)", () => pane.CloseTab(tab), enabled: !tab.IsLocked));
        menu.Items.Add(Item("他のタブを閉じる(_O)", () => pane.CloseOtherTabs(tab), enabled: tabs.Any(Closable)));
        menu.Items.Add(Item("左のタブを閉じる(_L)", () => pane.CloseTabsToLeft(tab), enabled: tabs.Take(Math.Max(0, at)).Any(Closable)));
        menu.Items.Add(Item("右のタブを閉じる(_R)", () => pane.CloseTabsToRight(tab), enabled: tabs.Skip(at + 1).Any(Closable)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("更新(_F)", tab.RequestRefresh));
        menu.Items.Add(Item("新しいタブ(_N)", pane.NewTab));
        menu.Items.Add(new Separator());
        var pin = Item("ピン留め(_P)", () => pane.TogglePinned(tab));
        pin.IsCheckable = true;
        pin.IsChecked = tab.IsPinned;
        menu.Items.Add(pin);
        var lockItem = Item("ロック(_K)", () => pane.ToggleLocked(tab));
        lockItem.IsCheckable = true;
        lockItem.IsChecked = tab.IsLocked;
        menu.Items.Add(lockItem);
        menu.Items.Add(Item("複製(_D)", () => pane.DuplicateTab(tab)));
        menu.Items.Add(Item("お気に入りに追加(_B)", () => pane.AddFavorite(tab)));
        menu.Items.Add(Item("エクスプローラーで開く(_E)", () => pane.OpenInExplorer(tab)));
        menu.Items.Add(new Separator());

        var toPane = new MenuItem { Header = "別のペインへ移動(_M)" };
        foreach (var target in pane.OtherPanes)
        {
            var t = target;
            toPane.Items.Add(Item($"ペイン {t.Number}", () => pane.MoveTabToPane(tab, t)));
        }
        toPane.IsEnabled = toPane.Items.Count > 0;
        menu.Items.Add(toPane);

        var swap = new MenuItem { Header = "このペインを入れ替える(_W)" };
        foreach (var target in pane.OtherPanes)
        {
            var t = target;
            swap.Items.Add(Item($"ペイン {t.Number} と入れ替える", () => pane.SwapWith(t)));
        }
        swap.IsEnabled = swap.Items.Count > 0;
        menu.Items.Add(swap);

        var toGroup = new MenuItem { Header = "別の親タブへ移動(_G)" };
        foreach (var target in pane.OtherGroups)
        {
            var g = target;
            // 名前の "_" をアクセスキーと解釈させない
            toGroup.Items.Add(Item(g.Name.Replace("_", "__", StringComparison.Ordinal), () => pane.MoveTabToGroup(tab, g)));
        }
        toGroup.IsEnabled = toGroup.Items.Count > 0;
        menu.Items.Add(toGroup);
        return menu;
    }

    private static MenuItem Item(string header, Action run, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => run();
        return item;
    }

    // ---- ヒットテスト ----

    /// <summary>
    /// 押した・乗った所のタブ: 要素 <paramref name="source"/> を含むタブ。そうでなく、<paramref name="inSurface"/> (Surface 基準の点) が同じ行のタブとタブの間なら、
    /// 左半分は左のタブ・右半分は右のタブ (Core の <see cref="TabHitMath.TabAt"/>。Task U-B の修正 W2)。行の先頭より左・末尾より右・行と行の間・ボタン・一覧の中は null (余白)。
    /// 座標で決めるのは <paramref name="source"/> が Surface の中のときだけ (列の上下の余白・スクロールバーは余白。最終レビュー C の 1)。
    /// </summary>
    internal (TabViewModel? Tab, FrameworkElement? Root) HitTabAt(DependencyObject? source, Point? inSurface)
    {
        var hit = HitTab(source);
        if (hit.Tab is not null || inSurface is not { } p || source is null || IsInsideButton(source) || IsInOverflowList(source))
        {
            return hit;
        }
        // 座標の当たり (タブとタブの間) は、押した要素が Surface の中のときだけ (最終レビュー C の 1)。タブの列の上下の余白・スクロールバーは Surface の外で、
        // 列を送ってあると、その点は Surface の座標では見えていない行のタブの枠の中に入る (押すと見えていないタブが切り替わる・閉じる)
        if (source is not Visual visual || (!ReferenceEquals(visual, Surface) && !Surface.IsAncestorOf(visual)))
        {
            return hit;
        }
        var (rects, real) = VisibleTabRects();
        var boxes = new LayoutRect[rects.Count];
        for (var i = 0; i < rects.Count; i++)
        {
            boxes[i] = new LayoutRect(rects[i].X, rects[i].Y, rects[i].Width, rects[i].Height);
        }
        var k = TabHitMath.TabAt(boxes, p.X, p.Y);
        if (k < 0)
        {
            return (null, null);
        }
        var container = TabsHost.ItemContainerGenerator.ContainerFromIndex(real[k]);
        return container is ContentPresenter { Content: TabViewModel tab } ? (tab, RootOf(container)) : (null, null);
    }

    private (TabViewModel? Tab, FrameworkElement? Root) HitTab(DependencyObject? source)
    {
        if (source is null || TabsHost.ContainerFromElement(source) is not ContentPresenter container)
        {
            return (null, null);
        }
        return (container.Content as TabViewModel, RootOf(container));
    }

    private static FrameworkElement? RootOf(DependencyObject? container)
    {
        if (container is not ContentPresenter cp || cp.ContentTemplate is null)
        {
            return null;
        }
        if (VisualTreeHelper.GetChildrenCount(cp) == 0)
        {
            cp.ApplyTemplate();
        }
        return cp.ContentTemplate.FindName("TabRoot", cp) as FrameworkElement;
    }

    /// <summary>
    /// 要素がタブの一覧の中か: 一覧の中のホイール・中クリック・ダブルクリックをタブの列の操作 (行の送り・閉じたタブを戻す・新しいタブ) にしない。
    /// 一覧は窓の重ね層に出すので (feedback-3 H10)、その中の出来事はふつうこのタブバーへは届かない (0.2.0 の Popup では論理の親をたどって届いた)。念のため残す。
    /// </summary>
    private bool IsInOverflowList(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (ReferenceEquals(d, OverflowList))
            {
                return true;
            }
            if (ReferenceEquals(d, this))
            {
                return false;
            }
        }
        return false;
    }

    private static bool IsInsideButton(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is ButtonBase)
            {
                return true;
            }
            if (d is TabStrip)
            {
                return false;
            }
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }
}
