using System.Diagnostics;
using TndFinder.Core.Network;
using Xunit.Abstractions;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 時間を測るテストは他のクラスと並行させない (同期的なシェル呼び出しのテストがスレッドプールを塞ぐと、
/// Task.Delay の継続が遅れて計測が 500 ms ほど伸びることを確認した)。
/// </summary>
[CollectionDefinition(nameof(TimingCollection), DisableParallelization = true)]
public sealed class TimingCollection
{
}

[Collection(nameof(TimingCollection))]
public sealed class WindowsPathProbeTests : IDisposable
{
    private readonly string _root;
    private readonly ITestOutputHelper _output;

    public WindowsPathProbeTests(ITestOutputHelper output)
    {
        _output = output;
        _root = Path.Combine(Path.GetTempPath(), "tndfinder-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Probe_ExistingDir_Reachable()
    {
        var probe = new WindowsPathProbe();

        var result = await probe.ProbeAsync(_root, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(ProbeOutcome.Reachable, result.Outcome);
        Assert.Equal(0, result.Win32Error);
    }

    [Fact]
    public async Task Probe_MissingDir_Missing_Code3Or2()
    {
        var probe = new WindowsPathProbe();
        var missing = Path.Combine(_root, "no-such", "deeper");

        var result = await probe.ProbeAsync(missing, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(ProbeOutcome.Missing, result.Outcome);
        Assert.Contains(result.Win32Error, new[] { 2, 3 });
    }

    [Fact]
    public async Task Probe_DirLongerThanMaxPath_Reachable()
    {
        var deep = _root;
        while (deep.Length <= 300)
        {
            deep = Path.Combine(deep, new string('p', 60));
        }
        Directory.CreateDirectory(deep);
        var probe = new WindowsPathProbe();

        var result = await probe.ProbeAsync(deep, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(ProbeOutcome.Reachable, result.Outcome);
    }

    [Fact]
    public async Task Probe_MissingDirLongerThanMaxPath_Missing_Code3Or2()
    {
        // 長いパスでも「無い」は Missing のまま (接頭辞で誤りの分類を変えない)
        var deep = _root;
        while (deep.Length <= 300)
        {
            deep = Path.Combine(deep, new string('q', 60));
        }
        var probe = new WindowsPathProbe();

        var result = await probe.ProbeAsync(deep, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(ProbeOutcome.Missing, result.Outcome);
        Assert.Contains(result.Win32Error, new[] { 2, 3 });
    }

    [Fact]
    public async Task Probe_BadUncHost_Unreachable()
    {
        var probe = new WindowsPathProbe();
        var timeout = TimeSpan.FromSeconds(1);
        var sw = Stopwatch.StartNew();

        var result = await probe.ProbeAsync(@"\\192.0.2.1\x", timeout, CancellationToken.None);

        sw.Stop();
        _output.WriteLine($"outcome={result.Outcome} code={result.Win32Error} elapsed={result.Elapsed.TotalMilliseconds:F0}ms wall={sw.Elapsed.TotalMilliseconds:F0}ms");
        Assert.NotEqual(ProbeOutcome.Reachable, result.Outcome);
        Assert.True(sw.Elapsed <= timeout + TimeSpan.FromMilliseconds(500), $"wall {sw.Elapsed}");
    }

    [Fact]
    public async Task Probe_BadUncHost_ConcurrentCallsSameRoot_AllReturnWithinTimeout()
    {
        var probe = new WindowsPathProbe();
        var timeout = TimeSpan.FromSeconds(1);
        var sw = Stopwatch.StartNew();

        var tasks = Enumerable.Range(0, 8)
            .Select(i => probe.ProbeAsync(@"\\192.0.2.1\x\sub" + i, timeout, CancellationToken.None))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        sw.Stop();
        _output.WriteLine($"wall={sw.Elapsed.TotalMilliseconds:F0}ms outcomes={string.Join(",", results.Select(r => r.Outcome + ":" + r.Win32Error))}");
        Assert.All(results, r => Assert.NotEqual(ProbeOutcome.Reachable, r.Outcome));
        Assert.True(sw.Elapsed <= timeout + TimeSpan.FromMilliseconds(500), $"wall {sw.Elapsed}");
        // 止まった共有には問い合わせを 1 本しか出さない (スレッドを積み上げない)。
        // 1 本目が timeout 内に戻った環境 (即時エラー) では、同じルートに順に出し直すので 1 本より多くてよい。
        if (results.All(r => r.Win32Error == 121))
        {
            Assert.Equal(1, probe.StartedCount);
        }
    }

    /// <summary>止まる共有の代わり: gate が開くまで戻らない問い合わせ。呼ばれた回数とパスを控えるだけ (主張はフックの外)。</summary>
    private sealed class HangingQuery : IDisposable
    {
        private readonly ManualResetEventSlim _gate = new(false);
        private int _calls;

        public System.Collections.Concurrent.ConcurrentQueue<string> Paths { get; } = new();
        public int Calls => Volatile.Read(ref _calls);
        public ProbeOutcome AfterRelease { get; set; } = ProbeOutcome.Reachable;

        public ProbeResult Invoke(string path)
        {
            Interlocked.Increment(ref _calls);
            Paths.Enqueue(path);
            _gate.Wait(TimeSpan.FromSeconds(30));
            return new ProbeResult(AfterRelease, 0, TimeSpan.Zero);
        }

        public void Release() => _gate.Set();

        public void Dispose()
        {
            _gate.Set();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan limit)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.Elapsed < limit)
        {
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Probe_HungShare_DifferentPathsSameRoot_OneNativeCall_AllTimeOut()
    {
        using var query = new HangingQuery();
        var probe = new WindowsPathProbe(query.Invoke);
        var timeout = TimeSpan.FromMilliseconds(300);
        var sw = Stopwatch.StartNew();

        var results = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(i => probe.ProbeAsync(@"\\srv\share\a" + i, timeout, CancellationToken.None)));

        sw.Stop();
        Assert.All(results, r => Assert.Equal(new { O = ProbeOutcome.Unreachable, E = 121 }, new { O = r.Outcome, E = r.Win32Error }));
        Assert.True(sw.Elapsed <= timeout + TimeSpan.FromMilliseconds(500), $"wall {sw.Elapsed}");
        Assert.Equal(1, query.Calls);

        // 戻ったら、同じルートへ次の問い合わせを出せる (走っている別パスの分が戻るのを待ってから自分の分を出す)。
        query.Release();
        var after = await probe.ProbeAsync(@"\\SRV\Share\c", TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(ProbeOutcome.Reachable, after.Outcome);
        Assert.Contains(@"\\SRV\Share\c", query.Paths);
    }

    [Fact]
    public async Task Probe_HungShare_SamePathConcurrent_SharesOneNativeCall()
    {
        using var query = new HangingQuery();
        var probe = new WindowsPathProbe(query.Invoke);

        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => probe.ProbeAsync(@"K:\data", TimeSpan.FromMilliseconds(300), CancellationToken.None)));

        Assert.All(results, r => Assert.Equal(ProbeOutcome.Unreachable, r.Outcome));
        Assert.Equal(1, query.Calls);
        Assert.Equal(1, probe.StartedCount);
    }

    [Fact]
    public async Task Probe_FiveHungRoots_FifthWaitsForSlot_ButCallerStillReturnsOnTime()
    {
        using var query = new HangingQuery();
        var probe = new WindowsPathProbe(query.Invoke);
        var timeout = TimeSpan.FromMilliseconds(300);
        var sw = Stopwatch.StartNew();

        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(i => probe.ProbeAsync(@"\\srv" + i + @"\share", timeout, CancellationToken.None)));

        sw.Stop();
        Assert.All(results, r => Assert.Equal(121, r.Win32Error));
        Assert.True(sw.Elapsed <= timeout + TimeSpan.FromMilliseconds(500), $"wall {sw.Elapsed}");
        Assert.Equal(4, query.Calls); // 枠 4。5 本目は枠待ち (スレッドを作っていない)
        Assert.Equal(5, probe.StartedCount);

        query.Release();
        await WaitUntilAsync(() => query.Calls == 5, TimeSpan.FromSeconds(5));
        Assert.Equal(5, query.Calls); // 枠が空いたら 5 本目が出る
    }

    [Fact]
    public async Task Probe_CancelledToken_ThrowsOperationCanceled()
    {
        var probe = new WindowsPathProbe();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => probe.ProbeAsync(@"\\192.0.2.1\x", TimeSpan.FromSeconds(5), cts.Token));
    }
}
