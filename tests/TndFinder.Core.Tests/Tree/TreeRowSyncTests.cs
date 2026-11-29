using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

/// <summary>
/// ツリーの行 1 つの、タブの一覧との突き合わせの状態 (0.2.5 Task 6 修正 2・修正 3)。呼び出しの並びと、返る決定を主張する。
/// 「読み直しの数」は StartRead が返った回数。読み直しの終わりは、始めたときに返った札 (決定) で <see cref="TreeRowSync.Settled"/> に返す。
/// </summary>
public class TreeRowSyncTests
{
    private static string[] S(params string[] names) => names;

    private static readonly string[] Empty = Array.Empty<string>();

    // ---- A: 隠している間に {X} を控え、そのあと一致する {} が届く → 流しの Decide は読まない。後の {X} は読む ----
    [Fact]
    public void A_QueuedMismatch_SupersededByAgreement_DoesNotReadOrBrake()
    {
        var s = new TreeRowSync();
        var row = Empty;
        Assert.Equal(TreeSyncAction.Queue, s.Observe(S("X"), row, busy: false, visible: false).Action);
        // X を消して {} が届く (まだ隠れている): 行と一致
        Assert.Equal(TreeSyncAction.None, s.Observe(Empty, row, busy: false, visible: false).Action);
        Assert.Null(s.Observed);
        // ツリーを表示した: 流しが行ごとに決め直す → 読まない
        Assert.Equal(TreeSyncAction.None, s.Decide(row, busy: false, visible: true).Action);
        Assert.Null(s.Brake);
        // また X を作る: 読む
        var d = s.Observe(S("X"), row, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        Assert.Equal(TreeListingSync.Signature(S("X")), d.Signature);
    }

    // ---- B: ほかの経路の読み直しの最中に A が届く。その読み直しは子 B で終わる。B が届いて一致。遅れた終わりの Decide は読まない ----
    [Fact]
    public void B_LateSettleAfterNewerAgreement_DoesNothing_LaterMismatchReads()
    {
        var s = new TreeRowSync();
        Assert.Equal(TreeSyncAction.None, s.Observe(S("A"), Empty, busy: true, visible: true).Action);
        var childrenB = S("B");
        Assert.Equal(TreeSyncAction.None, s.Observe(S("B"), childrenB, busy: false, visible: true).Action);
        Assert.Null(s.Observed);
        // 遅れて届いた「ほかの経路の読み直しが終わった」: 決め直すだけ
        Assert.Equal(TreeSyncAction.None, s.Decide(childrenB, busy: false, visible: true).Action);
        Assert.Null(s.Brake);
        Assert.Equal(TreeSyncAction.StartRead, s.Observe(S("A"), childrenB, busy: false, visible: true).Action);
    }

    // ---- C: 失敗の数は「更新」で消える。歯止めは最後の 1 つの印だけを覚える ----
    [Fact]
    public void C_ResetClearsFailures_AndBrakeHoldsOnlyTheLatestSignature()
    {
        var s = new TreeRowSync();
        var d = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        Assert.False(s.Settled(d, TreeSyncOutcome.Failed));
        s.Reset();
        // 同じ集まりが 1 回失敗しても、まだもう 1 回試せる
        d = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        s.Settled(d, TreeSyncOutcome.Failed);
        d = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);

        // A を当てる (歯止め A)、B が 2 回失敗する (歯止め B)、A が届く (行と違う) → 読む
        var t = new TreeRowSync();
        var row = S("Z");
        d = t.Observe(S("A"), row, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        t.Settled(d, TreeSyncOutcome.Applied);
        for (var i = 0; i < 2; i++)
        {
            d = t.Observe(S("B"), row, busy: false, visible: true);
            Assert.Equal(TreeSyncAction.StartRead, d.Action);
            t.Settled(d, TreeSyncOutcome.Failed);
        }
        Assert.Equal(TreeSyncAction.None, t.Observe(S("B"), row, busy: false, visible: true).Action);
        Assert.Equal(TreeSyncAction.StartRead, t.Observe(S("A"), row, busy: false, visible: true).Action);
    }

    // ---- D: いつも失敗する読み直し。同じ集まりを 5 回 → 2 回だけ。
    // A が 1 回失敗 → 隠れている間に B が届く (読まない) → A に戻る: 失敗の数は B が届いた時点で消えているので、新しく 2 回失敗するまで試す ----
    [Fact]
    public void D_AlwaysFailing_SameSetFiveTimes_ReadsTwice_DifferentSetInBetweenRestartsTheCount()
    {
        var s = new TreeRowSync();
        var reads = 0;
        for (var i = 0; i < 5; i++)
        {
            var d = s.Observe(S("A"), Empty, busy: false, visible: true);
            if (d.Action == TreeSyncAction.StartRead)
            {
                reads++;
                if (s.Settled(d, TreeSyncOutcome.Failed))
                {
                    // 「すぐ決め直す」と言われたら決め直す (失敗した読み直しは次の一覧から、が決まり)
                    if (s.Decide(Empty, busy: false, visible: true).Action == TreeSyncAction.StartRead)
                    {
                        reads++;
                    }
                }
            }
        }
        Assert.Equal(2, reads);

        var t = new TreeRowSync();
        var first = t.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        Assert.False(t.Settled(first, TreeSyncOutcome.Failed));
        // 隠れている間に B が届く: 控えるだけで、B は読まず、終わりも無い
        Assert.Equal(TreeSyncAction.Queue, t.Observe(S("B"), Empty, busy: false, visible: false).Action);
        // A に戻る: 新しく 2 回失敗するまで読む
        var fresh = 0;
        for (var i = 0; i < 4; i++)
        {
            var d = t.Observe(S("A"), Empty, busy: false, visible: true);
            if (d.Action == TreeSyncAction.StartRead)
            {
                fresh++;
                t.Settled(d, TreeSyncOutcome.Failed);
            }
        }
        Assert.Equal(2, fresh);
    }

    // ---- E: 一覧と行がいつもフォルダー 1 つ食い違う。同じ集まり 3 回 → 1 回。「更新」のあと 1 回 → もう 1 回 ----
    [Fact]
    public void E_PersistentMismatch_BrakeStopsRepeats_ResetAllowsOneMore()
    {
        var s = new TreeRowSync();
        var row = S("A");
        var list = S("A", "B");
        var reads = 0;
        for (var i = 0; i < 3; i++)
        {
            var d = s.Observe(list, row, busy: false, visible: true);
            if (d.Action == TreeSyncAction.StartRead)
            {
                reads++;
                if (s.Settled(d, TreeSyncOutcome.Applied) && s.Decide(row, busy: false, visible: true).Action == TreeSyncAction.StartRead)
                {
                    reads++;
                }
            }
        }
        Assert.Equal(1, reads);
        s.Reset();
        Assert.Equal(TreeSyncAction.StartRead, s.Observe(list, row, busy: false, visible: true).Action);
    }

    // ---- F: ファイルだけの読み直し (一覧の集まり = 行) を 10 回 → 読まない。Observed は空 ----
    [Fact]
    public void F_FilesOnlyRefreshes_NeverRead()
    {
        var s = new TreeRowSync();
        var row = S("見積", "請求");
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(TreeSyncAction.None, s.Observe(S("請求", "見積"), row, busy: false, visible: true).Action);
        }
        Assert.Null(s.Observed);
        Assert.False(s.HasWork);
    }

    // ---- G: 操作の読み直しの頼み: 隠れていれば控える。最中なら何もせず、終わりの Decide が始める。始めるときに歯止めと失敗の数を消す。帳簿は付けない ----
    [Fact]
    public void G_RequestRead_HiddenQueues_BusyDefersToSettle_ClearsSeededBrake_NoBookkeeping()
    {
        var s = new TreeRowSync();
        var row = S("A");
        // 歯止めと失敗の数を先に付けておく: 同じ集まり X が 2 回続けて失敗 → 歯止め X、失敗 2 回
        // (修正 4 から、違う集まりの読み直しを始めると前の集まりの歯止めは消えるので、「X の歯止め + Y の失敗 1 回」という形はもう作れない)
        for (var i = 0; i < 2; i++)
        {
            var x = s.Observe(S("A", "X"), row, busy: false, visible: true);
            Assert.Equal(TreeSyncAction.StartRead, x.Action);
            Assert.False(s.Settled(x, TreeSyncOutcome.Failed));
        }
        Assert.Equal(TreeListingSync.Signature(S("A", "X")), s.Brake);
        Assert.Equal(2, s.FailCount);

        Assert.Equal(TreeSyncAction.Queue, s.RequestRead(row, busy: false, visible: false).Action);
        Assert.True(s.HasWork);
        Assert.Equal(TreeSyncAction.None, s.RequestRead(row, busy: true, visible: true).Action);
        var d = s.Decide(row, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        Assert.Null(d.Signature);
        Assert.False(s.Force);
        Assert.Null(s.Brake);
        Assert.Equal(0, s.FailCount);
        // 操作の読み直しが失敗: 帳簿は付けない。頼みも新しい一覧も無いので、すぐには決め直さない
        Assert.False(s.Settled(d, TreeSyncOutcome.Failed));
        Assert.Null(s.Brake);
        Assert.Equal(0, s.FailCount);
    }

    // ---- H: 行 {}。{X} → 読む。その最中に {} が届く (控えるだけ)。読み直しは {X} を当てる → 帳簿は付けず、決め直すと {} を読む ----
    [Fact]
    public void H_DeletionDeliveredDuringRead_IsNotLost()
    {
        var s = new TreeRowSync();
        var first = s.Observe(S("X"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        // 最中: 今の行 {} と一致しても、消さずに控えるだけ
        Assert.Equal(TreeSyncAction.None, s.Observe(Empty, Empty, busy: true, visible: true).Action);
        Assert.NotNull(s.Observed);
        // 読み直しが {X} を当てた。新しい一覧が届いていたので、{X} の歯止めは付けない
        Assert.True(s.Settled(first, TreeSyncOutcome.Applied));
        Assert.Null(s.Brake);
        var second = s.Decide(S("X"), busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, second.Action);
        Assert.Equal(TreeListingSync.Signature(Empty), second.Signature);
        // 2 回目は {} を当てる → {} の歯止め → 決め直すと一致して全部消える
        Assert.True(s.Settled(second, TreeSyncOutcome.Applied));
        Assert.Equal(TreeListingSync.Signature(Empty), s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);
        Assert.Null(s.Observed);
        Assert.Null(s.Brake);
    }

    // ---- I: {X} → 読む。読み直しは {} を拾う (X は列挙の前に消えた)。最中に {} が届く。終わり: {X} の歯止めは付けない。あとで {X} が届けば読む ----
    [Fact]
    public void I_NoObsoleteBrake_WhenANewerObservationArrivedDuringTheRead()
    {
        var s = new TreeRowSync();
        var first = s.Observe(S("X"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(Empty, Empty, busy: true, visible: true).Action);
        Assert.True(s.Settled(first, TreeSyncOutcome.Applied));
        Assert.Null(s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);
        Assert.Null(s.Observed);
        Assert.Equal(TreeSyncAction.StartRead, s.Observe(S("X"), Empty, busy: false, visible: true).Action);
    }

    // ---- J: A → 読む。最中に B (一致する) が届く。読み直しが失敗 → A の失敗は数えず、決め直すと B が一致して消える。
    // そのあと A → 読む → 1 回失敗しても歯止めはかからない (もう 1 回試せる) ----
    [Fact]
    public void J_FailureDuringNewerObservation_IsNotCounted()
    {
        var s = new TreeRowSync();
        var row = S("B");
        var first = s.Observe(S("A"), row, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("B"), row, busy: true, visible: true).Action);
        Assert.True(s.Settled(first, TreeSyncOutcome.Failed));
        Assert.Equal(0, s.FailCount);
        Assert.Equal(TreeSyncAction.None, s.Decide(row, busy: false, visible: true).Action);
        Assert.Null(s.Observed);
        var again = s.Observe(S("A"), row, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, again.Action);
        Assert.False(s.Settled(again, TreeSyncOutcome.Failed));
        Assert.Equal(1, s.FailCount);
        Assert.Null(s.Brake);
        Assert.Equal(TreeSyncAction.StartRead, s.Observe(S("A"), row, busy: false, visible: true).Action);
    }

    // ---- K: 読み直しの最中に操作の読み直しが頼まれる。読み直しが失敗しても、頼みは決め直しで始まる (一覧との突き合わせ・操作の読み直しの両方) ----
    [Fact]
    public void K_RequestDuringFailingRead_IsStartedBySettle()
    {
        var s = new TreeRowSync();
        var first = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        Assert.Equal(TreeSyncAction.None, s.RequestRead(Empty, busy: true, visible: true).Action);
        Assert.True(s.Settled(first, TreeSyncOutcome.Failed));
        var forced = s.Decide(Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, forced.Action);
        Assert.Null(forced.Signature);

        // 操作の読み直しの最中に、もう 1 回頼まれる。読み直しが失敗し、一覧の集まりは無い → 決め直すと、もう 1 回の操作の読み直しが始まる
        var t = new TreeRowSync();
        var f1 = t.RequestRead(Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, f1.Action);
        Assert.Equal(TreeSyncAction.None, t.RequestRead(Empty, busy: true, visible: true).Action);
        Assert.Null(t.Observed);
        Assert.True(t.Settled(f1, TreeSyncOutcome.Failed));
        var f2 = t.Decide(Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, f2.Action);
        Assert.Null(f2.Signature);
    }

    // ---- L: ほかの経路の読み直しの最中: 違う A → 何もしない。今の行と一致する B → 何もせず、B を持ったまま。決めるのは終わったあとの子で ----
    [Fact]
    public void L_WhileAnExternalReadIsInFlight_NothingIsDecided()
    {
        var s = new TreeRowSync();
        var rowNow = S("B");
        Assert.Equal(TreeSyncAction.None, s.Observe(S("A"), rowNow, busy: true, visible: true).Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("B"), rowNow, busy: true, visible: true).Action);
        Assert.NotNull(s.Observed);
        Assert.True(TreeListingSync.SameNames(s.Observed!, S("B")));
        // ほかの経路の読み直しが終わり、行の子が C になった: その子で決める → B を読む
        var d = s.Decide(S("C"), busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, d.Action);
        Assert.Equal(TreeListingSync.Signature(S("B")), d.Signature);
    }

    /// <summary>
    /// いつも食い違う行 (行の子は <paramref name="row"/> のまま) に、同じ集まり <paramref name="list"/> を <paramref name="rounds"/> 回届ける。
    /// 読み直しが始まるたびに、その最中に同じ集まりをもう 1 回届けてから、<paramref name="outcome"/> で終える。終わりが「決め直す」と言えば決め直し、
    /// そこで始まった読み直しにも同じことをする。始まった読み直しの数を返す (<paramref name="cap"/> で打ち切る: 打ち切りに届いたら、上限が無い)。
    /// 最中に届けたときに返った決定は <paramref name="duringRead"/> に控える (主張は呼び出し側で)。
    /// </summary>
    private static int ReadsWithTheSameSetDeliveredInsideEveryRead(TreeRowSync s, string[] list, string[] row, TreeSyncOutcome outcome, int rounds,
        List<TreeSyncAction> duringRead, int cap = 40)
    {
        var reads = 0;
        for (var i = 0; i < rounds; i++)
        {
            var d = s.Observe(list, row, busy: false, visible: true);
            while (d.Action == TreeSyncAction.StartRead && reads < cap)
            {
                reads++;
                duringRead.Add(s.Observe(list, row, busy: true, visible: true).Action);
                d = s.Settled(d, outcome) ? s.Decide(row, busy: false, visible: true) : TreeSyncDecision.Nothing;
            }
        }
        return reads;
    }

    // ---- M: 行はいつも {} のまま、一覧はいつも {X}。読み直しの最中に同じ {X} が届いても、当てた読み直しは歯止めを付ける。
    // 「最中に同じ集まりが届く」を 5 回繰り返しても、読み直しは全部で 1 回 ----
    [Fact]
    public void M_SameSetDeliveredDuringTheRead_StillBrakes_OneReadInTotal()
    {
        var s = new TreeRowSync();
        var first = s.Observe(S("X"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        // 最中に同じ集まりが届く: 新しい集まりではない
        Assert.Equal(TreeSyncAction.None, s.Observe(S("x"), Empty, busy: true, visible: true).Action);
        Assert.True(s.Settled(first, TreeSyncOutcome.Applied));
        Assert.Equal(TreeListingSync.Signature(S("X")), s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);

        var t = new TreeRowSync();
        var during = new List<TreeSyncAction>();
        var reads = ReadsWithTheSameSetDeliveredInsideEveryRead(t, S("X"), Empty, TreeSyncOutcome.Applied, rounds: 5, during);
        Assert.Equal(1, reads);
        Assert.All(during, a => Assert.Equal(TreeSyncAction.None, a));
        Assert.Equal(TreeListingSync.Signature(S("X")), t.Brake);
    }

    // ---- N: いつも失敗する読み直し。どの読み直しの最中にも同じ {X} が届く → 読み直しは全部で 2 回。そのあとは、集まりが変わるまで読まない ----
    [Fact]
    public void N_SameSetDeliveredDuringEveryFailingRead_ReadsTwice_ThenNothingUntilTheSetChanges()
    {
        var s = new TreeRowSync();
        var during = new List<TreeSyncAction>();
        var reads = ReadsWithTheSameSetDeliveredInsideEveryRead(s, S("X"), Empty, TreeSyncOutcome.Failed, rounds: 5, during);
        Assert.Equal(2, reads);
        Assert.All(during, a => Assert.Equal(TreeSyncAction.None, a));
        Assert.Equal(TreeListingSync.Signature(S("X")), s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("X"), Empty, busy: false, visible: true).Action);
        // 集まりが変わった: 読む
        Assert.Equal(TreeSyncAction.StartRead, s.Observe(S("X", "Y"), Empty, busy: false, visible: true).Action);
    }

    // ---- O: 行 {}。{A} → 読み直しは {} を当てる (まだ違う) → 歯止め A。{B} → 読む (ここで古い歯止め A を消す)。その最中に {A} が届く。読み直しは {B} を当てる。
    // 終わり: 集まりが変わっていたので帳簿なし。決め直すと、{A} と行 {B} は違い、歯止めは無い → 読む ----
    [Fact]
    public void O_BrakeOfAnOlderSet_DoesNotOutliveAReadStartedForADifferentSet()
    {
        var s = new TreeRowSync();
        var a = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, a.Action);
        Assert.True(s.Settled(a, TreeSyncOutcome.Applied));
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);
        Assert.Equal(TreeListingSync.Signature(S("A")), s.Brake);

        var b = s.Observe(S("B"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, b.Action);
        Assert.Equal(TreeListingSync.Signature(S("B")), b.Signature);
        Assert.Null(s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("A"), Empty, busy: true, visible: true).Action);
        // 読み直しは {B} を当てた。最中に集まりが変わったので、{B} の歯止めは付けない
        Assert.True(s.Settled(b, TreeSyncOutcome.Applied));
        Assert.Null(s.Brake);
        var again = s.Decide(S("B"), busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, again.Action);
        Assert.Equal(TreeListingSync.Signature(S("A")), again.Signature);
    }

    // ---- P: {A} → 読む。その最中に {B}、続けて {A} が届く (別の集まりを通って元に戻った)。終わり: 集まりは変わったので帳簿なし。決め直すと {A} をもう 1 回読み、
    // 今度は歯止めが付く (最中の変化を「始めと終わりの集まりが同じか」で見ない) ----
    [Fact]
    public void P_ChangeThroughAnotherSetAndBackDuringTheRead_CountsAsAChange()
    {
        var s = new TreeRowSync();
        var first = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, first.Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("B"), Empty, busy: true, visible: true).Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("A"), Empty, busy: true, visible: true).Action);
        Assert.True(s.Settled(first, TreeSyncOutcome.Applied));
        Assert.Null(s.Brake);
        var second = s.Decide(Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, second.Action);
        Assert.True(s.Settled(second, TreeSyncOutcome.Applied));
        Assert.Equal(TreeListingSync.Signature(S("A")), s.Brake);
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);
    }

    /// <summary>行 {} に {A} が届き、読み直しが {} を当てて (まだ違う) 歯止め A が付いた状態を作る。</summary>
    private static TreeRowSync BrakedOnA()
    {
        var s = new TreeRowSync();
        var a = s.Observe(S("A"), Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, a.Action);
        Assert.True(s.Settled(a, TreeSyncOutcome.Applied));
        Assert.Equal(TreeSyncAction.None, s.Decide(Empty, busy: false, visible: true).Action);
        Assert.Equal(TreeListingSync.Signature(S("A")), s.Brake);
        return s;
    }

    // ---- Q: 歯止め A。ツリーを隠す。{B} が届く (控えるだけで、読み直しは始まらない)。{A} が届く (集まりは B から A へ変わった)。
    // ツリーを表示した流しの Decide (見えている・最中でない) は、A を読む (最初の A の歯止めが、B を挟んだあとの A を止めない) ----
    [Fact]
    public void Q_BrakeDoesNotSurviveAChangeOfSetThatNeverStartedARead_Hidden()
    {
        var s = BrakedOnA();
        var hiddenB = s.Observe(S("B"), Empty, busy: false, visible: false);
        var brakeAfterB = s.Brake;
        var hiddenA = s.Observe(S("A"), Empty, busy: false, visible: false);
        var drained = s.Decide(Empty, busy: false, visible: true);
        // 要の主張を先に: 表示したあとの決定は A を読む
        Assert.Equal(TreeSyncAction.StartRead, drained.Action);
        Assert.Equal(TreeListingSync.Signature(S("A")), drained.Signature);
        // 途中: B は控え、その時点で古い歯止めは消えている。戻ってきた A も控える
        Assert.Equal(TreeSyncAction.Queue, hiddenB.Action);
        Assert.Null(brakeAfterB);
        Assert.Equal(TreeSyncAction.Queue, hiddenA.Action);
    }

    // ---- R: 歯止め A。ほかの経路の読み直しの最中 (busy) に {B}、続けて {A} が届く (どちらも持つだけ)。その読み直しが終わったあとの Decide は、A を読む ----
    [Fact]
    public void R_BrakeDoesNotSurviveAChangeOfSetDeliveredDuringAnExternalRead_Visible()
    {
        var s = BrakedOnA();
        Assert.Equal(TreeSyncAction.None, s.Observe(S("B"), Empty, busy: true, visible: true).Action);
        Assert.Equal(TreeSyncAction.None, s.Observe(S("A"), Empty, busy: true, visible: true).Action);
        // ほかの経路の読み直しが終わった (行は {} のまま): 決め直す
        var after = s.Decide(Empty, busy: false, visible: true);
        Assert.Equal(TreeSyncAction.StartRead, after.Action);
        Assert.Equal(TreeListingSync.Signature(S("A")), after.Signature);
    }
}
