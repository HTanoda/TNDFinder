using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

/// <summary>
/// 「元に戻す」(0.3.0) Task 12: 貼り付けの道の判定 (設計書 8.1 の「形の条件」と表)。パスは架空の物。
/// </summary>
public class PasteRoutingTests
{
    private const uint Copy = 1;
    private const uint Move = 2;
    private const uint Link = 4;

    private const string Dest = @"K:\共有\案件B";
    private const string SrcFile = @"K:\共有\案件A\報告書.txt";
    private const string SrcFolder = @"K:\共有\案件A\下書き";

    private static readonly DateTimeOffset Created = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static ItemId Id(ulong file) => new(0x1234, file, Created);

    private static UndoRead Dir(ulong file) => new(UndoReadKind.Present, true, false, 0, Created, Id(file), null);

    private static UndoRead FileRead(ulong file) => new(UndoReadKind.Present, false, false, 10, Created, Id(file), null);

    private static ClipboardFiles Clip(uint? effect, params string[] paths) => new(paths, true, effect, 41);

    /// <summary>元の項目が 1 つ (ファイル、番号 100)、貼り付け先 (番号 10)、先祖が 2 つ (番号 1, 2)、同じ名前が無い、という「全部よい」事実。</summary>
    private static PasteFacts GoodFacts(
        IReadOnlyList<UndoRead>? sources = null,
        UndoRead? destination = null,
        string? finalPath = Dest,
        IReadOnlyList<UndoRead>? ancestors = null,
        IReadOnlyList<UndoRead>? names = null,
        bool? recyclable = null,
        string? sourceParentFinalPath = @"K:\共有\案件A") =>
        new(
            sources ?? new[] { FileRead(100) },
            destination ?? Dir(10),
            finalPath,
            ancestors ?? new[] { Dir(1), Dir(2) },
            names ?? new[] { UndoRead.Missing },
            recyclable)
        {
            // 元の項目の親の本当のパス (Codex 3a の直しの 2 回目 T1)。既定は、SrcFile・SrcFolder の親 (貼り付け先 Dest と同じ根)
            SourceParentFinalPath = sourceParentFinalPath,
        };

    /// <summary>
    /// <see cref="PasteRouting.Decide"/> を呼ぶ。元の項目の読みで、保存されている名前が入っていない (null) 物には、本物の読みと同じく、クリップボードのパスの最後の段を入れる
    /// (Codex 3a Q8 の 1 で、保存されている名前が要るようになったため。名前そのものを見るテストは <see cref="PasteRouting.Decide"/> を直に呼ぶ)。
    /// </summary>
    private static PasteRoute DecideWithNames(ClipboardFiles? clip, string destination, PasteFacts? facts, bool copyUndoEnabled)
    {
        if (clip is not null && facts?.Sources is { } sources && sources.Count == clip.Paths.Count)
        {
            var named = sources.Select((s, i) => s.Kind == UndoReadKind.Present && s.StoredName is null
                ? s with { StoredName = clip.Paths[i].TrimEnd('\\').Split('\\')[^1] }
                : s).ToArray();
            facts = facts with { Sources = named };
        }
        return PasteRouting.Decide(clip, destination, facts, copyUndoEnabled);
    }

    // ---- 形の条件 (FormOk) ----

    [Fact]
    public void FormOk_Move_ReportsMove_AndNotSameFolder()
    {
        Assert.True(PasteRouting.FormOk(Clip(Move, SrcFile), Dest, out var move, out var same));
        Assert.True(move);
        Assert.False(same);
    }

    [Fact]
    public void FormOk_MoveIntoTheSameFolder_ReportsSameFolder()
    {
        Assert.True(PasteRouting.FormOk(Clip(Move, SrcFile), @"k:\共有\案件A\", out var move, out var same));
        Assert.True(move);
        Assert.True(same);
    }

    [Theory]
    [InlineData(Copy)]
    [InlineData(Copy | Move)]
    [InlineData(Copy | Link)]
    public void FormOk_CopyBit_IsCopy(uint effect)
    {
        Assert.True(PasteRouting.FormOk(Clip(effect, SrcFile), Dest, out var move, out _));
        Assert.False(move);
    }

    [Fact]
    public void FormOk_NoEffect_IsCopy()
    {
        Assert.True(PasteRouting.FormOk(Clip(null, SrcFile), Dest, out var move, out _));
        Assert.False(move);
    }

    [Fact]
    public void FormOk_LinkOnly_Fails() => Assert.False(PasteRouting.FormOk(Clip(Link, SrcFile), Dest, out _, out _));

    // ---- 切り取りか (IsCut。0.3.1 P03) ----

    [Theory]
    [InlineData(Move)]
    [InlineData(Move | Link)]
    public void IsCut_MoveWithoutCopy_IsTrue(uint effect) => Assert.True(PasteRouting.IsCut(Clip(effect, SrcFile)));

    [Theory]
    [InlineData(Copy)]
    [InlineData(Copy | Move)]
    [InlineData(Link)]
    [InlineData(0u)]
    public void IsCut_CopyBitOrNoMoveBit_IsFalse(uint effect) => Assert.False(PasteRouting.IsCut(Clip(effect, SrcFile)));

    [Fact]
    public void IsCut_NoEffect_IsFalse() => Assert.False(PasteRouting.IsCut(Clip(null, SrcFile)));

    [Fact]
    public void IsCut_NoClipboard_IsFalse() => Assert.False(PasteRouting.IsCut(null));

    [Fact]
    public void FormOk_UncSourceAtShareRoot_SameFolderAsShareRoot()
    {
        Assert.True(PasteRouting.FormOk(Clip(Move, @"\\192.0.2.10\共有\見積.xlsx"), @"\\192.0.2.10\共有", out _, out var same));
        Assert.True(same);
    }

    [Fact]
    public void FormOk_SiblingWithLongerName_IsNotUnderTheSource()
    {
        // K:\共有\案件A の下に K:\共有\案件AB は入らない (区切りの境で見る)
        Assert.True(PasteRouting.FormOk(Clip(Move, @"K:\共有\案件A"), @"K:\共有\案件AB", out _, out _));
    }

    // ---- 表: 形の条件を満たさない → Shell ----

    public static TheoryData<string, ClipboardFiles?, string> FormFailures() => new()
    {
        { "クリップボードが null", null, Dest },
        { "CF_HDROP なし", new ClipboardFiles(Array.Empty<string>(), false, Move, 41), Dest },
        { "パスが 0 個", new ClipboardFiles(Array.Empty<string>(), true, Move, 41), Dest },
        { "全部を読めなかった", new ClipboardFiles(new[] { SrcFile }, false, Move, 41), Dest },
        { "相対のパス", Clip(Move, @"案件A\報告書.txt"), Dest },
        { "ドライブの文字だけ", Clip(Move, "K:"), Dest },
        { "ドライブ相対", Clip(Move, @"K:報告書.txt"), Dest },
        { "\\\\?\\ で始まる", Clip(Move, @"\\?\K:\共有\案件A\報告書.txt"), Dest },
        { "空の文字列", Clip(Move, ""), Dest },
        { "ドライブの根", Clip(Move, @"K:\"), Dest },
        { "共有の根", Clip(Move, @"\\192.0.2.10\共有"), Dest },
        { "共有の根 (末尾の区切り)", Clip(Move, @"\\192.0.2.10\共有\"), Dest },
        { "同じパスが 2 回 (大文字と小文字だけ違う)", Clip(Move, @"K:\共有\案件A\報告書.txt", @"k:\共有\案件a\報告書.TXT"), Dest },
        { "親の違う物が混ざる", Clip(Move, SrcFile, @"K:\共有\案件C\見積.xlsx"), Dest },
        { "貼り付け先が元の項目の下", Clip(Move, @"K:\共有\案件A"), @"K:\共有\案件A\下書き" },
        { "貼り付け先が元の項目そのもの", Clip(Move, @"K:\共有\案件A"), @"K:\共有\案件A\" },
        { "効果がリンクだけ", Clip(Link, SrcFile), Dest },
        { "効果が 0", Clip(0, SrcFile), Dest },
        { "貼り付け先が相対", Clip(Move, SrcFile), @"案件B" },
    };

    [Theory]
    [MemberData(nameof(FormFailures))]
    public void Decide_FormFails_Shell(string label, ClipboardFiles? clip, string destination)
    {
        Assert.False(PasteRouting.FormOk(clip, destination, out _, out _), label);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(clip, destination, GoodFacts(), copyUndoEnabled: true));
    }

    // ---- 表: 移動 ----

    [Fact]
    public void Decide_MoveIntoTheSameFolder_Nothing_EvenWithoutFacts()
    {
        Assert.Equal(PasteRoute.Nothing, DecideWithNames(Clip(Move, SrcFile), @"K:\共有\案件A", null, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AllReadAndNoSameName_OwnMove()
    {
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_UncFolderIntoDriveFolder_OwnMove()
    {
        // UNC の元の項目を、ドライブの文字で書いた貼り付け先へ (同じボリューム)。根は本当のパスどうしで比べる (直しの 2 回目 T1): 割り当てたドライブの
        // 貼り付け先の本当のパスは UNC の形 (\\192.0.2.10\共有\案件B) で、元の親の本当のパス (\\192.0.2.10\共有) と根が同じ
        var facts = GoodFacts(sources: new[] { Dir(100) }, finalPath: @"\\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\192.0.2.10\共有");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, @"\\192.0.2.10\共有\案件A"), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_NoFacts_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, null, copyUndoEnabled: false));
    }

    [Theory]
    [InlineData(UndoReadKind.Present)]
    [InlineData(UndoReadKind.Unreachable)]
    [InlineData(UndoReadKind.TimedOut)]
    [InlineData(UndoReadKind.PathMissing)]
    public void Decide_Move_SameNameNotMissing_Shell(UndoReadKind kind)
    {
        var name = kind == UndoReadKind.Present ? FileRead(500) : new UndoRead(kind, false, false, 0, default, null, null);
        var facts = GoodFacts(sources: new[] { FileRead(100), FileRead(101) },
            names: new[] { UndoRead.Missing, name });
        var clip = Clip(Move, SrcFile, @"K:\共有\案件A\見積.xlsx");
        Assert.Equal(PasteRoute.Shell, DecideWithNames(clip, Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_SameNameUnreachable_Shell()
    {
        var facts = GoodFacts(names: new[] { UndoRead.Unreachable });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_SourceWithoutId_Shell()
    {
        var noId = new UndoRead(UndoReadKind.Present, false, false, 10, Created, null, null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(sources: new[] { noId }), copyUndoEnabled: false));
    }

    [Theory]
    [InlineData(UndoReadKind.Missing)]
    [InlineData(UndoReadKind.Unreachable)]
    [InlineData(UndoReadKind.TimedOut)]
    public void Decide_Move_SourceNotPresent_Shell(UndoReadKind kind)
    {
        var src = new UndoRead(kind, false, false, 0, default, null, null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(sources: new[] { src }), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_SourceIsReparsePoint_Shell()
    {
        var reparse = new UndoRead(UndoReadKind.Present, true, true, 0, Created, Id(100), null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFolder), Dest, GoodFacts(sources: new[] { reparse }), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_SourcesFewerThanTheClipboard_Shell()
    {
        // 2 つのパスに対して、元の項目の読みが 1 つしか無い (同じ名前の読みは 2 つそろっている。読み取りの側の食い違い)
        var clip = Clip(Move, SrcFile, @"K:\共有\案件A\見積.xlsx");
        var facts = GoodFacts(names: new[] { UndoRead.Missing, UndoRead.Missing });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(clip, Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_NamesFewerThanTheClipboard_Shell()
    {
        // 2 つのパスに対して、同じ名前の読みが 1 つしか無い (元の項目の読みは 2 つそろっている)
        var clip = Clip(Move, SrcFile, @"K:\共有\案件A\見積.xlsx");
        var facts = GoodFacts(sources: new[] { FileRead(100), FileRead(101) });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(clip, Dest, facts, copyUndoEnabled: false));
    }

    public static TheoryData<string> MissingLists() => new() { "Sources", "DestinationAncestors", "NamesAtDestination" };

    [Theory]
    [MemberData(nameof(MissingLists))]
    public void Decide_Move_AListIsNull_Shell_InsteadOfThrowing(string which)
    {
        // 型の宣言では null にならないが、判定の関数は「欠けていたら Shell」に倒す (M2)
        var good = GoodFacts();
        var facts = which switch
        {
            "Sources" => good with { Sources = null! },
            "DestinationAncestors" => good with { DestinationAncestors = null! },
            _ => good with { NamesAtDestination = null! },
        };
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationNotADirectory_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(destination: FileRead(10)), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationNotPresent_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(destination: UndoRead.Unreachable), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationWithoutId_Shell()
    {
        var noId = new UndoRead(UndoReadKind.Present, true, false, 0, Created, null, null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(destination: noId), copyUndoEnabled: false));
    }

    // ---- 先祖の番号 (V14) ----

    [Fact]
    public void Decide_Move_AnAncestorOfTheFinalPathIsTheSourceFolder_Shell()
    {
        // 文字列では案件A の外 (案件B) に見えるが、本当のパスの先祖の 1 つが、元のフォルダー (番号 100) と同じ物
        // 本当のパス K:\共有\案件B の先祖は K:\共有 と K:\ の 2 つ (数は合っている。番号だけが元のフォルダーと同じ)
        var facts = GoodFacts(sources: new[] { Dir(100) }, ancestors: new[] { Dir(100), Dir(1) });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFolder), Dest, facts, copyUndoEnabled: false));
    }

    // ---- 先祖の一覧の数と、貼り付け先の再解析点 (I1。契約は PasteFacts の説明) ----

    [Fact]
    public void Decide_Move_AncestorsEmpty_ButTheFinalPathHasTwoLevels_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(ancestors: Array.Empty<UndoRead>()), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AncestorsOneShort_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(ancestors: new[] { Dir(1) }), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AncestorsOneExtra_Shell()
    {
        var facts = GoodFacts(ancestors: new[] { Dir(1), Dir(2), Dir(3) });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationIsAReparsePoint_Shell()
    {
        var junction = new UndoRead(UndoReadKind.Present, true, true, 0, Created, Id(10), null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(destination: junction), copyUndoEnabled: false));
    }

    [Theory]
    [InlineData(@"案件B")]
    [InlineData("")]
    [InlineData(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\共有\案件B")]
    public void Decide_Move_FinalPathUnparsable_Shell(string finalPath)
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(finalPath: finalPath), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FinalPathWithDevicePrefix_CountMatches_OwnMove()
    {
        // \\?\K:\共有\案件B の頭を外すと 2 段 → 先祖 2 つ
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(finalPath: @"\\?\K:\共有\案件B"), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FinalPathUncWithDevicePrefix_CountMatches_OwnMove()
    {
        // \\?\UNC\192.0.2.10\共有\案件B → \\192.0.2.10\共有\案件B (共有の下 1 段) → 先祖は \\192.0.2.10\共有\ の 1 つ
        // K: は \\192.0.2.10\共有 の割り当てなので、元の親の本当のパスも同じ共有の形 (Codex 5 Z7 から、根が違い番号が同じファイルは Shell のため)
        var facts = GoodFacts(finalPath: @"\\?\UNC\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\?\UNC\192.0.2.10\共有\案件A");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FinalPathUncWithDevicePrefix_CountDoesNotMatch_Shell()
    {
        // 同じ本当のパスで、先祖が 2 つ (1 つ多い)。元の親の根は同じにして、数の違いだけで Shell になることを見る
        var facts = GoodFacts(finalPath: @"\\?\UNC\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1), Dir(2) },
            sourceParentFinalPath: @"\\?\UNC\192.0.2.10\共有\案件A");
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationIsADriveRoot_NoAncestors_OwnMove()
    {
        var facts = GoodFacts(finalPath: @"K:\", ancestors: Array.Empty<UndoRead>());
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFile), @"K:\", facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_DestinationIsADriveRoot_WithAnAncestor_Shell()
    {
        var facts = GoodFacts(finalPath: @"K:\", ancestors: new[] { Dir(1) });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), @"K:\", facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_TheDestinationItselfIsTheSourceFolder_Shell()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, destination: Dir(100));
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFolder), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FinalPathNull_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(finalPath: null), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AnAncestorUnreadable_Shell()
    {
        var facts = GoodFacts(ancestors: new[] { Dir(1), UndoRead.Unreachable });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AnAncestorWithoutId_Shell()
    {
        var noId = new UndoRead(UndoReadKind.Present, true, false, 0, Created, null, null);
        var facts = GoodFacts(ancestors: new[] { Dir(1), noId });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    // ---- 表: コピー ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Decide_Copy_CopyUndoDisabled_AlwaysShell(bool sameFolder)
    {
        var destination = sameFolder ? @"K:\共有\案件A" : Dest;
        var facts = GoodFacts(names: new[] { sameFolder ? FileRead(100) : UndoRead.Missing }, recyclable: true);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Copy, SrcFile), destination, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Copy_Recyclable_NoSameName_OwnCopy()
    {
        Assert.Equal(PasteRoute.OwnCopy, DecideWithNames(Clip(Copy, SrcFile), Dest, GoodFacts(recyclable: true), copyUndoEnabled: true));
    }

    [Fact]
    public void Decide_Copy_IntoTheSameFolder_OwnCopy()
    {
        // 同じフォルダーへのコピーでは、同じ名前の物 (元の項目そのもの) が在ってよい
        var facts = GoodFacts(names: new[] { FileRead(100) }, recyclable: true);
        Assert.Equal(PasteRoute.OwnCopy, DecideWithNames(Clip(Copy, SrcFile), @"K:\共有\案件A", facts, copyUndoEnabled: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Decide_Copy_NotRecyclable_Shell(bool? recyclable)
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Copy, SrcFile), Dest, GoodFacts(recyclable: recyclable), copyUndoEnabled: true));
    }

    [Fact]
    public void Decide_Copy_SameNamePresent_Shell()
    {
        var facts = GoodFacts(names: new[] { FileRead(500) }, recyclable: true);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Copy, SrcFile), Dest, facts, copyUndoEnabled: true));
    }

    [Fact]
    public void Decide_Copy_NoFacts_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Copy, SrcFile), @"K:\共有\案件A", null, copyUndoEnabled: true));
    }

    [Fact]
    public void Decide_Copy_FinalPathNull_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Copy, SrcFile), Dest, GoodFacts(finalPath: null, recyclable: true), copyUndoEnabled: true));
    }

    // ---- Codex 3a の直し ----

    private static ItemId IdOn(ulong volume, ulong file) => new(volume, file, Created);

    private static UndoRead DirOn(ulong volume, ulong file) => new(UndoReadKind.Present, true, false, 0, Created, IdOn(volume, file), null);

    private static UndoRead FileOn(ulong volume, ulong file) => new(UndoReadKind.Present, false, false, 10, Created, IdOn(volume, file), null);

    private const string UncFolder = @"\\192.0.2.10\作業\案件A";
    private const string UncShareRootDestination = @"\\192.0.2.10\受付";

    /// <summary>Q5: 元の根と、貼り付け先の本当のパスの根が違う。元の項目にフォルダーが在り、ボリュームの番号が同じ → Shell (共有の根が、その上の元のフォルダーを隠しうる)。</summary>
    [Fact]
    public void Decide_Move_FolderAcrossRoots_SameVolume_Shell()
    {
        var facts = GoodFacts(sources: new[] { DirOn(0x1234, 100) }, destination: DirOn(0x1234, 10), finalPath: UncShareRootDestination, ancestors: Array.Empty<UndoRead>(),
            sourceParentFinalPath: @"\\192.0.2.10\作業");
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, UncFolder), UncShareRootDestination, facts, copyUndoEnabled: false));
    }

    // ---- 直しの 2 回目 T1: 根は、元の親の本当のパスと、貼り付け先の本当のパスで比べる ----

    private const string MappedFolder = @"K:\共有\案件A\下書き";
    private const string MappedDestination = @"K:\共有\案件B";

    /// <summary>割り当てたドライブの同じ共有の中のフォルダーの移動: 本当のパスはどちらも UNC の形で、根が同じ → 自前の道 (書いてあるパスの根 K:\ とは比べない)。</summary>
    [Fact]
    public void Decide_Move_MappedDriveFolder_ResolvedRootsMatch_SameVolume_OwnMove()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, finalPath: @"\\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\192.0.2.10\共有\案件A");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, MappedFolder), MappedDestination, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_Folder_ResolvedRootsDiffer_SameVolume_Shell()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, finalPath: @"\\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\192.0.2.10\作業\案件A");
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, MappedFolder), MappedDestination, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_Folder_ResolvedRootsDiffer_OtherVolume_OwnMove()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, destination: DirOn(0x9999, 10), finalPath: @"\\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\192.0.2.10\作業\案件A");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, MappedFolder), MappedDestination, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_Folder_SourceParentFinalPathUnknown_SameVolume_Shell()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, sourceParentFinalPath: null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFolder), Dest, facts, copyUndoEnabled: false));
    }

    /// <summary>
    /// Codex 4 U5・U8: 元の親の本当のパスが読めないときは、ボリュームの番号が違っても・ファイルだけでも Shell (同じボリュームの中の移動かを決められない)。
    /// 前の期待値は OwnMove (直しの 2 回目 T1 では、フォルダーの条件にだけ使っていた)。
    /// </summary>
    [Fact]
    public void Decide_Move_Folder_SourceParentFinalPathUnknown_OtherVolume_Shell()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, destination: DirOn(0x9999, 10), sourceParentFinalPath: null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFolder), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FilesOnly_SourceParentFinalPathUnknown_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(sourceParentFinalPath: null), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FilesOnly_SourceParentFinalPathUnparsable_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(sourceParentFinalPath: @"\\?\Volume{0000}\共有"), copyUndoEnabled: false));
    }

    [Fact]
    public void ResolvedRoot_DriveAndUnc_AndDevicePrefix()
    {
        Assert.Equal(@"K:\", PasteRouting.ResolvedRootOf(@"\\?\k:\共有\案件A"));
        Assert.Equal(@"\\192.0.2.10\共有\", PasteRouting.ResolvedRootOf(@"\\?\UNC\192.0.2.10\共有\案件A"));
        Assert.Null(PasteRouting.ResolvedRootOf(null));
        Assert.True(PasteRouting.SameResolvedRoot(@"K:\共有", @"k:\別"));
        Assert.False(PasteRouting.SameResolvedRoot(@"\\192.0.2.10\共有\a", @"\\192.0.2.10\作業\a"));
    }

    [Fact]
    public void Decide_Move_Folder_SourceParentFinalPathWithDevicePrefix_IsParsed()
    {
        var facts = GoodFacts(sources: new[] { Dir(100) }, finalPath: @"\\?\UNC\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\?\UNC\192.0.2.10\共有\案件A");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, MappedFolder), MappedDestination, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FolderAcrossRoots_OtherVolume_OwnMove()
    {
        var facts = GoodFacts(sources: new[] { DirOn(0x1234, 100) }, destination: DirOn(0x9999, 10), finalPath: UncShareRootDestination, ancestors: Array.Empty<UndoRead>());
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, UncFolder), UncShareRootDestination, facts, copyUndoEnabled: false));
    }

    /// <summary>
    /// Codex 5 Z7: 根が違い、ボリュームの番号が同じなら、ファイルだけでも Shell (別の共有の間の移動は、戻したあとの確かめが番号の違いを
    /// 「別の物かもしれない」と読みうるので、自前の道に載せない)。前の期待値は OwnMove (Codex 4 U8 で、ファイルだけは自前の道にしていた)。
    /// </summary>
    [Fact]
    public void Decide_Move_FilesOnlyAcrossRoots_SameVolume_Shell()
    {
        var facts = GoodFacts(sources: new[] { FileOn(0x1234, 100) }, destination: DirOn(0x1234, 10), finalPath: UncShareRootDestination, ancestors: Array.Empty<UndoRead>(),
            sourceParentFinalPath: @"\\192.0.2.10\作業");
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, @"\\192.0.2.10\作業\見積.xlsx"), UncShareRootDestination, facts, copyUndoEnabled: false));
    }

    /// <summary>Codex 5 Z7 の見張り: 根が違い、ボリュームの番号が全部違うファイルだけ → 自前の道 (本当に別のボリューム)。</summary>
    [Fact]
    public void Decide_Move_FilesOnlyAcrossRoots_OtherVolume_OwnMove()
    {
        var facts = GoodFacts(sources: new[] { FileOn(0x1234, 100) }, destination: DirOn(0x9999, 10), finalPath: UncShareRootDestination, ancestors: Array.Empty<UndoRead>(),
            sourceParentFinalPath: @"\\192.0.2.10\作業");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, @"\\192.0.2.10\作業\見積.xlsx"), UncShareRootDestination, facts, copyUndoEnabled: false));
    }

    /// <summary>Codex 5 Z7 の見張り: 根が同じ (本当のパスで) ファイルだけ、ボリュームの番号も同じ → 自前の道 (名前の付け替え)。</summary>
    [Fact]
    public void Decide_Move_FilesOnlySameResolvedRoot_SameVolume_OwnMove()
    {
        var facts = GoodFacts(sources: new[] { FileOn(0x1234, 100) }, destination: DirOn(0x1234, 10), finalPath: @"\\192.0.2.10\共有\案件B", ancestors: new[] { Dir(1) },
            sourceParentFinalPath: @"\\192.0.2.10\共有\案件A");
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFile), Dest, facts, copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_FolderSameRoot_SameVolume_OwnMove()
    {
        // 根が同じなら、先祖の番号の比べが同じ根までを見ている (今までどおり)
        var facts = GoodFacts(sources: new[] { Dir(100) });
        Assert.Equal(PasteRoute.OwnMove, DecideWithNames(Clip(Move, SrcFolder), Dest, facts, copyUndoEnabled: false));
    }

    /// <summary>Q6: 先祖は、再解析点でないフォルダーだけ。</summary>
    [Fact]
    public void Decide_Move_AncestorIsAReparsePoint_Shell()
    {
        var reparse = new UndoRead(UndoReadKind.Present, true, true, 0, Created, Id(1), null);
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(ancestors: new[] { reparse, Dir(2) }), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_AncestorIsNotAFolder_Shell()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, SrcFile), Dest, GoodFacts(ancestors: new[] { Dir(1), FileRead(2) }), copyUndoEnabled: false));
    }

    /// <summary>Q7: 大文字と小文字だけ違う親は、「同じフォルダー」とも「別のフォルダー」とも言えない → Shell (黙って捨てない)。</summary>
    [Fact]
    public void Decide_Move_ParentDiffersOnlyInCase_Shell_NotNothing()
    {
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, @"K:\共有\Team\A.txt"), @"K:\共有\team", GoodFacts(), copyUndoEnabled: false));
    }

    [Fact]
    public void FormOk_SourcesUnderParentsDifferingOnlyInCase_Fails()
    {
        Assert.False(PasteRouting.FormOk(Clip(Move, @"K:\共有\Team\A.txt", @"K:\共有\team\B.txt"), Dest, out _, out _));
    }

    [Fact]
    public void FormOk_DriveLetterCaseOnly_IsStillTheSameFolder()
    {
        // ドライブの文字は大文字と小文字を区別しない (同じフォルダー → Nothing のまま)
        Assert.Equal(PasteRoute.Nothing, DecideWithNames(Clip(Move, @"k:\共有\案件A\報告書.txt"), @"K:\共有\案件A", null, copyUndoEnabled: false));
    }

    /// <summary>Q8 の 1: 保存されている名前が、クリップボードのパスの最後の段と序数で同じでなければ Shell (8.3 の短い名前、綴りの違い、読めていない)。</summary>
    [Theory]
    [InlineData("報告~1.TXT")]
    [InlineData("報告書.TXT")]
    [InlineData(null)]
    public void Decide_Move_StoredNameDiffersFromTheClipboardName_Shell(string? stored)
    {
        var source = FileRead(100) with { StoredName = stored };
        Assert.Equal(PasteRoute.Shell, PasteRouting.Decide(Clip(Move, SrcFile), Dest, GoodFacts(sources: new[] { source }), copyUndoEnabled: false));
    }

    [Fact]
    public void Decide_Move_StoredNameMatches_OwnMove()
    {
        var source = FileRead(100) with { StoredName = "報告書.txt" };
        Assert.Equal(PasteRoute.OwnMove, PasteRouting.Decide(Clip(Move, SrcFile), Dest, GoodFacts(sources: new[] { source }), copyUndoEnabled: false));
    }

    /// <summary>Q8 の 2: 同じ物の 2 つの書き方 (番号が重なる) → Shell。</summary>
    [Fact]
    public void Decide_Move_TwoSpellingsOfTheSameObject_Shell()
    {
        var facts = GoodFacts(sources: new[] { FileRead(100), FileRead(100) }, names: new[] { UndoRead.Missing, UndoRead.Missing });
        Assert.Equal(PasteRoute.Shell, DecideWithNames(Clip(Move, @"K:\共有\案件A\Long filename.txt", @"K:\共有\案件A\LONGFI~1.TXT"), Dest, facts, copyUndoEnabled: false));
    }

    /// <summary>Q8 の 3: 末尾が「.」か空白の段は、元の項目も貼り付け先も満たさない。</summary>
    [Theory]
    [InlineData(@"K:\共有\案件A\報告書.txt.", Dest)]
    [InlineData(@"K:\共有\案件A \報告書.txt", Dest)]
    [InlineData(SrcFile, @"K:\共有\案件B.")]
    [InlineData(SrcFile, @"K:\共有 \案件B")]
    [InlineData(@"\\192.0.2.10.\共有\報告書.txt", Dest)]
    public void FormOk_SegmentEndingWithADotOrASpace_Fails(string source, string destination)
    {
        Assert.False(PasteRouting.FormOk(Clip(Move, source), destination, out _, out _));
    }
}
