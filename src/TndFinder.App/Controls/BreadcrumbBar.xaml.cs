using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Controls;

/// <summary>
/// パンくずの段の器 (<see cref="BreadcrumbBar"/> の段の一覧の 1 項目)。バーの結び付く相手が替わっても、器 (段の表示) は使い回し、中身の段だけを入れ替える
/// (器を作り直すと、ペインを替えるたびに上の行の段の表示を全部作り直して遅い。R09 Task 7b)。
/// </summary>
public sealed class CrumbSlot : System.ComponentModel.INotifyPropertyChanged
{
    private Crumb? _crumb;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public Crumb? Crumb
    {
        get => _crumb;
        set
        {
            // 同じ値の別の物でも入れ替える (段のボタンの DataContext は、いつも ViewModel の今の Crumbs の物)
            if (!ReferenceEquals(_crumb, value))
            {
                _crumb = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Crumb)));
            }
        }
    }
}

/// <summary>
/// アドレスバー (「← → ＋ | パンくず | 状態の印」・編集モード)。DataContext はペインのアクティブなタブの <see cref="BreadcrumbViewModel"/>。
/// 移動はすべて VM を通す (VM が WorkspaceService を呼ぶ)。この View はファイルにもネットワークにも触れない。
/// <para>
/// 長押し (500 ms、DispatcherTimer、離す・外れると取り消し) と右クリックで出すメニューが 2 つある: 戻るボタンの履歴メニュー
/// (不在の帯の「履歴から選ぶ」も同じメニューを戻るボタンに開く。VM の HistoryMenuRequested) と、祖先メニュー (今の場所の祖先の一覧。
/// 今の場所以外のどのクラムの長押しでも、押したクラムの下に開く。右クリックで開くのは親のクラム (今の場所の 1 つ手前) だけ)。
/// ほかの場所の右クリックは「パスをコピー / アドレスを編集 / エクスプローラーで開く」(今のフォルダーに対して)。
/// メニューはすべて <see cref="NewMenu"/> で作る (文字のフォントを明示する)。
/// </para>
/// <para>
/// 「+」: ボタンの直下 (窓の重ね層 <see cref="OverlayHost"/>。feedback-3 H10) の小窓で種類と名前を決め、Enter か「OK」で作る
/// (作成は VM → 一覧 → ShellFileOps の STA ワーカー)。Esc・「キャンセル」・外の押下・タイトルバーの押下・フォーカスが外れると閉じる。
/// </para>
/// </summary>
public partial class BreadcrumbBar : UserControl
{
    private static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);

    private readonly DispatcherTimer _longPressTimer;
    /// <summary>
    /// 「+」の小窓の中身 (XAML で組んだもの)。開いている間だけ窓の重ね層の子にし、DataContext (<see cref="NewItemViewModel"/>) もその間だけ入れる
    /// (閉じた中身の束縛 = ラジオ 2 つの TwoWay・名前の入力欄を、グループ・タブの切り替えのつなぎ替えで動かさない。最終レビューの Important #1 (b))。
    /// </summary>
    private readonly FrameworkElement _newItemContent;
    private BreadcrumbViewModel? _vm;
    private NewItemViewModel? _newItem;
    private BreadcrumbPanel? _panel;
    /// <summary>
    /// 長押しでメニューを出したボタン。その押しの離しで来る Click だけを捨てる (ほかのボタンの Click は捨てない)。
    /// 次の押し下げ (どの要素でも) とメニューが閉じたときに消す: 捕捉を放したボタンには Click が来ないことが多く、残すと次の操作を飲み込む。
    /// </summary>
    private ButtonBase? _longPressFiredOn;
    /// <summary>長押しを数えているボタン (戻る・今の場所以外のクラム) と、時間が来たら開くメニュー。</summary>
    private ButtonBase? _longPressTarget;
    private Action? _longPressShow;

    public BreadcrumbBar()
    {
        InitializeComponent();
        // 「+」の小窓の中身は、開いている間だけ窓の重ね層に出す (ShowNewItem)。XAML の入れ物から外しておく
        _newItemContent = (FrameworkElement)NewItemHolder.Child;
        NewItemHolder.Child = null;
        _longPressTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = LongPress };
        _longPressTimer.Tick += OnLongPressTick;
        CrumbItems.ItemsSource = _slots;
        DataContextChanged += OnDataContextChanged;
        // 見えなくなった (SplitGrid が残している親タブの表示を隠した。DataContextChanged は来ない): つなぎ替えと同じ後始末 (feedback-2 H02、設計書 3.3)。
        // 窓を閉じるときにも来るが、取りやめるだけなので害はない
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                CancelInProgress();
            }
        };
        // トンネルなので、どのボタンの押し下げ (長押しの数え始めを含む) よりも先に来る: 新しい押しは新しい操作
        PreviewMouseLeftButtonDown += (_, _) => _longPressFiredOn = null;
    }

    /// <summary><paramref name="sender"/> の Click が、そのボタンの長押しでメニューを出した押しの離しなら true (捨てる)。</summary>
    private bool ConsumeLongPressClick(object sender)
    {
        if (_longPressFiredOn is { } fired && ReferenceEquals(sender, fired))
        {
            _longPressFiredOn = null;
            return true;
        }
        return false;
    }

    private void OnLongPressMenuClosed() => _longPressFiredOn = null;

    /// <summary>編集を抜けたあと (Enter・Esc)。ペインが一覧にフォーカスを戻す。</summary>
    public event EventHandler? FocusListRequested;

    /// <summary>
    /// <see cref="FocusListRequested"/> を出す代わりに呼ぶ (確認用。PaneView は本物のフォーカスを動かすので、確認用ハーネスは数えるだけにする。
    /// <see cref="TabStrip.FocusListRequestOverride"/> と同じ形)。
    /// </summary>
    internal Action? FocusListRequestOverride { get; set; }

    /// <summary>
    /// 「+」の名前の欄へフォーカスを入れる代わりに呼ぶ (確認用。確認用ハーネスは本物のフォーカスを動かさない。<see cref="FilterField.FocusBoxOverride"/> と同じ形)。
    /// null なら本物の <see cref="UIElement.Focus"/> と <see cref="Keyboard.Focus"/>。
    /// </summary>
    internal Action<TextBox>? NewItemFocusOverride { get; set; }

    /// <summary>「+」の小窓の中身 (確認用)。</summary>
    internal FrameworkElement NewItemContent => _newItemContent;

    /// <summary>「+」の名前の欄 (確認用)。</summary>
    internal TextBox NewItemNameInput => NewItemNameBox;

    /// <summary>
    /// 窓が非アクティブのとき (非アクティブ化で「+」が閉じた・非アクティブの間に作成の知らせが来た): 窓の論理フォーカスだけをペインの一覧へ移すよう頼む
    /// (PaneView が受ける。本物のフォーカスは取らない。Task 2 の修正 S4)。
    /// </summary>
    public event EventHandler? FocusListLogicalRequested;

    /// <summary><see cref="FocusListLogicalRequested"/> を出す代わりに呼ぶ (確認用)。</summary>
    internal Action? FocusListLogicalRequestOverride { get; set; }

    private void RequestFocusList()
    {
        if (FocusListRequestOverride is { } over)
        {
            over();
            return;
        }
        FocusListRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 利用者が「+」の小窓を窓の中で閉じた (外側の押下・タイトルバー・大きさの変更): 選択もスクロールも変えない形で一覧へ戻すよう頼む
    /// (PaneView が <see cref="FileListView.FocusForActivation"/> を呼ぶ。Task 2 の修正 S6)。<see cref="FocusListRequested"/> (FocusList) は選択が無い一覧で
    /// 先頭の行を選んで上端へ飛び、続く Delete がその行に当たった。
    /// </summary>
    public event EventHandler? FocusListActivationRequested;

    private void RequestFocusListActivation()
    {
        if (FocusListRequestOverride is { } over)
        {
            over();
            return;
        }
        FocusListActivationRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RequestFocusListLogical()
    {
        if (FocusListLogicalRequestOverride is { } over)
        {
            over();
            return;
        }
        FocusListLogicalRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 「+」の小窓を閉じたあと、一覧へフォーカスを戻すよう頼む (<paramref name="reason"/> が null = 持ち主の経路: Esc・キャンセル・作成・シェルでの取りやめ)。
    /// 戻し方と確かめは重ね層が決める (<see cref="OverlayHost.ReturnFocus"/>: このバーが見えている・フォーカスがよそ (生きているほかの要素) へ移っていない・
    /// マウスのボタンが離れている。窓が非アクティブなら論理フォーカスだけ)。
    /// </summary>
    private void RequestFocusListAfterNewItem(TndFinder.Core.Layout.OverlayCloseReason? reason = null)
    {
        if (OverlayHost.Find(this) is { } host)
        {
            // 利用者の閉じ (理由あり) は選択を変えない形、持ち主の経路 (Esc・キャンセル・作成) は今までどおり FocusList
            host.ReturnFocus(this, _newItemContent, reason, reason is null ? RequestFocusList : RequestFocusListActivation, RequestFocusListLogical);
        }
        else
        {
            RequestFocusList();
        }
    }

    /// <summary>今開いている履歴メニュー (確認用。閉じていれば null)。</summary>
    internal ContextMenu? OpenHistoryMenu { get; private set; }

    /// <summary>今開いている « のメニュー (確認用)。</summary>
    internal ContextMenu? OpenOverflowMenu { get; private set; }

    /// <summary>今開いている右クリックのメニュー (パスをコピー / アドレスを編集 / エクスプローラーで開く。確認用)。</summary>
    internal ContextMenu? OpenAddressMenu { get; private set; }

    /// <summary>今開いている祖先メニュー (親のクラムの右クリック・長押し。確認用)。</summary>
    internal ContextMenu? OpenAncestorMenu { get; private set; }

    internal BreadcrumbPanel? CrumbPanel => _panel;

    /// <summary>
    /// 確認用: 履歴・祖先・あふれ・右クリックの 4 つのメニューを開く代わりに呼ぶ (置き場所と作ったメニューを受け取る。本物のメニューは開かない。
    /// <see cref="SiblingMenuOpenOverride"/> と同じ形)。null なら本物に開く。
    /// </summary>
    internal Action<UIElement, ContextMenu>? MenuOpenOverride { get; set; }

    /// <summary>4 つのメニュー (履歴・祖先・あふれ・右クリック) を開く。</summary>
    private void Open(ContextMenu menu, UIElement anchor)
    {
        if (MenuOpenOverride is { } over)
        {
            over(anchor, menu);
            return;
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// 今のタブに対して途中だった操作を取りやめる: アドレスの編集 (候補の一覧と検索も)、「+」(新規作成) の小窓、長押し、開いているメニュー (5 つ)。
    /// どれもフォーカスの依頼や完了の知らせを出さない (CancelEdit・Close は利用者の操作の経路を通らない)。
    /// 中身のつなぎ替え (<see cref="OnDataContextChanged"/>) と、表示が見えなくなったとき (IsVisibleChanged) に呼ぶ。購読には触れない。
    /// </summary>
    private void CancelInProgress()
    {
        _vm?.CancelEdit();
        _newItem?.Close();
        CancelLongPress();
        CloseSiblingMenu();
        // 控えを先に消す (開いていないメニューには Closed が来ないので、閉じるだけでは控えが残る。R09 設計書 5.3 の最後の項)
        var menus = new[] { OpenHistoryMenu, OpenAncestorMenu, OpenOverflowMenu, OpenAddressMenu };
        OpenHistoryMenu = OpenAncestorMenu = OpenOverflowMenu = OpenAddressMenu = null;
        foreach (var menu in menus)
        {
            if (menu is not null)
            {
                menu.IsOpen = false;
            }
        }
    }

    /// <summary>
    /// メニューの行の動きを包む: 押された時に、このバーの相手が、メニューを作った時の ViewModel (<paramref name="made"/>) と同じときだけ走る
    /// (結び付けが替わったあとに、前のタブへの操作が走らない。R09 設計書 5.3 の最後の項)。
    /// </summary>
    private Action<T> WhileBound<T>(BreadcrumbViewModel made, Action<T> action) => arg =>
    {
        if (ReferenceEquals(_vm, made))
        {
            action(arg);
        }
    };

    /// <summary>段の器 (CrumbItems の項目)。段の数が変わったときだけ足し引きし、残りは中身を入れ替える。</summary>
    private readonly System.Collections.ObjectModel.ObservableCollection<CrumbSlot> _slots = new();

    private void SyncCrumbs()
    {
        var crumbs = _vm?.Crumbs ?? (IReadOnlyList<Crumb>)Array.Empty<Crumb>();
        while (_slots.Count > crumbs.Count)
        {
            _slots.RemoveAt(_slots.Count - 1);
        }
        for (var i = 0; i < crumbs.Count; i++)
        {
            if (i < _slots.Count)
            {
                _slots[i].Crumb = crumbs[i];
            }
            else
            {
                _slots.Add(new CrumbSlot { Crumb = crumbs[i] });
            }
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BreadcrumbViewModel.Crumbs) or null or "")
        {
            SyncCrumbs();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 別のタブに切り替わった: 前のタブの編集・「+」の Popup・長押しは捨てる
        CancelInProgress();
        if (_vm is not null)
        {
            _vm.HistoryMenuRequested -= OnHistoryMenuRequested;
            _vm.EditStarted -= OnEditStarted;
            _vm.SiblingsChanged -= OnSiblingsChanged;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        if (_newItem is not null)
        {
            _newItem.PropertyChanged -= OnNewItemPropertyChanged;
            _newItem.NameReset -= OnNewItemNameReset;
            _newItem.Created -= OnNewItemFinished;
            _newItem.Cancelled -= OnNewItemFinished;
        }
        _vm = e.NewValue as BreadcrumbViewModel;
        _newItem = _vm?.NewItem;
        if (_vm is not null)
        {
            _vm.HistoryMenuRequested += OnHistoryMenuRequested;
            _vm.EditStarted += OnEditStarted;
            _vm.SiblingsChanged += OnSiblingsChanged;
            _vm.PropertyChanged += OnVmPropertyChanged;
        }
        SyncCrumbs();
        if (_newItem is not null)
        {
            // 開け閉めは ViewModel の IsOpen から (0.2.0 の Popup の IsOpen の TwoWay の束縛の代わり)
            _newItem.PropertyChanged += OnNewItemPropertyChanged;
            _newItem.NameReset += OnNewItemNameReset;
            _newItem.Created += OnNewItemFinished;
            // シェルの確認で取りやめた: Esc と同じく一覧へ戻る
            _newItem.Cancelled += OnNewItemFinished;
        }
    }

    // ---- 戻る / 進む ----

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (ConsumeLongPressClick(sender))
        {
            // 長押しでメニューを出したあとの離しは、戻るとして扱わない
            return;
        }
        _vm?.GoBack();
    }

    private void OnForwardClick(object sender, RoutedEventArgs e) => _vm?.GoForward();

    private void OnBackPreviewDown(object sender, MouseButtonEventArgs e) => StartLongPress(BackButton, ShowHistoryMenu);

    private void OnBackPreviewUp(object sender, MouseButtonEventArgs e) => _longPressTimer.Stop();

    private void OnBackMouseLeave(object sender, MouseEventArgs e) => _longPressTimer.Stop();

    private void OnBackRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowHistoryMenu();
    }

    private void StartLongPress(ButtonBase target, Action show)
    {
        _longPressFiredOn = null;
        _longPressTarget = target;
        _longPressShow = show;
        _longPressTimer.Stop();
        _longPressTimer.Start();
    }

    private void OnLongPressTick(object? sender, EventArgs e)
    {
        _longPressTimer.Stop();
        if (_longPressTarget is not { } target || _longPressShow is not { } show
            || Mouse.LeftButton != MouseButtonState.Pressed || !target.IsMouseOver)
        {
            return;
        }
        _longPressFiredOn = target;
        // ボタンが握っているマウスを放す (放さないとメニューの項目を押せない)
        target.ReleaseMouseCapture();
        show();
    }

    private void CancelLongPress()
    {
        _longPressTimer.Stop();
        _longPressFiredOn = null;
        _longPressTarget = null;
        _longPressShow = null;
    }

    // ---- 「+」(新しいフォルダー / ファイル) ----

    /// <summary>
    /// 「+」: 開く。小窓が開いている間は重ね層の外側の面が「+」を覆うので、マウスでの押下は外側の押下として閉じるだけ
    /// (0.2.0 の Popup の「押した時点で開いていたら開き直さない」の控えは要らなくなった。押すたびに開く / 閉じる、は同じ)。
    /// </summary>
    private void OnNewClick(object sender, RoutedEventArgs e) => _newItem?.Open();

    private void OnNewItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NewItemViewModel.IsOpen) || sender is not NewItemViewModel item || !ReferenceEquals(item, _newItem))
        {
            return;
        }
        if (item.IsOpen)
        {
            ShowNewItem();
        }
        else
        {
            OverlayHost.Find(this)?.Close(_newItemContent);
        }
    }

    /// <summary>
    /// 小窓を窓の重ね層に出す (「+」の下、左端をそろえる。すき間 0 = 0.2.0 の Popup の Placement="Bottom")。DataContext はここで入れ、閉じたら外す
    /// (<see cref="OnNewItemOverlayClosed"/>)。窓に重ね層が無ければ開かずに閉じる。
    /// 注: 開発機の計測では、中身を閉じている間外すだけでは「+」を開いた後の切り替えの遅さは変わらなかった。主な原因は、窓を出した後に外部の
    /// UI オートメーションのクライアントが購読を始め、項目のピアの作り直しが重くなること (<see cref="PlainPeerItemsControl"/>)。
    /// </summary>
    private void ShowNewItem()
    {
        if (_newItem is not { } item)
        {
            return;
        }
        if (OverlayHost.Find(this) is not { } host)
        {
            item.Close();
            return;
        }
        _newItemContent.DataContext = item;
        host.Show(_newItemContent, NewButton, TndFinder.Core.Layout.OverlayAlign.BottomLeft, 0, OnNewItemOverlayClosed);
    }

    /// <summary>
    /// 重ね層が小窓を閉じた (どの理由でも)。中身の DataContext を外し、ViewModel がまだ開いていれば閉じる。利用者が窓の中で閉じた
    /// (外側の押下・Esc・タイトルバー・大きさの変更) なら一覧へフォーカスを戻す (0.2.0 の Popup の「+」の上の押下と同じ。外のクリックでも同じにした)。
    /// 窓の非アクティブ化なら、窓の論理フォーカスだけを一覧へ (修正 S4)。ほかの理由では戻さない (<see cref="TndFinder.Core.Layout.OverlayRules.ReturnMode"/>)。
    /// ViewModel・持ち主が閉じた (Esc・キャンセル・作成・フォーカスが外れた・付け替え) ときは、その経路がフォーカスを決める。
    /// </summary>
    private void OnNewItemOverlayClosed(TndFinder.Core.Layout.OverlayCloseReason reason)
    {
        _newItemContent.ClearValue(DataContextProperty);
        if (_newItem is { IsOpen: true } item)
        {
            item.Close();
        }
        // 持ち主・基準・差し替え・命令・窓を閉じる、では ReturnMode が「戻さない」を返す
        RequestFocusListAfterNewItem(reason);
    }

    private void OnNewItemNameReset(object? sender, EventArgs e) => FocusNewItemName();

    private void OnNewItemFinished(object? sender, EventArgs e) => RequestFocusListAfterNewItem();

    /// <summary>
    /// 入力欄にフォーカスし、名前の部分 (ファイルは拡張子の手前、フォルダーは全体) を選ぶ。小窓が出て配置されてから (Input)。
    /// 入れる直前に重ね層が確かめる (<see cref="OverlayHost.FocusContent"/>: まだ出ている・見えている・フォーカスがよそへ移っていない・マウスのボタンが離れている)。
    /// 入れ方は <see cref="NewItemFocusOverride"/> を通す。
    /// </summary>
    private void FocusNewItemName()
    {
        if (OverlayHost.Find(this) is not { } host)
        {
            return;
        }
        host.FocusContent(_newItemContent, () =>
        {
            if (_newItem is not { IsOpen: true } item)
            {
                return;
            }
            if (NewItemFocusOverride is { } seam)
            {
                seam(NewItemNameBox);
            }
            else if (!FocusSeam.Redirect("new-item-name", NewItemNameBox))
            {
                NewItemNameBox.Focus();
                Keyboard.Focus(NewItemNameBox);
            }
            NewItemNameBox.Select(0, Math.Min(item.SelectionLength, NewItemNameBox.Text.Length));
        }, DispatcherPriority.Input);
    }

    internal void OnNewItemPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 名前の欄の編集のメニュー (Shift+F10 など) の中のキーは、メニューに任せる (Enter で「貼り付け」が作成にならない。最終レビュー C の 2)
        if (_newItem is not { } item || OverlayHost.IsInContextMenu(e.OriginalSource))
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                CommitNewItem(item);
                break;
            case Key.Escape:
                e.Handled = true;
                CancelNewItem(item);
                break;
        }
    }

    /// <summary>「OK」。フォーカスを取らないボタンなので、押しても入力欄のフォーカスは外れない (外れたので閉じる、の経路を通らない)。</summary>
    private void OnNewItemOkClick(object sender, RoutedEventArgs e)
    {
        if (_newItem is { } item)
        {
            CommitNewItem(item);
        }
    }

    /// <summary>「キャンセル」。</summary>
    private void OnNewItemCancelClick(object sender, RoutedEventArgs e)
    {
        if (_newItem is { } item)
        {
            CancelNewItem(item);
        }
    }

    /// <summary>Enter と「OK」。使えない名前・作成中は何もしない (理由は入力欄の下に出ている)。</summary>
    private static void CommitNewItem(NewItemViewModel item) => _ = item.CommitAsync();

    /// <summary>Esc と「キャンセル」。閉じて一覧にフォーカスを戻す。</summary>
    private void CancelNewItem(NewItemViewModel item)
    {
        item.Close();
        RequestFocusListAfterNewItem();
    }

    private void OnNewItemLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 小窓の中 (ラジオはフォーカスを取らないが念のため)、または名前の欄の編集のメニュー (貼り付けなど) へ移ったのでなければ閉じる
        // (どちらも小窓の物かの判定は「他 N ▾」の一覧と同じ OverlayHost.IsOwnedByContent。Task 2 の修正 S14)
        if (e.NewFocus is DependencyObject d && OverlayHost.IsOwnedByContent(d, _newItemContent))
        {
            return;
        }
        _newItem?.Close();
    }

    private void OnHistoryMenuRequested(object? sender, EventArgs e) => ShowHistoryMenu();

    /// <summary>戻るボタンの下に履歴の一覧 (新しい順、今の位置は印付きで選べない) を開く。</summary>
    internal void ShowHistoryMenu()
    {
        if (_vm is not { } vm)
        {
            return;
        }
        var entries = vm.BuildHistory();
        if (entries.Count == 0)
        {
            return;
        }
        var menu = NewMenu(BackButton, PlacementMode.Bottom);
        var goTo = WhileBound<int>(vm, vm.GoToHistory);
        foreach (var entry in entries)
        {
            var item = new MenuItem
            {
                Header = MenuLabel(entry.Label),
                ToolTip = entry.Path,
                IsCheckable = false,
                IsChecked = entry.IsCurrent,
                IsEnabled = !entry.IsCurrent,
                Tag = entry.Index,
            };
            var index = entry.Index;
            item.Click += (_, _) => goTo(index);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            OnLongPressMenuClosed();
            if (ReferenceEquals(OpenHistoryMenu, menu))
            {
                OpenHistoryMenu = null;
            }
        };
        OpenHistoryMenu = menu;
        Open(menu, BackButton);
    }

    // ---- パンくず ----

    private void OnCrumbClick(object sender, RoutedEventArgs e)
    {
        if (ConsumeLongPressClick(sender))
        {
            // このクラムの長押しで祖先メニューを出したあとの離しは、移動として扱わない (ほかのクラムの Click は捨てない)
            return;
        }
        if (sender is FrameworkElement { DataContext: Crumb crumb })
        {
            _vm?.NavigateTo(crumb);
        }
    }

    /// <summary>今の場所以外のどのクラムでも長押しを数える (時間が来たら、押したクラムの下に祖先メニュー)。</summary>
    private void OnCrumbPreviewDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ButtonBase { DataContext: Crumb { IsLast: false } } button && _vm is not null)
        {
            StartLongPress(button, () => ShowAncestorMenu(button));
        }
    }

    private void OnCrumbPreviewUp(object sender, MouseButtonEventArgs e) => _longPressTimer.Stop();

    private void OnCrumbMouseLeave(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(sender, _longPressTarget))
        {
            _longPressTimer.Stop();
        }
    }

    /// <summary>
    /// 右クリック: 親のクラムの上なら祖先メニュー、それ以外 (ほかのクラム・余白・«) は今のフォルダーのメニュー。
    /// 編集中は入力欄の既定のメニューに任せる。
    /// </summary>
    private void OnAddressAreaRightUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is not { IsEditing: false } vm)
        {
            return;
        }
        e.Handled = true;
        if (RoutesToAncestorMenu(e.OriginalSource as DependencyObject, vm))
        {
            ShowAncestorMenu(FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject)!);
            return;
        }
        ShowAddressMenu();
    }

    /// <summary>右クリックの振り分け: 祖先のメニューを出すか (親の段の上なら true)。</summary>
    /// <remarks>段のボタン (CrumbButton) だけを見る: 「›」も段の DataContext を持つボタンなので、種類で見分けないと「›」の上で祖先のメニューが出る (設計書 5.5)。</remarks>
    internal static bool RoutesToAncestorMenu(DependencyObject? source, BreadcrumbViewModel vm) =>
        FindAncestor<ButtonBase>(source) is { Name: "CrumbButton", DataContext: Crumb crumb } && vm.IsParentCrumb(crumb);

    // ---- 兄弟フォルダーのメニュー (段の右の「›」) ----

    /// <summary>今開いている兄弟フォルダーのメニュー (確認用。閉じていれば null)。</summary>
    internal ContextMenu? OpenSiblingMenu { get; private set; }

    /// <summary>
    /// 確認用: 兄弟フォルダーのメニューを開く代わりに呼ぶ (置き場所と作ったメニューを受け取る。本物のメニューは開かない。<see cref="FocusListRequestOverride"/> と同じ形)。
    /// null なら本物に開く。
    /// </summary>
    internal Action<UIElement, ContextMenu>? SiblingMenuOpenOverride { get; set; }

    /// <summary>段の右の「›」を押した。</summary>
    internal void OnChevronClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Crumb { IsLast: false } crumb } anchor)
        {
            ShowSiblingMenu(crumb, anchor);
        }
    }

    /// <summary>
    /// 「›」の下に、その段のフォルダーの中のフォルダーのメニューを開く。最初は知らせの 1 行 (読み込み中など) で、読み終わると開いたまま行を入れ替える
    /// (<see cref="OnSiblingsChanged"/>)。閉じると (どの理由でも) 読み込みを取り消す。フォーカスは祖先のメニューと同じく、メニューの既定のまま。
    /// </summary>
    internal void ShowSiblingMenu(Crumb crumb, UIElement anchor)
    {
        if (_vm is not { } vm)
        {
            return;
        }
        if (OpenSiblingMenu is { } old)
        {
            // 前のメニューの Closed は、控えが替わっているので後始末を呼ばない (新しい読み込みは OpenSiblings が前を取り消してから始める)
            OpenSiblingMenu = null;
            old.IsOpen = false;
        }
        vm.OpenSiblings(crumb);
        var menu = NewMenu(anchor, PlacementMode.Bottom);
        OpenSiblingMenu = menu;
        FillSiblingMenu(menu, vm);
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(OpenSiblingMenu, menu))
            {
                CloseSiblingMenu();
            }
        };
        if (SiblingMenuOpenOverride is { } over)
        {
            over(anchor, menu);
            return;
        }
        menu.IsOpen = true;
    }

    /// <summary>メニューの行を、ViewModel の今の行で作り直す。今いる経路の行は、配置のあとに見える位置へ出す (行が多くてスクロールするとき)。</summary>
    private void FillSiblingMenu(ContextMenu menu, BreadcrumbViewModel vm)
    {
        menu.Items.Clear();
        MenuItem? current = null;
        foreach (var item in SiblingMenuItems(vm.SiblingRows, WhileBound<string>(vm, vm.NavigateToSibling)))
        {
            menu.Items.Add(item);
            if (item.IsChecked)
            {
                current = item;
            }
        }
        if (current is not null)
        {
            menu.Dispatcher.InvokeAsync(current.BringIntoView, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// 兄弟フォルダーのメニューの行 (1 行に 1 つ)。見出しは <see cref="MenuLabel"/> (名前の「_」「&amp;」を消さない)。押せない知らせの行は無効。
    /// 今いる経路の行は印 (履歴のメニューと同じ IsChecked) と太字。
    /// </summary>
    internal static List<MenuItem> SiblingMenuItems(IReadOnlyList<SiblingRow> rows, Action<string> choose)
    {
        var items = new List<MenuItem>(rows.Count);
        foreach (var row in rows)
        {
            var label = MenuLabel(row.Label);
            var item = new MenuItem { Header = label };
            if (row.Path is { } path)
            {
                item.ToolTip = path;
                item.Click += (_, _) => choose(path);
            }
            else
            {
                item.IsEnabled = false;
            }
            if (row.IsCurrent)
            {
                // Fluent の MenuItem は、IsCheckable が false だと IsChecked の印を描かない (場面の絵で確かめた。2026-11-28)
                item.IsCheckable = true;
                item.IsChecked = true;
                label.FontWeight = FontWeights.SemiBold;
            }
            items.Add(item);
        }
        return items;
    }

    /// <summary>
    /// 兄弟フォルダーのメニューを閉じ、読み込みを取り消す。メニューの Closed・ViewModel の知らせから呼び直されても、2 回目は何もしない
    /// (控えを先に消す。ViewModel の CloseSiblings も閉じていれば何もしない)。
    /// </summary>
    internal void CloseSiblingMenu()
    {
        if (OpenSiblingMenu is { } menu)
        {
            OpenSiblingMenu = null;
            menu.IsOpen = false;
        }
        _vm?.CloseSiblings();
    }

    /// <summary>ViewModel の行が替わった (開いたまま入れ替える)、または閉じた (段の並びが変わった。メニューも閉じる)。</summary>
    private void OnSiblingsChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _vm) || _vm is not { } vm)
        {
            return;
        }
        if (vm.SiblingCrumb is null)
        {
            CloseSiblingMenu();
            return;
        }
        if (OpenSiblingMenu is { } menu)
        {
            FillSiblingMenu(menu, vm);
        }
    }

    /// <summary>今のフォルダーに対するメニュー (マウスの位置に開く)。</summary>
    internal void ShowAddressMenu()
    {
        if (_vm is not { } vm)
        {
            return;
        }
        var menu = NewMenu(AddressArea, PlacementMode.MousePoint);
        var run = WhileBound<Action>(vm, action => action());
        menu.Items.Add(MenuEntry("パスをコピー(_C)", () => run(vm.CopyPath)));
        // メニューが閉じてフォーカスを戻し終えてから入る (先に入ると、戻ったフォーカスで入力欄が外れて取り消される)。入る時にも相手を確かめる
        menu.Items.Add(MenuEntry("アドレスを編集(_A)", () => Dispatcher.InvokeAsync(() => run(vm.BeginEdit), DispatcherPriority.Background)));
        menu.Items.Add(MenuEntry("エクスプローラーで開く(_E)", () => run(vm.OpenInExplorer)));
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(OpenAddressMenu, menu))
            {
                OpenAddressMenu = null;
            }
        };
        OpenAddressMenu = menu;
        Open(menu, AddressArea);
    }

    /// <summary>
    /// <paramref name="anchor"/> (長押し・右クリックしたクラム) の下に、今の場所の親からルートまでの祖先を近い順に開く。
    /// どのクラムから開いても中身は同じ。選ぶとそこへ移る。
    /// </summary>
    internal void ShowAncestorMenu(UIElement anchor)
    {
        if (_vm is not { } vm)
        {
            return;
        }
        var ancestors = vm.BuildAncestors();
        if (ancestors.Count == 0)
        {
            return;
        }
        var menu = NewMenu(anchor, PlacementMode.Bottom);
        var navigate = WhileBound<Crumb>(vm, vm.NavigateTo);
        foreach (var crumb in ancestors)
        {
            var target = crumb;
            var item = new MenuItem { Header = MenuLabel(crumb.Label), ToolTip = crumb.Path };
            item.Click += (_, _) => navigate(target);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            OnLongPressMenuClosed();
            if (ReferenceEquals(OpenAncestorMenu, menu))
            {
                OpenAncestorMenu = null;
            }
        };
        OpenAncestorMenu = menu;
        Open(menu, anchor);
    }

    /// <summary>
    /// このバーのメニューはすべてここで作る。コードで作るメニューは論理ツリーの親が無く、フォントを <paramref name="target"/> から継ぐ。
    /// 記号のボタンのアイコン用フォントを継いで文字が□になったことがあるので (F14)、文字のフォントを明示しておく。
    /// </summary>
    private static ContextMenu NewMenu(UIElement target, PlacementMode placement)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };
        menu.SetResourceReference(Control.FontFamilyProperty, SystemFonts.MessageFontFamilyKey);
        return menu;
    }

    /// <summary>フォルダー名の見出し。TextBlock で渡す (文字列だと名前の「_」がアクセスキーの印として消える)。</summary>
    private static TextBlock MenuLabel(string text) => new() { Text = text };

    /// <summary>固定の項目 (見出しの「_」はアクセスキー)。</summary>
    private static MenuItem MenuEntry(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        for (var n = node; n is not null; n = n is Visual ? VisualTreeHelper.GetParent(n) : LogicalTreeHelper.GetParent(n))
        {
            if (n is T t)
            {
                return t;
            }
        }
        return null;
    }

    private void OnChevronAreaMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnCrumbPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (_panel is not null)
        {
            _panel.HiddenCountChanged -= OnHiddenCountChanged;
        }
        _panel = sender as BreadcrumbPanel;
        if (_panel is not null)
        {
            _panel.HiddenCountChanged += OnHiddenCountChanged;
            OnHiddenCountChanged(_panel, EventArgs.Empty);
        }
    }

    private void OnHiddenCountChanged(object? sender, EventArgs e) =>
        OverflowButton.Visibility = _panel is { HiddenCount: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>«: 隠れているパンくずを、近い順 (右から) にメニューで出す。</summary>
    private void OnOverflowClick(object sender, RoutedEventArgs e) => ShowOverflowMenu();

    internal void ShowOverflowMenu()
    {
        if (_vm is not { } vm || _panel is not { HiddenCount: > 0 } panel)
        {
            return;
        }
        var crumbs = vm.Crumbs;
        var menu = NewMenu(OverflowButton, PlacementMode.Bottom);
        var navigate = WhileBound<Crumb>(vm, vm.NavigateTo);
        for (var i = Math.Min(panel.HiddenCount, crumbs.Count) - 1; i >= 0; i--)
        {
            var crumb = crumbs[i];
            var item = new MenuItem { Header = MenuLabel(crumb.Label), ToolTip = crumb.Path };
            item.Click += (_, _) => navigate(crumb);
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(OpenOverflowMenu, menu))
            {
                OpenOverflowMenu = null;
            }
        };
        OpenOverflowMenu = menu;
        Open(menu, OverflowButton);
    }

    /// <summary>パンくずの余白 (ボタン以外) を押した: 編集モードへ。</summary>
    private void OnAddressAreaMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm is { IsEditing: false } vm)
        {
            e.Handled = true;
            vm.BeginEdit();
        }
    }

    // ---- 編集モード ----

    private void OnEditStarted(object? sender, EventArgs e)
    {
        // 入力欄が見えるようになってから (表示の切り替えはバインディングで同じ回に起きる) フォーカスを移す
        Dispatcher.InvokeAsync(() =>
        {
            if (_vm is not { IsEditing: true })
            {
                return;
            }
            if (!FocusSeam.Redirect("breadcrumb-edit", EditBox))
            {
                EditBox.Focus();
                Keyboard.Focus(EditBox);
            }
            EditBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnEditPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm)
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                if (vm.CommitEdit())
                {
                    FocusListRequested?.Invoke(this, EventArgs.Empty);
                }
                else
                {
                    EditBox.CaretIndex = EditBox.Text.Length;
                }
                break;
            case Key.Escape:
                e.Handled = true;
                if (vm.IsSuggestionsOpen)
                {
                    // 1 回目の Esc は候補だけ閉じる。2 回目で編集を取り消す
                    vm.DismissSuggestions();
                }
                else
                {
                    vm.CancelEdit();
                    FocusListRequested?.Invoke(this, EventArgs.Empty);
                }
                break;
            case Key.Tab:
                if (vm.AcceptSuggestion())
                {
                    e.Handled = true;
                    EditBox.CaretIndex = EditBox.Text.Length;
                }
                break;
            case Key.Down:
                if (vm.MoveSelection(+1))
                {
                    e.Handled = true;
                    ScrollSelectedIntoView();
                }
                break;
            case Key.Up:
                if (vm.MoveSelection(-1))
                {
                    e.Handled = true;
                    ScrollSelectedIntoView();
                }
                break;
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (SuggestList.SelectedItem is { } item)
        {
            SuggestList.ScrollIntoView(item);
        }
    }

    private void OnEditLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 候補の一覧はフォーカスを取らないので、ここに来るのは本当にほかへ移ったとき
        if (e.NewFocus is DependencyObject d && IsInside(d, SuggestPopup.Child))
        {
            return;
        }
        _vm?.CancelEdit();
    }

    private void OnSuggestionMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || e.OriginalSource is not DependencyObject src)
        {
            return;
        }
        var container = ItemsControl.ContainerFromElement(SuggestList, src) as ListBoxItem;
        if (container?.DataContext is string suggestion)
        {
            e.Handled = true;
            _vm.ChooseSuggestion(suggestion);
            FocusListRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool IsInside(DependencyObject node, DependencyObject? root)
    {
        for (var n = node; n is not null; n = n is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(n) : LogicalTreeHelper.GetParent(n))
        {
            if (ReferenceEquals(n, root))
            {
                return true;
            }
        }
        return false;
    }
}
