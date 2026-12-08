using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.PInvoke.Shell32;

namespace TndFinder.Shell;

/// <summary>
/// 開く・プログラムから開く・プロパティ・エクスプローラーで表示。シェル (<c>ShellExecuteEx</c>、<c>SHObjectProperties</c>、
/// <c>explorer.exe</c>) にそのまま任せるので、関連付け・既定のアプリ・エラーの案内はエクスプローラーと同じになる。
/// <para>
/// 戻り値は「シェルが要求を受け付けたか」だけを表す (起動したアプリが開けたかではない)。失敗時の案内はシェルが自分のダイアログで
/// 行う (<c>SEE_MASK_FLAG_NO_UI</c> を立てない) ため、呼び出し側は戻り値で追加の案内を出さないこと。UI スレッド (STA) から呼ぶ。
/// </para>
/// </summary>
public static class ShellLaunch
{
    private const string ClsidPrefix = "::{";

    /// <summary>
    /// 既定の動作で開く (エクスプローラーでのダブルクリックと同じ)。<c>::{CLSID}</c> の parsing name は PIDL で渡す。
    /// フォルダーを渡すとエクスプローラーが開くので、TND Finder の中で移動したいフォルダーには使わないこと。
    /// </summary>
    public static bool Open(string parsingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parsingName);
        return Execute(IntPtr.Zero, parsingName, verb: null);
    }

    /// <summary>「プログラムから開く」ダイアログ (verb <c>openas</c>)。</summary>
    public static bool OpenWith(IntPtr hwnd, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Execute(hwnd, path, "openas");
    }

    /// <summary>
    /// プロパティを開く。1 つのファイル・フォルダーは <c>SHObjectProperties(SHOP_FILEPATH)</c>、<c>::{CLSID}</c> は PIDL に
    /// verb <c>properties</c>、複数選択は、その選択の右クリックメニューの <c>properties</c> を実行する (エクスプローラーと同じ 1 枚のシート)。
    /// </summary>
    public static bool ShowProperties(IntPtr hwnd, IReadOnlyList<string> parsingNames)
    {
        ArgumentNullException.ThrowIfNull(parsingNames);
        if (parsingNames.Count == 0)
        {
            return false;
        }

        if (parsingNames.Count == 1)
        {
            var name = parsingNames[0];
            if (IsClsid(name))
            {
                return Execute(hwnd, name, "properties");
            }

            return SHObjectProperties(new HWND(hwnd), SHOP.SHOP_FILEPATH, name, null);
        }

        return InvokeVerbOnSelection(hwnd, parsingNames, "properties");
    }

    /// <summary>
    /// エクスプローラーで表示する。ファイルは親フォルダーを開いて選択 (<c>/select,</c>)、フォルダー (と <c>::{CLSID}</c>) はそのフォルダーを開く。
    /// </summary>
    public static bool OpenInExplorer(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // パスに '"' は使えないので、引用符で囲むだけで足りる。explorer.exe は独自の解釈をするため ArgumentList は使わない。
        var args = IsFolder(path) ? $"\"{path}\"" : $"/select,\"{path}\"";
        try
        {
            using var _ = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = args,
                UseShellExecute = false,
            });
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// フォルダーかどうか。<see cref="File.GetAttributes"/> が読めたときだけ属性で決め、読めない (無い・届かない) ときは
    /// ファイル扱いで <c>/select,</c> にする (エクスプローラーが親を開き、在れば選択する)。CLSID は常にフォルダー扱い。
    /// </summary>
    private static bool IsFolder(string path)
    {
        if (IsClsid(path))
        {
            return true;
        }

        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// ショートカット (.lnk) の行き先がフォルダーなら、その絶対パス。それ以外 (ファイル・特別な場所・読めないリンク) は null (W02)。
    /// リンクのファイルに書かれた行き先と、作った時の属性だけを読み、行き先へは触らない (届かない共有で待たない。Resolve もしない)。
    /// shortcut: 属性を書いていないリンク (作るツールによる) はフォルダーと分からないので null (今までどおりシェルが開く)。
    /// </summary>
    public static string? LinkedFolderOf(string path) => LinkTargetOf(path) is { IsDirectory: true } target ? target.Path : null;

    /// <summary>
    /// ショートカット (.lnk) に書かれた行き先の絶対パスと、作った時の属性がフォルダーか。読み方は <see cref="LinkedFolderOf"/> と同じ
    /// (行き先へは触らない)。.lnk でない・読めない・行き先が絶対パスでない (特別な場所) ときは null。
    /// </summary>
    public static (string Path, bool IsDirectory)? LinkTargetOf(string path)
    {
        if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var link = (IShellLinkW)new CShellLinkW();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)link).Load(path, 0);
            var target = new System.Text.StringBuilder(32768);
            link.GetPath(target, target.Capacity, out var data, 0);
            return target.Length > 0 && Path.IsPathFullyQualified(target.ToString())
                ? (target.ToString(), ((FileAttributes)data.dwFileAttributes).HasFlag(FileAttributes.Directory))
                : null;
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static bool IsClsid(string parsingName) => parsingName.StartsWith(ClsidPrefix, StringComparison.Ordinal);

    private static bool Execute(IntPtr hwnd, string parsingName, string? verb)
    {
        if (!IsClsid(parsingName))
        {
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                hwnd = new HWND(hwnd),
                lpVerb = verb,
                lpFile = parsingName,
                nShellExecuteShow = ShowWindowCommand.SW_SHOWNORMAL,
            };
            return ShellExecuteEx(ref info);
        }

        try
        {
            using var item = new ShellItem(parsingName);
            var info = new SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                fMask = ShellExecuteMaskFlags.SEE_MASK_INVOKEIDLIST,
                hwnd = new HWND(hwnd),
                lpVerb = verb,
                lpIDList = item.PIDL.DangerousGetHandle(),
                nShellExecuteShow = ShowWindowCommand.SW_SHOWNORMAL,
            };
            var ok = ShellExecuteEx(ref info);
            GC.KeepAlive(item);
            return ok;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException)
        {
            return false;
        }
    }

    private static bool InvokeVerbOnSelection(IntPtr hwnd, IReadOnlyList<string> parsingNames, string verb)
    {
        var items = new List<ShellItem>(parsingNames.Count);
        IDisposable? keepAlive = null;
        ShellContextMenu? menu = null;
        try
        {
            foreach (var n in parsingNames)
            {
                items.Add(new ShellItem(n));
            }

            menu = ShellContextMenu.CreateFromItems(items, out keepAlive);
            menu.InvokeVerb(verb, ShowWindowCommand.SW_SHOWNORMAL, new HWND(hwnd));
            return true;
        }
        catch (Exception ex) when (ex is COMException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            menu?.Dispose();
            keepAlive?.Dispose();
            foreach (var i in items)
            {
                i.Dispose();
            }
        }
    }
}
