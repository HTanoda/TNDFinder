using TndFinder.Core.Network;
using TndFinder.Core.Tests.Time;

namespace TndFinder.Core.Tests.Network;

/// <summary>
/// テスト用のプローブ。root ごとに積んだ結果を順に返し (空なら <see cref="Default"/>)、
/// 呼ばれたパス・時刻・タイムアウトを記録する。<see cref="Gate"/> を設定すると、
/// 記録したあと Gate が完了するまで戻らない (プローブ中の割り込みを再現するため)。
/// </summary>
public sealed class FakeProbe : IPathProbe
{
    private readonly FakeClock _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<ProbeOutcome>> _queues = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProbeCall> _calls = new();

    public FakeProbe(FakeClock clock)
    {
        _clock = clock;
    }

    public ProbeOutcome Default { get; set; } = ProbeOutcome.Reachable;

    /// <summary>設定されていれば、各呼び出しはこのタスクの完了まで戻らない。</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>設定されていれば、各呼び出しはこの例外を投げる。</summary>
    public Exception? Throw { get; set; }

    public IReadOnlyList<ProbeCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.ToList();
            }
        }
    }

    public int CallsFor(string root) => Calls.Count(c => string.Equals(c.Path, root, StringComparison.OrdinalIgnoreCase));

    public void Enqueue(string root, params ProbeOutcome[] outcomes)
    {
        lock (_gate)
        {
            if (!_queues.TryGetValue(root, out var q))
            {
                q = new Queue<ProbeOutcome>();
                _queues[root] = q;
            }
            foreach (var o in outcomes)
            {
                q.Enqueue(o);
            }
        }
    }

    public async Task<ProbeResult> ProbeAsync(string path, TimeSpan timeout, CancellationToken ct)
    {
        ProbeOutcome outcome;
        TaskCompletionSource? gate;
        lock (_gate)
        {
            _calls.Add(new ProbeCall(path, _clock.UtcNow, timeout));
            outcome = _queues.TryGetValue(path, out var q) && q.Count > 0 ? q.Dequeue() : Default;
            gate = Gate;
        }

        if (gate != null)
        {
            await gate.Task.ConfigureAwait(false);
        }
        if (Throw != null)
        {
            throw Throw;
        }

        var win32 = outcome switch
        {
            ProbeOutcome.Reachable => 0,
            ProbeOutcome.Missing => 3,
            _ => 53,
        };
        return new ProbeResult(outcome, win32, TimeSpan.FromMilliseconds(1));
    }
}

public sealed record ProbeCall(string Path, DateTimeOffset At, TimeSpan Timeout);
