using System.Globalization;

namespace TndFinder.Core.Palette;

/// <summary>絞り込みの結果。<see cref="Total"/> は 100 行に切る前の、残った行の数。</summary>
public sealed record PaletteResult<T>(IReadOnlyList<T> Shown, int Total);

public static class PaletteSearch
{
    public const int MaxShown = 100;

    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    /// <summary>大文字小文字・全角半角・ひらがなカタカナを区別しない部分一致 (濁点は区別する。記号はふつうの文字)。</summary>
    public static bool Contains(string source, string term)
        => CultureInfo.InvariantCulture.CompareInfo.IndexOf(source, term, Options) >= 0;

    /// <summary>全部の語が名前か extra のどれかに含まれる行を残す。全部の語が名前に含まれる行が先、それぞれの中は source の順。</summary>
    public static PaletteResult<T> Filter<T>(IReadOnlyList<T> source, IReadOnlyList<string> terms,
        Func<T, string> name, Func<T, IEnumerable<string>> extra)
    {
        if (terms.Count == 0)
            return new(source.Take(MaxShown).ToArray(), source.Count);

        var byName = new List<T>();
        var other = new List<T>();
        foreach (var row in source)
        {
            var n = name(row);
            List<string>? fields = null;
            var allInName = true;
            var all = true;
            foreach (var term in terms)
            {
                if (Contains(n, term)) continue;
                allInName = false;
                fields ??= extra(row).ToList();
                if (!fields.Any(f => Contains(f, term))) { all = false; break; }
            }
            if (!all) continue;
            (allInName ? byName : other).Add(row);
        }
        byName.AddRange(other);
        return new(byName.Take(MaxShown).ToArray(), byName.Count);
    }

    /// <summary>時刻の新しい順 (同じ時刻は元の順のまま)。isCurrent の行は、いちばん後ろ。</summary>
    public static IReadOnlyList<T> RecentFirst<T>(IReadOnlyList<T> inOrder,
        Func<T, DateTimeOffset> lastActivated, Func<T, bool> isCurrent)
        => inOrder.OrderBy(isCurrent).ThenByDescending(lastActivated).ToArray(); // OrderBy は安定
}
