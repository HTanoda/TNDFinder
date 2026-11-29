using System.Diagnostics;
using TndFinder.Core.Logging;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Logging;

public sealed class PerfLogTests : IDisposable
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(5);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tndfinder-perftest-" + Guid.NewGuid().ToString("N"));

    public PerfLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static DateTimeOffset Local(int y, int mo, int d, int h, int mi, int s)
    {
        var dt = new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, TimeZoneInfo.Local.GetUtcOffset(dt));
    }

    // 書き手が開いたままでも読めるように、書き込みの共有を許して開く
    private string[] Lines(string day)
    {
        using var fs = new FileStream(Path.Combine(_dir, $"perf-{day}.csv"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd().TrimEnd('\n').Split('\n');
    }

    [Fact]
    public void Perf_Measure_WritesRow_WhenEnabled()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        var perf = new PerfLog(_dir, clock, enabled: true);

        using (perf.Measure("list", "tab1")) { }
        perf.Record("nav", null, 12.345);
        perf.Dispose();

        var lines = Lines("20261108");
        Assert.Equal("time,op,key,ms", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("09:00:00.000,list,tab1,", lines[1]);
        Assert.Equal("09:00:00.000,nav,,12.3", lines[2]);
    }

    [Fact]
    public void Record_TouchesNoFile_OnTheCallersThread()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var gate = new ManualResetEventSlim(false);
        var perf = new PerfLog(_dir, clock, enabled: true, writerGate: gate);
        var path = Path.Combine(_dir, "perf-20261108.csv");

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            perf.Record("tab.activate", "t" + i, i);
        }
        sw.Stop();

        // 書き手を止めている間、ファイルはまだ無い (Record は積むだけ)
        Assert.False(File.Exists(path));
        Assert.True(sw.ElapsedMilliseconds < 50, $"100 Record calls took {sw.ElapsedMilliseconds} ms");

        gate.Set();
        perf.Dispose();
        var lines = Lines("20261108");
        Assert.Equal(101, lines.Length);
    }

    [Fact]
    public void Rows_ArriveInOrder_AndFlushMakesThemReadable()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        using var perf = new PerfLog(_dir, clock, enabled: true);
        for (var i = 0; i < 500; i++)
        {
            perf.Record("op", i.ToString(System.Globalization.CultureInfo.InvariantCulture), i);
        }

        Assert.True(perf.Flush(FlushTimeout));
        // 書き手がファイルを開いたまま (Dispose 前) でも、書き込みの共有を許せば読める
        var lines = Lines("20261108");
        Assert.Equal("time,op,key,ms", lines[0]);
        Assert.Equal(Enumerable.Range(0, 500).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            lines.Skip(1).Select(l => l.Split(',')[2]));
    }

    [Fact]
    public void DayRollover_StartsANewFileWithItsOwnHeader()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 23, 59, 59));
        var perf = new PerfLog(_dir, clock, enabled: true);
        perf.Record("a", null, 1);
        clock.Advance(TimeSpan.FromSeconds(2));
        perf.Record("b", null, 2);
        perf.Dispose();

        Assert.Equal(new[] { "time,op,key,ms", "23:59:59.000,a,,1.0" }, Lines("20261108"));
        Assert.Equal(new[] { "time,op,key,ms", "00:00:01.000,b,,2.0" }, Lines("20261109"));
    }

    [Fact]
    public void ExistingFile_GetsNoSecondHeader()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        var first = new PerfLog(_dir, clock, enabled: true);
        first.Record("a", null, 1);
        first.Dispose();
        var second = new PerfLog(_dir, clock, enabled: true);
        second.Record("b", null, 2);
        second.Dispose();

        Assert.Equal(new[] { "time,op,key,ms", "09:00:00.000,a,,1.0", "09:00:00.000,b,,2.0" }, Lines("20261108"));
    }

    [Fact]
    public void Dispose_FlushesTheLastRows_AndLaterRecordsAreDropped()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        var perf = new PerfLog(_dir, clock, enabled: true);
        for (var i = 0; i < 1000; i++)
        {
            perf.Record("op", null, i);
        }
        perf.Dispose();
        Assert.Equal(1001, Lines("20261108").Length);

        perf.Record("late", null, 1);
        perf.Dispose();
        Assert.Equal(1001, Lines("20261108").Length);
    }

    [Fact]
    public void Perf_IoFailure_DoesNotThrow()
    {
        var blocker = Path.Combine(_dir, "blocker");
        File.WriteAllText(blocker, "x");
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        var perf = new PerfLog(Path.Combine(blocker, "logs"), clock, enabled: true);

        perf.Record("nav", null, 1.0);
        perf.Measure("list", "t1").Dispose();
        Assert.True(perf.Flush(FlushTimeout));
        perf.Dispose();
    }

    [Fact]
    public void Perf_Disabled_WritesNothing()
    {
        var clock = new FakeClock(Local(2026, 11, 8, 9, 0, 0));
        var perf = new PerfLog(_dir, clock, enabled: false);

        using (perf.Measure("list", "tab1")) { }
        perf.Record("nav", null, 1.0);
        perf.Dispose();

        Assert.Empty(Directory.GetFiles(_dir));
    }
}
