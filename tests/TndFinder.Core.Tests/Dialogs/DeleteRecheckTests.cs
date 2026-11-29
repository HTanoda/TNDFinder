using TndFinder.Core.Dialogs;

namespace TndFinder.Core.Tests.Dialogs;

public sealed class DeleteRecheckTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 6, 9, 30, 0, TimeSpan.FromHours(9));

    private static DeleteSeen File(long size, DateTimeOffset? modified = null) => new(false, size, modified ?? T0);

    /// <summary>フォルダーの控え: 行の索引の値と、押した時点の開いた値 (製品ではフォルダーにはいつも両方ある。修正 T10)。</summary>
    private static DeleteSeen Folder(DateTimeOffset? modified = null) => new(true, 0, modified ?? T0, OpenedModified: modified ?? T0);

    private static DeleteNow NowFile(long size, DateTimeOffset? modified = null) => DeleteNow.Present(false, size, modified ?? T0);

    private static DeleteNow NowFolder(DateTimeOffset? modified = null) => DeleteNow.Present(true, 0, modified ?? T0, openedModified: modified ?? T0);

    /// <summary>
    /// 修正 T10: 押した時点にフォルダーが無かった (開いた値の控えが無い) のに、見直しでは在る → 開いた値を比べられないので「変わった」(何も消さない)。
    /// 直す前は控えが無いと開いた値の比べを飛ばして「同じ」と読んでいた。
    /// </summary>
    [Fact]
    public void A_folder_without_a_press_time_capture_that_is_present_at_recheck_counts_as_changed()
    {
        var seen = new DeleteSeen(true, 0, T0);

        var d = DeleteRecheck.Decide(new[] { seen }, new[] { DeleteNow.Present(true, 0, T0, openedModified: T0.AddSeconds(4)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
        Assert.Equal(1, d.Changed);
    }

    [Fact]
    public void A_folder_without_a_press_time_capture_that_is_still_missing_is_left_out()
    {
        var d = DeleteRecheck.Decide(new[] { new DeleteSeen(true, 0, T0), File(16) }, new[] { DeleteNow.Missing, NowFile(16) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
        Assert.Equal(new[] { 1 }, d.Keep);
        Assert.Equal(1, d.Gone);
    }

    [Fact]
    public void A_folder_read_without_an_opened_time_at_recheck_counts_as_changed()
    {
        var d = DeleteRecheck.Decide(new[] { Folder() }, new[] { DeleteNow.Present(true, 0, T0) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void A_folder_that_became_a_file_counts_as_changed()
    {
        var d = DeleteRecheck.Decide(new[] { Folder() }, new[] { NowFile(0) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void Unchanged_items_are_all_deleted_without_a_notice()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), Folder() }, new[] { NowFile(16), NowFolder() });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
        Assert.Equal(new[] { 0, 1 }, d.Keep);
        Assert.Equal(0, d.Gone);
        Assert.Equal(0, d.Changed);
        Assert.Null(d.Notice);
    }

    [Fact]
    public void The_same_moment_in_another_offset_is_not_a_change()
    {
        var d = DeleteRecheck.Decide(new[] { File(16, T0) }, new[] { NowFile(16, T0.ToUniversalTime()) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
    }

    [Fact]
    public void A_file_replaced_by_one_of_another_size_stops_the_whole_delete()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20) }, new[] { NowFile(32), NowFile(20) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
        Assert.Empty(d.Keep);
        Assert.Equal(1, d.Changed);
        Assert.Equal("一覧に表示されていた内容から 1 個の項目が変わっていたため、削除をやめました。一覧を読み直します。確かめて、もう一度やり直してください", d.Notice);
    }

    [Fact]
    public void A_newer_modified_time_stops_the_delete()
    {
        var d = DeleteRecheck.Decide(new[] { File(16) }, new[] { NowFile(16, T0.AddTicks(1)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void A_file_replaced_by_a_folder_of_the_same_name_stops_the_delete()
    {
        var d = DeleteRecheck.Decide(new[] { File(0) }, new[] { NowFolder() });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void A_folder_whose_contents_changed_after_the_confirmation_is_not_deleted()
    {
        var d = DeleteRecheck.Decide(new[] { Folder() }, new[] { NowFolder(T0.AddSeconds(3)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void The_size_of_a_folder_is_not_compared()
    {
        var d = DeleteRecheck.Decide(new[] { Folder() }, new[] { DeleteNow.Present(true, 4096, T0, openedModified: T0) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
    }

    [Fact]
    public void Items_that_are_already_gone_are_left_out_and_the_rest_are_deleted()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20), File(24) }, new[] { NowFile(16), DeleteNow.Missing, NowFile(24) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
        Assert.Equal(new[] { 0, 2 }, d.Keep);
        Assert.Equal(1, d.Gone);
        Assert.Equal("1 個はすでにありませんでした", d.Notice);
    }

    [Fact]
    public void When_every_item_is_gone_nothing_is_deleted()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), Folder() }, new[] { DeleteNow.Missing, DeleteNow.Missing });

        Assert.Equal(DeleteRecheckOutcome.NothingLeft, d.Outcome);
        Assert.Empty(d.Keep);
        Assert.Equal(2, d.Gone);
        Assert.Equal("2 個はすでにありませんでした", d.Notice);
    }

    [Fact]
    public void An_item_that_could_not_be_looked_at_stops_the_delete_even_when_others_changed()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20), File(24) }, new[] { NowFile(99), DeleteNow.Unreachable, DeleteNow.Missing });

        Assert.Equal(DeleteRecheckOutcome.AbortUnreachable, d.Outcome);
        Assert.Empty(d.Keep);
        Assert.Equal("対象を確認できなかったため、削除をやめました", d.Notice);
    }

    [Fact]
    public void A_change_wins_over_a_gone_item()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20) }, new[] { DeleteNow.Missing, NowFile(21) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
        Assert.Empty(d.Keep);
        Assert.Equal(1, d.Changed);
    }

    /// <summary>
    /// T1 (b): フォルダーは、親の索引の値に加えて、フォルダーを開いて読んだ値も比べる。中に物が足された直後は、索引の値はまだ前のまま (控えと同じ)、
    /// 開いて読んだ値だけが新しい。どちらかが控えと違えばやめる。
    /// </summary>
    [Fact]
    public void A_folder_whose_opened_time_moved_while_the_index_still_shows_the_old_one_is_not_deleted()
    {
        var seen = new DeleteSeen(true, 0, T0, OpenedModified: T0);

        var d = DeleteRecheck.Decide(new[] { seen }, new[] { DeleteNow.Present(true, 0, T0, openedModified: T0.AddSeconds(3)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
        Assert.Equal(1, d.Changed);
    }

    [Fact]
    public void A_folder_whose_index_and_opened_times_both_match_is_deleted()
    {
        var d = DeleteRecheck.Decide(new[] { new DeleteSeen(true, 0, T0, OpenedModified: T0) }, new[] { DeleteNow.Present(true, 0, T0, openedModified: T0) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
    }

    /// <summary>
    /// 修正 T1b: 索引の値と開いた値がずっと違う相手 (共有) でも、押してから何も変わっていなければ消す。索引の値は行の値と、開いた値は押した時点の開いた値と比べ、
    /// 2 つの読み方どうしは比べない。
    /// </summary>
    [Fact]
    public void A_folder_whose_opened_time_differs_from_the_row_but_not_from_the_press_time_capture_is_deleted()
    {
        var seen = new DeleteSeen(true, 0, T0, OpenedModified: T0.AddSeconds(5));

        var d = DeleteRecheck.Decide(new[] { seen }, new[] { DeleteNow.Present(true, 0, T0, openedModified: T0.AddSeconds(5)) });

        Assert.Equal(DeleteRecheckOutcome.Proceed, d.Outcome);
    }

    [Fact]
    public void A_folder_whose_opened_time_changed_since_the_press_is_not_deleted_even_when_the_index_still_matches()
    {
        var seen = new DeleteSeen(true, 0, T0, OpenedModified: T0.AddSeconds(5));

        var d = DeleteRecheck.Decide(new[] { seen }, new[] { DeleteNow.Present(true, 0, T0, openedModified: T0.AddSeconds(9)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void A_folder_whose_index_time_changed_is_not_deleted_even_when_the_opened_time_matches_the_capture()
    {
        var seen = new DeleteSeen(true, 0, T0, OpenedModified: T0.AddSeconds(5));

        var d = DeleteRecheck.Decide(new[] { seen }, new[] { DeleteNow.Present(true, 0, T0.AddSeconds(1), openedModified: T0.AddSeconds(5)) });

        Assert.Equal(DeleteRecheckOutcome.AbortChanged, d.Outcome);
    }

    [Fact]
    public void Items_not_read_within_the_time_limit_stop_the_delete_with_their_own_notice()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20) }, new[] { NowFile(16), DeleteNow.TimedOut });

        Assert.Equal(DeleteRecheckOutcome.AbortTimedOut, d.Outcome);
        Assert.Empty(d.Keep);
        Assert.Equal("対象を時間内に確認できなかったため、削除をやめました", d.Notice);
    }

    [Fact]
    public void An_unreachable_item_wins_over_a_timed_out_one()
    {
        var d = DeleteRecheck.Decide(new[] { File(16), File(20) }, new[] { DeleteNow.TimedOut, DeleteNow.Unreachable });

        Assert.Equal(DeleteRecheckOutcome.AbortUnreachable, d.Outcome);
    }

    [Fact]
    public void Lists_of_different_lengths_are_a_programming_error()
    {
        Assert.Throws<ArgumentException>(() => DeleteRecheck.Decide(new[] { File(1) }, Array.Empty<DeleteNow>()));
    }
}
