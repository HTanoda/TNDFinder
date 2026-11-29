using System.Runtime.InteropServices;
using System.Text;
using TndFinder.Core.Paths;

namespace TndFinder.Shell;

/// <summary>
/// ネットワーク ドライブの割り当て (WNetGetConnection。この PC の接続表を引くだけで、共有には問い合わせない)。
/// ドライブバー (DriveCatalog) と取り込みのドライブ対応表が同じ実装を使う。ワーカーで呼ぶ。
/// </summary>
public static class NetworkDrives
{
    private const int ErrorConnectionUnavail = 1201;

    /// <summary>
    /// 「K:\」(または「K:」) の割り当て先の UNC (\\server\share)。割り当てが無ければ null。
    /// 切断中 (ERROR_CONNECTION_UNAVAIL) でも、覚えている割り当て先を返す。
    /// </summary>
    public static string? RemoteNameOf(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var local = root.TrimEnd('\\');
        var sb = new StringBuilder(512);
        var len = sb.Capacity;
        var rc = WNetGetConnection(local, sb, ref len);
        return rc is 0 or ErrorConnectionUnavail && sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>今のネットワーク ドライブの割り当てから対応表を作る (ドライブ文字は GetLogicalDrives の一覧だけ。中身には触れない)。</summary>
    public static DriveMap CurrentMap()
    {
        var map = new DriveMap();
        foreach (var d in DriveInfo.GetDrives())
        {
            if (d.DriveType != DriveType.Network)
            {
                continue;
            }
            if (RemoteNameOf(d.Name) is { } unc && unc.StartsWith(@"\\", StringComparison.Ordinal))
            {
                map.Add(d.Name[0], unc);
            }
        }
        return map;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);
}
