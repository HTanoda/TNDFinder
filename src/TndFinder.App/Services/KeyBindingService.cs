using System.Text;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;

namespace TndFinder.App.Services;

/// <summary>キーを押したときのキーボード フォーカスの場所 (<see cref="KeyBindingService.ShouldHandle"/> の判断に使う)。</summary>
public enum KeyFocusKind
{
    /// <summary>下のどれでもない (ツールバー・タブバー・フォーカス無しなど)。</summary>
    Other,

    /// <summary>一覧 (FileListView) の中 (入力欄を除く)。</summary>
    List,

    /// <summary>フォルダーツリーの中。</summary>
    Tree,

    /// <summary>入力欄 (アドレスの編集・フィルタ・名前の変更)。</summary>
    TextBox,
}

/// <summary>
/// キー・マウスの割当 (設計書 6.15、<see cref="Keymap"/>) をコマンド (<see cref="CommandRegistry"/>) につなぐ。
/// ウィンドウの PreviewKeyDown でジェスチャ文字列 (<c>Ctrl+Shift+Alt+Key</c>) を組み立てて引く。
/// WPF の KeyGesture は修飾なしの Back / Delete を受け付けないので使わない。
/// マウスは XButton1 / XButton2 をウィンドウの PreviewMouseDown、Middle を泡立ちの MouseDown で拾う
/// (中クリックはタブバー・一覧・バーが先に処理して Handled にする)。割当の無いジェスチャは何もせず通す。
/// フォーカスの規則は <see cref="ShouldHandle"/> にまとめる。
/// </summary>
public sealed class KeyBindingService
{
    private Keymap _keymap;
    private readonly CommandRegistry _registry;
    private Window? _window;
    private MainViewModel? _main;
    private PaneViewModel? _lastActivePane;
    private bool _focusPending;
    // 積んだ頼みのあとに、アクティブなペインが替わった (OnMainPropertyChanged が立て、積んだ仕事が走った時と取り消した時に下ろす)
    private bool _activePaneChanged;

    /// <summary>一覧へのフォーカスの頼みが積まれて、まだ実行されていない (確認用ハーネスが読む)。</summary>
    internal bool HasPendingFocusRequest => _focusPending;
    // 積んだ頼みの世代。Run が進めると、それより前に積んだ頼みは走らない (小窓を開いたコマンドのあと)
    private int _focusGeneration;

    public KeyBindingService(Keymap keymap, CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(keymap);
        ArgumentNullException.ThrowIfNull(registry);
        _keymap = keymap;
        _registry = registry;
    }

    /// <summary>
    /// 修飾キーの状態の読み口 (既定は実キーボードの <see cref="Keyboard.Modifiers"/>)。確認用ハーネスが差し替えて、
    /// 本物の経路 (ウィンドウの PreviewKeyDown → Handled) に Ctrl / Alt 付きのキーを流すために使う。
    /// </summary>
    internal Func<ModifierKeys> ModifiersSource { get; set; } = () => Keyboard.Modifiers;

    /// <summary>
    /// 窓の上のアドレスの行 (R09。<c>App</c> が <see cref="Attach"/> のあとに入れる)。この中の押下はペインの押下と同じに一覧へのフォーカスを積み、
    /// この中に在るフォーカスは、ペインの中に在るのと同じに扱う (設計書 2026-12-03 の 5.2)。
    /// </summary>
    internal FrameworkElement? TopAddressRow { get; set; }

    /// <summary>キーボード フォーカスの持ち主の読み口 (<see cref="FocusActivePaneList"/> が読む。確認用ハーネスが差し替える。<see cref="ModifiersSource"/> と同じ形)。</summary>
    internal Func<IInputElement?> FocusedElementSource { get; set; } = () => Keyboard.FocusedElement;

    /// <summary>ウィンドウにつなぐ。1 回だけ呼ぶ。</summary>
    public void Attach(Window window, MainViewModel main)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(main);
        if (_window is not null)
        {
            throw new InvalidOperationException("Already attached.");
        }
        _window = window;
        _main = main;
        _lastActivePane = main.ActivePane;
        window.PreviewKeyDown += OnPreviewKeyDown;
        window.PreviewMouseDown += OnPreviewMouseDown;
        window.MouseDown += OnMouseDown;
        main.PropertyChanged += OnMainPropertyChanged;
    }

    // ---- アクティブなペインとキーボード (feedback-1 最終修正 I2) ----

    /// <summary>
    /// キーはアクティブなペインへ: ペインがアクティブになったら (どの方法でも: ペインのどこかを押す・タブバー・アドレスバー・Ctrl+1〜6・F6・
    /// グループの切り替え・タブの移動)、キーボード フォーカスがそのペインの中に無ければ、そのペインの一覧へ移す (<see cref="FocusActivePaneList"/>)。
    /// MainViewModel は Sync のたびに ActivePane を通知するので、入れ替わったときだけ動く。
    /// </summary>
    private void OnMainPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.ActivePane) || _main is null || ReferenceEquals(_main.ActivePane, _lastActivePane))
        {
            return;
        }
        _lastActivePane = _main.ActivePane;
        // 替わった: 上の行の欄にフォーカスが在っても、新しいアクティブなペインの一覧へ移す (上の行は、もう見ていないタブの物。計画の Review Focus 5)
        _activePaneChanged = true;
        ScheduleFocusActivePaneList();
    }

    /// <summary>配置が済んでから (Loaded の優先度: 押下の処理と、その場でフォーカスを取る要素の後、次に積まれたキーの前) 一覧へ。</summary>
    private void ScheduleFocusActivePaneList()
    {
        if (_window is null || _focusPending)
        {
            return;
        }
        _focusPending = true;
        var generation = _focusGeneration;
        _window.Dispatcher.InvokeAsync(() =>
        {
            if (generation != _focusGeneration)
            {
                return; // 取り消し済み (_focusPending は取り消した側が戻した)
            }
            _focusPending = false;
            var paneChanged = _activePaneChanged;
            _activePaneChanged = false;
            FocusActivePaneList(paneChanged);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>今の割当。</summary>
    public Keymap Keymap => _keymap;

    /// <summary>
    /// 割当を差し替える (持ち運びの読み込みのあと。<see cref="SettingsApplier.ReloadKeymap"/>)。次のキーから新しい割当で引く。
    /// keymap.json を手で編集したときは、次の起動で読み込まれる (ファイルの見張りはしない)。
    /// </summary>
    public void Reload(Keymap keymap)
    {
        ArgumentNullException.ThrowIfNull(keymap);
        _keymap = keymap;
    }

    // ---- キー ----

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // IME が処理中のキー・デッドキーは IME / 入力欄のもの
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed)
        {
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (HandleKey(key, ModifiersSource(), Keyboard.FocusedElement, e.IsRepeat))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// キー 1 つを処理する。割当があり、フォーカスの規則が通したら実行して true (呼び出し側は Handled にする)。
    /// コマンドが今は実行できない (CanRun が false) ときも true: 割り当てたキーが別の動作 (一覧のタブ移動・メニューのアクセスキー) に落ちないように。
    /// 確認用ハーネスからも呼ぶ (修飾キーを実キーボードの状態に頼らず渡すため)。
    /// <paramref name="isRepeat"/> はキーの繰り返し (押し続け)。「元に戻す」と「貼り付け」は、繰り返しでは実行せずに true (処理済み) を返す。
    /// </summary>
    public bool HandleKey(Key key, ModifierKeys modifiers, IInputElement? focused, bool isRepeat)
    {
        if (_main is null)
        {
            return false;
        }
        // マウスと同じに、アクティブでないペインの中で押したキーは、先にそのペインをアクティブにする (上の行がそのタブへ結び替わる。R09 Task 7b)。
        // 修飾キーだけ (続く Ctrl+数字の前に一瞬アクティブにしない) と Tab (通り過ぎるだけ) は除く
        if (key != Key.Tab && GestureFor(key, ModifierKeys.None) is not null
            && Locate(focused as DependencyObject).Pane is { IsActive: false } inactive)
        {
            inactive.ActivateCommand.Execute(null);
        }
        var gesture = GestureFor(key, modifiers);
        if (gesture is null || _keymap.CommandFor(gesture) is not { } id)
        {
            return false;
        }
        var (kind, pane) = Locate(focused as DependencyObject);
        if (!ShouldHandle(id, key, modifiers, kind))
        {
            return false;
        }
        if (isRepeat && id is CommandIds.EditUndo or CommandIds.ListPaste or CommandIds.PaneSwapNext or CommandIds.PaneSwapPrev)
        {
            // キーの繰り返し (押し続け) では、元に戻す・貼り付け・ペインの入れ替えを実行しない (1 回押すごとに 1 つ。設計書 2026-11-18 の 9.1)。
            // ほかの動作に落とさないよう処理済みにする。ほかのコマンドの繰り返しは今までどおり
            return true;
        }
        Run(id, pane);
        return true;
    }

    /// <summary>
    /// フォーカスの規則。Ctrl / Alt を含むジェスチャを「和音」と呼ぶ。
    /// (1) 入力欄にフォーカスがあるときは和音だけ (Back・Delete・F2・F5・F6・Enter・Esc・Tab・矢印・文字・Shift だけの組み合わせは入力欄へ)。Alt+D は入力欄からも効く。
    ///     ただし文字の編集の和音 (Ctrl だけ + C / X / V / A / Z / Y / Insert) は、何に割り当てていても入力欄へ (コピー・貼り付けは文字の操作のまま)。
    /// (2) ツリーにフォーカスがあるときは、和音でない Enter・矢印・Back・Home/End・PageUp/PageDown・Space をツリーへ通す。
    /// (3) 和音でない「上へ」「削除」「名前の変更」(既定は Back / Delete / F2) は一覧にフォーカスがあるときだけ
    ///     (設計書の「Backspace (一覧上)」。ツリーやタブバーで Delete を押して一覧の選択を消さないように)。
    /// (4) 「コピー」「切り取り」「貼り付け」「削除」(既定は Ctrl+C / Ctrl+X / Ctrl+V / Delete と Ctrl+D) は、和音でも一覧にフォーカスがあるときだけ
    ///     (ツリーやアドレスバーで押して、見ていない一覧の選択をコピーしたり、一覧のフォルダーへ貼り付けたり、削除したりしないように)。
    /// (5) 「元に戻す」(既定は Ctrl+Z) は、一覧かツリーにフォーカスがあるときだけ (入力欄では欄の文字の「元に戻す」、タブバー・ツールバーなどでは何もしない)。
    /// </summary>
    public static bool ShouldHandle(string commandId, Key key, ModifierKeys modifiers, KeyFocusKind focus)
    {
        var chord = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0;
        if (commandId == CommandIds.EditUndo && focus is not (KeyFocusKind.List or KeyFocusKind.Tree))
        {
            // (5) 元に戻すは、一覧かツリーのときだけ (見ていない所で押して、ファイルが動かないように)。入力欄では欄の「元に戻す」へ通す
            return false;
        }
        if (focus != KeyFocusKind.List && commandId is CommandIds.ListCopy or CommandIds.ListCut or CommandIds.ListPaste or CommandIds.ListDelete)
        {
            // (4) 入力欄の分かれ道 (和音なら通す) より先に見る: 入力欄で Ctrl+D を押して、一覧の選択を削除しないように
            return false;
        }
        if (focus == KeyFocusKind.TextBox)
        {
            return chord && !IsTextEditingChord(key, modifiers);
        }
        if (focus == KeyFocusKind.Tree && !chord && IsTreeNavigationKey(key))
        {
            return false;
        }
        if (!chord && focus != KeyFocusKind.List
            && commandId is CommandIds.NavUp or CommandIds.ListDelete or CommandIds.ListRename)
        {
            return false;
        }
        return true;
    }

    private static bool IsTreeNavigationKey(Key key) => key is Key.Enter or Key.Up or Key.Down or Key.Left or Key.Right
        or Key.Back or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space;

    /// <summary>TextBox が自分で使う編集の和音 (コピー・切り取り・貼り付け・すべて選択・元に戻す・やり直し)。</summary>
    private static bool IsTextEditingChord(Key key, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.Control
        && key is Key.C or Key.X or Key.V or Key.A or Key.Z or Key.Y or Key.Insert;

    /// <summary>
    /// キーと修飾キーからジェスチャ文字列 (<c>Ctrl+Shift+Alt+Key</c>、キー名は WPF の Key の名前)。
    /// 修飾キーだけの押下と Windows キーを含む組み合わせは null (OS のショートカットを横取りしない)。
    /// 同じ値に名前が 2 つある Key (Return / Enter、Prior / PageUp、Oem1 / OemSemicolon など) は既定のキー割当と同じ側の名前にそろえる。
    /// </summary>
    public static string? GestureFor(Key key, ModifierKeys modifiers)
    {
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
        {
            return null;
        }
        return Compose(KeyName(key), modifiers);
    }

    /// <summary>マウスのボタンのジェスチャ文字列 (<c>XButton1</c>、<c>Ctrl+Middle</c> など)。Windows キーを含む組み合わせは null。</summary>
    public static string? GestureFor(MouseButton button, ModifierKeys modifiers) => Compose(button.ToString(), modifiers);

    private static string? Compose(string name, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Windows) != 0)
        {
            return null;
        }
        var sb = new StringBuilder();
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            sb.Append("Ctrl+");
        }
        if ((modifiers & ModifierKeys.Shift) != 0)
        {
            sb.Append("Shift+");
        }
        if ((modifiers & ModifierKeys.Alt) != 0)
        {
            sb.Append("Alt+");
        }
        return sb.Append(name).ToString();
    }

    private static string KeyName(Key key) => key switch
    {
        Key.Enter => "Enter",
        Key.PageUp => "PageUp",
        Key.PageDown => "PageDown",
        Key.CapsLock => "CapsLock",
        Key.PrintScreen => "PrintScreen",
        Key.OemSemicolon => "OemSemicolon",
        Key.OemQuestion => "OemQuestion",
        Key.OemTilde => "OemTilde",
        Key.OemOpenBrackets => "OemOpenBrackets",
        Key.OemPipe => "OemPipe",
        Key.OemCloseBrackets => "OemCloseBrackets",
        Key.OemQuotes => "OemQuotes",
        Key.OemBackslash => "OemBackslash",
        _ => key.ToString(),
    };

    // ---- マウス ----

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (PreviewMouseDownCore(e.ChangedButton, e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
        }
    }

    /// <summary><see cref="OnPreviewMouseDown"/> の中身 (確認用ハーネスも直接呼ぶ。合成入力は使わない)。処理済みにするなら true。</summary>
    internal bool PreviewMouseDownCore(MouseButton button, DependencyObject? source)
    {
        // 重ね層 (「＋」・「他 N ▾」の一覧) の外側の面の押下は、層を閉じるだけ (戻る・進むもしない。窓のトンネルは面より先に来る。feedback-3 H10)
        if (OverlayHost.IsShield(source))
        {
            return false;
        }
        // ペインのどこを押しても (すでにアクティブなペインでも)、キーはそのペインへ。押した要素が自分でフォーカスを取ったら
        // (絞り込み欄・アドレスの編集・名前の変更の欄・一覧の行) フォーカスはペインの中にあるので動かさない
        // 窓の上のアドレスの行もペインと同じ (戻る・進む・段の押下のあと、一覧へ。R09、設計書 2026-12-03 の 5.2)
        if (PaneAt(source) is not null || IsInTopAddressRow(source))
        {
            ScheduleFocusActivePaneList();
        }
        return button is MouseButton.XButton1 or MouseButton.XButton2 && HandleMouse(button, ModifiersSource(), source);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 泡立ち: タブバー・一覧・バーが中クリックを使ったら (Handled) ここへは来ない
        if (e.ChangedButton == MouseButton.Middle
            && HandleMouse(e.ChangedButton, ModifiersSource(), e.OriginalSource as DependencyObject))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// マウスのボタン 1 つを処理する。割当があれば、押した場所のペイン (無ければアクティブなペイン) を対象に実行して true。
    /// 押した場所のペインがアクティブでなければ先にアクティブにする (ペインのどこを押してもアクティブになるのと同じ)。
    /// </summary>
    public bool HandleMouse(MouseButton button, ModifierKeys modifiers, DependencyObject? source)
    {
        if (_main is null || GestureFor(button, modifiers) is not { } gesture || _keymap.CommandFor(gesture) is not { } id)
        {
            return false;
        }
        var pane = PaneAt(source);
        if (pane is { IsActive: false })
        {
            pane.ActivateCommand.Execute(null);
        }
        Run(id, pane);
        return true;
    }

    // ---- 実行 ----

    private void Run(string id, PaneViewModel? pane)
    {
        var main = _main!;
        // 窓の中の重ね層 (「＋」・「他 N ▾」の一覧) が開いていたら、命令の前に閉じる (feedback-3 Task 2 の修正 S3。命令として実行されるキー・マウスはどれもここを通る。
        // 欄が自分で使うキー (文字・編集の和音・Tab・Esc・Enter・矢印) は ShouldHandle で欄へ通すので、ここまで来ない)
        var host = _window is null ? null : OverlayHost.Find(_window);
        var closedOverlay = host?.CloseForCommand() == true;
        var ctx = pane?.ActiveTab is { } tab ? main.ContextFor(tab) : main.ContextForActive();
        _registry.Run(id, ctx);
        if (id is CommandIds.ListFilter or CommandIds.NavEditAddress)
        {
            // 上の行へフォーカスを入れる命令は、先に替わったペインより後に出た物: 積んだ仕事に「替わった」で上の行の欄を奪わせない (R09 Task 7b)
            _activePaneChanged = false;
        }
        // コマンドが小窓 (検索の窓など) を開いたら、その小窓がキーボードの持ち主: 一覧へは頼まず、先に積まれた頼み
        // (ペインの押下・アクティブなペインの切り替わり) も取り消す (設計書 2026-11-23 の 5.5)
        if (host?.IsOpen == true)
        {
            _focusGeneration++;
            _focusPending = false;
            _activePaneChanged = false;
            return;
        }
        // 重ね層を閉じた (欄が窓の木から外れ、キーボードのフォーカスが窓そのものに落ちた) ときも、命令のあとで一覧へ (最終レビュー C の 3。
        // 自分でフォーカスを入れる命令 (Ctrl+E・Alt+D など) は、既にある規則「フォーカスがペインの中・別の窓にあれば動かさない」で動かさない)
        if (closedOverlay || id is CommandIds.GroupNext or CommandIds.GroupPrev || (id.StartsWith("pane.", StringComparison.Ordinal) && id is not (CommandIds.PaneSwapNext or CommandIds.PaneSwapPrev)))
        {
            // (ペインの入れ替えは、アクティブなペインが変わらず、フォーカスも動かさない: 一覧へは頼まない)
            // ペイン・グループを切り替えたら、キーボードも新しいアクティブなペインの一覧へ (F6 を続けて押せるように)。
            // アクティブなペインが変わらなくても (Ctrl+1 で今のペイン)、フォーカスがツリーなどにあれば一覧へ
            ScheduleFocusActivePaneList();
        }
    }

    /// <summary>
    /// アクティブなペインの一覧へキーボード フォーカスを移す。すでにそのペインの中にあれば動かさない (押した入力欄・名前の変更の欄が勝つ)。
    /// 選択もスクロールの位置も変えない (<see cref="FileListView.FocusForActivation"/>)。フォーカスが別のウィンドウ (設定画面・取り込み) にあるときは取らない。
    /// ウィンドウがフォーカスを持っていない (ほかのアプリ・メッセージボックスの間) ときはウィンドウの論理フォーカスだけを移し、
    /// 戻ってきたときにそこへキーボードが戻るようにする (ほかのウィンドウからフォーカスを奪わない)。
    /// </summary>
    private void FocusActivePaneList(bool activePaneChanged)
    {
        if (_window is null || _main?.ActivePane is not { } active)
        {
            return;
        }
        var focused = FocusedElementSource() as DependencyObject;
        // 上の行の中のフォーカスは、ペインの中に在るのと同じに扱う (Ctrl+E・Alt+D で入れたフォーカスを奪わない。設計書 2026-12-03 の 5.2)。
        // ただし、アクティブなペインが替わったときは一覧へ (上の行に残ると、打った文字が見ていないタブの絞り込みになる)
        if (!activePaneChanged && IsInTopAddressRow(focused))
        {
            return;
        }
        var view = FindVisual<PaneView>(_window, v => ReferenceEquals(v.DataContext, active) && v.IsVisible);
        // フォーカスの持ち主は読み口からも見る (製品では IsKeyboardFocusWithin と同じ答え。確認用ハーネスは読み口だけを差し替える)
        if (view is null || view.IsKeyboardFocusWithin || (focused is not null && IsInside(focused, view)) || view.FileList.Visibility != Visibility.Visible)
        {
            return;
        }
        if (focused is not null && Window.GetWindow(focused) is { } owner && !ReferenceEquals(owner, _window))
        {
            return;
        }
        if (focused is null)
        {
            // キーボードはこのウィンドウに無い: 論理フォーカスがもうこのペインの中なら (戻ってきたときにそこへ戻る) そのまま
            if (FocusManager.GetFocusedElement(_window) is not DependencyObject logical || !IsInside(logical, view))
            {
                view.FileList.FocusForActivation(_window);
            }
            return;
        }
        view.FileList.FocusForActivation(null);
    }

    private bool IsInTopAddressRow(DependencyObject? element) => element is not null && TopAddressRow is { } row && IsInside(element, row);

    private static bool IsInside(DependencyObject element, DependencyObject root)
    {
        for (var d = element; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (ReferenceEquals(d, root))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>フォーカスのある要素の種類と、それを含むペイン (ペインの外なら null)。</summary>
    internal static (KeyFocusKind Kind, PaneViewModel? Pane) Locate(DependencyObject? focused)
    {
        if (focused is null)
        {
            return (KeyFocusKind.Other, null);
        }
        var kind = focused is TextBoxBase ? KeyFocusKind.TextBox : KeyFocusKind.Other;
        PaneViewModel? pane = null;
        for (var d = focused; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (kind == KeyFocusKind.Other)
            {
                if (d is FileListView)
                {
                    kind = KeyFocusKind.List;
                }
                else if (d is FolderTree)
                {
                    kind = KeyFocusKind.Tree;
                }
            }
            if (d is PaneView { DataContext: PaneViewModel p })
            {
                pane = p;
                break;
            }
        }
        return (kind, pane);
    }

    private static PaneViewModel? PaneAt(DependencyObject? source)
    {
        for (var d = source; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (d is PaneView { DataContext: PaneViewModel p })
            {
                return p;
            }
        }
        return null;
    }

    /// <summary>見える木を深さ優先で歩き、<paramref name="match"/> に合う最初の <typeparamref name="T"/> (根そのものは見ない)。MainWindow も使う。</summary>
    internal static T? FindVisual<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t && match(t))
            {
                return t;
            }
            if (FindVisual(child, match) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
