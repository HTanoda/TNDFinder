using System.Security.Cryptography;
using System.Text;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tree;

/// <summary>
/// タブの一覧が受け取った中身と、ツリーのその行の子を比べる (純粋関数。0.2.5 設計 3.3、L04)。
/// 食い違ったときだけ、ツリーはその行を突き合わせで読み直す。名前の集まりは大文字と小文字を区別しない。
/// </summary>
public static class TreeListingSync
{
    /// <summary>
    /// 一覧の項目のうち、フォルダーの名前 (並びの順)。<paramref name="showHidden"/> が false なら、ツリーと同じ隠し項目の決まり
    /// (<see cref="ItemFade.IsHiddenItem"/>) の物を除く。一覧の側の隠しの決まり (<see cref="ItemFade.IsHiddenFromList"/>) はファイルにしか効かないので使わない。
    /// <paramref name="items"/> は一覧の中身の全部 (一覧の隠し項目の除外の前) を渡す。
    /// </summary>
    public static IReadOnlyList<string> FolderNames(IReadOnlyList<ListingEntry> items, bool showHidden)
    {
        ArgumentNullException.ThrowIfNull(items);
        var names = new List<string>();
        foreach (var e in items)
        {
            if (!e.IsDirectory)
            {
                continue;
            }
            var name = e.Name ?? "";
            if (!showHidden && ItemFade.IsHiddenItem(name, e.Attributes))
            {
                continue;
            }
            names.Add(name);
        }
        return names;
    }

    /// <summary>
    /// 2 つの名前の集まりが同じか (大文字と小文字を区別しない集まりとして比べる: 大文字・小文字だけが違う重なりは 1 つと数える。並びは見ない)。
    /// <see cref="Signature"/> と同じ集まりの扱い (SameNames が true なら Signature も同じ値)。
    /// </summary>
    public static bool SameNames(IReadOnlyCollection<string> a, IReadOnlyCollection<string> b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return SetOf(a).SetEquals(SetOf(b));
    }

    /// <summary>
    /// 名前の集まりの印: 個数と、大文字にして (Ordinal で) 並べた名前のハッシュ。同じ集まり (<see cref="SameNames"/>) なら同じ値
    /// (並び・大文字と小文字・重なりに依らない)。プロセスの中だけで使う (歯止めの「前回と同じ集まりか」。保存しない)。
    /// </summary>
    public static string Signature(IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var upper = SetOf(names).Select(n => n.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToList();
        upper.Sort(StringComparer.Ordinal);
        // 名前に入らない文字で区切る (「ab」「c」と「a」「bc」を別の集まりにする)
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', upper)));
        return upper.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(hash);
    }

    /// <summary>大文字と小文字を区別しない集まり (null の名前は空の名前)。</summary>
    private static HashSet<string> SetOf(IEnumerable<string> names) =>
        new(names.Select(n => n ?? ""), StringComparer.OrdinalIgnoreCase);
}
