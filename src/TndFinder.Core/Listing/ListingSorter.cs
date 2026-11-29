using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>一覧の列のキー (<see cref="ColumnSpec.PropertyKey"/> / <see cref="ViewSettings.SortColumn"/>)。エクスプローラーのプロパティ名と同じ。</summary>
public static class ListingColumns
{
    public const string Name = "System.ItemNameDisplay";
    public const string Modified = "System.DateModified";
    public const string Type = "System.ItemTypeText";
    public const string Size = "System.Size";

    /// <summary>既定の列 (spec §4): 名前 340 / 更新日時 180 / 種類 150 / サイズ 100。</summary>
    public static IReadOnlyList<ColumnSpec> Defaults { get; } = new[]
    {
        new ColumnSpec(Name, 340),
        new ColumnSpec(Modified, 180),
        new ColumnSpec(Type, 150),
        new ColumnSpec(Size, 100),
    };

    public static bool IsKnown(string? key) => key is Name or Modified or Type or Size;
}

/// <summary>
/// 一覧の並べ替え。フォルダーは昇順・降順を問わず常に先頭。その中で並べ替えの列、同じ値なら名前の昇順。
/// 名前の比べ方は呼び出し側が渡す (App はエクスプローラーと同じ自然順 <c>StrCmpLogicalW</c>、テストは大小無視の序数)。
/// <c>foldersFirst</c> を false にすると、フォルダーとファイルを分けずに並べる (グループの中で使う)。
/// 知らない列は名前で並べる。安定 (同じ並びの項目の元の順を保つ)。
/// </summary>
public static class ListingSorter
{
    public static IReadOnlyList<ListingEntry> Sort(
        IEnumerable<ListingEntry> items,
        string? sortColumn,
        bool descending,
        IComparer<string> nameComparer,
        bool foldersFirst = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(nameComparer);
        var list = items.ToList();
        var column = ListingColumns.IsKnown(sortColumn) ? sortColumn! : ListingColumns.Name;
        var sign = descending ? -1 : 1;

        int ByName(ListingEntry a, ListingEntry b) => nameComparer.Compare(a.Name ?? "", b.Name ?? "");

        int Compare(ListingEntry a, ListingEntry b)
        {
            if (foldersFirst && a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }
            var c = column switch
            {
                ListingColumns.Modified => a.Modified.CompareTo(b.Modified),
                ListingColumns.Type => nameComparer.Compare(a.TypeText ?? "", b.TypeText ?? ""),
                ListingColumns.Size => a.Size.CompareTo(b.Size),
                _ => ByName(a, b),
            };
            if (c != 0)
            {
                return sign * c;
            }
            // 列が名前のときは上で向きが付いている。それ以外の列の同値は名前の昇順。
            return column == ListingColumns.Name ? 0 : ByName(a, b);
        }

        // List.Sort は不安定なので、元の位置を最後の決め手にする。
        var indexed = list.Select((e, i) => (e, i)).ToArray();
        Array.Sort(indexed, (x, y) =>
        {
            var c = Compare(x.e, y.e);
            return c != 0 ? c : x.i.CompareTo(y.i);
        });
        return indexed.Select(x => x.e).ToArray();
    }
}
