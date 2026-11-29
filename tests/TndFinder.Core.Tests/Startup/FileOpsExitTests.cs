using TndFinder.Core.Startup;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Startup;

/// <summary>Task 5 F7: 終了時のファイル操作の待ち。</summary>
public sealed class FileOpsExitTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Theory]
    [InlineData(0, 5)]
    [InlineData(2, 3)]
    [InlineData(5, 0)]
    [InlineData(6, 0)]
    [InlineData(-1, 5)]
    public void The_rename_committed_on_close_is_awaited_until_5_seconds_after_closing_began(double elapsed, double expected)
    {
        Assert.Equal(S(expected), FileOpsExit.RenameWait(S(elapsed)));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 9)]
    [InlineData(7, 3)]
    [InlineData(8, 3)]
    [InlineData(12, 3)]
    public void A_running_modifying_operation_is_awaited_until_10_seconds_after_closing_began_but_never_less_than_3(double elapsed, double expected)
    {
        Assert.Equal(S(expected), FileOpsExit.JoinWait(S(elapsed), modifyingRunning: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Without_a_running_modifying_operation_the_worker_is_awaited_3_seconds_as_before(double elapsed)
    {
        Assert.Equal(S(3), FileOpsExit.JoinWait(S(elapsed), modifyingRunning: false));
    }

    [Fact]
    public void Both_deadlines_fall_inside_the_queue_drain_so_the_worst_wait_after_it_stays_the_minimum_join()
    {
        Assert.True(FileOpsExit.RenameDeadline <= ExitDrain.TotalWait);
        Assert.True(FileOpsExit.ModifyingDeadline <= ExitDrain.TotalWait);
        Assert.Equal(TimeSpan.Zero, FileOpsExit.RenameWait(ExitDrain.TotalWait));
        Assert.Equal(FileOpsExit.MinJoin, FileOpsExit.JoinWait(ExitDrain.TotalWait, modifyingRunning: true));
    }

    [Fact]
    public void Nothing_left_gives_no_warning()
    {
        Assert.Null(FileOpsExit.Warning(Array.Empty<FileOpCount>()));
        Assert.Null(FileOpsExit.Warning(new[] { new FileOpCount(FileOpKind.Delete, 0, 0) }));
    }

    [Fact]
    public void The_warning_names_kinds_and_counts_of_unfinished_and_cancelled_operations()
    {
        var warning = FileOpsExit.Warning(new[]
        {
            new FileOpCount(FileOpKind.Delete, 1, 2),
            new FileOpCount(FileOpKind.Rename, 0, 1),
            new FileOpCount(FileOpKind.Create, 0, 0),
        });

        Assert.Equal("終了時に終わっていない操作がありました (実行中のまま: 削除 1 件。始まる前に取り消した: 削除 2 件、名前の変更 1 件)", warning);
    }

    [Fact]
    public void A_paste_on_the_verb_thread_is_named_in_the_warning()
    {
        Assert.Equal("終了時に終わっていない操作がありました (実行中のまま: 貼り付け 1 件)",
            FileOpsExit.Warning(new[] { new FileOpCount(FileOpKind.Paste, 1, 0) }));
    }

    [Fact]
    public void An_undo_on_the_transfer_worker_is_named_in_the_warning()
    {
        Assert.Equal("終了時に終わっていない操作がありました (実行中のまま: 元に戻す 1 件。始まる前に取り消した: 元に戻す 2 件)",
            FileOpsExit.Warning(new[] { new FileOpCount(FileOpKind.Undo, 1, 2) }));
    }

    [Fact]
    public void Only_cancelled_operations_still_give_the_warning()
    {
        Assert.Equal("終了時に終わっていない操作がありました (実行中のまま: なし。始まる前に取り消した: 作成 1 件)",
            FileOpsExit.Warning(new[] { new FileOpCount(FileOpKind.Create, 0, 1) }));
    }
}
