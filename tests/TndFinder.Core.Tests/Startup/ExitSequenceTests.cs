using TndFinder.Core.Startup;

namespace TndFinder.Core.Tests.Startup;

/// <summary>Task 6 N13: 終了の段の順番 (窓を閉じ始めたとき / OnExit)。App はこの表を順に実行する。</summary>
public class ExitSequenceTests
{
    private static int At<T>(IReadOnlyList<T> order, T step) where T : struct, Enum
    {
        var i = order.ToList().IndexOf(step);
        Assert.True(i >= 0, $"{step} が順番に入っていません");
        return i;
    }

    [Fact]
    public void Closing_HasEveryStepOnce()
    {
        Assert.Equal(Enum.GetValues<ClosingStep>().OrderBy(s => s), ExitSequence.Closing.OrderBy(s => s));
    }

    [Fact]
    public void Exit_HasEveryStepOnce()
    {
        Assert.Equal(Enum.GetValues<ExitStep>().OrderBy(s => s), ExitSequence.Exit.OrderBy(s => s));
    }

    [Fact]
    public void Closing_MarksClosing_ThenStopsTheHandOff_BeforeTheExitSave()
    {
        // N4: 閉じ始めの印が先 (読んでいる最中の受け取りに「処理できない」と返す)。D8: 受け口は終了時の保存の前に閉じる
        var c = ExitSequence.Closing;
        Assert.True(At(c, ClosingStep.MarkClosing) < At(c, ClosingStep.StopHandOff));
        Assert.True(At(c, ClosingStep.StopHandOff) < At(c, ClosingStep.SaveWorkspace));
    }

    [Fact]
    public void Closing_StopsTheWatchdog_AndFlushesPendingViewSaves_BeforeTheWorkspaceSave()
    {
        var c = ExitSequence.Closing;
        Assert.True(At(c, ClosingStep.StopWatchdog) < At(c, ClosingStep.SaveWorkspace));
        // 絞り込みの 400 ms の待ちを先に作業場へ書く (同じ終了時の保存に乗る)
        Assert.True(At(c, ClosingStep.FlushViewSaves) < At(c, ClosingStep.SaveWorkspace));
        Assert.True(At(c, ClosingStep.SaveSettings) < At(c, ClosingStep.SaveWorkspace));
        // 保存はドロップ先・見張りを外す前に済ませる
        Assert.True(At(c, ClosingStep.SaveWorkspace) < At(c, ClosingStep.DetachWatchers));
        Assert.True(At(c, ClosingStep.SaveWorkspace) < At(c, ClosingStep.DetachWindow));
    }

    [Fact]
    public void Exit_DrainsTheQueue_ThenClosesTheDatabases_AndReleasesTheMutexLast()
    {
        var e = ExitSequence.Exit;
        Assert.True(At(e, ExitStep.StopAutosave) < At(e, ExitStep.DrainQueue));
        Assert.True(At(e, ExitStep.DrainQueue) < At(e, ExitStep.CloseDatabasesThenReleaseMutex));
        Assert.True(At(e, ExitStep.DisposeHandOff) < At(e, ExitStep.CloseDatabasesThenReleaseMutex));
        Assert.Equal(ExitStep.CloseDatabasesThenReleaseMutex, e[^1]);
    }

    [Fact]
    public void Closing_CommitsRenames_RightAfterMarkingTheClose_AndBeforeTheSaves()
    {
        // Task 5 F7: 打ちかけの名前の変更を閉じ始めの時点で出す (完了を待つ締め切りは閉じ始めから数える)。
        // 確定は作業用スレッドに積むだけ (待たない) なので、保存の前でよい。窓のつなぎ (DetachWindow) を外す前
        var c = ExitSequence.Closing;
        Assert.Equal(At(c, ClosingStep.MarkClosing) + 1, At(c, ClosingStep.CommitRenames));
        Assert.True(At(c, ClosingStep.CommitRenames) < At(c, ClosingStep.SaveSettings));
        Assert.True(At(c, ClosingStep.CommitRenames) < At(c, ClosingStep.DetachWindow));
    }

    [Fact]
    public void Exit_FinishesFileOperations_AfterTheQueueDrain_AndBeforeTheDatabasesAndTheMutex()
    {
        // Task 5 F7: ファイル操作の待ちは書き込みの列の待ちのあと (列の待ちの間も作業用スレッドは進む。列の待ちを削らない)。
        // ミューテックスはファイル操作の待ちのあとに放す (次の起動は、前の起動のファイル操作が落ち着いてから始まる)
        var e = ExitSequence.Exit;
        Assert.True(At(e, ExitStep.DrainQueue) < At(e, ExitStep.FinishFileOperations));
        Assert.True(At(e, ExitStep.FinishFileOperations) < At(e, ExitStep.CloseDatabasesThenReleaseMutex));
    }

    /// <summary>
    /// 最終レビュー A の FA4: 閉じ始めの表で 1 段が投げても、後ろの段 (設定と作業場の保存を含む) は全部呼ばれ、投げた段と例外は全部渡される。
    /// 直す前の回し方 (<see cref="ExitSequence.Run{TStep}"/>) は、投げた段で止まるので後ろの保存が呼ばれない。
    /// </summary>
    [Fact]
    public void RunContinuing_KeepsGoing_AfterAClosingStepThrows_AndReportsEveryError()
    {
        var ran = new List<ClosingStep>();
        var errors = new List<(ClosingStep Step, Exception Error)>();

        var escaped = Record.Exception(() => ExitSequence.RunContinuing(ExitSequence.Closing, s => () =>
        {
            ran.Add(s);
            if (s is ClosingStep.CommitRenames or ClosingStep.FlushViewSaves)
            {
                throw new InvalidOperationException("段の失敗 (確認用) " + s);
            }
        }, (s, e) => errors.Add((s, e))));

        Assert.Equal(ExitSequence.Closing, ran);
        Assert.Null(escaped);
        Assert.Contains(ClosingStep.SaveSettings, ran);
        Assert.Contains(ClosingStep.SaveWorkspace, ran);
        Assert.Equal(new[] { ClosingStep.CommitRenames, ClosingStep.FlushViewSaves }, errors.Select(x => x.Step));
        Assert.All(errors, x => Assert.Contains(x.Step.ToString(), x.Error.Message));
    }

    [Fact]
    public void Run_CallsEveryStepInOrder()
    {
        var ran = new List<ClosingStep>();

        ExitSequence.Run(ExitSequence.Closing, s => () => ran.Add(s));

        Assert.Equal(ExitSequence.Closing, ran);
    }

    [Fact]
    public void Run_AStepWithoutAnAction_IsSkipped()
    {
        // その起動で無い物 (窓を出さずに終わった起動の受け口など) は null で飛ばす
        var ran = new List<ExitStep>();

        ExitSequence.Run(ExitSequence.Exit, s => s == ExitStep.FlushPerfLog ? null : () => ran.Add(s));

        Assert.Equal(ExitSequence.Exit.Where(s => s != ExitStep.FlushPerfLog), ran);
    }
}
