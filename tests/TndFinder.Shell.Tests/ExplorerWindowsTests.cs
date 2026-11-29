namespace TndFinder.Shell.Tests;

public sealed class ExplorerWindowsTests
{
    /// <summary>
    /// 開いているウィンドウは環境しだいなので、件数は見ない: 例外を出さず、返すものは HWND とパスが空でないこと。
    /// エクスプローラーを開いて取り込む確認は docs/manual-checks/import.md。
    /// </summary>
    [Fact]
    public void Enumerate_OnSta_ReturnsWindowsWithPaths()
    {
        IReadOnlyList<(IntPtr Hwnd, string ParsingName)>? result = null;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                result = ExplorerWindows.Enumerate();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(30)));

        Assert.Null(error);
        Assert.NotNull(result);
        Assert.All(result, w =>
        {
            Assert.NotEqual(IntPtr.Zero, w.Hwnd);
            Assert.False(string.IsNullOrWhiteSpace(w.ParsingName));
        });
    }

    /// <summary>エクスプローラーでない本物のウィンドウ (WPF) の HWND には閉じる要求を送らない。</summary>
    [Fact]
    public void Close_NonExplorerWindow_DoesNothing()
    {
        var closing = 0;
        var stillOpen = false;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new System.Windows.Window { ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000, Width = 50, Height = 50 };
                w.Closing += (_, _) => closing++;
                w.Show();
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                ExplorerWindows.Close(IntPtr.Zero);
                ExplorerWindows.Close(hwnd);
                // Post された WM_CLOSE があれば、ここで処理されて Closing が来る
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(300),
                    System.Windows.Threading.DispatcherPriority.Background, (_, _) => frame.Continue = false, w.Dispatcher);
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timer.Stop();
                stillOpen = w.IsVisible;
                w.Close();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(30)));

        Assert.Null(error);
        Assert.True(stillOpen);
        Assert.Equal(1, closing); // 自分で閉じた 1 回だけ
    }

    [Fact]
    public void FramesToClose_TabOfSameWindowNotOpened_ClosesNothing()
    {
        var frame = new IntPtr(0x1000);
        var scan = new ExplorerScan(new[]
        {
            new ExplorerEntry(frame, @"C:\Windows"),
            new ExplorerEntry(frame, @"C:\Users"), // 同じウィンドウの 2 つ目のタブ (タブに開けなかった)
        }, Truncated: false);

        Assert.Empty(ExplorerWindows.FramesToClose(scan, new HashSet<int> { 0 }));
        // フォルダーでない表示のタブ (ParsingName = null) は取り込まれないので、同じ枠は閉じない
        var withNonFolder = new ExplorerScan(new[] { new ExplorerEntry(frame, @"C:\Windows"), new ExplorerEntry(frame, null) }, false);
        Assert.Empty(ExplorerWindows.FramesToClose(withNonFolder, new HashSet<int> { 0 }));
    }

    [Fact]
    public void FramesToClose_AllTabsOfWindowOpened_ClosesFrameOnce()
    {
        var frame = new IntPtr(0x1000);
        var other = new IntPtr(0x2000);
        var scan = new ExplorerScan(new[]
        {
            new ExplorerEntry(frame, @"C:\Windows"),
            new ExplorerEntry(other, @"C:\Temp"),
            new ExplorerEntry(frame, @"C:\Users"),
        }, Truncated: false);

        Assert.Equal(new[] { frame }, ExplorerWindows.FramesToClose(scan, new HashSet<int> { 0, 2 }));
        Assert.Equal(new[] { frame, other }, ExplorerWindows.FramesToClose(scan, new HashSet<int> { 0, 1, 2 }));
        // 上限で打ち切った列挙では閉じない
        Assert.Empty(ExplorerWindows.FramesToClose(scan with { Truncated = true }, new HashSet<int> { 0, 1, 2 }));
    }
}
