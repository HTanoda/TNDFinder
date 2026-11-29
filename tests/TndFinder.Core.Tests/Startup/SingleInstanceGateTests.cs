using TndFinder.Core.Startup;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Startup;

public class SingleInstanceGateTests
{
    /// <summary>経過時間の源 (待った分と、受け渡しにかかった分だけ進む)。</summary>
    private sealed class FakeElapsed
    {
        public TimeSpan Now;
    }

    private static (SingleInstanceOutcome Outcome, List<TimeSpan> Waits, int HandOffs) Run(
        bool owns, Func<HandOffResult> handOff, Func<int, bool> gotMutexAtWait, TimeSpan? handOffCost = null)
    {
        var clock = new FakeElapsed();
        var waits = new List<TimeSpan>();
        var handOffs = 0;
        var o = SingleInstanceGate.Decide(owns,
            () =>
            {
                handOffs++;
                clock.Now += handOffCost ?? TimeSpan.Zero;
                return handOff();
            },
            w =>
            {
                if (w == TimeSpan.Zero && waits.Count > 0)
                {
                    // 待たずに見るだけ (最終レビュー A の FA1 で足した確かめ): 待ちには数えず、直前の待ちと同じ答え (その間に放されてはいない)
                    return gotMutexAtWait(waits.Count);
                }
                waits.Add(w);
                clock.Now += w;
                return gotMutexAtWait(waits.Count);
            },
            () => clock.Now);
        return (o, waits, handOffs);
    }

    private static (SingleInstanceOutcome Outcome, List<TimeSpan> Waits, int HandOffs) Run(bool owns, HandOffResult handOff, bool gotMutex) =>
        Run(owns, () => handOff, _ => gotMutex);

    [Fact]
    public void OwnsTheMutex_IsFirst_AndNeitherSendsNorWaits()
    {
        var (o, waits, handOffs) = Run(true, HandOffResult.Delivered, gotMutex: true);

        Assert.Equal(SingleInstanceOutcome.First, o);
        Assert.Equal((0, 0), (handOffs, waits.Count));
        Assert.True(SingleInstanceGate.MayOpenData(o));
    }

    // 待つ長さ: つながったまま返事が来なかったか、それ以外か
    [Fact]
    public void NotConnected_WaitsLong_ForAPreviousInstanceThatIsClosing()
    {
        Assert.Equal(SingleInstanceGate.MutexWait, SingleInstanceGate.MutexWaitFor(connected: false, replied: false));
        // N4 / M6: 閉じ始めから終わるまでの最悪値 (約 18 秒) より長い
        Assert.Equal(TimeSpan.FromSeconds(20), SingleInstanceGate.MutexWait);
    }

    [Fact]
    public void ConnectedWithoutReply_WaitsOnlyBriefly_BecauseThePreviousInstanceIsAliveButFrozen()
    {
        // つながったまま返事が時間内に来ない: 受け口のスレッドまで止まっている (生きていて固まっている)
        Assert.Equal(TimeSpan.FromSeconds(2), SingleInstanceGate.MutexWaitFor(connected: true, replied: false));
        // 返事の待ち 3 秒 + 短い待ち 2 秒 = 約 5 秒で知らせ
        Assert.Equal(TimeSpan.FromSeconds(5), SingleInstanceGate.ReplyWait + SingleInstanceGate.FrozenMutexWait);
    }

    [Fact]
    public void Replied_DoesNotWait()
    {
        Assert.Equal(TimeSpan.Zero, SingleInstanceGate.MutexWaitFor(connected: true, replied: true));
    }

    // 表: 受け渡しの結果 × ミューテックスが取れた / 取れない
    [Theory]
    [InlineData(HandOffResult.Delivered, true, SingleInstanceOutcome.HandedOver, 0, 0)]
    [InlineData(HandOffResult.Delivered, false, SingleInstanceOutcome.HandedOver, 0, 0)]
    [InlineData(HandOffResult.NoReply, true, SingleInstanceOutcome.PreviousEnded, 1, 2)]
    [InlineData(HandOffResult.NoReply, false, SingleInstanceOutcome.Unresponsive, 1, 2)]
    [InlineData(HandOffResult.NotConnected, true, SingleInstanceOutcome.PreviousEnded, 1, 1)]
    [InlineData(HandOffResult.NotConnected, false, SingleInstanceOutcome.Unconfirmed, 20, 1)]
    [InlineData(HandOffResult.Closing, true, SingleInstanceOutcome.PreviousEnded, 1, 1)]
    [InlineData(HandOffResult.Closing, false, SingleInstanceOutcome.Unconfirmed, 20, 1)]
    [InlineData(HandOffResult.Dropped, true, SingleInstanceOutcome.PreviousEnded, 1, 1)]
    [InlineData(HandOffResult.Dropped, false, SingleInstanceOutcome.Unconfirmed, 20, 1)]
    public void HandOff_ByMutex(HandOffResult handOff, bool gotMutex, SingleInstanceOutcome expected, int waitCalls, int eachWaitSeconds)
    {
        var (o, waits, _) = Run(false, handOff, gotMutex);

        Assert.Equal(expected, o);
        Assert.Equal(waitCalls, waits.Count);
        Assert.All(waits, w => Assert.Equal(TimeSpan.FromSeconds(eachWaitSeconds), w));
    }

    [Theory]
    [InlineData(HandOffResult.Closing)]
    [InlineData(HandOffResult.Dropped)]
    public void ClosingPreviousInstance_DeclinedOrDropped_IsNotCalledFrozen(HandOffResult handOff)
    {
        // N4: 閉じ始める直前につながって切れた / 「処理できない」と返された。ふつうに閉じているだけなので、
        // 「応答がありません。タスク マネージャーで…」を出さず、長く待つ (つながらなかったのと同じ)
        var (o, waits, _) = Run(false, handOff, gotMutex: false);

        Assert.NotEqual(SingleInstanceOutcome.Unresponsive, o);
        Assert.Equal(SingleInstanceGate.MutexWait, TimeSpan.FromTicks(waits.Sum(w => w.Ticks)));
    }

    [Fact]
    public void LongWait_IsSliced_AndRetriesTheHandOff_SoALaterInstanceHandsOverToTheOneThatWon()
    {
        // M3: 閉じている途中に 2 回起動した。先に取ったほうが動き出したら、遅いほうはそちらへ渡して終わる (20 秒待ち続けない)
        var results = new Queue<HandOffResult>(new[] { HandOffResult.NotConnected, HandOffResult.NotConnected, HandOffResult.Delivered });

        var (o, waits, handOffs) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.HandedOver, o);
        Assert.Equal(3, handOffs);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1) }, waits);
    }

    [Fact]
    public void LongWait_CountsTheTimeSpentHandingOff()
    {
        // 試し直しに時間がかかっても (つながる待ち 2 秒など)、合計は MutexWait を大きく超えない
        var (o, waits, handOffs) = Run(false, () => HandOffResult.NotConnected, _ => false, handOffCost: TimeSpan.FromSeconds(2));

        Assert.Equal(SingleInstanceOutcome.Unconfirmed, o);
        var total = TimeSpan.FromTicks(waits.Sum(w => w.Ticks)) + TimeSpan.FromSeconds(2) * handOffs;
        Assert.InRange(total, SingleInstanceGate.MutexWait, SingleInstanceGate.MutexWait + TimeSpan.FromSeconds(3));
    }

    /// <summary>
    /// 最終レビュー A の FA1: 先の起動が、長い待ちの最後の渡し直し (つなぐ待ち 2 秒) の間にミューテックスを放したら、「確認できませんでした」ではなく取れる。
    /// 直す前は、最後の渡し直しで残り時間を使い切り、ミューテックスを見ないまま Unconfirmed を返していた (最後に見るのは約 18 秒の時点)。
    /// </summary>
    [Fact]
    public void LongWait_TakesTheMutex_WhenItIsReleasedDuringTheLastHandOff()
    {
        var clock = new FakeElapsed();
        var releasedAt = TimeSpan.FromSeconds(18.5);
        var o = SingleInstanceGate.Decide(false,
            () =>
            {
                clock.Now += TimeSpan.FromSeconds(2);
                return HandOffResult.NotConnected;
            },
            w =>
            {
                clock.Now += w > TimeSpan.Zero && clock.Now < releasedAt && clock.Now + w >= releasedAt ? releasedAt - clock.Now : w;
                return clock.Now >= releasedAt;
            },
            () => clock.Now);

        Assert.Equal(SingleInstanceOutcome.PreviousEnded, o);
    }

    [Fact]
    public void Retry_ThatReachesAFrozenInstance_WaitsBriefly()
    {
        var results = new Queue<HandOffResult>(new[] { HandOffResult.NotConnected, HandOffResult.NoReply });

        var (o, waits, _) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.Unresponsive, o);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }, waits);
    }

    [Fact]
    public void NoReply_FromAFrozenUi_IsNotHandedOver_AndMustNotOpenTheData()
    {
        var (o, _, _) = Run(false, HandOffResult.NoReply, gotMutex: false);

        Assert.NotEqual(SingleInstanceOutcome.HandedOver, o);
        Assert.False(SingleInstanceGate.MayOpenData(o));
        Assert.NotNull(SingleInstanceGate.MessageFor(o));
    }

    [Fact]
    public void TryAgain_RunsTheSameStepsAgain_AndHandsOverOnceThePreviousInstanceRecovers()
    {
        // 知らせの「もう一度確かめる」= 同じ手順をやり直す。先の起動の画面が戻っていれば、今度は渡せる
        var results = new Queue<HandOffResult>(new[] { HandOffResult.NoReply, HandOffResult.Delivered });

        var (first, _, _) = Run(false, results.Dequeue, _ => false);
        var (second, _, _) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.Unresponsive, first);
        Assert.Equal(SingleInstanceOutcome.HandedOver, second);
    }

    [Fact]
    public void Split_SeparatesStayedConnectedAndReplied()
    {
        Assert.Equal((true, true), SingleInstanceGate.Split(HandOffResult.Delivered));
        Assert.Equal((true, false), SingleInstanceGate.Split(HandOffResult.NoReply));
        Assert.Equal((false, false), SingleInstanceGate.Split(HandOffResult.NotConnected));
        // N4: 「処理できない」と「何も来ずに切れた」は、つながらなかったのと同じ
        Assert.Equal((false, false), SingleInstanceGate.Split(HandOffResult.Closing));
        Assert.Equal((false, false), SingleInstanceGate.Split(HandOffResult.Dropped));
    }

    // ---- 送った側: 返事の読み取り (N4: 3 種類) ----

    [Fact]
    public void Reply_Handled_IsDelivered()
    {
        Assert.Equal(HandOffResult.Delivered, SingleInstanceGate.ResultOfReply(1, SingleInstanceGate.HandledByte, timedOut: false));
    }

    [Fact]
    public void Reply_Declined_IsDeclined()
    {
        Assert.Equal(HandOffResult.Closing, SingleInstanceGate.ResultOfReply(1, SingleInstanceGate.ClosingByte, timedOut: false));
    }

    [Fact]
    public void Reply_ClosedWithoutAByte_IsDropped_NotNoReply()
    {
        // 先の起動が閉じ始めて受け口を閉じた: 返事が来ずに切れた。「固まっている」ではない
        Assert.Equal(HandOffResult.Dropped, SingleInstanceGate.ResultOfReply(0, 0, timedOut: false));
        Assert.Equal(HandOffResult.Dropped, SingleInstanceGate.ResultOfReply(1, 0x41, timedOut: false));
    }

    [Fact]
    public void Reply_TimedOutWhileConnected_IsNoReply()
    {
        Assert.Equal(HandOffResult.NoReply, SingleInstanceGate.ResultOfReply(0, 0, timedOut: true));
    }

    // ---- 受けた側: 何を返すか (N4) ----

    /// <summary>画面に積んだ処理の代わり。待ちの結果・取りやめの成否・終わったときの状態を決めておく (Q4: 状態で運ぶ)。</summary>
    private sealed class FakePending(Func<TimeSpan, HandOffRunState> wait, bool abortSucceeds, HandOffRunState end = HandOffRunState.TookIt) : IPendingHandOff
    {
        public int WaitedToEnd;
        public int Aborted;

        public HandOffRunState Wait(TimeSpan timeout) => wait(timeout);

        public bool Abort()
        {
            Aborted++;
            return abortSucceeds;
        }

        public HandOffRunState WaitToEnd()
        {
            WaitedToEnd++;
            return end;
        }
    }

    [Fact]
    public void Receiver_HandledInTime_RepliesHandled()
    {
        var op = new FakePending(_ => HandOffRunState.TookIt, abortSucceeds: true);

        Assert.Equal(HandOffReply.Handled, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
        Assert.Equal(0, op.Aborted);
    }

    [Fact]
    public void Receiver_NotClosing_NotInTime_AbortSucceeded_RepliesUiBusy()
    {
        // Q1: 閉じ始めていないのに画面が 2 秒で受けられなかった = 画面が止まっている。「閉じている」とは別の返事
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: true);

        Assert.Equal(HandOffReply.UiBusy, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
        Assert.Equal(1, op.Aborted);
    }

    [Fact]
    public void Receiver_ClosingStartedDuringTheUiWait_AbortSucceeded_RepliesClosing()
    {
        // 受け取ったときは閉じ始めていなかったが、2 秒の待ちのあいだに閉じ始めた (画面は終了時の保存で埋まっている)
        var calls = 0;
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: true);

        var reply = SingleInstanceGate.ReceiverReply(closing: () => ++calls > 1, startupDone: true, () => op);

        Assert.Equal(HandOffReply.Closing, reply);
        Assert.Equal(1, op.Aborted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Receiver_AbortFailed_IsHandled_WhetherClosingOrNot(bool closingAtTimeout)
    {
        var calls = 0;
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: false, end: HandOffRunState.TookIt);

        var reply = SingleInstanceGate.ReceiverReply(closing: () => ++calls > 1 && closingAtTimeout, startupDone: true, () => op);

        Assert.Equal(HandOffReply.Handled, reply);
        Assert.Equal(1, op.WaitedToEnd);
    }

    [Fact]
    public void Reply_UiBusyByte_IsUiBusy()
    {
        Assert.Equal(HandOffResult.UiBusy, SingleInstanceGate.ResultOfReply(1, SingleInstanceGate.UiBusyByte, timedOut: false));
        Assert.NotEqual(SingleInstanceGate.ClosingByte, SingleInstanceGate.UiBusyByte);
    }

    // ---- 送った側: UiBusy は短い道 (Q1) ----

    [Fact]
    public void UiBusy_ThenDelivered_HandsOver_AfterOneShortWait()
    {
        // 画面が 2 秒ほど忙しかっただけ: 1 回だけ渡し直して、渡せたらふつうに終わる
        var results = new Queue<HandOffResult>(new[] { HandOffResult.UiBusy, HandOffResult.Delivered });

        var (o, waits, handOffs) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.HandedOver, o);
        Assert.Equal(new[] { SingleInstanceGate.FrozenMutexWait }, waits);
        Assert.Equal(2, handOffs);
    }

    [Theory]
    [InlineData(HandOffResult.UiBusy)]
    [InlineData(HandOffResult.NoReply)]
    public void UiBusy_ThenStillFrozen_IsUnresponsive_WithoutAnotherLongWait(HandOffResult second)
    {
        var results = new Queue<HandOffResult>(new[] { HandOffResult.UiBusy, second });

        var (o, waits, handOffs) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.Unresponsive, o);
        Assert.Equal(2, handOffs);
        Assert.Equal(SingleInstanceGate.FrozenMutexWait, waits[0]);
        Assert.True(TimeSpan.FromTicks(waits.Sum(w => w.Ticks)) <= SingleInstanceGate.FrozenMutexWait);
    }

    [Theory]
    [InlineData(HandOffResult.Closing)]
    [InlineData(HandOffResult.Dropped)]
    [InlineData(HandOffResult.NotConnected)]
    public void UiBusy_ThenClosing_SwitchesToTheLongWait_CountingTheTimeSpent(HandOffResult second)
    {
        // 2 回目で「閉じている」と分かった: 長い待ちに切り替える (すでに待った 2 秒も合計に数える)
        var results = new Queue<HandOffResult>(new[] { HandOffResult.UiBusy, second });

        var (o, waits, _) = Run(false, () => results.Count > 0 ? results.Dequeue() : second, _ => false);

        Assert.Equal(SingleInstanceOutcome.Unconfirmed, o);
        Assert.Equal(SingleInstanceGate.FrozenMutexWait, waits[0]);
        Assert.All(waits.Skip(1), w => Assert.True(w <= SingleInstanceGate.MutexWaitSlice));
        Assert.Equal(SingleInstanceGate.MutexWait, TimeSpan.FromTicks(waits.Sum(w => w.Ticks)));
    }

    [Fact]
    public void UiBusy_MutexFreedDuringTheShortWait_StartsNormally()
    {
        var (o, waits, handOffs) = Run(false, () => HandOffResult.UiBusy, n => n == 1);

        Assert.Equal(SingleInstanceOutcome.PreviousEnded, o);
        Assert.Equal(1, handOffs);
        Assert.Single(waits);
    }

    [Fact]
    public void FrozenUi_IsReportedInAboutFiveToSixSeconds()
    {
        // 画面だけ固まった先の起動: 受け口は 2 秒待ってから UiBusy を返す。2 回とも UiBusy
        var (o, waits, handOffs) = Run(false, () => HandOffResult.UiBusy, _ => false, handOffCost: SingleInstanceGate.ReceiverUiWait);

        var total = TimeSpan.FromTicks(waits.Sum(w => w.Ticks)) + SingleInstanceGate.ReceiverUiWait * handOffs;
        Assert.Equal(SingleInstanceOutcome.Unresponsive, o);
        Assert.InRange(total, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(6.5));
    }

    [Fact]
    public void Receiver_AbortFailedBecauseItAlreadyRuns_WaitsAndRepliesHandled()
    {
        // 2 秒の時点で処理が始まっていた: フォルダーは開く。「処理した」を返さないと、「もう一度確かめる」で同じフォルダーが 2 回開く
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: false, end: HandOffRunState.TookIt);

        var reply = SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op);

        Assert.Equal(HandOffReply.Handled, reply);
        Assert.Equal(1, op.WaitedToEnd);
    }

    // ---- Q4: 画面に積んだ処理の終わりの状態から返事を決める ----

    [Fact]
    public void Receiver_AbortedByShutdownBeforeTheWaitEnded_RepliesClosing()
    {
        // 閉じる処理 (Dispatcher の終了) が、待ちのあいだに積んだ物を取りやめた: 何も開いていない
        var op = new FakePending(_ => HandOffRunState.Aborted, abortSucceeds: false, end: HandOffRunState.Aborted);

        Assert.Equal(HandOffReply.Closing, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
    }

    [Fact]
    public void Receiver_AlreadyAbortedWhenAbortIsCalled_RepliesClosing()
    {
        // Abort() が false なのは「もう走っている」だけでなく「もう取りやめられていた」こともある
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: false, end: HandOffRunState.Aborted);

        Assert.Equal(HandOffReply.Closing, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
    }

    [Fact]
    public void Receiver_RanAfterClosingBegan_RepliesClosing()
    {
        // 画面で走った時点で閉じ始めていたので、何も開かずに断った
        var op = new FakePending(_ => HandOffRunState.DeclinedClosing, abortSucceeds: false, end: HandOffRunState.DeclinedClosing);

        Assert.Equal(HandOffReply.Closing, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
    }

    [Theory]
    [InlineData(HandOffRunState.TookIt, HandOffReply.Handled)]
    [InlineData(HandOffRunState.Aborted, HandOffReply.Closing)]
    [InlineData(HandOffRunState.DeclinedClosing, HandOffReply.Closing)]
    public void Receiver_StillRunningAtTheWait_WaitsForTheEnd_AndDecidesFromIt(HandOffRunState end, HandOffReply expected)
    {
        var op = new FakePending(_ => HandOffRunState.Running, abortSucceeds: false, end: end);

        var reply = SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op);

        Assert.Equal(expected, reply);
        Assert.Equal(1, op.WaitedToEnd);
        Assert.Equal(0, op.Aborted);
    }

    [Fact]
    public void Receiver_AbortFailed_ThenDeclinedBecauseClosing_RepliesClosing()
    {
        var op = new FakePending(_ => HandOffRunState.Pending, abortSucceeds: false, end: HandOffRunState.DeclinedClosing);

        Assert.Equal(HandOffReply.Closing, SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: true, () => op));
    }

    [Fact]
    public void UiSide_ClosingWhenItRuns_DeclinesWithoutOpening()
    {
        var opened = 0;

        var took = SingleInstanceGate.RunOnUi(closing: true, () => opened++);
        var tookOpen = SingleInstanceGate.RunOnUi(closing: false, () => opened++);

        Assert.False(took);
        Assert.True(tookOpen);
        Assert.Equal(1, opened);
    }

    [Fact]
    public void UiSide_NoWindowYet_DeclinesWithoutOpeningOrQueueing()
    {
        // 最終レビュー A の FA3: 窓がまだ無いのに「処理した」と返すと、何も開かれないまま送った側が終わる
        var opened = 0;

        var took = SingleInstanceGate.RunOnUi(closing: false, windowReady: false, () => opened++);

        Assert.False(took);
        Assert.Equal(0, opened);
    }

    [Fact]
    public void Pipe_AfterTheListenerWasToldToStop_SendsNothing()
    {
        // 止める合図のあとは、決めた返事も含めて何も送らない (送った側は「切れた」= 長い待ち)
        Assert.Null(SingleInstanceGate.ByteToSend(HandOffReply.Handled, stopping: true));
        Assert.Null(SingleInstanceGate.ByteToSend(HandOffReply.UiBusy, stopping: true));
        Assert.Equal(SingleInstanceGate.HandledByte, SingleInstanceGate.ByteToSend(HandOffReply.Handled, stopping: false));
        Assert.Equal(SingleInstanceGate.UiBusyByte, SingleInstanceGate.ByteToSend(HandOffReply.UiBusy, stopping: false));
        Assert.Equal(SingleInstanceGate.ClosingByte, SingleInstanceGate.ByteToSend(HandOffReply.Closing, stopping: false));
    }

    [Fact]
    public void Receiver_Closing_DeclinesWithoutPosting()
    {
        var posted = 0;

        var reply = SingleInstanceGate.ReceiverReply(closing: () => true, startupDone: true, () =>
        {
            posted++;
            return new FakePending(_ => HandOffRunState.TookIt, true);
        });

        Assert.Equal(HandOffReply.Closing, reply);
        Assert.Equal(0, posted);
    }

    // ---- Q6: 起動の途中の先の起動は「起動の途中」と返し、積まない ----

    [Fact]
    public void Receiver_StillStarting_RepliesStarting_AndPostsNothing()
    {
        // 窓がまだ無い: 積まずに「起動の途中」。送った側は区切って待ち、窓が出たあとの渡し直しで渡す (積むのはそのときの 1 回だけ)
        var posted = 0;

        var reply = SingleInstanceGate.ReceiverReply(closing: () => false, startupDone: false, () =>
        {
            posted++;
            return new FakePending(_ => HandOffRunState.TookIt, true);
        });

        Assert.Equal(HandOffReply.Starting, reply);
        Assert.Equal(0, posted);
    }

    [Fact]
    public void Receiver_ClosingWinsOverStarting()
    {
        var reply = SingleInstanceGate.ReceiverReply(closing: () => true, startupDone: false, () => new FakePending(_ => HandOffRunState.TookIt, true));

        Assert.Equal(HandOffReply.Closing, reply);
    }

    [Fact]
    public void Reply_StartingByte_IsStarting_AndIsSentAsItsOwnByte()
    {
        Assert.Equal(HandOffResult.Starting, SingleInstanceGate.ResultOfReply(1, SingleInstanceGate.StartingByte, timedOut: false));
        Assert.Equal(SingleInstanceGate.StartingByte, SingleInstanceGate.ByteToSend(HandOffReply.Starting, stopping: false));
        Assert.Equal(4, new[] { SingleInstanceGate.HandledByte, SingleInstanceGate.ClosingByte, SingleInstanceGate.UiBusyByte, SingleInstanceGate.StartingByte }.Distinct().Count());
    }

    [Fact]
    public void Starting_ThenHandled_HandsOverOnce()
    {
        var results = new Queue<HandOffResult>(new[] { HandOffResult.Starting, HandOffResult.Starting, HandOffResult.Delivered });

        var (o, waits, handOffs) = Run(false, results.Dequeue, _ => false);

        Assert.Equal(SingleInstanceOutcome.HandedOver, o);
        Assert.Equal(3, handOffs);
        Assert.Equal(new[] { SingleInstanceGate.MutexWaitSlice, SingleInstanceGate.MutexWaitSlice }, waits);
    }

    [Fact]
    public void Starting_UntilTheBound_IsUnconfirmed_NeverHandedOver()
    {
        // 先の起動が起動の途中で止まった: 黙って終了コード 0 で終わらず、20 秒で「起動を確認できませんでした」
        var (o, waits, _) = Run(false, () => HandOffResult.Starting, _ => false);

        Assert.Equal(SingleInstanceOutcome.Unconfirmed, o);
        Assert.Equal(SingleInstanceGate.MutexWait, TimeSpan.FromTicks(waits.Sum(w => w.Ticks)));
        Assert.All(waits, w => Assert.Equal(SingleInstanceGate.MutexWaitSlice, w));
    }

    [Fact]
    public void Starting_ThenClosing_ThenOwnsTheMutex_Starts()
    {
        var results = new Queue<HandOffResult>(new[] { HandOffResult.Starting, HandOffResult.Closing });

        var (o, waits, _) = Run(false, () => results.Count > 0 ? results.Dequeue() : HandOffResult.NotConnected, n => n == 3);

        Assert.Equal(SingleInstanceOutcome.PreviousEnded, o);
        Assert.Equal(3, waits.Count);
    }

    [Fact]
    public void Unconfirmed_HasItsOwnMessage_WithoutClaimingItIsFrozen()
    {
        var text = SingleInstanceGate.MessageFor(SingleInstanceOutcome.Unconfirmed);

        Assert.NotNull(text);
        Assert.Contains("確認できませんでした", text);
        Assert.DoesNotContain("タスク マネージャーで終了してから", text);
        Assert.Contains("タスク マネージャーで終了してから", SingleInstanceGate.MessageFor(SingleInstanceOutcome.Unresponsive));
        Assert.Null(SingleInstanceGate.MessageFor(SingleInstanceOutcome.First));
    }

    [Fact]
    public void MutexWait_IsLongerThanTheWorstExitOfThePreviousInstance()
    {
        // M6: 前の起動は、閉じ始めてから書き込みの列を合計 10 秒まで待ち、そのあとファイル操作を終える段 (Task 5 F7・修正 T3: 閉じたときの名前の変更は
        // 閉じ始めから 5 秒まで、走っている変更の操作と verb のスレッドの貼り付けは同じ上限で閉じ始めから 10 秒まで、ただし最短 3 秒。どちらの締め切りも
        // 列の待ちの 10 秒の中なので、列を上限まで待ったあとは最短の 3 秒。そのあと verb のスレッドを止める 1 秒と、取り消した貼り付けの数えを待つ 0.2 秒)、
        // 計測ログ 1 秒、アイコン 2 秒とデータベースを閉じる待ち (2 つ × 0.5 秒) をしてからミューテックスを放す。最悪 10 + 3 + 1 + 0.2 + 1 + 2 + 1 = 18.2 秒
        Assert.True(FileOpsExit.RenameDeadline <= ExitDrain.TotalWait && FileOpsExit.ModifyingDeadline <= ExitDrain.TotalWait);
        var fileOps = FileOpsExit.RenameWait(ExitDrain.TotalWait)
                      + FileOpsExit.JoinWait(ExitDrain.TotalWait, modifyingRunning: true)
                      + FileOpsExit.VerbThreadStop + FileOpsExit.PasteCountSettle;
        var worstExit = ExitDrain.TotalWait + fileOps + TimeSpan.FromSeconds(1 + 2) + ExitDrain.DatabaseCloseWait * 2;
        Assert.Equal(TimeSpan.FromSeconds(18.2), worstExit);
        Assert.True(SingleInstanceGate.MutexWait > worstExit);
    }
}
