namespace TndFinder.Core.Logging;

/// <summary>
/// 走っている処理の控え (feedback-3 H09 G5。WPF に依らない。App の <c>DispatcherActivity</c> が DispatcherOperation を入れる)。
/// 入れ子の処理を積み、終わった処理を外す。<see cref="Current"/> はいちばん内側の処理 (無ければ null、控えの外で親が分からなければ <see cref="Unknown"/>)。
/// <list type="bullet">
/// <item>控えは <see cref="DefaultCapacity"/> 段まで。それより深い処理は深さだけ数える (参照は持たない)。</item>
/// <item>終わった処理が控えの中にあれば、それより内側 (例外などで終わりが来なかった処理) ごと外す。外した枠は null にする (処理が握るクロージャを生かし続けない)。</item>
/// <item>控えの外の処理が終わったら、深さを 1 つ戻し、親が控えの中ならそれを、外なら <see cref="Unknown"/> を <see cref="Current"/> にする。</item>
/// <item>控えに無く深さも控えの内側の処理の終わり (付ける前から走っていた処理) は何もしない。</item>
/// </list>
/// 書くのは UI スレッドだけ。<see cref="Current"/> はどのスレッドから読んでもよい (参照を 1 つ Volatile で読む)。
/// </summary>
public sealed class OperationStack
{
    public const int DefaultCapacity = 32;

    /// <summary>控えの外の処理の中にいて、どの処理か分からない。</summary>
    public static readonly object Unknown = new();

    private readonly object?[] _ops;
    private readonly long[] _starts;
    private readonly long[] _modalAtStarts;
    private int _depth;
    private object? _current;

    public OperationStack(int capacity = DefaultCapacity)
    {
        _ops = new object?[Math.Max(1, capacity)];
        _starts = new long[_ops.Length];
        _modalAtStarts = new long[_ops.Length];
    }

    public object? Current => Volatile.Read(ref _current);

    /// <summary>今の入れ子の深さ (控えの外の分も含む)。</summary>
    public int Depth => _depth;

    public void Push(object op, long startTicks, long modalTicksAtStart)
    {
        if (_depth < _ops.Length)
        {
            _ops[_depth] = op;
            _starts[_depth] = startTicks;
            _modalAtStarts[_depth] = modalTicksAtStart;
        }
        _depth++;
        Volatile.Write(ref _current, op);
    }

    /// <summary>
    /// 処理が終わった。控えの中にあれば、始まりの時刻と、そのとき (<see cref="Push"/> に渡した) のモーダルの合計を返す (無ければ null)。
    /// 入れ子の処理はそれぞれ自分の始まりの値を持つので、外側と内側が同じモーダルを含んでも、それぞれ自分の間の分だけを引ける。
    /// </summary>
    public (long Start, long ModalAtStart)? Pop(object op)
    {
        var top = Math.Min(_depth, _ops.Length) - 1;
        for (var i = top; i >= 0; i--)
        {
            if (ReferenceEquals(_ops[i], op))
            {
                var started = (_starts[i], _modalAtStarts[i]);
                Array.Clear(_ops, i, top - i + 1);
                _depth = i;
                Volatile.Write(ref _current, i > 0 ? _ops[i - 1] : null);
                return started;
            }
        }
        if (_depth > _ops.Length)
        {
            _depth--;
            Volatile.Write(ref _current, _depth > _ops.Length ? Unknown : _ops[_depth - 1]);
        }
        return null;
    }

    /// <summary>確認用: その処理の参照を控えに持っているか。</summary>
    public bool Holds(object op) => Array.IndexOf(_ops, op) >= 0;

    public void Clear()
    {
        Array.Clear(_ops);
        _depth = 0;
        Volatile.Write(ref _current, null);
    }
}
