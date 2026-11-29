using TndFinder.Core.Undo;

namespace TndFinder.Shell.Tests;

/// <summary>
/// <see cref="UndoCapture"/> を、読み取りの口を差し替えて直接呼ぶ (Codex 1 回目 A・B・E・F・H・I)。ファイルには触れない (パスは架空)。
/// </summary>
public sealed class UndoCaptureTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly ItemId IdA = new(1, 100, T0);
    private static readonly ItemId IdB = new(1, 101, T0);
    private static readonly ItemId IdP = new(1, 7, T0);

    private const string Parent = @"K:\共有\案件A";
    private const string Source = @"K:\共有\案件A\見積.xlsx";
    private const string After = @"K:\共有\案件A\見積2.xlsx";

    private static UndoRead FileOf(ItemId id) => new(UndoReadKind.Present, false, false, 10, T0, id, null);

    private static UndoRead Folder(ItemId id, bool reparse = false) => new(UndoReadKind.Present, true, reparse, 0, T0, id, null);

    /// <summary>架空の読み取り。操作の前の読みと、通知の中の読みを別々に答え、呼ばれ方を控える。</summary>
    private sealed class Fake
    {
        public Dictionary<string, UndoRead> Pre { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, UndoRead> Notice { get; } = new(StringComparer.Ordinal);

        public List<string[]> Batches { get; } = new();

        public List<TimeSpan> Limits { get; } = new();

        public List<string> NoticeReads { get; } = new();

        public Func<string, UndoRead>? NoticeOverride { get; set; }

        public UndoCapture.Readers Readers(TimeSpan? budget = null) => new(
            (paths, limit) =>
            {
                lock (Batches)
                {
                    Batches.Add(paths.ToArray());
                    Limits.Add(limit);
                }
                return paths.Select(p => Pre.TryGetValue(p, out var r) ? r : UndoRead.Missing).ToArray();
            },
            p =>
            {
                lock (NoticeReads)
                {
                    NoticeReads.Add(p);
                }
                return NoticeOverride is { } o ? o(p) : Notice.TryGetValue(p, out var r) ? r : UndoRead.Missing;
            },
            _ => UndoStamp.EmptyChildNames,
            UndoCapture.PreReadLimit,
            budget ?? UndoCapture.NoticeReadBudget);
    }

    private static Fake Renamed(ItemId before, ItemId inNotice, UndoRead? parent = null)
    {
        var fake = new Fake();
        fake.Pre[Source] = FileOf(before);
        fake.Pre[Parent] = parent ?? Folder(IdP);
        fake.Notice[After] = FileOf(inNotice);
        return fake;
    }

    // ---- A: 操作の前の番号と、通知の中で読んだ番号が同じときだけ ----

    [Fact]
    public void Rename_SameIdBeforeAndInNotice_MakesItem()
    {
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        var item = capture.ItemAt(0);
        Assert.NotNull(item);
        Assert.Equal(IdA, item!.Stamp.Id);
        Assert.Equal(IdP, item.BeforeParent);
    }

    [Fact]
    public void Rename_NoticeReadsAnotherObject_NoItem()
    {
        var fake = Renamed(IdA, IdB);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        Assert.Null(capture.ItemAt(0));
    }

    [Fact]
    public void Rename_SameNumbersButOtherCreationTime_NoItem()
    {
        var fake = Renamed(IdA, IdA with { Created = T0.AddSeconds(1) });
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        Assert.Null(capture.ItemAt(0));
    }

    [Fact]
    public void Rename_SourceNotReadBeforeOperation_NoItem()
    {
        var fake = Renamed(IdA, IdA);
        fake.Pre[Source] = UndoRead.TimedOut;
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        Assert.Null(capture.ItemAt(0));
    }

    [Fact]
    public void Delete_BinItemIsAnotherObject_CountsNotRecycled()
    {
        const string bin = @"K:\$RECYCLE.BIN\S-1-5-21-0\$R000001.xlsx";
        var fake = Renamed(IdA, IdA);
        fake.Notice[bin] = FileOf(IdB);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, bin);

        var (recycled, notRecycled) = capture.Recycled();
        Assert.Empty(recycled);
        Assert.Equal(1, notRecycled);
    }

    // ---- B: 親が再解析点なら記録に入れない ----

    [Fact]
    public void Rename_ParentIsReparsePoint_NoItem()
    {
        var fake = Renamed(IdA, IdA, parent: Folder(IdP, reparse: true));
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        Assert.Null(capture.ItemAt(0));
    }

    // ---- E: 一字一句同じパスを先に。畳んで 2 つ以上なら当てない ----

    private const string Upper = @"K:\共有\案件A\Report.txt";
    private const string Lower = @"K:\共有\案件A\report.txt";

    [Fact]
    public void Match_ExactSpellingWinsOverFoldedMatch()
    {
        var capture = UndoCapture.ForItems(new[] { Upper, Lower }, new Fake().Readers());

        var slot = capture.OnPost(Lower, 0, null);

        Assert.Same(capture.Slots[1], slot);
        Assert.False(capture.Slots[0].Notified);
        Assert.True(capture.Slots[1].Notified);
    }

    [Fact]
    public void Match_FoldedMatchOnTwoSlots_TakesNeither()
    {
        var capture = UndoCapture.ForItems(new[] { Upper, Lower }, new Fake().Readers());

        var slot = capture.OnPost(@"K:\共有\案件A\REPORT.txt", 0, null);

        Assert.Null(slot);
        Assert.False(capture.Slots[0].Notified);
        Assert.False(capture.Slots[1].Notified);
    }

    /// <summary>見張り: 1 つだけに当たる畳んだ一致は、今までどおり当てる (ドライブの文字の書き方の違いなど)。</summary>
    [Fact]
    public void Match_FoldedMatchOnOneSlot_TakesIt()
    {
        var capture = UndoCapture.ForItems(new[] { Upper }, new Fake().Readers());

        Assert.Same(capture.Slots[0], capture.OnPost(@"k:\共有\案件A\REPORT.txt", 0, null));
    }

    // ---- F: 操作の前の読みは同じパスを 1 回、上限つき。通知の中の読みは合計の上限 ----

    [Fact]
    public void PreRead_SameParentOnce_OneBatchWithTheLimit()
    {
        var sources = new[] { @"K:\共有\案件A\a.txt", @"K:\共有\案件A\b.txt", @"K:\共有\案件A\c.txt" };
        var fake = new Fake();
        var capture = UndoCapture.ForItems(sources, fake.Readers());

        capture.ReadBeforeOperation();

        var batch = Assert.Single(fake.Batches);
        Assert.Equal(4, batch.Length);
        Assert.Single(batch, p => p == Parent);
        Assert.Equal(TimeSpan.FromSeconds(3), Assert.Single(fake.Limits));
    }

    [Fact]
    public void PreRead_ParentTimedOut_NoItem()
    {
        var fake = Renamed(IdA, IdA, parent: UndoRead.TimedOut);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        Assert.Null(capture.ItemAt(0));
    }

    /// <summary>
    /// 通知の中の 1 つの読みが止まっても、合計の上限で戻り、残りの項目は読まずに「控えなし」(削除では NotRecycled)。
    /// </summary>
    [Fact]
    public void NoticeReads_StopAtTheBudget_RestAreNotRead()
    {
        const string binA = @"K:\$RECYCLE.BIN\S-1-5-21-0\$R000001.txt";
        const string binB = @"K:\$RECYCLE.BIN\S-1-5-21-0\$R000002.txt";
        var a = @"K:\共有\案件A\a.txt";
        var b = @"K:\共有\案件A\b.txt";
        var fake = new Fake();
        fake.Pre[a] = FileOf(IdA);
        fake.Pre[b] = FileOf(IdB);
        fake.Pre[Parent] = Folder(IdP);
        using var release = new ManualResetEventSlim();
        fake.NoticeOverride = p =>
        {
            if (p == binA)
            {
                release.Wait(TimeSpan.FromSeconds(30));
            }
            return p == binA ? FileOf(IdA) : FileOf(IdB);
        };
        var capture = UndoCapture.ForItems(new[] { a, b }, fake.Readers(budget: TimeSpan.FromMilliseconds(300)));
        capture.ReadBeforeOperation();
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            capture.OnPost(a, 0, binA);
            var first = watch.Elapsed;
            capture.OnPost(b, 0, binB);

            Assert.True(first < TimeSpan.FromSeconds(3), $"止まった読みで {first.TotalMilliseconds:F0} ms 待った");
            Assert.Equal(UndoReadKind.TimedOut, capture.Slots[0].InNotice?.Kind);
            Assert.DoesNotContain(binB, fake.NoticeReads);
            var (recycled, notRecycled) = capture.Recycled();
            Assert.Empty(recycled);
            Assert.Equal(2, notRecycled);
        }
        finally
        {
            release.Set();
        }
    }

    /// <summary>
    /// 通しのレビュー V2: 通知の中の読みが時間切れを 1 回返したら、その操作の残りの読みを始めない (合計を上限まで進める)。本物の時計と競争しない形:
    /// 1 つ目の読みは、待たずにすぐ時間切れを返す (測った時間は上限よりずっと短い)。2 つ目の結果は読まれない (回数で主張する)。
    /// </summary>
    [Fact]
    public void NoticeReads_AfterATimedOutRead_RestAreNotStarted()
    {
        const string a = @"K:\共有\案件A\a.txt";
        const string b = @"K:\共有\案件A\b.txt";
        const string binA = @"C:\$Recycle.Bin\S-1\$RA.txt";
        const string binB = @"C:\$Recycle.Bin\S-1\$RB.txt";
        var fake = new Fake();
        fake.Pre[a] = FileOf(IdA);
        fake.Pre[b] = FileOf(IdB);
        fake.Pre[Parent] = Folder(IdP);
        fake.NoticeOverride = p => p == binA ? UndoRead.TimedOut : FileOf(IdB);
        var capture = UndoCapture.ForItems(new[] { a, b }, fake.Readers());
        capture.ReadBeforeOperation();

        capture.OnPost(a, 0, binA);
        capture.OnPost(b, 0, binB);

        Assert.Contains(binA, fake.NoticeReads);
        Assert.DoesNotContain(binB, fake.NoticeReads);
        Assert.True(capture.NoticeReadTime >= UndoCapture.NoticeReadBudget);
    }

    // ---- I: 新規作成の席は、親と種類が合う通知だけが使う ----

    [Fact]
    public void New_NoticeUnderAnotherParent_DoesNotTakeTheSlot()
    {
        var fake = new Fake();
        var made = Parent + @"\新しいフォルダー";
        fake.Notice[made] = Folder(IdA);
        fake.Notice[@"K:\共有\案件B\新しいフォルダー"] = Folder(IdB);
        var capture = UndoCapture.ForNew(Parent, folder: true, fake.Readers());

        Assert.Null(capture.OnPost(null, 0, @"K:\共有\案件B\新しいフォルダー"));
        Assert.False(capture.Slots[0].Notified);
        Assert.NotNull(capture.OnPost(null, 0, made));

        Assert.Equal(made, capture.Slots[0].Result);
        Assert.Equal(made, capture.ItemAt(0)?.After);
    }

    [Fact]
    public void New_NoticeOfAnotherKind_DoesNotTakeTheSlot()
    {
        var fake = new Fake();
        var file = Parent + @"\メモ.txt";
        var made = Parent + @"\新しいフォルダー";
        fake.Notice[file] = FileOf(IdB);
        fake.Notice[made] = Folder(IdA);
        var capture = UndoCapture.ForNew(Parent, folder: true, fake.Readers());

        Assert.Null(capture.OnPost(null, 0, file));
        Assert.False(capture.Slots[0].Notified);
        Assert.NotNull(capture.OnPost(null, 0, made));

        Assert.Equal(made, capture.ItemAt(0)?.After);
    }

    [Fact]
    public void Rename_NoticeOfAnotherSource_DoesNotTouchTheSlot()
    {
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();

        Assert.Null(capture.OnPost(@"K:\共有\案件A\別.txt", unchecked((int)0x80070005), null));

        Assert.False(capture.Slots[0].Notified);
        Assert.Equal(0, capture.Slots[0].HResult);
    }

    // ---- H: 全体が中止・失敗でも、作れた控えは返す ----

    [Fact]
    public void RenameResult_CancelledOverall_KeepsTheUndoItem_PathStaysNull()
    {
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, After);

        var result = ShellFileOps.RenameResultOf(ShellOpResult.Cancelled, ShellFailure.None, capture);

        Assert.Equal(ShellOpOutcome.Cancelled, result.Outcome);
        Assert.Null(result.Path);
        Assert.Equal(After, result.Undo?.After);
    }

    [Fact]
    public async Task NewResult_FailedOverall_KeepsTheUndoItem_PathStaysNull()
    {
        var fake = new Fake();
        var made = Parent + @"\新しいフォルダー";
        fake.Notice[made] = Folder(IdA);
        var capture = UndoCapture.ForNew(Parent, folder: true, fake.Readers());
        capture.OnPost(null, 0, made);

        var result = await ShellFileOps.WithUndo(Task.FromResult<ShellOpResult?>(ShellOpResult.Failed), capture);

        Assert.Equal(ShellOpOutcome.Failed, result.Outcome);
        Assert.Null(result.Path);
        Assert.Equal(made, result.Undo?.After);
    }

    // ---- L: Path と Outcome は 0.2.7 までと同じ決め方。Undo だけを厳しく決め、返す Path と違えば null ----

    private const int AccessDenied = unchecked((int)0x80070005);

    /// <summary>(a) 親の綴りが違う (8.3 の短い名前で求め、長い名前で報告された) 成功の通知: 作成はできているので Done。控えは作らない。</summary>
    [Fact]
    public void L_New_ParentSpelledDifferently_DoneWithPath_NoUndo()
    {
        const string shortParent = @"K:\共有\ANKEN~1";
        const string made = @"K:\共有\案件A\新しいフォルダー";
        var fake = new Fake();
        fake.Notice[made] = Folder(IdA);
        var capture = UndoCapture.ForNew(shortParent, folder: true, fake.Readers());
        var trail = new ShellFileOps.NoticeTrail();

        ShellFileOps.TakeNotice(trail, capture, null, 0, made);
        var settled = ShellFileOps.SettledOf(trail, anyAborted: false);

        Assert.Equal(ShellOpOutcome.Done, settled.Outcome);
        Assert.Equal(made, settled.Path);
        Assert.Null(ShellFileOps.UndoFor(settled, capture));
    }

    /// <summary>(b) 元のパスの綴りが席と合わない成功の通知 (名前の変更): Done で Path が入り、控えは作らない。</summary>
    [Fact]
    public void L_Rename_SourceSpelledDifferently_DoneWithPath_NoUndo()
    {
        const string queued = @"K:\共有\ANKEN~1\見積.xlsx";
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { queued }, fake.Readers());
        capture.ReadBeforeOperation();
        var trail = new ShellFileOps.NoticeTrail();

        ShellFileOps.TakeNotice(trail, capture, Source, 0, After);
        var settled = ShellFileOps.SettledOf(trail, anyAborted: false);

        Assert.Equal(ShellOpOutcome.Done, settled.Outcome);
        Assert.Equal(After, settled.Path);
        Assert.Null(ShellFileOps.RenameResultOf(settled, ShellFailure.None, capture).Undo);
    }

    /// <summary>(c) 席と合わない失敗の通知 (名前の変更): 0.2.7 までと同じく Failed。</summary>
    [Fact]
    public void L_Rename_UnmatchedFailureNotice_Failed()
    {
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { @"K:\共有\ANKEN~1\見積.xlsx" }, fake.Readers());
        capture.ReadBeforeOperation();
        var trail = new ShellFileOps.NoticeTrail();

        ShellFileOps.TakeNotice(trail, capture, Source, AccessDenied, null);

        Assert.Equal(ShellOpOutcome.Failed, ShellFileOps.SettledOf(trail, anyAborted: false).Outcome);
    }

    /// <summary>
    /// (d) 受け取った通知のあとに余分な成功の通知が来て、結果のパスを書き換えた: Path は 0.2.7 までと同じ (あとから来た物)。
    /// 控えは、返す Path と別の項目を指すので null (Codex の指摘 10 を開け直さない)。
    /// </summary>
    [Fact]
    public void L_Rename_ExtraNoticeAfterTheAcceptedOne_PathIsTheLaterOne_NoUndo()
    {
        const string other = @"K:\共有\案件A\別_改.xlsx";
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        var trail = new ShellFileOps.NoticeTrail();

        ShellFileOps.TakeNotice(trail, capture, Source, 0, After);
        ShellFileOps.TakeNotice(trail, capture, @"K:\共有\案件A\別.xlsx", 0, other);
        var settled = ShellFileOps.SettledOf(trail, anyAborted: false);

        Assert.NotNull(capture.ItemAt(0));
        Assert.Equal(other, settled.Path);
        Assert.Null(ShellFileOps.RenameResultOf(settled, ShellFailure.None, capture).Undo);
    }

    /// <summary>見張り: ふつうの名前の変更では、返す Path と控えの After が同じで、控えを返す (末尾の区切りは見ない。大文字と小文字の違いは N6 で別の物)。</summary>
    [Fact]
    public void L_Rename_PathAndUndoAgree_UndoKept()
    {
        var fake = Renamed(IdA, IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        var trail = new ShellFileOps.NoticeTrail();

        ShellFileOps.TakeNotice(trail, capture, Source, 0, After);
        var settled = ShellFileOps.SettledOf(trail, anyAborted: false);

        Assert.Equal(After, ShellFileOps.RenameResultOf(settled, ShellFailure.None, capture).Undo?.After);
    }

    // ---- Codex 2 回目 N6: 大文字と小文字の違いで通さない ----

    /// <summary>返す Path と控えの After が大文字と小文字だけ違えば、別の物でありうるので控えを返さない (Path と Outcome は変えない)。</summary>
    [Fact]
    public void N6_UndoFor_PathDiffersOnlyInCase_NoUndo()
    {
        const string draft = @"K:\共有\案件A\Draft.xlsx";
        var fake = Renamed(IdA, IdA);
        fake.Notice[draft] = FileOf(IdA);
        var capture = UndoCapture.ForItems(new[] { Source }, fake.Readers());
        capture.ReadBeforeOperation();
        capture.OnPost(Source, 0, draft);
        Assert.NotNull(capture.ItemAt(0));

        var settled = new ShellOpResult(ShellOpOutcome.Done, @"K:\共有\案件A\draft.xlsx");

        Assert.Null(ShellFileOps.UndoFor(settled, capture));
    }

    private const string AnkenRequested = @"K:\共有\Anken";
    private const string AnkenReported = @"K:\共有\ANKEN";
    private const string MadeInAnken = @"K:\共有\ANKEN\新しいフォルダー";

    /// <summary>見張り: 新規作成の結果の親が、求めた親と大文字と小文字だけ違っても、両方が同じ番号のフォルダーと読めれば受け取る。</summary>
    [Fact]
    public void N6_New_ParentDiffersOnlyInCase_SameFolder_TakesTheSlot()
    {
        var fake = new Fake();
        fake.Notice[MadeInAnken] = Folder(IdA);
        fake.Notice[AnkenRequested] = Folder(IdP);
        fake.Notice[AnkenReported] = Folder(IdP);
        var capture = UndoCapture.ForNew(AnkenRequested, folder: true, fake.Readers());

        Assert.NotNull(capture.OnPost(null, 0, MadeInAnken));
        Assert.Equal(MadeInAnken, capture.ItemAt(0)?.After);
    }

    /// <summary>大文字と小文字だけ違う親が、別の番号のフォルダーと読めたら受け取らない (大文字と小文字を区別するフォルダー)。</summary>
    [Fact]
    public void N6_New_ParentDiffersOnlyInCase_OtherFolder_DoesNotTakeTheSlot()
    {
        var fake = new Fake();
        fake.Notice[MadeInAnken] = Folder(IdA);
        fake.Notice[AnkenRequested] = Folder(IdP);
        fake.Notice[AnkenReported] = Folder(IdB);
        var capture = UndoCapture.ForNew(AnkenRequested, folder: true, fake.Readers());

        Assert.Null(capture.OnPost(null, 0, MadeInAnken));
        Assert.False(capture.Slots[0].Notified);
    }

    /// <summary>大文字と小文字だけ違う親を読めなければ (同じフォルダーと確かめられない)、受け取らない。</summary>
    [Fact]
    public void N6_New_ParentDiffersOnlyInCase_Unreadable_DoesNotTakeTheSlot()
    {
        var fake = new Fake();
        fake.Notice[MadeInAnken] = Folder(IdA);
        fake.Notice[AnkenRequested] = Folder(IdP);
        var capture = UndoCapture.ForNew(AnkenRequested, folder: true, fake.Readers());

        Assert.Null(capture.OnPost(null, 0, MadeInAnken));
        Assert.Null(capture.ItemAt(0));
    }

    // ---- J: 解放は 1 つずつ独立に ----

    private sealed class Throwing : IDisposable
    {
        public void Dispose() => throw new InvalidCastException("解放に失敗した (試し)");
    }

    [Fact]
    public void DisposeQuietly_DoesNotThrow()
    {
        ShellFileOps.DisposeQuietly(new Throwing());
        ShellFileOps.DisposeQuietly(null);
    }
}
