using System.Diagnostics;
using System.Runtime.InteropServices;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;

namespace TndFinder.Shell;

/// <summary>
/// <c>GetFileAttributesW</c> でパスに届くかを調べる。
/// <para>
/// 呼び出しは 1 回ごとに <see cref="TaskCreationOptions.LongRunning"/> の専用スレッドで行い、呼び出し元は
/// <paramref name="timeout"/> だけ待つ。時間切れは <see cref="ProbeOutcome.Unreachable"/> (121) で返し、
/// 戻ってこない呼び出しはそのまま放置する (戻ったら結果を捨てる)。
/// </para>
/// <para>
/// 持ち札 (同時実行の枠 4) は呼び出しが本当に戻るまで握る。さらに、同じルート (<see cref="PathNormalizer.RootOf"/>)
/// への呼び出しは同時に 1 本まで: 止まった共有に問い合わせのスレッドが積み上がらないようにする。
/// 同じパスなら走っている問い合わせの結果を共有し、別のパスなら走っている問い合わせが戻るのを (締め切りまで) 待ってから自分の分を出す。
/// </para>
/// </summary>
public sealed class WindowsPathProbe : IPathProbe
{
    private const int MaxConcurrent = 4;

    private readonly SemaphoreSlim _slots = new(MaxConcurrent, MaxConcurrent);
    private readonly object _gate = new();
    private readonly Dictionary<string, InFlight> _inFlight = new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<string, ProbeResult> _query;
    private int _startedCount;

    private sealed record InFlight(string Path, Task<ProbeResult> Task);

    public WindowsPathProbe()
        : this(Query)
    {
    }

    /// <summary>テスト用: ネイティブ呼び出しを差し替える (止まる共有を決定的に再現するため)。</summary>
    internal WindowsPathProbe(Func<string, ProbeResult> query)
    {
        _query = query;
    }

    /// <summary>テスト用: これまでに出した問い合わせの数 (同時実行の枠を待っているものを含む)。</summary>
    internal int StartedCount => Volatile.Read(ref _startedCount);

    public async Task<ProbeResult> ProbeAsync(string path, TimeSpan timeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var wall = Stopwatch.StartNew();
        var target = (path ?? string.Empty).Trim();
        var key = PathNormalizer.RootOf(target) ?? target;

        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var deadline = Task.Delay(timeout, deadlineCts.Token);
        try
        {
            while (true)
            {
                Task<ProbeResult>? mine = null;
                Task<ProbeResult>? other = null;
                lock (_gate)
                {
                    if (_inFlight.TryGetValue(key, out var running))
                    {
                        if (string.Equals(running.Path, target, StringComparison.OrdinalIgnoreCase))
                        {
                            mine = running.Task;
                        }
                        else
                        {
                            other = running.Task;
                        }
                    }
                    else
                    {
                        mine = Start(key, target);
                    }
                }

                var waited = mine ?? other!;
                var done = await Task.WhenAny(waited, deadline).ConfigureAwait(false);
                if (done != waited)
                {
                    ct.ThrowIfCancellationRequested();
                    return new ProbeResult(ProbeOutcome.Unreachable, NativeMethods.ERROR_SEM_TIMEOUT, wall.Elapsed);
                }
                if (mine != null)
                {
                    return await mine.ConfigureAwait(false);
                }
                // 別パスの問い合わせが戻った。次の周で自分の分を出す (または同じパスの分に相乗りする)。
            }
        }
        finally
        {
            deadlineCts.Cancel();
        }
    }

    /// <summary>_gate を握った状態で呼ぶ。</summary>
    private Task<ProbeResult> Start(string key, string target)
    {
        Interlocked.Increment(ref _startedCount);
        var task = RunAsync(target);
        _inFlight[key] = new InFlight(target, task);
        task.ContinueWith(
            t =>
            {
                _ = t.Exception; // 観測済みにする (UnobservedTaskException を出さない)
                lock (_gate)
                {
                    if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current.Task, t))
                    {
                        _inFlight.Remove(key);
                    }
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return task;
    }

    private async Task<ProbeResult> RunAsync(string target)
    {
        await _slots.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Factory.StartNew(
                () => _query(target),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).ConfigureAwait(false);
        }
        finally
        {
            _slots.Release();
        }
    }

    private static ProbeResult Query(string target)
    {
        var sw = Stopwatch.StartNew();
        // 長いパスだけ \\?\ を付ける (LongPath。短いパスの誤りの分類は変えない)
        var attributes = NativeMethods.GetFileAttributes(LongPath.ForWin32(target));
        var error = attributes == NativeMethods.INVALID_FILE_ATTRIBUTES ? Marshal.GetLastPInvokeError() : 0;
        sw.Stop();

        if (attributes != NativeMethods.INVALID_FILE_ATTRIBUTES)
        {
            return new ProbeResult(ProbeOutcome.Reachable, 0, sw.Elapsed);
        }
        var outcome = error is NativeMethods.ERROR_FILE_NOT_FOUND or NativeMethods.ERROR_PATH_NOT_FOUND or NativeMethods.ERROR_DIRECTORY
            ? ProbeOutcome.Missing
            : ProbeOutcome.Unreachable;
        return new ProbeResult(outcome, error, sw.Elapsed);
    }
}
