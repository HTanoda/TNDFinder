namespace TndFinder.Core.Tree;

/// <summary>
/// ツリーの節の「突き合わせ」の読み直し (0.2.4 設計 5.1): 列挙し直した子のパスを、今ある子のパスと突き合わせる (純粋関数)。
/// 同じパスの子は同じ節のまま残し (読み済み・展開・子孫を保つ)、無い子だけを新しく作る。
/// </summary>
public static class TreeReconcile
{
    /// <summary>
    /// <paramref name="fresh"/> の各パスについて、<paramref name="existing"/> の中の同じパスの番号を返す。無ければ -1。
    /// パスの大小は区別しない。同じパスが <paramref name="existing"/> に 2 つ以上あれば、まだ使っていない最初の物を使う (1 つの節を 2 か所に置かない)。
    /// </summary>
    public static IReadOnlyList<int> Match(IReadOnlyList<string> existing, IReadOnlyList<string> fresh)
    {
        // パスごとに、まだ使っていない番号を前から
        var free = new Dictionary<string, Queue<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < existing.Count; i++)
        {
            if (!free.TryGetValue(existing[i], out var queue))
            {
                free[existing[i]] = queue = new Queue<int>();
            }
            queue.Enqueue(i);
        }
        var result = new int[fresh.Count];
        for (var j = 0; j < fresh.Count; j++)
        {
            result[j] = free.TryGetValue(fresh[j], out var queue) && queue.Count > 0 ? queue.Dequeue() : -1;
        }
        return result;
    }
}
