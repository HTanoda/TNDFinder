namespace TndFinder.Core.Logging;

/// <summary>
/// 「同じ区間 (エピソード) の中で 1 回だけ知らせる」ための印。<see cref="TryAnnounce"/> は、その key をまだ知らせていないときだけ true を返して覚える。
/// <see cref="Reset"/> で key の区間を終える (次の <see cref="TryAnnounce"/> がまた true)。スレッドセーフ (自前の短いロック 1 つだけ。外へ呼び出さない)。
/// </summary>
public sealed class OncePerEpisode<T> where T : notnull
{
    private readonly object _gate = new();
    private readonly HashSet<T> _announced;

    public OncePerEpisode(IEqualityComparer<T>? comparer = null)
    {
        _announced = new HashSet<T>(comparer);
    }

    /// <summary>この区間でまだ知らせていなければ true (以後は <see cref="Reset"/> まで false)。</summary>
    public bool TryAnnounce(T key)
    {
        lock (_gate)
        {
            return _announced.Add(key);
        }
    }

    /// <summary>key の区間を終える。知らせていなくても何も起きない。</summary>
    public void Reset(T key)
    {
        lock (_gate)
        {
            _announced.Remove(key);
        }
    }
}
