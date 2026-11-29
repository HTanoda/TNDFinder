using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>
/// 見出しの折りたたみの決まり (純粋関数。0.2.5 設計書 4.3)。畳んだグループの項目は画面の並び (Rows) に入れず、項目の並び (Items) には残す。
/// </summary>
public static class GroupCollapse
{
    /// <summary>
    /// 畳んだ状態を使うか: 絞り込み欄が空のときだけ true。文字がある間は全部のグループを開いて見せ、見出しに印を出さず、開閉も効かない
    /// (探している物が隠れないため)。
    /// </summary>
    public static bool IsActive(string? filter) => string.IsNullOrEmpty(filter);

    /// <summary><paramref name="entry"/> (参照で比べる) が入っているグループのキー。どのグループにも無ければ null。</summary>
    public static string? GroupKeyOf(IReadOnlyList<ListingGroup> groups, ListingEntry entry)
    {
        foreach (var g in groups)
        {
            foreach (var e in g.Items)
            {
                if (ReferenceEquals(e, entry))
                {
                    return g.Key;
                }
            }
        }
        return null;
    }
}
