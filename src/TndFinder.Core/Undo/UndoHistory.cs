namespace TndFinder.Core.Undo;

/// <summary>履歴の席の印。中身は見えない。<see cref="UndoHistory.Reserve"/> でだけ作る。</summary>
public sealed class UndoSlot
{
    internal UndoSlot(UndoHistory owner) { Owner = owner; }
    internal UndoHistory Owner { get; }

    /// <summary>入っている記録。席がまだ埋まっていなければ null。</summary>
    internal UndoRecord? Record { get; set; }

    /// <summary>埋めた、捨てた、または履歴から外れた。もう Fill / Discard できない。</summary>
    internal bool Closed { get; set; }
}

/// <summary>
/// 履歴 (新しい順に 50 件まで)。順は、利用者が操作を始めた順 (席を取った順) で、終わった順ではない (設計書 5.5)。
/// UI スレッドだけが触る。鍵もスレッドの検査も持たない。
/// </summary>
public sealed class UndoHistory
{
    public const int Capacity = 50;

    // 席を取った順 (先頭が最も古い)。埋まっていない席も入る
    private readonly List<UndoSlot> _slots = new();

    /// <summary>埋める・捨てる・指した記録を外すのあとに起きる。席を取っただけでは起きない。</summary>
    public event Action? Changed;

    /// <summary>埋まっている席のうち、席を取った順でいちばん新しい記録。</summary>
    public UndoRecord? Top
    {
        get
        {
            for (var i = _slots.Count - 1; i >= 0; i--)
            {
                if (_slots[i].Record is { } r)
                {
                    return r;
                }
            }
            return null;
        }
    }

    /// <summary>埋まっていない席が在る。</summary>
    public bool InProgress => _slots.Exists(s => s.Record is null);

    /// <summary>埋まっている席の数。</summary>
    public int Count => _slots.Count(s => s.Record is not null);

    /// <summary>履歴の先頭に席を 1 つ取る。操作を始める時に、最初の待ちの前に呼ぶ。</summary>
    public UndoSlot Reserve()
    {
        var slot = new UndoSlot(this);
        _slots.Add(slot);
        return slot;
    }

    /// <summary>席に記録か印を入れる。席が別の履歴の物、埋め済み、捨て済みなら <see cref="InvalidOperationException"/>。</summary>
    public void Fill(UndoSlot slot, UndoRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RequireOpen(slot);
        slot.Record = record;
        slot.Closed = true;
        TrimToCapacity();
        Changed?.Invoke();
    }

    /// <summary>入れる物が無いと決まった席を捨てる。席が別の履歴の物、埋め済み、捨て済みなら <see cref="InvalidOperationException"/>。</summary>
    public void Discard(UndoSlot slot)
    {
        RequireOpen(slot);
        slot.Closed = true;
        _slots.Remove(slot);
        Changed?.Invoke();
    }

    /// <summary>指した記録を外す (先頭を外すのではない)。外したら true。</summary>
    public bool Remove(Guid recordId)
    {
        var i = _slots.FindIndex(s => s.Record is { } r && r.Id == recordId);
        if (i < 0)
        {
            return false;
        }
        _slots.RemoveAt(i);
        Changed?.Invoke();
        return true;
    }

    private void RequireOpen(UndoSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (!ReferenceEquals(slot.Owner, this))
        {
            throw new InvalidOperationException("この席は、この履歴から取った物ではない。");
        }
        if (slot.Closed)
        {
            throw new InvalidOperationException("この席はもう埋めたか捨てた。");
        }
    }

    // 埋まっている席が Capacity を超えたら、いちばん古い埋まった席を外す。埋まっていない席は捨てない
    private void TrimToCapacity()
    {
        while (Count > Capacity)
        {
            _slots.RemoveAt(_slots.FindIndex(s => s.Record is not null));
        }
    }
}
