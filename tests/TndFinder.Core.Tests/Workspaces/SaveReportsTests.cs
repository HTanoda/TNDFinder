using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>Task 6 B3: 失敗した保存を「済ませました」と書かない。取り込みは、できなかった部分を注意に入れる。</summary>
public class SaveReportsTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    // ---- 終了時の保存 (行の書き込み)。N5: 作業場と復元ポイントを分けて言う ----

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void ExitSave_Succeeded_IsInfo_Done(bool? snapshot)
    {
        var (warn, text) = SaveReports.ExitSave(finished: true, workspaceSaved: true, snapshotTaken: snapshot, 120, Wait);

        Assert.False(warn);
        Assert.Contains("済ませました", text);
        Assert.DoesNotContain("できませんでした", text);
    }

    [Fact]
    public void ExitSave_WorkspaceFailed_IsWarn_AndNeverSaysDone()
    {
        var (warn, text) = SaveReports.ExitSave(finished: true, workspaceSaved: false, snapshotTaken: true, 120, Wait);

        Assert.True(warn);
        Assert.DoesNotContain("済ませました", text);
        Assert.Contains("作業場を保存できませんでした", text);
        Assert.Contains("復元ポイントは作りました", text);
    }

    [Fact]
    public void ExitSave_SnapshotFailed_IsWarn_AndSaysTheWorkspaceWasSaved()
    {
        var (warn, text) = SaveReports.ExitSave(finished: true, workspaceSaved: true, snapshotTaken: false, 120, Wait);

        Assert.True(warn);
        Assert.DoesNotContain("済ませました", text);
        Assert.Contains("作業場は保存しました", text);
        Assert.Contains("復元ポイントを作れませんでした", text);
    }

    [Fact]
    public void ExitSave_BothFailed_SaysBoth()
    {
        var (warn, text) = SaveReports.ExitSave(finished: true, workspaceSaved: false, snapshotTaken: false, 120, Wait);

        Assert.True(warn);
        Assert.Contains("作業場を保存できませんでした", text);
        Assert.Contains("復元ポイントも作れませんでした", text);
    }

    [Fact]
    public void ExitSave_TimedOut_IsWarn_AndSaysItKeepsWaitingInsideTheExit()
    {
        // N11: 窓は閉じるが、そのあとも終了の中で書き込みの列を合計 10 秒まで待つ (「待たずに閉じます」は事実と違う)
        var (warn, text) = SaveReports.ExitSave(finished: false, workspaceSaved: false, snapshotTaken: null, 3000, Wait);

        Assert.True(warn);
        Assert.Contains("3 秒以内に終わりませんでした", text);
        Assert.DoesNotContain("待たずに", text);
        Assert.Contains("10 秒", text);
    }

    [Fact]
    public void LateExitSave_AfterTheTimeout_IsRecorded()
    {
        var (warnOk, ok) = SaveReports.LateExitSave(workspaceSaved: true, snapshotTaken: true, 4200);
        var (warnNg, ng) = SaveReports.LateExitSave(workspaceSaved: false, snapshotTaken: null, 4200);

        Assert.False(warnOk);
        Assert.Contains("時間切れのあと", ok);
        Assert.Contains("作業場は保存しました", ok);
        Assert.True(warnNg);
        Assert.Contains("時間切れのあと", ng);
        Assert.Contains("作業場を保存できませんでした", ng);
    }

    // ---- 終了時のディスクへの書き出し (チェックポイント)。N5: 2 つを別々に、結果からだけ言う ----

    [Theory]
    [InlineData(DiskFlush.Done, DiskFlush.Done)]
    [InlineData(DiskFlush.Done, DiskFlush.NotTried)]
    public void ExitFlush_Done_IsInfo(DiskFlush workspace, DiskFlush snapshots)
    {
        var (warn, text) = SaveReports.ExitFlush(workspace, snapshots);

        Assert.False(warn);
        Assert.Contains("書き出しました", text);
    }

    [Fact]
    public void ExitFlush_WorkspaceIncomplete_IsWarn_AndDoesNotClaimTheSaveWasDone()
    {
        // busy: 書き出しは完了していない (確定した行は -wal にある)。保存の成否はここでは言わない
        var (warn, text) = SaveReports.ExitFlush(DiskFlush.Incomplete, DiskFlush.Done);

        Assert.True(warn);
        Assert.Contains("作業場", text);
        Assert.Contains("完了していません", text);
        Assert.DoesNotContain("保存は済んでいます", text);
        Assert.DoesNotContain("復元ポイント", text);
    }

    [Fact]
    public void ExitFlush_SnapshotsFailed_NamesOnlyThatOne()
    {
        var (warn, text) = SaveReports.ExitFlush(DiskFlush.Done, DiskFlush.Failed);

        Assert.True(warn);
        Assert.Contains("復元ポイント", text);
        Assert.Contains("書き出せませんでした", text);
        Assert.DoesNotContain("作業場", text);
        Assert.DoesNotContain("保存は済んでいます", text);
    }

    [Fact]
    public void ExitFlush_BothFailed_NamesBoth()
    {
        var (warn, text) = SaveReports.ExitFlush(DiskFlush.Failed, DiskFlush.Incomplete);

        Assert.True(warn);
        Assert.Contains("作業場", text);
        Assert.Contains("復元ポイント", text);
    }

    [Fact]
    public void Import_AllSaved_HasNoCaveat()
    {
        Assert.Empty(SaveReports.ImportCaveats(workspaceSaved: true, snapshotTaken: true));
    }

    [Fact]
    public void Import_WorkspaceNotSaved_OrNoSnapshot_SaysWhatWasDoneAndWhatWasNot()
    {
        Assert.Equal(new[] { SaveReports.WorkspaceNotSavedCaveat }, SaveReports.ImportCaveats(workspaceSaved: false, snapshotTaken: true));
        Assert.Equal(new[] { SaveReports.SnapshotNotTakenCaveat }, SaveReports.ImportCaveats(workspaceSaved: true, snapshotTaken: false));
        Assert.Equal(2, SaveReports.ImportCaveats(workspaceSaved: false, snapshotTaken: false).Count);
        Assert.StartsWith("作業場は取り込めましたが", SaveReports.WorkspaceNotSavedCaveat);
    }
}
