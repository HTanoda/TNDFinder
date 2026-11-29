using System.Text.Json;
using System.Text.Json.Serialization;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Storage;

/// <summary>
/// タブごとの直近のファイル一覧 (起動直後に前回の一覧を先に見せるためのキャッシュ)。
/// 1 タブあたり先頭 <see cref="MaxItems"/> 件まで。超えた分は捨てて Truncated=true を記録する。
/// 一覧を読んだパスも JSON に入れて返す (path を持たない古い行は Path="" で返り、呼び出し側では不一致 = 無い扱い)。
/// Core の <see cref="IListingCache"/> の実装 (FolderListingService が使う)。
/// 公開メソッドは <see cref="WorkspaceDb.SyncRoot"/> を握る (FolderListingService はワーカーのスレッドから Put する)。
/// </summary>
public sealed class ListingCacheRepository(WorkspaceDb db) : IListingCache
{
    public const int MaxItems = 2000;

    // SQLite のパラメータ数上限 (既定 32766、古い版は 999) を下回るよう分割する
    private const int ChunkSize = 500;

    public void Put(Guid tabId, string path, DateTimeOffset at, IReadOnlyList<ListingEntry> items)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(items);
        var truncated = items.Count > MaxItems;
        var payload = new CachePayload
        {
            Path = path,
            Truncated = truncated,
            Items = truncated ? items.Take(MaxItems).ToList() : items.ToList(),
        };
        var json = JsonSerializer.Serialize(payload, WorkspaceJson.Options);

        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO tab_listing_cache(tab_id, captured_at, json) VALUES ($tab, $at, $json)";
            cmd.Parameters.AddWithValue("$tab", tabId.ToString("D"));
            cmd.Parameters.AddWithValue("$at", WorkspaceDb.ToDbTime(at));
            cmd.Parameters.AddWithValue("$json", json);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>キャッシュが無ければ null。At は UTC のオフセットで返る (時刻としては保存したものと同じ)。</summary>
    public (string Path, DateTimeOffset At, IReadOnlyList<ListingEntry> Items, bool Truncated)? Get(Guid tabId)
    {
        string atText;
        string json;
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT captured_at, json FROM tab_listing_cache WHERE tab_id = $tab";
            cmd.Parameters.AddWithValue("$tab", tabId.ToString("D"));
            using var r = cmd.ExecuteReader();
            if (!r.Read())
            {
                return null;
            }

            atText = r.GetString(0);
            json = r.GetString(1);
        }

        var at = WorkspaceDb.FromDbTime(atText);
        var payload = JsonSerializer.Deserialize<CachePayload>(json, WorkspaceJson.Options)
            ?? throw new JsonException("Listing cache JSON was null.");
        return (payload.Path ?? "", at, payload.Items, payload.Truncated);
    }

    /// <summary>liveTabIds に含まれないタブの行を削除し、削除した行数を返す。</summary>
    public int RemoveExcept(IEnumerable<Guid> liveTabIds)
    {
        ArgumentNullException.ThrowIfNull(liveTabIds);
        var live = new HashSet<string>(liveTabIds.Select(g => g.ToString("D")), StringComparer.OrdinalIgnoreCase);
        lock (db.SyncRoot)
        {
            var conn = db.Connection;
            using var tx = conn.BeginTransaction();

            var orphans = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT tab_id FROM tab_listing_cache";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetString(0);
                    if (!live.Contains(id))
                    {
                        orphans.Add(id);
                    }
                }
            }

            foreach (var chunk in orphans.Chunk(ChunkSize))
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                var names = new string[chunk.Length];
                for (var i = 0; i < chunk.Length; i++)
                {
                    names[i] = "$p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    cmd.Parameters.AddWithValue(names[i], chunk[i]);
                }

                // 値はすべてパラメータ。文字列に組むのはパラメータ名だけ。
                cmd.CommandText = $"DELETE FROM tab_listing_cache WHERE tab_id IN ({string.Join(",", names)})";
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return orphans.Count;
        }
    }

    private sealed class CachePayload
    {
        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("truncated")]
        public bool Truncated { get; set; }

        [JsonPropertyName("items")]
        public List<ListingEntry> Items { get; set; } = new();
    }
}
