namespace TndFinder.Core.Tree;

/// <summary>
/// ツリーの追従で、親を読み直しても次の区切りが見つからなかった組 (親のパスと名前) の覚え (0.2.4 設計 5.1)。
/// <see cref="Window"/> の間は同じ組でもう読み直さない (無いフォルダー・届かないフォルダーのタブを表示するたびに読み直さない)。
/// 覚える組は <see cref="Capacity"/> まで (古い物から捨てる)。パスと名前の大小は区別しない。UI スレッドだけが触る。
/// </summary>
public sealed class FollowMissMemo
{
    /// <summary>同じ組で読み直さない間。</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    /// <summary>覚える組の数の上限。</summary>
    public const int Capacity = 64;

    private sealed record Entry(string Key, string Parent, DateTimeOffset At);

    /// <summary>古い順 (先頭がいちばん古い)。</summary>
    private readonly LinkedList<Entry> _order = new();

    private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="now"/> から見て、この組で見つからなかったのが <see cref="Window"/> の内か。
    /// 時計が戻った (覚えた時刻より前) なら内とみなさない (読み直さないまま止まらない)。
    /// </summary>
    public bool IsRecent(string parent, string name, DateTimeOffset now)
    {
        if (!_byKey.TryGetValue(KeyOf(parent, name), out var node))
        {
            return false;
        }
        var age = now - node.Value.At;
        return age >= TimeSpan.Zero && age < Window;
    }

    /// <summary>この組で見つからなかったことを覚える (前の覚えがあれば、時刻を替えていちばん新しい物にする)。</summary>
    public void Note(string parent, string name, DateTimeOffset now)
    {
        var key = KeyOf(parent, name);
        if (_byKey.Remove(key, out var old))
        {
            _order.Remove(old);
        }
        _byKey[key] = _order.AddLast(new Entry(key, parent, now));
        while (_order.Count > Capacity)
        {
            var oldest = _order.First!;
            _order.RemoveFirst();
            _byKey.Remove(oldest.Value.Key);
        }
    }

    /// <summary>この親の組を全部忘れる (利用者が親の行を「更新」した)。</summary>
    public void Forget(string parent)
    {
        for (var node = _order.First; node is not null;)
        {
            var next = node.Next;
            if (string.Equals(node.Value.Parent, parent, StringComparison.OrdinalIgnoreCase))
            {
                _order.Remove(node);
                _byKey.Remove(node.Value.Key);
            }
            node = next;
        }
    }

    // パスにも名前にも入らない文字で区切る
    private static string KeyOf(string parent, string name) => parent + "\0" + name;
}
