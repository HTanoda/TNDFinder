using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

public class UndoHistoryTests
{
    private static UndoRecord Rec(string name) =>
        new(Guid.NewGuid(), UndoKind.Rename, Array.Empty<UndoItem>(), 0, name, null);

    [Fact]
    public void Reserve_ThenFill_InStartOrder_EvenWhenFilledOutOfOrder()
    {
        var h = new UndoHistory();
        var a = h.Reserve();
        var b = h.Reserve();
        var ra = Rec("A");
        var rb = Rec("B");
        h.Fill(b, rb);
        h.Fill(a, ra);

        Assert.Same(rb, h.Top);
        Assert.True(h.Remove(rb.Id));
        Assert.Same(ra, h.Top);
    }

    [Fact]
    public void Reserve_ThenFill_InStartOrder_WhenFilledInOrder()
    {
        var h = new UndoHistory();
        var a = h.Reserve();
        var b = h.Reserve();
        var ra = Rec("A");
        var rb = Rec("B");
        h.Fill(a, ra);
        h.Fill(b, rb);

        Assert.Same(rb, h.Top);
        Assert.True(h.Remove(rb.Id));
        Assert.Same(ra, h.Top);
    }

    [Fact]
    public void InProgress_WhileAnySlotIsEmpty()
    {
        var h = new UndoHistory();
        Assert.False(h.InProgress);

        var s1 = h.Reserve();
        Assert.True(h.InProgress);
        h.Fill(s1, Rec("A"));
        Assert.False(h.InProgress);

        var s2 = h.Reserve();
        Assert.True(h.InProgress);
        h.Discard(s2);
        Assert.False(h.InProgress);
    }

    [Fact]
    public void Top_SkipsEmptySlots()
    {
        var h = new UndoHistory();
        var a = h.Reserve();
        var ra = Rec("A");
        h.Fill(a, ra);
        h.Reserve();

        Assert.Same(ra, h.Top);
        Assert.True(h.InProgress);
        Assert.Equal(1, h.Count);
    }

    [Fact]
    public void Discard_RemovesTheSlot()
    {
        var h = new UndoHistory();
        var a = h.Reserve();
        var b = h.Reserve();
        var ra = Rec("A");
        h.Fill(a, ra);
        h.Discard(b);

        Assert.False(h.InProgress);
        Assert.Same(ra, h.Top);
        Assert.Equal(1, h.Count);
    }

    [Fact]
    public void Remove_ById_LeavesNewerRecords()
    {
        var h = new UndoHistory();
        var ra = Rec("A");
        var rb = Rec("B");
        h.Fill(h.Reserve(), ra);
        h.Fill(h.Reserve(), rb);

        Assert.True(h.Remove(ra.Id));

        Assert.Same(rb, h.Top);
        Assert.Equal(1, h.Count);
        Assert.False(h.Remove(ra.Id));
    }

    [Fact]
    public void Capacity_DropsOldestFilled()
    {
        var h = new UndoHistory();
        var first = Rec("0");
        h.Fill(h.Reserve(), first);
        for (var i = 1; i <= UndoHistory.Capacity; i++)
        {
            h.Fill(h.Reserve(), Rec(i.ToString()));
        }

        Assert.Equal(50, h.Count);
        Assert.False(h.Remove(first.Id));
        Assert.Equal("50", h.Top!.FirstName);
    }

    [Fact]
    public void Capacity_NeverDropsAnEmptySlot()
    {
        var h = new UndoHistory();
        var empty = h.Reserve(); // いちばん古い席。埋まっていない
        for (var i = 0; i <= UndoHistory.Capacity; i++)
        {
            h.Fill(h.Reserve(), Rec(i.ToString()));
        }

        Assert.Equal(50, h.Count);
        Assert.True(h.InProgress);
        var late = Rec("late");
        h.Fill(empty, late); // 捨てられていなければ、あとから埋められる
        Assert.Equal(50, h.Count);
        Assert.False(h.InProgress);
    }

    [Fact]
    public void Fill_Twice_Throws()
    {
        var h = new UndoHistory();
        var s = h.Reserve();
        h.Fill(s, Rec("A"));

        Assert.Throws<InvalidOperationException>(() => h.Fill(s, Rec("B")));
    }

    [Fact]
    public void Fill_AfterDiscard_Throws()
    {
        var h = new UndoHistory();
        var s = h.Reserve();
        h.Discard(s);

        Assert.Throws<InvalidOperationException>(() => h.Fill(s, Rec("A")));
    }

    [Fact]
    public void Discard_Twice_Throws()
    {
        var h = new UndoHistory();
        var s = h.Reserve();
        h.Discard(s);

        Assert.Throws<InvalidOperationException>(() => h.Discard(s));
    }

    [Fact]
    public void SlotFromAnotherHistory_Throws()
    {
        var h = new UndoHistory();
        var other = new UndoHistory();
        var s = other.Reserve();

        Assert.Throws<InvalidOperationException>(() => h.Fill(s, Rec("A")));
        Assert.Throws<InvalidOperationException>(() => h.Discard(s));
    }

    [Fact]
    public void Changed_FiresOnFillDiscardRemove()
    {
        var h = new UndoHistory();
        var fired = 0;
        h.Changed += () => fired++;

        var s1 = h.Reserve();
        var s2 = h.Reserve();
        Assert.Equal(0, fired); // 席を取っただけでは知らせない (進行中の変化は Fill / Discard で見える)

        var r = Rec("A");
        h.Fill(s1, r);
        Assert.Equal(1, fired);
        h.Discard(s2);
        Assert.Equal(2, fired);
        Assert.False(h.Remove(Guid.NewGuid()));
        Assert.Equal(2, fired);
        Assert.True(h.Remove(r.Id));
        Assert.Equal(3, fired);
    }

    [Fact]
    public void MarkerOf_BuildsAMarkerRecord()
    {
        var m = UndoRecord.MarkerOf(MarkerReason.PermanentDelete, "報告書.txt", 3);

        Assert.Equal(UndoKind.Marker, m.Kind);
        Assert.Equal(MarkerReason.PermanentDelete, m.Marker);
        Assert.Equal("報告書.txt", m.FirstName);
        Assert.Equal(3, m.NotUndoable);
        Assert.Empty(m.Items);
        Assert.NotEqual(Guid.Empty, m.Id);
        Assert.NotEqual(m.Id, UndoRecord.MarkerOf(MarkerReason.PermanentDelete).Id);
    }
}
