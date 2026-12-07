using TndFinder.Core.Model;

namespace TndFinder.Core.Paths;

/// <summary>
/// 持ち運び (別の PC の作業場を読み込む) ときのパスの置き換え。規則は (From, To) の並びで、上から順に見て
/// 最初に前方一致 (大文字小文字を区別しない) したものだけを使う。一致は区切り (\) の単位で見る
/// (K:\02_文書 は K:\02_文書2 に一致しない)。From・To の末尾の \ はあってもなくても同じ。
/// From が空の規則は無視する。
/// </summary>
public static class PathReplacement
{
    /// <summary>
    /// path がちょうど From (末尾の \ を除いて同じ) なら To を正規形にして返し (T: は T:\)、From の下なら
    /// To (末尾の \ を除く) に残りを続けて返す。どの規則にも一致しなければそのまま返す。
    /// </summary>
    public static string Apply(string path, IReadOnlyList<(string From, string To)> rules)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var (from, to) in rules)
        {
            if (string.IsNullOrWhiteSpace(from))
            {
                continue;
            }
            var f = PathNormalizer.TrimPath(from).TrimEnd('\\');
            var t = PathNormalizer.TrimPath(to);
            if (f.Length == 0)
            {
                continue;
            }
            if (!path.StartsWith(f, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var rest = path.Substring(f.Length);
            if (rest.Length == 0 || rest == "\\")
            {
                return NormalizeRoot(t);
            }
            if (rest[0] != '\\')
            {
                continue; // 区切りの途中 (K:\02_文書 と K:\02_文書2)
            }
            return t.TrimEnd('\\') + rest;
        }
        return path;
    }

    /// <summary>
    /// ルートちょうどの置き換え先を開ける正規形にする。T: (末尾の \ なし) は T:\ に、UNC は
    /// <see cref="PathNormalizer.Normalize"/> の形 (\\s\share) にする。Absolute / Unc にならないもの
    /// (特殊な場所など) は書かれたとおりに返す。
    /// </summary>
    private static string NormalizeRoot(string to)
    {
        var candidate = to.Length == 2 && to[1] == ':' ? to + "\\" : to;
        return PathNormalizer.Classify(candidate) is PathKind.Absolute or PathKind.Unc
            ? PathNormalizer.Normalize(candidate, null)
            : to;
    }

    /// <summary>
    /// 作業場の写しを作り、パスを持つ項目すべて (全タブ (非表示のペインを含む) の IntendedPath と History、閉じたタブの同じ 2 つ、
    /// お気に入りの Path) を <see cref="Apply(string, IReadOnlyList{ValueTuple{string, string}})"/> で置き換えて返す。
    /// 元の作業場は変えない。
    /// </summary>
    public static Workspace Apply(Workspace w, IReadOnlyList<(string From, string To)> rules)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(rules);
        // 写しは保存と同じ JSON で作る (項目を足しても写し漏れが起きない)
        var copy = WorkspaceJson.Deserialize(WorkspaceJson.Serialize(w));
        // 写しの版は元のまま (Serialize は書く版を中身で決めるので、そのままだと新しい版の作業場が「読める版」に化け、検査で拒まれない)
        copy.SchemaVersion = w.SchemaVersion;
        // 取り込み (PortableBundle.Import) では、ここが検査 (WorkspaceCheck.Prepare) より先に走る。null の一覧・要素は飛ばしてそのまま残す
        // (落として数えるのは後の検査。ここで直すと、直した数に入らない)
        foreach (var tab in NonNull(copy.Groups).SelectMany(g => NonNull(g.Panes).Concat(NonNull(g.HiddenPanes))).SelectMany(p => NonNull(p.Tabs)))
        {
            ApplyTab(tab, rules);
        }
        foreach (var closed in NonNull(copy.ClosedTabs))
        {
            if (closed.Tab is { } tab)
            {
                ApplyTab(tab, rules);
            }
        }
        foreach (var fav in NonNull(copy.Favorites))
        {
            if (fav.Path is { } path)
            {
                fav.Path = Apply(path, rules);
            }
        }
        return copy;
    }

    private static IEnumerable<T> NonNull<T>(IEnumerable<T?>? items) where T : class =>
        items is null ? Enumerable.Empty<T>() : items.OfType<T>();

    private static void ApplyTab(TabModel tab, IReadOnlyList<(string From, string To)> rules)
    {
        if (tab.IntendedPath is { } intended)
        {
            tab.IntendedPath = Apply(intended, rules);
        }
        if (tab.History is not { } history)
        {
            return;
        }
        for (var i = 0; i < history.Count; i++)
        {
            if (history[i] is { } entry)
            {
                history[i] = Apply(entry, rules);
            }
        }
    }
}
