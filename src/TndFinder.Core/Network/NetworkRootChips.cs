namespace TndFinder.Core.Network;

public static class NetworkRootChips
{
    /// <summary>
    /// ステータスバーに印を出す根を選ぶ。roots の順序は保つ。
    /// UNC の根は、mappedDrives の中に「割り当て先がその UNC と同じ (大文字小文字と末尾の \ を無視)」ドライブがあり、
    /// かつそのドライブの根 (例 "K:\") も roots に含まれるときだけ除く。
    /// </summary>
    public static IReadOnlyList<string> Select(
        IReadOnlyList<string> roots,
        IReadOnlyList<(string DriveRoot, string? Unc)> mappedDrives)
    {
        var present = new HashSet<string>(roots.Select(Key), StringComparer.OrdinalIgnoreCase);
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (driveRoot, unc) in mappedDrives)
        {
            if (unc is not null && present.Contains(Key(driveRoot)))
            {
                hidden.Add(Key(unc));
            }
        }

        // ドライブ文字の根 (K:\) は UNC と取り違えない: 隠すのは UNC の根だけ。
        return roots.Where(r => !(IsUnc(r) && hidden.Contains(Key(r)))).ToList();
    }

    /// <summary>UNC の根 (<c>\\server\share</c>) か。ドライブ文字の根 (<c>K:\</c>) は false。</summary>
    public static bool IsUnc(string root) => root.StartsWith("\\\\", StringComparison.Ordinal);

    private static string Key(string root) => IsUnc(root) ? root.TrimEnd('\\') : root;
}
