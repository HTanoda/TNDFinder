using System.Text.Json;
using TndFinder.Core.Model;
using TndFinder.Core.Time;

namespace TndFinder.Storage;

/// <summary>現在のワークスペース (workspace テーブルの 1 行だけ) の保存と読み込み。公開メソッドは <see cref="WorkspaceDb.SyncRoot"/> を握る。</summary>
public sealed class WorkspaceRepository(WorkspaceDb db, IClock clock)
{
    /// <summary>1 トランザクションで workspace 行 (id=1) を置き換える (<see cref="SaveJson"/> の薄い包み)。</summary>
    public void Save(Workspace w)
    {
        ArgumentNullException.ThrowIfNull(w);
        SaveJson(WorkspaceJson.Serialize(w));
    }

    /// <summary>
    /// <see cref="WorkspaceJson.Serialize"/> 済みの文字列で workspace 行 (id=1) を置き換える。
    /// 自動保存はモデルの持ち主 (UI スレッド) で文字列にしてから、書き込みだけをワーカーで行う。空なら ArgumentException。
    /// </summary>
    public void SaveJson(string json)
    {
        ArgumentException.ThrowIfNullOrEmpty(json);
        lock (db.SyncRoot)
        {
            var conn = db.Connection;
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO workspace(id, json, saved_at) VALUES (1, $json, $savedAt)";
                cmd.Parameters.AddWithValue("$json", json);
                cmd.Parameters.AddWithValue("$savedAt", WorkspaceDb.ToDbTime(clock.UtcNow));
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>
    /// 書いた行をディスクへ確実に書き出す (<see cref="WorkspaceDb.CheckpointFull"/>。終了時の保存の最後で呼ぶ)。
    /// 終わりきったら true、ほかの読み手がいて終わりきらなければ false (Task 6 N5)。失敗は例外。
    /// </summary>
    public bool Flush() => db.CheckpointFull();

    /// <summary>
    /// 保存済みの行が無ければ null。JSON が壊れていれば JsonException (呼び出し側がスナップショットへ切り替える)。
    /// 作業場の版 (SchemaVersion) がこの版より新しければ <see cref="NewerFormatException"/> (壊れた物として扱わない。Task 6 A7)。
    /// </summary>
    public Workspace? Load()
    {
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT json FROM workspace WHERE id = 1";
            var value = cmd.ExecuteScalar();
            if (value is null)
            {
                // 行そのものが無い (初めての起動)
                return null;
            }
            if (value is not string json)
            {
                // 行はあるが、中身が文字列でない (SQL の NULL・バイト列): 「無い」ではなく壊れた行 (上書きの前に残す。Task 6 D1)
                throw new JsonException($"workspace row is not text ({(value is DBNull ? "NULL" : value.GetType().Name)}).");
            }
            // 版の印を先に見る: 新しい版なら、中身が今の型で読めるかに関係なく起動をやめる (Task 6 D4)
            if (WorkspaceJson.PeekSchemaVersion(json) is { } version && version > Workspace.CurrentSchemaVersion)
            {
                throw new NewerFormatException("workspace.db の作業場", version, Workspace.CurrentSchemaVersion);
            }
            return WorkspaceJson.Deserialize(json);
        }
    }
}
