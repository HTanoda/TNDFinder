using TndFinder.Core.Dialogs;

namespace TndFinder.Shell.Tests;

/// <summary>
/// <see cref="ItemStat.ReadForRecheck"/> (Task 5 F1) をテストの一時フォルダーの中だけで確かめる (ネットワークのパスには問い合わせない。
/// 切断したドライブの「見に行けなかった」は要手動確認)。
/// </summary>
public sealed class ItemStatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "TndFinder-ItemStat-" + Guid.NewGuid().ToString("N")[..8]);

    public ItemStatTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void A_file_reports_its_size_and_the_same_modified_time_as_the_listing()
    {
        var path = Path.Combine(_dir, "見積書_第2版.xlsx");
        File.WriteAllBytes(path, new byte[1234]);
        var stamp = new DateTime(2026, 11, 6, 9, 30, 15, 123, DateTimeKind.Utc).AddTicks(4567);
        File.SetLastWriteTimeUtc(path, stamp);

        var now = ItemStat.ReadForRecheck(path);

        Assert.Equal(DeleteNowKind.Present, now.Kind);
        Assert.False(now.IsDirectory);
        Assert.Equal(1234, now.Size);
        Assert.Equal(stamp.Ticks, now.Modified.UtcTicks);
    }

    [Fact]
    public void A_folder_reports_itself_as_a_folder()
    {
        var path = Path.Combine(_dir, "02_文書");
        Directory.CreateDirectory(path);

        var stamp = new DateTime(2026, 11, 6, 9, 30, 15, DateTimeKind.Utc).AddTicks(1234);
        Directory.SetLastWriteTimeUtc(path, stamp);

        var now = ItemStat.ReadForRecheck(path + "\\");

        Assert.Equal(DeleteNowKind.Present, now.Kind);
        Assert.True(now.IsDirectory);
        Assert.Equal(0, now.Size);
        Assert.Equal(stamp.Ticks, now.Modified.UtcTicks);
        Assert.Equal(stamp.Ticks, now.OpenedModified?.UtcTicks);
    }

    /// <summary>
    /// T1 (b): フォルダーの中にファイルを足した直後、フォルダーを開いて読んだ値は新しくなる (親の索引の値は遅れて追いつくことがある。
    /// どちらかが控えと違えば見直しはやめる)。開いた値が控えと違うことだけを主張する (索引の値の遅れの有無は環境による)。
    /// </summary>
    [Fact]
    public void Adding_a_file_moves_the_opened_time_of_the_folder_at_once()
    {
        var path = Path.Combine(_dir, "作業中");
        Directory.CreateDirectory(path);
        var old = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(path, old);

        File.WriteAllBytes(Path.Combine(path, "足した.txt"), new byte[4]);
        var now = ItemStat.ReadForRecheck(path);

        Assert.True(now.IsDirectory);
        Assert.NotEqual(old.Ticks, now.OpenedModified?.UtcTicks);
    }

    /// <summary>T1 (d): 一覧の列挙 (<see cref="ShellEnumerator"/>) の行と、見直しの値が、ファイルとフォルダーで一致する (一致しないと全部の削除が「変わった」で止まる)。</summary>
    [Fact]
    public async Task The_listing_and_the_recheck_read_the_same_values()
    {
        File.WriteAllBytes(Path.Combine(_dir, "見積_控え.xlsx"), new byte[3210]);
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "見積_控え.xlsx"), new DateTime(2026, 11, 6, 1, 2, 3, DateTimeKind.Utc).AddTicks(777));
        Directory.CreateDirectory(Path.Combine(_dir, "02_文書"));
        Directory.SetLastWriteTimeUtc(Path.Combine(_dir, "02_文書"), new DateTime(2026, 11, 5, 4, 5, 6, DateTimeKind.Utc).AddTicks(999));
        var listed = new List<TndFinder.Core.Model.ListingEntry>();
        await foreach (var e in new ShellEnumerator().EnumerateAsync(_dir, CancellationToken.None))
        {
            listed.Add(e);
        }

        Assert.Equal(2, listed.Count);
        foreach (var e in listed)
        {
            var now = ItemStat.ReadForRecheck(Path.Combine(_dir, e.Name));
            Assert.Equal(DeleteNowKind.Present, now.Kind);
            Assert.Equal(e.IsDirectory, now.IsDirectory);
            Assert.Equal(e.Size, now.Size);
            Assert.Equal(e.Modified.UtcTicks, now.Modified.UtcTicks);
            // フォルダーは、押した時点に開いて読んだ値も控える (製品と同じ。修正 T1b・T10)
            var seen = new DeleteSeen(e.IsDirectory, e.Size, e.Modified, e.IsDirectory ? ItemStat.ReadForRecheck(Path.Combine(_dir, e.Name)).OpenedModified : null);
            Assert.Equal(DeleteRecheckOutcome.Proceed, DeleteRecheck.Decide(new[] { seen }, new[] { now }).Outcome);
        }
    }

    /// <summary>T1 (c): 時間切れでは、まだ始めていない読み取りを止め、読めていない項目は TimedOut。</summary>
    [Fact]
    public void ReadBatch_stops_the_remaining_reads_at_the_time_limit()
    {
        var paths = Enumerable.Range(0, 64).Select(i => Path.Combine(_dir, $"確認用_{i:00}.txt")).ToArray();
        var reads = 0;

        var now = ItemStat.ReadBatch(paths, _ =>
        {
            Interlocked.Increment(ref reads);
            Thread.Sleep(300);
            return DeleteNow.Missing;
        }, TimeSpan.FromMilliseconds(500));
        var atReturn = Volatile.Read(ref reads);
        Thread.Sleep(1200);

        Assert.Contains(now, n => n.Kind == DeleteNowKind.TimedOut);
        Assert.True(Volatile.Read(ref reads) - atReturn <= DeleteRecheck.MaxParallel, $"返ったとき {atReturn}、そのあと {Volatile.Read(ref reads) - atReturn}");
        Assert.True(Volatile.Read(ref reads) < paths.Length);
    }

    [Fact]
    public void A_file_that_is_not_there_is_missing()
    {
        Assert.Equal(DeleteNowKind.Missing, ItemStat.ReadForRecheck(Path.Combine(_dir, "無い.txt")).Kind);
    }

    [Fact]
    public void A_missing_parent_folder_is_not_taken_as_absence()
    {
        // ERROR_PATH_NOT_FOUND は切断したドライブ文字でも返るので、「無い」ではなく「見に行けなかった」(削除をやめる側)
        Assert.Equal(DeleteNowKind.Unreachable, ItemStat.ReadForRecheck(Path.Combine(_dir, "無いフォルダー", "a.txt")).Kind);
    }

    [Theory]
    [InlineData("*.txt")]
    [InlineData("a?.txt")]
    public void A_wildcard_is_never_matched_against_other_items(string name)
    {
        File.WriteAllBytes(Path.Combine(_dir, "ab.txt"), new byte[3]);

        Assert.Equal(DeleteNowKind.Unreachable, ItemStat.ReadForRecheck(Path.Combine(_dir, name)).Kind);
    }
}
