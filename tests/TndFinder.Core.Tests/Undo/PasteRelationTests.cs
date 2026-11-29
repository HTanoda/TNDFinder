using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

/// <summary>
/// 0.3.2 Q01: 切り取りの貼り付けが、走っている自前の移動と関わりが在るか (<see cref="PasteRouting.RelatedToRunning"/>)。パスは架空の物。
/// 走っている移動は、<c>K:\共有\案件A\報告書.txt</c> と <c>K:\共有\案件A\下書き</c> を <c>K:\共有\案件B</c> へ移している。
/// </summary>
public class PasteRelationTests
{
    private const string RunSrcFile = @"K:\共有\案件A\報告書.txt";
    private const string RunSrcFolder = @"K:\共有\案件A\下書き";
    private const string RunDest = @"K:\共有\案件B";

    private static readonly (IReadOnlyList<string> Sources, string Destination)[] Running =
        { (new[] { RunSrcFile, RunSrcFolder }, RunDest) };

    private static bool Related(string destination, params string[] sources) =>
        PasteRouting.RelatedToRunning(sources, destination, Running);

    [Theory]
    // 元が、走っている元と同じ
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件A\報告書.txt")]
    // 元が、走っている元の子
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件A\下書き\見積.xlsx")]
    // 元が、走っている元の親
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件A")]
    // 元が、行き先のパスそのもの・その子
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件B\下書き")]
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件B\下書き\見積.xlsx")]
    // 貼り付け先が、走っている元そのもの・その下
    [InlineData(@"K:\共有\案件A\下書き", @"K:\共有\案件D\見積.xlsx")]
    [InlineData(@"K:\共有\案件A\下書き\古い", @"K:\共有\案件D\見積.xlsx")]
    // 貼り付け先が、行き先のパスそのもの・その下
    [InlineData(@"K:\共有\案件B\下書き", @"K:\共有\案件D\見積.xlsx")]
    [InlineData(@"K:\共有\案件B\下書き\古い", @"K:\共有\案件D\見積.xlsx")]
    // 大文字と小文字の違い・末尾の「\」
    [InlineData(@"K:\共有\案件C", @"k:\共有\案件a\下書き\")]
    [InlineData(@"k:\共有\案件b\下書き\", @"K:\共有\案件D\見積.xlsx")]
    // 走っている移動の貼り付け先のフォルダーそのものを切り取る (行き先のパスの親)
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件B")]
    // できる物が、走っている移動の行き先のパスと同じ (同じ貼り付け先へ、同じ名前の物)
    [InlineData(@"K:\共有\案件B", @"K:\共有\案件D\報告書.txt")]
    [InlineData(@"K:\共有\案件B\", @"K:\共有\案件D\下書き")]
    // できる物が、走っている元と同じ (走っている元の親へ、同じ名前の物)
    [InlineData(@"K:\共有\案件A", @"K:\共有\案件D\下書き")]
    public void Related_WhenTouchingTheSameTree(string destination, string source) =>
        Assert.True(Related(destination, source));

    [Theory]
    // 別のフォルダーの別の物
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件D\見積.xlsx")]
    // 同じ貼り付け先のフォルダーへ、別の物
    [InlineData(@"K:\共有\案件B", @"K:\共有\案件D\見積.xlsx")]
    [InlineData(@"K:\共有\案件B\", @"K:\共有\案件D\見積.xlsx")]
    // 同じ元のフォルダーの、別の物
    [InlineData(@"K:\共有\案件B", @"K:\共有\案件A\見積.xlsx")]
    // 名前の頭が同じだけの物 (案件A と 案件AB、下書き と 下書き2)
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件AB")]
    [InlineData(@"K:\共有\案件A\下書き2", @"K:\共有\案件D\見積.xlsx")]
    [InlineData(@"K:\共有\案件C", @"K:\共有\案件B\下書き2")]
    // 走っている元の親のフォルダーへ、別の物を貼り付ける
    [InlineData(@"K:\共有\案件A", @"K:\共有\案件D\見積.xlsx")]
    public void NotRelated_WhenApart(string destination, string source) =>
        Assert.False(Related(destination, source));

    [Fact]
    public void NotRelated_WhenNothingIsRunning() =>
        Assert.False(PasteRouting.RelatedToRunning(new[] { RunSrcFile }, RunDest, Array.Empty<(IReadOnlyList<string>, string)>()));

    [Fact]
    public void Related_WhenOneOfSeveralSourcesTouches() =>
        Assert.True(Related(@"K:\共有\案件C", @"K:\共有\案件D\見積.xlsx", @"K:\共有\案件A\報告書.txt"));

    [Fact]
    public void Related_WhenAnyOfSeveralRunningMovesTouches()
    {
        var running = new (IReadOnlyList<string> Sources, string Destination)[]
        {
            (new[] { @"K:\共有\案件D\見積.xlsx" }, @"K:\共有\案件E"),
            (new[] { RunSrcFile }, RunDest),
        };
        Assert.True(PasteRouting.RelatedToRunning(new[] { @"K:\共有\案件B\報告書.txt" }, @"K:\共有\案件C", running));
    }

    // ---- 物の番号で見る版 (0.3.2 の再レビュー M1)。番号は架空。走っている移動: 元 100・101 → 貼り付け先 200 (先祖 201・202) ----

    private static ItemId N(ulong file) => new(0x1234, file, new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero));

    private static readonly (IReadOnlyList<ItemId> SourceIds, ItemId DestinationId, IReadOnlyList<ItemId> DestinationAncestorIds)[] RunningIds =
        { (new[] { N(100), N(101) }, N(200), new[] { N(201), N(202) }) };

    private static bool RelatedIds(ItemId[] sources, ItemId destination, params ItemId[] ancestors) =>
        PasteRouting.RelatedByIds(sources, destination, ancestors, RunningIds);

    [Fact]
    public void RelatedByIds_WhenPastingIntoAMovingItem()
    {
        // 貼り付け先そのものが、走っている元 (ジャンクション越し・別の綴り)
        Assert.True(RelatedIds(new[] { N(300) }, N(101), N(400)));
        // 貼り付け先の先祖が、走っている元
        Assert.True(RelatedIds(new[] { N(300) }, N(500), N(101), N(400)));
    }

    [Fact]
    public void RelatedByIds_WhenTheSameItemIsCutUnderAnotherSpelling() =>
        Assert.True(RelatedIds(new[] { N(300), N(100) }, N(500), N(400)));

    [Theory]
    [InlineData(200ul)]
    [InlineData(201ul)]
    [InlineData(202ul)]
    public void RelatedByIds_WhenCuttingTheRunningDestinationOrItsParent(ulong file) =>
        Assert.True(RelatedIds(new[] { N(file) }, N(500), N(400)));

    [Fact]
    public void NotRelatedByIds_WhenNoIdMatches() =>
        Assert.False(RelatedIds(new[] { N(300) }, N(500), N(400), N(401)));

    [Fact]
    public void NotRelatedByIds_WhenOnlyUnreadIdsMeet()
    {
        var running = new (IReadOnlyList<ItemId>, ItemId, IReadOnlyList<ItemId>)[] { (new[] { default(ItemId) }, default, new[] { default(ItemId) }) };
        Assert.False(PasteRouting.RelatedByIds(new[] { default(ItemId) }, default, new[] { default(ItemId) }, running));
    }

    [Fact]
    public void NotRelatedByIds_WhenNothingIsRunning() =>
        Assert.False(PasteRouting.RelatedByIds(new[] { N(100) }, N(200), new[] { N(201) },
            Array.Empty<(IReadOnlyList<ItemId>, ItemId, IReadOnlyList<ItemId>)>()));

    // ---- 同じボリュームで根の綴りが違う・同じ貼り付け先へ同じ名前 (0.3.3。Codex 6 の指摘 1・2)。番号は架空 ----
    // 走っている移動: \\server1\作業\案件A (ボリューム 7) → M:\保管 (ボリューム 8)

    private static ItemId V(ulong volume, ulong file) => new(volume, file, new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero));

    private static bool RelatedOnVolume(string source, ItemId sourceId, string destination, ItemId destinationId,
        string runSource = @"\\server1\作業\案件A", ItemId? runSourceId = null, string runDestination = @"M:\保管", ItemId? runDestinationId = null) =>
        PasteRouting.RelatedOnSameVolume(new[] { source }, new[] { sourceId }, destination, destinationId,
            new (IReadOnlyList<string>, IReadOnlyList<ItemId>, string, ItemId)[]
            {
                (new[] { runSource }, new[] { runSourceId ?? V(7, 100) }, runDestination, runDestinationId ?? V(8, 200)),
            });

    [Fact]
    public void RelatedOnSameVolume_WhenTheDestinationIsTheRunningSourceVolumeUnderAnotherRoot() =>
        Assert.True(RelatedOnVolume(@"L:\別\見積.xlsx", V(9, 300), @"\\server1\受付箱", V(7, 400)));

    [Fact]
    public void RelatedOnSameVolume_WhenTheSourceIsTheRunningSourceVolumeUnderAnotherRoot() =>
        Assert.True(RelatedOnVolume(@"\\server1\受付箱\見積.xlsx", V(7, 301), @"L:\別", V(9, 401)));

    [Fact]
    public void RelatedOnSameVolume_WhenTheDestinationIsTheRunningDestinationVolumeUnderAnotherRoot() =>
        Assert.True(RelatedOnVolume(@"L:\別\見積.xlsx", V(9, 300), @"N:\保管\受付", V(8, 402)));

    [Fact]
    public void NotRelatedOnSameVolume_WhenTheVolumesDiffer() =>
        Assert.False(RelatedOnVolume(@"L:\別\見積.xlsx", V(9, 300), @"\\server2\受付箱", V(10, 403)));

    [Fact]
    public void NotRelatedOnSameVolume_WhenTheRootIsTheSame() =>
        // 同じ根の下の、別のフォルダーの別の物 (利用者の申告 Q01 の形。並んで走る)
        Assert.False(RelatedOnVolume(@"\\SERVER1\作業\案件B\見積.xlsx", V(7, 302), @"\\server1\作業\案件C", V(7, 404)));

    [Fact]
    public void NotRelatedOnSameVolume_WhenOnlyUnreadIdsMeet() =>
        Assert.False(RelatedOnVolume(@"L:\別\見積.xlsx", default, @"\\server1\受付箱", default, runSourceId: default(ItemId), runDestinationId: default(ItemId)));

    [Fact]
    public void RelatedOnSameVolume_WhenARootCannotBeMade() =>
        Assert.True(RelatedOnVolume(@"別\見積.xlsx", V(9, 300), @"L:\別", V(9, 401)));

    [Fact]
    public void NotRelatedOnSameVolume_WhenNothingIsRunning() =>
        Assert.False(PasteRouting.RelatedOnSameVolume(new[] { @"L:\別\見積.xlsx" }, new[] { V(7, 300) }, @"\\server1\受付箱", V(7, 400),
            Array.Empty<(IReadOnlyList<string>, IReadOnlyList<ItemId>, string, ItemId)>()));

    // 指摘 2: 走っている移動 K:\共有\案件A\Report.txt → K:\共有\案件B (番号 1:200)。同じ貼り付け先を、別の綴り K:\近道\案件B で開いている
    [Fact]
    public void RelatedOnSameVolume_WhenTheSameDestinationGetsTheSameName() =>
        Assert.True(RelatedOnVolume(@"K:\共有\案件C\report.TXT", V(1, 300), @"K:\近道\案件B", V(1, 200),
            @"K:\共有\案件A\Report.txt", V(1, 100), @"K:\共有\案件B", V(1, 200)));

    [Fact]
    public void NotRelatedOnSameVolume_WhenTheSameDestinationGetsAnotherName() =>
        Assert.False(RelatedOnVolume(@"K:\共有\案件C\見積.xlsx", V(1, 300), @"K:\近道\案件B", V(1, 200),
            @"K:\共有\案件A\Report.txt", V(1, 100), @"K:\共有\案件B", V(1, 200)));

    // ---- 同じサーバーの別の共有 (0.3.3 の再レビュー I1。ボリュームの番号は見ない)。パスは架空 ----

    private static bool AcrossShares(string?[] mine, params string?[] running) =>
        PasteRouting.RelatedAcrossShares(mine, new[] { running });

    [Fact]
    public void RelatedAcrossShares_WhenTheSameServerHasAnotherShare() =>
        // 走っている元 \\server1\作業\案件A、貼り付け先 \\server1\受付箱 (ボリュームの番号が違っても)
        Assert.True(AcrossShares(new[] { @"L:\別\見積.xlsx", @"\\server1\受付箱" }, @"\\server1\作業\案件A", @"M:\保管"));

    [Fact]
    public void RelatedAcrossShares_WhenTheServerNameDiffersOnlyInCase() =>
        Assert.True(AcrossShares(new[] { @"\\SERVER1\受付箱" }, @"\\server1\作業\案件A"));

    [Fact]
    public void RelatedAcrossShares_WhenTheFinalPathsShowTheSameServer() =>
        // 綴りは割り当てたドライブ K:\ と Q:\。本当のパスが同じサーバーの別の共有
        Assert.True(AcrossShares(new[] { @"Q:\見積.xlsx", @"K:\共有\案件C", @"\\?\UNC\server1\受付箱\案件C" },
            @"K:\作業\案件A", @"\\?\UNC\server1\作業"));

    [Fact]
    public void NotRelatedAcrossShares_WhenTheSameShare() =>
        Assert.False(AcrossShares(new[] { @"\\server1\作業\案件B\見積.xlsx", @"\\Server1\作業\案件C" }, @"\\server1\作業\案件A", @"\\server1\作業\案件D"));

    [Fact]
    public void NotRelatedAcrossShares_WhenAnotherServer() =>
        Assert.False(AcrossShares(new[] { @"\\server2\受付箱" }, @"\\server1\作業\案件A"));

    [Fact]
    public void NotRelatedAcrossShares_WhenLocalDrives() =>
        Assert.False(AcrossShares(new[] { @"C:\作業\見積.xlsx", @"D:\受付箱", @"\\?\D:\受付箱" }, @"C:\作業\案件A", @"E:\保管", @"\\?\E:\保管"));

    [Fact]
    public void NotRelatedAcrossShares_WhenFinalPathsAreMissingOrUnparsable() =>
        Assert.False(AcrossShares(new[] { @"K:\受付箱", null, "", @"\\?\Volume{0000}\受付箱" }, @"\\server1\作業\案件A", null, ""));

    // ---- 同じ名前を、根の違う 2 つのネットワークの貼り付け先へ (0.3.4。Codex 7 の指摘 N1)。パスは架空 ----

    // 走っている移動: C:\作業\報告.xlsx と C:\作業\見積.xlsx を runDestination (本当のパスは runFinal) へ
    private static bool SameNameElsewhere(string source, string destination, string? final, string runDestination, string? runFinal) =>
        PasteRouting.RelatedBySameNameOnAnotherNetworkRoot(new[] { source }, destination, final,
            new (IReadOnlyList<string>, string, string?)[] { (new[] { @"C:\作業\報告.xlsx", @"C:\作業\見積.xlsx" }, runDestination, runFinal) });

    [Fact]
    public void RelatedBySameName_WhenTheServerIsKnownByAnotherName() =>
        // サーバーの別名で、同じフォルダーが 2 つの共有に見えている形 (綴りでも番号でも、同じ場所と言い切れない)
        Assert.True(SameNameElsewhere(@"E:\別\報告.xlsx", @"\\nas.example.test\受付箱", null, @"\\nas\作業\受付", null));

    [Fact]
    public void RelatedBySameName_WhenOnlyTheCaseOfTheNameDiffers() =>
        Assert.True(SameNameElsewhere(@"E:\別\報告.XLSX", @"\\nas.example.test\受付箱", null, @"\\nas\作業\受付", null));

    [Fact]
    public void RelatedBySameName_WhenTheFinalPathsShowDifferentNetworkRoots() =>
        // 綴りは割り当てたドライブ。本当のパスが、別のサーバーの名前
        Assert.True(SameNameElsewhere(@"E:\別\報告.xlsx", @"Q:\受付箱", @"\\?\UNC\nas.example.test\受付箱",
            @"K:\受付", @"\\?\UNC\nas\作業\受付"));

    [Fact]
    public void NotRelatedBySameName_WhenTheNameIsDifferent() =>
        Assert.False(SameNameElsewhere(@"E:\別\議事録.docx", @"\\nas.example.test\受付箱", null, @"\\nas\作業\受付", null));

    [Fact]
    public void NotRelatedBySameName_WhenTheDestinationsShareARoot() =>
        // 同じ共有の中 (綴りの根が同じ、か、本当のパスの根が同じ) は、ほかの判定に任せる
        Assert.False(SameNameElsewhere(@"E:\別\報告.xlsx", @"\\nas\作業\保管", null, @"\\nas\作業\受付", null)
            || SameNameElsewhere(@"E:\別\報告.xlsx", @"Q:\保管", @"\\?\UNC\nas\作業\保管", @"\\nas\作業\受付", null));

    [Fact]
    public void NotRelatedBySameName_WhenADestinationIsALocalDrive() =>
        Assert.False(SameNameElsewhere(@"E:\別\報告.xlsx", @"D:\受付箱", @"\\?\D:\受付箱", @"\\nas\作業\受付", null)
            || SameNameElsewhere(@"E:\別\報告.xlsx", @"\\nas.example.test\受付箱", null, @"D:\受付", @"\\?\D:\受付"));

    [Fact]
    public void NotRelatedBySameName_WhenNothingIsRunning() =>
        Assert.False(PasteRouting.RelatedBySameNameOnAnotherNetworkRoot(new[] { @"E:\別\報告.xlsx" }, @"\\nas.example.test\受付箱", null,
            Array.Empty<(IReadOnlyList<string>, string, string?)>()));

    // ---- つながった項目を持ちうる元 (0.3.3。Codex 6 の指摘 3) ----

    [Theory]
    [InlineData(@"K:\共有\案件C\報告.html")]
    [InlineData(@"K:\共有\案件C\報告.HTM")]
    [InlineData(@"K:\共有\案件C\報告_files")]
    [InlineData(@"K:\共有\案件C\報告.files\")]
    [InlineData(@"K:\共有\案件C\報告-Files")]
    public void MayHaveConnectedItems_WhenAWebPageOrItsFolder(string source) =>
        Assert.True(PasteRouting.MayHaveConnectedItems(new[] { @"K:\共有\案件C\見積.xlsx", source }));

    [Theory]
    [InlineData(@"K:\共有\案件C\報告.txt")]
    [InlineData(@"K:\共有\案件C\html")]
    [InlineData(@"K:\共有\案件C\files")]
    [InlineData(@"K:\共有\案件C\報告.html.txt")]
    public void NoConnectedItems_WhenOtherNames(string source) =>
        Assert.False(PasteRouting.MayHaveConnectedItems(new[] { source }));

    // ---- 比べる回数の上限 (0.3.3。Codex 6 の指摘 7) ----

    private static bool ManyApart(int count)
    {
        var sources = Enumerable.Range(0, count).Select(i => $@"K:\共有\案件C\資料{i}.txt").ToArray();
        var runSources = Enumerable.Range(0, count).Select(i => $@"K:\共有\案件E\見積{i}.xlsx").ToArray();
        return PasteRouting.RelatedToRunning(sources, @"K:\共有\案件D",
            new (IReadOnlyList<string>, string)[] { (runSources, @"K:\共有\案件F") });
    }

    [Fact]
    public void Related_WhenComparisonsExceedTheLimit()
    {
        // (400 + 400) × (400 + 400) = 640,000 > 100,000
        Assert.True((400L * 2) * (400L * 2) > PasteRouting.MaxSpellingComparisons);
        Assert.True(ManyApart(400));
    }

    [Fact]
    public void NotRelated_WhenComparisonsAreJustUnderTheLimit()
    {
        // (158 + 158) × (158 + 158) = 99,856 ≦ 100,000
        Assert.True((158L * 2) * (158L * 2) <= PasteRouting.MaxSpellingComparisons);
        Assert.False(ManyApart(158));
    }
}
