using TndFinder.Core.Clipboard;

namespace TndFinder.Core.Tests.Clipboard;

/// <summary>
/// 切り取りを薄く表示する (N01) Task 1: 印の判定の表 (設計書 4.2。純粋な関数)。パスは架空の物。
/// </summary>
public class CutMarkCheckTests
{
    private const nint Owner = 100;

    private static ClipboardStamp Stamp(uint sequence, nint owner = Owner, bool inProcess = true, bool items = true) =>
        new(sequence, owner, inProcess, items);

    private static readonly string[] OnePath = { @"C:\練習\元\報告書.txt" };

    private static CutMark Mark(uint sequence = 5, nint owner = Owner, params string[] paths) =>
        new(paths.Length == 0 ? OnePath : paths, sequence, owner);

    // ---- CanMark ----

    [Fact]
    public void CanMark_AllConditions_True()
    {
        Assert.True(CutMarkCheck.CanMark(5, Stamp(6), OnePath));
    }

    public static IEnumerable<object?[]> RejectCases()
    {
        yield return new object?[] { 0u, Stamp(6), OnePath };                       // 前の番号が読めない
        yield return new object?[] { 5u, Stamp(0), OnePath };                       // 今の番号が読めない
        yield return new object?[] { 5u, Stamp(5), OnePath };                       // 番号が進んでいない
        yield return new object?[] { 5u, Stamp(6, items: false), OnePath };         // シェルの項目が無い
        yield return new object?[] { 5u, Stamp(6, inProcess: false), OnePath };     // 持ち主がほかのプロセス
        yield return new object?[] { 5u, Stamp(6), Array.Empty<string>() };         // パスが 0 個
        yield return new object?[] { 5u, Stamp(6), null };                          // パスが無い
    }

    [Theory]
    [MemberData(nameof(RejectCases))]
    public void CanMark_Rejects(uint before, ClipboardStamp now, string[]? paths)
    {
        Assert.False(CutMarkCheck.CanMark(before, now, paths));
    }

    [Fact]
    public void CanMark_NoOwner_True()
    {
        Assert.True(CutMarkCheck.CanMark(5, Stamp(6, owner: 0, inProcess: false), OnePath));
    }

    // ---- Review ----

    [Fact]
    public void Review_SameSequence_KeepsSameInstance()
    {
        var mark = Mark(5);
        Assert.Same(mark, CutMarkCheck.Review(mark, Stamp(5)));
    }

    [Fact]
    public void Review_SequenceZero_Clears()
    {
        Assert.Null(CutMarkCheck.Review(Mark(5), Stamp(0)));
    }

    [Fact]
    public void Review_AdvancedSameOwnerWithItems_KeepsAndAdvances()
    {
        var kept = CutMarkCheck.Review(Mark(5), Stamp(7));
        Assert.NotNull(kept);
        Assert.Equal(7u, kept!.Sequence);
        Assert.True(kept.Contains(OnePath[0]));
    }

    [Fact]
    public void Review_AdvancedOwnerChanged_Clears()
    {
        Assert.Null(CutMarkCheck.Review(Mark(5), Stamp(7, owner: 200)));
    }

    [Fact]
    public void Review_AdvancedNoItems_Clears()
    {
        Assert.Null(CutMarkCheck.Review(Mark(5), Stamp(7, items: false)));
    }

    [Fact]
    public void Review_AdvancedMarkHasNoOwner_Clears()
    {
        Assert.Null(CutMarkCheck.Review(Mark(5, owner: 0), Stamp(7, owner: 0)));
    }

    [Fact]
    public void Review_NullMark_Null()
    {
        Assert.Null(CutMarkCheck.Review(null, Stamp(7)));
    }

    // ---- Next ----

    [Fact]
    public void Next_CutSucceeded_Marks()
    {
        var previous = Mark(5, Owner, @"C:\練習\元\見積書.xlsx");
        var paths = new[] { @"C:\練習\元\報告書.txt" };

        var next = CutMarkCheck.Next(previous, ClipboardEvent.CutSucceeded, 5, Stamp(6), paths);

        Assert.NotNull(next);
        Assert.Equal(6u, next!.Sequence);
        Assert.Equal(Owner, next.Owner);
        Assert.True(next.Contains(@"C:\練習\元\報告書.txt"));
        Assert.False(next.Contains(@"C:\練習\元\見積書.xlsx"));
    }

    /// <summary>
    /// Review Focus 1: 右クリックの切り取りで番号が進んでいない (シェルの実行が失敗した、か、あとから置く作り) → 薄くならず、前の印も消す
    /// (設計書 4.2 の表の下の理由: 前の印を残すと、あとから置かれた時の見直しで、もう切り取っていない前の項目が薄いまま残る)。
    /// </summary>
    [Fact]
    public void Next_MenuCut_NotAdvanced_Clears()
    {
        var previous = Mark(5, Owner, @"C:\練習\元\見積書.xlsx");
        var paths = new[] { @"C:\練習\元\報告書.txt" };

        Assert.Null(CutMarkCheck.Next(previous, ClipboardEvent.MenuCut, 5, Stamp(5), paths));
    }

    /// <summary>Ctrl+X は verb の終わりを待つので、番号が進んでいなければ見直す (前の印が残る)。</summary>
    [Fact]
    public void Next_CutSucceeded_NotAdvanced_KeepsPrevious()
    {
        var previous = Mark(5, Owner, @"C:\練習\元\見積書.xlsx");
        var paths = new[] { @"C:\練習\元\報告書.txt" };

        var next = CutMarkCheck.Next(previous, ClipboardEvent.CutSucceeded, 5, Stamp(5), paths);

        Assert.Same(previous, next);
        Assert.False(next!.Contains(@"C:\練習\元\報告書.txt"));
    }

    /// <summary>右クリックのコピーは、番号が進んでいても、いなくても、前の印を消す (設計書 4.2)。</summary>
    [Fact]
    public void Next_MenuCopy_AlwaysClears()
    {
        var previous = Mark(5);
        Assert.Null(CutMarkCheck.Next(previous, ClipboardEvent.MenuCopy, 5, Stamp(6), null));
        Assert.Null(CutMarkCheck.Next(previous, ClipboardEvent.MenuCopy, 5, Stamp(5), null));
        Assert.Null(CutMarkCheck.Next(previous, ClipboardEvent.MenuCopy, 5, default, null));
    }

    [Fact]
    public void Next_MenuCut_AdvancedButNoItems_Clears()
    {
        var previous = Mark(5);
        var next = CutMarkCheck.Next(previous, ClipboardEvent.MenuCut, 5, Stamp(6, items: false), OnePath);
        Assert.Null(next);
    }

    [Fact]
    public void Next_Copy_Clears()
    {
        Assert.Null(CutMarkCheck.Next(Mark(5), ClipboardEvent.CopySucceeded, 5, Stamp(6), OnePath));
    }

    [Fact]
    public void Next_Emptied_Clears()
    {
        Assert.Null(CutMarkCheck.Next(Mark(5), ClipboardEvent.Emptied, 5, Stamp(5), null));
    }

    [Theory]
    [InlineData(ClipboardEvent.VerbFailed)]
    [InlineData(ClipboardEvent.MenuOther)]
    public void Next_ClearIfAdvanced(ClipboardEvent ev)
    {
        var previous = Mark(5);
        Assert.Null(CutMarkCheck.Next(previous, ev, 5, Stamp(6), null));
        Assert.Same(previous, CutMarkCheck.Next(previous, ev, 5, Stamp(5), null));
    }

    [Theory]
    [InlineData(ClipboardEvent.MenuPaste)]
    [InlineData(ClipboardEvent.ClipboardUpdated)]
    [InlineData(ClipboardEvent.PasteFinished)]
    public void Next_ReviewOnly(ClipboardEvent ev)
    {
        var previous = Mark(5);
        foreach (var before in new uint[] { 0, 5, 6, 99 })
        {
            var next = CutMarkCheck.Next(previous, ev, before, Stamp(6), null);
            Assert.NotNull(next);
            Assert.Equal(6u, next!.Sequence);
            Assert.True(next.Contains(OnePath[0]));
        }
    }

    // ---- Contains ----

    /// <summary>Review Focus 5: 大文字と小文字だけが違うパスは、同じ項目。</summary>
    [Fact]
    public void Contains_IgnoresCase()
    {
        var mark = new CutMark(new[] { @"C:\練習\元\報告書.txt" }, 5, Owner);
        Assert.True(mark.Contains(@"c:\練習\元\報告書.TXT"));
        Assert.False(mark.Contains(@"C:\練習\元\見積書.xlsx"));
    }

    // ---- NeedsStamp ----

    [Theory]
    [InlineData(false, ClipboardEvent.CutSucceeded, true)]
    [InlineData(true, ClipboardEvent.CutSucceeded, true)]
    [InlineData(false, ClipboardEvent.MenuCut, true)]
    [InlineData(true, ClipboardEvent.MenuCut, true)]
    [InlineData(false, ClipboardEvent.CopySucceeded, false)]
    [InlineData(true, ClipboardEvent.CopySucceeded, false)]
    [InlineData(false, ClipboardEvent.Emptied, false)]
    [InlineData(true, ClipboardEvent.Emptied, false)]
    [InlineData(false, ClipboardEvent.VerbFailed, false)]
    [InlineData(true, ClipboardEvent.VerbFailed, true)]
    [InlineData(false, ClipboardEvent.MenuCopy, false)]
    [InlineData(true, ClipboardEvent.MenuCopy, false)]
    [InlineData(false, ClipboardEvent.MenuPaste, false)]
    [InlineData(true, ClipboardEvent.MenuPaste, true)]
    [InlineData(false, ClipboardEvent.MenuOther, false)]
    [InlineData(true, ClipboardEvent.MenuOther, true)]
    [InlineData(false, ClipboardEvent.ClipboardUpdated, false)]
    [InlineData(true, ClipboardEvent.ClipboardUpdated, true)]
    [InlineData(false, ClipboardEvent.PasteFinished, false)]
    [InlineData(true, ClipboardEvent.PasteFinished, true)]
    public void NeedsStamp_Table(bool hasMark, ClipboardEvent ev, bool expected)
    {
        Assert.Equal(expected, CutMarkCheck.NeedsStamp(hasMark ? Mark(5) : null, ev));
    }
}
