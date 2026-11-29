using TndFinder.Core.Model;
using TndFinder.Core.Time;

namespace TndFinder.Storage;

/// <summary>
/// ワークスペースの復元点。workspace.db とは別ファイル (snapshots.db) の WorkspaceDb で使い、
/// workspace.db の破損に巻き込まれないようにする。公開メソッドは <see cref="WorkspaceDb.SyncRoot"/> を握る。
/// </summary>
public sealed class SnapshotRepository(WorkspaceDb db, IClock clock)
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

    /// <summary>スナップショットを 1 件追加し、その行 id を返す。</summary>
    public long Take(Workspace w, string reason)
    {
        ArgumentNullException.ThrowIfNull(w);
        return TakeJson(WorkspaceJson.Serialize(w), reason);
    }

    /// <summary>
    /// <see cref="WorkspaceJson.Serialize"/> 済みの文字列でスナップショットを 1 件追加し、その行 id を返す
    /// (<see cref="Take"/> はこの薄い包み)。json が空なら ArgumentException。
    /// </summary>
    public long TakeJson(string json, string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(json);
        ArgumentNullException.ThrowIfNull(reason);
        lock (db.SyncRoot)
        {
            var conn = db.Connection;
            using var tx = conn.BeginTransaction();
            long id;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO snapshots(taken_at, reason, json) VALUES ($takenAt, $reason, $json); SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$takenAt", WorkspaceDb.ToDbTime(clock.UtcNow));
                cmd.Parameters.AddWithValue("$reason", reason);
                cmd.Parameters.AddWithValue("$json", json);
                id = (long)cmd.ExecuteScalar()!;
            }

            tx.Commit();
            return id;
        }
    }

    /// <summary>
    /// 撮った復元ポイントをディスクへ確実に書き出す (<see cref="WorkspaceDb.CheckpointFull"/>。入れ替える前の復元ポイントのあとで呼ぶ)。
    /// 終わりきったら true、ほかの読み手がいて終わりきらなければ false (Task 6 N5)。失敗は例外。
    /// </summary>
    public bool Flush() => db.CheckpointFull();

    /// <summary>古い順 (taken_at 昇順)。最後の要素が最新。日時の壊れた行は飛ばす (<paramref name="skipped"/> にその数。Task 6 D10)。</summary>
    public IReadOnlyList<(long Id, DateTimeOffset TakenAt, string Reason)> List(out int skipped) =>
        Read("SELECT id, taken_at, reason FROM snapshots ORDER BY taken_at, id", out skipped);

    /// <summary>
    /// 作った順 (行の ID) の新しい順。起動のときの立て直しが試す順 (時計が直されたあとでも、いちばん最近作った物から試す)。
    /// 復元ポイントの画面の並びは <see cref="List()"/> (日時の順) のまま。日時の壊れた行は飛ばす。
    /// </summary>
    public IReadOnlyList<(long Id, DateTimeOffset TakenAt, string Reason)> NewestFirstByCreation(out int skipped) =>
        Read("SELECT id, taken_at, reason FROM snapshots ORDER BY id DESC", out skipped);

    /// <summary>古い順 (taken_at 昇順)。最後の要素が最新。日時の壊れた行は飛ばす。</summary>
    public IReadOnlyList<(long Id, DateTimeOffset TakenAt, string Reason)> List() => List(out _);

    /// <summary>物理的な行の数 (日時の壊れた行も数える。Task 6 N1: 「空か」はこれで決める)。</summary>
    public long RowCount()
    {
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM snapshots";
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>
    /// 立て直しが試す候補。作った順 (行の ID) の新しい順で、日時の壊れた行も含む (日時は null = 不明。中身が良ければ使う。Task 6 N1)。
    /// </summary>
    public IReadOnlyList<(long Id, DateTimeOffset? TakenAt, string Reason)> RecoveryCandidates()
    {
        lock (db.SyncRoot)
        {
            var result = new List<(long, DateTimeOffset?, string)>();
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT id, taken_at, reason FROM snapshots ORDER BY id DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                DateTimeOffset? takenAt = !r.IsDBNull(1) && DateTimeOffset.TryParse(r.GetValue(1) as string,
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                    ? t
                    : null;
                result.Add((r.GetInt64(0), takenAt, r.IsDBNull(2) ? "" : Convert.ToString(r.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) ?? ""));
            }
            return result;
        }
    }

    private IReadOnlyList<(long Id, DateTimeOffset TakenAt, string Reason)> Read(string sql, out int skipped)
    {
        skipped = 0;
        lock (db.SyncRoot)
        {
            var result = new List<(long, DateTimeOffset, string)>();
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                // 1 行の日時が壊れていても、ほかの良い復元ポイントを使えなくしない
                if (r.IsDBNull(1) || !DateTimeOffset.TryParse(r.GetValue(1) as string, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var takenAt))
                {
                    skipped++;
                    continue;
                }
                result.Add((r.GetInt64(0), takenAt, r.IsDBNull(2) ? "" : Convert.ToString(r.GetValue(2), System.Globalization.CultureInfo.InvariantCulture) ?? ""));
            }

            return result;
        }
    }

    /// <summary>
    /// 指定 id のスナップショット。無ければ KeyNotFoundException。中の作業場の版がこの版より新しければ <see cref="NewerFormatException"/>
    /// (壊れた物と見分ける。Task 6 N6: 版の印を先に見る。新しい版の知らない値で読み込みが先に失敗しても見分けられる)。
    /// </summary>
    public Workspace Load(long id)
    {
        lock (db.SyncRoot)
        {
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "SELECT json FROM snapshots WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            if (cmd.ExecuteScalar() is not string json)
            {
                throw new KeyNotFoundException($"スナップショット {id} がありません。");
            }
            if (WorkspaceJson.PeekSchemaVersion(json) is { } version && version > Workspace.CurrentSchemaVersion)
            {
                throw new NewerFormatException($"復元ポイント {id}", version, Workspace.CurrentSchemaVersion);
            }
            return WorkspaceJson.Deserialize(json);
        }
    }

    /// <summary>期限での削除でも、作った順 (行の ID) で新しいこの数は消さない。</summary>
    public const int KeepNewestByCreation = 10;

    /// <summary>
    /// clock.UtcNow - maxAge より古いもの (日時で決める) を削る。ただし作った順 (行の ID) で新しい <see cref="KeepNewestByCreation"/> 件は日時に依らず残す。
    /// 続いて、作った順で新しい方から maxCount 件を超える分を削る (Task 6 B1: 日時の新しさで決めると、時計が先の日時だったあと直されたときに、
    /// 作った直後の「取り込みの前」「復元の前」の復元ポイントが消えうる)。どちらの規則でも作った順で最新の 1 件は必ず残す。
    /// 削除した件数を返す。maxAge 省略時は 30 日。
    /// </summary>
    public int Prune(TimeSpan? maxAge = null, int maxCount = 100)
    {
        var cutoff = WorkspaceDb.ToDbTime(clock.UtcNow - (maxAge ?? DefaultMaxAge));
        lock (db.SyncRoot)
        {
            var conn = db.Connection;
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT COUNT(*) FROM snapshots";
                if (cmd.ExecuteScalar() is not long n || n == 0)
                {
                    return 0;
                }
            }

            var deleted = 0;
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "DELETE FROM snapshots WHERE taken_at < $cutoff AND id NOT IN " +
                    "(SELECT id FROM snapshots ORDER BY id DESC LIMIT $keep)";
                cmd.Parameters.AddWithValue("$cutoff", cutoff);
                cmd.Parameters.AddWithValue("$keep", KeepNewestByCreation);
                deleted += cmd.ExecuteNonQuery();
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText =
                    "DELETE FROM snapshots WHERE id NOT IN " +
                    "(SELECT id FROM snapshots ORDER BY id DESC LIMIT $max)";
                cmd.Parameters.AddWithValue("$max", Math.Max(maxCount, 1));
                deleted += cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return deleted;
        }
    }
}
