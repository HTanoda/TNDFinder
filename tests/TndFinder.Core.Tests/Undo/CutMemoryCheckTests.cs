using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

/// <summary>
/// 「元に戻す」(0.3.0) Task 13a: 一部だけ移った切り取りの覚えの確かめ (設計書 8.2。純粋な関数)。パスは架空の物。
/// </summary>
public class CutMemoryCheckTests
{
    private static readonly DateTimeOffset Created = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static ItemId Id(ulong file) => new(0x1234, file, Created);

    private static UndoRead Present(ulong file) => new(UndoReadKind.Present, false, false, 10, Created, Id(file), null);

    private static readonly CutMemory Memory = new(
        41,
        new[] { @"K:\共有\案件A\報告書.txt", @"K:\共有\案件A\見積.xlsx" },
        new[] { Id(100), Id(101) });

    [Fact]
    public void NoMemory_NoMemory()
    {
        Assert.Equal(CutMemoryVerdict.NoMemory, CutMemoryCheck.Decide(null, 41, null));
    }

    [Fact]
    public void SequenceChanged_Expired()
    {
        Assert.Equal(CutMemoryVerdict.Expired, CutMemoryCheck.Decide(Memory, 42, new[] { Present(999), Present(998) }));
    }

    [Fact]
    public void SequenceUnknown_Stop()
    {
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, null, new[] { UndoRead.Missing, UndoRead.Missing }));
    }

    /// <summary>Codex 4 U3: 今の更新番号の 0 は「読めなかった」。覚えが在れば Expired ではなく Stop。</summary>
    [Fact]
    public void SequenceZero_Stop()
    {
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 0, new[] { UndoRead.Missing, UndoRead.Missing }));
    }

    [Fact]
    public void AllMissing_Pass()
    {
        Assert.Equal(CutMemoryVerdict.Pass, CutMemoryCheck.Decide(Memory, 41, new[] { UndoRead.Missing, UndoRead.Missing }));
    }

    [Fact]
    public void OneMovedOneLeftWithTheSameId_Pass()
    {
        Assert.Equal(CutMemoryVerdict.Pass, CutMemoryCheck.Decide(Memory, 41, new[] { UndoRead.Missing, Present(101) }));
    }

    [Fact]
    public void AMovedPlaceHasADifferentObject_Stop()
    {
        // 移り終わった場所 (報告書.txt) に、ほかの人が同じ名前の別の物を作った
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 41, new[] { Present(555), Present(101) }));
    }

    [Fact]
    public void PresentWithoutAnId_Stop()
    {
        var noId = new UndoRead(UndoReadKind.Present, false, false, 10, Created, null, null);
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 41, new[] { UndoRead.Missing, noId }));
    }

    [Theory]
    [InlineData(UndoReadKind.Unreachable)]
    [InlineData(UndoReadKind.TimedOut)]
    [InlineData(UndoReadKind.PathMissing)]
    public void Unreadable_Stop(UndoReadKind kind)
    {
        var read = new UndoRead(kind, false, false, 0, default, null, null);
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 41, new[] { UndoRead.Missing, read }));
    }

    [Fact]
    public void ReadsMissing_OrCountDiffers_Stop()
    {
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 41, null));
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(Memory, 41, new[] { UndoRead.Missing }));
    }

    /// <summary>Codex 3a Q12: 元のパスが 0 個の覚えは、何も見ずに通さない。</summary>
    [Fact]
    public void EmptyMemory_Stop()
    {
        var empty = new CutMemory(41, Array.Empty<string>(), Array.Empty<ItemId>());
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(empty, 41, Array.Empty<UndoRead>()));
    }

    [Fact]
    public void MemoryListsDisagree_Stop()
    {
        var broken = Memory with { SourceIds = new[] { Id(100) } };
        Assert.Equal(CutMemoryVerdict.Stop, CutMemoryCheck.Decide(broken, 41, new[] { UndoRead.Missing, UndoRead.Missing }));
    }
}
