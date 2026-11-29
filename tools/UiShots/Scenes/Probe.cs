using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UiShots.Scenes;

/// <summary>場面が共有する測り方: 要素の中の点を画像のデバイス px へ、画素の主張、子孫の列挙、窓へ WM_NCHITTEST を送る。</summary>
internal static class Probe
{
    /// <summary><paramref name="element"/> の中の点 (DIP) を、窓の中身の画像 (窓の DPI のデバイス px) の座標にする。</summary>
    public static Point Local(FrameworkElement element, FrameworkElement root, double x, double y)
    {
        var p = element.TransformToAncestor(root).Transform(new Point(x, y));
        var scale = VisualTreeHelper.GetDpi(root).DpiScaleX;
        return new Point(p.X * scale, p.Y * scale);
    }

    /// <summary><paramref name="element"/> の左上の、<paramref name="root"/> の中の位置 (DIP)。</summary>
    public static Point Offset(FrameworkElement element, FrameworkElement root) =>
        element.TransformToAncestor(root).Transform(new Point(0, 0));

    public static bool CheckPixel(BitmapSource bmp, Point at, uint expected, string what)
    {
        var x = (int)Math.Round(at.X);
        var y = (int)Math.Round(at.Y);
        var actual = Ui.PixelAt(bmp, x, y);
        return Isolation.Check(Near(actual, expected, 0), $"{what}: ({x},{y}) = #{actual:X6} (期待 #{expected:X6})");
    }

    /// <summary>各チャンネルの差が <paramref name="tolerance"/> 以内か。</summary>
    public static bool Near(uint a, uint b, int tolerance) =>
        Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)) <= tolerance
        && Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) <= tolerance
        && Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) <= tolerance;

    public static uint Rgb(Color c) => ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    public static uint Argb(Color c) => ((uint)c.A << 24) | Rgb(c);

    /// <summary>
    /// トークン (<see cref="TndFinder.Core.Theme.DesignTokens.Get"/>、0xAARRGGBB) を不透明の面 <paramref name="under"/> (0xRRGGBB か 0xFFRRGGBB) に 1 回重ねた画素の色 (0xRRGGBB)。
    /// 不透明のトークンはそのままの色になる。
    /// </summary>
    public static uint Over(uint tokenArgb, uint under) => TndFinder.Core.Theme.ContrastMath.Over(tokenArgb, 0xFF000000u | under) & 0xFFFFFFu;

    /// <summary>不透明のトークン (0xFFRRGGBB) の画素の色 (0xRRGGBB)。半透明のトークンは受け付けない (下の面を決めて <see cref="Over"/> を使う)。</summary>
    public static uint Opaque(uint tokenArgb) =>
        tokenArgb >> 24 == 0xFF ? tokenArgb & 0xFFFFFFu : throw new InvalidOperationException($"#{tokenArgb:X8} は半透明なので、下の面を決めて Over で重ねた色を使います");

    public static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (var d in Descendants<T>(child))
            {
                yield return d;
            }
        }
    }

    /// <summary>
    /// 窓へ WM_NCHITTEST を送り、戻り値 (HTCLIENT = 1、HTCAPTION = 2 …) を返す。点は <paramref name="element"/> の中の DIP で渡し、
    /// 画面のデバイス px にして送る (窓は画面外にあるので負の座標になる)。マウスもカーソルも動かさない (窓のメッセージの処理を呼ぶだけ)。
    /// </summary>
    public static int NcHitTest(Window window, FrameworkElement element, double x, double y)
    {
        var p = element.PointToScreen(new Point(x, y));
        return NcHitTestScreen(window, (int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    public static int NcHitTestScreen(Window window, int screenX, int screenY)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var lParam = (IntPtr)((screenY << 16) | (screenX & 0xFFFF));
        return (int)(long)SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, lParam);
    }

    /// <summary>窓へメッセージを送る (非クライアントのマウスの知らせを窓の処理に通す確認用。入力は合成しない)。</summary>
    public static IntPtr Send(Window window, int msg, IntPtr wParam, IntPtr lParam) =>
        SendMessage(new WindowInteropHelper(window).Handle, msg, wParam, lParam);

    public const int WmNcHitTest = 0x0084;

    /// <summary>WM_NCHITTEST の戻り値の名前 (出力用)。</summary>
    public static string HitName(int code) => code switch
    {
        0 => "HTNOWHERE",
        1 => "HTCLIENT",
        2 => "HTCAPTION",
        3 => "HTSYSMENU",
        8 => "HTMINBUTTON",
        9 => "HTMAXBUTTON",
        10 => "HTLEFT",
        11 => "HTRIGHT",
        12 => "HTTOP",
        13 => "HTTOPLEFT",
        14 => "HTTOPRIGHT",
        15 => "HTBOTTOM",
        20 => "HTCLOSE",
        _ => code.ToString(),
    };

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
