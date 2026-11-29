using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using TndFinder.App;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Theme;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// title-bar: 自前のタイトルバー (ui-refresh Task 3、設計書 5.1) にグループ 3 個。部位の確認を数値で行う:
/// ツールバーより上が 1 色 (Base) / 選択中の親タブだけが Surface で、下のツールバーと間に線なくつながる / 操作ボタンが右端で 46×40 /
/// 「+」の右にドラッグの空きが 96 以上 / WM_NCHITTEST が親タブ = HTCLIENT、空き = HTCAPTION、操作ボタン = HTMINBUTTON / HTMAXBUTTON / HTCLOSE、
/// 縁 = サイズ変更 / 操作ボタンのホバーと押下の見た目が非クライアントのメッセージで変わる。
/// 窓は画面外のまま (最大化・最小化・閉じるのメッセージは送らない)。
/// </summary>
internal sealed class TitleBarScene : IScene
{
    public string Name => "title-bar";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var added = service.AddGroup("20261106_【ABC】見積");
        Ui.WaitFor(300);
        try
        {
            Isolation.Check(main.Groups.Count == 3, $"グループが 3 個 ({main.Groups.Count})");
            TitleBarChecks.Run(context, context.Window, custom: true);
            context.Shoot();
        }
        finally
        {
            service.RemoveGroup(added);
            Ui.WaitFor(200);
        }
    }
}

/// <summary>title-bar 系の場面が共有する主張。</summary>
internal static class TitleBarChecks
{
    public const double DragMin = 96;

    public static void Run(SceneContext context, MainWindow window, bool custom)
    {
        var dark = context.Theme == "dark";
        var hc = context.HighContrast;
        var root = (FrameworkElement)window.Content;
        var surface = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Surface, dark));
        // UI 仕様書の段階 2: タイトルバーの行 (自前のとき) と、OS のタイトルバーに戻したときの親タブの行は Chrome (既定の背景では Base と同じ値)
        var chrome = hc ? Rgb(SystemColors.WindowColor) : Opaque(DesignTokens.Get(Token.Chrome, dark));
        var rowName = custom ? "TitleBar" : "ClassicGroupRow";
        var rowBorder = (System.Windows.Controls.Border)window.FindName(rowName)!;
        Isolation.Check(PaneChecks.Is(rowBorder.Background, "Tnd.Chrome") && rowBorder.Background is SolidColorBrush rb
                && ReferenceEquals(rb, Application.Current.Resources["Tnd.Chrome"]),
            $"親タブの行 ({rowName}) の地は Tnd.Chrome のブラシ ({PaneChecks.Describe(rowBorder.Background)})");

        Isolation.Check(window.UsesCustomTitleBar == custom && (WindowChrome.GetWindowChrome(window) is not null) == custom,
            $"自前のタイトルバー = {custom} (WindowChrome {(WindowChrome.GetWindowChrome(window) is null ? "なし" : "あり")})");

        var titleBar = (FrameworkElement)window.FindName("TitleBar")!;
        var classicRow = (FrameworkElement)window.FindName("ClassicGroupRow")!;
        var toolbar = (FrameworkElement)window.FindName("ToolBarRow")!;
        var groupBar = (GroupBar)window.FindName("GroupBarView")!;
        var host = (FrameworkElement)groupBar.FindName("GroupsHost")!;
        var add = (FrameworkElement)groupBar.FindName("AddGroupButton")!;
        var topRow = custom ? titleBar : classicRow;

        Isolation.Check(titleBar.IsVisible == custom && classicRow.IsVisible == !custom && IsInside(groupBar, topRow),
            $"親タブは{(custom ? "タイトルバーの行" : "OS のタイトルバーの下の行")}にある");
        Isolation.Check(Math.Abs(topRow.ActualHeight - 40) < 0.01, $"上の行の高さ 40 ({topRow.ActualHeight:0.##})");
        var toolbarTop = Offset(toolbar, root).Y;
        Isolation.Check(Math.Abs(toolbarTop - 40) < 0.01, $"ツールバーの上端 = 40 ({toolbarTop:0.##})");

        var tabs = Descendants<Button>(host).Where(b => b.DataContext is GroupViewModel).ToList();
        var activeTab = tabs.Single(b => ((GroupViewModel)b.DataContext).IsActive);
        var activeAt = Offset(activeTab, root);
        Isolation.Check(Math.Abs(activeTab.ActualHeight - 32) < 0.01 && Math.Abs(activeAt.Y + activeTab.ActualHeight - 40) < 0.01,
            $"親タブの高さ 32、下端がツールバーの上端にそろう (上端 {activeAt.Y:0.##}、高さ {activeTab.ActualHeight:0.##})");
        Isolation.Check(activeTab.FontWeight == FontWeights.SemiBold, $"選択中の親タブは SemiBold ({activeTab.FontWeight})");
        var addAt = Offset(add, root);
        Isolation.Check(Math.Abs(add.ActualWidth - 32) < 0.01 && Math.Abs(add.ActualHeight - 32) < 0.01,
            $"「+」は 32×32 ({add.ActualWidth:0.##}×{add.ActualHeight:0.##})");

        var dragRight = root.ActualWidth;
        if (custom)
        {
            var buttons = new[] { "MinimizeButton", "MaximizeButton", "CloseButton" }.Select(n => (FrameworkElement)window.FindName(n)!).ToList();
            var sizes = string.Join(" ", buttons.Select(b => $"{b.ActualWidth:0.##}×{b.ActualHeight:0.##}"));
            Isolation.Check(buttons.All(b => Math.Abs(b.ActualWidth - 46) < 0.01 && Math.Abs(b.ActualHeight - 40) < 0.01), $"操作ボタンは 46×40 ({sizes})");
            var close = buttons[2];
            var closeAt = Offset(close, root);
            Isolation.Check(Math.Abs(closeAt.X + close.ActualWidth - root.ActualWidth) < 0.01 && Math.Abs(closeAt.Y) < 0.01,
                $"閉じるが右上の端 (右端 {closeAt.X + close.ActualWidth:0.##} / 窓の中身 {root.ActualWidth:0.##})");
            dragRight = Offset(buttons[0], root).X;
        }
        var drag = dragRight - (addAt.X + add.ActualWidth);
        Isolation.Check(drag >= DragMin - 0.01, $"「+」の右のドラッグの空き {drag:0.##} ≥ {DragMin}");

        // ---- 画素: ツールバーより上は Chrome 1 色、選択中の親タブだけ Surface で下とつながる ----
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var bmp = Ui.RenderWindowContent(window, scale);
        CheckPixel(bmp, Local(topRow, root, 2, 2), chrome, "上の行の左上 = Chrome");
        CheckPixel(bmp, Local(activeTab, root, activeTab.ActualWidth / 2, -4), chrome, "選択中の親タブの上の空き = Chrome");
        CheckPixel(bmp, Local(root, root, addAt.X + add.ActualWidth + drag / 2, 20), chrome, "ドラッグの空き = Chrome");
        CheckPixel(bmp, Local(root, root, root.ActualWidth - 4, 4), chrome, "右上の隅 (閉じるボタンの地 / OS のタイトルバーのときは親タブの行の右端) = Chrome");
        foreach (var tab in tabs.Where(t => !ReferenceEquals(t, activeTab)))
        {
            CheckPixel(bmp, Local(tab, root, 3, 12), chrome, $"非選択の親タブ「{((GroupViewModel)tab.DataContext).Name}」の地 = Chrome");
        }
        CheckPixel(bmp, Local(activeTab, root, 3, 12), surface, "選択中の親タブの地 = Surface");
        // 選択中の親タブの左寄り (文字と色の印の無い所) を、親タブの中ほどからツールバーの中まで縦に読む: すべて Surface (間に線が無い)
        var x = (int)Math.Round(Local(activeTab, root, 3, 0).X);
        int y0 = (int)Math.Round(Local(activeTab, root, 0, 14).Y), y1 = (int)Math.Round((40 + 6) * scale);
        var seam = Enumerable.Range(y0, y1 - y0).Select(y => (y, px: Ui.PixelAt(bmp, x, y))).Where(p => p.px != surface).ToList();
        Isolation.Check(seam.Count == 0, $"選択中の親タブからツールバーまで ({x}, {y0}〜{y1 - 1}) がすべて Surface" +
            (seam.Count == 0 ? "" : ": " + string.Join(" ", seam.Take(6).Select(p => $"y{p.y}=#{p.px:X6}"))));

        if (!custom)
        {
            return;
        }

        // ---- WM_NCHITTEST (窓へメッセージを送るだけ。マウスは動かさない) ----
        var min = (FrameworkElement)window.FindName("MinimizeButton")!;
        var max = (FrameworkElement)window.FindName("MaximizeButton")!;
        var closeButton = (FrameworkElement)window.FindName("CloseButton")!;
        var inactive = tabs.FirstOrDefault(t => !ReferenceEquals(t, activeTab)) ?? activeTab;
        void Hit(string what, FrameworkElement e, double px, double py, int expected)
        {
            var code = NcHitTest(window, e, px, py);
            Isolation.Check(code == expected, $"WM_NCHITTEST {what} = {HitName(code)} (期待 {HitName(expected)})");
        }
        Hit("非選択の親タブ", inactive, inactive.ActualWidth / 2, 16, 1);
        Hit("選択中の親タブ", activeTab, activeTab.ActualWidth / 2, 16, 1);
        Hit("「+」", add, 16, 16, 1);
        Hit("ドラッグの空き", root, addAt.X + add.ActualWidth + drag / 2, 20, 2);
        Hit("アイコンと名前", root, 40, 20, 2);
        Hit("親タブの上の空き", activeTab, activeTab.ActualWidth / 2, -4, 2);
        Hit("最小化", min, 23, 20, 8);
        Hit("最大化", max, 23, 20, 9);
        Hit("閉じる", closeButton, 23, 20, 20);
        Hit("ツールバー", toolbar, 200, 18, 1);
        Hit("ツールバーの上端 (y 1)", toolbar, 200, 1, 1);
        Hit("ツールバーの上端 (y 7)", toolbar, 200, 7, 1);
        Hit("タイトルバーの最下行の親タブ (y 39)", activeTab, activeTab.ActualWidth / 2, 31.5, 1);
        Hit("タイトルバーの最下行の空き (y 39)", root, addAt.X + add.ActualWidth + drag / 2, 39.5, 2);
        Hit("上の縁 (ドラッグの空きの上)", root, addAt.X + add.ActualWidth + drag / 2, 1, 12);
        Hit("上の縁 (最大化の上)", max, 23, 1, 12);
        Hit("右上の角", root, root.ActualWidth - 1, 1, 14);
        Hit("右の縁 (閉じるの右)", root, root.ActualWidth - 1, 20, 11);
        Hit("左の縁", root, 1, 300, 10);

        // ---- 操作ボタンのホバー・押下 (非クライアントのマウスの知らせを窓へ送る。閉じるの押下は離さないので閉じない) ----
        // 操作ボタンのホバーは半透明の Hover が行の地 (Chrome) に 1 回重なる (0.2.0 の HoverOnBase は、この重ね方を Base に当てた色だった)
        var hoverOnRow = hc ? Rgb(SystemColors.ControlLightColor) : Over(DesignTokens.Get(Token.Hover, dark), chrome);
        var closeCenter = closeButton.PointToScreen(new Point(23, 20));
        var lParam = (IntPtr)(((int)Math.Round(closeCenter.Y) << 16) | ((int)Math.Round(closeCenter.X) & 0xFFFF));
        Send(window, 0x00A0, (IntPtr)20, lParam); // WM_NCMOUSEMOVE, HTCLOSE
        Isolation.Check(CaptionButtonState.GetIsHot(closeButton), "WM_NCMOUSEMOVE (HTCLOSE) で閉じるがホバーの見た目");
        Send(window, 0x00A1, (IntPtr)20, lParam); // WM_NCLBUTTONDOWN, HTCLOSE
        Isolation.Check(CaptionButtonState.GetIsPressed(closeButton), "WM_NCLBUTTONDOWN (HTCLOSE) で閉じるが押下の見た目 (離していないので閉じない)");
        Send(window, 0x02A2, IntPtr.Zero, IntPtr.Zero); // WM_NCMOUSELEAVE
        Isolation.Check(!CaptionButtonState.GetIsHot(closeButton) && !CaptionButtonState.GetIsPressed(closeButton),
            "WM_NCMOUSELEAVE でホバーと押下が消える");
        Ui.Pump();
        // ホバーの見た目の色 (テンプレートのトリガー): 状態を直接入れて描画を待ってから読む (メッセージの経路は上で確かめた)
        var closeHover = hc ? Rgb(SystemColors.ControlLightColor) : Opaque(DesignTokens.Get(Token.CloseHover, dark));
        CaptionButtonState.SetIsHot(closeButton, true);
        CaptionButtonState.SetIsHot(min, true);
        Ui.Pump();
        var hotBmp = Ui.RenderWindowContent(window, scale);
        CheckPixel(hotBmp, Local(closeButton, root, 4, 4), closeHover, "ホバー中の閉じるの地 = CloseHover");
        CheckPixel(hotBmp, Local(min, root, 4, 4), hoverOnRow, "ホバー中の最小化の地 = 行の地 (Chrome) の上の Hover");
        Isolation.Check(SameColor(((Control)closeButton).Foreground, "Tnd.OnCloseHover"), "ホバー中の閉じるの印 = OnCloseHover");
        CaptionButtonState.SetIsHot(closeButton, false);
        CaptionButtonState.SetIsHot(min, false);
        CaptionButtonState.SetIsPressed(closeButton, true);
        Ui.Pump();
        var pressedPx = Ui.PixelAt(Ui.RenderWindowContent(window, scale), (int)Math.Round(Local(closeButton, root, 4, 4).X), (int)Math.Round(Local(closeButton, root, 4, 4).Y));
        var pressedExpected = Blend(closeHover, chrome, 0.85);
        Isolation.Check(Near(pressedPx, pressedExpected, 1), $"押下中の閉じるの地 = CloseHover の不透明度 0.85 (#{pressedPx:X6}、期待 #{pressedExpected:X6})");
        CaptionButtonState.SetIsPressed(closeButton, false);
        Ui.Pump();

        // ---- 窓がアクティブでない間: アプリの名前と操作ボタンの印は Text2 (Task U-C で Text3 から変えた: ライトのブルーの chrome で 3.87)、親タブは変わらない
        // (ハーネスの窓はアクティブにしない) ----
        var titleText = (TextBlock)window.FindName("TitleText")!;
        var captionGlyphs = new[] { min, max, closeButton }.Cast<Control>().ToList();
        var inactiveTabForeground = Rgb(((SolidColorBrush)inactive.Foreground).Color);
        Isolation.Check(!window.IsActive && SameColor(titleText.Foreground, "Tnd.Text2") && captionGlyphs.All(c => SameColor(c.Foreground, "Tnd.Text2")),
            $"アクティブでない窓 (IsActive {window.IsActive}): 名前と操作ボタンの印 = Text2");
        window.ApplyTitleBarActive(true);
        Ui.Pump();
        // アプリの名前はアクティブのときだけ Text1 (2026-11-14 の利用者の決定。非アクティブは Text2)
        Isolation.Check(SameColor(titleText.Foreground, "Tnd.Text1") && captionGlyphs.All(c => SameColor(c.Foreground, "Tnd.Text1"))
            && Rgb(((SolidColorBrush)inactive.Foreground).Color) == inactiveTabForeground,
            "アクティブにしたときの見た目 (ApplyTitleBarActive(true)): 名前 = Text1、操作ボタンの印 = Text1、親タブの文字は変わらない");
        // 方針 5: chrome (タイトルバーの行) の上では text-3 を使わない。行の中の文字と印のどれも Tnd.Text3 のブラシを引いていない
        var text3 = Application.Current.Resources["Tnd.Text3"];
        var users = Descendants<FrameworkElement>(titleBar)
            .Where(e => (e is TextBlock t && ReferenceEquals(t.Foreground, text3)) || (e is Control c && ReferenceEquals(c.Foreground, text3)))
            .Select(e => $"{e.GetType().Name} {e.Name}").ToList();
        Isolation.Check(users.Count == 0, $"タイトルバーの行の中で Tnd.Text3 を引いている要素は無い (方針 5。{(users.Count == 0 ? "なし" : string.Join(", ", users))})");
        window.ApplyTitleBarActive(window.IsActive);
        Ui.Pump();
        Isolation.Check(window.IsVisible && window.WindowState == WindowState.Normal, $"窓はそのまま (表示 {window.IsVisible}、状態 {window.WindowState})");
    }

    /// <summary><paramref name="brush"/> がリソース <paramref name="key"/> のブラシと同じ色か。</summary>
    private static bool SameColor(Brush brush, string key) =>
        brush is SolidColorBrush b && Application.Current.Resources[key] is SolidColorBrush r && b.Color == r.Color;

    /// <summary><paramref name="top"/> を不透明度 <paramref name="opacity"/> で <paramref name="under"/> の上に重ねた色。</summary>
    private static uint Blend(uint top, uint under, double opacity)
    {
        uint Mix(int shift) => (uint)Math.Round(((top >> shift) & 0xFF) * opacity + ((under >> shift) & 0xFF) * (1 - opacity));
        return (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
    }

    private static bool IsInside(DependencyObject child, DependencyObject ancestor)
    {
        for (var d = child; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, ancestor))
            {
                return true;
            }
        }
        return false;
    }
}
