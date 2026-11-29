using System.ComponentModel;
using System.Diagnostics;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Network;
using TndFinder.Core.Settings;
using TndFinder.Core.Tests.Network;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Listing;

public sealed class FolderListingServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 9, 0, 0, TimeSpan.Zero);

    private const string DisconnectedK = "K: が切断されています。接続が戻ると自動で再読み込みします";

    private readonly FakeClock _clock = new(T0);
    private readonly FakeProbe _probe;
    private readonly FakeEnumerator _enum = new();
    private readonly FakeCache _cache = new();
    private readonly DriveHealthMonitor _drives;
    private readonly Recorder _events = new();
    private FolderListingService? _service;

    public FolderListingServiceTests()
    {
        _probe = new FakeProbe(_clock);
        _drives = new DriveHealthMonitor(_probe, _clock, IsNetwork, new NetworkSettings());
    }

    public void Dispose()
    {
        _service?.Dispose();
        _drives.Dispose();
    }

    private static bool IsNetwork(string root) =>
        root.StartsWith(@"\\", StringComparison.Ordinal) || string.Equals(root, @"K:\", StringComparison.OrdinalIgnoreCase);

    // 既定の firstBatchDelay は長く取る (速い列挙は必ず 1 回の Live で出る)。増分を見るテストだけ短くする。
    private FolderListingService Create(TimeSpan? firstBatchDelay = null, TimeSpan? batchInterval = null, PerfLog? perfLog = null)
    {
        var perf = perfLog ?? new PerfLog(Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf"), _clock, enabled: false);
        _service = new FolderListingService(
            _enum, _cache, _drives, _clock, perf,
            firstBatchDelay ?? TimeSpan.FromSeconds(10),
            batchInterval ?? TimeSpan.FromMilliseconds(20));
        _service.Updated += _events.On;
        return _service;
    }

    private static TabModel Tab(string path) => new() { Id = Guid.NewGuid(), IntendedPath = path };

    private static List<string> Names(IEnumerable<ListingEntry> items) => items.Select(i => i.Name).ToList();

    [Fact]
    public async Task Activate_WithCache_EmitsStaleImmediately_ThenLive()
    {
        var svc = Create();
        var tab = Tab(@"C:\data");
        var cachedAt = T0 - TimeSpan.FromDays(1);
        // 綴り違い (大小・区切り・末尾の \) でも同じパスなら当たり。
        _cache.Seed(tab.Id, "c:/DATA/", cachedAt, FakeEnumerator.MakeItems("old", 3), truncated: true);
        var script = _enum.For(@"C:\data");
        script.Items = FakeEnumerator.MakeItems("new", 5);
        var hold = script.HoldAt(0);

        svc.Activate(tab);

        // 列挙を止めている間に、キャッシュがもう出ている (Activate の中で同期的に)。
        var first = Assert.Single(_events.For(tab.Id));
        Assert.Equal(ListingStatus.Stale, first.Status);
        Assert.Equal(Names(FakeEnumerator.MakeItems("old", 3)), Names(first.Items));
        Assert.Equal(cachedAt, first.CapturedAt);
        Assert.True(first.Truncated);
        Assert.Same(first, svc.Current(tab.Id));

        hold.SetResult();
        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);

        Assert.Equal(new[] { ListingStatus.Stale, ListingStatus.Live }, _events.For(tab.Id).Select(l => l.Status));
        Assert.Equal(Names(FakeEnumerator.MakeItems("new", 5)), Names(live.Items));
        Assert.Equal(T0, live.CapturedAt);
        Assert.False(live.Truncated);
        Assert.Equal(1, _cache.PutCount);
        Assert.Equal(5, _cache.Get(tab.Id)!.Value.Items.Count);
        Assert.Equal(@"C:\data", _cache.Get(tab.Id)!.Value.Path);
        Assert.Same(live, svc.Current(tab.Id));
    }

    [Fact]
    public async Task Activate_CacheForDifferentPath_IsMiss()
    {
        var svc = Create();
        var tab = Tab(@"C:\now");
        _cache.Seed(tab.Id, @"C:\before", T0 - TimeSpan.FromDays(1), FakeEnumerator.MakeItems("old", 3));
        var script = _enum.For(@"C:\now");
        script.Items = FakeEnumerator.MakeItems("new", 2);
        var hold = script.HoldAt(0);

        svc.Activate(tab);

        // 前のフォルダの一覧を Stale で見せない。
        var first = Assert.Single(_events.For(tab.Id));
        Assert.Equal(ListingStatus.Loading, first.Status);
        Assert.Empty(first.Items);

        hold.SetResult();
        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);
        Assert.Equal(Names(FakeEnumerator.MakeItems("new", 2)), Names(live.Items));
        Assert.Equal(@"C:\now", _cache.Get(tab.Id)!.Value.Path);
    }

    [Fact]
    public async Task Activate_LegacyCacheWithoutPath_IsMiss()
    {
        var svc = Create();
        var tab = Tab(@"C:\now");
        _cache.Seed(tab.Id, "", T0 - TimeSpan.FromDays(1), FakeEnumerator.MakeItems("old", 3));
        _enum.For(@"C:\now").Items = FakeEnumerator.MakeItems("new", 2);

        svc.Activate(tab);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);

        Assert.Equal(ListingStatus.Loading, _events.For(tab.Id)[0].Status);
    }

    [Fact]
    public async Task Activate_PerfKey_NeverContainsShareName()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var perf = new PerfLog(dir, _clock, enabled: true);
            var svc = Create(perfLog: perf);
            var unc = Tab(@"\\192.0.2.10\share\dept");
            var k = Tab(@"K:\work");
            _enum.For(@"\\192.0.2.10\share\dept").Items = FakeEnumerator.MakeItems("u", 1);
            _enum.For(@"K:\work").Items = FakeEnumerator.MakeItems("k", 1);

            svc.Activate(unc);
            await _events.WaitFor(unc.Id, l => l.Status == ListingStatus.Live);
            svc.Activate(k);
            await _events.WaitFor(k.Id, l => l.Status == ListingStatus.Live);
            perf.Dispose();

            var rows = Directory.GetFiles(dir, "perf-*.csv").SelectMany(File.ReadAllLines).Skip(1).ToList();
            var keys = rows.Select(r => r.Split(',')[2]).ToList();
            Assert.Equal(new[] { "unc", "K:" }, keys);
            Assert.DoesNotContain(rows, r => r.Contains("192.0.2.10", StringComparison.Ordinal) || r.Contains("share", StringComparison.Ordinal));
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Activate_RecordsEnumerateStart_BeforeEnumerate_WithTheProcessClockAndKeyOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var perf = new PerfLog(dir, _clock, enabled: true);
            _service = new FolderListingService(
                _enum, _cache, _drives, _clock, perf,
                TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(20),
                sinceProcessStartMs: () => 1234.5);
            _service.Updated += _events.On;
            var tab = Tab(@"\\192.0.2.10\share\dept");
            _enum.For(@"\\192.0.2.10\share\dept").Items = FakeEnumerator.MakeItems("u", 1);

            _service.Activate(tab);
            await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);
            perf.Dispose();

            var rows = Directory.GetFiles(dir, "perf-*.csv").SelectMany(File.ReadAllLines).Skip(1).Select(r => r.Split(',')).ToList();
            Assert.Equal(new[] { PerfOps.EnumerateStart, PerfOps.Enumerate }, rows.Select(r => r[1]));
            Assert.Equal("unc", rows[0][2]);
            Assert.Equal("1234.5", rows[0][3]);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Activate_NoProcessClock_WritesNoEnumerateStart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var perf = new PerfLog(dir, _clock, enabled: true);
            var svc = Create(perfLog: perf);
            var tab = Tab(@"K:\work");
            _enum.For(@"K:\work").Items = FakeEnumerator.MakeItems("k", 1);

            svc.Activate(tab);
            await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);
            perf.Dispose();

            var ops = Directory.GetFiles(dir, "perf-*.csv").SelectMany(File.ReadAllLines).Skip(1).Select(r => r.Split(',')[1]).ToList();
            Assert.Equal(new[] { PerfOps.Enumerate }, ops);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Activate_NoCache_EmitsLoadingThenLive()
    {
        var svc = Create();
        var tab = Tab(@"C:\data");
        _enum.For(@"C:\data").Items = FakeEnumerator.MakeItems("f", 5);

        svc.Activate(tab);
        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);

        var all = _events.For(tab.Id);
        Assert.Equal(new[] { ListingStatus.Loading, ListingStatus.Live }, all.Select(l => l.Status));
        Assert.Empty(all[0].Items);
        Assert.Null(all[0].CapturedAt);
        Assert.Equal(5, live.Items.Count);
        Assert.Equal(1, _cache.PutCount);
    }

    [Fact]
    public async Task Activate_RootDisconnected_EmitsDisconnected_NoEnumeration()
    {
        var svc = Create();
        _drives.Track(@"K:\");
        _drives.ReportFailure(@"K:\", 64);
        Assert.Equal(DriveState.Disconnected, _drives.StateOf(@"K:\"));

        var tab = Tab(@"K:\work\proj");
        _cache.Seed(tab.Id, @"K:\work\proj", T0 - TimeSpan.FromHours(1), FakeEnumerator.MakeItems("old", 3));

        svc.Activate(tab);
        var disc = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Disconnected);

        Assert.Equal(new[] { ListingStatus.Stale, ListingStatus.Disconnected }, _events.For(tab.Id).Select(l => l.Status));
        Assert.Equal(3, disc.Items.Count);
        Assert.Equal(DisconnectedK, disc.Message);
        Assert.Equal(0, _enum.TotalCalls);
        Assert.Equal(@"K:\work\proj", tab.IntendedPath);
    }

    [Fact]
    public async Task Activate_SlowEnumeration_EmitsIncrementalBatches()
    {
        var svc = Create(firstBatchDelay: TimeSpan.FromMilliseconds(20), batchInterval: TimeSpan.FromMilliseconds(20));
        var tab = Tab(@"C:\big");
        var script = _enum.For(@"C:\big");
        script.Items = FakeEnumerator.MakeItems("f", 10);
        var hold3 = script.HoldAt(3);
        var hold6 = script.HoldAt(6);

        svc.Activate(tab);

        await script.ReachedGate(3).Task.WaitAsync(Timeout);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Loading && l.Items.Count == 3);
        hold3.SetResult();

        await script.ReachedGate(6).Task.WaitAsync(Timeout);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Loading && l.Items.Count == 6);
        hold6.SetResult();

        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);

        var all = _events.For(tab.Id);
        Assert.True(all.Count(l => l.Status == ListingStatus.Loading && l.Items.Count > 0) >= 2);
        Assert.Equal(ListingStatus.Live, all[^1].Status);
        Assert.Equal(Names(FakeEnumerator.MakeItems("f", 10)), Names(live.Items));

        // 途中の一覧は増えるだけで、いつも最終の一覧の先頭部分。
        var counts = all.Select(l => l.Items.Count).ToList();
        Assert.Equal(counts.OrderBy(c => c), counts);
        foreach (var l in all)
        {
            Assert.Equal(Names(live.Items.Take(l.Items.Count)), Names(l.Items));
        }
        Assert.Equal(1, _cache.PutCount);
    }

    [Fact]
    public async Task Activate_DisconnectMidEnumeration_KeepsItemsAndPath()
    {
        var svc = Create();
        var tab = Tab(@"K:\work\proj");
        var script = _enum.For(@"K:\work\proj");
        script.Items = FakeEnumerator.MakeItems("f", 10);
        script.ThrowAt = 4; // 5 件目
        script.Throw = new Win32Exception(64);

        svc.Activate(tab);
        var disc = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Disconnected);

        Assert.Equal(Names(FakeEnumerator.MakeItems("f", 4)), Names(disc.Items));
        Assert.Equal(DisconnectedK, disc.Message);
        Assert.Equal(@"K:\work\proj", disc.Path);
        Assert.Equal(@"K:\work\proj", tab.IntendedPath);
        await WaitForDriveState(@"K:\", DriveState.Disconnected);
        Assert.Equal(DriveState.Disconnected, _drives.StateOf(@"K:\"));
        Assert.Equal(0, _cache.PutCount);
        Assert.Same(disc, svc.Current(tab.Id));
    }

    [Fact]
    public async Task Activate_IOExceptionDisconnectOnUnc_LabelsShare()
    {
        var svc = Create();
        var tab = Tab(@"\\192.0.2.10\share\dept");
        var script = _enum.For(@"\\192.0.2.10\share\dept");
        script.Items = FakeEnumerator.MakeItems("f", 3);
        script.ThrowAt = 0;
        script.Throw = new IOException("net gone", unchecked((int)0x80070035)); // 53 ERROR_BAD_NETPATH

        svc.Activate(tab);
        var disc = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Disconnected);

        Assert.Equal(@"\\192.0.2.10\share が切断されています。接続が戻ると自動で再読み込みします", disc.Message);
        Assert.Empty(disc.Items);
        await WaitForDriveState(@"\\192.0.2.10\share", DriveState.Disconnected);
        Assert.Equal(DriveState.Disconnected, _drives.StateOf(@"\\192.0.2.10\share"));
        Assert.Equal(@"\\192.0.2.10\share\dept", tab.IntendedPath);
    }

    [Fact]
    public async Task Activate_NotFound_StatusNotFound_PathUnchanged()
    {
        var svc = Create();
        var tab = Tab(@"C:\gone\away");
        var script = _enum.For(@"C:\gone\away");
        script.ThrowAt = 0;
        script.Throw = new Win32Exception(3);

        svc.Activate(tab);
        var nf = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.NotFound);

        Assert.Equal("このフォルダが見つかりません", nf.Message);
        Assert.Equal(@"C:\gone\away", nf.Path);
        Assert.Equal(@"C:\gone\away", tab.IntendedPath);
        Assert.Equal(DriveState.Connected, _drives.StateOf(@"C:\"));
        Assert.Equal(0, _cache.PutCount);
    }

    [Fact]
    public async Task Activate_OtherFailure_StatusErrorWithTypeNameOnly()
    {
        var svc = Create();
        var tab = Tab(@"C:\secret");
        var script = _enum.For(@"C:\secret");
        script.ThrowAt = 0;
        script.Throw = new UnauthorizedAccessException(@"Access to the path 'C:\secret' is denied.");

        svc.Activate(tab);
        var err = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Error);

        Assert.Equal("UnauthorizedAccessException", err.Message);
        Assert.Equal(5, err.ErrorCode);
        Assert.Equal(@"C:\secret", tab.IntendedPath);
    }

    [Fact]
    public async Task Activate_OtherWin32Failure_ErrorCarriesTheWin32Code()
    {
        var svc = Create();
        var tab = Tab(@"C:\locked");
        var script = _enum.For(@"C:\locked");
        script.ThrowAt = 0;
        script.Throw = new Win32Exception(5);

        svc.Activate(tab);
        var err = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Error);

        Assert.Equal(5, err.ErrorCode);
        Assert.Equal("Win32Exception", err.Message);
    }

    [Fact]
    public async Task Deactivate_CancelsEnumeration_NoLateEmission()
    {
        var svc = Create(firstBatchDelay: TimeSpan.FromMilliseconds(20), batchInterval: TimeSpan.FromMilliseconds(20));
        var tab = Tab(@"C:\slow");
        var script = _enum.For(@"C:\slow");
        script.Items = FakeEnumerator.MakeItems("f", 5);
        var hold = script.HoldAt(2);

        svc.Activate(tab);
        await script.ReachedGate(2).Task.WaitAsync(Timeout);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Loading && l.Items.Count == 2);
        var before = _events.For(tab.Id).Count;

        var sw = Stopwatch.StartNew();
        svc.Deactivate(tab.Id);
        Assert.True(script.CancelRequested.Task.IsCompleted, "Deactivate はトークンを同期的にキャンセルする");
        await script.Finished.Task.WaitAsync(Timeout);
        sw.Stop();
        // 仕様の 100 ms は UI の応答の話でテストでは測れない。ここでは「すぐ止まる」ことを CI の揺れを見込んだ 500 ms で確かめる。
        Assert.True(sw.ElapsedMilliseconds < 500, $"列挙の停止に {sw.ElapsedMilliseconds} ms");

        // 届かないことの確認なので、ここだけ一定時間待つ (batchInterval の 15 倍)。
        hold.TrySetResult();
        await Task.Delay(TimeSpan.FromMilliseconds(300));

        Assert.Equal(before, _events.For(tab.Id).Count);
        Assert.Equal(0, _cache.PutCount);
        Assert.Equal(@"C:\slow", tab.IntendedPath);
    }

    [Fact]
    public async Task Activate_Again_DropsResultsOfPreviousActivation()
    {
        var svc = Create();
        var tab = Tab(@"C:\one");
        var one = _enum.For(@"C:\one");
        one.Items = FakeEnumerator.MakeItems("one", 3);
        one.IgnoreCancellation = true;
        var holdOne = one.HoldAt(1);
        _enum.For(@"C:\two").Items = FakeEnumerator.MakeItems("two", 2);

        svc.Activate(tab);
        await one.ReachedGate(1).Task.WaitAsync(Timeout);

        tab.IntendedPath = @"C:\two";
        svc.Activate(tab);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live && l.Path == @"C:\two");
        var countAfterTwo = _events.For(tab.Id).Count;

        // 古い列挙を最後まで走らせる (キャンセルを無視する列挙でも、古い回の結果は出ない)。
        holdOne.SetResult();
        await one.Finished.Task.WaitAsync(Timeout);
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        Assert.Equal(countAfterTwo, _events.For(tab.Id).Count);
        Assert.DoesNotContain(_events.For(tab.Id), l => l.Path == @"C:\one" && l.Status == ListingStatus.Live);
        Assert.Equal(@"C:\two", svc.Current(tab.Id).Path);
        Assert.Equal(ListingStatus.Live, svc.Current(tab.Id).Status);
        Assert.Equal(1, _cache.PutCount);
    }

    [Fact]
    public async Task Reconnect_RefreshesOnlyActiveDisconnectedTabs()
    {
        var svc = Create();
        _drives.Track(@"K:\");
        _drives.ReportFailure(@"K:\", 64);

        var a = Tab(@"K:\a");
        var b = Tab(@"K:\b");
        _enum.For(@"K:\a").Items = FakeEnumerator.MakeItems("a", 2);
        _enum.For(@"K:\b").Items = FakeEnumerator.MakeItems("b", 2);

        svc.Activate(a);
        svc.Activate(b);
        await _events.WaitFor(a.Id, l => l.Status == ListingStatus.Disconnected);
        await _events.WaitFor(b.Id, l => l.Status == ListingStatus.Disconnected);
        svc.Deactivate(b.Id);
        Assert.Equal(0, _enum.TotalCalls);

        // 切断時のポーリング間隔 (10 秒) を過ぎてプローブ → Reachable → Connected。
        _clock.Advance(TimeSpan.FromSeconds(10));
        await _drives.TickAsync(CancellationToken.None);
        Assert.Equal(DriveState.Connected, _drives.StateOf(@"K:\"));

        var live = await _events.WaitFor(a.Id, l => l.Status == ListingStatus.Live);
        Assert.Equal(2, live.Items.Count);
        Assert.Equal(1, _enum.CallsFor(@"K:\a"));
        Assert.Equal(0, _enum.CallsFor(@"K:\b"));
        Assert.Equal(ListingStatus.Disconnected, svc.Current(b.Id).Status);
    }

    [Fact]
    public async Task Reconnect_RecordsDriveReconnectOnce_WithDriveLetterKey()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var perf = new PerfLog(dir, _clock, enabled: true);
            var svc = Create(perfLog: perf);
            var a = Tab(@"K:\a");
            _enum.For(@"K:\a").Items = FakeEnumerator.MakeItems("a", 2);
            _drives.Track(@"K:\");
            _drives.ReportFailure(@"K:\", 64);
            svc.Activate(a);
            await _events.WaitFor(a.Id, l => l.Status == ListingStatus.Disconnected);

            _clock.Advance(TimeSpan.FromSeconds(10));
            await _drives.TickAsync(CancellationToken.None);
            await _events.WaitFor(a.Id, l => l.Status == ListingStatus.Live);

            // 戻ったあとの 2 回目の Live (利用者の更新) は drive.reconnect に数えない
            svc.Refresh(a);
            await WaitForCount(() => _events.For(a.Id).Count(l => l.Status == ListingStatus.Live), 2);
            perf.Dispose();

            var rows = Directory.GetFiles(dir, "perf-*.csv").SelectMany(File.ReadAllLines).Skip(1).ToList();
            var reconnect = rows.Where(r => r.Split(',')[1] == PerfOps.DriveReconnect).ToList();
            var row = Assert.Single(reconnect);
            Assert.Equal("K:", row.Split(',')[2]);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task FirstConnect_WithoutPriorDisconnect_RecordsNoDriveReconnect()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tndfinder-tests-perf-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var perf = new PerfLog(dir, _clock, enabled: true);
            var svc = Create(perfLog: perf);
            var a = Tab(@"K:\a");
            _enum.For(@"K:\a").Items = FakeEnumerator.MakeItems("a", 2);
            svc.Activate(a);
            await _events.WaitFor(a.Id, l => l.Status == ListingStatus.Live);
            // Unknown → Connected (起動直後の最初のプローブ) は戻りではない
            await _drives.TickAsync(CancellationToken.None);
            Assert.Equal(DriveState.Connected, _drives.StateOf(@"K:\"));
            svc.Refresh(a);
            await WaitForCount(() => _events.For(a.Id).Count(l => l.Status == ListingStatus.Live), 2);
            perf.Dispose();

            var rows = Directory.GetFiles(dir, "perf-*.csv").SelectMany(File.ReadAllLines).Skip(1).ToList();
            Assert.DoesNotContain(rows, r => r.Split(',')[1] == PerfOps.DriveReconnect);
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// ドライブの状態が <paramref name="expected"/> になるのを待つ。切断を見つけた一覧は、先に Disconnected を発行してから
    /// <c>_drives.ReportFailure</c> で状態を書く (FolderListingService の PublishDisconnected → ReportFailure の順。意図した順序)。
    /// 発行を待った直後に状態を見ると、書く前を見ることがある。
    /// </summary>
    private async Task WaitForDriveState(string root, DriveState expected)
    {
        var sw = Stopwatch.StartNew();
        while (_drives.StateOf(root) != expected)
        {
            if (sw.Elapsed > Timeout)
            {
                throw new TimeoutException($"drive state of {root} is {_drives.StateOf(root)}, expected {expected}");
            }
            await Task.Delay(10);
        }
    }

    private static async Task WaitForCount(Func<int> count, int expected)
    {
        var sw = Stopwatch.StartNew();
        while (count() < expected)
        {
            if (sw.Elapsed > Timeout)
            {
                throw new TimeoutException($"count {count()} < {expected}");
            }
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Refresh_KeepsCurrentItemsUntilLive()
    {
        var svc = Create(firstBatchDelay: TimeSpan.FromMilliseconds(20), batchInterval: TimeSpan.FromMilliseconds(20));
        var tab = Tab(@"C:\data");
        var script = _enum.For(@"C:\data");
        script.Items = FakeEnumerator.MakeItems("f", 3);
        svc.Activate(tab);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);
        var before = _events.For(tab.Id).Count;

        script.Items = FakeEnumerator.MakeItems("g", 5);
        var hold = script.HoldAt(2);
        svc.Refresh(tab);
        await script.ReachedGate(2).Task.WaitAsync(Timeout);

        // 2 件読んだところで止めている間に、途中の一覧で置き換えない (batchInterval の 5 倍待って確かめる)。
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        Assert.Equal(before, _events.For(tab.Id).Count);
        Assert.Equal(Names(FakeEnumerator.MakeItems("f", 3)), Names(svc.Current(tab.Id).Items));
        Assert.Equal(ListingStatus.Live, svc.Current(tab.Id).Status);

        hold.SetResult();
        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live && l.Items.Count == 5);

        var after = _events.For(tab.Id).Skip(before).ToList();
        var single = Assert.Single(after);
        Assert.Same(live, single);
        Assert.Equal(2, _cache.PutCount);
    }

    [Fact]
    public async Task Activate_Fresh_SkipsCache_KeepsCurrentAsLoading_ThenSingleLive()
    {
        // 自分の操作で変わったと分かっているフォルダーを次に表示する: キャッシュの行を出さず、今の行を「読み込み中」で見せたまま読み直す
        var svc = Create(firstBatchDelay: TimeSpan.FromMilliseconds(20), batchInterval: TimeSpan.FromMilliseconds(20));
        var tab = Tab(@"C:\data");
        var script = _enum.For(@"C:\data");
        script.Items = FakeEnumerator.MakeItems("f", 3);
        svc.Activate(tab);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);
        svc.Deactivate(tab.Id);
        _cache.Seed(tab.Id, @"C:\data", T0 - TimeSpan.FromDays(1), FakeEnumerator.MakeItems("old", 2));
        var before = _events.For(tab.Id).Count;

        script.Items = FakeEnumerator.MakeItems("g", 5);
        var hold = script.HoldAt(2);
        svc.Activate(tab, fresh: true);
        await script.ReachedGate(2).Task.WaitAsync(Timeout);
        await Task.Delay(TimeSpan.FromMilliseconds(100));

        var during = _events.For(tab.Id).Skip(before).ToList();
        var first = Assert.Single(during);
        Assert.Equal(ListingStatus.Loading, first.Status);
        Assert.Equal(Names(FakeEnumerator.MakeItems("f", 3)), Names(first.Items));

        hold.SetResult();
        var live = await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live && l.Items.Count == 5);
        var after = _events.For(tab.Id).Skip(before).ToList();
        Assert.Equal(new[] { ListingStatus.Loading, ListingStatus.Live }, after.Select(l => l.Status));
        Assert.Same(live, after[^1]);
        Assert.DoesNotContain(after, l => l.Items.Any(i => i.Name.StartsWith("old", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Activate_Fresh_NothingShownYet_EmitsLoadingEmpty_ThenLive()
    {
        var svc = Create();
        var tab = Tab(@"C:\data");
        _cache.Seed(tab.Id, @"C:\data", T0 - TimeSpan.FromDays(1), FakeEnumerator.MakeItems("old", 2));
        var script = _enum.For(@"C:\data");
        script.Items = FakeEnumerator.MakeItems("n", 4);

        svc.Activate(tab, fresh: true);
        await _events.WaitFor(tab.Id, l => l.Status == ListingStatus.Live);

        var all = _events.For(tab.Id);
        Assert.Equal(new[] { ListingStatus.Loading, ListingStatus.Live }, all.Select(l => l.Status));
        Assert.Empty(all[0].Items);
        Assert.Equal(4, all[1].Items.Count);
    }

    [Fact]
    public void Current_UnknownTab_IsEmpty()
    {
        var svc = Create();
        var id = Guid.NewGuid();

        var l = svc.Current(id);

        Assert.Equal(ListingStatus.Empty, l.Status);
        Assert.Equal(id, l.TabId);
        Assert.Empty(l.Items);
    }

    /// <summary>Updated を記録し、条件に合う発行を TaskCompletionSource で待てるようにする。</summary>
    private sealed class Recorder
    {
        private readonly object _gate = new();
        private readonly List<TabListing> _all = new();
        private readonly List<(Guid Tab, Func<TabListing, bool> Match, TaskCompletionSource<TabListing> Tcs)> _waiters = new();

        public void On(TabListing l)
        {
            lock (_gate)
            {
                _all.Add(l);
                for (var i = _waiters.Count - 1; i >= 0; i--)
                {
                    var w = _waiters[i];
                    if (w.Tab == l.TabId && w.Match(l))
                    {
                        w.Tcs.TrySetResult(l);
                        _waiters.RemoveAt(i);
                    }
                }
            }
        }

        public List<TabListing> For(Guid tab)
        {
            lock (_gate)
            {
                return _all.Where(l => l.TabId == tab).ToList();
            }
        }

        /// <summary>すでに記録した発行も含めて、条件に合う最初の発行を待つ。</summary>
        public Task<TabListing> WaitFor(Guid tab, Func<TabListing, bool> match)
        {
            lock (_gate)
            {
                var hit = _all.FirstOrDefault(l => l.TabId == tab && match(l));
                if (hit != null)
                {
                    return Task.FromResult(hit);
                }
                var tcs = new TaskCompletionSource<TabListing>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((tab, match, tcs));
                return tcs.Task.WaitAsync(Timeout);
            }
        }
    }
}
