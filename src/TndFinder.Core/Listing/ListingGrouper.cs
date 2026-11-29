using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>グループ化した一覧の 1 グループ。<paramref name="Key"/> は保存しない内部の名前 (読み直しの前後で同じグループを同じ値にする)。</summary>
public sealed record ListingGroup(string Key, string Title, IReadOnlyList<ListingEntry> Items);

/// <summary>「今日」などの基準。テストで時計を固定するために呼び出し側が渡す。</summary>
public sealed record GroupClock(DateTimeOffset NowUtc, TimeZoneInfo Zone, DayOfWeek FirstDayOfWeek);

/// <summary>
/// 一覧の項目を、更新日時・名前・種類・サイズのグループに振り分ける純関数 (K03)。
/// 空のグループは返さない。グループの中はフォルダーとファイルを分けずに並べる。
/// </summary>
public static class ListingGrouper
{
    private const string FolderTypeKey = "type.folder";

    private static readonly (string Key, string Title)[] DateTable =
    {
        ("date.today", "今日"), ("date.yesterday", "昨日"), ("date.thisWeek", "今週"), ("date.lastWeek", "先週"),
        ("date.thisMonth", "今月"), ("date.lastMonth", "先月"), ("date.thisYear", "今年"), ("date.older", "かなり前"),
    };

    private static readonly (string Key, string Title)[] NameTable =
    {
        ("name.digit", "0 - 9"), ("name.ah", "A - H"), ("name.ip", "I - P"), ("name.qz", "Q - Z"),
        ("name.kana", "かな"), ("name.kanji", "漢字"), ("name.other", "その他"),
    };

    private static readonly (string Key, string Title)[] SizeTable =
    {
        ("size.gigantic", "超巨大 (4 GB 超)"), ("size.huge", "巨大 (1 - 4 GB)"), ("size.large", "大 (128 MB - 1 GB)"),
        ("size.medium", "中 (1 - 128 MB)"), ("size.small", "小 (16 KB - 1 MB)"), ("size.tiny", "極小 (0 - 16 KB)"),
        ("size.empty", "空 (0 KB)"), ("size.folder", "フォルダー"),
    };

    private const long Kb = 1024;
    private const long Mb = 1024 * Kb;
    private const long Gb = 1024 * Mb;

    public static IReadOnlyList<ListingGroup> Group(
        IEnumerable<ListingEntry> items,
        string groupColumn,
        string? sortColumn,
        bool descending,
        IComparer<string> nameComparer,
        GroupClock clock)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(nameComparer);
        ArgumentNullException.ThrowIfNull(clock);
        if (!ListingColumns.IsKnown(groupColumn))
        {
            throw new ArgumentException($"Unknown group column: {groupColumn}", nameof(groupColumn));
        }

        // ListingSorter と同じく、知らない並べ替えの列は名前として扱う。
        var effectiveSort = ListingColumns.IsKnown(sortColumn) ? sortColumn! : ListingColumns.Name;
        var sameColumn = effectiveSort == groupColumn;

        var buckets = new Dictionary<string, List<ListingEntry>>();
        var folderTitle = (string?)null;
        var fileTypeTitles = new Dictionary<string, string>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.NowUtc, clock.Zone).DateTime);

        foreach (var entry in items)
        {
            string key;
            switch (groupColumn)
            {
                case ListingColumns.Modified:
                    key = DateKey(entry.Modified, today, clock);
                    break;
                case ListingColumns.Name:
                    key = NameKey(entry.Name);
                    break;
                case ListingColumns.Size:
                    key = SizeKey(entry);
                    break;
                default:
                    if (entry.IsDirectory)
                    {
                        key = FolderTypeKey;
                        folderTitle ??= entry.TypeText ?? "";
                    }
                    else
                    {
                        var text = entry.TypeText ?? "";
                        key = "type:" + text;
                        fileTypeTitles[key] = text;
                    }
                    break;
            }
            if (!buckets.TryGetValue(key, out var list))
            {
                buckets[key] = list = new List<ListingEntry>();
            }
            list.Add(entry);
        }

        List<(string Key, string Title)> ordered;
        switch (groupColumn)
        {
            case ListingColumns.Modified:
                ordered = Table(DateTable, buckets, reverse: sameColumn && !descending);
                break;
            case ListingColumns.Name:
                ordered = Table(NameTable, buckets, reverse: sameColumn && descending);
                break;
            case ListingColumns.Size:
                ordered = Table(SizeTable, buckets, reverse: sameColumn && !descending);
                break;
            default:
                ordered = new List<(string, string)>();
                if (buckets.ContainsKey(FolderTypeKey))
                {
                    ordered.Add((FolderTypeKey, folderTitle ?? ""));
                }
                ordered.AddRange(fileTypeTitles
                    .OrderBy(kv => kv.Value, nameComparer)
                    .Select(kv => (kv.Key, kv.Value)));
                if (sameColumn && descending)
                {
                    ordered.Reverse();
                }
                break;
        }

        return ordered
            .Select(g => new ListingGroup(
                g.Key,
                g.Title,
                ListingSorter.Sort(buckets[g.Key], sortColumn, descending, nameComparer, foldersFirst: false)))
            .ToArray();
    }

    private static List<(string Key, string Title)> Table(
        (string Key, string Title)[] table,
        Dictionary<string, List<ListingEntry>> buckets,
        bool reverse)
    {
        var result = table.Where(t => buckets.ContainsKey(t.Key)).ToList();
        if (reverse)
        {
            result.Reverse();
        }
        return result;
    }

    private static string DateKey(DateTimeOffset modified, DateOnly today, GroupClock clock)
    {
        // 既定値 (未設定) は時間帯の変換で範囲外になりうるので、先に「かなり前」へ入れる。
        if (modified.UtcDateTime < DateTime.MinValue.AddDays(2))
        {
            return "date.older";
        }
        var d = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(modified, clock.Zone).DateTime);
        if (d >= today)
        {
            return "date.today";
        }
        if (d == today.AddDays(-1))
        {
            return "date.yesterday";
        }
        var weekStart = today.AddDays(-((7 + (int)today.DayOfWeek - (int)clock.FirstDayOfWeek) % 7));
        if (d >= weekStart)
        {
            return "date.thisWeek";
        }
        if (d >= weekStart.AddDays(-7))
        {
            return "date.lastWeek";
        }
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        if (d >= monthStart)
        {
            return "date.thisMonth";
        }
        if (d >= monthStart.AddMonths(-1))
        {
            return "date.lastMonth";
        }
        return d >= new DateOnly(today.Year, 1, 1) ? "date.thisYear" : "date.older";
    }

    private static string NameKey(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "name.other";
        }
        var c = name[0];
        if (char.IsSurrogate(c))
        {
            return "name.other";
        }
        // 全角の数字・英字は半角にそろえて判定する。
        if (c is >= '０' and <= '９')
        {
            c = (char)(c - 0xFEE0);
        }
        else if (c is >= 'Ａ' and <= 'Ｚ' or >= 'ａ' and <= 'ｚ')
        {
            c = (char)(c - 0xFEE0);
        }
        if (c is >= '0' and <= '9')
        {
            return "name.digit";
        }
        if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
        {
            var u = char.ToUpperInvariant(c);
            return u <= 'H' ? "name.ah" : u <= 'P' ? "name.ip" : "name.qz";
        }
        if (c is >= '぀' and <= 'ヿ' or >= 'ｦ' and <= 'ﾟ')
        {
            return "name.kana";
        }
        if (c is >= '㐀' and <= '䶿' or >= '一' and <= '鿿' or >= '豈' and <= '﫿')
        {
            return "name.kanji";
        }
        return "name.other";
    }

    private static string SizeKey(ListingEntry e)
    {
        if (e.IsDirectory)
        {
            return "size.folder";
        }
        var s = e.Size;
        if (s <= 0)
        {
            return "size.empty";
        }
        if (s <= 16 * Kb)
        {
            return "size.tiny";
        }
        if (s <= Mb)
        {
            return "size.small";
        }
        if (s <= 128 * Mb)
        {
            return "size.medium";
        }
        if (s <= Gb)
        {
            return "size.large";
        }
        return s <= 4 * Gb ? "size.huge" : "size.gigantic";
    }
}
