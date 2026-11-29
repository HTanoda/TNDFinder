using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>Task 6 B2: 終了のときの書き込みの列の待ちと、データベースを閉じてよいか。N2: ミューテックスを放してよいか。</summary>
public class ExitDrainTests
{
    [Fact]
    public void WaitsUntilTenSecondsAfterTheExitStarted()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), ExitDrain.TotalWait);
        // 終了時の保存 (設定 2 秒 + 作業場 3 秒) を使い切ったあとでも、残りの 5 秒は列を待つ
        Assert.Equal(TimeSpan.FromSeconds(5), ExitDrain.RemainingWait(TimeSpan.FromSeconds(5)));
        Assert.Equal(TimeSpan.FromSeconds(10), ExitDrain.RemainingWait(TimeSpan.Zero));
    }

    [Fact]
    public void PastTheTotal_DoesNotWaitMore()
    {
        Assert.Equal(TimeSpan.Zero, ExitDrain.RemainingWait(TimeSpan.FromSeconds(12)));
        Assert.Equal(TimeSpan.FromSeconds(10), ExitDrain.RemainingWait(TimeSpan.FromSeconds(-3))); // 時計の誤差で負でも上限まで
    }

    [Fact]
    public void ADatabaseInUse_IsNotClosed()
    {
        Assert.True(ExitDrain.ShouldCloseDatabases(queueDrained: true));
        Assert.False(ExitDrain.ShouldCloseDatabases(queueDrained: false));
    }

    // ---- N2: 列が空にならない・接続を閉じられないときは、ミューテックスを放さない ----

    [Fact]
    public void QueueNotDrained_NeitherClosesNorReleasesTheMutex()
    {
        var steps = new List<string>();
        var result = ExitDrain.Finish(queueDrained: false,
            tryCloseDatabases: () => { steps.Add("close"); return true; },
            releaseMutex: () => steps.Add("release"));
        Assert.Equal(ExitFinish.QueueStillRunning, result);
        Assert.Empty(steps);
    }

    [Fact]
    public void DatabaseStillInUse_KeepsTheMutex()
    {
        // 一覧のキャッシュの書き込み (列を通らない) が接続を握っていて、閉じられなかった
        var steps = new List<string>();
        var result = ExitDrain.Finish(queueDrained: true,
            tryCloseDatabases: () => { steps.Add("close"); return false; },
            releaseMutex: () => steps.Add("release"));
        Assert.Equal(ExitFinish.DatabaseInUse, result);
        Assert.Equal(new[] { "close" }, steps);
    }

    [Fact]
    public void Drained_ClosesTheDatabasesBeforeReleasingTheMutex()
    {
        var steps = new List<string>();
        var result = ExitDrain.Finish(queueDrained: true,
            tryCloseDatabases: () => { steps.Add("close"); return true; },
            releaseMutex: () => steps.Add("release"));
        Assert.Equal(ExitFinish.Released, result);
        Assert.Equal(new[] { "close", "release" }, steps);
    }

    [Fact]
    public void MayReleaseMutex_OnlyWhenDrainedAndClosed()
    {
        Assert.True(ExitDrain.MayReleaseMutex(queueDrained: true, databasesClosed: true));
        Assert.False(ExitDrain.MayReleaseMutex(queueDrained: true, databasesClosed: false));
        Assert.False(ExitDrain.MayReleaseMutex(queueDrained: false, databasesClosed: true));
    }
}
