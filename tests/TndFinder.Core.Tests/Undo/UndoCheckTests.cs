using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

public class UndoCheckTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly ItemId IdA = new(1, 100, T0);
    private static readonly ItemId IdB = new(1, 101, T0);
    private static readonly ItemId IdP = new(1, 7, T0);
    private static readonly ItemId IdQ = new(1, 8, T0);

    private const string Before = @"K:\共有\案件A\見積.xlsx";
    private const string After = @"K:\共有\案件A\見積2.xlsx";

    private static UndoStamp FileStamp() => new(IdA, false, 100, T0, null, null);
    private static UndoStamp DirStamp(string? childNames = "3:abc", string? tree = null) => new(IdA, true, 0, T0, childNames, tree);

    private static UndoItem Item(UndoStamp stamp, string? before = Before, string after = After, ItemId? parent = null) =>
        new(before, after, stamp, before is null ? null : parent ?? IdP);

    private static UndoRead P(ItemId id, bool dir = false, long size = 100, string? stored = null) =>
        new(UndoReadKind.Present, dir, false, size, T0, id, stored);

    /// <summary>ファイルの名前の変更で、全部が控えどおりの「今」。</summary>
    private static UndoNow Good() =>
        new(P(IdA), UndoRead.Missing, P(IdP, dir: true), null, null, false, null, false, null);

    private static UndoNow GoodDir(string? childNames = "3:abc") =>
        new(P(IdA, dir: true, size: 0), UndoRead.Missing, P(IdP, dir: true), null, childNames, false, null, false, null);

    public static IEnumerable<object[]> Cases()
    {
        object[] C(string name, UndoKind kind, UndoItem item, UndoNow now, UndoVerdict expected) =>
            new object[] { name, kind, item, now, expected };

        var f = FileStamp();
        var d = DirStamp();

        yield return C("rename good", UndoKind.Rename, Item(f), Good(), UndoVerdict.Go);
        yield return C("recycle good", UndoKind.Recycle, Item(f), Good(), UndoVerdict.Go);
        yield return C("move good", UndoKind.Move, Item(f), Good(), UndoVerdict.Go);

        yield return C("after missing", UndoKind.Rename, Item(f), Good() with { After = UndoRead.Missing }, UndoVerdict.Gone);
        yield return C("after path-missing, ancestor reachable", UndoKind.Rename, Item(f),
            Good() with { After = UndoRead.PathMissing, AncestorReachable = true }, UndoVerdict.Gone);
        yield return C("after path-missing, ancestor not reachable", UndoKind.Rename, Item(f),
            Good() with { After = UndoRead.PathMissing, AncestorReachable = false }, UndoVerdict.Unverifiable);
        yield return C("after path-missing, ancestor unknown", UndoKind.Rename, Item(f),
            Good() with { After = UndoRead.PathMissing, AncestorReachable = null }, UndoVerdict.Unverifiable);
        yield return C("after unreachable", UndoKind.Rename, Item(f), Good() with { After = UndoRead.Unreachable }, UndoVerdict.Unverifiable);
        yield return C("after timed out", UndoKind.Rename, Item(f), Good() with { After = UndoRead.TimedOut }, UndoVerdict.Unverifiable);
        yield return C("after missing wins over unreadable before", UndoKind.Rename, Item(f),
            Good() with { After = UndoRead.Missing, Before = UndoRead.Unreachable }, UndoVerdict.Gone);

        yield return C("after id differs", UndoKind.Rename, Item(f), Good() with { After = P(IdB) }, UndoVerdict.Replaced);
        yield return C("after id unreadable", UndoKind.Rename, Item(f),
            Good() with { After = P(IdA) with { Id = null } }, UndoVerdict.Unverifiable);
        yield return C("file size differs", UndoKind.Rename, Item(f), Good() with { After = P(IdA, size: 101) }, UndoVerdict.Changed);
        yield return C("file modified differs", UndoKind.Rename, Item(f),
            Good() with { After = P(IdA) with { Modified = T0.AddSeconds(1) } }, UndoVerdict.Changed);

        yield return C("folder good", UndoKind.Rename, Item(d), GoodDir(), UndoVerdict.Go);
        yield return C("folder child names differ", UndoKind.Rename, Item(d), GoodDir("4:def"), UndoVerdict.Changed);
        yield return C("folder child names failed", UndoKind.Rename, Item(d),
            GoodDir(null) with { ChildNamesFailed = true }, UndoVerdict.Unverifiable);

        yield return C("before present", UndoKind.Rename, Item(f), Good() with { Before = P(IdB) }, UndoVerdict.Blocked);
        yield return C("before present (move)", UndoKind.Move, Item(f), Good() with { Before = P(IdB) }, UndoVerdict.Blocked);
        yield return C("before present (recycle)", UndoKind.Recycle, Item(f), Good() with { Before = P(IdB) }, UndoVerdict.Blocked);
        yield return C("before unreachable", UndoKind.Rename, Item(f), Good() with { Before = UndoRead.Unreachable }, UndoVerdict.Unverifiable);
        yield return C("before timed out", UndoKind.Rename, Item(f), Good() with { Before = UndoRead.TimedOut }, UndoVerdict.Unverifiable);

        yield return C("parent missing, ancestor reachable", UndoKind.Rename, Item(f),
            Good() with { BeforeParent = UndoRead.Missing, AncestorReachable = true }, UndoVerdict.ParentGone);
        yield return C("parent path-missing, ancestor reachable", UndoKind.Rename, Item(f),
            Good() with { BeforeParent = UndoRead.PathMissing, AncestorReachable = true }, UndoVerdict.ParentGone);
        yield return C("parent missing, ancestor not reachable", UndoKind.Rename, Item(f),
            Good() with { BeforeParent = UndoRead.Missing, AncestorReachable = false }, UndoVerdict.Unverifiable);
        yield return C("parent id differs", UndoKind.Rename, Item(f), Good() with { BeforeParent = P(IdQ, dir: true) }, UndoVerdict.ParentReplaced);
        yield return C("parent is not a folder", UndoKind.Rename, Item(f), Good() with { BeforeParent = P(IdP, dir: false) }, UndoVerdict.ParentReplaced);
        yield return C("parent unreachable", UndoKind.Rename, Item(f), Good() with { BeforeParent = UndoRead.Unreachable }, UndoVerdict.Unverifiable);
        yield return C("blocked wins over parent", UndoKind.Rename, Item(f),
            Good() with { Before = P(IdB), BeforeParent = P(IdQ, dir: true) }, UndoVerdict.Blocked);

        // I1: 読みや控えが渡されなかったときは、開いたまま通さない
        foreach (var k in new[] { UndoKind.Rename, UndoKind.Recycle, UndoKind.Move })
        {
            yield return C($"{k}: before read not given", k, Item(f), Good() with { Before = null }, UndoVerdict.Unverifiable);
            yield return C($"{k}: parent read not given", k, Item(f), Good() with { BeforeParent = null }, UndoVerdict.Unverifiable);
            yield return C($"{k}: stored parent id not given", k, new UndoItem(Before, After, f, null), Good(), UndoVerdict.Unverifiable);
            yield return C($"{k}: stored before path not given", k, new UndoItem(null, After, f, IdP), Good(), UndoVerdict.Unverifiable);
        }

        // M8 (見張り: 今のコードでも通る): 親の行を Recycle / Move でも、番号が読めない親、前のパスが PathMissing
        foreach (var k in new[] { UndoKind.Recycle, UndoKind.Move })
        {
            yield return C($"{k}: parent missing, ancestor reachable", k, Item(f),
                Good() with { BeforeParent = UndoRead.Missing, AncestorReachable = true }, UndoVerdict.ParentGone);
            yield return C($"{k}: parent id differs", k, Item(f), Good() with { BeforeParent = P(IdQ, dir: true) }, UndoVerdict.ParentReplaced);
        }
        yield return C("parent present but id unreadable", UndoKind.Rename, Item(f),
            Good() with { BeforeParent = P(IdP, dir: true) with { Id = null } }, UndoVerdict.Unverifiable);
        // Codex 1 回目 C: 前のパスが「途中のフォルダーが無い」のに親が在ると読めたら、2 つの読みが食い違う = 確かめられない
        // (この 2 行は、Task 4 の直しのときは ParentReplaced と Go を期待していた)
        yield return C("before path-missing, parent present with another id", UndoKind.Rename, Item(f),
            Good() with { Before = UndoRead.PathMissing, BeforeParent = P(IdQ, dir: true) }, UndoVerdict.Unverifiable);
        yield return C("before path-missing, parent fine", UndoKind.Rename, Item(f),
            Good() with { Before = UndoRead.PathMissing }, UndoVerdict.Unverifiable);
        yield return C("before path-missing, parent missing, ancestor reachable", UndoKind.Rename, Item(f),
            Good() with { Before = UndoRead.PathMissing, BeforeParent = UndoRead.Missing, AncestorReachable = true }, UndoVerdict.ParentGone);
        yield return C("before path-missing, parent path-missing, ancestor unknown", UndoKind.Rename, Item(f),
            Good() with { Before = UndoRead.PathMissing, BeforeParent = UndoRead.PathMissing, AncestorReachable = null }, UndoVerdict.Unverifiable);

        // Codex 1 回目 B: 今が再解析点なら通さない (控えは、再解析点でない物だけ)
        yield return C("after is now a reparse point", UndoKind.Rename, Item(f),
            Good() with { After = P(IdA) with { IsReparse = true } }, UndoVerdict.Changed);
        yield return C("after folder is now a reparse point", UndoKind.Move, Item(d),
            GoodDir() with { After = P(IdA, dir: true, size: 0) with { IsReparse = true } }, UndoVerdict.Changed);
        yield return C("new folder is now a reparse point", UndoKind.NewFolder, new UndoItem(null, @"K:\共有\案件A\新しいフォルダー", DirStamp(UndoStamp.EmptyChildNames), null),
            new UndoNow(P(IdA, dir: true, size: 0) with { IsReparse = true }, null, null, false, UndoStamp.EmptyChildNames, false, null, false, null), UndoVerdict.Changed);
        foreach (var k in new[] { UndoKind.Rename, UndoKind.Recycle, UndoKind.Move })
        {
            yield return C($"{k}: parent is a reparse point", k, Item(f),
                Good() with { BeforeParent = P(IdP, dir: true) with { IsReparse = true } }, UndoVerdict.ParentReplaced);
        }

        // Codex 1 回目 G: 記録の側にフォルダーの直下の名前が無い = 確かめられない (「変わっている」と言い切らない)
        yield return C("folder stamp without child names (rename)", UndoKind.Rename, Item(DirStamp(childNames: null)), GoodDir(), UndoVerdict.Unverifiable);
        yield return C("folder stamp without child names (recycle)", UndoKind.Recycle, Item(DirStamp(childNames: null)), GoodDir(), UndoVerdict.Unverifiable);
        yield return C("folder child names null without failure", UndoKind.Rename, Item(d), GoodDir(null), UndoVerdict.Unverifiable);

        // M4: 控えの種類と今の種類が食い違えば、別の物
        yield return C("stamp is a file, now a folder", UndoKind.Rename, Item(f), Good() with { After = P(IdA, dir: true) }, UndoVerdict.Replaced);
        yield return C("stamp is a folder, now a file", UndoKind.Rename, Item(d), GoodDir() with { After = P(IdA) }, UndoVerdict.Replaced);
        yield return C("new folder with a file stamp", UndoKind.NewFolder, new UndoItem(null, @"K:\共有\案件A\新しいフォルダー", f, null),
            new UndoNow(P(IdA, dir: true, size: 0), null, null, false, UndoStamp.EmptyChildNames, false, null, false, null), UndoVerdict.Replaced);

        // M3: ごみ箱へ送れるか分からない (Copy・NewFile)
        yield return C("new file recyclable unknown", UndoKind.NewFile, new UndoItem(null, After, f, null), Good() with { Recyclable = null }, UndoVerdict.Unverifiable);
        yield return C("new file recyclable false", UndoKind.NewFile, new UndoItem(null, After, f, null), Good() with { Recyclable = false }, UndoVerdict.NotRecyclable);
        yield return C("new file recyclable true", UndoKind.NewFile, new UndoItem(null, After, f, null), Good() with { Recyclable = true }, UndoVerdict.Go);

        // NewFolder: 空かどうかだけ。前のパス・親は見ない。
        var nf = DirStamp(childNames: UndoStamp.EmptyChildNames);
        UndoItem NewFolderItem() => new(null, @"K:\共有\案件A\新しいフォルダー", nf, null);
        UndoNow NewFolderNow(string? names, bool failed = false) =>
            new(P(IdA, dir: true, size: 0), UndoRead.Unreachable, UndoRead.Missing, false, names, failed, null, false, null);
        yield return C("new folder empty", UndoKind.NewFolder, NewFolderItem(), NewFolderNow(UndoStamp.EmptyChildNames), UndoVerdict.Go);
        yield return C("new folder not empty", UndoKind.NewFolder, NewFolderItem(), NewFolderNow("2:abc"), UndoVerdict.NotEmpty);
        yield return C("new folder child names failed", UndoKind.NewFolder, NewFolderItem(), NewFolderNow(null, failed: true), UndoVerdict.Unverifiable);
        // Codex 2 回目 N11: 新しいフォルダーの記録でも、控えに直下の名前が無ければ確かめられない (今が空でも通さない)
        yield return C("new folder stamp without child names", UndoKind.NewFolder,
            new UndoItem(null, @"K:\共有\案件A\新しいフォルダー", DirStamp(childNames: null), null),
            NewFolderNow(UndoStamp.EmptyChildNames), UndoVerdict.Unverifiable);
        yield return C("new folder replaced", UndoKind.NewFolder, NewFolderItem(),
            NewFolderNow(UndoStamp.EmptyChildNames) with { After = P(IdB, dir: true, size: 0) }, UndoVerdict.Replaced);
        yield return C("new folder gone", UndoKind.NewFolder, NewFolderItem(),
            NewFolderNow(UndoStamp.EmptyChildNames) with { After = UndoRead.Missing }, UndoVerdict.Gone);

        // Copy のフォルダー (0.3.0 の製品からは呼ばれない)
        var cd = DirStamp(childNames: null, tree: "tree1");
        UndoItem CopyItem() => new(null, @"K:\共有\案件A\コピー先", cd, null);
        UndoNow CopyNow(string? tree = "tree1", bool failed = false, bool? recyclable = true) =>
            new(P(IdA, dir: true, size: 0), UndoRead.Missing, null, null, null, false, tree, failed, recyclable);
        yield return C("copy folder good", UndoKind.Copy, CopyItem(), CopyNow(), UndoVerdict.Go);
        yield return C("copy folder tree differs", UndoKind.Copy, CopyItem(), CopyNow("tree2"), UndoVerdict.Changed);
        yield return C("copy folder tree failed", UndoKind.Copy, CopyItem(), CopyNow(null, failed: true), UndoVerdict.Unverifiable);
        yield return C("copy folder recyclable unknown", UndoKind.Copy, CopyItem(), CopyNow(recyclable: null), UndoVerdict.Unverifiable);
        yield return C("copy folder not recyclable",UndoKind.Copy, CopyItem(), CopyNow(recyclable: false), UndoVerdict.NotRecyclable);

        // 大文字と小文字だけの名前の変更
        const string CaseBefore = @"K:\共有\案件A\Report.txt";
        const string CaseAfter = @"K:\共有\案件A\report.txt";
        UndoItem CaseItem() => Item(f, CaseBefore, CaseAfter);
        UndoNow CaseNow(ItemId beforeId, string stored) => Good() with { Before = P(beforeId, stored: stored) };
        yield return C("case-only rename, same object, stored name is the after name", UndoKind.Rename, CaseItem(), CaseNow(IdA, "report.txt"), UndoVerdict.Go);
        yield return C("case-only rename, stored name is the before name", UndoKind.Rename, CaseItem(), CaseNow(IdA, "Report.txt"), UndoVerdict.Blocked);
        yield return C("case-only rename, other object", UndoKind.Rename, CaseItem(), CaseNow(IdB, "report.txt"), UndoVerdict.Blocked);
        // Codex 1 回目 G: 候補で証拠が欠けたら「確かめられない」(この行は、前は Blocked を期待していた)
        yield return C("case-only rename, stored name unknown", UndoKind.Rename, CaseItem(),
            Good() with { Before = P(IdA) }, UndoVerdict.Unverifiable);
        yield return C("case-only rename, before id unknown", UndoKind.Rename, CaseItem(),
            Good() with { Before = P(IdA, stored: "report.txt") with { Id = null } }, UndoVerdict.Unverifiable);
        yield return C("case-only rename, before id unknown, other stored name", UndoKind.Rename, CaseItem(),
            Good() with { Before = P(IdA, stored: "Report.txt") with { Id = null } }, UndoVerdict.Unverifiable);
        yield return C("case-only paths, but a move", UndoKind.Move, CaseItem(), CaseNow(IdA, "report.txt"), UndoVerdict.Blocked);
        yield return C("case-only paths, but a recycle", UndoKind.Recycle, CaseItem(), CaseNow(IdA, "report.txt"), UndoVerdict.Blocked);
        yield return C("different parent, same letters", UndoKind.Rename,
            Item(f, @"K:\共有\案件B\Report.txt", CaseAfter), CaseNow(IdA, "report.txt"), UndoVerdict.Blocked);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Judge_Table(string name, UndoKind kind, UndoItem item, UndoNow now, UndoVerdict expected)
    {
        Assert.True(expected == UndoCheck.Judge(kind, item, now), $"{name}: expected {expected}, got {UndoCheck.Judge(kind, item, now)}");
    }

    [Fact]
    public void IsCaseOnlyRename_Table()
    {
        var s = FileStamp();
        Assert.True(UndoCheck.IsCaseOnlyRename(Item(s, @"K:\共有\案件A\Report.txt", @"K:\共有\案件A\report.txt")));
        Assert.True(UndoCheck.IsCaseOnlyRename(Item(s, @"K:\共有\案件A\Report.txt", @"k:\共有\案件a\report.txt")));
        Assert.False(UndoCheck.IsCaseOnlyRename(Item(s, @"K:\共有\案件A\report.txt", @"K:\共有\案件A\report.txt")));
        Assert.False(UndoCheck.IsCaseOnlyRename(Item(s, @"K:\共有\案件A\Report.txt", @"K:\共有\案件B\report.txt")));
        Assert.False(UndoCheck.IsCaseOnlyRename(Item(s, @"K:\共有\案件A\Report.txt", @"K:\共有\案件A\Report2.txt")));
        Assert.False(UndoCheck.IsCaseOnlyRename(new UndoItem(null, @"K:\共有\案件A\report.txt", s, null)));
    }

    private static UndoRecord Rec(int count) =>
        new(Guid.NewGuid(), UndoKind.Rename, Enumerable.Range(0, count).Select(_ => Item(FileStamp())).ToArray(), 0, "見積.xlsx", null);

    private static UndoNow Changed() => Good() with { After = P(IdA, size: 5) };
    private static UndoNow Gone() => Good() with { After = UndoRead.Missing };
    private static UndoNow Unverifiable() => Good() with { After = UndoRead.TimedOut };

    [Fact]
    public void Decide_AnyUnverifiable_KeepsRecord_NothingGoes()
    {
        var d = UndoCheck.Decide(Rec(3), new[] { Good(), Unverifiable(), Good() }, unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.KeepUnverifiable, d.Outcome);
        Assert.Empty(d.Go);
        Assert.Equal(new[] { UndoVerdict.Go, UndoVerdict.Unverifiable, UndoVerdict.Go }, d.Verdicts);
    }

    [Fact]
    public void Decide_UnverifiableTwice_DropsRecord()
    {
        var d = UndoCheck.Decide(Rec(2), new[] { Good(), Unverifiable() }, unverifiableLastTime: true);

        Assert.Equal(UndoOutcome.DropUnverifiable, d.Outcome);
        Assert.Empty(d.Go);
    }

    [Fact]
    public void Decide_UnverifiableLastTime_ButAllVerifiedNow_Proceeds()
    {
        var d = UndoCheck.Decide(Rec(2), new[] { Good(), Good() }, unverifiableLastTime: true);

        Assert.Equal(UndoOutcome.Proceed, d.Outcome);
        Assert.Equal(new[] { 0, 1 }, d.Go);
    }

    [Fact]
    public void Decide_Mixed_GoesOnlyVerified()
    {
        var d = UndoCheck.Decide(Rec(3), new[] { Good(), Changed(), Good() }, unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.Proceed, d.Outcome);
        Assert.Equal(new[] { 0, 2 }, d.Go);
        Assert.Equal(new[] { UndoVerdict.Go, UndoVerdict.Changed, UndoVerdict.Go }, d.Verdicts);
    }

    [Fact]
    public void Decide_NoneGo_NothingToUndo()
    {
        var d = UndoCheck.Decide(Rec(2), new[] { Gone(), Changed() }, unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.NothingToUndo, d.Outcome);
        Assert.Empty(d.Go);
        Assert.Equal(new[] { UndoVerdict.Gone, UndoVerdict.Changed }, d.Verdicts);
    }

    [Fact]
    public void Decide_CountMismatch_Throws()
    {
        Assert.Throws<ArgumentException>(() => UndoCheck.Decide(Rec(2), new[] { Good() }, false));
    }
}
