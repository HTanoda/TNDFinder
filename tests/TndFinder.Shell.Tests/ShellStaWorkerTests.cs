using System.Diagnostics;

namespace TndFinder.Shell.Tests;

/// <summary>Task 5 F7: 終了時の作業用スレッドの終え方 (<see cref="ShellStaWorker.Shutdown"/>)。仕事はテストの中の待ちだけ (ファイルに触れない)。</summary>
public sealed class ShellStaWorkerTests
{
    [Fact]
    public void Shutdown_waits_for_the_running_work_up_to_the_given_limit()
    {
        var worker = new ShellStaWorker();
        using var started = new ManualResetEventSlim();
        var running = worker.RunAsync(() =>
        {
            started.Set();
            Thread.Sleep(4000);
            return 1;
        });
        Assert.True(started.Wait(5000));

        var watch = Stopwatch.StartNew();
        var finished = worker.Shutdown(TimeSpan.FromSeconds(8), cancelQueued: true);

        // 今までの Dispose は 3 秒で諦めていた (4 秒の仕事は終わる前に置いていかれる)
        Assert.True(finished);
        Assert.True(running.IsCompletedSuccessfully);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(7));
    }

    [Fact]
    public void Shutdown_gives_up_after_the_limit_and_says_so()
    {
        var worker = new ShellStaWorker();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        _ = worker.RunAsync(() =>
        {
            started.Set();
            release.Wait(10_000);
            return 1;
        });
        Assert.True(started.Wait(5000));

        var finished = worker.Shutdown(TimeSpan.FromMilliseconds(300), cancelQueued: true);

        Assert.False(finished);
        release.Set();
    }

    [Fact]
    public async Task Shutdown_cancels_work_that_has_not_started_and_reports_each_one()
    {
        var worker = new ShellStaWorker();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var first = worker.RunAsync(() =>
        {
            started.Set();
            release.Wait(10_000);
            return 1;
        });
        Assert.True(started.Wait(5000));
        var ran = 0;
        var skipped = 0;
        var startedCount = 0;
        var queued = Enumerable.Range(0, 2)
            .Select(_ => worker.RunAsync(() => Interlocked.Increment(ref ran), () => Interlocked.Increment(ref startedCount), () => Interlocked.Increment(ref skipped)))
            .ToArray();

        var shutdown = Task.Run(() => worker.Shutdown(TimeSpan.FromSeconds(5), cancelQueued: true));
        // 眠らずに、門が閉じるまで待つ (上限つき。スレッド プールが塞がって終了の呼び出しが遅れて始まっても、走っている仕事を放す前に閉じている。通しのレビュー V3)
        Assert.True(SpinWait.SpinUntil(() => worker.QueueClosed, 10_000));
        release.Set();

        Assert.True(await shutdown);
        Assert.True(first.IsCompletedSuccessfully);
        Assert.All(queued, t => Assert.True(t.IsCanceled));
        Assert.Equal(0, Volatile.Read(ref ran));
        Assert.Equal(0, Volatile.Read(ref startedCount));
        Assert.Equal(2, Volatile.Read(ref skipped));
    }

    /// <summary>
    /// 修正 T4: 走っている仕事が上限を過ぎても終わらないとき、後ろに積まれていた仕事は、その仕事が戻るのを待たずに、終える呼び出しの中で取り消して数える
    /// (直す前は印を立てるだけで、取り出されるまで取り消しも数えもされなかった)。
    /// </summary>
    [Fact]
    public void Shutdown_cancels_and_counts_queued_work_even_when_the_running_work_does_not_finish()
    {
        var worker = new ShellStaWorker();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        _ = worker.RunAsync(() =>
        {
            started.Set();
            release.Wait(10_000);
            return 1;
        });
        Assert.True(started.Wait(5000));
        var skipped = 0;
        var queued = worker.RunAsync(() => 2, null, () => Interlocked.Increment(ref skipped));

        var finished = worker.Shutdown(TimeSpan.FromMilliseconds(300), cancelQueued: true);

        try
        {
            Assert.False(finished);
            Assert.True(queued.IsCanceled);
            Assert.Equal(1, Volatile.Read(ref skipped));
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// 修正 T11: 作業用スレッドが仕事を取り出したあと・始める前に終了が来たら、その仕事は始まらず「取り消した」に数えられる
    /// (待ち → 実行中の切り替えと取り消しを、同じ鍵の中で決める)。
    /// </summary>
    [Fact]
    public async Task Work_taken_just_before_shutdown_does_not_start_afterwards_and_is_counted_as_cancelled()
    {
        var worker = new ShellStaWorker();
        using var taken = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        worker.AfterTakenForTest = () =>
        {
            taken.Set();
            resume.Wait(10_000);
        };
        var ran = 0;
        var started = 0;
        var skipped = 0;
        var job = worker.RunAsync(() => Interlocked.Increment(ref ran), () => Interlocked.Increment(ref started), () => Interlocked.Increment(ref skipped));
        Assert.True(taken.Wait(5000));

        var shutdown = Task.Run(() => worker.Shutdown(TimeSpan.FromSeconds(5), cancelQueued: true));
        // 眠らずに、門が閉じるまで待つ (上限つき。通しのレビュー V3)
        Assert.True(SpinWait.SpinUntil(() => worker.QueueClosed, 10_000));
        resume.Set();
        await shutdown;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);

        Assert.Equal(0, Volatile.Read(ref ran));
        Assert.Equal(0, Volatile.Read(ref started));
        Assert.Equal(1, Volatile.Read(ref skipped));
    }

    [Fact]
    public async Task Work_reports_when_it_starts()
    {
        using var worker = new ShellStaWorker();
        var started = 0;

        var result = await worker.RunAsync(() => 7, () => Interlocked.Increment(ref started), null);

        Assert.Equal(7, result);
        Assert.Equal(1, started);
    }

    [Fact]
    public async Task Busy_is_true_while_work_runs_or_waits_and_false_after_it_ends()
    {
        // 最終レビュー B の FB2: 承認した削除が前の仕事を待つかの判断に使う
        using var worker = new ShellStaWorker();
        using var hold = new ManualResetEventSlim();
        Assert.False(worker.Busy);

        var running = worker.RunAsync(() => hold.Wait(TimeSpan.FromSeconds(5)));
        var queued = worker.RunAsync(() => 1);
        Assert.True(worker.Busy);

        hold.Set();
        await running;
        await queued;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (worker.Busy && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
        Assert.False(worker.Busy);
    }

    /// <summary>
    /// 終了の順番 (Task 7 のレビュー、設計書 8.3): <see cref="ShellStaWorker.CancelQueued"/> は、走っている仕事を待たずに、まだ始まっていない仕事だけを
    /// その呼び出しの中で取り消して数える。走っている仕事は止めず、そのまま終わる (終わりは、あとの <see cref="ShellStaWorker.Shutdown"/> で待つ)。
    /// </summary>
    [Fact]
    public async Task CancelQueued_cancels_waiting_work_at_once_and_lets_the_running_work_finish()
    {
        var worker = new ShellStaWorker();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var running = worker.RunAsync(() =>
        {
            started.Set();
            release.Wait(10_000);
            return 1;
        });
        Assert.True(started.Wait(5000));
        var ran = 0;
        var skipped = 0;
        var queued = worker.RunAsync(() => Interlocked.Increment(ref ran), null, () => Interlocked.Increment(ref skipped));
        bool canceledAtOnce;
        bool runningStillGoing;
        try
        {
            worker.CancelQueued();
            canceledAtOnce = queued.IsCanceled;
            runningStillGoing = !running.IsCompleted;
        }
        finally
        {
            release.Set();
        }

        Assert.True(canceledAtOnce);
        Assert.True(runningStillGoing);
        Assert.Equal(1, Volatile.Read(ref skipped));
        Assert.Equal(1, await running);
        Assert.True(worker.Shutdown(TimeSpan.FromSeconds(5), cancelQueued: true));
        Assert.Equal(0, Volatile.Read(ref ran));
        Assert.Equal(1, Volatile.Read(ref skipped));
    }

    /// <summary>Codex 2 回目 N2: 門を閉じた (<see cref="ShellStaWorker.CancelQueued"/>) あとは、閉じたと読め、そのあとに積んだ仕事は始まらない。</summary>
    [Fact]
    public async Task After_CancelQueued_the_gate_reads_closed_and_new_work_does_not_start()
    {
        using var worker = new ShellStaWorker();
        Assert.False(worker.QueueClosed);

        worker.CancelQueued();

        Assert.True(worker.QueueClosed);
        var ran = 0;
        var job = worker.RunAsync(() => Interlocked.Increment(ref ran));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job);
        Assert.Equal(0, Volatile.Read(ref ran));
    }
}
