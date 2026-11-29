namespace TndFinder.Core.Layout;

/// <summary>
/// 長いパスを、末尾 (いちばん下のフォルダー) が見える形で短くする (削除の確認の「場所:」の行。Task 5 修正 T8)。頭を「…\」にして、区切りの単位で末尾を残す。
/// 取り違えを防ぐのに要るのは末尾なので、末尾から切る (<c>CharacterEllipsis</c>) のではなく頭から省く。
/// </summary>
public static class PathTail
{
    public const string Ellipsis = "…";

    /// <summary>
    /// <paramref name="fits"/> (その文字が欄に収まるか) を満たす、いちばん長い形を返す: そのまま → 「…\」+ 末尾の区切り N 個 → … → 「…\」+ 最後の 1 つ。
    /// どれも収まらなければ最後の 1 つの形 (表示の側がさらに末尾を省く)。
    /// </summary>
    public static string Fit(string path, Func<string, bool> fits)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(fits);
        if (fits(path))
        {
            return path;
        }
        var parts = path.TrimEnd('\\', '/').Split('\\', '/');
        // 先頭 (ドライブ・UNC の空の区切り・サーバー名) は省く側。最後の 1 つは必ず残す
        string? last = null;
        for (var keep = parts.Length - 1; keep >= 1; keep--)
        {
            var tail = parts[^keep..];
            if (tail.Any(string.IsNullOrEmpty))
            {
                continue;
            }
            last = Ellipsis + "\\" + string.Join("\\", tail);
            if (fits(last))
            {
                return last;
            }
        }
        return last ?? path;
    }
}
