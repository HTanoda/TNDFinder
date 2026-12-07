using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;

namespace TndFinder.App.Controls;

/// <summary>
/// 主窓の中の重ね層 (feedback-3 H10)。入力欄のある小窓 (ペインの「＋」、「他 N ▾」のタブの一覧) を、WPF の Popup (アクティブにならない別の最上位の窓。
/// 日本語入力の変換中の文字が欄ではなくデスクトップの左上に出た) ではなく、主窓の HWND の中に出す。<c>MainWindow</c> の中身のいちばん上 (全部の行) に置く。
/// <para>
/// 口は 1 つ: <see cref="Show"/> (この中身を、この基準のそばに出す) と <see cref="Close"/>。同時に出せるのは 1 つ (新しく出すと前のは
/// <see cref="OverlayCloseReason.Replaced"/> で閉じる)。閉じる経路はすべて <see cref="CloseCore"/> を通る (理由は <see cref="OverlayCloseReason"/>):
/// 外側の押下 (層いっぱいの透明な面の MouseDown。その押下は下の要素へ渡さない。マウスのキャプチャは使わない)、窓まで来た Esc、窓の非アクティブ化、
/// 窓の大きさの変更、非クライアント領域の押下 (<see cref="OnNonClientMessage"/>。MainWindow の HwndSource のフックから)、基準が見えなくなった・外れた、
/// 持ち主の <see cref="Close"/>、窓を閉じ始めた (Window.Closing。念のため層の Unloaded でも)。
/// </para>
/// <para>
/// 何も出していない間は子を見せず、当たり判定も持たない (ツリー・一覧・ドロップの当たり判定 <c>MainWindow.FolderAtPoint</c> に影響しない)。
/// 中身は出している間だけ層の子 (論理の子) になり、閉じたら外して、中身・基準・知らせ先への参照を残さない (隠れた親タブの表示を握らない。0.2.1 の
/// <c>tabs.keptGroups</c> の「外した表示が回収される」を壊さない)。DataContext は持ち主が中身に明示して渡す (論理ツリーが変わるので継がない)。
/// 位置は <see cref="OverlayPlacement.Place"/> で決め、基準が動いたら置き直す。
/// </para>
/// </summary>
public sealed class OverlayHost : FrameworkElement
{
    /// <summary>窓に付ける: その窓の重ね層 (<see cref="Find"/> が引く)。MainWindow が自分に入れる。</summary>
    public static readonly DependencyProperty HostProperty = DependencyProperty.RegisterAttached(
        "Host", typeof(OverlayHost), typeof(OverlayHost), new PropertyMetadata(null));

    private readonly Border _shield;
    private readonly Decorator _frame;

    private UIElement? _content;
    private FrameworkElement? _anchor;
    private OverlayAlign _align;
    private double _gap;
    private Action<OverlayCloseReason>? _closed;
    private IInputElement? _focusAtShow;
    private Rect _anchorRect = Rect.Empty;
    private Size _natural;
    private bool _placed;
    private OverlaySpot? _opened;
    private Window? _window;
    private bool _closeQueued;

    // マウスのボタンが押されていたので待っているフォーカスの処理 (次に離したときに 1 回だけ)。宛先が見えなくなる (親タブの切り替えで隠れた・外れた)・
    // 新しく出す・窓が非アクティブになると捨てる (隠れた・外した表示を、待っている処理で握り続けない)
    private Pending? _pending;

    private sealed record Pending(UIElement Target, Action Run);

    public OverlayHost()
    {
        IsHitTestVisible = false;
        // 丸め (UseLayoutRounding) は使わない: 中身へ継承されて、鍵・ピンの印や行の高さの半端が 0.2.1 の Popup の中身と違って描かれた (修正 S9)。
        // 置く矩形の左上だけをデバイス ピクセルにそろえる (MeasureOverride。そろえないと枠の 1 px と文字がにじむ)
        // 外側の押下を受ける面 (中身の下、ほかの全部の上)。透明の地で当たり判定を持つ。タイトルバーの行の上はキャプションのまま (非クライアントの押下で閉じる)
        _shield = new Border { Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
        _shield.MouseDown += OnShieldMouseDown;
        // 中身の入れ物。上へ返してタイトルバーの行に重なっても押せるように、WindowChrome にクライアントとして扱わせる
        _frame = new Decorator { Visibility = Visibility.Collapsed };
        WindowChrome.SetIsHitTestVisibleInChrome(_frame, true);
        // Tab / Ctrl+Tab / 矢印のフォーカス移動は中身の中で回す (Task 2 の修正 S2)。囲いが無いと、主窓の次の止まり場所 (絞り込み欄・一覧) へ出て、
        // 「＋」は「フォーカスが外れた」で閉じ、一覧は開いたまま残った。Popup のころは別の視覚の根なので、中で回っていた
        KeyboardNavigation.SetTabNavigation(_frame, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(_frame, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(_frame, KeyboardNavigationMode.Cycle);
        AddVisualChild(_shield);
        AddLogicalChild(_shield);
        AddVisualChild(_frame);
        AddLogicalChild(_frame);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public static OverlayHost? GetHost(DependencyObject d) => (OverlayHost?)d.GetValue(HostProperty);

    public static void SetHost(DependencyObject d, OverlayHost? value) => d.SetValue(HostProperty, value);

    /// <summary><paramref name="d"/> の窓の重ね層 (無ければ null: 持ち主は ViewModel を閉じるだけにする)。</summary>
    public static OverlayHost? Find(DependencyObject d) => Window.GetWindow(d) is { } w ? GetHost(w) : null;

    /// <summary>
    /// 確認用: マウスのボタンの状態の差し替え (null = 本物の Mouse の状態。ハーネスは利用者のマウスの状態に結果を左右させないために入れる)。
    /// </summary>
    internal static Func<bool>? MouseButtonsPressedOverride { get; set; }

    /// <summary>
    /// 確認用: 窓がアクティブかの差し替え (null = 本物の <see cref="Window.IsActive"/>)。ハーネスの窓は一度もアクティブにならないので、「アクティブ」と答えるものを入れ、
    /// 非アクティブの場合を見る場面だけが false にする。
    /// </summary>
    internal static Func<bool>? WindowActiveOverride { get; set; }

    /// <summary>確認用: キーボードのフォーカスの持ち主の差し替え (null = 本物の <see cref="Keyboard.FocusedElement"/>)。</summary>
    internal static Func<IInputElement?>? FocusedElementOverride { get; set; }

    /// <summary>何かを出しているか。</summary>
    public bool IsOpen => _content is not null;

    /// <summary>今出している中身 (確認用。無ければ null)。</summary>
    internal UIElement? CurrentContent => _content;

    /// <summary>中身の入れ物の子の数 (確認用。閉じたら 0)。</summary>
    internal int ChildCount => _frame.Child is null ? 0 : 1;

    /// <summary>最後に閉じた理由 (確認用)。</summary>
    internal OverlayCloseReason? LastCloseReason { get; private set; }

    /// <summary>最後の配置 (確認用): 計算の結果と、中身の入れ物を置いた矩形 (層の座標)。</summary>
    internal OverlaySpot LastSpot { get; private set; }

    internal Rect ContentRect { get; private set; } = Rect.Empty;

    /// <summary>測定・配置の回数 (確認用: 配置が落ち着いていること = 待っている間に増えないことを見る)。</summary>
    internal int MeasurePasses { get; private set; }

    internal int ArrangePasses { get; private set; }

    /// <summary>外側の面 (確認用。KeyBindingService が「元が外側の面」の押下を除くのにも使う)。</summary>
    internal UIElement Shield => _shield;

    /// <summary>フォーカスの処理がマウスの離しを待っているか (確認用)。</summary>
    internal bool IsWaitingForRelease => _pending is not null;

    /// <summary>
    /// キーボードのフォーカスの移り先 <paramref name="target"/> が、重ね層の中身 <paramref name="content"/> の物か (Task 2 の修正 S14。「＋」の名前の欄と「他 N ▾」の一覧の
    /// 「フォーカスが外へ移ったら閉じる」が同じ規則で使う)。中身の中の要素、または中身の中の要素を <see cref="ContextMenu.PlacementTarget"/> とする右クリックのメニュー
    /// (とその中の項目) なら true: 入力欄の編集のメニュー (貼り付け・コピー) は自分のポップアップへフォーカスを移すが、中身の操作の続きなので閉じない。
    /// メニューが閉じてフォーカスが中身の外の生きた要素へ移ったら、そのときの移動で閉じる。親は見た目の木、無ければ論理の木でたどる。
    /// </summary>
    public static bool IsOwnedByContent(DependencyObject? target, UIElement content)
    {
        for (var d = target; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)
                 : LogicalTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, content))
            {
                return true;
            }
            if (d is ContextMenu { PlacementTarget: { } placed })
            {
                return IsOwnedByContent(placed, content);
            }
        }
        return false;
    }

    /// <summary>
    /// <paramref name="source"/> (キーの元) がメニューの中か: 見た目の木・論理の木を上へたどって ContextMenu に着く (最終レビュー C の 2)。開いた編集のメニューの中のキーは、
    /// メニューの置き場所 (PlacementTarget) を通ってトンネルで持ち主の PreviewKeyDown にも来るので、持ち主はこれが true なら何もしない (メニューに任せる)。
    /// </summary>
    public static bool IsInContextMenu(object? source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)
                 : LogicalTreeHelper.GetParent(d))
        {
            if (d is ContextMenu)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary><paramref name="source"/> がこの層の外側の面か (KeyBindingService が窓の PreviewMouseDown で XButton の戻る・進むを先に走らせないため)。</summary>
    public static bool IsShield(object? source) =>
        source is Border b && b.Parent is OverlayHost host && ReferenceEquals(host._shield, b);

    protected override int VisualChildrenCount => 2;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _shield,
        1 => _frame,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    protected override System.Collections.IEnumerator LogicalChildren => new object[] { _shield, _frame }.GetEnumerator();

    /// <summary>
    /// <paramref name="content"/> を <paramref name="anchor"/> のそばに出す (前に出していた中身は <see cref="OverlayCloseReason.Replaced"/> で閉じる)。
    /// 中身は親を持たない要素 (持ち主が XAML の入れ物から外したもの)。<paramref name="closed"/> は閉じたときに 1 回だけ、理由を付けて呼ぶ
    /// (層が参照を全部外したあと)。
    /// </summary>
    public void Show(UIElement content, FrameworkElement anchor, OverlayAlign align, double gap, Action<OverlayCloseReason> closed)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(closed);
        using var scope = UiScope.Enter(UiScopes.Overlay);
        if (ReferenceEquals(_content, content))
        {
            return;
        }
        if (_content is not null)
        {
            CloseCore(OverlayCloseReason.Replaced);
        }
        if (VisualTreeHelper.GetParent(content) is not null || LogicalTreeHelper.GetParent(content) is not null)
        {
            throw new InvalidOperationException("The overlay content still has a parent.");
        }
        DropAfterRelease();
        _content = content;
        _anchor = anchor;
        _align = align;
        _gap = gap;
        _closed = closed;
        _focusAtShow = FocusedNow();
        _anchorRect = Rect.Empty;
        _placed = false;
        _opened = null;
        _frame.Child = content;
        anchor.IsVisibleChanged += OnAnchorIsVisibleChanged;
        anchor.Unloaded += OnAnchorUnloaded;
        LayoutUpdated += OnLayoutUpdated;
        _shield.Visibility = Visibility.Visible;
        _frame.Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        InvalidateMeasure();
        if (!anchor.IsVisible)
        {
            CloseCore(OverlayCloseReason.AnchorGone);
        }
    }

    /// <summary>持ち主が閉じる (<see cref="OverlayCloseReason.Owner"/>)。<paramref name="content"/> を出していなければ何もしない。</summary>
    public void Close(UIElement content)
    {
        if (_content is not null && ReferenceEquals(_content, content))
        {
            CloseCore(OverlayCloseReason.Owner);
        }
    }

    /// <summary><paramref name="content"/> を今出しているか。</summary>
    public bool IsShowing(UIElement content) => _content is not null && ReferenceEquals(_content, content);

    /// <summary>
    /// キー・マウスの割当の命令を実行する前に閉じる (<see cref="Services.KeyBindingService"/> だけが呼ぶ。Task 2 の修正 S3)。開いたまま命令が下のペインへ届くと、
    /// 「＋」は移った先のフォルダーに作り、一覧は開いたままキーが下の一覧へ行く。持ち主はフォーカスを戻さない (命令の側が決める)。「＋」の打ちかけの名前は捨てる。
    /// 閉じたら true (呼び出し側は、命令のあとでアクティブなペインの一覧へフォーカスを頼む。最終レビュー C の 3)。
    /// </summary>
    internal bool CloseForCommand()
    {
        if (_content is null)
        {
            return false;
        }
        CloseCore(OverlayCloseReason.Command);
        return true;
    }

    /// <summary>外側を押した (面の MouseDown。確認用ハーネスもここを直接呼ぶ: 合成入力は使わない)。</summary>
    internal void PressOutside()
    {
        if (_content is not null)
        {
            CloseCore(OverlayCloseReason.OutsidePress);
        }
    }

    /// <summary>
    /// 窓のメッセージ (MainWindow の HwndSource のフックの頭から。確認用ハーネスも直接呼ぶ)。開いていて非クライアント領域の押下なら閉じて true
    /// (呼び出し側は handled にし、既定の処理 = タイトルバーのドラッグ・縁のサイズ変更・操作ボタンへ渡さない。最初の押下は閉じるだけ)。
    /// </summary>
    internal bool OnNonClientMessage(int message)
    {
        if (_content is null || !OverlayRules.IsNonClientPress(message))
        {
            return false;
        }
        CloseCore(OverlayCloseReason.NonClientPress);
        return true;
    }

    /// <summary>
    /// 閉じる処理 (どの経路もここだけ)。購読をすべて外し、中身を子から外し、参照を消し、面と当たり判定を切ってから、最後に知らせる。
    /// 知らせの中から呼ばれても (再入) 何もしない。
    /// </summary>
    private void CloseCore(OverlayCloseReason reason)
    {
        if (_content is null)
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.Overlay);
        var closed = _closed;
        if (_anchor is { } anchor)
        {
            anchor.IsVisibleChanged -= OnAnchorIsVisibleChanged;
            anchor.Unloaded -= OnAnchorUnloaded;
        }
        LayoutUpdated -= OnLayoutUpdated;
        _frame.Child = null;
        _content = null;
        _anchor = null;
        _closed = null;
        _focusAtShow = null;
        _anchorRect = Rect.Empty;
        _opened = null;
        _frame.Visibility = Visibility.Collapsed;
        _shield.Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        ContentRect = Rect.Empty;
        LastCloseReason = reason;
        InvalidateMeasure();
        closed?.Invoke(reason);
    }

    // ---- フォーカス ----

    /// <summary>
    /// 開いた中身へフォーカスを入れる (<paramref name="priority"/> で後回しにしてから)。入れる直前に確かめる: 中身をまだ出していて見えている、
    /// フォーカスが開いたあとによそ (生きているほかの要素) へ移っていない、マウスのボタンが押されていない (押されていれば次に離したときに 1 回だけやり直す)。
    /// <paramref name="focus"/> は持ち主の差し込み口を通す処理 (FilterField.FocusBoxOverride と同じ形)。
    /// </summary>
    public void FocusContent(UIElement content, Action focus, DispatcherPriority priority)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(focus);
        Dispatcher.InvokeAsync(() => RunFocus(content, () => IsShowing(content) && content.IsVisible, () => OwnerForOpen(content), focus, retried: false), priority);
    }

    /// <summary>
    /// 閉じたあと、持ち主がキーボードを一覧へ戻す。形は <see cref="OverlayRules.ReturnMode"/> で決める (<paramref name="reason"/> が null = 持ち主の経路:
    /// 中身の Esc・キャンセル・確定・作成の知らせ)。本物 (<paramref name="focus"/>) のときは戻す直前に確かめる: 持ち主 (<paramref name="target"/>) が見えている、
    /// フォーカスが「どこにも無い」か閉じた中身 (<paramref name="closedContent"/>、外れたもの) の中 (生きているほかの要素が持っていれば戻さない)、
    /// マウスのボタンが押されていない (押されていれば次に離したときに 1 回だけやり直す)。今すぐ戻せるときはこの呼び出しの中で呼ぶ。
    /// 窓が非アクティブ (非アクティブ化で閉じた・非アクティブの間に作成の知らせが来た) なら、窓の論理フォーカスだけ (<paramref name="logicalFocus"/>) を、
    /// 見えている・よそへ移っていないときに移す (ほかのアプリの入力を奪わず、戻ってきたときにキーが一覧に効く。Task 2 の修正 S4)。
    /// </summary>
    public void ReturnFocus(UIElement target, UIElement closedContent, OverlayCloseReason? reason, Action focus, Action logicalFocus)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(closedContent);
        ArgumentNullException.ThrowIfNull(focus);
        ArgumentNullException.ThrowIfNull(logicalFocus);
        switch (OverlayRules.ReturnMode(reason, WindowActive()))
        {
            case OverlayFocusMode.Real:
                // タイトルバーの押下で閉じたときは、離しを待たない (離しは WM_NC*BUTTONUP で、窓の PreviewMouseUp に来ない。修正 S7)
                RunFocus(target, () => target.IsVisible, () => OwnerForReturn(closedContent), focus, retried: false, OverlayRules.WaitsForRelease(reason));
                break;
            case OverlayFocusMode.LogicalOnly:
                if (target.IsVisible && OwnerForReturn(closedContent) != OverlayFocusOwner.Elsewhere)
                {
                    logicalFocus();
                }
                break;
        }
    }

    private bool WindowActive() => WindowActiveOverride?.Invoke() ?? Window.GetWindow(this)?.IsActive ?? false;

    private void RunFocus(UIElement target, Func<bool> targetVisible, Func<OverlayFocusOwner> owner, Action focus, bool retried, bool waitRelease = true)
    {
        switch (OverlayRules.FocusStep(targetVisible(), waitRelease && MousePressed(), owner(), retried))
        {
            case OverlayFocusStep.Now:
                focus();
                break;
            case OverlayFocusStep.AfterRelease:
                DropAfterRelease();
                _pending = new Pending(target, () => RunFocus(target, targetVisible, owner, focus, retried: true));
                target.IsVisibleChanged += OnPendingTargetIsVisibleChanged;
                break;
        }
    }

    /// <summary>マウスのボタンを離した (窓の PreviewMouseUp。確認用ハーネスも直接呼ぶ)。待っていたフォーカスの処理を 1 回だけ、離しの処理のあとに行う。</summary>
    internal void NotifyMouseReleased()
    {
        if (_pending is not { } pending)
        {
            return;
        }
        DropAfterRelease();
        Dispatcher.InvokeAsync(pending.Run, DispatcherPriority.Input);
    }

    /// <summary>
    /// 離しを待つフォーカスの戻しのうち、宛先が <paramref name="owner"/> (かその中の要素) の物だけを捨てる (R09: 窓の上のアドレスの行は、結び付く相手が替わっても隠れないので、
    /// 「宛先が隠れたら捨てる」が効かない。相手が替わった時に窓が呼ぶ。設計書 2026-12-03 の 5.2)。ほかの宛先の待ちは、そのまま。
    /// </summary>
    internal void DropReturnFocusFor(DependencyObject owner)
    {
        if (_pending is { } pending && (ReferenceEquals(pending.Target, owner) || pending.Target.IsDescendantOf(owner)))
        {
            DropAfterRelease();
        }
    }

    private void DropAfterRelease()
    {
        if (_pending is { } pending)
        {
            pending.Target.IsVisibleChanged -= OnPendingTargetIsVisibleChanged;
            _pending = null;
        }
    }

    private void OnPendingTargetIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            DropAfterRelease();
        }
    }

    private static bool MousePressed() =>
        MouseButtonsPressedOverride?.Invoke()
        ?? (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed
            || Mouse.MiddleButton == MouseButtonState.Pressed || Mouse.Captured is not null);

    private static IInputElement? FocusedNow() => FocusedElementOverride is { } seam ? seam() : Keyboard.FocusedElement;

    /// <summary>開いた中身へ入れるとき: 持ち主が無い・窓そのもの・開いたときのまま = どこにも無い、中身の中 = 中身、ほか = よそ。</summary>
    private OverlayFocusOwner OwnerForOpen(UIElement content)
    {
        var focused = FocusedNow();
        return focused switch
        {
            null or Window => OverlayFocusOwner.Nowhere,
            DependencyObject d when IsWithin(d, content) => OverlayFocusOwner.Content,
            _ when ReferenceEquals(focused, _focusAtShow) => OverlayFocusOwner.Nowhere,
            _ => OverlayFocusOwner.Elsewhere,
        };
    }

    /// <summary>閉じたあとに戻すとき: 持ち主が無い・窓そのもの = どこにも無い、閉じた (外れた) 中身の中 = 中身、ほか = よそ。</summary>
    private static OverlayFocusOwner OwnerForReturn(UIElement closedContent) => FocusedNow() switch
    {
        null or Window => OverlayFocusOwner.Nowhere,
        DependencyObject d when IsWithin(d, closedContent) => OverlayFocusOwner.Content,
        _ => OverlayFocusOwner.Elsewhere,
    };

    private static bool IsWithin(DependencyObject d, UIElement root)
    {
        for (var x = d; x is not null; x = VisualTreeUtil.ParentOf(x))
        {
            if (ReferenceEquals(x, root))
            {
                return true;
            }
        }
        return false;
    }

    // ---- 閉じる条件 ----

    private void OnShieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 下の要素へ渡さない (今の Popup と同じく、最初の押下は閉じるだけ)
        e.Handled = true;
        PressOutside();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _window))
        {
            return;
        }
        Unhook();
        _window = window;
        if (window is not null)
        {
            window.Deactivated += OnWindowDeactivated;
            window.Closing += OnWindowClosing;
            window.SizeChanged += OnWindowSizeChanged;
            window.KeyDown += OnWindowKeyDown;
            window.AddHandler(PreviewMouseUpEvent, new MouseButtonEventHandler(OnWindowPreviewMouseUp), handledEventsToo: true);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CloseCore(OverlayCloseReason.WindowClosing);
        DropAfterRelease();
        Unhook();
    }

    private void Unhook()
    {
        if (_window is { } old)
        {
            old.Deactivated -= OnWindowDeactivated;
            old.Closing -= OnWindowClosing;
            old.SizeChanged -= OnWindowSizeChanged;
            old.KeyDown -= OnWindowKeyDown;
            old.RemoveHandler(PreviewMouseUpEvent, new MouseButtonEventHandler(OnWindowPreviewMouseUp));
            _window = null;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        // ほかのアプリへ移った: 待っていたフォーカスの処理も捨てる (窓の外の入力を奪わない)
        DropAfterRelease();
        CloseCore(OverlayCloseReason.WindowDeactivated);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => CloseCore(OverlayCloseReason.WindowResized);

    /// <summary>窓を閉じ始めた (表示が隠れて持ち主が自分で閉じるより先に)。閉じるのが取りやめになっても、小窓は閉じたまま (非アクティブ化と同じ)。</summary>
    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        DropAfterRelease();
        CloseCore(OverlayCloseReason.WindowClosing);
    }

    /// <summary>中身が処理しなかった Esc (泡立ち)。</summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _content is not null)
        {
            e.Handled = true;
            CloseCore(OverlayCloseReason.Escape);
        }
    }

    private void OnWindowPreviewMouseUp(object sender, MouseButtonEventArgs e) => NotifyMouseReleased();

    private void OnAnchorIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            CloseCore(OverlayCloseReason.AnchorGone);
        }
    }

    private void OnAnchorUnloaded(object sender, RoutedEventArgs e) => CloseCore(OverlayCloseReason.AnchorGone);

    /// <summary>配置のたび (どこかの): 基準が外れていれば閉じる (配置の外で)、動いていれば置き直す。</summary>
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (_anchor is not { } anchor)
        {
            return;
        }
        if (!TryAnchorRect(anchor, out var rect))
        {
            QueueClose(OverlayCloseReason.AnchorGone);
            return;
        }
        if (rect != _anchorRect)
        {
            InvalidateMeasure();
        }
    }

    private void QueueClose(OverlayCloseReason reason)
    {
        if (_closeQueued)
        {
            return;
        }
        _closeQueued = true;
        var content = _content;
        Dispatcher.BeginInvoke(() =>
        {
            _closeQueued = false;
            if (content is not null && ReferenceEquals(_content, content))
            {
                CloseCore(reason);
            }
        }, DispatcherPriority.Send);
    }

    /// <summary>
    /// 基準の矩形 (この層の座標)。基準が窓から外れている・見えていないなら false。大きさ 0 に置かれた基準 (隠れたタブが無くなって大きさ 0 で置いた
    /// 「他 N ▾」。見えたまま) は、前の矩形があればそれを使う (中身をタブの列の左上へ飛ばさない)。
    /// </summary>
    private bool TryAnchorRect(FrameworkElement anchor, out Rect rect)
    {
        rect = Rect.Empty;
        if (!anchor.IsVisible || PresentationSource.FromVisual(anchor) is null || PresentationSource.FromVisual(this) is null)
        {
            return false;
        }
        try
        {
            rect = anchor.TransformToVisual(this).TransformBounds(new Rect(anchor.RenderSize));
            if (rect.Width <= 0 && rect.Height <= 0 && !_anchorRect.IsEmpty)
            {
                rect = _anchorRect;
            }
            return true;
        }
        catch (InvalidOperationException)
        {
            // 共通の祖先が無い (窓から外れた)
            return false;
        }
    }

    // ---- 配置 ----

    protected override Size MeasureOverride(Size availableSize)
    {
        using var scope = UiScope.Enter(UiScopes.OverlayPlace);
        MeasurePasses++;
        _shield.Measure(availableSize);
        _placed = false;
        if (_content is not null && _anchor is { } anchor && TryAnchorRect(anchor, out var a)
            && !double.IsInfinity(availableSize.Width) && !double.IsInfinity(availableSize.Height))
        {
            // 位置と使える高さはここ (測定の中) で決め、入らなければここで測り直す。配置の中で別の制約で測り直すと、希望の大きさが変わるたびに
            // 層の測定が無効になり、測定と配置が止まらなくなった (Task 2 の修正 S1: 3 秒で 41771 回)。測定の中なら親への知らせは来ない
            _frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _natural = _frame.DesiredSize;
            _anchorRect = a;
            var box = new OverlayBox(a.X, a.Y, a.Width, a.Height);
            // 最初の配置で側 (上 / 下) を決め、閉じるまでその側を保つ (上なら上端も。絞り込みで行が減っても下へ飛び移らない。修正 S8)
            var spot = _opened is { } opened
                ? OverlayPlacement.Keep(availableSize.Width, availableSize.Height, box, _natural.Width, _natural.Height, _align, _gap, opened)
                : OverlayPlacement.Place(availableSize.Width, availableSize.Height, box, _natural.Width, _natural.Height, _align, _gap);
            _opened ??= spot;
            var height = _natural.Height;
            if (height > spot.MaxHeight)
            {
                // 入らない: 使える高さで測り直す (一覧は中でスクロールする)
                _frame.Measure(new Size(double.PositiveInfinity, spot.MaxHeight));
                height = Math.Min(_frame.DesiredSize.Height, spot.MaxHeight);
            }
            LastSpot = spot;
            var dpi = VisualTreeHelper.GetDpi(this);
            ContentRect = new Rect(Math.Round(spot.Left * dpi.DpiScaleX) / dpi.DpiScaleX, Math.Round(spot.Top * dpi.DpiScaleY) / dpi.DpiScaleY,
                _natural.Width, height);
            _placed = true;
        }
        else
        {
            _frame.Measure(default);
        }
        // 行の高さに影響しない (中身は全部の行の上に重なるだけ)
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var scope = UiScope.Enter(UiScopes.OverlayPlace);
        ArrangePasses++;
        _shield.Arrange(new Rect(finalSize));
        // 置くだけ (測り直さない)。位置は測定で決めてある
        _frame.Arrange(_content is not null && _placed ? ContentRect : new Rect(0, 0, 0, 0));
        return finalSize;
    }
}
