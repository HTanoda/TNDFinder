namespace TndFinder.Core.Paths;

/// <summary>ログ用にパスを末尾の要素だけにする (個人情報・業務名を残さない)。画面に出す文には使わない。</summary>
public static class PathRedactor
{
    /// <summary>UNC の根 (<c>\\server\share</c>、サーバー名だけの形も) の代わりに書く言葉。サーバー名・共有名を残さない。</summary>
    public const string UncRoot = "UNC の根";

    public static string Tail(string path)
    {
        var s = PathNormalizer.Normalize(path, null);
        var root = PathNormalizer.RootOf(s);
        if (root != null && string.Equals(s, root, StringComparison.OrdinalIgnoreCase))
        {
            // ドライブの根 (K:\) は書く。UNC の根 (\\server\share) はサーバー名・共有名なので書かない
            return PathNormalizer.Classify(s) == PathKind.Unc ? UncRoot : s;
        }

        // サーバー名だけの形 (\\server、\\server\)。PathNormalizer は Invalid と見て、そのまま返す
        if (s.StartsWith(@"\\", StringComparison.Ordinal)
            && s.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length <= 1)
        {
            return UncRoot;
        }

        var idx = s.LastIndexOf('\\');
        return idx < 0 ? s : s.Substring(idx + 1);
    }
}
