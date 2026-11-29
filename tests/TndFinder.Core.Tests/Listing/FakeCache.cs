using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

/// <summary>テスト用のキャッシュ (メモリ辞書)。Put の回数を数える。</summary>
public sealed class FakeCache : IListingCache
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, (string Path, DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)> _rows = new();
    private int _putCount;

    public int PutCount
    {
        get
        {
            lock (_gate)
            {
                return _putCount;
            }
        }
    }

    public (string Path, DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)? Get(Guid tabId)
    {
        lock (_gate)
        {
            return _rows.TryGetValue(tabId, out var row) ? row : null;
        }
    }

    public void Put(Guid tabId, string path, DateTimeOffset at, IReadOnlyList<ListingEntry> items)
    {
        lock (_gate)
        {
            _putCount++;
            _rows[tabId] = (path, at, items.ToList(), false);
        }
    }

    public void Seed(Guid tabId, string path, DateTimeOffset at, IReadOnlyList<ListingEntry> items, bool truncated = false)
    {
        lock (_gate)
        {
            _rows[tabId] = (path, at, items.ToList(), truncated);
        }
    }
}
