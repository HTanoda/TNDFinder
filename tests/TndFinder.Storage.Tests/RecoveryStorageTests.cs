using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

/// <summary>Task 6 A3: 壊れた行を上書きする前のデータベースの写しと、復元ポイントの削除を止める印。</summary>
public sealed class RecoveryStorageTests : DbTestBase
{
    private string Stamp => Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");

    private static string RowJson(string path)
    {
        using var raw = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = "SELECT json FROM workspace WHERE id = 1";
        return (string)cmd.ExecuteScalar()!;
    }

    private static void WriteBrokenRow(WorkspaceDb db)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO workspace(id, json, saved_at) VALUES (1, '{\"Groups\":[{\"Panes\":', '2026-11-08T03:04:05.0000000+00:00')";
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void BackupCopy_KeepsTheBrokenRow_UnderAFreeName()
    {
        var db = OpenDb();
        WriteBrokenRow(db);

        var name = db.BackupCopy(Clock);

        Assert.Equal($"workspace.broken-{Stamp}.db", name);
        Assert.Equal("{\"Groups\":[{\"Panes\":", RowJson(Path.Combine(Root, name)));
        // 元の DB はそのまま使える
        // 版の印を先に読む (D4) ので、JsonException の派生型でもよい (呼び出し側は JsonException で受ける)
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => new WorkspaceRepository(db, Clock).Load());
    }

    [Fact]
    public void BackupCopy_NameTaken_UsesTheNextNumber_DoesNotOverwrite()
    {
        var taken = Path.Combine(Root, $"workspace.broken-{Stamp}.db");
        File.WriteAllText(taken, "an earlier quarantine");
        var db = OpenDb();
        WriteBrokenRow(db);

        var name = db.BackupCopy(Clock);

        Assert.Equal($"workspace.broken-{Stamp}-2.db", name);
        Assert.Equal("an earlier quarantine", File.ReadAllText(taken));
        Assert.Equal("{\"Groups\":[{\"Panes\":", RowJson(Path.Combine(Root, name)));
    }

    // ---- D7 / E2: 退避は消さない。移せなければ短くやり直し、駄目なら移した物を戻してやめる ----

    private (string Main, byte[] MainBytes, byte[] Wal, byte[] Shm) ThreeFiles()
    {
        // SQLite を通さずに 3 つのファイルを置く (SQLite は失敗した接続を閉じるときに付属ファイルを自分で消すので、退避だけを直接試す)
        var main = Path.Combine(Root, "workspace.db");
        var bytes = (new byte[] { 1, 2, 3 }, new byte[] { 4, 5 }, new byte[] { 6 });
        File.WriteAllBytes(main, bytes.Item1);
        File.WriteAllBytes(main + "-wal", bytes.Item2);
        File.WriteAllBytes(main + "-shm", bytes.Item3);
        return (main, bytes.Item1, bytes.Item2, bytes.Item3);
    }

    [Fact]
    public void Quarantine_SecondMoveAlwaysFails_DeletesNothing_PutsTheFirstBack_Throws()
    {
        var (main, mainBytes, wal, shm) = ThreeFiles();
        var waits = new List<TimeSpan>();

        var e = Assert.Throws<IOException>(() => WorkspaceDb.Quarantine(main, Clock, (from, to) =>
        {
            if (from.EndsWith("-shm", StringComparison.Ordinal))
            {
                throw new IOException("in use");
            }
            File.Move(from, to, overwrite: false);
        }, waits.Add));

        // 消していない・移した -wal は元の名前へ戻っている・本体はそのまま
        Assert.Equal(wal, File.ReadAllBytes(main + "-wal"));
        Assert.Equal(shm, File.ReadAllBytes(main + "-shm"));
        Assert.Equal(mainBytes, File.ReadAllBytes(main));
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
        Assert.Equal(3, waits.Count);
        Assert.Contains("workspace.db-shm", e.Message);
        Assert.Contains("戻しました", e.Message);
    }

    [Fact]
    public void Quarantine_AMoveFailsTwice_ThenWorks_AllThreeAreQuarantined()
    {
        var (main, mainBytes, wal, _) = ThreeFiles();
        var waits = new List<TimeSpan>();
        var failures = 0;

        WorkspaceDb.Quarantine(main, Clock, (from, to) =>
        {
            if (from.EndsWith("-wal", StringComparison.Ordinal) && failures++ < 2)
            {
                throw new UnauthorizedAccessException("denied");
            }
            File.Move(from, to, overwrite: false);
        }, waits.Add);

        var stamp = Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        Assert.Equal(wal, File.ReadAllBytes(Path.Combine(Root, $"workspace.broken-{stamp}.db-wal")));
        Assert.Equal(mainBytes, File.ReadAllBytes(Path.Combine(Root, $"workspace.broken-{stamp}.db")));
        Assert.Equal(new[] { 100.0, 200.0 }, waits.Select(w => w.TotalMilliseconds));
    }

    [Fact]
    public void Quarantine_MainFails_AndPuttingTheWalBackFailsToo_KeepsBothErrors_AndSaysWhereTheWalIs()
    {
        var (main, _, wal, _) = ThreeFiles();
        var stamp = Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");

        var e = Assert.Throws<IOException>(() => WorkspaceDb.Quarantine(main, Clock, (from, to) =>
        {
            if (from == main)
            {
                throw new IOException("main in use");
            }
            File.Move(from, to, overwrite: false);
            if (from.EndsWith("-wal", StringComparison.Ordinal))
            {
                // 移したあとに、元の名前の場所がふさがる (戻せない)
                File.WriteAllText(main + "-wal", "taken");
            }
        }, _ => { }));

        var agg = Assert.IsType<AggregateException>(e.InnerException);
        Assert.Contains(agg.InnerExceptions, x => x.Message == "main in use");
        Assert.Equal(2, agg.InnerExceptions.Count);
        Assert.Contains($"workspace.broken-{stamp}.db-wal", e.Message);
        Assert.Equal(wal, File.ReadAllBytes(Path.Combine(Root, $"workspace.broken-{stamp}.db-wal"))); // 消していない
    }

    /// <summary>本体のファイルだけを写して (-wal なし) 開き、復元ポイントの数を数える (停電で -wal の確定前の分を失った状態の近似)。</summary>
    private long RowsInMainFileOnly(string file, string table)
    {
        var copy = Path.Combine(Root, "main-only-" + Guid.NewGuid().ToString("N") + ".db");
        File.Copy(Path.Combine(Root, file), copy);
        using var raw = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString());
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)cmd.ExecuteScalar()!;
    }

    private static void PlainCheckpoint(WorkspaceDb db)
    {
        // 表を作った分は先に本体へ (テストの前提をそろえる。確かめたいのは、このあとの 1 行)
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void CheckpointFull_PutsTheBeforeRestorePointIntoTheMainFile()
    {
        // Task 6 B4: WAL + synchronous=NORMAL では、確定した復元ポイントがまだ -wal にしか無い。停電で -wal を失うと戻せない
        var db = OpenDb("snapshots.db");
        PlainCheckpoint(db);
        new SnapshotRepository(db, Clock).Take(SampleWorkspace(), "before-restore");

        db.CheckpointFull();

        Assert.Equal(1L, RowsInMainFileOnly("snapshots.db", "snapshots"));
    }

    [Fact]
    public void CheckpointFull_PutsTheExitSaveIntoTheMainFile()
    {
        var db = OpenDb();
        PlainCheckpoint(db);
        new WorkspaceRepository(db, Clock).Save(SampleWorkspace());

        db.CheckpointFull();

        Assert.Equal(1L, RowsInMainFileOnly("workspace.db", "workspace"));
    }

    [Fact]
    public void BackupCopy_FailsTwice_ThenWorks_WithShortWaits()
    {
        // Task 6 E2: 作ったばかりの写しのファイルをほかのプログラムが一瞬開くだけで、起動をやめない
        var db = OpenDb();
        WriteBrokenRow(db);
        var waits = new List<TimeSpan>();
        var calls = 0;

        var name = db.BackupCopy(Clock, target =>
        {
            if (calls++ < 2)
            {
                throw new IOException("in use");
            }
            using var cmd = db.Connection.CreateCommand();
            cmd.CommandText = "VACUUM INTO $p";
            cmd.Parameters.AddWithValue("$p", target);
            cmd.ExecuteNonQuery();
        }, waits.Add);

        Assert.Equal($"workspace.broken-{Stamp}.db", name);
        Assert.Equal("{\"Groups\":[{\"Panes\":", RowJson(Path.Combine(Root, name)));
        Assert.Equal(new[] { 100.0, 200.0 }, waits.Select(w => w.TotalMilliseconds));
    }

    [Fact]
    public void BackupCopy_AlwaysFails_Throws_AndLeavesNoHalfCopy()
    {
        var db = OpenDb();
        WriteBrokenRow(db);

        Assert.Throws<IOException>(() => db.BackupCopy(Clock, _ => throw new IOException("in use"), _ => { }));

        Assert.Empty(Directory.GetFiles(Root, "workspace.broken-*"));
    }

    // ---- Task 6 N8: 名前の予約と写しを 1 つの操作としてやり直し、元の失敗を残す ----

    [Fact]
    public void BackupCopy_KeepsFailing_ThrowsTheFirstFailure_NotTheLast()
    {
        var db = OpenDb();
        WriteBrokenRow(db);
        var calls = 0;

        var ex = Assert.Throws<IOException>(() => db.BackupCopy(Clock,
            _ => throw new IOException(++calls == 1 ? "first failure" : "later failure"), _ => { }));

        Assert.Equal("first failure", ex.Message);
        Assert.True(calls > 1);
    }

    [Fact]
    public void BackupCopy_Retry_ReservesTheNameAgainBeforeWriting()
    {
        // やり直しで名前を取り直せなかったのに、取っていない名前へ写しを書かない
        var db = OpenDb();
        WriteBrokenRow(db);
        var reserves = 0;
        var writes = new List<bool>(); // 書くときに、その名前を自分で取ってあったか
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var name = db.BackupCopy(Clock,
            target =>
            {
                writes.Add(reserved.Contains(target));
                if (writes.Count == 1)
                {
                    reserved.Remove(target); // 失敗した写しは呼び出し側が消す
                    throw new IOException("in use");
                }
                using var cmd = db.Connection.CreateCommand();
                cmd.CommandText = "VACUUM INTO $p";
                cmd.Parameters.AddWithValue("$p", target);
                cmd.ExecuteNonQuery();
            },
            _ => { },
            target =>
            {
                // 2 回目の予約 (やり直しの最初) だけ一瞬失敗する
                if (++reserves == 2)
                {
                    throw new IOException("reserve busy");
                }
                using (new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                }
                reserved.Add(target);
            });

        Assert.Equal($"workspace.broken-{Stamp}.db", name);
        Assert.All(writes, w => Assert.True(w));
        Assert.Equal(2, writes.Count);
        Assert.Equal(3, reserves);
    }

    [Fact]
    public void PruneHold_OffByDefault_OnAfterTurnOn_SurvivesANewInstance_OffAfterTurnOff()
    {
        var path = Path.Combine(Root, SnapshotPruneHold.FileName);

        Assert.False(new SnapshotPruneHold(path).IsOn());
        Assert.Null(new SnapshotPruneHold(path).HeldSince(Clock.UtcNow));
        Assert.False(File.Exists(path)); // 無い印を、日時を調べるついでに作らない
        new SnapshotPruneHold(path).TurnOn(Clock.UtcNow);
        Assert.True(new SnapshotPruneHold(path).IsOn());
        Assert.Equal(Clock.UtcNow, new SnapshotPruneHold(path).HeldSince(Clock.UtcNow.AddDays(1)));
        new SnapshotPruneHold(path).TurnOff();
        Assert.False(new SnapshotPruneHold(path).IsOn());
        new SnapshotPruneHold(path).TurnOff(); // 無いときも例外にしない
    }

    [Fact]
    public void PruneHold_UnreadableStart_StartsFromTheFileTime()
    {
        // 前の版の印 (日時なし) や壊れた中身: 止めている。起点はファイルの更新日時 (Task 6 N3: 外れなくならない)
        var path = Path.Combine(Root, SnapshotPruneHold.FileName);
        File.WriteAllText(path, "Restore points are not pruned until the workspace loads normally again.\n");
        var written = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);

        var hold = new SnapshotPruneHold(path);

        Assert.True(hold.IsOn());
        Assert.Equal(new DateTimeOffset(written), hold.HeldSince(Clock.UtcNow));
    }

    [Fact]
    public void PruneHold_ZeroBytes_IsReleasedThirtyDaysAfterTheFileTime()
    {
        // 0 バイトの印 (書きかけで落ちた): 更新日時から 30 日で外れる (N3)
        var path = Path.Combine(Root, SnapshotPruneHold.FileName);
        File.WriteAllBytes(path, Array.Empty<byte>());
        var written = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);

        var since = new SnapshotPruneHold(path).HeldSince(Clock.UtcNow);

        Assert.Equal(new DateTimeOffset(written), since);
        Assert.True(TndFinder.Core.Workspaces.StartupRecovery.ShouldReleaseHold(since, new DateTimeOffset(written).AddDays(30), userRestored: false));
        Assert.False(TndFinder.Core.Workspaces.StartupRecovery.ShouldReleaseHold(since, new DateTimeOffset(written).AddDays(29), userRestored: false));
    }

    [Fact]
    public void PruneHold_ReminderCount_StartsAtZero_CountsUp_AndKeepsTheStart()
    {
        var path = Path.Combine(Root, SnapshotPruneHold.FileName);
        var hold = new SnapshotPruneHold(path);
        hold.TurnOn(Clock.UtcNow);

        Assert.Equal(0, hold.RemindersShown());
        hold.RecordReminderShown(Clock.UtcNow);
        hold.RecordReminderShown(Clock.UtcNow);

        Assert.Equal(2, new SnapshotPruneHold(path).RemindersShown());
        Assert.Equal(Clock.UtcNow, new SnapshotPruneHold(path).HeldSince(Clock.UtcNow.AddDays(3)));
        // 一時ファイル (…tmp-*) を残さない
        Assert.Equal(new[] { SnapshotPruneHold.FileName }, Directory.GetFiles(Root).Select(Path.GetFileName));
    }

    [Fact]
    public void PruneHold_OldOneLineMark_HasShownNoReminder()
    {
        var path = Path.Combine(Root, SnapshotPruneHold.FileName);
        File.WriteAllText(path, Clock.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture) + "\n");

        Assert.Equal(0, new SnapshotPruneHold(path).RemindersShown());
        Assert.Equal(Clock.UtcNow, new SnapshotPruneHold(path).HeldSince(Clock.UtcNow));
    }

    [Fact]
    public void PruneHold_IsOn_RetriesATransientError_BeforeSayingOn()
    {
        // 一瞬の IO の失敗 (ほかのプログラムが一瞬握った) で「止めている」と決めない (N3): 短くやり直し、「無い」と言われたら false
        var calls = 0;
        var hold = new SnapshotPruneHold(Path.Combine(Root, SnapshotPruneHold.FileName),
            p => ++calls == 1 ? throw new IOException("busy") : throw new FileNotFoundException("none", p),
            _ => { });

        var on = hold.IsOn();

        Assert.False(on);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void PruneHold_IsOn_KeepsFailing_StaysOn()
    {
        var calls = 0;
        var hold = new SnapshotPruneHold(Path.Combine(Root, SnapshotPruneHold.FileName),
            _ => { calls++; throw new IOException("busy"); },
            _ => { });

        var on = hold.IsOn();

        Assert.True(on);
        Assert.True(calls > 1);
    }

    [Fact]
    public void PruneHold_CannotBeChecked_CountsAsOn()
    {
        // 印の場所が開けない (フォルダーの代わりにファイルがある = 中を見に行けない): 「無い」ではないので、消さない側 (止めている) に倒す
        var notADir = Path.Combine(Root, "not-a-folder");
        File.WriteAllText(notADir, "x");

        Assert.True(new SnapshotPruneHold(Path.Combine(notADir, SnapshotPruneHold.FileName)).IsOn());
    }
}
