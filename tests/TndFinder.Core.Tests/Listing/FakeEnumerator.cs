using System.Runtime.CompilerServices;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

/// <summary>
/// テスト用の列挙。パスごとに <see cref="Script"/> (項目列 / 途中で止める位置 / 投げる位置) を設定する。
/// 時間ではなくゲート (<see cref="TaskCompletionSource"/>) で止めるので、テストは順序を決めて進められる。
/// </summary>
public sealed class FakeEnumerator : IFolderEnumerator
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Script> _scripts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _calls = new();

    public Script For(string path)
    {
        lock (_gate)
        {
            if (!_scripts.TryGetValue(path, out var s))
            {
                s = new Script();
                _scripts[path] = s;
            }
            return s;
        }
    }

    public int CallsFor(string path)
    {
        lock (_gate)
        {
            return _calls.Count(c => string.Equals(c, path, StringComparison.OrdinalIgnoreCase));
        }
    }

    public int TotalCalls
    {
        get
        {
            lock (_gate)
            {
                return _calls.Count;
            }
        }
    }

    public async IAsyncEnumerable<ListingEntry> EnumerateAsync(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        Script s;
        lock (_gate)
        {
            _calls.Add(path);
        }
        s = For(path);

        // Cancel() の中で同期的に記録する (「キャンセルを要求されたか」をタイミングに頼らず見るため)。
        // Cancel() はゲートの WaitAsync の継続をその場で走らせ、この列挙が先に finally まで抜けて登録を外すことがある。
        // そのため finally でも IsCancellationRequested を見て記録する。
        var reg = ct.Register(() => s.CancelRequested.TrySetResult());
        try
        {
            var items = s.Items.ToList();
            for (var i = 0; i <= items.Count; i++)
            {
                if (s.ThrowAt == i && s.Throw != null)
                {
                    throw s.Throw;
                }
                if (s.Gates.TryGetValue(i, out var gate))
                {
                    s.ReachedGate(i).TrySetResult();
                    if (s.IgnoreCancellation)
                    {
                        await gate.Task.ConfigureAwait(false);
                    }
                    else
                    {
                        await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                }
                if (i == items.Count)
                {
                    break;
                }
                yield return items[i];
            }
        }
        finally
        {
            if (ct.IsCancellationRequested)
            {
                s.CancelRequested.TrySetResult();
            }
            reg.Dispose();
            s.Finished.TrySetResult();
        }
    }

    public static IReadOnlyList<ListingEntry> MakeItems(string prefix, int count) =>
        Enumerable.Range(1, count).Select(i => new ListingEntry { Name = $"{prefix}{i:D2}.txt", Size = i }).ToList();

    public sealed class Script
    {
        private readonly Dictionary<int, TaskCompletionSource> _reached = new();

        public IReadOnlyList<ListingEntry> Items { get; set; } = Array.Empty<ListingEntry>();

        /// <summary>この位置 (0 始まり。Items.Count なら最後の項目のあと) で投げる。</summary>
        public int? ThrowAt { get; set; }

        public Exception? Throw { get; set; }

        /// <summary>true ならキャンセルを無視して最後まで返す (古い回の結果を捨てる側の確認用)。</summary>
        public bool IgnoreCancellation { get; set; }

        /// <summary>位置 → ゲート。その位置の項目を返す前に、ゲートが完了するまで止まる。</summary>
        public Dictionary<int, TaskCompletionSource> Gates { get; } = new();

        public TaskCompletionSource CancelRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource HoldAt(int index)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Gates[index] = tcs;
            return tcs;
        }

        public TaskCompletionSource ReachedGate(int index)
        {
            lock (_reached)
            {
                if (!_reached.TryGetValue(index, out var tcs))
                {
                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _reached[index] = tcs;
                }
                return tcs;
            }
        }
    }
}
