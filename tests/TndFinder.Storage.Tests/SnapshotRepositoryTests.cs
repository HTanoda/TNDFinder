using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

public sealed class SnapshotRepositoryTests : DbTestBase
{
    [Fact]
    public void Snapshot_TakeListLoad_RoundTrip()
    {
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var w = SampleWorkspace();
        var t0 = Clock.UtcNow;

        var id1 = repo.Take(w, "exit");
        Clock.UtcNow = t0.AddMinutes(5);
        var id2 = repo.Take(new Workspace(), "manual");

        var list = repo.List();

        Assert.Equal(2, list.Count);
        Assert.Equal((id1, t0, "exit"), list[0]);
        Assert.Equal((id2, t0.AddMinutes(5), "manual"), list[1]);
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(repo.Load(id1)));
    }

    [Fact]
    public void Snapshot_TakeJson_SameRowAsTake()
    {
        var a = OpenDb("a.db");
        var b = OpenDb("b.db");
        var w = SampleWorkspace();

        var idA = new SnapshotRepository(a, Clock).Take(w, "periodic");
        var idB = new SnapshotRepository(b, Clock).TakeJson(WorkspaceJson.Serialize(w), "periodic");

        const string row = "SELECT id || '|' || taken_at || '|' || reason || '|' || json FROM snapshots";
        Assert.Equal(idA, idB);
        Assert.Equal(WorkspaceDbTests.Scalar(a, row), WorkspaceDbTests.Scalar(b, row));
        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(new SnapshotRepository(b, Clock).Load(idB)));
        Assert.Throws<ArgumentException>(() => new SnapshotRepository(b, Clock).TakeJson("", "periodic"));
        Assert.Equal(1L, WorkspaceDbTests.Scalar(b, "SELECT COUNT(*) FROM snapshots"));
    }

    [Fact]
    public void Snapshot_Prune_KeepsNewestEvenIfOld()
    {
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var now = Clock.UtcNow;
        Clock.UtcNow = now.AddDays(-31);
        var id = repo.Take(SampleWorkspace(), "exit");
        Clock.UtcNow = now;

        var deleted = repo.Prune();

        Assert.Equal(0, deleted);
        Assert.Equal(id, Assert.Single(repo.List()).Id);
    }

    [Fact]
    public void Snapshot_Prune_DeletesOlderThanMaxAge_ExceptTheNewestTenByCreationOrder()
    {
        // Task 6 B1: 期限での削除は日時で決めるが、作った順で新しい 10 個は消さない
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var now = Clock.UtcNow;
        for (var i = 0; i < 12; i++)
        {
            Clock.UtcNow = now.AddDays(-40 + i * 0.1);
            repo.Take(SampleWorkspace(), $"old{i}");
        }
        Clock.UtcNow = now.AddDays(-1);
        repo.Take(SampleWorkspace(), "recent");
        Clock.UtcNow = now;

        var deleted = repo.Prune();

        // 13 個のうち、作った順で新しい 10 個 (old3〜old11 と recent) が残り、古い 3 個 (old0〜old2) が期限で消える
        Assert.Equal(3, deleted);
        Assert.Equal(new[] { "old3", "old4", "old5", "old6", "old7", "old8", "old9", "old10", "old11", "recent" }, repo.List().Select(x => x.Reason));
    }

    private static void InsertWithRawTakenAt(WorkspaceDb db, string takenAt, string json)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO snapshots(taken_at, reason, json) VALUES ($t, 'periodic', $j)";
        cmd.Parameters.AddWithValue("$t", takenAt);
        cmd.Parameters.AddWithValue("$j", json);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void List_SkipsARowWithABrokenDate_AndCountsIt()
    {
        // Task 6 D10: taken_at が 1 つ壊れていると、一覧の全部が読めなかった
        var db = OpenDb("snapshots.db");
        var repo = new SnapshotRepository(db, Clock);
        var good = repo.Take(SampleWorkspace(), "exit");
        InsertWithRawTakenAt(db, "not a date", WorkspaceJson.Serialize(SampleWorkspace()));

        var rows = repo.List(out var skipped);

        Assert.Equal(good, Assert.Single(rows).Id);
        Assert.Equal(1, skipped);
        Assert.Single(repo.List());
    }

    [Fact]
    public void RowCount_CountsRowsWithABrokenDateToo()
    {
        // Task 6 N1: 「空か」は物理的な行の数で決める (日時の壊れた行だけでも、空ではない)
        var db = OpenDb("snapshots.db");
        InsertWithRawTakenAt(db, "not a date", WorkspaceJson.Serialize(SampleWorkspace()));

        Assert.Equal(1, new SnapshotRepository(db, Clock).RowCount());
    }

    [Fact]
    public void RecoveryCandidates_IncludeRowsWithABrokenDate_ByCreationOrder_WithAnUnknownDate()
    {
        var db = OpenDb("snapshots.db");
        var repo = new SnapshotRepository(db, Clock);
        var good = repo.Take(SampleWorkspace(), "exit");
        InsertWithRawTakenAt(db, "not a date", WorkspaceJson.Serialize(SampleWorkspace()));

        var c = repo.RecoveryCandidates();

        Assert.Equal(2, c.Count);
        Assert.Null(c[0].TakenAt); // 作った順で新しい方 (日時の壊れた行) が先
        Assert.Equal(good, c[1].Id);
        Assert.NotNull(c[1].TakenAt);
        Assert.Equal(WorkspaceJson.Serialize(SampleWorkspace()), WorkspaceJson.Serialize(repo.Load(c[0].Id)));
    }

    [Fact]
    public void NewestFirstByCreation_IsByRowId_EvenAfterTheClockWasCorrected()
    {
        // 立て直しが試す順は作った順 (行の ID の新しい順)。復元ポイントの画面の並び (List、日時の順) は変えない
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var now = Clock.UtcNow;
        Clock.UtcNow = now.AddDays(365);
        var aheadOfTime = repo.Take(SampleWorkspace(), "periodic");
        Clock.UtcNow = now;
        var latest = repo.Take(SampleWorkspace(), "exit");

        var order = repo.NewestFirstByCreation(out var skipped).Select(r => r.Id).ToArray();

        Assert.Equal(new[] { latest, aheadOfTime }, order);
        Assert.Equal(0, skipped);
        Assert.Equal(new[] { latest, aheadOfTime }, repo.List().Select(r => r.Id)); // 画面の並びは日時の順のまま
    }

    [Fact]
    public void Snapshot_Prune_AfterTheClockWasAheadAndCorrected_KeepsTheNewlyMadeOnes()
    {
        // Task 6 B1: 時計が 1 年先だった間に 100 個作り、直したあとに 2 個 (取り込みの前・復元の前) を作る。
        // 日時の新しさで決めると、作った直後の 2 個が個数の削除で消える
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var now = Clock.UtcNow;
        for (var i = 0; i < 100; i++)
        {
            Clock.UtcNow = now.AddDays(365).AddMinutes(i);
            repo.Take(SampleWorkspace(), "periodic");
        }
        Clock.UtcNow = now;
        var a = repo.Take(SampleWorkspace(), "before-import");
        var b = repo.Take(SampleWorkspace(), "before-restore");

        repo.Prune();

        var ids = repo.List().Select(x => x.Id).ToList();
        Assert.Contains(a, ids);
        Assert.Contains(b, ids);
        Assert.Equal(100, ids.Count);
    }

    [Fact]
    public void Snapshot_Prune_MaxCount100()
    {
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var start = Clock.UtcNow;
        var ids = new List<long>();
        for (var i = 0; i < 105; i++)
        {
            Clock.UtcNow = start.AddMinutes(i);
            ids.Add(repo.Take(SampleWorkspace(), $"r{i}"));
        }

        var deleted = repo.Prune();

        var list = repo.List();
        Assert.Equal(5, deleted);
        Assert.Equal(100, list.Count);
        Assert.Equal(ids.Skip(5), list.Select(x => x.Id));
    }

    [Fact]
    public void Load_ANewerWorkspaceInside_IsNewerFormat_NotBroken()
    {
        // Task 6 N6: DB の版は同じで、中の作業場の版だけ新しい復元ポイント。壊れた物とは見分ける (立て直しは飛ばすが、消さない)
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var json = WorkspaceJson.Serialize(SampleWorkspace()).Replace("\"SchemaVersion\":1", "\"SchemaVersion\":7", StringComparison.Ordinal);
        Assert.Contains("\"SchemaVersion\":7", json);
        var id = repo.TakeJson(json, "periodic");

        var ex = Assert.Throws<NewerFormatException>(() => repo.Load(id));

        Assert.Equal(7L, ex.Found);
    }

    [Fact]
    public void Load_Version2_IsRead()
    {
        // 0.2.3 J08: 非表示のペインのある作業場は版 2 で書かれる。この版の復元ポイントとして読める
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var id = repo.TakeJson(SmallWorkspaceJson(2), "periodic");

        var w = repo.Load(id);

        Assert.Equal(2, w.SchemaVersion);
        Assert.Equal(@"\\demo-sv\share", w.Groups[0].HiddenPanes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Load_TheNextVersion_IsNewerFormat()
    {
        var repo = new SnapshotRepository(OpenDb("snapshots.db"), Clock);
        var id = repo.TakeJson(SmallWorkspaceJson(Workspace.CurrentSchemaVersion + 1), "periodic");

        var ex = Assert.Throws<NewerFormatException>(() => repo.Load(id));

        Assert.Equal(Workspace.CurrentSchemaVersion + 1, ex.Found);
    }
}
