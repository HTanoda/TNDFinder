using TndFinder.Core.Model;

namespace TndFinder.Core.Listing;

/// <summary>
/// タブごとの直近の一覧 (実装は Storage の ListingCacheRepository)。Core は Storage を参照しないので
/// インターフェースをここに置く。キーはタブ ID で、一覧を読んだパスも一緒に持つ
/// (タブが別のフォルダへ移ったあとに、前のフォルダの一覧を見せないため)。
/// </summary>
public interface IListingCache
{
    /// <summary>キャッシュが無ければ null。パスを記録していない古い行は Path = ""。</summary>
    (string Path, DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)? Get(Guid tabId);

    void Put(Guid tabId, string path, DateTimeOffset at, IReadOnlyList<ListingEntry> items);
}
