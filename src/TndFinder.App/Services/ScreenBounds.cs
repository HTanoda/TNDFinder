using System.Runtime.InteropServices;

namespace TndFinder.App.Services;

/// <summary>
/// ウィンドウが実在するモニターの作業領域に見えているかの判定。モニターの並びが長方形でない
/// (仮想画面に隙間がある) と、仮想画面の範囲に収めただけでは見えない位置に出ることがあるため。
/// </summary>
internal static class ScreenBounds
{
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>
    /// ウィンドウ上端 (タイトルバー相当、高さ titleHeightPx) と、いちばん重なるモニターの作業領域との
    /// 重なりが横 minVisiblePx 以上・縦 1px 以上あれば true。判定できないときも true (動かさない)。
    /// </summary>
    public static bool IsTitleBarVisible(IntPtr hwnd, int titleHeightPx, int minVisiblePx)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var w))
        {
            return true;
        }
        var strip = new Rect32 { Left = w.Left, Top = w.Top, Right = w.Right, Bottom = w.Top + titleHeightPx };
        var monitor = MonitorFromRect(ref strip, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return true;
        }
        var work = info.Work;
        var dx = Math.Min(strip.Right, work.Right) - Math.Max(strip.Left, work.Left);
        var dy = Math.Min(strip.Bottom, work.Bottom) - Math.Max(strip.Top, work.Top);
        return dx >= minVisiblePx && dy >= 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}
