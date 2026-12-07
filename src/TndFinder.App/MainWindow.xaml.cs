using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;
using TndFinder.Storage;

namespace TndFinder.App;

public partial class MainWindow : Window
{
    private const string Module = "window";
    private const double MinVisible = 100;

    /// <summary>
    /// ペインを並べる領域 (PaneGrid) の外周の余白 (ui-refresh Task 5、設計 5.5 の「本体の右と下に余白 8」)。カードの外の輪 (非アクティブでは
    /// Base で見えない。100 % と 125 % で 1 デバイス px) の分だけ 8 より小さくして、見える枠 (Stroke) が 8 内側に来るようにする。
    /// ペインどうしの間隔も同じ考えで <see cref="Controls.SplitGrid.SplitterThickness"/> = 6 (見える枠の間が 8)。
    /// </summary>
    private const double PaneGridInset = 7;

    private readonly MainViewModel _main;
    private readonly AppSettings _settings;
    private readonly SettingsSaver _saver;
    private readonly AppLog _log;

    /// <param name="saver">settings.json の保存の窓口 (ツリーの幅・表示などを 500 ms まとめてワーカーで書く。終了時の書き込みは App が行う)。</param>
    public MainWindow(MainViewModel main, AppSettings settings, SettingsSaver saver, AppLog log)
    {
        _main = main;
        _settings = settings;
        _saver = saver;
        _log = log;
        InitializeComponent();
        // 窓の中の重ね層 (「＋」と「他 N ▾」の一覧。feedback-3 H10)。TabStrip / BreadcrumbBar が OverlayHost.Find で引く
        OverlayHost.SetHost(this, OverlayLayer);
        UpdateTopBreadcrumbEnabled();
        ApplyTitleBarMode(settings.Appearance.CustomTitleBar);
        // 表示を残す親タブの数 (tabs.keptGroups、feedback-2 H02)。最初のペインの組を作る前 (DataContext の前) に 1 回だけ入れる。次の起動から反映
        PaneGrid.MaxSets = settings.Tabs.KeptGroups;
        PaneGrid.Log = log;
        DataContext = main;
        // 確認と知らせは Dialogs.Current を通す (App.OnStartup が入れる。この窓は差し替えの口に触らない)
        _treeWidthTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => SaveTreeWidth(), Dispatcher);
        _treeWidthTimer.Stop();
        main.Tree.ToggleRequested += (_, _) => ToggleTree();
        main.SidePaneCheckRequested += OnSidePaneCheckRequested;
        main.Tree.SettingsChanged += (_, _) => SaveSettings();
        main.PaneGestureInProgress = PaneGestureInProgress;
        // 隠し項目の表示の切り替え (右クリックの「表示」・ツールバー・コマンド。0.2.4 K05)
        main.SettingsSaveRequested += (_, _) => SaveSettings();
        ApplyTreeSettings();
        ApplyListDensity();
        ApplyBarSettings();
        RestoreWindowBounds();
        SourceInitialized += OnSourceInitializedHookDevices;
        Closing += OnClosing;
    }

    /// <summary>
    /// タブのドラッグ・ペインのドラッグ・矩形選択・名前の変更の途中か (ペインの入れ替えを断る判定。<see cref="MainViewModel.PaneGestureInProgress"/> につなぐ)。
    /// 印を立てて下ろす作りにせず、そのとき表示を読む (下ろし忘れで入れ替えが断られ続けないように)。
    /// </summary>
    private bool PaneGestureInProgress() =>
        Visuals<TabStrip>(PaneGrid).Any(s => s.IsDragging || s.IsPaneDragging)
        || Visuals<FileListView>(PaneGrid).Any(l => l.IsMarqueeActive || l.IsRenameActive);

    /// <summary>
    /// 見えている要素の中の <typeparamref name="T"/> (見つけた物の中へは下りない)。背後に残した親タブの表示 (畳まれた入れ物) と、一覧の行はなめない。
    /// </summary>
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { IsVisible: false })
            {
                continue;
            }
            if (child is T t)
            {
                yield return t;
                continue;
            }
            foreach (var d in Visuals<T>(child))
            {
                yield return d;
            }
        }
    }

    // 窓の地 (feedback-1 Task 9): 帯 (ThemeService.BaseKey) を不透明の色で塗るので、Task 20d の「ライトで Mica が当たっていれば
    // 窓の地を透明にして Mica を見せる」処理はやめた。この窓は DWM の背景の種類を読みも書きもしない。

    // ---- バー (Task 20) ----

    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int WmClipboardUpdate = 0x031D;

    // クリップボードの知らせの聞き手を登録した窓 (閉じる時に外す。登録していなければ Zero)
    private IntPtr _clipboardListenerHwnd;

    /// <summary>
    /// クリップボードが変わった知らせ (WM_CLIPBOARDUPDATE) の聞き手を登録したか (N01。確認用ハーネスの場面が、ハーネスのプロセスでは false であることを見る)。
    /// </summary>
    internal bool ClipboardListenerRegistered { get; private set; }

    /// <summary>
    /// 切り取りの印 (N01、設計書 2026-11-21 の 4.1) の見直しのために、クリップボードが変わった知らせを受ける。クリップボードは開かない (知らせを受けるだけ)。
    /// 確認用ハーネスのプロセス (<see cref="CutMarkService.IsolateForHarness"/>) では登録しない (利用者のコピーで場面の結果が変わらないように。設計書 5 章の 5)。
    /// 失敗は WARN を 1 行 (薄い表示が戻らないことがあるだけで、ほかの動きは変わらない)。
    /// </summary>
    private void HookClipboardListener(IntPtr hwnd)
    {
        if (CutMarkService.IsolateForHarness || hwnd == IntPtr.Zero)
        {
            return;
        }
        if (AddClipboardFormatListener(hwnd))
        {
            _clipboardListenerHwnd = hwnd;
            ClipboardListenerRegistered = true;
            Closed += OnClosedRemoveClipboardListener;
            return;
        }
        _log.Warn(Module, $"クリップボードの知らせを受けられません。切り取った項目の薄い表示が戻らないことがあります (エラー {System.Runtime.InteropServices.Marshal.GetLastPInvokeError()})");
    }

    private void OnClosedRemoveClipboardListener(object? sender, EventArgs e)
    {
        Closed -= OnClosedRemoveClipboardListener;
        if (_clipboardListenerHwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_clipboardListenerHwnd);
            _clipboardListenerHwnd = IntPtr.Zero;
            ClipboardListenerRegistered = false;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    /// <summary>
    /// どのバーも <c>Features.*</c> で隠す (ツールバーは常に出す)。ドライブバーは出ているときだけドライブの一覧を読ませる。
    /// </summary>
    internal void ApplyBarSettings()
    {
        var f = _settings.Features;
        DriveBarView.Visibility = f.DriveBar ? Visibility.Visible : Visibility.Collapsed;
        DriveBarDivider.Visibility = f.DriveBar ? Visibility.Visible : Visibility.Collapsed;
        FavoritesRow.Visibility = f.FavoritesBar ? Visibility.Visible : Visibility.Collapsed;
        StatusBarRow.Visibility = f.StatusBar ? Visibility.Visible : Visibility.Collapsed;
        _main.DriveBar.IsShown = f.DriveBar;
        // 接続の丸はドライブのボタンに出る。ドライブのバーを隠しているときだけ、ステータスバーに出す (状態がどこにも出なくなるのを避ける)
        _main.StatusBar.ShowChips = !f.DriveBar;
    }

    /// <summary>
    /// シェルのドロップ受けのリンクの受け口: この画面上の点 (物理ピクセル) が「お気に入りの受け口」(お気に入りバーか、左ペインの
    /// お気に入りのリスト。どちらも出ているときだけ) の上か。OLE のドラッグの最中に UI スレッドで呼ばれる (当たり判定だけ)。
    /// </summary>
    internal bool IsOverFavoritesSink(System.Drawing.Point screenPt) =>
        IsOver(FavoritesRow, screenPt) || IsOver(FavoritesListView, screenPt);

    private static bool IsOver(FrameworkElement sink, System.Drawing.Point screenPt)
    {
        // IsVisible: 自身と祖先 (左ペインごと隠したとき) のどれも隠れていない
        if (!sink.IsVisible)
        {
            return false;
        }
        try
        {
            var p = sink.PointFromScreen(new Point(screenPt.X, screenPt.Y));
            return p.X >= 0 && p.Y >= 0 && p.X < sink.ActualWidth && p.Y < sink.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            // PresentationSource が無い (閉じかけ)。
            return false;
        }
    }

    /// <summary>USB の抜き差し・ネットワーク ドライブの割り当ての変更 (WM_DEVICECHANGE) でドライブの一覧を読み直す (500 ms まとめる)。</summary>
    private void OnSourceInitializedHookDevices(object? sender, EventArgs e)
    {
        SourceInitialized -= OnSourceInitializedHookDevices;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        HookClipboardListener(hwnd);
        if (_chrome is not null)
        {
            // 前回が最大化 (RestoreWindowBounds) なら、最初から「元に戻す」の印と最大化の余白にする
            OnWindowStateChangedForTitleBar();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 重ね層が開いていれば、非クライアント領域の押下 (タイトルバー・縁・操作ボタン。OS 標準のタイトルバーでも) は閉じるだけ (既定の処理へ渡さない)
        if (OverlayLayer.OnNonClientMessage(msg))
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WmDeviceChange && (int)(long)wParam is DbtDeviceArrival or DbtDeviceRemoveComplete)
        {
            OnDeviceChanged();
        }
        if (msg == WmClipboardUpdate)
        {
            // 切り取りの印の見直し (N01、設計書 2026-11-21 の 4.1)。印が無ければ何も読まずに戻る。投げない。ほかの処理へも渡す (handled は立てない)
            _main.Services?.CutMarks.On(TndFinder.Core.Clipboard.ClipboardEvent.ClipboardUpdated);
        }
        if (_chrome is not null)
        {
            return TitleBarWndProc(hwnd, msg, wParam, lParam, ref handled);
        }
        return IntPtr.Zero;
    }

    // ---- 自前のタイトルバー (ui-refresh Task 3、appearance.customTitleBar) ----

    /// <summary>タイトルバーの高さ (DIP)。</summary>
    internal const double TitleBarHeight = 40;

    private const int WmMouseMove = 0x0200;
    private const int WmWindowPosChanged = 0x0047;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcMouseMove = 0x00A0;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcLButtonDblClk = 0x00A3;
    private const int WmNcMouseLeave = 0x02A2;
    internal const int HtMinButton = 8;
    internal const int HtMaxButton = 9;
    internal const int HtClose = 20;

    // 自前のタイトルバーのとき (窓を作るときに 1 回だけ決める)。OS 標準のタイトルバーなら null
    private WindowChrome? _chrome;
    private CaptionButton _hot;
    private CaptionButton _pressed;

    /// <summary>自前のタイトルバーか (確認用)。</summary>
    internal bool UsesCustomTitleBar => _chrome is not null;

    /// <summary>
    /// 自前のタイトルバー: WindowChrome で OS のタイトルバーと枠を外し (サイズ変更の縁・ドラッグ・ダブルクリック・システム メニューは WindowChrome と
    /// Windows の既定の処理)、親タブをタイトルバーの行に置く。OS 標準のタイトルバー: タイトルバーの行を隠し、親タブをその下の行へ移す。
    /// 窓を作るときに 1 回だけ呼ぶ (設定の変更は次の起動から)。
    /// </summary>
    private void ApplyTitleBarMode(bool custom)
    {
        if (!custom)
        {
            TitleBar.Visibility = Visibility.Collapsed;
            TitleGroupHost.Child = null;
            ClassicGroupRow.Child = GroupBarView;
            ClassicGroupRow.Visibility = Visibility.Visible;
            return;
        }
        // GlassFrameThickness の下 1 px: DWM の枠を残して、窓の影と Windows 11 の角丸を付けてもらう (中身は不透明の Base で上から塗る)
        _chrome = new WindowChrome
        {
            CaptionHeight = TitleBarHeight,
            ResizeBorderThickness = SystemParameters.WindowResizeBorderThickness,
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = default,
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(this, _chrome);
        StateChanged += (_, _) => OnWindowStateChangedForTitleBar();
        // アクティブでない間はアプリの名前と操作ボタンの印を Text1 から Text2 に (Window.IsActive に従う。親タブは変えない。Task U-C で Text3 から変えた)
        Activated += (_, _) => ApplyTitleBarActive(true);
        Deactivated += (_, _) => ApplyTitleBarActive(false);
        ApplyTitleBarActive(IsActive);
    }

    // Segoe Fluent Icons: ChromeMaximize / ChromeRestore (ソースに私用領域の文字を直に書かない)
    private static readonly string MaximizeGlyph = char.ConvertFromUtf32(0xE922);
    private static readonly string RestoreGlyph = char.ConvertFromUtf32(0xE923);

    /// <summary>タイトルバーの見た目を窓のアクティブ / 非アクティブに合わせる (確認用ハーネスからも呼ぶ)。</summary>
    internal void ApplyTitleBarActive(bool active) => CaptionButtonState.SetIsWindowInactive(TitleBar, !active);

    private void OnWindowStateChangedForTitleBar()
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? RestoreGlyph : MaximizeGlyph;
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, maximized ? "元に戻す" : "最大化");
        ApplyMaximizedInset();
    }

    /// <summary>
    /// 最大化したとき、窓が作業領域からはみ出した分 (<see cref="TitleBarMath.MaximizedOverhang"/>) を中身の余白にする (上端の親タブが画面の外へ
    /// 切れないように)。タイトルバーのドラッグの帯 (CaptionHeight) も同じだけ下へ延ばす。最大化していなければ余白 0。
    /// </summary>
    private void ApplyMaximizedInset()
    {
        if (_chrome is null)
        {
            return;
        }
        var inset = new Thickness();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (WindowState == WindowState.Maximized && hwnd != IntPtr.Zero && NativeTitleBar.TryGetWindowAndWorkArea(hwnd, out var window, out var work))
        {
            var o = TitleBarMath.MaximizedOverhang(window, work);
            var dpi = VisualTreeHelper.GetDpi(this);
            inset = new Thickness(o.Left / dpi.DpiScaleX, o.Top / dpi.DpiScaleY, o.Right / dpi.DpiScaleX, o.Bottom / dpi.DpiScaleY);
        }
        if (RootGrid.Margin != inset)
        {
            RootGrid.Margin = inset;
        }
        var caption = TitleBarHeight + inset.Top;
        if (_chrome.CaptionHeight != caption)
        {
            _chrome.CaptionHeight = caption;
        }
    }

    /// <summary>
    /// 操作ボタンの非クライアント領域の扱い。WM_NCHITTEST でボタンの上を HTMINBUTTON / HTMAXBUTTON / HTCLOSE にする (最大化ボタンの上で
    /// Windows 11 がスナップ レイアウトを出す)。ほかの点は WindowChrome に任せる (親タブ = クライアント、空き = キャプション、縁 = サイズ変更)。
    /// ボタンの上のマウスは非クライアントのメッセージで来るので、押下・離す・ホバーをここで受けて見た目 (<see cref="CaptionButtonState"/>) と動作を行う。
    /// このフックは WindowChrome のフックより後に足しているが、HwndSource は後から足したフックを先に呼ぶので、WM_NCHITTEST はこちらが先に答える
    /// (ハーネスの場面 title-bar が、最大化ボタンの上で HTMAXBUTTON が返ることを主張している)。
    /// </summary>
    private IntPtr TitleBarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcHitTest:
                var hit = CaptionButtonAt(hwnd, lParam);
                if (hit != CaptionButton.None)
                {
                    handled = true;
                    return HitCodeOf(hit);
                }
                break;
            case WmNcMouseMove:
                SetHot(ButtonOf(wParam));
                if (_hot != CaptionButton.None)
                {
                    NativeTitleBar.TrackNonClientLeave(hwnd);
                }
                break;
            case WmNcMouseLeave:
                SetHot(CaptionButton.None);
                SetPressed(CaptionButton.None);
                break;
            case WmMouseMove:
                if (_hot != CaptionButton.None || _pressed != CaptionButton.None)
                {
                    SetHot(CaptionButton.None);
                    SetPressed(CaptionButton.None);
                }
                break;
            case WmNcLButtonDown or WmNcLButtonDblClk when ButtonOf(wParam) != CaptionButton.None:
                // 既定の処理に渡さない (渡すと Windows が古い形のボタンを描いて追いかける)。動作は離したときに行う
                SetPressed(ButtonOf(wParam));
                handled = true;
                return IntPtr.Zero;
            case WmNcLButtonUp when ButtonOf(wParam) != CaptionButton.None:
                var up = ButtonOf(wParam);
                var pressed = _pressed;
                SetPressed(CaptionButton.None);
                if (pressed == up)
                {
                    InvokeCaptionButton(up);
                }
                handled = true;
                return IntPtr.Zero;
            case WmWindowPosChanged:
                ApplyMaximizedInset();
                break;
        }
        return IntPtr.Zero;
    }

    /// <summary>画面の点 (WM_NCHITTEST の lParam) の下の操作ボタン。</summary>
    internal CaptionButton CaptionButtonAt(IntPtr hwnd, IntPtr lParam)
    {
        if (!CaptionButtons.IsVisible || !NativeTitleBar.TryGetWindowRect(hwnd, out var window))
        {
            return CaptionButton.None;
        }
        var packed = (int)(long)lParam;
        var x = (short)(packed & 0xFFFF);
        var y = (short)((packed >> 16) & 0xFFFF);
        var dpi = VisualTreeHelper.GetDpi(this);
        var b = _chrome!.ResizeBorderThickness;
        var resize = new PixelEdges((int)Math.Round(b.Left * dpi.DpiScaleX), (int)Math.Round(b.Top * dpi.DpiScaleY),
            (int)Math.Round(b.Right * dpi.DpiScaleX), (int)Math.Round(b.Bottom * dpi.DpiScaleY));
        return TitleBarMath.HitCaptionButton(x, y, window, WindowState == WindowState.Maximized, resize,
            ScreenRectOf(MinimizeButton), ScreenRectOf(MaximizeButton), ScreenRectOf(CloseButton));
    }

    private static PixelRect ScreenRectOf(FrameworkElement element)
    {
        if (!element.IsVisible || PresentationSource.FromVisual(element) is null)
        {
            return default;
        }
        var a = element.PointToScreen(new Point(0, 0));
        var b = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight));
        return new PixelRect((int)Math.Round(a.X), (int)Math.Round(a.Y), (int)Math.Round(b.X), (int)Math.Round(b.Y));
    }

    private static IntPtr HitCodeOf(CaptionButton button) => button switch
    {
        CaptionButton.Minimize => HtMinButton,
        CaptionButton.Maximize => HtMaxButton,
        CaptionButton.Close => HtClose,
        _ => IntPtr.Zero,
    };

    private static CaptionButton ButtonOf(IntPtr hitCode) => (int)(long)hitCode switch
    {
        HtMinButton => CaptionButton.Minimize,
        HtMaxButton => CaptionButton.Maximize,
        HtClose => CaptionButton.Close,
        _ => CaptionButton.None,
    };

    private Button? ElementOf(CaptionButton button) => button switch
    {
        CaptionButton.Minimize => MinimizeButton,
        CaptionButton.Maximize => MaximizeButton,
        CaptionButton.Close => CloseButton,
        _ => null,
    };

    private void SetHot(CaptionButton button)
    {
        if (_hot == button)
        {
            return;
        }
        if (ElementOf(_hot) is { } old)
        {
            CaptionButtonState.SetIsHot(old, false);
        }
        _hot = button;
        if (ElementOf(button) is { } now)
        {
            CaptionButtonState.SetIsHot(now, true);
        }
    }

    private void SetPressed(CaptionButton button)
    {
        if (_pressed == button)
        {
            return;
        }
        if (ElementOf(_pressed) is { } old)
        {
            CaptionButtonState.SetIsPressed(old, false);
        }
        _pressed = button;
        if (ElementOf(button) is { } now)
        {
            CaptionButtonState.SetIsPressed(now, true);
        }
    }

    /// <summary>操作ボタンの動作 (システム コマンドを窓へ送るだけ。閉じるは Closing を通る)。</summary>
    private void InvokeCaptionButton(CaptionButton button)
    {
        switch (button)
        {
            case CaptionButton.Minimize:
                SystemCommands.MinimizeWindow(this);
                break;
            case CaptionButton.Maximize:
                if (WindowState == WindowState.Maximized)
                {
                    SystemCommands.RestoreWindow(this);
                }
                else
                {
                    SystemCommands.MaximizeWindow(this);
                }
                break;
            case CaptionButton.Close:
                SystemCommands.CloseWindow(this);
                break;
        }
    }

    // マウス以外 (UI オートメーションの Invoke など) で押されたとき
    private void OnMinimizeClick(object sender, RoutedEventArgs e) => InvokeCaptionButton(CaptionButton.Minimize);

    private void OnMaximizeClick(object sender, RoutedEventArgs e) => InvokeCaptionButton(CaptionButton.Maximize);

    private void OnCloseClick(object sender, RoutedEventArgs e) => InvokeCaptionButton(CaptionButton.Close);

    /// <summary>ドライブの増減の知らせ (確認用ハーネスからも呼ぶ)。</summary>
    internal void OnDeviceChanged()
    {
        _log.Info(Module, "ドライブの増減を検出しました。一覧を読み直します");
        _main.Services?.DriveCatalog.RequestRefresh();
    }

    private readonly DispatcherTimer _treeWidthTimer;

    private bool TreeShown => _main.SidePaneShown;

    /// <summary>
    /// 親タブが確定した (<see cref="MainViewModel.SidePaneCheckRequested"/>。アクティブなペインの知らせより前): 答えと今の見た目が違うときだけ当てる
    /// (同じなら幅を当て直さない。保存待ちの幅を古い値に戻さないため)。出している → 隠す では、幅の保存待ちを止めて、幅が変わっていれば保存を頼む (設計書 5.3)。
    /// </summary>
    private void OnSidePaneCheckRequested(object? sender, EventArgs e)
    {
        var visible = SidePane.Visibility == Visibility.Visible;
        if (TreeShown == visible)
        {
            return;
        }
        if (!visible)
        {
            ApplyTreeSettings();
            return;
        }
        _treeWidthTimer.Stop();
        var width = _settings.Tree.Width;
        ApplyTreeSettings();
        if (_settings.Tree.Width != width)
        {
            _main.RequestSettingsSave();
        }
    }

    private bool _applyingSideMode;

    /// <summary>
    /// 左ペインの答え (<see cref="MainViewModel.SidePaneShown"/>) に合わせて左ペインを出す・隠し、Tree.SideMode に合わせて中身 (ツリー / お気に入り) と
    /// 切り替えの印を合わせる (設定画面からも呼ぶ)。隠す前の幅は Tree.Width に控える。ツリーは出ているときだけ
    /// ドライブを読み、追従する (<see cref="TreeViewModel.IsShown"/>)。
    /// </summary>
    internal void ApplyTreeSettings()
    {
        if (!TreeShown && SidePane.Visibility == Visibility.Visible && TreeColumn.ActualWidth > 0)
        {
            _settings.Tree.Width = (int)Math.Round(TreeColumn.ActualWidth);
        }
        var favorites = _settings.Tree.ShowsFavorites;
        if (TreeShown)
        {
            TreeColumn.MinWidth = 80;
            TreeColumn.MaxWidth = 800;
            TreeColumn.Width = new GridLength(Math.Clamp(_settings.Tree.Width, 80, 800));
            SidePane.Visibility = Visibility.Visible;
            TreeSplitter.Visibility = Visibility.Visible;
        }
        else
        {
            TreeColumn.MinWidth = 0;
            TreeColumn.Width = new GridLength(0);
            SidePane.Visibility = Visibility.Collapsed;
            TreeSplitter.Visibility = Visibility.Collapsed;
        }
        FolderTreeView.Visibility = favorites ? Visibility.Collapsed : Visibility.Visible;
        FavoritesListView.Visibility = favorites ? Visibility.Visible : Visibility.Collapsed;
        // カードの枠 (Stroke の輪) を窓の左端から 8 内側に (PaneGridInset + 見えない外の輪 1)。左ペインがあるときは区切り (6) が間を受け持つ
        PaneGrid.Margin = new Thickness(TreeShown ? 0 : PaneGridInset, PaneGridInset, PaneGridInset, PaneGridInset);
        // ペインの帯 (スポットライト): 左右は PaneGrid と同じ。下は 0 (PaneGrid の上の 7 が、帯とカードの間を受け持つ)
        PaneStrip.Margin = new Thickness(PaneGrid.Margin.Left, PaneGridInset, PaneGridInset, 0);
        _applyingSideMode = true;
        try
        {
            TreeSegment.IsChecked = !favorites;
            FavoritesSegment.IsChecked = favorites;
        }
        finally
        {
            _applyingSideMode = false;
        }
        _main.Tree.IsShown = TreeShown && !favorites;
    }

    /// <summary>左ペインの「ツリー | お気に入り」の切り替え: Tree.SideMode に書いて反映し、保存を頼む。</summary>
    internal void SetSideMode(string mode)
    {
        var value = string.Equals(mode, TreeSettings.SideModeTree, StringComparison.OrdinalIgnoreCase)
            ? TreeSettings.SideModeTree
            : TreeSettings.SideModeFavorites;
        if (string.Equals(_settings.Tree.SideMode, value, StringComparison.Ordinal))
        {
            return;
        }
        _settings.Tree.SideMode = value;
        ApplyTreeSettings();
        _main.RequestSettingsSave();
    }

    private void OnSideSegmentChecked(object sender, RoutedEventArgs e)
    {
        if (_applyingSideMode)
        {
            return;
        }
        SetSideMode(ReferenceEquals(sender, TreeSegment) ? TreeSettings.SideModeTree : TreeSettings.SideModeFavorites);
    }

    /// <summary>密度 (List.Density) を左ペインのお気に入りのリストとフォルダーツリーの行の高さへ (設定画面の「密度」からも呼ぶ)。</summary>
    internal void ApplyListDensity()
    {
        FavoritesListView.ApplyDensity(_settings.List.Density);
        FolderTreeView.ApplyDensity(_settings.List.Density);
    }

    /// <summary>view.toggleTree (Ctrl+B): 表示を切り替えて (書く所は <see cref="MainViewModel.ToggleSidePaneVisible"/>) 保存する。Features.Tree が false なら何もしない。</summary>
    internal void ToggleTree()
    {
        if (!_settings.Features.Tree)
        {
            return;
        }
        if (TreeShown && TreeColumn.ActualWidth > 0)
        {
            _settings.Tree.Width = (int)Math.Round(TreeColumn.ActualWidth);
        }
        _treeWidthTimer.Stop();
        _main.ToggleSidePaneVisible();
        // 親タブごとがオンのときは、ToggleSidePaneVisible の中の知らせ (SidePaneCheckRequested) が先に当てるので、下の ApplyTreeSettings は 2 回目になる (結果は同じ)。
        ApplyTreeSettings();
        _main.RequestSettingsSave();
        _main.Toolbar.Refresh();
    }

    /// <summary>区切りのドラッグを終えたら、400 ms 待ってから幅を保存する (続けて動かしても書き込みは 1 回)。</summary>
    private void OnTreeSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => TreeSplitterDragCompleted();

    /// <summary>区切りのドラッグの終わりの処理 (確認用ハーネスの side-per-group も、ここを呼ぶ)。</summary>
    internal void TreeSplitterDragCompleted()
    {
        _treeWidthTimer.Stop();
        _treeWidthTimer.Start();
    }

    private void SaveTreeWidth()
    {
        _treeWidthTimer.Stop();
        if (!TreeShown || TreeColumn.ActualWidth <= 0)
        {
            return;
        }
        var width = (int)Math.Round(TreeColumn.ActualWidth);
        if (width == _settings.Tree.Width)
        {
            return;
        }
        _settings.Tree.Width = width;
        SaveSettings();
    }

    private void SaveSettings() => _saver.Request();

    /// <summary>前回の位置・大きさ。仮想画面 (全モニター) から外れていれば、少なくとも一部が見える位置へ寄せる。</summary>
    private void RestoreWindowBounds()
    {
        var w = _settings.Window;
        double vsLeft = SystemParameters.VirtualScreenLeft, vsTop = SystemParameters.VirtualScreenTop;
        double vsWidth = SystemParameters.VirtualScreenWidth, vsHeight = SystemParameters.VirtualScreenHeight;

        if (w.Width is { } width && double.IsFinite(width) && w.Height is { } height && double.IsFinite(height))
        {
            Width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, vsWidth));
            Height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, vsHeight));
        }
        if (w.Left is { } left && double.IsFinite(left) && w.Top is { } top && double.IsFinite(top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(left, vsLeft - Width + MinVisible, vsLeft + vsWidth - MinVisible);
            // タイトルバーが画面の上に出ないように、上端は仮想画面の中に置く
            Top = Math.Clamp(top, vsTop, vsTop + vsHeight - MinVisible);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        if (w.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
        SourceInitialized += OnSourceInitializedEnsureVisible;
    }

    /// <summary>
    /// 確認用ハーネス (tools/UiShots) だけが true にする: 画面外に置いた窓を <see cref="OnSourceInitializedEnsureVisible"/> が
    /// 画面の中央へ戻さない (戻すと利用者の画面に窓が出る)。製品では常に false。
    /// </summary>
    internal static bool KeepOffScreenForHarness { get; set; }

    /// <summary>
    /// 表示の直前 (HWND ができた時点) に、タイトルバーがどのモニターの作業領域にも十分見えていなければ
    /// 主モニターの中央へ移す (モニターの取り外しや、仮想画面の隙間に入った場合)。
    /// </summary>
    private void OnSourceInitializedEnsureVisible(object? sender, EventArgs e)
    {
        SourceInitialized -= OnSourceInitializedEnsureVisible;
        if (KeepOffScreenForHarness)
        {
            return;
        }
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (Services.ScreenBounds.IsTitleBarVisible(hwnd, (int)(32 * scale), (int)(MinVisible * scale)))
        {
            return;
        }
        var work = SystemParameters.WorkArea;
        Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
        Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
        _log.Info(Module, "前回のウィンドウ位置が画面外のため、主モニターの中央に表示します");
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            _settings.Window.Left = bounds.Left;
            _settings.Window.Top = bounds.Top;
            _settings.Window.Width = bounds.Width;
            _settings.Window.Height = bounds.Height;
        }
        _settings.Window.Maximized = WindowState == WindowState.Maximized;
        if (TreeShown && TreeColumn.ActualWidth > 0)
        {
            _settings.Tree.Width = (int)Math.Round(TreeColumn.ActualWidth);
        }
        // 書き込みは App の Closing (このハンドラーの後) が SettingsSaver.FlushOnExit で行う。ここでは頼むだけ
        _saver.Request();
    }

    /// <summary>
    /// シェルのドロップ受け (<see cref="TndFinder.Shell.ShellDropTargetHost"/>) が聞く「この画面上の点の下のフォルダー」。
    /// <paramref name="screenPt"/> は画面の物理ピクセル。一覧の行 (フォルダーならそのフォルダー)・一覧の背景 (そのタブのフォルダー)・
    /// タブバーのタブ (そのタブのフォルダー)・ツリーの項目 (<see cref="TreeDropFolder"/>) のどれか。切断中・不在・PC、ドラッグ元の自分のフォルダーの背景は null (落とせない)。
    /// OLE のドラッグの最中に UI スレッドで呼ばれる。ディスク・ネットワークには触れない。
    /// </summary>
    internal string? FolderAtPoint(System.Drawing.Point screenPt)
    {
        try
        {
            var p = PointFromScreen(new Point(screenPt.X, screenPt.Y));
            if (InputHitTest(p) is not DependencyObject hit)
            {
                return null;
            }
            for (var d = hit; d is not null; d = Controls.VisualTreeUtil.ParentOf(d))
            {
                // ツリーの行の器 (FolderTree の ListBoxItem。DataContext = 項目)
                if (d is System.Windows.Controls.ListBoxItem { DataContext: TreeNodeViewModel node })
                {
                    return TreeDropFolder(node);
                }
                if (d is Controls.FileListView list)
                {
                    return list.DropFolderAt(hit);
                }
                if (d is FrameworkElement { DataContext: TabViewModel tab } && Controls.VisualTreeUtil.IsInside<Controls.TabStrip>(d))
                {
                    return TabDropFolder(tab);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // PresentationSource が無い (閉じかけ)。
        }
        return null;
    }

    /// <summary>
    /// タブの上へ落としたときのフォルダー。フォルダーは一覧が解決済みならその値 (フィールドを読むだけ)、一覧が無ければ
    /// ファイルシステムのパスだけを使う (特別な場所はここで解決しない = UI スレッドで既知フォルダーを引かない)。規則は <see cref="DropTargetRules"/>。
    /// </summary>
    private string? TabDropFolder(TabViewModel tab)
    {
        var path = tab.IntendedPath ?? "";
        var folder = tab.List is { } list ? list.FolderParsingName : FileListViewModel.FileSystemFolderOf(path);
        var rootDown = _main.Services?.Drives.StateOf(path) is TndFinder.Core.Network.DriveState.Disconnected or TndFinder.Core.Network.DriveState.Reconnecting;
        return DropTargetRules.FolderFor(folder, tab.Status, rootDown, Controls.FileListView.DragSourceFolder);
    }

    /// <summary>
    /// ツリーの項目の上へ落としたときのフォルダー。ツリーには一覧の状態が無いので Live として規則 (<see cref="DropTargetRules"/>) に渡す。
    /// PC・お気に入りの見出し・「さらに」は落とせない。デスクトップはワーカーで解決済みの実パス (未解決なら落とせない)、
    /// 特別な名前のお気に入りと CLSID の項目もここでは解決しない (null)。
    /// </summary>
    internal string? TreeDropFolder(TreeNodeViewModel node)
    {
        var folder = node.Kind switch
        {
            TreeNodeKind.Pc or TreeNodeKind.Favorites or TreeNodeKind.More or TreeNodeKind.Dummy => null,
            TreeNodeKind.Desktop => _main.Tree.DesktopFolder,
            _ => FileListViewModel.FileSystemFolderOf(node.ParsingName),
        };
        return DropTargetRules.FolderFor(folder, TndFinder.Core.Listing.ListingStatus.Live, _main.Tree.IsDown(node),
            Controls.FileListView.DragSourceFolder, rowFolder: null);
    }

    /// <summary>「復元ポイントから戻す…」(設定ボタンの ▾): 小さなモーダル画面を出す。一覧の読み込みと戻す処理はワーカー。</summary>
    internal void ShowRestorePoints(AutosaveService autosave)
    {
        var dialog = new Views.RestorePointsWindow(new RestorePointsViewModel(autosave, _main)) { Owner = this };
        LastRestorePointsWindow = dialog;
        RunModal(ModalClock.KindRestorePoints, () => dialog.ShowDialog());
    }

    /// <summary>
    /// モーダルの窓を開いていた間を <see cref="ModalClock"/> に数える (J12。ui.longop から引き、ui.modal に書く)。
    /// 一覧まわりのサービスが無い (確認用ハーネスなど) ときは数えずにそのまま開く。
    /// </summary>
    private T RunModal<T>(string kind, Func<T> showModal)
    {
        if (_main.Services is not { } services)
        {
            return showModal();
        }
        return services.Modal.Run(kind, showModal, System.Diagnostics.Stopwatch.GetTimestamp,
            (k, ms) => services.Perf.Record(PerfOps.UiModal, k, ms));
    }

    /// <summary>最後に開いた復元ポイントの画面 (確認用)。</summary>
    internal Views.RestorePointsWindow? LastRestorePointsWindow { get; private set; }

    /// <summary>
    /// 取り込みの画面をこのウィンドウの上にモーダルで出す (Task 23)。取り込み・読み込みを終えたら、その知らせを
    /// ステータスバーに 10 秒出す (隠しているときはテーマに合った知らせ <see cref="Dialogs.Notify"/>)。終えたら true。
    /// </summary>
    internal bool ShowImportWizard(ImportService import, ImportWizardMode mode)
    {
        var dialog = new Views.ImportWizard(new ImportWizardViewModel(import, mode, AppPaths.LogDir)) { Owner = this };
        LastImportWizard = dialog;
        RunModal(ModalClock.KindImport, () => dialog.ShowDialog());
        if (dialog.ResultNotice is { } notice)
        {
            if (_settings.Features.StatusBar)
            {
                _main.StatusBar.ShowTransient(notice, 10);
            }
            else
            {
                Dialogs.Current.Notify(notice);
            }
        }
        return dialog.Completed;
    }

    private Views.SettingsWindow? _settingsWindow;

    /// <summary>
    /// 設定画面 (app.settings、Ctrl+, とツールバーの「設定…」)。開いていれば前に出すだけ (2 つ目は作らない)。
    /// このウインドウが持ち主のモードレスの画面。閉じたら次は作り直す。
    /// </summary>
    internal Views.SettingsWindow ShowSettings(Func<Views.SettingsWindow> create) =>
        ShowSingle(() => _settingsWindow, w => _settingsWindow = w, create);

    private Views.HelpWindow? _helpWindow;

    /// <summary>「使い方」の窓 (app.help)。<see cref="ShowSettings"/> と同じ決まり: 開いていれば前に出すだけ、閉じたら次は作り直す。</summary>
    internal Views.HelpWindow ShowHelp(Func<Views.HelpWindow> create) =>
        ShowSingle(() => _helpWindow, w => _helpWindow = w, create);

    /// <summary>このウインドウが持ち主の、同時に 1 つだけのモードレスの窓を開く (開いていれば、最小化を戻して前に出す)。</summary>
    private T ShowSingle<T>(Func<T?> current, Action<T?> remember, Func<T> create) where T : Window
    {
        if (current() is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }
            open.Activate();
            return open;
        }
        var window = create();
        window.Owner = this;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(current(), window))
            {
                remember(null);
            }
        };
        remember(window);
        window.Show();
        return window;
    }

    /// <summary>開いている設定画面 (確認用。無ければ null)。</summary>
    internal Views.SettingsWindow? OpenSettingsWindow => _settingsWindow;

    /// <summary>最後に開いた取り込みの画面 (確認用)。</summary>
    internal Views.ImportWizard? LastImportWizard { get; private set; }

    // ---- 検索の窓 (設計書 2026-11-23 の 5.5) ----

    /// <summary>重ね層の上端と主窓の中身の上端のすき間 (タイトルバーの下、ツールバーの行に掛かる高さ)。</summary>
    internal const double PaletteGap = 56;

    private PaletteViewModel? _palette;
    private PaletteView? _paletteView;

    /// <summary>検索の窓の ViewModel を作ったときに 1 回呼ぶ (App がコマンドの登録簿とキー割当を渡す。<see cref="PaletteViewModel.UseCommands"/>)。</summary>
    internal Action<PaletteViewModel>? ConfigurePalette { get; set; }

    /// <summary>検索の窓の ViewModel (初めて引いたときに作る。確認用ハーネスも引く)。</summary>
    internal PaletteViewModel Palette => EnsurePalette().Vm;

    /// <summary>検索の窓の中身 (確認用)。</summary>
    internal PaletteView PaletteContent => EnsurePalette().View;

    private (PaletteViewModel Vm, PaletteView View) EnsurePalette()
    {
        if (_palette is null || _paletteView is null)
        {
            _palette = new PaletteViewModel(_main);
            ConfigurePalette?.Invoke(_palette);
            _paletteView = new PaletteView { DataContext = _palette };
            _palette.UserClosed += OnPaletteUserClosed;
            _paletteView.LostKeyboardFocus += OnPaletteLostFocus;
        }
        return (_palette, _paletteView);
    }

    /// <summary>
    /// palette.tabs / palette.commands: 検索の窓を、欄を <paramref name="initialText"/> にして重ね層に出す (同期で出し終える。KeyBindingService.Run は、
    /// コマンドから戻った時点で層が開いていれば、一覧へのフォーカスを頼まない)。欄へのフォーカスは配置のあと (Loaded) に、重ね層が確かめてから入れる。
    /// </summary>
    internal void ShowPalette(string initialText)
    {
        var (vm, view) = EnsurePalette();
        vm.Open(initialText);
        view.Width = PaletteView.WidthFor(RootGrid.ActualWidth);
        OverlayLayer.Show(view, RootGrid, OverlayAlign.TopCenter, PaletteGap, OnPaletteOverlayClosed);
        if (!OverlayLayer.IsShowing(view))
        {
            vm.Dismiss();
            return;
        }
        view.CaretToEnd();
        OverlayLayer.FocusContent(view, view.FocusInput, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 重ね層が検索の窓を閉じた。ViewModel がまだ開いているなら (層の側の理由) 閉じ、利用者が窓の中で閉じた (外側・Esc・タイトルバー・大きさ) か
    /// 非アクティブ化なら、キーボードを一覧へ戻す (形は <see cref="OverlayRules.ReturnMode"/>)。命令・差し替え・窓を閉じる、では戻さない。
    /// ViewModel が先に閉じていた (選んだ・欄の Esc・フォーカスが外へ移った) なら何もしない。
    /// </summary>
    private void OnPaletteOverlayClosed(OverlayCloseReason reason)
    {
        if (_palette is not { IsOpen: true } vm)
        {
            return;
        }
        vm.Dismiss();
        if (OverlayRules.IsUserDismiss(reason) || reason == OverlayCloseReason.WindowDeactivated)
        {
            ReturnPaletteFocus(reason);
        }
    }

    /// <summary>選んだ・欄の Esc: (1) 層から外し、(2) キーボードを一覧へ戻す (動きは ViewModel がこのあとで行う)。</summary>
    private void OnPaletteUserClosed(object? sender, EventArgs e)
    {
        if (_paletteView is not { } view)
        {
            return;
        }
        OverlayLayer.Close(view);
        ReturnPaletteFocus(null);
    }

    /// <summary>
    /// 検索の窓の中からキーボードのフォーカスが、中身の外の生きた要素へ移った: 閉じる (フォーカスは移った先のまま。「他 N ▾」の一覧と同じ決まり。
    /// TabStrip の OnOverflowListLostFocus)。中身の中・欄の編集のメニュー・行き先が無い・窓そのもの・外れた要素、では閉じない。
    /// </summary>
    private void OnPaletteLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_palette is not { IsOpen: true } vm || _paletteView is not { } view || e.NewFocus is not DependencyObject to || to is Window
            || OverlayHost.IsOwnedByContent(to, view) || (to is Visual v && PresentationSource.FromVisual(v) is null))
        {
            return;
        }
        vm.Dismiss();
        OverlayLayer.Close(view);
    }

    /// <summary>
    /// 閉じたあと、キーボードを一覧へ戻す (重ね層が確かめと形を決める: <see cref="OverlayHost.ReturnFocus"/>)。宛先は、今 (選んだ動きの前) のアクティブなペインの一覧で、
    /// 重ね層が呼んだその場で入れる (遅らせない。遅らせると、動きが自分の欄へ入れたフォーカスを奪う。設計書 5.3 の末尾)。選択もスクロールの位置も変えない
    /// (<see cref="FileListView.FocusForActivation"/>)。動きでアクティブなペインが変わったら、新しいペインの一覧へは KeyBindingService が移す。
    /// </summary>
    private void ReturnPaletteFocus(OverlayCloseReason? reason)
    {
        if (_paletteView is not { } view || ComponentDispatcher.IsThreadModal || ActivePaneView() is not { } paneView)
        {
            return;
        }
        OverlayLayer.ReturnFocus(RootGrid, view, reason, () => paneView.FileList.FocusForActivation(null), () => paneView.FileList.FocusForActivation(this));
    }

    /// <summary>アクティブなペインの、見えている表示 (無ければ null)。</summary>
    private Views.PaneView? ActivePaneView() =>
        _main.ActivePane is { } pane ? KeyBindingService.FindVisual<Views.PaneView>(PaneGrid, v => ReferenceEquals(v.DataContext, pane) && v.IsVisible) : null;

    // ---- 窓の上のアドレスの行 (R09、設計書 2026-12-03 の 5.1・5.2・5.6) ----

    /// <summary>上の行の幅が狭いと、絞り込みの欄を短くする (ペインの行と同じ決まり・同じ数)。</summary>
    private void OnTopAddressGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        TopFilter.IsNarrow = e.NewSize.Width < Views.PaneView.FilterNarrowBelow;

    private void OnTopBreadcrumbDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateTopBreadcrumbEnabled();
        // 相手が替わった: 前のタブのために離しを待っていたフォーカスの戻しを捨てる (上の行は隠れないので、重ね層の「隠れたら捨てる」が効かない)
        OverlayLayer.DropReturnFocusFor(TopBreadcrumb);
    }

    /// <summary>相手 (アクティブなタブ) が無い間は、上の行のボタンを押せなくする (行は消さない。高さも変えない)。</summary>
    private void UpdateTopBreadcrumbEnabled() => TopBreadcrumb.IsEnabled = TopBreadcrumb.DataContext is not null;

    // 上の行はペインの外なので、一覧へ戻す頼みは、窓がアクティブなペインの見えている表示へ渡す (今のペインの行と同じ戻し方)
    private void OnTopFocusListRequested(object? sender, EventArgs e) => ActivePaneView()?.FocusListFromAddressRow();

    /// <summary>遅れて走る戻しは、走る直前に、頼まれた時のアクティブなペインとタブのままかを確かめる (古い相手へ送らない。設計書 2026-12-03 の 5.2)。</summary>
    private void OnTopFocusListActivationRequested(object? sender, EventArgs e)
    {
        if (_main.ActivePane is not { } pane || ActivePaneView() is not { } view)
        {
            return;
        }
        var tab = pane.ActiveTab;
        view.FocusListAfterOverlayClose(() => ReferenceEquals(_main.ActivePane, pane) && ReferenceEquals(pane.ActiveTab, tab));
    }

    private void OnTopFocusListLogicalRequested(object? sender, EventArgs e) => ActivePaneView()?.FocusListLogical();

    private void OnPaneLayoutChanged(object? sender, PaneLayout layout)
    {
        if (PaneGrid.DataContext is GroupViewModel group)
        {
            group.SetRatios(layout.Ratios);
        }
    }
}
