using TndFinder.Core.Paths;

namespace TndFinder.Core.Listing;

/// <summary>
/// 自分のファイル操作・フォルダーの変更のあと、どのタブを読み直すかの判定 (純粋関数。ファイルシステムに触れない)。
/// <para>
/// 一致は <see cref="PathNormalizer.Normalize"/> の正規形どうしを大小無視 (OrdinalIgnoreCase) で比べる。区切りの綴り (/ と \)、
/// 末尾の \、ドライブ文字の大小の違いは同じフォルダー。親子・兄弟は別のフォルダー (サブフォルダーの変更で親のタブは読み直さない)。
/// </para>
/// </summary>
public static class RefreshTargets
{
    /// <summary>
    /// <paramref name="affectedFolders"/> のどれかを表示しているタブの ID (最初に現れた順、重複なし)。
    /// <paramref name="openTabs"/> は同じタブを複数行で渡してよい (特別な場所は IntendedPath と解決した実パスの 2 行)。
    /// 空のパスは無視する。
    /// </summary>
    public static IReadOnlyList<Guid> AffectedTabs(IEnumerable<string> affectedFolders, IEnumerable<(Guid TabId, string Path)> openTabs)
    {
        ArgumentNullException.ThrowIfNull(affectedFolders);
        ArgumentNullException.ThrowIfNull(openTabs);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in affectedFolders)
        {
            if (KeyOf(f) is { } k)
            {
                keys.Add(k);
            }
        }
        var result = new List<Guid>();
        if (keys.Count == 0)
        {
            return result;
        }
        var seen = new HashSet<Guid>();
        foreach (var (id, path) in openTabs)
        {
            if (KeyOf(path) is { } k && keys.Contains(k) && seen.Add(id))
            {
                result.Add(id);
            }
        }
        return result;
    }

    /// <summary>
    /// 項目 (ファイル・フォルダー) のパスから、その親フォルダーの正規形 (重複なし、最初に現れた順)。ドライブのルートの項目の親はルート。
    /// 親の無いもの (ドライブのルートそのもの、特別な場所、空) は含めない。
    /// </summary>
    public static IReadOnlyList<string> ParentsOf(IEnumerable<string> itemPaths)
    {
        ArgumentNullException.ThrowIfNull(itemPaths);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var p in itemPaths)
        {
            if (string.IsNullOrWhiteSpace(p) || PathNormalizer.ParentOf(p) is not { } parent)
            {
                continue;
            }
            if (seen.Add(parent))
            {
                result.Add(parent);
            }
        }
        return result;
    }

    private static string? KeyOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        return PathNormalizer.Normalize(path, null);
    }
}
