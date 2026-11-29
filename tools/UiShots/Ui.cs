using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace UiShots;

/// <summary>ディスパッチャーを回す道具と、画像の書き出し。合成入力 (SendInput、カーソル) は使わない。</summary>
internal static class Ui
{
    /// <summary>今ためてある仕事を ApplicationIdle まで回す。</summary>
    public static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>
    /// ディスパッチャーが <paramref name="ms"/> 以内に ApplicationIdle まで行き着くか (行き着かなければ打ち切って false)。配置が終わらない繰り返しのような、
    /// <see cref="Pump"/> が戻らなくなる状態を、走りを止めずに主張で捕まえるために使う。打ち切りは Normal の優先度のタイマー。
    /// </summary>
    public static bool IdleWithin(int ms)
    {
        var idle = false;
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            idle = true;
            frame.Continue = false;
        });
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        return idle;
    }

    public static void WaitFor(int ms)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            Pump();
            Thread.Sleep(10);
        }
    }

    /// <summary><paramref name="cond"/> が true になるまで最大 <paramref name="ms"/> 回す。なったら true。</summary>
    public static bool WaitUntil(Func<bool> cond, int ms)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds >= ms)
            {
                return false;
            }
            Pump();
            Thread.Sleep(10);
        }
        return true;
    }

    /// <summary>
    /// 窓の中身 (クライアント領域) を 96 DPI の PNG にする。地は窓の Background を先に塗る (中身の透明な所に出る色)。
    /// OS が描く枠とタイトルバーは写らない。
    /// </summary>
    public static (int Width, int Height) SaveWindowContent(Window window, string path)
    {
        var bmp = RenderWindowContent(window);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
        return (bmp.PixelWidth, bmp.PixelHeight);
    }

    /// <summary>窓の中身 (クライアント領域) をビットマップにする (既定は 96 DPI = 1 画素 1 DIP)。画素を読む確認と PNG の書き出しが共用する。</summary>
    public static RenderTargetBitmap RenderWindowContent(Window window, double dpiScale = 1)
    {
        var root = (FrameworkElement)window.Content;
        var w = (int)Math.Round(root.ActualWidth);
        var h = (int)Math.Round(root.ActualHeight);
        // dpiScale は窓の DPI の倍率: 縁の太さが窓の DPI のデバイス px の整数になるので、縁の画素を厳密に読める (PNG は 1 のまま)
        var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(w * dpiScale)), Math.Max(1, (int)Math.Round(h * dpiScale)),
            96 * dpiScale, 96 * dpiScale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, w, h));
        }
        bmp.Render(background);
        bmp.Render(root);
        return bmp;
    }

    /// <summary>ビットマップの 1 画素を 0xRRGGBB で返す (範囲の外は 0xFFFFFFFF)。</summary>
    public static uint PixelAt(BitmapSource bmp, int x, int y)
    {
        if (x < 0 || y < 0 || x >= bmp.PixelWidth || y >= bmp.PixelHeight)
        {
            return 0xFFFFFFFF;
        }
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return ((uint)px[2] << 16) | ((uint)px[1] << 8) | px[0];
    }
}
