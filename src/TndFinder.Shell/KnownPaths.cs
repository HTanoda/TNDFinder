using System.Runtime.InteropServices;
using TndFinder.Core.Paths;
using Vanara.Windows.Shell;

namespace TndFinder.Shell;

/// <summary>
/// アドレスバーに打たれる特別な名前 (<c>PathNormalizer</c> の SpecialNames) をシェルの parsing name に解決する。
/// </summary>
public static class KnownPaths
{
    public const string ComputerClsid = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    public const string RecycleBinClsid = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    public const string ControlPanelClsid = "::{26EE0668-A00A-44D7-9371-BEB064C98683}";

    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>KF_FLAG_DONT_VERIFY: フォルダーの存在を確かめない (ネットワーク上のリダイレクト先に触れない)。</summary>
    private const uint KfFlagDontVerify = 0x00004000;

    /// <summary>
    /// 特別な名前を parsing name に解決する。デスクトップ・ダウンロードは実パス、PC・ごみ箱・コントロールパネルは CLSID。
    /// 表に無い名前は false (<paramref name="parsingName"/> は空文字)。
    /// 実パスは存在を確かめずに引く (<c>DoNotVerify</c> / <c>KF_FLAG_DONT_VERIFY</c>): フォルダーのリダイレクトで
    /// デスクトップが <c>\\server\…</c> にあっても、ここでネットワークに問い合わせない。
    /// </summary>
    public static bool TryResolve(string special, out string parsingName)
    {
        parsingName = (special ?? string.Empty).Trim() switch
        {
            "PC" => ComputerClsid,
            "デスクトップ" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify),
            "ダウンロード" => GetDownloadsPath(),
            "ごみ箱" => RecycleBinClsid,
            "コントロールパネル" => ControlPanelClsid,
            _ => "",
        };
        return parsingName.Length > 0;
    }

    /// <summary>シェルの表示名 (例: PC の CLSID なら「PC」)。取れなければ入力をそのまま返す。</summary>
    public static string DisplayName(string parsingName)
    {
        try
        {
            using var item = new ShellItem(parsingName);
            var name = item.Name;
            return string.IsNullOrWhiteSpace(name) ? parsingName : name;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or FileNotFoundException or InvalidOperationException or UnauthorizedAccessException)
        {
            return parsingName;
        }
    }

    /// <summary>既知フォルダーの種類ごとの KNOWNFOLDERID。</summary>
    internal static Guid FolderIdOf(KnownFolderKind kind) => kind switch
    {
        KnownFolderKind.Desktop => new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"),
        KnownFolderKind.Downloads => FolderIdDownloads,
        KnownFolderKind.Documents => new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"),
        KnownFolderKind.Pictures => new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"),
        KnownFolderKind.Music => new Guid("4BD8D571-6D19-48D3-BE97-422220080E43"),
        KnownFolderKind.Videos => new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>
    /// 6 つの既知フォルダーの実パス。<c>KF_FLAG_DONT_VERIFY</c> で聞くので、リダイレクト先が届かない共有でもフォルダーには触れない。
    /// 取れなかった種類は入れない。
    /// </summary>
    public static IReadOnlyList<(KnownFolderKind Kind, string Path)> ReadKnownFolders()
    {
        var result = new List<(KnownFolderKind Kind, string Path)>();
        foreach (var kind in Enum.GetValues<KnownFolderKind>())
        {
            if (TryGetKnownFolderPath(FolderIdOf(kind), out var path))
            {
                result.Add((kind, path));
            }
        }
        return result;
    }

    private static bool TryGetKnownFolderPath(Guid id, out string path)
    {
        path = "";
        var hr = NativeMethods.SHGetKnownFolderPath(id, KfFlagDontVerify, IntPtr.Zero, out var p);
        try
        {
            if (hr == 0 && p != IntPtr.Zero)
            {
                path = Marshal.PtrToStringUni(p) ?? "";
            }
        }
        finally
        {
            if (p != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(p);
            }
        }
        return path.Length > 0;
    }

    private static string GetDownloadsPath()
    {
        if (TryGetKnownFolderPath(FolderIdDownloads, out var known))
        {
            return known;
        }
        // 既知フォルダーが取れない環境の代替 (通常は来ない)。
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
        return profile.Length > 0 ? Path.Combine(profile, "Downloads") : "";
    }
}
