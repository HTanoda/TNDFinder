using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace UiShots;

/// <summary>
/// ハーネスが出す最上位の窓を、利用者の前面の窓にならない形にする (2026-11-14 の事故の対処)。窓を出すのはここ (<see cref="Show"/>) だけ。
/// <para>
/// 画面外の窓でも、ふつうの最上位の窓のままだと、利用者が前面の窓を閉じる・最小化した拍子に、Windows が「次の窓」として選んで前面にしうる
/// (ハーネスのコードがフォーカスを頼んでいなくても)。そこで、窓の HWND ができた時 (<c>SourceInitialized</c>) に拡張スタイル
/// <c>WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW</c> を付け (前面の窓が閉じられたときにこの窓を前面にしない・Alt+Tab に出さないという Windows の指定)、
/// <c>WM_MOUSEACTIVATE</c> には <c>MA_NOACTIVATE</c> を返す。製品のコード (<c>src/</c>) は変えない。
/// 付いていることは <see cref="HasNoActivate"/> で読み戻して主張する (<see cref="Isolation.CheckNoActivate"/>)。
/// 「利用者が前面の窓を閉じても前面にならない」こと自体は合成の操作をしないと確かめられないので、確かめていない (Windows の仕様に基づく対処)。
/// </para>
/// </summary>
internal static class HarnessWindow
{
    private const int GwlExStyle = -20;
    private const long WsExNoActivate = 0x08000000;
    private const long WsExToolWindow = 0x00000080;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    /// <summary>窓を作った直後 (HWND を作る前) に呼ぶ。HWND ができたら拡張スタイルを付け、マウスでのアクティブ化を断る。</summary>
    public static void Prepare(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.SourceInitialized += OnSourceInitialized;
    }

    /// <summary>窓を出す (ハーネスで窓を出すのはここだけ)。出す前に拡張スタイルが付いていなければ出さずに false。</summary>
    public static bool Show(Window window)
    {
        new WindowInteropHelper(window).EnsureHandle();
        if (!HasNoActivate(window))
        {
            return false;
        }
        window.Show();
        return true;
    }

    /// <summary>窓の HWND に <c>WS_EX_NOACTIVATE</c> と <c>WS_EX_TOOLWINDOW</c> の両方が付いているか (GetWindowLongPtr で読み戻す)。</summary>
    public static bool HasNoActivate(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }
        var ex = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        return (ex & WsExNoActivate) != 0 && (ex & WsExToolWindow) != 0;
    }

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }
        var hwnd = new WindowInteropHelper(window).Handle;
        var ex = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(ex | WsExNoActivate | WsExToolWindow));
        HwndSource.FromHwnd(hwnd)?.AddHook(NoMouseActivate);
    }

    private static IntPtr NoMouseActivate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);
}
