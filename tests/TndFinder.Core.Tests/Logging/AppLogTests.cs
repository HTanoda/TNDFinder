using TndFinder.Core.Logging;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Logging;

public sealed class AppLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tndfinder-logtest-" + Guid.NewGuid().ToString("N"));

    public AppLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static DateTimeOffset Local(int y, int mo, int d, int h, int mi, int s)
    {
        var dt = new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt));
    }

    [Fact]
    public void Info_WritesFormattedLine()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Info("Startup", "起動");

        var text = File.ReadAllText(Path.Combine(_dir, "app-20261108.log"));
        Assert.Equal("2026-11-08 09:00:00 [INFO] Startup: 起動\n", text);
    }

    [Fact]
    public void DateChange_RollsToNewFile()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 23, 59, 59));
        using var log = new AppLog(_dir, clock);

        log.Info("A", "one");
        clock.Advance(TimeSpan.FromSeconds(2));
        log.Warn("A", "two");

        Assert.Contains("one", File.ReadAllText(Path.Combine(_dir, "app-20261108.log")));
        var next = File.ReadAllText(Path.Combine(_dir, "app-20261109.log"));
        Assert.Contains("[WARN] A: two", next);
        Assert.DoesNotContain("one", next);
    }

    [Fact]
    public void Prune_RemovesOlderThan14Days()
    {
        var clock = new FakeClock(Local(2026, 11, 30, 12, 0, 0));
        using var log = new AppLog(_dir, clock);
        // 20 files: 11/30 back to 11/11 (age 0..19 days)
        for (var i = 0; i < 20; i++)
        {
            var d = new DateTime(2026, 11, 30).AddDays(-i);
            File.WriteAllText(Path.Combine(_dir, $"app-{d:yyyyMMdd}.log"), "x");
        }
        File.WriteAllText(Path.Combine(_dir, "app-notadate.log"), "x");

        var deleted = log.Prune();

        Assert.Equal(6, deleted);
        Assert.Equal(14, Directory.GetFiles(_dir, "app-2*.log").Length); // age 0..13 remain (14 days kept)
        Assert.True(File.Exists(Path.Combine(_dir, "app-notadate.log")));
    }

    [Fact]
    public void File_IsUtf8NoBom()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Info("M", "日本語");

        var bytes = File.ReadAllBytes(Path.Combine(_dir, "app-20261108.log"));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Contains("日本語", System.Text.Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void IoFailure_DoesNotThrow()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(Path.Combine(blocker, "logs"), clock);

        log.Info("M", "a");
        log.Warn("M", "b");
        log.Error("M", "c", new InvalidOperationException("x"));
    }

    [Fact]
    public void Debug_WritesTheExceptionOnADebugLine_WithPathsRedacted()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Debug("UiThread", new IOException(@"Could not find file 'K:\02_dept\x\y.xlsx'."));

        var text = File.ReadAllText(Path.Combine(_dir, "app-20261108.log"));
        Assert.StartsWith("2026-11-08 09:00:00 [DEBUG] UiThread: ", text, StringComparison.Ordinal);
        Assert.Contains("IOException", text);
        Assert.Contains("y.xlsx", text);
        Assert.DoesNotContain(@"K:\02_dept", text);
        Assert.Single(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Error_RedactsPathsInExceptionMessage()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Error("Mod", "failed", new FileNotFoundException(@"Could not find file 'K:\02_dept\x\y.xlsx'."));

        var text = File.ReadAllText(Path.Combine(_dir, "app-20261108.log"));
        Assert.Contains("y.xlsx", text);
        Assert.DoesNotContain(@"K:\02_dept", text);
    }

    /// <summary>
    /// .NET の例外メッセージはパスを引用符で囲む。空白を含む業務フォルダー名でも、引用符の中は丸ごと末尾要素だけになる
    /// (空白で止まると「 R7\報告.xlsx」のような後半が残る)。
    /// </summary>
    [Theory]
    [InlineData(@"Could not find file 'K:\02_文書 R7\報告.xlsx'.", "'報告.xlsx'.", new[] { "02_文書", "R7" })]
    [InlineData(@"Could not find a part of the path ""K:\02 事業\x y\z.txt"".", "\"z.txt\".", new[] { "02 事業", "x y" })]
    [InlineData(@"The network path '\\srv01\共有 A\課 B\メモ.txt' was not found.", "'メモ.txt' was not found.", new[] { "srv01", "共有 A", "課 B" })]
    [InlineData(@"Access to 'K:\Bob's 資料\a b.txt' is denied.", "'a b.txt' is denied.", new[] { "Bob", "資料" })]
    [InlineData(@"Access to the path K:\02_文書\予算\x.xlsx is denied.", "x.xlsx is denied.", new[] { "02_文書", "予算" })]
    public void Error_RedactsQuotedAndUnquotedPaths(string message, string expectedTail, string[] forbidden)
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Error("Mod", "failed", new IOException(message));

        var first = File.ReadAllText(Path.Combine(_dir, "app-20261108.log")).Split('\n')[0];
        Assert.EndsWith(expectedTail + ")", first);
        foreach (var part in forbidden)
        {
            Assert.DoesNotContain(part, first);
        }
    }

    [Fact]
    public void Warn_WithException_RedactsLikeError()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);

        log.Warn("Mod", "無視しました", new ArgumentException(@"bad 'K:\02_文書 R7\報告.xlsx'"));
        log.Warn("Mod", "作り直しました", @"SQLite Error 26: 'K:\a b\c.db'");

        var lines = File.ReadAllText(Path.Combine(_dir, "app-20261108.log")).TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-11-08 09:00:00 [WARN] Mod: 無視しました (ArgumentException: bad '報告.xlsx')", lines[0]);
        Assert.Equal("2026-11-08 09:00:00 [WARN] Mod: 作り直しました (SQLite Error 26: 'c.db')", lines[1]);
    }

    [Fact]
    public void Error_WritesTypeAndMessage_StackOnDebugLine()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var log = new AppLog(_dir, clock);
        Exception ex;
        try { throw new InvalidOperationException("boom"); }
        catch (Exception e) { ex = e; }

        log.Error("Mod", "failed", ex);

        var lines = File.ReadAllText(Path.Combine(_dir, "app-20261108.log")).TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.Equal("2026-11-08 09:00:00 [ERROR] Mod: failed (InvalidOperationException: boom)", lines[0]);
        Assert.Contains("[DEBUG] Mod:", lines[1]);
    }
}
