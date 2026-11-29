using System.Text.Json;
using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>Task 6 A3・A4: 起動のときの作業場の立て直しの判定。値は架空のもの。</summary>
public class StartupRecoveryTests
{
    private static Workspace Good(string name) => new()
    {
        Groups =
        {
            new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = name,
                Panes = { new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = @"C:\データ\02_文書", History = { @"C:\データ\02_文書" } } } } },
            },
        },
    };

    // ---- A4: どこから読むか ----

    // D11: 起動の表 (作業場の行 × 復元ポイントの置き場所)。期待は Codex の表 (D1 で「読めない」の列を直したもの)
    [Theory]
    // 行が良い: どの列でもそのまま読む
    [InlineData(WorkspaceRowState.Usable, RestorePointStore.Missing, StartupLoadKind.Saved)]
    [InlineData(WorkspaceRowState.Usable, RestorePointStore.Empty, StartupLoadKind.Saved)]
    [InlineData(WorkspaceRowState.Usable, RestorePointStore.HasPoints, StartupLoadKind.Saved)]
    [InlineData(WorkspaceRowState.Usable, RestorePointStore.Unreadable, StartupLoadKind.Saved)]
    // 行が無い: 無い・空なら初めての起動、ある・読めないなら立て直す (読めないのは守る側。D1)
    [InlineData(WorkspaceRowState.Absent, RestorePointStore.Missing, StartupLoadKind.FirstRun)]
    [InlineData(WorkspaceRowState.Absent, RestorePointStore.Empty, StartupLoadKind.FirstRun)]
    [InlineData(WorkspaceRowState.Absent, RestorePointStore.HasPoints, StartupLoadKind.Recover)]
    [InlineData(WorkspaceRowState.Absent, RestorePointStore.Unreadable, StartupLoadKind.Recover)]
    // 行が壊れている (JSON・形・文字列でない): どの列でも立て直す
    [InlineData(WorkspaceRowState.Broken, RestorePointStore.Missing, StartupLoadKind.Recover)]
    [InlineData(WorkspaceRowState.Broken, RestorePointStore.Empty, StartupLoadKind.Recover)]
    [InlineData(WorkspaceRowState.Broken, RestorePointStore.HasPoints, StartupLoadKind.Recover)]
    [InlineData(WorkspaceRowState.Broken, RestorePointStore.Unreadable, StartupLoadKind.Recover)]
    public void StartupTable_RowByStore(WorkspaceRowState row, RestorePointStore store, StartupLoadKind expected)
    {
        Assert.Equal(expected, StartupRecovery.Plan(false, row, store, hasQuarantinedDb: false));
    }

    // D5: 新しい版の snapshots.db。立て直しが要るときは起動をやめる。作業場が正常に読めれば続ける (復元ポイントは使わない)
    [Theory]
    [InlineData(false, WorkspaceRowState.Usable, StartupLoadKind.Saved)]
    [InlineData(false, WorkspaceRowState.Absent, StartupLoadKind.RefuseNewer)]
    [InlineData(false, WorkspaceRowState.Broken, StartupLoadKind.RefuseNewer)]
    [InlineData(true, WorkspaceRowState.Absent, StartupLoadKind.RefuseNewer)]
    public void NewerRestorePointStore_StopsOnlyWhenRecoveryIsNeeded(bool recreated, WorkspaceRowState row, StartupLoadKind expected)
    {
        Assert.Equal(expected, StartupRecovery.Plan(recreated, row, RestorePointStore.Newer, hasQuarantinedDb: false));
    }

    [Fact]
    public void StoreOf_RecreatedSnapshotsDb_IsUnreadable_SoANoRowStartIsNotAFirstRun()
    {
        // Task 6 N1 / M7: 壊れた snapshots.db を開くときに退避して空の DB を作り直した。0 件でも、退避した中身があるので初回起動にしない
        var store = StartupRecovery.StoreOf(true, true, 0, recreated: true);

        Assert.Equal(RestorePointStore.Unreadable, store);
        Assert.Equal(StartupLoadKind.Recover, StartupRecovery.Plan(false, WorkspaceRowState.Absent, store, false));
    }

    [Fact]
    public void StoreOf_OneRowWithABrokenDate_IsNotEmpty()
    {
        // N1: 物理的な行の数で決める
        Assert.Equal(RestorePointStore.HasPoints, StartupRecovery.StoreOf(true, true, 1));
    }

    [Fact]
    public void StoreOf_NewerWins()
    {
        Assert.Equal(RestorePointStore.Newer, StartupRecovery.StoreOf(true, false, null, newer: true));
    }

    [Theory]
    [InlineData(RestorePointStore.Missing)]
    [InlineData(RestorePointStore.Empty)]
    [InlineData(RestorePointStore.Unreadable)]
    public void NoRow_ButAQuarantinedDb_IsNotAFirstRun_ItRecovers(RestorePointStore store)
    {
        // 立て直しの途中 (新しい DB を作ったあと、戻した作業場を書く前) に落ちた次の起動
        Assert.Equal(StartupLoadKind.Recover, StartupRecovery.Plan(false, WorkspaceRowState.Absent, store, hasQuarantinedDb: true));
    }

    [Fact]
    public void RecreatedDb_AlwaysRecovers()
    {
        Assert.Equal(StartupLoadKind.Recover, StartupRecovery.Plan(true, WorkspaceRowState.Absent, RestorePointStore.Missing, false));
    }

    [Fact]
    public void UnreadableStore_AndNoUsablePoint_EndsInTheDefaultWithTheHoldOn()
    {
        // D1: 読めなかった置き場所 → 立て直す → 戻せない → 既定 + 削除の止め (初めての起動にしない)
        var plan = StartupRecovery.Plan(false, WorkspaceRowState.Absent, RestorePointStore.Unreadable, false);

        Assert.Equal(StartupLoadKind.Recover, plan);
        Assert.Equal(PruneHoldChange.TurnOn, StartupRecovery.HoldAfter(plan, restoredFromPoint: false));
    }

    [Theory]
    [InlineData(false, WorkspaceRowState.Broken, true)]
    [InlineData(false, WorkspaceRowState.Usable, false)]
    [InlineData(false, WorkspaceRowState.Absent, false)]
    [InlineData(true, WorkspaceRowState.Absent, false)] // 作り直した DB は退避済み
    public void BackupCopy_OnlyForABrokenRow(bool recreated, WorkspaceRowState row, bool expected)
    {
        Assert.Equal(expected, StartupRecovery.NeedsBackupCopy(recreated, row));
    }

    // N7: 直して読んだ行も、最初の保存で上書きする前に写しを残す (直した数が 0 なら何もしない)
    [Theory]
    [InlineData(false, WorkspaceRowState.Usable, 1, true)]
    [InlineData(false, WorkspaceRowState.Usable, 0, false)]
    [InlineData(false, WorkspaceRowState.Broken, 0, true)]
    [InlineData(true, WorkspaceRowState.Absent, 3, false)] // 作り直した DB は退避済み
    [InlineData(false, WorkspaceRowState.Absent, 0, false)]
    public void BackupCopy_AlsoForARepairedRow(bool recreated, WorkspaceRowState row, int repairs, bool expected)
    {
        Assert.Equal(expected, StartupRecovery.NeedsBackupCopy(recreated, row, repairs));
    }

    // Q2: 写せなかったとき。壊れた行はやめる (何も書かない)。読めた行 (直した) は続けて、その起動で 1 回知らせる
    [Theory]
    [InlineData(WorkspaceRowState.Broken, 0, true, BackupCopyOutcome.Continue)]
    [InlineData(WorkspaceRowState.Broken, 0, false, BackupCopyOutcome.Stop)]
    [InlineData(WorkspaceRowState.Usable, 1, true, BackupCopyOutcome.Continue)]
    [InlineData(WorkspaceRowState.Usable, 1, false, BackupCopyOutcome.ContinueWithNotice)]
    [InlineData(WorkspaceRowState.Usable, 5, false, BackupCopyOutcome.ContinueWithNotice)]
    public void AfterBackupCopy_StopsOnlyForABrokenRow(WorkspaceRowState row, int repairs, bool copied, BackupCopyOutcome expected)
    {
        Assert.Equal(expected, StartupRecovery.AfterBackupCopy(row, repairs, copied));
    }

    [Fact]
    public void RepairedButNotCopied_Notice_SaysWhatHappenedAndPointsToTheLog()
    {
        var text = StartupRecovery.RepairedNotCopiedNotice;

        Assert.Contains("直して読み込みました", text);
        Assert.Contains("写しを残せませんでした", text);
        Assert.Contains("ログ", text);
    }

    [Theory]
    [InlineData(false, false, null, RestorePointStore.Missing)]
    [InlineData(null, false, null, RestorePointStore.Unreadable)] // 在るかを確かめられない
    [InlineData(true, false, null, RestorePointStore.Unreadable)] // 在るのに開けない
    [InlineData(true, true, null, RestorePointStore.Unreadable)] // 開けたが一覧が失敗
    [InlineData(true, true, 0, RestorePointStore.Empty)]
    [InlineData(true, true, 3, RestorePointStore.HasPoints)]
    public void StoreOf_SeparatesMissingEmptyAndUnreadable(bool? exists, bool opened, int? count, RestorePointStore expected)
    {
        Assert.Equal(expected, StartupRecovery.StoreOf(exists, opened, count));
    }

    // ---- A3: 復元ポイントを新しい順に試す ----

    [Fact]
    public void NewestUnreadable_FallsBackToTheNextGoodOne()
    {
        var points = new[] { 30L, 20L, 10L }; // 新しい順
        var loaded = new List<long>();

        var (ws, chosen, tried, _) = StartupRecovery.FirstUsable(points, id =>
        {
            loaded.Add(id);
            return id == 30 ? throw new JsonException("broken") : Good($"g{id}");
        });

        Assert.Equal(20L, chosen);
        Assert.Equal(2, tried);
        Assert.Equal("g20", ws!.Groups[0].Name);
        Assert.Equal(new[] { 30L, 20L }, loaded);
    }

    [Fact]
    public void NewestReadableButRejectedByTheCheck_IsSkipped()
    {
        // 検査で拒まれる物 (新しい版)。グループ 0 個は D6 から拒まない (前の読み込みと同じく既定のグループで通す)
        var points = new[] { 2L, 1L };

        var (ws, chosen, tried, newer) = StartupRecovery.FirstUsable(points, id =>
            id == 2 ? WorkspaceJson.Deserialize("{\"SchemaVersion\":" + (Workspace.CurrentSchemaVersion + 1) + ",\"Groups\":[]}") : Good("old"));

        Assert.Equal(1L, chosen);
        Assert.Equal(2, tried);
        Assert.Equal("old", ws!.Groups[0].Name);
        Assert.Equal(1, newer); // N6: 新しい版の物は、壊れた物と分けて数える
    }

    [Fact]
    public void Version2_IsUsable_NotNewer()
    {
        // 0.2.3 J08: 非表示のペインのある作業場 (版 2) は、この版で読める
        var points = new[] { 2L, 1L };

        var (ws, chosen, _, newer) = StartupRecovery.FirstUsable(points, id =>
            id == 2 ? WorkspaceJson.Deserialize("{\"SchemaVersion\":2,\"Groups\":[{\"Name\":\"新\"}]}") : Good("old"));

        Assert.Equal(2L, chosen);
        Assert.Equal("新", ws!.Groups[0].Name);
        Assert.Equal(0, newer);
    }

    [Fact]
    public void ChosenWorkspace_IsTheRepairedCopy()
    {
        var broken = WorkspaceJson.Deserialize("{\"Groups\":[{\"Id\":\"bbbbbbbb-0000-0000-0000-000000000001\",\"Name\":\"作業\",\"Panes\":null}]}");

        var (ws, _, _, _) = StartupRecovery.FirstUsable(new[] { 1L }, _ => broken);

        Assert.NotNull(ws);
        Assert.NotNull(ws!.Groups[0].Panes);
    }

    [Fact]
    public void NoneUsable_ReturnsNull_AndTheCountTried()
    {
        var (ws, _, tried, newer) = StartupRecovery.FirstUsable(new[] { 3L, 2L, 1L }, _ => throw new KeyNotFoundException());

        Assert.Null(ws);
        Assert.Equal(3, tried);
        Assert.Equal(0, newer);
    }

    // ---- N6: 中身が新しい版の復元ポイント ----

    [Fact]
    public void NewerPoint_IsSkipped_ButCountedApartFromBrokenOnes()
    {
        // 読み込みが「新しい版」と言った物 (Storage の SnapshotRepository.Load) は飛ばすが、壊れた物とは別に数える
        var points = new[] { 4L, 3L, 2L };

        var (ws, chosen, tried, newer) = StartupRecovery.FirstUsable(points, id => id switch
        {
            4 => throw new NewerFormatException("復元ポイント 4", 2, 1),
            3 => throw new JsonException("broken"),
            _ => Good("old"),
        });

        Assert.Equal(2L, chosen);
        Assert.Equal(3, tried);
        Assert.Equal(1, newer);
        Assert.Equal("old", ws!.Groups[0].Name);
    }

    [Fact]
    public void NewerPointsSeen_TurnTheHoldOn_EvenWhenAnOlderPointWasUsed()
    {
        // 古い物から戻せても、新しい版の物を消さない (削除を止める)
        Assert.Equal(PruneHoldChange.TurnOn, StartupRecovery.HoldAfter(StartupLoadKind.Recover, restoredFromPoint: true, newerPoints: 1));
        Assert.Equal(PruneHoldChange.TurnOn, StartupRecovery.HoldAfter(StartupLoadKind.Recover, restoredFromPoint: false, newerPoints: 2));
        Assert.Equal(PruneHoldChange.Keep, StartupRecovery.HoldAfter(StartupLoadKind.Recover, restoredFromPoint: true, newerPoints: 0));
    }

    [Fact]
    public void NewerPointsNotice_SaysHowManyAndThatTheyAreKept()
    {
        var text = StartupRecovery.NewerPointsNotice(2);

        Assert.Contains("より新しい版で作られた復元ポイントが 2 個あります", text);
        Assert.Contains("消さずに残します", text);
        Assert.Null(StartupRecovery.NewerPointsNotice(0));
    }

    // ---- A3: 復元ポイントの削除を止める ----

    [Fact]
    public void FellToTheDefault_TurnsTheHoldOn()
    {
        Assert.Equal(PruneHoldChange.TurnOn, StartupRecovery.HoldAfter(StartupLoadKind.Recover, restoredFromPoint: false));
    }

    [Fact]
    public void NormalLoad_KeepsTheHold()
    {
        // 既定の作業場に落ちた起動の次の起動は、その既定の作業場を「正常に」読む。それで外すと実質 1 起動分しか守らない (裁定で強めた)
        Assert.Equal(PruneHoldChange.Keep, StartupRecovery.HoldAfter(StartupLoadKind.Saved, restoredFromPoint: false));
    }

    [Fact]
    public void RestoredFromAPoint_OrFirstRun_KeepsTheHoldAsItIs()
    {
        Assert.Equal(PruneHoldChange.Keep, StartupRecovery.HoldAfter(StartupLoadKind.Recover, restoredFromPoint: true));
        Assert.Equal(PruneHoldChange.Keep, StartupRecovery.HoldAfter(StartupLoadKind.FirstRun, restoredFromPoint: false));
    }

    // ---- 印を外すのは (a) 利用者が復元ポイントから戻すのに成功したとき、(b) 印を立ててから 30 日たったとき、だけ ----

    private static readonly DateTimeOffset Since = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UserRestoredFromAPoint_ReleasesTheHold()
    {
        Assert.True(StartupRecovery.ShouldReleaseHold(Since, Since.AddMinutes(5), userRestored: true));
        Assert.True(StartupRecovery.ShouldReleaseHold(null, Since, userRestored: true));
    }

    [Fact]
    public void ThirtyDaysAfterTheHold_ReleasesIt_NotBefore()
    {
        Assert.False(StartupRecovery.ShouldReleaseHold(Since, Since + StartupRecovery.HoldLifetime - TimeSpan.FromSeconds(1), userRestored: false));
        Assert.True(StartupRecovery.ShouldReleaseHold(Since, Since + StartupRecovery.HoldLifetime, userRestored: false));
        Assert.Equal(TimeSpan.FromDays(30), StartupRecovery.HoldLifetime);
    }

    [Fact]
    public void UnknownStart_OrAClockBeforeTheStart_KeepsTheHold()
    {
        // 立てた日時を読めない・時計が戻っている: 消さない側
        Assert.False(StartupRecovery.ShouldReleaseHold(null, Since.AddDays(400), userRestored: false));
        Assert.False(StartupRecovery.ShouldReleaseHold(Since, Since.AddDays(-1), userRestored: false));
    }

    // ---- N3: 削除を止める印の知らせ ----

    private static readonly DateTimeOffset FailedAt = new(2026, 11, 1, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void FailureRun_CouldNotWriteTheMark_DoesNotPromiseTheNextStart()
    {
        // Task 6 E3: 印を書けなかったのに「止めています」と約束しない
        var text = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.HasPoints, PruneHoldState.OnThisRunOnly,
            FailedAt, canOpenRestorePoints: true, TimeZoneInfo.Utc);

        Assert.Contains("この起動の間", text);
        Assert.DoesNotContain("止めています", text);
        Assert.Contains("復元ポイントから戻す", text);
    }

    [Fact]
    public void FailureRun_SaysOnceThatItStartsFromTheDefault_AndDoesNotContradictItself()
    {
        // 1 回目: 「使える復元ポイントも無かった」のすぐ後に「復元ポイントから戻せます」と言わない
        var text = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.HasPoints, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: true, TimeZoneInfo.Utc);

        Assert.Equal(1, Count(text, "既定の状態"));
        Assert.Contains("使える物がありませんでした", text);
        Assert.DoesNotContain("以前の状態に戻せます", text);
        Assert.Contains("2026/12/01 まで", text);
    }

    [Fact]
    public void FailureRun_TellsUnreadableFromNoUsablePoint()
    {
        var unreadable = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.Unreadable, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: false, TimeZoneInfo.Utc);
        var none = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.Empty, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: true, TimeZoneInfo.Utc);
        var recreated = StartupRecovery.FallbackNotice(dbRecovered: true, RestorePointStore.Missing, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: false, TimeZoneInfo.Utc);

        Assert.Contains("復元ポイントの置き場所も読めませんでした", unreadable);
        Assert.Contains("復元ポイントもありませんでした", none);
        Assert.Contains("データベースを開けなかった", recreated);
        Assert.Contains("既定の状態で始めています", unreadable);
    }

    [Fact]
    public void FailureRun_OffersOnlyWhatThisRunHas()
    {
        // M5: 置き場所を読めなかった起動では、ツールバーに出ていない「復元ポイントから戻す…」を案内しない
        var unreadable = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.Unreadable, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: false, TimeZoneInfo.Utc);
        var openable = StartupRecovery.FallbackNotice(dbRecovered: false, RestorePointStore.HasPoints, PruneHoldState.On,
            FailedAt, canOpenRestorePoints: true, TimeZoneInfo.Utc);

        Assert.DoesNotContain("復元ポイントから戻す", unreadable);
        Assert.Contains("復元ポイントから戻す", openable);
    }

    [Fact]
    public void LaterRuns_Reminder_SaysOnlyWhatIsHeldAndUntilWhen()
    {
        // 2 回目以降の起動は作業場を正常に読んでいる: 今の作業場については何も言わない
        var text = StartupRecovery.HoldReminder(FailedAt, TimeZoneInfo.Utc);

        Assert.DoesNotContain("既定の状態", text);
        Assert.DoesNotContain("起動しています", text);
        Assert.Contains("2026/11/01 に作業場を読み込めなかったため", text);
        Assert.Contains("2026/12/01 まで止めています", text);
    }

    [Fact]
    public void LaterRuns_Reminder_UnknownStart_HasNoDates()
    {
        var text = StartupRecovery.HoldReminder(null, TimeZoneInfo.Utc);

        Assert.DoesNotContain("既定の状態", text);
        Assert.Contains("止めています", text);
        Assert.DoesNotContain("/", text);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(10, false)]
    public void LaterRuns_Reminder_OnlyTheFirstThreeStarts(int shownBefore, bool expected)
    {
        Assert.Equal(expected, StartupRecovery.ShouldRemind(shownBefore));
    }

    // Q5: 回数を書けたときだけ出す (書けないまま出すと、毎回同じ回数を読んで 3 回を超えて出続ける)
    [Theory]
    [InlineData(0, true, true)]
    [InlineData(2, true, true)]
    [InlineData(0, false, false)]
    [InlineData(2, false, false)]
    [InlineData(3, true, false)]
    public void Reminder_IsShownOnlyAfterItsCountWasRecorded(int shownBefore, bool recorded, bool expected)
    {
        Assert.Equal(expected, StartupRecovery.ShowReminder(shownBefore, recorded));
    }

    private static int Count(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
        {
            n++;
        }
        return n;
    }
}
