using System.Runtime.InteropServices;
using TndFinder.Core.Layout;

namespace TndFinder.App.Services;

/// <summary>自前のタイトルバー (MainWindow) が使う Win32 の呼び出し: 窓の矩形、そのモニターの作業領域、非クライアント領域を離れたときの知らせ。</summary>
internal static class NativeTitleBar
{
    public static bool TryGetWindowRect(IntPtr hwnd, out PixelRect rect)
    {
        if (GetWindowRect(hwnd, out var r))
        {
            rect = new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }
        rect = default;
        return false;
    }

    /// <summary>窓の矩形と、窓がいちばん重なっているモニターの作業領域 (タスクバーを除いた所)。</summary>
    public static bool TryGetWindowAndWorkArea(IntPtr hwnd, out PixelRect window, out PixelRect workArea)
    {
        workArea = default;
        if (!TryGetWindowRect(hwnd, out window))
        {
            return false;
        }
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return false;
        }
        workArea = new PixelRect(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        return true;
    }

    /// <summary>マウスが非クライアント領域 (操作ボタン) から出たときに WM_NCMOUSELEAVE を送ってもらう。</summary>
    public static void TrackNonClientLeave(IntPtr hwnd)
    {
        var tme = new TrackMouseEventInfo
        {
            Size = Marshal.SizeOf<TrackMouseEventInfo>(),
            Flags = TmeLeave | TmeNonClient,
            Hwnd = hwnd,
        };
        TrackMouseEvent(ref tme);
    }

    private const uint MonitorDefaultToNearest = 2;
    private const uint TmeLeave = 0x00000002;
    private const uint TmeNonClient = 0x00000010;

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

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Hwnd;
        public uint HoverTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouseEventInfo tme);
}
