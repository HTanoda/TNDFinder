namespace TndFinder.Core.Listing;

/// <summary>
/// シェルのメニューの「新規作成」などのあと、一覧に増えた項目を見つける (純粋関数。ファイルシステムに触れない)。
/// 増えた項目が 1 つに決まるときだけ、その名前の編集に入るために使う。
/// </summary>
public static class NewItemDetector
{
    /// <summary>
    /// verb の前の項目名 (before) に無く、後の項目名 (after) にある名前を 1 つ返す。
    /// 比較は大文字小文字を無視。増えた名前が 0 個または 2 個以上なら null (どれを編集するか決められない)。
    /// </summary>
    public static string? FindSingleNew(IReadOnlyCollection<string> before, IReadOnlyCollection<string> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var known = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        string? found = null;
        foreach (var name in after)
        {
            if (known.Contains(name))
            {
                continue;
            }
            if (found is not null && !string.Equals(found, name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            found = name;
        }
        return found;
    }
}
