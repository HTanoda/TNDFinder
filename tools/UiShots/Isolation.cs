using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using TndFinder.App.Services;

namespace UiShots;

/// <summary>
/// 利用者の生きた環境から隔離されていることの主張。どれか 1 つでも落ちたら、ハーネスは何もせずに終了コード 1 で終わる。
/// (a) <see cref="AppPaths.DataDir"/> が今回作った一時フォルダー / (b) 利用者のデータフォルダー (%LOCALAPPDATA%\TND Finder) の
/// ファイルの更新時刻の一覧が開始時と終了時で同じ / (c) 窓に WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW が付いていて、全モニターの外 (左上も、窓の矩形全体も) で
/// 前面に出ていない (落ちたらその場で窓を隠して走りを打ち切る) /
/// (d) 確認と知らせの口 <c>Dialogs.Current</c> がハーネスの差し替え (<see cref="HarnessDialogs"/>。窓を作る前に入れ、作ったあと・表示したあとも同じ)。
/// 出力にはパスを書かない (件数と座標だけ)。
/// </summary>
internal static class Isolation
{
    public static int Failures { get; private set; }

    /// <summary>
    /// 走りを打ち切った (<see cref="Abort"/>)。差し替えを外せない状態 (進んでいるかもしれない削除が残っている) で止めたので、
    /// 終了時に今回の一時フォルダーを消さずに残す。
    /// </summary>
    public static bool Aborted { get; private set; }

    public static bool Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
        if (!ok)
        {
            Failures++;
        }
        return ok;
    }

    /// <summary>走りの中の警告の数 (主張は通ったが、黙って通さない事柄。終了時のまとめに出る)。</summary>
    public static int Warnings { get; private set; }

    /// <summary>警告の行 (<c>  WARN </c>) を書いて数える。失敗には数えない。</summary>
    public static void Warn(string what)
    {
        Console.WriteLine("  WARN " + what);
        Warnings++;
    }

    /// <summary>
    /// 走り全体を今すぐ打ち切る (失敗を 1 件記録する)。呼んだ場面はその場で戻り、<see cref="Program"/> はその場面のあとの確認も場面も走らせず、
    /// 終了コード 1 で終わる (終了時の (a)(b) は見る)。一時フォルダーは消さない。
    /// </summary>
    public static void Abort(string what)
    {
        Console.WriteLine("  FAIL " + what + " (走りを打ち切ります)");
        Failures++;
        Aborted = true;
    }

    /// <summary>利用者のデータフォルダー。</summary>
    public static string UserDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TND Finder");

    // ---- (a) ----

    public static bool CheckDataDir(string expected)
    {
        var actual = AppPaths.DataDir;
        var temp = Path.GetFullPath(Path.GetTempPath());
        var ok = AppPaths.IsOverridden
                 && string.Equals(Path.GetFullPath(actual).TrimEnd('\\'), Path.GetFullPath(expected).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                 && actual.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                 && !IsUnder(actual, UserDataDir)
                 && !IsUnder(AppPaths.DbPath, UserDataDir)
                 && !IsUnder(AppPaths.LogDir, UserDataDir);
        return Check(ok, $"(a) AppPaths.DataDir は今回の一時フォルダー (IsOverridden={AppPaths.IsOverridden}、利用者のフォルダーの外)");
    }

    private static bool IsUnder(string path, string dir)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
    }

    // ---- (b) ----

    /// <summary>
    /// 利用者のデータフォルダーの中のファイルとフォルダーの一覧 (相対パス・更新時刻・大きさ)。フォルダーが無ければ「無い」の 1 行。
    /// 見に行けなかった (権限など) ときは null (「無い」と区別する。主張は落とす)。中身は開かない (メタデータだけ)。
    /// </summary>
    public static IReadOnlyList<string>? Snapshot(out string state)
    {
        var root = new DirectoryInfo(UserDataDir);
        try
        {
            var lines = new List<string>();
            foreach (var info in root.EnumerateFileSystemInfos("*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = false,
                         AttributesToSkip = 0,
                     }))
            {
                var rel = Path.GetRelativePath(root.FullName, info.FullName);
                var size = info is FileInfo f ? f.Length : -1;
                lines.Add($"{rel}|{info.LastWriteTimeUtc.Ticks}|{size}");
            }
            lines.Sort(StringComparer.Ordinal);
            state = $"{lines.Count} 項目";
            return lines;
        }
        catch (DirectoryNotFoundException)
        {
            state = "無い";
            return new[] { "<absent>" };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            state = $"見に行けなかった ({ex.GetType().Name})";
            return null;
        }
    }

    public static bool CheckUserDataUnchanged(IReadOnlyList<string> before, string beforeState)
    {
        var after = Snapshot(out var afterState);
        var same = after is not null && before.SequenceEqual(after, StringComparer.Ordinal);
        var changed = after is null ? -1 : before.Except(after).Concat(after.Except(before)).Count();
        return Check(same, $"(b) 利用者のデータフォルダーの一覧が開始時と同じ (開始時 {beforeState} / 終了時 {afterState}、違う行 {changed})");
    }

    // ---- (c) ----

    /// <summary>(c) の前提: 窓に WS_EX_NOACTIVATE と WS_EX_TOOLWINDOW が付いている (<see cref="HarnessWindow"/>。GetWindowLongPtr で読み戻す)。</summary>
    public static bool CheckNoActivate(Window window, string when) =>
        Check(HarnessWindow.HasNoActivate(window), $"(c) 窓に WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW が付いている ({when})");

    /// <summary>
    /// 窓の矩形 (物理ピクセル) が、どのモニターとも重ならず、左上が仮想画面の外にあり、前面の窓ではなく、WS_EX_NOACTIVATE が付いている。
    /// 落ちたら、その場で窓を隠し (<c>Hide</c>)、走りを打ち切る (<see cref="Abort"/> のあと <see cref="IsolationAbortedException"/> を投げる。
    /// 場面の FAIL として続けない。一時フォルダーは残す)。
    /// </summary>
    public static bool CheckOffScreen(Window window, string when)
    {
        if (!CheckOffScreenCore(window, when))
        {
            try
            {
                window.Hide();
            }
            finally
            {
                Abort($"(c) が落ちたので窓を隠しました ({when})");
            }
            throw new IsolationAbortedException(when);
        }
        return true;
    }

    private static bool CheckOffScreenCore(Window window, string when)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r))
        {
            return Check(false, $"(c) 窓の位置を読めない ({when})");
        }
        if (!CheckNoActivate(window, when))
        {
            return false;
        }
        int vx = GetSystemMetrics(SmXVirtualScreen), vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = GetSystemMetrics(SmCxVirtualScreen), vh = GetSystemMetrics(SmCyVirtualScreen);
        var topLeftOutside = r.Left < vx || r.Left >= vx + vw || r.Top < vy || r.Top >= vy + vh;
        var rectOutsideVirtual = r.Right <= vx || r.Left >= vx + vw || r.Bottom <= vy || r.Top >= vy + vh;
        var noMonitor = MonitorFromRect(ref r, MonitorDefaultToNull) == IntPtr.Zero;
        var notForeground = GetForegroundWindow() != hwnd;
        var normal = window.WindowState == WindowState.Normal;
        return Check(topLeftOutside && rectOutsideVirtual && noMonitor && notForeground && normal,
            $"(c) 窓が全モニターの外 ({when}): 窓 ({r.Left},{r.Top})-({r.Right},{r.Bottom}) / 仮想画面 ({vx},{vy}) {vw}x{vh} / " +
            $"重なるモニター {(noMonitor ? "なし" : "あり")} / 前面 {(notForeground ? "でない" : "である")} / 状態 {window.WindowState}");
    }

    /// <summary>窓を置く位置 (DIP): 仮想画面の左上から、窓の大きさ + 4000 だけ左上へ離す。</summary>
    public static Point OffScreenOrigin(double width, double height) => new(
        SystemParameters.VirtualScreenLeft - width - 4000,
        SystemParameters.VirtualScreenTop - height - 4000);

    // ---- クリップボード (主張ではなく記録。利用者のコピーでも変わる) ----

    public static uint ClipboardSequence() => GetClipboardSequenceNumber();

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const uint MonitorDefaultToNull = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect32 rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref Rect32 rect, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}

/// <summary>隔離の主張 (c) が落ちて走りを打ち切った (窓は隠してある)。<see cref="Program"/> は終了コード 1 で終わり、一時フォルダーを残す。</summary>
internal sealed class IsolationAbortedException(string when) : Exception($"isolation (c) failed: {when}");
