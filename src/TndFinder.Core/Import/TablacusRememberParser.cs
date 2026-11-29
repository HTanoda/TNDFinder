using System.Globalization;
using System.Text.RegularExpressions;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;

namespace TndFinder.Core.Import;

/// <summary>フォルダーごとに覚えた表示設定 (remember.xml の 1 項目)。</summary>
public sealed record FolderViewMemory(string NormalizedPath, ViewSettings View, DateTimeOffset LastUsed);

/// <summary>
/// remember.xml。Columns は <c>"key" width</c> の並び。SortColumn をそのまま使い、
/// SortColumns (prop:…;…) の 2 列目以降は捨てる。並び順の向きは Tablacus がこの属性に持たないので昇順。
/// Path は PathNormalizer.Normalize (対応表なし) で正規化する。Time は Unix ミリ秒。
/// </summary>
public static partial class TablacusRememberParser
{
    [GeneratedRegex("\"([^\"]*)\"\\s+(-?\\d+)")]
    private static partial Regex ColumnPair();

    public static IReadOnlyList<FolderViewMemory> Parse(Stream xml)
    {
        var root = TablacusXml.Load(xml).Root;
        if (root is null) return Array.Empty<FolderViewMemory>();

        var result = new List<FolderViewMemory>();
        foreach (var item in root.Elements("Item"))
        {
            var path = TablacusXml.Attr(item, "Path");
            if (string.IsNullOrWhiteSpace(path)) continue;

            var view = new ViewSettings();
            var mode = TablacusXml.IntAttr(item, "ViewMode", (int)ViewMode.Details);
            view.Mode = Enum.IsDefined(typeof(ViewMode), mode) ? (ViewMode)mode : ViewMode.Details;
            view.Columns = ParseColumns(TablacusXml.Attr(item, "Columns"));
            var sort = TablacusXml.Attr(item, "SortColumn");
            if (!string.IsNullOrWhiteSpace(sort)) view.SortColumn = sort;
            view.SortDescending = false;

            var lastUsed = DateTimeOffset.MinValue;
            if (long.TryParse(TablacusXml.Attr(item, "Time"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms)
                && ms >= 0 && ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                lastUsed = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }

            result.Add(new FolderViewMemory(PathNormalizer.Normalize(path, null), view, lastUsed));
        }
        return result;
    }

    private static List<ColumnSpec> ParseColumns(string? columns)
    {
        var list = new List<ColumnSpec>();
        if (string.IsNullOrEmpty(columns)) return list;
        foreach (Match m in ColumnPair().Matches(columns))
        {
            if (m.Groups[1].Value.Length == 0) continue;
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var width)) continue;
            list.Add(new ColumnSpec(m.Groups[1].Value, width));
        }
        return list;
    }
}
