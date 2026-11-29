using System.Runtime.InteropServices;
using System.Text;
using Vanara.PInvoke;

namespace TndFinder.Shell;

/// <summary>
/// シェルのウィンドウの一覧の 1 項目。Windows 11 のタブ付きエクスプローラーではタブ 1 つが 1 項目で、
/// 同じウィンドウのタブは同じ <see cref="Hwnd"/> (枠のウィンドウ) を持つ。
/// <see cref="ParsingName"/> は取り込めるフォルダーのとき (null は取り込めない項目: フォルダーでない表示・見えていない・読めなかった)。
/// <see cref="Hwnd"/> が 0 の項目は、どのウィンドウのものか分からなかった項目。
/// </summary>
public sealed record ExplorerEntry(IntPtr Hwnd, string? ParsingName);

/// <summary>1 回の列挙の結果。<see cref="Truncated"/> は上限を超えて、見ていない項目が残ったとき。</summary>
public sealed record ExplorerScan(IReadOnlyList<ExplorerEntry> Entries, bool Truncated)
{
    public static ExplorerScan Empty { get; } = new(Array.Empty<ExplorerEntry>(), false);

    /// <summary>取り込めるフォルダーの項目 (一覧の順。Entries の中の位置つき)。</summary>
    public IEnumerable<(int Index, IntPtr Hwnd, string ParsingName)> Folders =>
        Entries.Select((e, i) => (i, e.Hwnd, e.ParsingName)).Where(x => x.ParsingName is not null).Select(x => (x.i, x.Hwnd, x.ParsingName!));
}

/// <summary>
/// 開いているエクスプローラーのウィンドウ (取り込み用)。<c>ShellWindows</c> (シェルのウィンドウの一覧) を引き、
/// 各項目 (IWebBrowser2) の HWND と、表示中のフォルダー (Document → IShellFolderViewDual.Folder.Self.Path) を返す。
/// <para>
/// STA (UI スレッド) で呼ぶ。エクスプローラーのプロセスへの COM 呼び出しだけで、ファイル・ネットワークには触れない
/// (フォルダーの parsing name はエクスプローラーが表示中の値を返す)。1 項目の失敗はその項目を飛ばすだけ。
/// Internet Explorer など explorer.exe 以外の項目は一覧に入れない。見えていない・フォルダーでない表示・パスが空の項目は
/// ParsingName = null で一覧に残す (同じ枠のタブを取り込まずに閉じないため。<see cref="FramesToClose"/>)。
/// パスは業務フォルダー名を含みうるので、呼び出し側はログに書かないこと。
/// </para>
/// </summary>
public static class ExplorerWindows
{
    /// <summary>1 回の列挙で見る項目の上限 (異常に多い一覧で UI スレッドを長く止めない)。</summary>
    public const int MaxWindows = 64;

    private const uint WmClose = 0x0010;
    private const string ExplorerClass = "CabinetWClass";

    /// <summary>取り込めるフォルダーの項目だけ (HWND とパス)。</summary>
    public static IReadOnlyList<(IntPtr Hwnd, string ParsingName)> Enumerate() =>
        Scan().Folders.Select(f => (f.Hwnd, f.ParsingName)).ToList();

    /// <summary>エクスプローラーの項目すべて (取り込めない項目も、閉じるかの判断のために含める)。</summary>
    public static ExplorerScan Scan()
    {
        var result = new List<ExplorerEntry>();
        var truncated = false;
        Shell32.IShellWindows? windows = null;
        try
        {
            windows = (Shell32.IShellWindows)new Shell32.ShellWindows();
            var total = windows.Count;
            truncated = total > MaxWindows;
            var count = Math.Min(total, MaxWindows);
            for (var i = 0; i < count; i++)
            {
                if (TryRead(windows, i) is { } entry)
                {
                    result.Add(entry);
                }
            }
        }
        catch (COMException)
        {
            // シェルのウィンドウの一覧を取れない (エクスプローラーが再起動中など): 取り込むものは無い
        }
        catch (InvalidCastException)
        {
        }
        finally
        {
            Release(windows);
        }
        return new ExplorerScan(result, truncated);
    }

    /// <summary>
    /// 取り込んだあとに閉じてよい枠のウィンドウ (各 1 回)。枠の HWND を共有する項目 (同じウィンドウのタブ) が
    /// すべて opened (タブに開けた項目の <see cref="ExplorerScan.Entries"/> の位置) に入っている枠だけ。
    /// 列挙が上限で打ち切られた・どの枠か分からない項目があるときは、取り込んでいないタブを閉じるおそれがあるので何も返さない。
    /// </summary>
    public static IReadOnlyList<IntPtr> FramesToClose(ExplorerScan scan, IReadOnlySet<int> opened)
    {
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(opened);
        if (scan.Truncated || scan.Entries.Any(e => e.Hwnd == IntPtr.Zero))
        {
            return Array.Empty<IntPtr>();
        }
        return scan.Entries
            .Select((e, i) => (e.Hwnd, Opened: opened.Contains(i)))
            .GroupBy(x => x.Hwnd)
            .Where(g => g.All(x => x.Opened))
            .Select(g => g.Key)
            .ToList();
    }

    /// <summary>エクスプローラーのウィンドウに閉じる要求を送る (待たない)。エクスプローラーでない HWND には送らない。</summary>
    public static void Close(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsExplorerWindow(hwnd))
        {
            return;
        }
        PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    /// <summary>explorer.exe 以外 (Internet Explorer など) と、項目そのものを取れなかったときは null。</summary>
    private static ExplorerEntry? TryRead(Shell32.IShellWindows windows, int index)
    {
        object? item = null;
        object? document = null;
        Shell32.Folder? folder = null;
        object? self = null;
        var hwnd = IntPtr.Zero;
        try
        {
            item = windows.Item(index);
            if (item is null)
            {
                return null;
            }
            // IWebBrowser2 は Vanara に無いので遅延バインドで読む (HWND / FullName / Visible / Document)
            dynamic browser = item;
            string fullName = browser.FullName ?? "";
            if (!fullName.EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                return null; // Internet Explorer など (エクスプローラーの枠ではない)
            }
            hwnd = new IntPtr((long)browser.HWND);
            if (!(bool)browser.Visible)
            {
                return new ExplorerEntry(hwnd, null);
            }
            document = browser.Document;
            if (document is not Shell32.IShellFolderViewDual view)
            {
                return new ExplorerEntry(hwnd, null); // フォルダーでない表示
            }
            folder = view.Folder;
            if (folder is not Shell32.Folder2 folder2)
            {
                return new ExplorerEntry(hwnd, null);
            }
            self = folder2.Self;
            var path = (self as Shell32.FolderItem)?.Path;
            return new ExplorerEntry(hwnd, string.IsNullOrWhiteSpace(path) ? null : path);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or InvalidComObjectException or UnauthorizedAccessException)
        {
            // この項目は取り込まない。枠が分かっていればそれを残す (分からなければ 0: 閉じる判断を止める)
            return new ExplorerEntry(hwnd, null);
        }
        finally
        {
            Release(self);
            Release(folder);
            Release(document);
            Release(item);
        }
    }

    private static bool IsExplorerWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd))
        {
            return false;
        }
        var sb = new StringBuilder(64);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 && sb.ToString() == ExplorerClass;
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o))
        {
            try
            {
                Marshal.ReleaseComObject(o);
            }
            catch (ArgumentException)
            {
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
