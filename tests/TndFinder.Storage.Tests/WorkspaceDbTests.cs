using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

public sealed class WorkspaceDbTests : DbTestBase
{
    [Fact]
    public void Open_NewFile_CreatesSchema_UserVersion1()
    {
        var db = OpenDb();

        Assert.False(db.WasRecovered);
        Assert.Null(db.RecoveryMessage);
        Assert.Equal(1, WorkspaceDb.SchemaVersion);
        Assert.Equal(1L, Scalar(db, "PRAGMA user_version"));
        Assert.Equal("wal", Scalar(db, "PRAGMA journal_mode"));

        var tables = new List<string>();
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                tables.Add(r.GetString(0));
            }
        }

        Assert.Equal(new[] { "drive_map", "folder_view_memory", "snapshots", "tab_listing_cache", "workspace" }, tables);
    }

    [Fact]
    public void Open_Existing_KeepsData_NoRecovery()
    {
        var path = Path.Combine(Root, "workspace.db");
        using (var first = WorkspaceDb.Open(path, Clock))
        {
            new WorkspaceRepository(first, Clock).Save(SampleWorkspace());
        }

        var db = OpenDb();

        Assert.False(db.WasRecovered);
        Assert.NotNull(new WorkspaceRepository(db, Clock).Load());
    }

    [Fact]
    public void SaveLoad_RoundTrip()
    {
        var db = OpenDb();
        var repo = new WorkspaceRepository(db, Clock);
        var w = SampleWorkspace();

        Assert.Null(repo.Load());
        repo.Save(w);
        repo.Save(w); // 2 回目も 1 行の置き換え

        var loaded = repo.Load();

        Assert.NotNull(loaded);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(loaded));
        Assert.Equal(1L, Scalar(db, "SELECT COUNT(*) FROM workspace"));
        Assert.Equal(Clock.UtcNow.ToString("o"), Scalar(db, "SELECT saved_at FROM workspace"));
    }

    [Fact]
    public void Open_CorruptDb_RestoresLatestSnapshot()
    {
        var wsPath = Path.Combine(Root, "workspace.db");
        var snapPath = Path.Combine(Root, "snapshots.db");
        var w = SampleWorkspace();
        using (var ws = WorkspaceDb.Open(wsPath, Clock))
        using (var snaps = WorkspaceDb.Open(snapPath, Clock))
        {
            new WorkspaceRepository(ws, Clock).Save(w);
            new SnapshotRepository(snaps, Clock).Take(w, "exit");
        }

        foreach (var sibling in new[] { wsPath + "-wal", wsPath + "-shm" })
        {
            if (File.Exists(sibling))
            {
                File.Delete(sibling);
            }
        }

        var garbage = new byte[512];
        new Random(42).NextBytes(garbage);
        using (var fs = new FileStream(wsPath, FileMode.Open, FileAccess.Write))
        {
            fs.Write(garbage, 0, garbage.Length);
        }

        var recovered = OpenDb("workspace.db");

        Assert.True(recovered.WasRecovered);
        Assert.Equal("前回のデータベースを開けなかったため、新しく作成しました。詳細はログを確認してください。", recovered.RecoveryMessage);
        Assert.Contains("SQLite Error 26", recovered.RecoveryReason);
        var stamp = Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        Assert.True(File.Exists(Path.Combine(Root, $"workspace.broken-{stamp}.db")));
        Assert.Null(new WorkspaceRepository(recovered, Clock).Load());
        Assert.Equal(1L, Scalar(recovered, "PRAGMA user_version"));

        var snapDb = OpenDb("snapshots.db");
        var snapRepo = new SnapshotRepository(snapDb, Clock);
        var list = snapRepo.List();

        Assert.False(snapDb.WasRecovered);
        Assert.Single(list);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(snapRepo.Load(list[^1].Id)));
    }

    [Fact]
    public void Open_NewerUserVersion_Throws_LeavesTheDatabaseUntouched()
    {
        // Task 6 A7: 新しい版の印 (user_version 2) の DB は、壊れた物と同じ扱いで退避・作り直しをしない
        var path = Path.Combine(Root, "workspace.db");
        using (var first = WorkspaceDb.Open(path, Clock))
        {
            new WorkspaceRepository(first, Clock).Save(SampleWorkspace());
            using var cmd = first.Connection.CreateCommand();
            cmd.CommandText = "PRAGMA user_version = 2";
            cmd.ExecuteNonQuery();
        }

        var e = Assert.Throws<NewerFormatException>(() => WorkspaceDb.Open(path, Clock));

        Assert.Equal(2, e.Found);
        Assert.Equal(1, e.Supported);
        Assert.Equal("workspace.db", e.What);
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
        using var raw = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        raw.Open();
        using (var cmd = raw.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version";
            Assert.Equal(2L, cmd.ExecuteScalar());
        }
        using (var cmd = raw.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM workspace";
            Assert.Equal(1L, cmd.ExecuteScalar());
        }
    }

    private string Stamp => Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");

    private static byte[] Garbage(int seed, int length)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public void Open_CorruptDb_TwiceInTheSameSecond_KeepsTheEarlierQuarantine()
    {
        // Task 6 A6: 退避の名前は秒まで。同じ秒の 2 回目の退避が、前の退避を上書きしない
        var path = Path.Combine(Root, "workspace.db");
        var earlier = Path.Combine(Root, $"workspace.broken-{Stamp}.db");
        var earlierBytes = Garbage(1, 4096);
        File.WriteAllBytes(earlier, earlierBytes);
        var laterBytes = Garbage(2, 4096);
        File.WriteAllBytes(path, laterBytes);

        var db = OpenDb();

        Assert.True(db.WasRecovered);
        Assert.Equal(earlierBytes, File.ReadAllBytes(earlier));
        Assert.Equal(laterBytes, File.ReadAllBytes(Path.Combine(Root, $"workspace.broken-{Stamp}-2.db")));
    }

    [Fact]
    public void Open_CorruptDb_SqliteRemovesItsOwnSideFiles_BeforeQuarantineRuns()
    {
        // Task 6 A6 の「-wal を移せないと消す」を再現しようとして分かったこと (再現できなかった理由を固定する):
        // 本体が DB でないとき、SQLite は失敗した接続を閉じる時点で -wal / -shm を自分で消す。退避の時点で残っている付属ファイルは、
        // ほかのプロセスが握っていて SQLite が消せなかったもので、その場合は移すことも消すこともできない (下の既存のテスト)
        var path = Path.Combine(Root, "workspace.db");
        File.WriteAllBytes(path, Garbage(5, 4096));
        File.WriteAllBytes(path + "-wal", Garbage(6, 1024));
        File.WriteAllBytes(path + "-shm", Garbage(7, 64));
        var seen = new List<string>();

        WorkspaceDb.Open(path, Clock, (from, to) =>
        {
            seen.Add($"{Path.GetFileName(from)}:{File.Exists(path + "-wal")}:{File.Exists(path + "-shm")}");
            File.Move(from, to, overwrite: false);
        }).Dispose();

        Assert.Equal(new[] { "workspace.db-wal:False:False", "workspace.db-shm:False:False", "workspace.db:False:False" }, seen);
    }

    [Fact]
    public void Open_CorruptDb_MainCannotBeMoved_Throws_MainUntouched()
    {
        var path = Path.Combine(Root, "workspace.db");
        var main = Garbage(5, 4096);
        File.WriteAllBytes(path, main);

        var e = Assert.Throws<IOException>(() => WorkspaceDb.Open(path, Clock, (from, to) =>
        {
            if (from == path)
            {
                throw new IOException("in use");
            }
            File.Move(from, to, overwrite: false);
        }));

        Assert.Contains("workspace.db", e.Message);
        Assert.Equal(main, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
    }

    [Theory]
    [InlineData("NULL")]
    [InlineData("42")]
    [InlineData("x'0102'")]
    public void Load_RowThatIsNotText_IsABrokenRow_NotAMissingOne(string value)
    {
        // Task 6 D1: 文字列でない値・SQL の NULL を「行が無い」と読むと、初めての起動として既定で上書きする
        var db = OpenDb();
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = $"INSERT INTO workspace(id, json, saved_at) VALUES (1, {value}, '2026-11-08T03:04:05.0000000+00:00')";
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<System.Text.Json.JsonException>(() => new WorkspaceRepository(db, Clock).Load());
    }

    [Fact]
    public void Load_NewerVersionWithAnUnknownEnumValue_IsNewer_NotBroken()
    {
        // Task 6 D4: 新しい版が知らない列挙の値を書いていると、版を見る前に読み込みが例外になり「壊れた行」として立て直しへ進んでいた
        var db = OpenDb();
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO workspace(id, json, saved_at) VALUES (1, $j, '2026-11-08T03:04:05.0000000+00:00')";
            cmd.Parameters.AddWithValue("$j", "{\"SchemaVersion\":" + (Workspace.CurrentSchemaVersion + 1) + ",\"Groups\":[{\"Name\":\"作業\",\"Layout\":{\"Kind\":\"Hexagon\",\"Ratios\":[]}}]}");
            cmd.ExecuteNonQuery();
        }

        var e = Assert.Throws<NewerFormatException>(() => new WorkspaceRepository(db, Clock).Load());

        Assert.Equal(Workspace.CurrentSchemaVersion + 1, e.Found);
    }

    /// <summary>作業場の行に JSON の文字列をそのまま入れる (Save は書く版を中身で決めるので、任意の版の行を作れない)。</summary>
    private static void InsertWorkspaceRow(WorkspaceDb db, string json)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO workspace(id, json, saved_at) VALUES (1, $j, '2026-11-08T03:04:05.0000000+00:00')";
        cmd.Parameters.AddWithValue("$j", json);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void Load_Version2_IsRead()
    {
        // 0.2.3 J08: 非表示のペインのある作業場は版 2 で書かれる。この版は読める
        var db = OpenDb();
        InsertWorkspaceRow(db, SmallWorkspaceJson(2));

        var w = new WorkspaceRepository(db, Clock).Load();

        Assert.Equal(2, w!.SchemaVersion);
        Assert.Equal(@"\\demo-sv\share", w.Groups[0].HiddenPanes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Save_WithHiddenPanes_WritesVersion2_WithoutThem_Version1()
    {
        var db = OpenDb();
        var repo = new WorkspaceRepository(db, Clock);
        var w = SampleWorkspace();
        w.Groups[0].HiddenPanes.Add(new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\Demo\見積", History = { @"C:\Demo\見積" } } } });

        repo.Save(w);
        var with = WorkspaceJson.PeekSchemaVersion((string)Scalar(db, "SELECT json FROM workspace")!);
        w.Groups[0].HiddenPanes.Clear();
        repo.Save(w);
        var without = WorkspaceJson.PeekSchemaVersion((string)Scalar(db, "SELECT json FROM workspace")!);

        Assert.Equal(2, with);
        Assert.Equal(1, without);
        Assert.Equal(1, repo.Load()!.SchemaVersion);
    }

    [Fact]
    public void Load_NoRow_IsNull()
    {
        Assert.Null(new WorkspaceRepository(OpenDb(), Clock).Load());
    }

    [Fact]
    public void PeekUserVersion_ReadsTheVersionWithoutChangingTheFile_NullWhenMissing()
    {
        // Task 6 N1 / M7: 新しい版の確かめを、退避より前に行うため
        var path = Path.Combine(Root, "snapshots.db");
        using (var first = WorkspaceDb.Open(path, Clock))
        using (var cmd = first.Connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version = 2";
            cmd.ExecuteNonQuery();
        }

        Assert.Equal(2L, WorkspaceDb.PeekUserVersion(path));
        Assert.Null(WorkspaceDb.PeekUserVersion(Path.Combine(Root, "none.db")));
        Assert.False(File.Exists(Path.Combine(Root, "none.db")));
    }

    [Fact]
    public void Open_Corrupt_WhenQuarantineIsRefused_ThrowsTheGivenError_AndLeavesTheFile()
    {
        // 立て直しに要る復元ポイントが新しい版なら、壊れた workspace.db を退避する前に止める (退避してから止まらない)
        var path = Path.Combine(Root, "workspace.db");
        var garbage = Garbage(9, 4096);
        File.WriteAllBytes(path, garbage);
        var refusal = new NewerFormatException("snapshots.db", 2, 1);

        var e = Assert.Throws<NewerFormatException>(() => WorkspaceDb.Open(path, Clock, refuseQuarantine: () => refusal));

        Assert.Same(refusal, e);
        Assert.Equal(garbage, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
    }

    [Fact]
    public void Load_WorkspaceJsonOfANewerVersion_Throws_RowKept()
    {
        // Task 6 A7: 作業場の JSON の SchemaVersion が今より新しい場合も、壊れた物として扱わない (復元ポイントへ落ちて上書きしない)
        // 0.2.3: Save は書く版を中身で決める (モデルの値を使わない) ので、新しい版の行は JSON の文字列を直接入れて作る
        var db = OpenDb();
        var repo = new WorkspaceRepository(db, Clock);
        var json = SmallWorkspaceJson(Workspace.CurrentSchemaVersion + 1);
        InsertWorkspaceRow(db, json);

        var e = Assert.Throws<NewerFormatException>(() => repo.Load());

        Assert.Equal(Workspace.CurrentSchemaVersion + 1, e.Found);
        Assert.Equal(json, (string)Scalar(db, "SELECT json FROM workspace")!);
    }

    [Fact]
    public void Open_HealthyDbLockedByOtherProcess_Throws_NoQuarantine()
    {
        var path = Path.Combine(Root, "workspace.db");
        using (var first = WorkspaceDb.Open(path, Clock))
        {
            new WorkspaceRepository(first, Clock).Save(SampleWorkspace());
        }

        // 別プロセスが排他で握っている状態 (壊れてはいない)
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var e = Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => WorkspaceDb.Open(path, Clock));
            Assert.NotEqual(26, e.SqliteErrorCode);
            Assert.NotEqual(11, e.SqliteErrorCode);
        }

        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
        var db = OpenDb();
        Assert.False(db.WasRecovered);
        Assert.NotNull(new WorkspaceRepository(db, Clock).Load());
    }

    [Fact]
    public void Open_CorruptDb_SiblingCannotBeMovedOrDeleted_Throws_MainUntouched()
    {
        var path = Path.Combine(Root, "workspace.db");
        var garbage = new byte[4096];
        new Random(7).NextBytes(garbage);
        File.WriteAllBytes(path, garbage);
        // -shm を使う。本体の見出しがゴミなので SQLite は -shm を開く前に NOTADB を返し、退避の経路に入る
        // (-wal を握ると SQLite 自身が CANTOPEN で失敗し、退避まで届かない)。
        File.WriteAllBytes(path + "-shm", new byte[64]);

        using (new FileStream(path + "-shm", FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var e = Assert.Throws<IOException>(() => WorkspaceDb.Open(path, Clock));
            Assert.Contains("-shm", e.Message);
        }

        Assert.Equal(garbage, File.ReadAllBytes(path));
        Assert.True(File.Exists(path + "-shm"));
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
    }

    [Fact]
    public void SaveJson_WritesSameRowAsSave()
    {
        var w = SampleWorkspace();
        var viaModel = OpenDb("a.db");
        var viaJson = OpenDb("b.db");

        new WorkspaceRepository(viaModel, Clock).Save(w);
        new WorkspaceRepository(viaJson, Clock).SaveJson(WorkspaceJson.Serialize(w));

        const string row = "SELECT id || '|' || json || '|' || saved_at FROM workspace";
        Assert.Equal(1L, Scalar(viaJson, "SELECT COUNT(*) FROM workspace"));
        Assert.Equal(Scalar(viaModel, row), Scalar(viaJson, row));
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(new WorkspaceRepository(viaJson, Clock).Load()!));
    }

    [Fact]
    public void SaveJson_Empty_Throws_NoRow()
    {
        var db = OpenDb();
        var repo = new WorkspaceRepository(db, Clock);

        Assert.Throws<ArgumentException>(() => repo.SaveJson(""));
        Assert.Equal(0L, Scalar(db, "SELECT COUNT(*) FROM workspace"));
    }

    // ---- Task 6 N2: 使っている最中の接続を閉じない ----

    /// <summary>ほかのスレッドが <see cref="WorkspaceDb.SyncRoot"/> を握ったままにする (一覧のキャッシュの Put の最中の代わり)。</summary>
    private static (Thread Thread, ManualResetEventSlim Release) HoldSyncRoot(WorkspaceDb db)
    {
        var held = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var t = new Thread(() =>
        {
            lock (db.SyncRoot)
            {
                held.Set();
                release.Wait();
            }
        }) { IsBackground = true };
        t.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));
        return (t, release);
    }

    [Fact]
    public void TryDispose_WhileAnotherThreadUsesTheConnection_DoesNotClose()
    {
        var db = OpenDb();
        var (t, release) = HoldSyncRoot(db);

        var closed = db.TryDispose(TimeSpan.FromMilliseconds(100));

        var state = db.Connection.State;
        release.Set();
        t.Join();
        Assert.False(closed);
        Assert.Equal(System.Data.ConnectionState.Open, state);
    }

    [Fact]
    public void TryDispose_WhenFree_Closes()
    {
        var db = OpenDb();

        Assert.True(db.TryDispose(TimeSpan.FromMilliseconds(100)));
        Assert.Equal(System.Data.ConnectionState.Closed, db.Connection.State);
    }

    [Fact]
    public void Dispose_WaitsForTheConnectionLock()
    {
        var db = OpenDb();
        var (t, release) = HoldSyncRoot(db);

        var disposing = new Thread(db.Dispose) { IsBackground = true };
        disposing.Start();
        var finishedWhileHeld = disposing.Join(TimeSpan.FromMilliseconds(200));
        var stateWhileHeld = db.Connection.State;
        release.Set();
        t.Join();
        Assert.True(disposing.Join(TimeSpan.FromSeconds(5)));
        Assert.False(finishedWhileHeld);
        Assert.Equal(System.Data.ConnectionState.Open, stateWhileHeld);
    }

    // ---- Task 6 N5: チェックポイントが終わりきったかを返す ----

    [Fact]
    public void CheckpointFull_WithAReaderOnAnOlderSnapshot_SaysNotComplete()
    {
        var path = Path.Combine(Root, "workspace.db");
        var db = OpenDb();
        var repo = new WorkspaceRepository(db, Clock);
        repo.Save(SampleWorkspace());
        using var reader = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
        }.ToString());
        reader.Open();
        using var tx = reader.BeginTransaction(deferred: true); // 読むだけ (書き込みの鍵を取らない)
        using (var read = reader.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT COUNT(*) FROM workspace";
            read.ExecuteScalar(); // ここで読み取りの時点が決まる
        }
        repo.Save(SampleWorkspace()); // 読み手の時点より新しい書き込み (-wal に残る)

        var whileReading = db.CheckpointFull();
        tx.Commit();
        var afterReader = db.CheckpointFull();

        Assert.False(whileReading);
        Assert.True(afterReader);
    }

    // ---- Task 6 Q3: 中身が壊れていても、版が読めて新しければ退避しない ----

    /// <summary>
    /// 版の印 <paramref name="userVersion"/> の DB を作り (ふつうのジャーナル: 版の印は本体の頭にある)、1 ページ目 (頭) を残して
    /// 途中のページを壊す。整合性の確認は通らないが、頭の版は読める。
    /// </summary>
    private string MakeDamagedDb(string name, int userVersion)
    {
        var path = Path.Combine(Root, name);
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "CREATE TABLE workspace(id INTEGER PRIMARY KEY CHECK(id=1), json TEXT, saved_at TEXT);" +
                "CREATE TABLE filler(x TEXT); CREATE INDEX filler_x ON filler(x);" +
                "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 2000) INSERT INTO filler SELECT printf('%0100d', i) FROM n;" +
                $"PRAGMA user_version = {userVersion};";
            cmd.ExecuteNonQuery();
        }
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 4096 * 10);
        for (var i = 4096 * 3; i < 4096 * 8; i++)
        {
            bytes[i] = 0xFF;
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Open_NewerVersionWithDamagedContent_IsRefused_FileUntouched_NoQuarantine()
    {
        var path = MakeDamagedDb("snapshots.db", 2);
        var before = File.ReadAllBytes(path);

        var ex = Assert.Throws<NewerFormatException>(() => WorkspaceDb.Open(path, Clock));

        Assert.Equal(2L, ex.Found);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Root, "*.broken-*"));
    }

    [Fact]
    public void Open_SupportedVersionWithDamagedContent_IsQuarantinedAsBefore()
    {
        var path = MakeDamagedDb("snapshots.db", 1);

        using var db = WorkspaceDb.Open(path, Clock);

        Assert.True(db.WasRecovered);
        Assert.NotEmpty(Directory.GetFiles(Root, "snapshots.broken-*"));
    }

    [Fact]
    public void Open_UnreadableHeader_IsQuarantinedAsBefore()
    {
        // 頭も読めない (SQLite のファイルではない): 版は「分からない」。今までどおり壊れた物として退避する
        var path = Path.Combine(Root, "snapshots.db");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0x5A, 8192).ToArray());

        using var db = WorkspaceDb.Open(path, Clock);

        Assert.True(db.WasRecovered);
        Assert.NotEmpty(Directory.GetFiles(Root, "snapshots.broken-*"));
    }

    [Fact]
    public void PeekUserVersion_NewerVersionWithDamagedContent_StillReadsTheVersion()
    {
        var path = MakeDamagedDb("snapshots.db", 2);

        Assert.Equal(2L, WorkspaceDb.PeekUserVersion(path));
    }

    // ---- Task 6 Q7: 頭が「新しい版」と言うなら、SQLite で開かずに答える ----

    /// <summary>WAL の DB (版 <paramref name="userVersion"/>) を作って閉じる (閉じると -wal / -shm は消える)。</summary>
    private string MakeWalDb(string name, int userVersion)
    {
        var path = Path.Combine(Root, name);
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA journal_mode=WAL; CREATE TABLE t(x); INSERT INTO t VALUES (1); PRAGMA user_version = {userVersion};";
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(new[] { name }, Directory.GetFiles(Root).Select(Path.GetFileName));
        return path;
    }

    [Fact]
    public void PeekUserVersion_NewerHeader_AnswersWithoutCreatingFilesBesideTheDatabase()
    {
        var path = MakeWalDb("snapshots.db", 2);
        var before = File.ReadAllBytes(path);

        var version = WorkspaceDb.PeekUserVersion(path);

        Assert.Equal(2L, version);
        Assert.Equal(new[] { "snapshots.db" }, Directory.GetFiles(Root).Select(Path.GetFileName));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void PeekUserVersion_CurrentVersion_IsUnchanged()
    {
        var path = MakeWalDb("snapshots.db", 1);

        Assert.Equal(1L, WorkspaceDb.PeekUserVersion(path));
    }

    [Fact]
    public void PeekUserVersion_UnreadableHeader_IsUnknown()
    {
        var path = Path.Combine(Root, "snapshots.db");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0x5A, 8192).ToArray());

        Assert.Null(WorkspaceDb.PeekUserVersion(path));
    }

    internal static object? Scalar(WorkspaceDb db, string sql)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }
}
