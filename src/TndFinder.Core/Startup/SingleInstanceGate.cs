using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Startup;

/// <summary>単一起動の確認の結果 (<see cref="SingleInstanceGate.Decide"/>)。</summary>
public enum SingleInstanceOutcome
{
    /// <summary>ミューテックスを作った (最初の起動)。</summary>
    First,

    /// <summary>先に動いている起動へパスを渡し、画面のスレッドで受け取ったと返事が来た (この起動は終わる)。</summary>
    HandedOver,

    /// <summary>渡せなかったが、前の起動の終了 (ミューテックスの解放) を待って取れた。</summary>
    PreviousEnded,

    /// <summary>受け口にはつながったまま返事が時間内に来ず、待っても取れなかった (先の起動の受け口のスレッドまで止まっている)。</summary>
    Unresponsive,

    /// <summary>
    /// 受け口につながらない・「処理できない」と返された・返事が来ずに切れたまま、待っても取れなかった
    /// (画面が固まっている・受け口を作れなかった・終了が長引いている。どれかは分からない)。
    /// </summary>
    Unconfirmed,
}

/// <summary>先の起動へパスを渡した結果 (送った側。<see cref="SingleInstanceGate.ResultOfReply"/>)。</summary>
public enum HandOffResult
{
    /// <summary>渡せて、画面のスレッドで受け取ったと返事が来た。</summary>
    Delivered,

    /// <summary>つながって渡したまま、返事が時間内に来なかった (受け口のスレッドまで止まっている)。</summary>
    NoReply,

    /// <summary>受け口につながらなかった (無い・閉じた・閉じている途中)。</summary>
    NotConnected,

    /// <summary>「閉じている」と返事が来た (閉じ始めていた。Task 6 N4・Q1)。つながらなかったのと同じ扱い (長い待ち)。</summary>
    Closing,

    /// <summary>つながったが、何も来ずに切れた (閉じ始めて受け口を閉じた。Task 6 N4)。つながらなかったのと同じ扱い。</summary>
    Dropped,

    /// <summary>
    /// 「画面が受けられない」と返事が来た (閉じ始めていないのに、画面が時間内に受けられず取りやめた。Task 6 Q1)。
    /// 画面だけ固まっているかもしれない: 短く待って 1 回だけ渡し直す。
    /// </summary>
    UiBusy,

    /// <summary>「起動の途中」と返事が来た (先の起動は起動の処理を終えていないため受け取らなかった。窓は出ていることがある。何も積んでいない。Task 6 Q6)。つながらなかったのと同じ扱い (区切って待ち、渡し直す)。</summary>
    Starting,
}

/// <summary>受けた側が送り返す返事 (<see cref="SingleInstanceGate.ReceiverReply"/>)。</summary>
public enum HandOffReply
{
    /// <summary>画面のスレッドで処理した (か、処理が始まっていて終わるのを待った)。</summary>
    Handled,

    /// <summary>閉じている (受け取ったとき、または画面の待ちが切れたときに閉じ始めていた。取りやめた)。</summary>
    Closing,

    /// <summary>閉じ始めていないのに、画面が時間内に受けられなかった (取りやめた。Q1)。</summary>
    UiBusy,

    /// <summary>この起動は起動の処理を終えていない (窓は出ていることがある)。積まない (Q6)。</summary>
    Starting,
}

/// <summary>画面のスレッドへ積んだ受け取りの処理の状態 (Task 6 Q4: 「走っている」と「もう取りやめられた」を bool で混ぜない)。</summary>
public enum HandOffRunState
{
    /// <summary>まだ始まっていない。</summary>
    Pending,

    /// <summary>走っている。</summary>
    Running,

    /// <summary>終わって、受け取った (パスを開いた・窓を前に出した)。</summary>
    TookIt,

    /// <summary>終わったが、走った時点で閉じ始めていたので何もせずに断った。</summary>
    DeclinedClosing,

    /// <summary>取りやめられた (閉じる処理・Dispatcher の終了、または自分の Abort)。何も開いていない。</summary>
    Aborted,
}

/// <summary>画面のスレッドへ積んだ受け取りの処理 (App は Dispatcher の操作を包む。確認用に差し替えられる)。</summary>
public interface IPendingHandOff
{
    /// <summary>最大 <paramref name="timeout"/> 待ち、そのときの状態を返す (終わっていなければ Pending か Running)。</summary>
    HandOffRunState Wait(TimeSpan timeout);

    /// <summary>まだ始まっていなければ取りやめて true。もう始まっている・終わっている・取りやめられていたら false。</summary>
    bool Abort();

    /// <summary>終わるまで待ち、終わりの状態 (TookIt / DeclinedClosing / Aborted) を返す。</summary>
    HandOffRunState WaitToEnd();
}

/// <summary>
/// 単一起動の確認の順と、データ (workspace.db・設定) を開いてよいか (Task 6 A1・D8・E1・N4)。
/// 順: 持っていれば最初の起動 → 渡して返事が来たら終わる → 前の起動の終了を待つ → それでも取れなければ「応答なし」か「確認できない」。
/// 「応答なし」で起動を続けると、2 つのプロセスが同じデータベースと設定を書き、どちらも作業場の全体を自分の古い写しで上書きしうる。
/// 渡せたかを「受け口が読み終えた」ではなく「画面のスレッドが処理した」で決めるのは、画面だけ固まった先の起動へ渡して、黙って終わらないため (E1)。
/// </summary>
public static class SingleInstanceGate
{
    /// <summary>渡したあと、返事を待つ上限 (受けた側が画面を待つ <see cref="ReceiverUiWait"/> より長い)。</summary>
    public static readonly TimeSpan ReplyWait = TimeSpan.FromSeconds(3);

    /// <summary>受けた側が、画面のスレッドで受け取りを処理できるまで待つ上限。</summary>
    public static readonly TimeSpan ReceiverUiWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 前の起動の終了 (ミューテックスの解放) を待つ上限 (Task 6 N4 / M6)。前の起動は、窓を閉じ始めてから書き込みの列を合計
    /// <see cref="ExitDrain.TotalWait"/> (10 秒) まで待ち、そのあと後始末 (ファイル操作を終える段 (<see cref="FileOpsExit"/>): 走っている変更の操作と verb のスレッドの貼り付けは
    /// 閉じ始めから 10 秒まで待つが、その締め切りは列の待ちの中なので、列を上限まで待ったあとは最短の 3 秒。続けて verb のスレッドを止める 1 秒と取り消しの数えの 0.2 秒。
    /// 計測ログ 1 秒、アイコン 2 秒) とデータベースを閉じる待ち (<see cref="ExitDrain.DatabaseCloseWait"/> × 2 = 1 秒) をしてから放す。最悪で約 18.2 秒 (Task 5 修正 T3)。それより長くする
    /// (この経路は先が終わるのを黙って待つだけなので、長くてよい)。
    /// この上限は「区切りの待ち (<see cref="MutexWaitSlice"/>) と渡し直し (1 回 約 2 秒) を合わせた経過」で数える。渡し直しの間はミューテックスを見ていないので、
    /// 各周の渡し直しの前と、<see cref="SingleInstanceOutcome.Unconfirmed"/> を返す前に、ゼロ待ちで 1 回見る (最終レビュー A の FA1。最後の渡し直しの間に放されても取れる)。
    /// </summary>
    public static readonly TimeSpan MutexWait = TimeSpan.FromSeconds(20);

    /// <summary>長い待ちを区切る長さ。区切りごとに受け渡しを試し直す (M3: 先に取った起動が動き出していれば、そちらへ渡して終わる)。</summary>
    public static readonly TimeSpan MutexWaitSlice = TimeSpan.FromSeconds(1);

    /// <summary>つながったまま返事が来なかったとき (先の起動は生きていて固まっている) に、ミューテックスを待つ短い上限。</summary>
    public static readonly TimeSpan FrozenMutexWait = TimeSpan.FromSeconds(2);

    /// <summary>受けた側が「処理した」ときに送り返す 1 バイト。</summary>
    public const byte HandledByte = 0x06;

    /// <summary>受けた側が「閉じている」ときに送り返す 1 バイト。</summary>
    public const byte ClosingByte = 0x15;

    /// <summary>受けた側が「閉じていないが、画面が時間内に受けられなかった」ときに送り返す 1 バイト (Q1)。</summary>
    public const byte UiBusyByte = 0x16;

    /// <summary>受けた側が「起動の途中 (起動の処理を終えていない)」ときに送り返す 1 バイト (Q6)。</summary>
    public const byte StartingByte = 0x17;

    /// <summary>
    /// 受け渡しの結果から、ミューテックスを待つ長さを決める。
    /// 返事が来た → 待たない (渡して終わる)。
    /// つながらない・「処理できない」・返事が来ずに切れた → 先の起動は終了の途中かもういない: 長く待つ (<see cref="MutexWait"/>。終わればふつうに起動する)。
    /// つながったまま返事が来ない → 先の起動は受け口のスレッドまで止まっている: 短く待つ (<see cref="FrozenMutexWait"/>) だけで知らせを出す。
    /// </summary>
    public static TimeSpan MutexWaitFor(bool connected, bool replied) =>
        replied ? TimeSpan.Zero : connected ? FrozenMutexWait : MutexWait;

    /// <summary>
    /// 受け渡しの結果を、つながったままだったか・返事が来たかに分ける。「処理できない」と「何も来ずに切れた」は、
    /// つながらなかったのと同じ (N4: 閉じ始める直前につながっただけの、ふつうに閉じている先の起動を「固まっている」と見ない)。
    /// </summary>
    public static (bool Connected, bool Replied) Split(HandOffResult r) =>
        (r is HandOffResult.Delivered or HandOffResult.NoReply, r == HandOffResult.Delivered);

    /// <summary>
    /// 送った側: 返事の読み取りの結果 (読めたバイト数・そのバイト・時間切れか) を、受け渡しの結果にする (N4)。
    /// 時間切れ → <see cref="HandOffResult.NoReply"/>。「処理した」→ Delivered。「閉じている」→ Closing。「画面が受けられない」→ UiBusy。「起動の途中」→ Starting。
    /// 何も来ずに切れた・知らないバイト → Dropped。
    /// </summary>
    public static HandOffResult ResultOfReply(int bytesRead, byte reply, bool timedOut)
    {
        if (timedOut)
        {
            return HandOffResult.NoReply;
        }
        if (bytesRead != 1)
        {
            return HandOffResult.Dropped;
        }
        return reply switch
        {
            HandledByte => HandOffResult.Delivered,
            ClosingByte => HandOffResult.Closing,
            UiBusyByte => HandOffResult.UiBusy,
            StartingByte => HandOffResult.Starting,
            _ => HandOffResult.Dropped,
        };
    }

    /// <summary>
    /// 受けた側 (受け口のスレッド): 何を返すか (N4)。閉じ始めていたら、画面に積まずに「閉じている」。
    /// この起動がまだ起動の処理を終えていない (<paramref name="startupDone"/> が false。窓はもう出ていることがある) なら、積まずに「起動の途中」(Q6)。
    /// そうでなければ画面に積んで (<paramref name="post"/>) <see cref="ReceiverUiWait"/> まで待ち、
    /// 返事は処理の終わりの状態から決める (Q4): 受け取った (TookIt) ときだけ「処理した」。取りやめられた (閉じる処理・Dispatcher の終了) か、
    /// 走った時点で閉じ始めていて断った (DeclinedClosing) なら「閉じている」(送った側は長く待ち、先が終わったらふつうに起動する)。
    /// 待ちの時点で走っていれば、終わるまで待ってから決める。間に合わず、まだ始まっていなければ取りやめ、自分で取りやめられたら
    /// 閉じ始めていれば「閉じている」、そうでなければ「画面が受けられない」(Q1)。取りやめられなかった (もう走っている・もう取りやめられていた) なら、
    /// 終わるのを待って、その状態で決める (走って受け取ったのに「処理した」を返さないと、「もう一度確かめる」で同じフォルダーが 2 回開く)。
    /// </summary>
    public static HandOffReply ReceiverReply(Func<bool> closing, bool startupDone, Func<IPendingHandOff> post)
    {
        ArgumentNullException.ThrowIfNull(closing);
        ArgumentNullException.ThrowIfNull(post);
        if (closing())
        {
            return HandOffReply.Closing;
        }
        if (!startupDone)
        {
            // 起動の処理を終えていない: 積まずに「起動の途中」と返す (Task 6 Q6。前の裁定を改めた: 積んで「処理した」と返すと、
            // 起動が終わらなかったとき、あとの起動は黙って消え、何も出ない)。送った側は区切って待ち、起動の処理を終えたあとの渡し直しで渡す
            return HandOffReply.Starting;
        }
        var op = post();
        var state = op.Wait(ReceiverUiWait);
        if (state == HandOffRunState.Running)
        {
            state = op.WaitToEnd();
        }
        else if (state == HandOffRunState.Pending)
        {
            if (op.Abort())
            {
                // 待ちのあいだに閉じ始めた (画面は終了時の保存で埋まっている) なら「閉じている」、そうでなければ「画面が受けられない」(Q1)
                return closing() ? HandOffReply.Closing : HandOffReply.UiBusy;
            }
            state = op.WaitToEnd();
        }
        return ReplyFor(state);
    }

    /// <summary>処理の終わりの状態から返事を決める (受け取ったときだけ「処理した」。それ以外は何も開いていないので「閉じている」。Q4)。</summary>
    private static HandOffReply ReplyFor(HandOffRunState end) =>
        end == HandOffRunState.TookIt ? HandOffReply.Handled : HandOffReply.Closing;

    /// <summary>
    /// 画面のスレッドで受け取りを処理する (Q4): 走った時点で閉じ始めていれば、何も開かずに false (断った)。そうでなければ
    /// <paramref name="open"/> を呼んで true (受け取った)。
    /// </summary>
    public static bool RunOnUi(bool closing, Action open) => RunOnUi(closing, windowReady: true, open);

    /// <summary>
    /// <see cref="RunOnUi(bool, Action)"/> に、窓がまだ無い (<paramref name="windowReady"/> が false) ときの扱いを足したもの (最終レビュー A の FA3):
    /// 積まずに false (断った。送った側は長く待ち、渡し直すかふつうに起動して自分でパスを開く)。受け渡しは起動を終えてから受け取る (Q6) ので、ふつうは来ない。
    /// </summary>
    public static bool RunOnUi(bool closing, bool windowReady, Action open)
    {
        ArgumentNullException.ThrowIfNull(open);
        if (closing || !windowReady)
        {
            return false;
        }
        open();
        return true;
    }

    /// <summary>
    /// 受け口が送る 1 バイト (Q4)。止める合図のあと (<paramref name="stopping"/>) は、決めた返事も含めて何も送らない (null。
    /// 送った側は「切れた」として長く待ち、先が終わったらふつうに起動して自分でパスを開く)。
    /// </summary>
    public static byte? ByteToSend(HandOffReply reply, bool stopping) => stopping
        ? null
        : reply switch
        {
            HandOffReply.Handled => HandledByte,
            HandOffReply.UiBusy => UiBusyByte,
            HandOffReply.Starting => StartingByte,
            _ => ClosingByte,
        };

    /// <summary>
    /// 確認を順に行う。<paramref name="tryHandOff"/> は持っていないときだけ呼ぶ。返事が来なければ <paramref name="waitForOwnership"/> で待つ:
    /// つながったまま返事が来なかったときは <see cref="FrozenMutexWait"/> を 1 回。それ以外 (つながらない・処理できない・切れた) は
    /// 合計 <see cref="MutexWait"/> まで、<see cref="MutexWaitSlice"/> ずつに区切って待ち、区切りごとに受け渡しを試し直す
    /// (N4 / M3)。経過は <paramref name="elapsed"/> で測る (受け渡しにかかった時間も数える)。
    /// 「画面が受けられない」(UiBusy) は短い道 (Q1): <see cref="FrozenMutexWait"/> 待って 1 回だけ渡し直す。渡せたら終わり、
    /// 閉じている・切れた・つながらないなら長い待ちへ (すでに使った時間も数える)、また UiBusy か返事なしなら「応答なし」(合計約 5〜6 秒)。
    /// </summary>
    public static SingleInstanceOutcome Decide(bool ownsMutex, Func<HandOffResult> tryHandOff, Func<TimeSpan, bool> waitForOwnership, Func<TimeSpan> elapsed)
    {
        ArgumentNullException.ThrowIfNull(tryHandOff);
        ArgumentNullException.ThrowIfNull(waitForOwnership);
        ArgumentNullException.ThrowIfNull(elapsed);
        if (ownsMutex)
        {
            return SingleInstanceOutcome.First;
        }
        var start = elapsed();
        var uiBusySeen = false;
        while (true)
        {
            var handOff = tryHandOff();
            if (handOff == HandOffResult.Delivered)
            {
                return SingleInstanceOutcome.HandedOver;
            }
            if (uiBusySeen && handOff is HandOffResult.UiBusy or HandOffResult.NoReply)
            {
                // 2 回続けて画面が受けられない (か、受け口のスレッドまで止まった): 固まっている。待ち足さずに知らせる (合計約 5〜6 秒。Q1)
                return waitForOwnership(TimeSpan.Zero) ? SingleInstanceOutcome.PreviousEnded : SingleInstanceOutcome.Unresponsive;
            }
            if (handOff == HandOffResult.UiBusy)
            {
                // 画面が 2 秒で受けられなかった (閉じ始めてはいない): 短く待って 1 回だけ渡し直す (忙しかっただけの画面を「固まった」と言わない)
                uiBusySeen = true;
                if (waitForOwnership(FrozenMutexWait))
                {
                    return SingleInstanceOutcome.PreviousEnded;
                }
                continue;
            }
            var (connected, replied) = Split(handOff);
            if (connected)
            {
                // つながったまま返事が来ない: 短く待つだけで知らせる
                return waitForOwnership(MutexWaitFor(connected, replied)) ? SingleInstanceOutcome.PreviousEnded : SingleInstanceOutcome.Unresponsive;
            }
            var remaining = MutexWaitFor(connected, replied) - (elapsed() - start);
            if (remaining <= TimeSpan.Zero)
            {
                // 渡し直し (つなぐ待ち) で残りを使い切った: 「確認できない」と言う前に、待たずに 1 回見る (最終レビュー A の FA1:
                // 先の起動が最後の渡し直しの間に放していれば取れる)
                return waitForOwnership(TimeSpan.Zero) ? SingleInstanceOutcome.PreviousEnded : SingleInstanceOutcome.Unconfirmed;
            }
            if (waitForOwnership(remaining < MutexWaitSlice ? remaining : MutexWaitSlice))
            {
                return SingleInstanceOutcome.PreviousEnded;
            }
            if (elapsed() - start >= MutexWait)
            {
                return waitForOwnership(TimeSpan.Zero) ? SingleInstanceOutcome.PreviousEnded : SingleInstanceOutcome.Unconfirmed;
            }
            // 次の渡し直し (つなぐ待ちで最長 2 秒かかる) の前に、待たずに 1 回見る (放されていれば渡しに行かずに取る。FA1)
            if (waitForOwnership(TimeSpan.Zero))
            {
                return SingleInstanceOutcome.PreviousEnded;
            }
        }
    }

    /// <summary>この起動がデータを開いて続けてよいか (ミューテックスを持っているときだけ)。</summary>
    public static bool MayOpenData(SingleInstanceOutcome outcome) =>
        outcome is SingleInstanceOutcome.First or SingleInstanceOutcome.PreviousEnded;

    /// <summary>「応答なし」「確認できない」のときの知らせ (OK = もう一度確かめる / キャンセル = 終了)。それ以外は null。</summary>
    public static string? MessageFor(SingleInstanceOutcome outcome) => outcome switch
    {
        SingleInstanceOutcome.Unresponsive => UnresponsiveMessage,
        SingleInstanceOutcome.Unconfirmed => UnconfirmedMessage,
        _ => null,
    };

    /// <summary>
    /// 「確認できない」のときの知らせ。受け口につながらないのは、先の起動が固まっているときのほか、受け口を作れなかっただけ
    /// (先の起動は正常) のときもあるので、タスク マネージャーでの終了は勧めない (E1)。
    /// </summary>
    public const string UnconfirmedMessage =
        "TND Finder がすでに起動しているようですが、起動を確認できませんでした。先の TND Finder の窓が出ていれば、そちらを使ってください。\n\n" +
        "「OK」でもう一度確かめます。「キャンセル」でこの起動を終了します。";

    /// <summary>「応答なし」のときの知らせ (再試行 / 終了)。</summary>
    public const string UnresponsiveMessage =
        "TND Finder はすでに起動していますが、応答がありません。タスク マネージャーで終了してから、もう一度起動してください。\n\n" +
        "「OK」でもう一度確かめます。「キャンセル」でこの起動を終了します。";
}
