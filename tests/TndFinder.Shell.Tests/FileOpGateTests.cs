using System.Diagnostics;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;

namespace TndFinder.Shell.Tests;

/// <summary>
/// R08 Task 2: 終わっていない操作の帳簿 (<see cref="FileOpGate"/>)。読みは差し替え (シェルにもファイルにも触れない)。
/// 待ちの確かめは「200 ms たっても終わっていない」→「相手を外すと 2 秒以内に終わる」の形。
/// </summary>
public sealed class FileOpGateTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(2);

    // 素直な道 (本当のパス = 書いてある綴り)、ローカル、この PC を指す名前は無し、読みの上限 300 ms
    private static FileOpGate.Probe Plain(Func<string, string?>? finalPath = null) =>
        new(finalPath ?? (p => p), _ => DriveKind.Local, new HashSet<string>(StringComparer.OrdinalIgnoreCase), TimeSpan.FromMilliseconds(300));

    private static FileOpGate.Entry Delete(FileOpGate gate, string path, Action? onCancelled = null) =>
        gate.Enter(FileOpKind.Delete, [FileOpTouch.Of(path)], onCancelled);

    private static FileOpGate.Entry Rename(FileOpGate gate, string from, string to, Action? onCancelled = null) =>
        gate.Enter(FileOpKind.Rename, [FileOpTouch.Of(from), FileOpTouch.Of(to, created: true)], onCancelled);

    private static FileOpGate.Entry Create(FileOpGate gate, string path) =>
        gate.Enter(FileOpKind.Create, [FileOpTouch.Of(path, created: true)]);

    private static FileOpGate.Entry Move(FileOpGate gate, string path) =>
        gate.Enter(FileOpKind.Move, [FileOpTouch.Of(path)]);

    private static async Task AssertStillWaiting(Task ready) =>
        Assert.NotSame(ready, await Task.WhenAny(ready, Task.Delay(Short)));

    private static async Task<bool> ReadyWithin2s(Task<bool> ready)
    {
        Assert.Same(ready, await Task.WhenAny(ready, Task.Delay(Long)));
        return await ready;
    }

    [Fact]
    public async Task Unrelated_entry_is_ready_while_the_earlier_one_is_in_flight()
    {
        var gate = new FileOpGate(Plain());
        using var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Create(gate, @"D:\別\新しいフォルダー");

        Assert.False(await ReadyWithin2s(b.Ready));
    }

    [Fact]
    public async Task Related_entry_waits_until_the_earlier_one_is_disposed()
    {
        var gate = new FileOpGate(Plain());
        var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");
        var waiting = 0;
        b.OnWaiting(() => Interlocked.Increment(ref waiting));

        await AssertStillWaiting(b.Ready);
        Assert.Equal(1, Volatile.Read(ref waiting));

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
        Assert.Equal(1, Volatile.Read(ref waiting));
    }

    [Fact]
    public async Task Three_related_entries_run_in_registration_order()
    {
        var gate = new FileOpGate(Plain());
        var a = Delete(gate, @"D:\作業\古い資料");
        var b = Rename(gate, @"D:\作業", @"D:\仕事");
        using var c = Create(gate, @"D:\作業\メモ");

        await AssertStillWaiting(b.Ready);
        await AssertStillWaiting(c.Ready);

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
        await AssertStillWaiting(c.Ready);

        b.Dispose();
        Assert.True(await ReadyWithin2s(c.Ready));
    }

    [Fact]
    public async Task A_slow_earlier_read_does_not_let_a_later_related_entry_pass()
    {
        using var releaseA = new ManualResetEventSlim();
        var aReadsDone = 0;
        var gate = new FileOpGate(Plain(p =>
        {
            if (p == @"D:\作業")
            {
                releaseA.Wait(Long);
                Interlocked.Increment(ref aReadsDone);
            }
            return p;
        }));
        var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");

        // a の読みが終わる前 (読みの上限 300 ms より短く見る)
        Assert.NotSame(b.Ready, await Task.WhenAny(b.Ready, Task.Delay(100)));
        releaseA.Set();
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref aReadsDone) == 1, Long));

        // a の読みが終わった後
        await AssertStillWaiting(b.Ready);

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
    }

    [Fact]
    public async Task A_read_that_never_returns_becomes_unknown_and_later_reads_are_skipped()
    {
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var gate = new FileOpGate(Plain(p =>
        {
            Interlocked.Increment(ref calls);
            if (p == @"D:\止まる")
            {
                release.Wait(TimeSpan.FromSeconds(30));
            }
            return p;
        }));
        var stuck = new List<FileOpGate.Entry>();
        try
        {
            for (var i = 1; i <= 5; i++)
            {
                stuck.Add(Delete(gate, $@"D:\止まる\資料_00{i}.txt"));
            }

            // 最初の Entry は、読みの上限のあと「分からない」で決まる (先は無いので、すぐ明ける)
            Assert.False(await ReadyWithin2s(stuck[0].Ready));
            Assert.True(SpinWait.SpinUntil(() => gate.StuckReadsForTest == 5, Long));
            Assert.Equal(5, Volatile.Read(ref calls));

            // 6 つ目は、綴りでは関わりが無いが、読まずに「分からない」で決まり、先の全部を待つ
            using var sixth = Create(gate, @"E:\別\メモ");
            await AssertStillWaiting(sixth.Ready);
            Assert.Equal(5, Volatile.Read(ref calls));

            foreach (var e in stuck)
            {
                e.Dispose();
            }
            Assert.True(await ReadyWithin2s(sixth.Ready));
            Assert.Equal(5, Volatile.Read(ref calls));
        }
        finally
        {
            foreach (var e in stuck)
            {
                e.Dispose();
            }
            release.Set();
        }
    }

    [Fact]
    public async Task An_entry_whose_route_an_earlier_rename_touches_becomes_unknown()
    {
        var gate = new FileOpGate(Plain());
        var a = Rename(gate, @"C:\J", @"C:\J2");
        var b = Create(gate, @"C:\J\下書き");
        using var c = Delete(gate, @"E:\実体\下書き");

        await AssertStillWaiting(c.Ready);
        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
        await AssertStillWaiting(c.Ready);

        b.Dispose();
        Assert.True(await ReadyWithin2s(c.Ready));
    }

    [Fact]
    public async Task Two_deletes_run_in_registration_order_even_when_the_first_is_waiting()
    {
        var gate = new FileOpGate(Plain());
        using var x = Move(gate, @"C:\A");
        var a = Delete(gate, @"C:\A\x");
        using var b = Delete(gate, @"D:\b");

        await AssertStillWaiting(a.Ready);
        await AssertStillWaiting(b.Ready);

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
    }

    [Fact]
    public async Task Dispose_releases_even_when_never_dispatched()
    {
        var gate = new FileOpGate(Plain());
        var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");
        a.Dispose();

        await ReadyWithin2s(b.Ready);
    }

    [Fact]
    public async Task Close_cancels_waiting_entries_once()
    {
        var gate = new FileOpGate(Plain());
        using var a = Delete(gate, @"D:\作業\古い資料");
        var cancelled = 0;
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt", () => Interlocked.Increment(ref cancelled));
        await AssertStillWaiting(b.Ready);

        gate.Close();

        Assert.True(gate.Closed);
        Assert.Equal(1, Volatile.Read(ref cancelled));
        Assert.True(b.Ready.IsCanceled);

        gate.Close();
        Assert.Equal(1, Volatile.Read(ref cancelled));

        var dispatched = false;
        Assert.False(b.TryDispatch(() =>
        {
            dispatched = true;
            return null;
        }));
        Assert.False(dispatched);
    }

    [Fact]
    public void Enter_after_close_is_cancelled_at_once()
    {
        var gate = new FileOpGate(Plain());
        gate.Close();
        var cancelled = 0;

        using var e = Delete(gate, @"D:\作業\古い資料", () => Interlocked.Increment(ref cancelled));

        Assert.Equal(1, Volatile.Read(ref cancelled));
        Assert.True(e.Ready.IsCanceled);
    }

    /// <summary>
    /// 外部の点検 (実装) の B4: 待ちが明けて、まだ渡していない Entry も、Close がその場で 1 回数える (終了時の WARN が、数えの確定を待たずに読まれないように)。
    /// そのあとの TryDispatch は false で、dispatch を呼ばない (呼ぶ側は、もう数えない)。
    /// </summary>
    [Fact]
    public async Task Close_counts_a_readied_entry_once()
    {
        var gate = new FileOpGate(Plain());
        var cancelled = 0;
        using var e = Delete(gate, @"D:\作業\古い資料", () => Interlocked.Increment(ref cancelled));
        Assert.False(await ReadyWithin2s(e.Ready));

        gate.Close();

        Assert.Equal(1, Volatile.Read(ref cancelled));
        var dispatched = false;
        Assert.False(e.TryDispatch(() =>
        {
            dispatched = true;
            return null;
        }));
        Assert.False(dispatched);
        gate.Close();
        Assert.Equal(1, Volatile.Read(ref cancelled));
    }

    /// <summary>外部の点検 (実装) の B8: 待ちが明ける前の TryDispatch は断る (先の関わりの在る操作が走っている間に、積ませない)。</summary>
    [Fact]
    public async Task TryDispatch_before_ready_is_refused()
    {
        var gate = new FileOpGate(Plain());
        var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");
        await AssertStillWaiting(b.Ready);

        var dispatched = false;
        Assert.False(b.TryDispatch(() =>
        {
            dispatched = true;
            return null;
        }));
        Assert.False(dispatched);

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
        Assert.True(b.TryDispatch(() => null));
    }

    /// <summary>外部の点検 (実装) の B2・B3: 待つ知らせの受け口が投げても、操作は止まらない (知らせは、できれば出す物)。</summary>
    [Fact]
    public async Task A_throwing_waiting_callback_does_not_fault_the_entry()
    {
        var gate = new FileOpGate(Plain());
        var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");
        b.OnWaiting(() => throw new InvalidOperationException("知らせを出せない"));
        await AssertStillWaiting(b.Ready);
        // 分かったあとに付けた受け口が投げても、呼んだ側へ出さない
        b.OnWaiting(() => throw new InvalidOperationException("知らせを出せない"));

        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
    }

    /// <summary>
    /// 通しのレビューの Important-2: 先の操作の読みが遅い (切断中の共有など) 間は、関わりの無い後の操作も、先の触る場所が決まるまで待つ。
    /// その待ちが長引いたら (0.5 秒)、待つ知らせを出す (黙って待たせない。届いた声 R08 の形)。
    /// </summary>
    [Fact]
    public async Task A_slow_earlier_read_is_announced_to_a_later_unrelated_entry()
    {
        using var release = new ManualResetEventSlim();
        var probe = new FileOpGate.Probe(
            p =>
            {
                if (string.Equals(p, @"K:\業務", StringComparison.OrdinalIgnoreCase))
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                }
                return p;
            },
            _ => DriveKind.Local, new HashSet<string>(StringComparer.OrdinalIgnoreCase), TimeSpan.FromSeconds(8));
        var gate = new FileOpGate(probe);
        try
        {
            using var a = Delete(gate, @"K:\業務\古い資料");
            using var b = Create(gate, @"D:\別\新しいフォルダー");
            var waiting = 0;
            b.OnWaiting(() => Interlocked.Increment(ref waiting));

            // 知らせは 500 ms の待ちのあとにスレッドプールで出る。混んだ CI 機では 2 s に届かなかった (2026-12-07) ので、届くのを待つ上限だけを長くする
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref waiting) == 1, TimeSpan.FromSeconds(10)));
            Assert.False(b.Ready.IsCompleted);

            release.Set();
            await ReadyWithin2s(b.Ready);
            Assert.Equal(1, Volatile.Read(ref waiting));
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>外部の点検 (実装) の B2: 触る場所の並びを読む所で投げても、帳簿に外れない Entry を残さない (残ると、あとの全部の操作がずっと待つ)。</summary>
    [Fact]
    public async Task Enter_that_throws_while_reading_touches_leaves_no_entry()
    {
        var gate = new FileOpGate(Plain());

        Assert.Throws<InvalidOperationException>(() => gate.Enter(FileOpKind.Create, new ThrowingTouches()));

        using var later = Create(gate, @"D:\別\新しいフォルダー");
        Assert.False(await ReadyWithin2s(later.Ready));
    }

    private sealed class ThrowingTouches : IReadOnlyList<FileOpTouch>
    {
        public FileOpTouch this[int index] => throw new InvalidOperationException("読めない並び");
        public int Count => 1;
        public IEnumerator<FileOpTouch> GetEnumerator() => throw new InvalidOperationException("読めない並び");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// 外部の点検 (実装) の B5: できる物の名前が、在る項目の別名 (手で付けた短い名前。「~」を含まない) なら「分からない」
    /// (その項目の操作と、同じディレクトリの項目を取り合う)。読みは、親 + 名前の本当のパスの最後の段が、名前と違うことで見分ける。
    /// </summary>
    [Fact]
    public async Task A_created_name_that_is_an_alias_of_an_existing_item_becomes_unknown()
    {
        var gate = new FileOpGate(Plain(p => string.Equals(p, @"D:\作業\ARCHIVE", StringComparison.OrdinalIgnoreCase) ? @"D:\作業\LongFolderName" : p));
        var a = Rename(gate, @"D:\作業\下書き", @"D:\作業\ARCHIVE");
        using var b = Delete(gate, @"E:\別\古い資料");   // 綴りでは a と関わりが無い

        await AssertStillWaiting(b.Ready);
        a.Dispose();
        Assert.True(await ReadyWithin2s(b.Ready));
    }

    [Fact]
    public async Task Close_racing_with_dispatch_never_runs_work_on_an_unknown_worker()
    {
        for (var round = 0; round < 100; round++)
        {
            var gate = new FileOpGate(Plain());
            var a = Delete(gate, @"D:\作業\古い資料");
            var cancelled = 0;
            using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt", () => Interlocked.Increment(ref cancelled));
            using var bWaiting = new ManualResetEventSlim();
            b.OnWaiting(bWaiting.Set);
            Assert.True(bWaiting.Wait(Long));
            a.Dispose();
            Assert.True(await ReadyWithin2s(b.Ready));

            using var closeReturned = new ManualResetEventSlim();
            var started = 0;
            var skipped = 0;
            var startedAfterClose = false;
            ShellStaWorker? worker = null;
            Task<int>? work = null;

            var closer = new Thread(() =>
            {
                gate.Close();
                closeReturned.Set();
            });
            closer.Start();
            var dispatched = b.TryDispatch(() =>
            {
                worker = new ShellStaWorker();
                work = worker.RunAsync(
                    () => 0,
                    onStarted: () =>
                    {
                        // 走り始めは、Close が戻る前でなければならない (戻ったあとに走るのは、覚えの無いスレッド)
                        startedAfterClose = closeReturned.IsSet;
                        Interlocked.Increment(ref started);
                    },
                    onSkipped: () => Interlocked.Increment(ref skipped));
                return worker;
            });
            Assert.True(closer.Join(Long));

            // 数えは、どちらの道でも 1 回だけ: 渡せなかったら帳簿の onCancelled、渡したらスレッドの onStarted / onSkipped (外部の点検 (実装) の B4)
            if (!dispatched)
            {
                Assert.Null(work);
                Assert.Equal(1, Volatile.Read(ref cancelled));
            }
            else
            {
                Assert.NotNull(work);
                await Task.WhenAny(work!, Task.Delay(Long));
                Assert.True(work!.IsCompleted, $"round {round}: the work neither ran nor was cancelled");
                Assert.Equal(1, Volatile.Read(ref started) + Volatile.Read(ref skipped));
                Assert.Equal(0, Volatile.Read(ref cancelled));
                Assert.False(startedAfterClose, $"round {round}: the work started after Close returned");
            }
            Assert.True(gate.JoinWorkers(TimeSpan.FromSeconds(3)));
            worker?.Dispose();
        }
    }

    [Fact]
    public async Task Join_shares_one_deadline_across_workers()
    {
        var gate = new FileOpGate(Plain());
        using var release = new ManualResetEventSlim();
        var entries = new[]
        {
            Create(gate, @"D:\作業\新しいフォルダー"),
            Create(gate, @"E:\作業\新しいフォルダー"),
            Create(gate, @"F:\作業\新しいフォルダー"),
        };
        var workers = new List<ShellStaWorker>();
        try
        {
            using var allStarted = new CountdownEvent(entries.Length);
            foreach (var e in entries)
            {
                Assert.False(await ReadyWithin2s(e.Ready));
                Assert.True(e.TryDispatch(() =>
                {
                    var w = new ShellStaWorker();
                    workers.Add(w);
                    _ = w.RunAsync(() =>
                    {
                        allStarted.Signal();
                        return release.Wait(Long);
                    });
                    return w;
                }));
            }
            Assert.True(allStarted.Wait(Long));

            var watch = Stopwatch.StartNew();
            var joined = gate.JoinWorkers(TimeSpan.FromMilliseconds(500));
            watch.Stop();

            Assert.False(joined);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.2), $"took {watch.Elapsed}");
        }
        finally
        {
            release.Set();
            foreach (var e in entries)
            {
                e.Dispose();
            }
            foreach (var w in workers)
            {
                w.Dispose();
            }
        }
    }

    // わざと同期で待つ (汲まれないコンテキストの上で、続きが要らないことを見るテスト。await すると、テストの続きが汲まれずに止まる)
#pragma warning disable xUnit1031
    [Fact]
    public void Release_does_not_need_the_captured_context()
    {
        var gate = new FileOpGate(Plain());
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new NoPumpContext());
        try
        {
            var a = Delete(gate, @"D:\作業\古い資料");
            using var b = Rename(gate, @"D:\作業\古い資料\a.txt", @"D:\作業\古い資料\b.txt");
            Assert.False(b.Ready.Wait(Short));

            var releaser = new Thread(a.Dispose);
            releaser.Start();
            Assert.True(releaser.Join(Long));

            Assert.True(b.Ready.Wait(Long));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
#pragma warning restore xUnit1031

    // ---- U01 (0.8.0 の試用): アドレスで割り当てた共有 (K: → \\アドレス\共有) と、ローカルの操作 ----

    // K: は割り当てたドライブで、本当のパスは \\198.51.100.7\共有\… (架空)。D: はローカル。addresses = この PC の口のアドレスを聞く口
    private static FileOpGate.Probe MappedByAddress(Func<IReadOnlyCollection<System.Net.IPAddress>?>? addresses) =>
        new(p => p.StartsWith(@"K:\", StringComparison.OrdinalIgnoreCase) ? @"\\?\UNC\198.51.100.7\共有" + p[2..] : p,
            p => p.StartsWith(@"K:\", StringComparison.OrdinalIgnoreCase) ? DriveKind.Network : DriveKind.Local,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase), TimeSpan.FromMilliseconds(300), addresses);

    [Fact]
    public async Task A_local_op_runs_beside_a_delete_on_a_share_mapped_by_an_address_that_is_not_this_pc()
    {
        var gate = new FileOpGate(MappedByAddress(() => [System.Net.IPAddress.Parse("192.0.2.20")]));
        using var a = Delete(gate, @"K:\業務\古い資料");
        using var b = Create(gate, @"D:\別\新しいフォルダー");

        Assert.False(await ReadyWithin2s(b.Ready));
    }

    [Fact]
    public async Task An_op_on_a_share_mapped_by_an_address_runs_beside_a_local_delete()
    {
        var gate = new FileOpGate(MappedByAddress(() => [System.Net.IPAddress.Parse("192.0.2.20")]));
        using var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"K:\業務\メモ.txt", @"K:\業務\メモ2.txt");

        Assert.False(await ReadyWithin2s(b.Ready));
    }

    /// <summary>この PC の口のアドレスは、比べる時に聞く (起動のあとに付いたアドレスを拾う。外部の点検 (実装) の B5)。</summary>
    [Fact]
    public async Task This_pcs_addresses_are_asked_at_compare_time()
    {
        var mine = new List<System.Net.IPAddress> { System.Net.IPAddress.Parse("192.0.2.20") };
        var asks = 0;
        var gate = new FileOpGate(MappedByAddress(() =>
        {
            Interlocked.Increment(ref asks);
            lock (mine)
            {
                return mine.ToArray();
            }
        }));
        using var a = Delete(gate, @"K:\業務\古い資料");
        using (var b = Create(gate, @"D:\別\新しいフォルダー"))
        {
            Assert.False(await ReadyWithin2s(b.Ready));
        }

        lock (mine)
        {
            mine.Add(System.Net.IPAddress.Parse("198.51.100.7")); // あとから、共有のアドレスが、この PC の口に付いた
        }
        using var c = Create(gate, @"D:\別\もう1つ");
        await AssertStillWaiting(c.Ready);
        Assert.True(Volatile.Read(ref asks) >= 2);
    }

    /// <summary>聞けなかった (口が無い・null・投げた) ときは、今までどおり、アドレスのサーバーを、この PC かもしれないと見る (待つ)。</summary>
    [Fact]
    public async Task Unknown_addresses_keep_the_local_op_waiting()
    {
        foreach (var addresses in new Func<IReadOnlyCollection<System.Net.IPAddress>?>?[]
                 { null, () => null, () => Array.Empty<System.Net.IPAddress>(), () => throw new InvalidOperationException("聞けない") })
        {
            var gate = new FileOpGate(MappedByAddress(addresses));
            var a = Delete(gate, @"K:\業務\古い資料");
            using var b = Create(gate, @"D:\別\新しいフォルダー");

            await AssertStillWaiting(b.Ready);
            a.Dispose();
            Assert.True(await ReadyWithin2s(b.Ready));
        }
    }

    /// <summary>外部の点検 (U01) の 5: 先の名前の変更がアドレスの共有の上なら、道を触るかの比べ (MutatesRouteOf) にもアドレスが渡り、後のローカルの操作は待たない。</summary>
    [Fact]
    public async Task A_local_op_runs_beside_a_rename_on_a_share_mapped_by_an_address()
    {
        var gate = new FileOpGate(MappedByAddress(() => [System.Net.IPAddress.Parse("192.0.2.20")]));
        using var a = Rename(gate, @"K:\業務\候補", @"K:\業務\J");
        using var b = Create(gate, @"D:\作業\J\下書き");

        Assert.False(await ReadyWithin2s(b.Ready));
    }

    /// <summary>通しのレビュー (U01) の 2: 既定の読みは、この PC の口のアドレスを聞く (抜けると、アドレスの共有が、また、いつも待つ)。OS の表を読むだけ。</summary>
    [Fact]
    public void The_default_probe_asks_this_pcs_addresses()
    {
        var addresses = FileOpGate.Probe.Default.SelfAddresses?.Invoke();

        Assert.NotNull(addresses);
        Assert.Contains(addresses!, System.Net.IPAddress.IsLoopback);
    }

    /// <summary>外部の点検 (U01) の 2: ローカルどうしの比べでは、アドレスを聞かない。</summary>
    [Fact]
    public async Task Local_ops_do_not_ask_for_addresses()
    {
        var asks = 0;
        var gate = new FileOpGate(MappedByAddress(() =>
        {
            Interlocked.Increment(ref asks);
            return [System.Net.IPAddress.Parse("192.0.2.20")];
        }));
        using var a = Delete(gate, @"D:\作業\古い資料");
        using var b = Rename(gate, @"E:\別\a.txt", @"E:\別\b.txt");

        Assert.False(await ReadyWithin2s(b.Ready));
        Assert.Equal(0, Volatile.Read(ref asks));
    }

    /// <summary>外部の点検 (U01) の 2: 聞く口が戻らないときは、読みの上限で「聞けなかった」と決め (待つ向き)、後ろを止めない。</summary>
    [Fact]
    public async Task A_stuck_address_ask_is_given_up_at_the_read_limit()
    {
        using var release = new ManualResetEventSlim();
        try
        {
            var gate = new FileOpGate(MappedByAddress(() =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return [System.Net.IPAddress.Parse("192.0.2.20")];
            }));
            var a = Delete(gate, @"K:\業務\古い資料");
            Assert.False(await ReadyWithin2s(a.Ready)); // a の触る場所が決まってから b を出す (b の待つ知らせが、a を待つ相手に数えた時の物だけになる)
            using var b = Create(gate, @"D:\別\新しいフォルダー");
            using var waiting = new ManualResetEventSlim();
            b.OnWaiting(waiting.Set);

            // 上限 (300 ms) で聞けなかったと決め、a を待つ相手に数えた (待つ向き)。聞く口は、まだ戻っていない
            Assert.True(waiting.Wait(Long));
            Assert.False(b.Ready.IsCompleted);
            a.Dispose();
            Assert.True(await ReadyWithin2s(b.Ready));
            Assert.False(release.IsSet);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>外部の点検 (U01) の 2 回目の 2: 先の操作が無いときは、アドレスを聞かない (比べる相手が無い)。</summary>
    [Fact]
    public async Task A_lone_share_op_does_not_ask_for_addresses()
    {
        var asks = 0;
        var gate = new FileOpGate(MappedByAddress(() =>
        {
            Interlocked.Increment(ref asks);
            return [System.Net.IPAddress.Parse("192.0.2.20")];
        }));
        using var a = Delete(gate, @"K:\業務\古い資料");

        Assert.False(await ReadyWithin2s(a.Ready));
        Assert.Equal(0, Volatile.Read(ref asks));
    }

    /// <summary>外部の点検 (U01) の 2 回目の 3: 戻らない問い合わせは数え、上限を超えたら、もう聞かない (スレッドを積み増さない。待つ向き)。</summary>
    [Fact]
    public async Task Stuck_address_asks_are_capped()
    {
        using var release = new ManualResetEventSlim();
        var asks = 0;
        try
        {
            var gate = new FileOpGate(MappedByAddress(() =>
            {
                Interlocked.Increment(ref asks);
                release.Wait(TimeSpan.FromSeconds(30));
                return [System.Net.IPAddress.Parse("192.0.2.20")];
            }));
            using var a = Delete(gate, @"K:\業務\古い資料");
            var later = new List<FileOpGate.Entry>();
            var waitings = 0;
            for (var i = 0; i < 10; i++)
            {
                var e = Create(gate, $@"D:\別\新しいフォルダー{i}");
                e.OnWaiting(() => Interlocked.Increment(ref waitings));
                later.Add(e);
            }

            // 上限が無ければ、10 個が 1 つずつ (読みの上限 300 ms ごとに) 聞き、3 秒ほどで 11 回を超える。上限が在れば、5 秒たっても MaxStuckReads + 1 回まで
            Assert.False(SpinWait.SpinUntil(() => Volatile.Read(ref asks) > FileOpGate.MaxStuckReads + 1, TimeSpan.FromSeconds(5)));
            Assert.Equal(FileOpGate.MaxStuckReads + 1, Volatile.Read(ref asks));
            // どれも、聞けなかったと決めて a を待つ (関わりが無いとは決めない)
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref waitings) == 10, TimeSpan.FromSeconds(5)));
            Assert.True(later.All(e => !e.Ready.IsCompleted));
            // a を外すと、どれも「待った」(true) で明ける (聞く口は、まだ止まったまま)
            a.Dispose();
            foreach (var e in later)
            {
                Assert.True(await ReadyWithin2s(e.Ready));
                e.Dispose();
            }
            Assert.False(release.IsSet);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>投げられた続きを汲まないコンテキスト (止まった UI スレッドの代わり)。</summary>
    private sealed class NoPumpContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
        }
    }
}
