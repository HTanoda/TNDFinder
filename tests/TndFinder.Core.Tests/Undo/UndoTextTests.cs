using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

public class UndoTextTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly UndoStamp Stamp = new(new ItemId(1, 100, T0), false, 100, T0, null, null);

    private static UndoItem Item() => new(@"K:\共有\案件A\報告書.txt", @"K:\共有\案件A\報告書2.txt", Stamp, null);

    private static UndoRecord Rec(UndoKind kind, string? name = "報告書.txt", int items = 1, int notUndoable = 0) =>
        new(Guid.NewGuid(), kind, Enumerable.Range(0, items).Select(_ => Item()).ToArray(), notUndoable, name, null);

    private static UndoReport Rep(
        int done = 0, string? destination = null, int movedUnverified = 0,
        IReadOnlyDictionary<UndoVerdict, int>? skipped = null, int stopped = 0, int wrongObject = 0, int wrongPlace = 0,
        int failed = 0, int unconfirmed = 0, string[]? movedPlaces = null, string[]? unconfirmedPlaces = null, string? renamedTo = null,
        int? renamedCount = null) =>
        new(done, destination, movedUnverified, skipped ?? new Dictionary<UndoVerdict, int>(), stopped, wrongObject, wrongPlace,
            failed, unconfirmed, movedPlaces ?? Array.Empty<string>(), unconfirmedPlaces ?? Array.Empty<string>(), renamedTo,
            renamedCount ?? (renamedTo is null ? 0 : 1));

    private static Dictionary<UndoVerdict, int> Skip(params (UndoVerdict V, int N)[] xs) => xs.ToDictionary(x => x.V, x => x.N);

    // ---- OperationName ----

    [Theory]
    [InlineData(UndoKind.Rename, "「報告書.txt」の名前の変更")]
    [InlineData(UndoKind.NewFolder, "「報告書.txt」の作成")]
    [InlineData(UndoKind.NewFile, "「報告書.txt」の作成")]
    [InlineData(UndoKind.Recycle, "「報告書.txt」の削除")]
    [InlineData(UndoKind.Move, "「報告書.txt」の貼り付け (移動)")]
    [InlineData(UndoKind.Copy, "「報告書.txt」の貼り付け (コピー)")]
    public void OperationName_Single(UndoKind kind, string expected) =>
        Assert.Equal(expected, UndoText.OperationName(Rec(kind)));

    [Fact]
    public void OperationName_Many() =>
        Assert.Equal("「報告書.txt」ほか 2 個の貼り付け (移動)", UndoText.OperationName(Rec(UndoKind.Move, items: 3)));

    [Fact]
    public void OperationName_Many_CountsNotUndoable() =>
        Assert.Equal("「報告書.txt」ほか 2 個の削除", UndoText.OperationName(Rec(UndoKind.Recycle, items: 1, notUndoable: 2)));

    [Fact]
    public void OperationName_LongName_IsShortenedInTheMiddle()
    {
        var name = new string('A', 20) + new string('m', 20) + new string('B', 13) + ".xlsx";
        var text = UndoText.OperationName(Rec(UndoKind.Recycle, name));

        var expected = "「" + name.Substring(0, 20) + "…" + name.Substring(name.Length - 17) + "」の削除";
        Assert.Equal(expected, text);
        Assert.EndsWith("B.xlsx」の削除", text);
    }

    [Fact]
    public void OperationName_FortyChars_IsNotShortened()
    {
        var name = new string('a', 36) + ".txt";
        Assert.Equal(40, name.Length);
        Assert.Equal("「" + name + "」の削除", UndoText.OperationName(Rec(UndoKind.Recycle, name)));
    }

    [Fact]
    public void OperationName_FortyOneChars_IsShortened()
    {
        var name = new string('a', 37) + ".txt";
        Assert.Contains("…", UndoText.OperationName(Rec(UndoKind.Recycle, name)));
    }

    [Theory]
    [InlineData(MarkerReason.ShellPaste, "報告書.txt", 0, "貼り付け")]
    [InlineData(MarkerReason.Drop, "報告書.txt", 0, "ドロップ")]
    [InlineData(MarkerReason.Drag, null, 0, "ドラッグ")]
    [InlineData(MarkerReason.Properties, "報告書.txt", 0, "プロパティ")]
    [InlineData(MarkerReason.ShellMenu, "報告書.txt", 2, "右クリックのメニューの項目")]
    [InlineData(MarkerReason.PermanentDelete, null, 0, "削除")]
    [InlineData(MarkerReason.PermanentDelete, "報告書.txt", 1, "「報告書.txt」の削除")]
    [InlineData(MarkerReason.PermanentDelete, "報告書.txt", 0, "「報告書.txt」の削除")]
    [InlineData(MarkerReason.PermanentDelete, "報告書.txt", 3, "「報告書.txt」ほか 2 個の削除")]
    [InlineData(MarkerReason.NewFile, null, 0, "作成")]
    [InlineData(MarkerReason.NewFile, "見積.xlsx", 1, "「見積.xlsx」の作成")]
    [InlineData(MarkerReason.NothingRecorded, null, 0, "操作")]
    [InlineData(MarkerReason.NothingRecorded, "見積.xlsx", 0, "「見積.xlsx」の操作")]
    [InlineData(MarkerReason.Unconfirmed, null, 0, "操作")]
    [InlineData(MarkerReason.Unconfirmed, "見積.xlsx", 0, "「見積.xlsx」の操作")]
    public void OperationName_Marker(MarkerReason reason, string? name, int count, string expected) =>
        Assert.Equal(expected, UndoText.OperationName(UndoRecord.MarkerOf(reason, name, count)));

    [Fact]
    public void OperationName_MarkerWithoutName()
    {
        Assert.Equal("ドロップ", UndoText.OperationName(UndoRecord.MarkerOf(MarkerReason.Drop)));
        Assert.Equal("プロパティ", UndoText.OperationName(UndoRecord.MarkerOf(MarkerReason.Properties)));
        Assert.Equal("右クリックのメニューの項目", UndoText.OperationName(UndoRecord.MarkerOf(MarkerReason.ShellMenu)));
    }

    // ---- MenuLine / MarkerNotice ----

    [Fact]
    public void MenuLine_Empty_Disabled() => Assert.Equal(("元に戻す", false), UndoText.MenuLine(null, false));

    [Fact]
    public void MenuLine_InProgress_Disabled()
    {
        Assert.Equal(("元に戻す", false), UndoText.MenuLine(null, true));
        Assert.Equal(("元に戻す", false), UndoText.MenuLine(Rec(UndoKind.Recycle), true));
    }

    [Fact]
    public void MenuLine_Record() =>
        Assert.Equal(("元に戻す: 「報告書.txt」の削除", true), UndoText.MenuLine(Rec(UndoKind.Recycle), false));

    [Fact]
    public void MenuLine_Marker_Enabled() =>
        Assert.Equal(("元に戻す: (戻せません) 「報告書.txt」の削除", true),
            UndoText.MenuLine(UndoRecord.MarkerOf(MarkerReason.PermanentDelete, "報告書.txt", 1), false));

    [Fact]
    public void MarkerNotice_NamesTheOperation() =>
        Assert.Equal("直前の操作 (ドロップ) は元に戻せません", UndoText.MarkerNotice(UndoRecord.MarkerOf(MarkerReason.Drop)));

    [Fact]
    public void Constants_AreTheAgreedSentences()
    {
        Assert.Equal("前の操作が終わってから、もう一度押してください", UndoText.Busy);
        Assert.Equal("元に戻す操作はありません", UndoText.Empty);
        Assert.Equal("履歴が変わったため、元に戻していません", UndoText.HistoryChanged);
    }

    // ---- Result ----

    [Fact]
    public void Result_AllDone_WithFolderDestination()
    {
        var n = UndoText.Result(Rec(UndoKind.Recycle), Rep(done: 1, destination: @"K:\共有\案件A"));
        Assert.Equal(@"「報告書.txt」の削除を元に戻しました (K:\共有\案件A へ)", n.Text);
        Assert.False(n.Window);
    }

    [Fact]
    public void Result_AllDone_ToRecycleBin()
    {
        var n = UndoText.Result(Rec(UndoKind.Copy), Rep(done: 1, destination: "ごみ箱"));
        Assert.Equal("「報告書.txt」の貼り付け (コピー) を元に戻しました (ごみ箱へ)", n.Text);
        Assert.False(n.Window);
    }

    [Fact]
    public void Result_AllDone_WithoutDestination()
    {
        var n = UndoText.Result(Rec(UndoKind.Rename), Rep(done: 1));
        Assert.Equal("「報告書.txt」の名前の変更を元に戻しました", n.Text);
    }

    [Fact]
    public void Result_Partial_SaysWhatWasLeftAndWhy()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 3),
            Rep(done: 2, destination: @"K:\共有\案件A", skipped: Skip((UndoVerdict.Changed, 1))));
        Assert.Equal(@"「報告書.txt」ほか 2 個の貼り付け (移動) を元に戻しました (K:\共有\案件A へ)。1 個は戻していません (操作のあとに変わっています)", n.Text);
        Assert.False(n.Window);
    }

    [Fact]
    public void Result_NotUndoable_Recycle_SaysNotSentOrNotRecorded()
    {
        // 通しのレビュー V1: ごみ箱に入っていても記録できなかった項目を含むので、「完全に削除された」とは言わない
        var n = UndoText.Result(Rec(UndoKind.Recycle, items: 1, notUndoable: 1), Rep(done: 1));
        Assert.EndsWith("1 個は、ごみ箱へ送れなかったか、記録できなかったため、戻していません", n.Text);
        Assert.DoesNotContain("完全に削除", n.Text);
        Assert.StartsWith("「報告書.txt」ほか 1 個の削除を元に戻しました", n.Text);
    }

    [Fact]
    public void Result_NotUndoable_Move_SaysNotRecorded()
    {
        // 貼り付け (移動) の「戻せなかった数」は、記録に入らなかった項目 (動かなかったかもしれない物を含む)。移った物が在るようには言わない (Task 13b の B6)
        var n = UndoText.Result(Rec(UndoKind.Move, items: 1, notUndoable: 1), Rep(done: 1));
        Assert.EndsWith("1 個は、記録できなかったため戻していません", n.Text);
        Assert.DoesNotContain("初めから戻せない物", n.Text);
    }

    [Fact]
    public void Result_NotUndoable_OtherKind_SaysNeverUndoable()
    {
        var n = UndoText.Result(Rec(UndoKind.Rename, items: 1, notUndoable: 1), Rep(done: 1));
        Assert.EndsWith("1 個は、初めから戻せない物でした", n.Text);
    }

    [Fact]
    public void Result_RenamedTo_SaysTheActualName()
    {
        var n = UndoText.Result(Rec(UndoKind.Recycle), Rep(done: 1, destination: @"K:\共有\案件A", renamedTo: "報告書 - コピー.txt"));
        Assert.Contains("元の場所に同じ名前の物ができていたため、「報告書 - コピー.txt」の名前で戻しました", n.Text);
        Assert.False(n.Window);
    }

    [Theory]
    [InlineData(UndoVerdict.Gone, "もうありません")]
    [InlineData(UndoVerdict.Replaced, "別の物に置き換わっています")]
    [InlineData(UndoVerdict.Changed, "操作のあとに変わっています")]
    [InlineData(UndoVerdict.NotEmpty, "中に物があります")]
    [InlineData(UndoVerdict.Blocked, "元の場所に同じ名前の物があります")]
    [InlineData(UndoVerdict.ParentGone, "元のフォルダーがありません")]
    [InlineData(UndoVerdict.ParentReplaced, "元のフォルダーが別の物に替わっています")]
    [InlineData(UndoVerdict.NotRecyclable, "ごみ箱へ送れない場所になっています")]
    [InlineData(UndoVerdict.Unverifiable, "中身を確かめられません")]
    public void Result_NothingUndone_SaysWhy(UndoVerdict verdict, string reason)
    {
        var n = UndoText.Result(Rec(UndoKind.Rename), Rep(skipped: Skip((verdict, 1))));
        Assert.Equal($"元に戻しませんでした: 「報告書.txt」は、{reason}", n.Text);
        // P01: 1 つも戻せなかった知らせは、いつも知らせの窓 (読んで閉じるまで、次の Ctrl+Z が届かない)
        Assert.True(n.Window);
    }

    /// <summary>P01: 何も数わらなかった結果も、1 つも戻せなかった知らせなので窓。</summary>
    [Fact]
    public void Result_NothingAtAll_ShowsInWindow()
    {
        var n = UndoText.Result(Rec(UndoKind.Rename), Rep());
        Assert.Equal("元に戻しませんでした", n.Text);
        Assert.True(n.Window);
    }

    /// <summary>P01: 1 つも戻せず、文が 2 つ以上のときは、窓の文のつなぎ (改行) になる。</summary>
    [Fact]
    public void Result_NothingUndone_SeveralParts_JoinedByNewLine()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 2), Rep(stopped: 1, failed: 1));
        Assert.True(n.Window);
        Assert.Equal("1 個は、元の場所へ移す途中で止まりました。元の場所と今の場所の両方を確かめてください\n"
            + "1 個は、元に戻せませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください", n.Text);
    }

    /// <summary>見張り: 1 つでも戻したら、ほかに外れた・止まった・失敗した物が在っても、窓にしない (今までどおり)。</summary>
    [Fact]
    public void Result_SomethingDone_WithOthersLeft_StaysInStatusBar()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 4),
            Rep(done: 1, skipped: Skip((UndoVerdict.Blocked, 1)), stopped: 1, failed: 1));
        Assert.False(n.Window);
        Assert.StartsWith("「報告書.txt」ほか 3 個の貼り付け (移動) を元に戻しました。", n.Text);
    }

    [Fact]
    public void Result_NothingUndone_Many_CountsPerReason()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 3), Rep(skipped: Skip((UndoVerdict.Changed, 1), (UndoVerdict.Gone, 2))));
        Assert.Equal("元に戻しませんでした: 2 個は、もうありません。1 個は、操作のあとに変わっています", n.Text);
    }

    [Fact]
    public void Result_MovedUnverified_DoesNotSayUndone()
    {
        var n = UndoText.Result(Rec(UndoKind.Move), Rep(movedUnverified: 1, destination: @"K:\共有\案件A"));
        Assert.Equal(@"「報告書.txt」の貼り付け (移動) を元の場所 (K:\共有\案件A) へ移しました (ドライブをまたいだため、同じ物かどうかは確かめていません)", n.Text);
        Assert.DoesNotContain("元に戻しました", n.Text);
        Assert.False(n.Window);
    }

    [Fact]
    public void Result_MovedUnverified_AlongsideDone_NamesTheDestinationToo()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 2), Rep(done: 1, movedUnverified: 1, destination: @"K:\共有\案件A"));
        Assert.Contains(@"1 個は元の場所 (K:\共有\案件A) へ移しました (ドライブをまたいだため、同じ物かどうかは確かめていません)", n.Text);
    }

    /// <summary>Codex 2 回目 N12: 別の名前で戻った物が 2 つ以上なら、最初の名前と、ほかの個数を言う。</summary>
    [Fact]
    public void Result_RenamedSeveral_SaysTheFirstNameAndHowManyMore()
    {
        var n = UndoText.Result(Rec(UndoKind.Recycle, items: 3),
            Rep(done: 3, destination: @"K:\共有\案件A", renamedTo: "報告書 - コピー.txt", renamedCount: 3));
        Assert.Contains("元の場所に同じ名前の物ができていたため、「報告書 - コピー.txt」ほか 2 個を、別の名前で戻しました", n.Text);
        Assert.DoesNotContain("」の名前で戻しました", n.Text);
    }

    [Fact]
    public void Result_RenamedTo_WithNothingDone_IsNotReported()
    {
        var n = UndoText.Result(Rec(UndoKind.Recycle), Rep(skipped: Skip((UndoVerdict.Changed, 1)), renamedTo: "報告書 - コピー.txt"));
        Assert.Equal("元に戻しませんでした: 「報告書.txt」は、操作のあとに変わっています", n.Text);
    }

    [Fact]
    public void NotUndone_NothingToUndo_NoItems_StillGivesAReason()
    {
        var empty = new UndoRecord(Guid.NewGuid(), UndoKind.Rename, Array.Empty<UndoItem>(), 0, null, null);
        var n = UndoText.NotUndone(empty, Dec(UndoOutcome.NothingToUndo));
        Assert.Equal("元に戻しませんでした: 戻せる物がありません", n.Text);
    }

    [Fact]
    public void Result_Stopped_AsksToCheckBothPlaces()
    {
        var n = UndoText.Result(Rec(UndoKind.Move), Rep(stopped: 1));
        Assert.Equal("1 個は、元の場所へ移す途中で止まりました。元の場所と今の場所の両方を確かめてください", n.Text);
        Assert.True(n.Window);
    }

    [Fact]
    public void Result_WrongObject_ShowsInWindowWithPlaces()
    {
        var n = UndoText.Result(Rec(UndoKind.Move), Rep(wrongObject: 1, movedPlaces: new[] { @"K:\共有\案件A\報告書.txt" }));
        Assert.True(n.Window);
        Assert.Contains("動かした物が、操作した物と違うかもしれません", n.Text);
        Assert.Contains(@"動かした先:", n.Text);
        Assert.Contains(@"K:\共有\案件A\報告書.txt", n.Text);
    }

    [Fact]
    public void Result_WrongPlace_ShowsInWindowWithPlaces()
    {
        var n = UndoText.Result(Rec(UndoKind.Move, items: 2),
            Rep(done: 1, destination: @"K:\共有\案件A", wrongPlace: 1, movedPlaces: new[] { @"K:\共有\案件B\報告書.txt" }));
        Assert.True(n.Window);
        Assert.Contains("1 個は、別の場所へ動かしたかもしれません", n.Text);
        Assert.Contains(@"K:\共有\案件B\報告書.txt", n.Text);
        Assert.Contains("元に戻しました", n.Text);
    }

    [Fact]
    public void Result_Unconfirmed_ShowsInWindowWithBothPlaces()
    {
        var n = UndoText.Result(Rec(UndoKind.Move),
            Rep(unconfirmed: 1, unconfirmedPlaces: new[] { @"K:\共有\案件A\報告書2.txt → K:\共有\案件A\報告書.txt" }));
        Assert.True(n.Window);
        Assert.Contains("元に戻す操作を行いましたが、結果を確認できませんでした", n.Text);
        Assert.Contains(@"K:\共有\案件A\報告書2.txt → K:\共有\案件A\報告書.txt", n.Text);
        Assert.DoesNotContain("行っていません", n.Text);
    }

    [Fact]
    public void Result_Failed_PointsToTheLog()
    {
        var n = UndoText.Result(Rec(UndoKind.Move), Rep(failed: 2));
        Assert.Equal("2 個は、元に戻せませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください", n.Text);
        Assert.True(n.Window);
    }

    // ---- NotUndone ----

    private static UndoDecision Dec(UndoOutcome outcome, params UndoVerdict[] verdicts) =>
        new(outcome, Array.Empty<int>(), verdicts);

    [Fact]
    public void NotUndone_Keep()
    {
        var n = UndoText.NotUndone(Rec(UndoKind.Rename), Dec(UndoOutcome.KeepUnverifiable, UndoVerdict.Unverifiable));
        Assert.Equal("対象を確認できなかったため、元に戻していません。つながってから、もう一度押してください", n.Text);
        Assert.True(n.Window);
    }

    [Fact]
    public void NotUndone_Drop_NamesTheOperation()
    {
        var n = UndoText.NotUndone(Rec(UndoKind.Rename), Dec(UndoOutcome.DropUnverifiable, UndoVerdict.Unverifiable));
        Assert.Equal("対象を確認できないため、この操作 (「報告書.txt」の名前の変更) を履歴から外しました", n.Text);
        Assert.True(n.Window);
    }

    [Fact]
    public void NotUndone_NothingToUndo_Single()
    {
        var n = UndoText.NotUndone(Rec(UndoKind.Recycle), Dec(UndoOutcome.NothingToUndo, UndoVerdict.Gone));
        Assert.Equal("元に戻しませんでした: 「報告書.txt」は、もうありません", n.Text);
        Assert.True(n.Window);
    }

    /// <summary>P01: 窓で出すので、「初めから戻せない物」などの文とは改行でつなぐ (Result の窓の文と同じ形)。</summary>
    [Fact]
    public void NotUndone_NothingToUndo_WithNotUndoable_JoinedByNewLine()
    {
        var n = UndoText.NotUndone(Rec(UndoKind.Recycle, items: 1, notUndoable: 1), Dec(UndoOutcome.NothingToUndo, UndoVerdict.Gone));
        Assert.True(n.Window);
        Assert.Equal("元に戻しませんでした: 「報告書.txt」は、もうありません\n1 個は、ごみ箱へ送れなかったか、記録できなかったため、戻していません", n.Text);
    }

    [Fact]
    public void NotUndone_NothingToUndo_Many_CountsPerReason()
    {
        var n = UndoText.NotUndone(Rec(UndoKind.Move, items: 3),
            Dec(UndoOutcome.NothingToUndo, UndoVerdict.Changed, UndoVerdict.Gone, UndoVerdict.Gone));
        Assert.Equal("元に戻しませんでした: 2 個は、もうありません。1 個は、操作のあとに変わっています", n.Text);
    }

    [Fact]
    public void NotUndone_Proceed_Throws() =>
        Assert.Throws<ArgumentException>(() => UndoText.NotUndone(Rec(UndoKind.Rename), Dec(UndoOutcome.Proceed, UndoVerdict.Go)));

    [Fact]
    public void NotConfirmed_IsTheDesignSentence_AndTheUnconfirmedLineStartsWithIt()
    {
        Assert.Equal("元に戻す操作を行いましたが、結果を確認できませんでした", UndoText.NotConfirmed);
        var n = UndoText.Result(Rec(UndoKind.Rename), Rep(unconfirmed: 1));
        Assert.Contains(UndoText.NotConfirmed + " (1 個)", n.Text, StringComparison.Ordinal);
    }
}
