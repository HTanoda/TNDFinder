using System.Text.Json;
using TndFinder.Core.Import;
using TndFinder.Core.Model;

namespace TndFinder.Storage;

/// <summary>
/// フォルダごとの表示設定の記憶。キーは呼び出し側で正規化済みのパスをそのまま使う。
/// 公開メソッドは <see cref="WorkspaceDb.SyncRoot"/> を握る。
/// </summary>
public sealed class FolderViewMemoryRepository(WorkspaceDb db)
{
    public const int DefaultMax = 2000;

    public void Upsert(FolderViewMemory m)
    {
        ArgumentNullException.ThrowIfNull(m);
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO folder_view_memory(norm_path, json, last_used) VALUES ($path, $json, $lastUsed)";
            cmd.Parameters.AddWithValue("$path", m.NormalizedPath);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(m.View, WorkspaceJson.Options));
            cmd.Parameters.AddWithValue("$lastUsed", WorkspaceDb.ToDbTime(m.LastUsed));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>まとめて入れる (同じキーは置き換え)。1 トランザクション。入れた件数を返す (取り込み・持ち運び用)。</summary>
    public int UpsertAll(IEnumerable<FolderViewMemory> memories)
    {
        ArgumentNullException.ThrowIfNull(memories);
        lock (db.SyncRoot)
        {
            var conn = db.Connection;
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO folder_view_memory(norm_path, json, last_used) VALUES ($path, $json, $lastUsed)";
            var path = cmd.Parameters.Add("$path", Microsoft.Data.Sqlite.SqliteType.Text);
            var json = cmd.Parameters.Add("$json", Microsoft.Data.Sqlite.SqliteType.Text);
            var lastUsed = cmd.Parameters.Add("$lastUsed", Microsoft.Data.Sqlite.SqliteType.Text);
            var count = 0;
            foreach (var m in memories)
            {
                ArgumentNullException.ThrowIfNull(m);
                path.Value = m.NormalizedPath;
                json.Value = JsonSerializer.Serialize(m.View, WorkspaceJson.Options);
                lastUsed.Value = WorkspaceDb.ToDbTime(m.LastUsed);
                cmd.ExecuteNonQuery();
                count++;
            }
            tx.Commit();
            return count;
        }
    }

    /// <summary>全件 (最近使った順)。持ち運びの書き出し用。</summary>
    public IReadOnlyList<FolderViewMemory> All()
    {
        lock (db.SyncRoot)
        {
            var result = new List<FolderViewMemory>();
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT norm_path, json, last_used FROM folder_view_memory ORDER BY last_used DESC, norm_path";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var view = JsonSerializer.Deserialize<ViewSettings>(r.GetString(1), WorkspaceJson.Options) ?? new ViewSettings();
                result.Add(new FolderViewMemory(r.GetString(0), view, WorkspaceDb.FromDbTime(r.GetString(2))));
            }
            return result;
        }
    }

    /// <summary>記憶が無ければ null。</summary>
    public ViewSettings? Find(string normalizedPath)
    {
        ArgumentNullException.ThrowIfNull(normalizedPath);
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT json FROM folder_view_memory WHERE norm_path = $path";
            cmd.Parameters.AddWithValue("$path", normalizedPath);
            return cmd.ExecuteScalar() is string json
                ? JsonSerializer.Deserialize<ViewSettings>(json, WorkspaceJson.Options)
                : null;
        }
    }

    /// <summary>最近使った順に max 件だけ残し、削除した件数を返す。</summary>
    public int PruneTo(int max = DefaultMax)
    {
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText =
                "DELETE FROM folder_view_memory WHERE norm_path NOT IN " +
                "(SELECT norm_path FROM folder_view_memory ORDER BY last_used DESC, norm_path LIMIT $max)";
            cmd.Parameters.AddWithValue("$max", Math.Max(max, 0));
            return cmd.ExecuteNonQuery();
        }
    }
}
