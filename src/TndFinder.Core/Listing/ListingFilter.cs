using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>
/// 一覧の絞り込み (フィルタ欄)。空白 (全角を含む) で区切った語をすべて含む項目だけを残す (AND)。
/// <c>*</c> / <c>?</c> を含む語は名前全体に対するワイルドカード (<c>*.xlsx</c>)、含まない語は名前の部分一致。
/// 大文字・小文字は区別しない。元の並びは保つ。
/// </summary>
public static class ListingFilter
{
    /// <summary>絞り込みが効くか。空白だけ (全角を含む) の文字は絞り込みにならない。</summary>
    public static bool IsEffective([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? filter) => !string.IsNullOrWhiteSpace(filter);

    public static IEnumerable<ListingEntry> Apply(IEnumerable<ListingEntry> items, string? filter)
    {
        ArgumentNullException.ThrowIfNull(items);
        var terms = Split(filter);
        if (terms.Length == 0)
        {
            return items;
        }
        return items.Where(e => Matches(e.Name ?? "", terms));
    }

    /// <summary>
    /// 一覧に出さない項目 (<see cref="ItemFade.IsHiddenFromList"/>。<paramref name="showHidden"/> が true でも、隠し属性つきの <c>~</c> で始まるファイルは外す) を取り除く。
    /// 外す物が 1 つも無ければ <c>(items, 0)</c> (同じインスタンス)。元の並びは保つ。HiddenCount は取り除いた数。
    /// </summary>
    public static (IReadOnlyList<ListingEntry> Visible, int HiddenCount) SplitHidden(IReadOnlyList<ListingEntry> items, bool showHidden)
    {
        ArgumentNullException.ThrowIfNull(items);
        List<ListingEntry>? visible = null;
        for (var i = 0; i < items.Count; i++)
        {
            var e = items[i];
            if (ItemFade.IsHiddenFromList(e.Name, e.Attributes, e.IsDirectory, showHidden))
            {
                if (visible is null)
                {
                    visible = new List<ListingEntry>(items.Count);
                    for (var j = 0; j < i; j++)
                    {
                        visible.Add(items[j]);
                    }
                }
            }
            else
            {
                visible?.Add(e);
            }
        }
        return visible is null ? (items, 0) : (visible, items.Count - visible.Count);
    }

    /// <summary>1 つの名前が絞り込みに合うか (UI 側の判定もこれを使う)。</summary>
    public static bool IsMatch(string name, string? filter)
    {
        var terms = Split(filter);
        return terms.Length == 0 || Matches(name ?? "", terms);
    }

    private static string[] Split(string? filter)
    {
        if (!IsEffective(filter))
        {
            return Array.Empty<string>();
        }
        var terms = new List<string>();
        var start = -1;
        for (var i = 0; i <= filter.Length; i++)
        {
            var end = i == filter.Length || char.IsWhiteSpace(filter[i]);
            if (end)
            {
                if (start >= 0)
                {
                    terms.Add(filter[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }
        return terms.ToArray();
    }

    private static bool Matches(string name, string[] terms)
    {
        foreach (var t in terms)
        {
            var ok = t.AsSpan().IndexOfAny('*', '?') >= 0
                ? Glob(name, t)
                : name.Contains(t, StringComparison.OrdinalIgnoreCase);
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>名前全体に対するワイルドカード一致 (<c>*</c> = 0 文字以上、<c>?</c> = 1 文字)。後戻りは最後の <c>*</c> だけ。</summary>
    private static bool Glob(string text, string pattern)
    {
        int t = 0, p = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || SameChar(pattern[p], text[t])))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }
        return p == pattern.Length;
    }

    private static bool SameChar(char a, char b) =>
        a == b || char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
}
