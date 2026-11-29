using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;
using Vanara.Windows.Shell;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell;

/// <summary>
/// 戻す操作の結果。<see cref="Decision"/> は戻す直前の確かめの結論 (設計書 6.4)。<see cref="Report"/> は実行したとき (<see cref="UndoOutcome.Proceed"/>) だけの数え
/// (文は <see cref="UndoText.Result"/>。実行しなかったときの文は <see cref="UndoText.NotUndone"/>)。
/// 実行の前に親フォルダーを確かめられなくなったときは、<see cref="Decision"/> が <see cref="UndoOutcome.KeepUnverifiable"/> か
/// <see cref="UndoOutcome.DropUnverifiable"/> になり、<see cref="Report"/> は null (何も実行していない)。
/// </summary>
public sealed record UndoExecution(UndoDecision Decision, UndoReport? Report);

/// <summary>
/// 作ったフォルダーを消す 1 回の結果 (<see cref="ShellUndo.RemoveIfEmptyAndSame(string, ItemId, Action?)"/>。設計書 7.2)。
/// <see cref="Removed"/> は「開いた物に削除の印を付けて閉じた」まで (消えたことは、呼ぶ側がパスを読んで確かめる)。
/// </summary>
internal enum RemoveEmptyResult
{
    /// <summary>開いた物に削除の印を付けて閉じた。</summary>
    Removed,

    /// <summary>Windows が「空ではない」で印を断った。</summary>
    NotEmpty,

    /// <summary>開いた物の番号が控えと違う、フォルダーでない、または再解析点。</summary>
    DifferentObject,

    /// <summary>名前の付いた追加のデータ (代替データ ストリーム) が在る。</summary>
    HasStreams,

    /// <summary>番号か、追加のデータの有無を読めなかった。</summary>
    CannotCheck,

    /// <summary>開けなかった (呼ぶ前の確かめで在ったので、「無い」で開けなかったときも)、または印がほかの理由で断られた。</summary>
    Failed,
}

/// <summary>
/// 動かす向きの「元に戻す」(名前を戻す、ごみ箱から戻す、元の場所へ移す。設計書 7.1、7.3〜7.5) と、作ったフォルダーの戻し (空のときだけ消す。設計書 7.2。
/// <see cref="RemoveIfEmptyAndSame(string, ItemId, Action?)"/>) を、転送用のスレッド (設計書 8.3) の上で行う。
/// <para>
/// 1 回の戻しは、転送用のスレッドの上の 1 つの仕事: 項目ごとに今の姿を読み (<see cref="UndoStat.ReadBatch"/>、全体で <see cref="CheckLimit"/>)、
/// <see cref="UndoCheck.Decide"/> の結論が <see cref="UndoOutcome.Proceed"/> のときだけ、条件を満たした項目を 1 回の <c>IFileOperation</c> に積んで実行し、
/// <b>全部が終わってから</b>、項目ごとに効果を読む (確かめずに「元に戻しました」と言わない。ドライブをまたぐフォルダーは、その通知の時点では中身がまだ移っていない)。
/// </para>
/// <para>
/// 順番 (設計書 7.1): 確かめ → <see cref="BetweenCheckAndRunForTest"/> → 戻す先の親フォルダーの項目を全部作る → 作れなかった親を読み直して分ける
/// (「無い」で先祖を開けた → その項目は「元のフォルダーが無い」に数えて積まない。それ以外 → 何も積まず、何も実行せず、確かめられないで返す) → 残りを積む →
/// <see cref="AfterQueueForTest"/> → <c>PerformOperations</c> → 効果を読む。
/// </para>
/// <para>
/// <c>IFileOperation</c> を作って走らせる所 (持ち主の窓、<see cref="ShellFileOps.QuietForTests"/>、例外の分け方、ログ、終了の数え) は <see cref="ShellFileOps"/> のもの
/// (<see cref="ShellFileOps.RunUndoAsync"/>)。このクラスは、転送用のスレッドに結んだ <see cref="ShellFileOps"/> を 1 つ持ち、種類 <see cref="FileOpKind.Undo"/> で数える。
/// </para>
/// </summary>
public sealed class ShellUndo
{
    private const string Module = "ShellUndo";

    /// <summary>
    /// 戻す (動かす) 操作のフラグ (設計書 7.1): 同じ名前の物ができていたら別の名前で戻す (上書きも統合もしない)、途中のフォルダーの作成は確認しない
    /// (外すと「フォルダーのコピー」の確認の窓が出る)、保存した Web ページの対を別々に扱う。<c>AllowUndo</c>・<c>AddUndoRecord</c> は付けない。
    /// <c>NoConfirmation</c>・<c>Silent</c>・<c>NoErrorUI</c> も付けない (保てない情報を捨ててよいかの確認、進捗、失敗の窓は、シェルの物を出す)。
    /// </summary>
    internal const OperationFlags UndoFlags = OperationFlags.RenameOnCollision | OperationFlags.NoConfirmMkDir | OperationFlags.NoConnectedElements;

    /// <summary>
    /// 読み取りの上限 (設計書 6.1)。<b>段ごと</b>に 1 つ: 戻す前の確かめの読みの全部 (最初のまとめ読み、直下の名前、先祖、作れなかった親の読み直し) で 10 秒、
    /// 実行のあとの効果の読みの全部 (作ったフォルダーを消したあとの読みは、消したフォルダーの全部) で 10 秒。間のシェルの操作 (<c>PerformOperations</c>) は、
    /// 利用者がシェルの窓に答える時間を含みうるので、2 つの段を 1 つの上限でつながない (Codex 3 回目 S3)。
    /// </summary>
    public static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(10);

    private readonly AppLog _log;
    private readonly ShellFileOps _runner;
    private readonly ShellStaWorker _transfer;

    public ShellUndo(IntPtr ownerHwnd, AppLog log, ShellStaWorker transferWorker)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _transfer = transferWorker ?? throw new ArgumentNullException(nameof(transferWorker));
        _runner = new ShellFileOps(ownerHwnd, log, transferWorker);
    }

    /// <summary>テストだけが設定する: 確かめのあと・親の項目を作る前に呼ぶ (確かめと実行の間の変化を作るため)。製品のコードは設定しない。</summary>
    internal Action? BetweenCheckAndRunForTest { get; set; }

    /// <summary>テストだけが設定する: 積んだあと・<c>PerformOperations</c> の前に呼ぶ。製品のコードは設定しない。</summary>
    internal Action? AfterQueueForTest { get; set; }

    /// <summary>テストだけが設定する: 親フォルダーのパスを受けて true を返すと、その親の項目を「作れなかった」ことにする。製品のコードは設定しない。</summary>
    internal Func<string, bool>? ParentItemFailsForTest { get; set; }

    /// <summary>テストだけが設定する: 通知の元のパスを受けて true を返すと、その通知を受け取らなかったことにする。製品のコードは設定しない。</summary>
    internal Func<string, bool>? DropNoticeForTest { get; set; }

    /// <summary>テストだけが設定する: 戻す操作の通知の処理の中 (結果を控えたあと) で呼ぶ (投げさせて、通知の外へ例外が出ないことを確かめるため)。製品のコードは設定しない。</summary>
    internal Action? NoticeProbeForTest { get; set; }

    /// <summary>テストだけが設定する: 実行のあとの効果の確かめで、戻した先の直下の名前の代わりに使う (読めなかった = null を作るため)。製品のコードは設定しない。</summary>
    internal Func<string, string?>? ChildNamesAfterRunForTest { get; set; }

    /// <summary>テストだけが設定する: 作ったフォルダーの戻しで、<see cref="RemoveIfEmptyAndSame(string, ItemId, Action?)"/> の代わりに結果を返す (数える先の表を確かめるため)。製品のコードは設定しない。</summary>
    internal Func<string, RemoveEmptyResult>? RemoveForTest { get; set; }

    /// <summary>テストだけが設定する: 戻す前の確かめで、後のパスの直下の名前の代わりに使う (止まる読みを作るため)。製品のコードは設定しない。</summary>
    internal Func<string, string?>? ChildNamesBeforeRunForTest { get; set; }

    /// <summary>
    /// テストだけが設定する: 期限つきの読みの組を始めるたびに、段 (<see cref="ReadPhase"/>) と、その組に当てる期限 (Stopwatch の時刻) を受ける
    /// (段ごとに 1 つの期限を使っていることを、時計で待たずに確かめるため。Codex 3 回目 S3)。製品のコードは設定しない。
    /// </summary>
    internal Action<ReadPhase, long>? ReadDeadlineForTest { get; set; }

    /// <summary>期限つきの読みの段: 戻す前の確かめ (判断に要る読みの全部) と、実行のあとの効果の確かめ。上限は段ごとに 1 つ (<see cref="CheckLimit"/>)。</summary>
    internal enum ReadPhase { BeforeRun, AfterRun }

    /// <summary>
    /// 戻す前の判断に要る読みの全部と、実行のあとの効果の読みの全部に、段ごとに当てる上限 (既定 <see cref="CheckLimit"/>。テストだけが短くする。Codex 2 回目 N4、3 回目 S3)。
    /// </summary>
    internal TimeSpan ReadLimit { get; set; } = CheckLimit;

    /// <summary>最後の戻す操作で、<c>IFileOperation</c> に実際に渡したフラグ (確認用。<see cref="ShellFileOps.QuietForTests"/> の足し分を含む)。</summary>
    internal OperationFlags? LastOptionsForTest { get; private set; }

    /// <summary>戻す操作が、転送用のスレッドに積まれているか走っているか (どのスレッドから読んでもよい。終了の待ちと、次の戻しを受け付けない判断に使う)。</summary>
    public bool Running => _runner.InFlight(FileOpKind.Undo);

    /// <summary>戻す操作の、走っている数と、終了時に始まる前に取り消した数 (<see cref="FileOpsExit.Warning"/> に足す。1 行だけ)。</summary>
    public IReadOnlyList<FileOpCount> Counts() => _runner.Counts().Where(c => c.Kind == FileOpKind.Undo).ToArray();

    /// <summary>
    /// <paramref name="record"/> を戻す。<paramref name="unverifiableLastTime"/> は、同じ記録の前回が「確かめられない」だったか (2 回続けば履歴から外す。設計書 6.4)。
    /// 種類 <see cref="UndoKind.Rename"/>・<see cref="UndoKind.Recycle"/>・<see cref="UndoKind.Move"/>・<see cref="UndoKind.NewFolder"/> (作ったフォルダーを、
    /// 空のときだけ消す。シェルは使わない。設計書 7.2) だけを受ける: 印は <see cref="ArgumentException"/>、
    /// <see cref="UndoKind.NewFile"/>・<see cref="UndoKind.Copy"/> (0.3.0 では戻さない) は <see cref="NotSupportedException"/>
    /// (どれも、呼び出しそのものから。スレッドには積まない)。
    /// 終了で始まる前に取り消されたら、タスクは取り消し。転送用のスレッドの門が閉じたあと (<see cref="ShellStaWorker.QueueClosed"/>。終了が始まった) は、
    /// 積まずに取り消しのタスクを返す (何も動かさない。設計書 5.5)。想定外の失敗は例外 (起きたかどうかは言わない。設計書 7.1)。
    /// </summary>
    public Task<UndoExecution> ExecuteAsync(UndoRecord record, bool unverifiableLastTime)
    {
        ArgumentNullException.ThrowIfNull(record);
        switch (record.Kind)
        {
            case UndoKind.Rename:
            case UndoKind.Recycle:
            case UndoKind.Move:
            case UndoKind.NewFolder:
                break;
            case UndoKind.Marker:
                throw new ArgumentException("印は戻す操作ではありません (呼ぶ側が知らせる)", nameof(record));
            default:
                throw new NotSupportedException($"種類 {record.Kind} の戻しは、ここでは行いません");
        }
        if (_transfer.QueueClosed)
        {
            // 終了が始まった (転送用のスレッドの門が閉じた) あとは、新しい戻す操作を受け付けない (設計書 5.5。Codex 2 回目 N2)。何も積まず、何も動かさない
            return Task.FromCanceled<UndoExecution>(new CancellationToken(canceled: true));
        }
        return ExecuteCoreAsync(record, unverifiableLastTime);
    }

    private async Task<UndoExecution> ExecuteCoreAsync(UndoRecord record, bool unverifiableLastTime)
    {
        var result = await _runner.RunUndoAsync(Describe(record), UndoFlags, op => Run(op, record, unverifiableLastTime)).ConfigureAwait(false);
        // null は、想定内の例外が本体の外へ出た (ログは書いてある)。途中まで進んだかもしれないので、呼ぶ側の「想定外の例外」の扱いに渡す
        return result ?? throw new InvalidOperationException("元に戻す操作が途中で失敗しました (詳細はログ)");
    }

    /// <summary>転送用のスレッドの上の本体。</summary>
    private UndoExecution Run(ShellFileOperations op, UndoRecord record, bool unverifiableLastTime)
    {
        LastOptionsForTest = op.Options;
        var items = record.Items;

        // 1) 確かめ (設計書 6.3、6.4)。判断に要る読みの全部 (項目、直下の名前、先祖、作れなかった親の読み直し) に、1 つの期限 (Codex 2 回目 N4)
        var deadline = UndoCapture.DeadlineAfter(ReadLimit);
        var decision = UndoCheck.Decide(record, ReadNow(items, deadline), unverifiableLastTime);
        if (decision.Outcome != UndoOutcome.Proceed)
        {
            LogOutcome(record, decision, null);
            return new UndoExecution(decision, null);
        }
        BetweenCheckAndRunForTest?.Invoke();

        if (record.Kind == UndoKind.NewFolder)
        {
            // 作ったフォルダーは、シェルを使わずに、開いた物を空のときだけ消す (設計書 7.2)。IFileOperation は作られているが、何も積まない
            var (afterRemove, removed) = RemoveCreated(record, decision, unverifiableLastTime);
            LogOutcome(record, afterRemove, removed);
            return new UndoExecution(afterRemove, removed);
        }

        // 親フォルダーは、綴りが一字一句同じときだけまとめる (大文字と小文字を区別する共有では、Draft と draft は別のフォルダーでありうる。Codex 2 回目 N1)
        var folders = new Dictionary<string, ShellFolder>(StringComparer.Ordinal);
        var shellItems = new List<ShellItem>();
        try
        {
            // 2) 戻す先の親フォルダーの項目を、全部作る (1 つ目を実行してから 2 つ目の親が確かめられないと分かる順にしない)
            var failedParents = new List<string>();
            if (record.Kind != UndoKind.Rename)
            {
                foreach (var parent in decision.Go.Select(i => ParentOf(items[i].Before!)).Distinct(StringComparer.Ordinal))
                {
                    if (OpenFolder(parent) is { } folder)
                    {
                        folders[parent] = folder;
                    }
                    else
                    {
                        failedParents.Add(parent);
                    }
                }
            }

            // 3) 作れなかった親を読み直して分ける。作れなかったという事実から理由を決めない (設計書 7.1)
            var parentGone = new HashSet<string>(StringComparer.Ordinal);
            var parentUnverifiable = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parent in failedParents)
            {
                // 確かめと同じ期限の中で読む。期限までに読めなければ「確かめられない」
                var read = Within(Observed(ReadPhase.BeforeRun, deadline), () => SafeRead(parent), UndoRead.TimedOut);
                if (read.Kind is UndoReadKind.Missing or UndoReadKind.PathMissing && Within(Observed(ReadPhase.BeforeRun, deadline), () => SafeAncestorReachable(parent), false))
                {
                    parentGone.Add(parent);
                }
                else
                {
                    parentUnverifiable.Add(parent);
                    _log.Warn(Module, $"戻す先のフォルダーを開けず、確かめられませんでした: {PathRedactor.Tail(parent)} ({read.Kind}, エラー {read.Error})");
                }
            }
            if (parentUnverifiable.Count > 0)
            {
                // 何も積まず、何も実行しない。記録は残す (2 回続けば外す。設計書 6.4 の 1・2)。
                // 返す結論は、行ったことと合わせる: Go は空、Go だった項目は「確かめられない」(親が無いと分かった項目だけは「元のフォルダーが無い」)
                var verdicts = decision.Verdicts.ToArray();
                foreach (var i in decision.Go)
                {
                    verdicts[i] = parentGone.Contains(ParentOf(items[i].Before!)) ? UndoVerdict.ParentGone : UndoVerdict.Unverifiable;
                }
                var unverifiable = new UndoDecision(
                    unverifiableLastTime ? UndoOutcome.DropUnverifiable : UndoOutcome.KeepUnverifiable, Array.Empty<int>(), verdicts);
                LogOutcome(record, unverifiable, null);
                return new UndoExecution(unverifiable, null);
            }
            if (parentGone.Count > 0)
            {
                // 積む直前に「元のフォルダーが無い」と分かった項目は、返す結論でも ParentGone にし、Go から外す
                // (使う側が Go の数を「試した数」と読んでも食い違わない。戻さなかった数は Verdicts の 1 か所から数える)
                var verdicts = decision.Verdicts.ToArray();
                foreach (var i in decision.Go.Where(i => parentGone.Contains(ParentOf(items[i].Before!))))
                {
                    verdicts[i] = UndoVerdict.ParentGone;
                }
                decision = decision with { Go = decision.Go.Where(i => verdicts[i] == UndoVerdict.Go).ToArray(), Verdicts = verdicts };
                if (decision.Go.Count == 0)
                {
                    // 戻す物が無くなった: 最初の確かめで同じことが分かったときと同じく、実行せずに返す (報告なし。Codex 2 回目 N9)
                    decision = decision with { Outcome = UndoOutcome.NothingToUndo };
                    LogOutcome(record, decision, null);
                    return new UndoExecution(decision, null);
                }
            }

            // 4) 残りを積む
            var slots = new List<Slot>();
            var failedBeforeRun = 0;
            void OnPost(ShellFileOpEventArgs e)
            {
                // ShellFileOps の通知と同じ包み方 (GuardNotice): 例外は外へ出さず、WARN を書き、その項目を「通知なし」= 結果を確認できない、に倒す
                // (フルパスは書かない)。項目の解放は、1 つが投げても残りを解放する
                Slot? slot = null;
                ShellFileOps.GuardNotice(e, () =>
                {
                    // 積んだ元の項目の通知だけを使う (ドライブをまたぐフォルダーの移動では、中の項目にも来る)。効果は、ここでは読まない
                    var source = ShellFileOps.ParsingNameOf(e.SourceItem);
                    if (source is null || DropNoticeForTest?.Invoke(source) == true)
                    {
                        return;
                    }
                    slot = MatchNotice(slots, source);
                    if (slot is null)
                    {
                        return;
                    }
                    slot.Notified = true;
                    slot.Result = (int)e.Result;
                    slot.Dest = e.Result.Succeeded ? ShellFileOps.ParsingNameOf(e.DestItem) : null;
                    NoticeProbeForTest?.Invoke();
                }, ex =>
                {
                    _log.Warn(Module, $"元に戻す操作の通知の処理に失敗しました。この項目の結果は確認できません ({ShellFileOps.Summarize(ex)})");
                    if (slot is not null)
                    {
                        slot.NoticeFailed = true;
                    }
                });
            }
            op.PostMoveItem += (_, e) => OnPost(e);
            op.PostRenameItem += (_, e) => OnPost(e);

            foreach (var i in decision.Go)
            {
                var item = items[i];
                var name = Path.GetFileName(item.Before!);
                var parent = ParentOf(item.Before!);
                if (ItemNameRules.ContainsForbiddenCharacter(name))
                {
                    // 「:」「/」「\」を含む名前を渡すと、シェルが戻ってこない (パスから取った名前には入らないはず。止まらないための守り)
                    failedBeforeRun++;
                    _log.Warn(Module, $"元の名前に使えない文字があるため、戻しませんでした: {PathRedactor.Tail(item.After)}");
                    continue;
                }
                var shellItem = OpenItem(item.After);
                if (shellItem is null)
                {
                    failedBeforeRun++;
                    continue;
                }
                shellItems.Add(shellItem);
                try
                {
                    if (record.Kind == UndoKind.Rename)
                    {
                        op.QueueRenameOperation(shellItem, name);
                    }
                    else
                    {
                        op.QueueMoveOperation(shellItem, folders[parent], name);
                    }
                    slots.Add(new Slot(item, name));
                }
                catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex))
                {
                    failedBeforeRun++;
                    _log.Warn(Module, $"戻す操作を積めませんでした: {PathRedactor.Tail(item.After)} ({ShellFileOps.Summarize(ex)})");
                }
            }
            AfterQueueForTest?.Invoke();

            // 5) 実行。返った (か、例外を出した) あとで、効果を読む
            string? aborted = null;
            if (slots.Count > 0)
            {
                try
                {
                    op.PerformOperations();
                }
                catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex))
                {
                    if (ShellFileOps.IsUserCancel(ex))
                    {
                        _log.Info(Module, $"元に戻す操作は中止されました: {Describe(record)}");
                    }
                    else
                    {
                        _log.Warn(Module, $"元に戻す操作が途中で失敗しました: {Describe(record)} ({ShellFileOps.Summarize(ex)})");
                    }
                }
                // シェルの窓で取りやめたか (ログだけ。Codex 2 回目 N10)。例外のあとも、読めれば読む
                aborted = AbortedNote(() => op.AnyOperationsAborted);
            }

            // 6) 全部が終わってから、項目ごとの効果を読む (読みの全体に、もう 1 つの期限)
            var report = Settle(record, decision, slots, failedBeforeRun, UndoCapture.DeadlineAfter(ReadLimit));
            LogOutcome(record, decision, report, aborted);
            return new UndoExecution(decision, report);
        }
        finally
        {
            foreach (var item in shellItems)
            {
                item.Dispose();
            }
            foreach (var folder in folders.Values)
            {
                folder.Dispose();
            }
        }
    }

    /// <summary>
    /// 通知の元のパスに当たる、まだ通知を受けていない項目 (<see cref="UndoCapture.MatchOne"/> と同じ決まり: 一字一句同じ物を先に。無ければ、大文字と小文字を
    /// 畳んで当たる物がちょうど 1 つのときだけ。2 つ以上なら当てない = その項目は「通知なし」。Codex 2 回目 N5)。
    /// </summary>
    internal static Slot? MatchNotice(IReadOnlyList<Slot> slots, string? source) =>
        UndoCapture.MatchOne(slots, source, s => s.Item.After, s => s.Notified);

    /// <summary>積んだ項目 1 つ: 記録の項目、頼んだ名前 (元の名前)、通知で受けた結果。</summary>
    internal sealed class Slot(UndoItem item, string name)
    {
        public UndoItem Item { get; } = item;

        public string Name { get; } = name;

        public bool Notified { get; set; }

        /// <summary>通知の処理が途中で投げた (受けた結果を信じない。「結果を確認できませんでした」に数える)。</summary>
        public bool NoticeFailed { get; set; }

        public int Result { get; set; }

        public string? Dest { get; set; }
    }

    private enum Effect { Done, MovedUnverified, WrongPlace, WrongObject, Stopped, Failed, Unconfirmed }

    // ---- 確かめ (設計書 6.3) ----

    /// <summary>
    /// 項目ごとの <see cref="UndoNow"/> (記録と同じ並び)。後のパス、前のパス、前のパスの親を、まとめて読む。
    /// そのあとの直下の名前の列挙と先祖の確かめも、<paramref name="deadline"/> までしか待たない (読めなかった物は「確かめられない」。Codex 2 回目 N4)。
    /// 読みの種類ごとに、同じパス (序数) は 1 回だけ読み、答えを求めた項目の全部へ配る (Codex 3 回目 S2)。
    /// </summary>
    private UndoNow[] ReadNow(IReadOnlyList<UndoItem> items, long deadline)
    {
        // 同じパス (序数) は 1 回だけ読み、答えを、求めた項目の全部へ配る (1 つのフォルダーから多くの項目を戻すとき、同じ親を項目の数だけ読まない。Codex 3 回目 S2)
        var paths = new PathSet();
        var at = new (int After, int Before, int Parent)[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var after = paths.IndexOf(item.After);
            var before = -1;
            var parent = -1;
            if (item.Before is not null && ParentOrNull(item.Before) is { } beforeParent)
            {
                before = paths.IndexOf(item.Before);
                parent = paths.IndexOf(beforeParent);
            }
            at[i] = (after, before, parent);
        }
        // 最初のまとめ読みも、段の始めに決めた期限までの残りで読む (Codex 3 回目 S3)
        var reads = UndoStat.ReadBatch(paths.Paths, UndoCapture.RemainingUntil(Observed(ReadPhase.BeforeRun, deadline)));
        for (var n = 0; n < reads.Length; n++)
        {
            if (reads[n].Kind == UndoReadKind.Unreachable)
            {
                _log.Warn(Module, $"戻す前の読み取りで、見に行けませんでした: {PathRedactor.Tail(paths.Paths[n])} (エラー {reads[n].Error})");
            }
        }

        // 直下の名前は、後のパスが在り、フォルダーで、再解析点でないときだけ (ジャンクションの先をたどらない)。
        // 先祖を開けるかは 1 つの値 (Judge は、後のパスが PathMissing なら、親の行へ進む前に返る)。
        // どちらも、要る項目のパスを先に集め、同時に 8 個まで並べて、同じ期限の中で読む (P1。1 つずつ読むと、項目の多い記録で期限を過ぎる)。
        // 期限までに読めなかった直下の名前は「取れない」、先祖は開けなかった扱い
        var namesAt = new List<int>();
        var ancestorAt = new List<(int Item, string Path)>();
        for (var i = 0; i < items.Count; i++)
        {
            var after = reads[at[i].After];
            UndoRead? parent = at[i].Parent >= 0 ? reads[at[i].Parent] : null;
            if (after is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false })
            {
                namesAt.Add(i);
            }
            if (after.Kind == UndoReadKind.PathMissing)
            {
                ancestorAt.Add((i, items[i].After));
            }
            else if (parent is { Kind: UndoReadKind.Missing or UndoReadKind.PathMissing } && items[i].Before is { } beforePath)
            {
                ancestorAt.Add((i, ParentOf(beforePath)));
            }
        }
        // 直下の名前と先祖のさかのぼりも、種類ごとに同じパス (序数) は 1 回だけ (S2)
        Func<string, string?> namesRead = ChildNamesBeforeRunForTest ?? SafeChildNames;
        var namePaths = new PathSet();
        var nameSlots = namesAt.Select(i => namePaths.IndexOf(items[i].After)).ToArray();
        var ancestorPaths = new PathSet();
        var ancestorSlots = ancestorAt.Select(x => ancestorPaths.IndexOf(x.Path)).ToArray();
        var names = ReadEachWithin(ReadPhase.BeforeRun, deadline, namePaths.Paths, namesRead, (string?)null);
        var ancestors = ReadEachWithin(ReadPhase.BeforeRun, deadline, ancestorPaths.Paths, SafeAncestorReachable, false);

        var now = new UndoNow[items.Count];
        var nameOf = new Dictionary<int, string?>();
        for (var n = 0; n < namesAt.Count; n++)
        {
            nameOf[namesAt[n]] = names[nameSlots[n]];
        }
        var ancestorOf = new Dictionary<int, bool>();
        for (var n = 0; n < ancestorAt.Count; n++)
        {
            ancestorOf[ancestorAt[n].Item] = ancestors[ancestorSlots[n]];
        }
        for (var i = 0; i < items.Count; i++)
        {
            var after = reads[at[i].After];
            UndoRead? before = at[i].Before >= 0 ? reads[at[i].Before] : null;
            UndoRead? parent = at[i].Parent >= 0 ? reads[at[i].Parent] : null;
            string? childNames = null;
            var childNamesFailed = false;
            if (nameOf.TryGetValue(i, out var read))
            {
                childNames = read;
                childNamesFailed = childNames is null;
            }
            bool? ancestor = ancestorOf.TryGetValue(i, out var reachable) ? reachable : null;
            now[i] = new UndoNow(after, before, parent, ancestor, childNames, childNamesFailed, null, false, null);
        }
        return now;
    }

    /// <summary>重なりを省いたパスの並び (序数で比べる)。<see cref="IndexOf"/> は、そのパスが並びの何番目かを返す (無ければ足す)。</summary>
    private sealed class PathSet
    {
        private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
        private readonly List<string> _paths = new();

        public IReadOnlyList<string> Paths => _paths;

        public int IndexOf(string path)
        {
            if (!_index.TryGetValue(path, out var n))
            {
                n = _paths.Count;
                _index[path] = n;
                _paths.Add(path);
            }
            return n;
        }
    }

    /// <summary>
    /// パスの並びを、<paramref name="deadline"/> までの残りを上限にして、同時に 8 個まで並べて読む (<see cref="UndoStat.ReadEach"/>)。残りが無ければ読まずに
    /// 全部を <paramref name="timedOut"/> にする。投げた読みも <paramref name="timedOut"/> (読めなかった側)。<paramref name="read"/> はパスの文字列だけを受けて
    /// Win32 の読みだけを行う物 (スレッド プールで走る。COM の物は渡さない)。
    /// </summary>
    private T[] ReadEachWithin<T>(ReadPhase phase, long deadline, IReadOnlyList<string> paths, Func<string, T> read, T timedOut)
    {
        if (paths.Count == 0)
        {
            return Array.Empty<T>();
        }
        var remaining = UndoCapture.RemainingUntil(Observed(phase, deadline));
        return remaining <= TimeSpan.Zero
            ? Enumerable.Repeat(timedOut, paths.Count).ToArray()
            : UndoStat.ReadEach(paths, remaining, read, timedOut, timedOut);
    }

    // ---- 効果の確かめ (設計書 7.1 の「結果の確かめ」) ----

    /// <summary>実行のあと、項目ごとの効果を読んで数える。読みの全部は <paramref name="deadline"/> まで (読めなかった項目は「確認できない」。Codex 2 回目 N4)。</summary>
    private UndoReport Settle(UndoRecord record, UndoDecision decision, IReadOnlyList<Slot> slots, int failedBeforeRun, long deadline)
    {
        var renamedCount = 0;
        var skipped = SkippedOf(decision);
        var counts = new int[Enum.GetValues<Effect>().Length];
        counts[(int)Effect.Failed] = failedBeforeRun;
        var moved = new List<string>();
        var unconfirmed = new List<string>();
        var destinations = new List<string>();
        string? renamedTo = null;
        var reads = ReadEffects(slots, deadline);
        foreach (var slot in slots)
        {
            var (effect, renamed) = Check(record.Kind, slot, reads);
            counts[(int)effect]++;
            switch (effect)
            {
                case Effect.Done:
                case Effect.MovedUnverified:
                    if (ParentOrNull(slot.Dest!) is { } dir)
                    {
                        destinations.Add(dir);
                    }
                    if (renamed is not null)
                    {
                        renamedTo ??= renamed;
                        renamedCount++;
                    }
                    break;
                case Effect.WrongPlace:
                case Effect.WrongObject:
                    moved.Add(slot.Dest!);
                    break;
                case Effect.Unconfirmed:
                    // 後のパス、前のパス、シェルが知らせた行き先 (別の名前で戻ったときは、戻した物が実際に在る所。在れば) の全部を出す
                    // (何が、どこへ動いたかを、利用者が知らないままにしない。設計書 9.4。Codex 3 回目 S1)
                    AddOnce(unconfirmed, slot.Item.After);
                    AddOnce(unconfirmed, slot.Item.Before!);
                    if (slot.Dest is { } notified)
                    {
                        AddOnce(unconfirmed, notified);
                    }
                    break;
            }
        }
        return new UndoReport(
            Done: counts[(int)Effect.Done],
            Destination: OnlyPlace(destinations),
            MovedUnverified: counts[(int)Effect.MovedUnverified],
            Skipped: skipped,
            Stopped: counts[(int)Effect.Stopped],
            WrongObject: counts[(int)Effect.WrongObject],
            WrongPlace: counts[(int)Effect.WrongPlace],
            Failed: counts[(int)Effect.Failed],
            Unconfirmed: counts[(int)Effect.Unconfirmed],
            MovedPlaces: moved,
            UnconfirmedPlaces: unconfirmed,
            RenamedTo: renamedTo,
            RenamedCount: renamedCount);
    }

    /// <summary>実行のあとに読んだ物 (<see cref="ReadEffects"/>)。読んでいない・期限までに読めなかったパスは、時間切れ・開けなかった・取れない、と答える。</summary>
    private sealed class EffectReads(Dictionary<string, UndoRead> reads, Dictionary<string, bool> ancestors, Dictionary<string, string?> names)
    {
        public UndoRead Read(string path) => reads.TryGetValue(path, out var read) ? read : UndoRead.TimedOut;

        public bool AncestorReachable(string path) => ancestors.TryGetValue(path, out var reachable) && reachable;

        public string? ChildNames(string path) => names.TryGetValue(path, out var value) ? value : null;
    }

    /// <summary>
    /// 実行のあとの効果の読みを、項目ごとに 1 つずつではなく、まとめて並べて読む (P1。項目の多い記録で、遅い共有でも期限に収まるように):
    /// 1) 項目ごとに要るパス (後のパス、戻した先、戻した先の親) を集め、同じパス (序数) は 1 回にして、同時に 8 個まで読む。
    /// 2) 後のパスが「途中のフォルダーが無い」と読めた項目だけ、先祖をさかのぼる (N3)。
    /// 3) ボリュームをまたいだフォルダーの項目だけ、戻した先の直下の名前を読む。
    /// どれも <paramref name="deadline"/> までの残りを上限にする。数える先の決め方は <see cref="Check"/> のまま (読んだ物を引くだけ)。
    /// 並べて読む仕事は、パスの文字列を受けて Win32 の読みだけを行う (COM の物は転送用のスレッドの外へ出さない)。
    /// </summary>
    private EffectReads ReadEffects(IReadOnlyList<Slot> slots, long deadline)
    {
        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Want(string? path)
        {
            if (path is not null && seen.Add(path))
            {
                paths.Add(path);
            }
        }
        foreach (var slot in slots.Where(s => s.Notified && !s.NoticeFailed))
        {
            Want(slot.Item.After);
            if (slot.Result >= 0 && slot.Dest is { } dest)
            {
                Want(dest);
                Want(ParentOrNull(dest));
            }
        }
        var readArray = ReadEachWithin(ReadPhase.AfterRun, deadline, paths, SafeRead, UndoRead.TimedOut);
        var reads = new Dictionary<string, UndoRead>(StringComparer.Ordinal);
        for (var n = 0; n < paths.Count; n++)
        {
            reads[paths[n]] = readArray[n];
        }

        var ancestorPaths = paths.Where(p => reads[p].Kind == UndoReadKind.PathMissing
            && slots.Any(s => string.Equals(s.Item.After, p, StringComparison.Ordinal))).ToArray();
        var ancestorArray = ReadEachWithin(ReadPhase.AfterRun, deadline, ancestorPaths, SafeAncestorReachable, false);
        var ancestors = new Dictionary<string, bool>(StringComparer.Ordinal);
        for (var n = 0; n < ancestorPaths.Length; n++)
        {
            ancestors[ancestorPaths[n]] = ancestorArray[n];
        }

        var namePaths = slots
            .Where(s => s.Notified && !s.NoticeFailed && s.Result >= 0 && s.Item.Stamp.IsDirectory && s.Dest is not null
                && reads.GetValueOrDefault(s.Dest) is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } id }
                && id.Volume != s.Item.Stamp.Id.Volume)
            .Select(s => s.Dest!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var nameArray = ReadEachWithin(ReadPhase.AfterRun, deadline, namePaths, ChildNamesAfterRun, (string?)null);
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var n = 0; n < namePaths.Length; n++)
        {
            names[namePaths[n]] = nameArray[n];
        }
        return new EffectReads(reads, ancestors, names);
    }

    /// <summary>項目 1 つの効果を、読んだ物 (<paramref name="reads"/>) から決めて、1 つの先に数える (Task 7 の補いの表)。別の名前で戻ったときは、実際の名前も返す。</summary>
    private (Effect Effect, string? RenamedTo) Check(UndoKind kind, Slot slot, EffectReads reads)
    {
        var item = slot.Item;
        UndoRead Read(string path) => reads.Read(path);
        if (!slot.Notified || slot.NoticeFailed)
        {
            // 通知が来ないことは、何も起きなかった証拠ではない (「行っていません」とは言わない)。通知の処理が投げたときも同じ
            return (Effect.Unconfirmed, null);
        }
        if (slot.Result < 0)
        {
            var still = Read(item.After);
            if (still is { Kind: UndoReadKind.Present, Id: { } stillId } && stillId == item.Stamp.Id)
            {
                _log.Warn(Module, $"元に戻せませんでした: {PathRedactor.Tail(item.After)} (HRESULT 0x{(uint)slot.Result:X8})");
                return (Effect.Failed, null);
            }
            return (Effect.Unconfirmed, null);
        }
        if (slot.Dest is not { } destPath)
        {
            return (Effect.Unconfirmed, null);
        }
        var dest = Read(destPath);
        if (dest is not { Kind: UndoReadKind.Present, Id: { } destId })
        {
            return (Effect.Unconfirmed, null);
        }

        // 大文字と小文字だけの名前の変更では、後のパスは戻した先と同じ物に当たる (「無い」を使えない)
        var caseOnly = kind == UndoKind.Rename && UndoCheck.IsCaseOnlyRename(item);
        if (!caseOnly)
        {
            switch (GoneAfterRun(Read(item.After), () => reads.AncestorReachable(item.After)))
            {
                case false:
                    return (Effect.Stopped, null);
                case null:
                    return (Effect.Unconfirmed, null);
            }
        }

        // 戻した先の親が、控えた元の親か (確かめのあとに入れ替わった・作り直された親へ入ることがある。設計書 6.3、V6、V16)。
        // 番号が同じでも、再解析点になっていたら、先の中身が別の場所でありうる (Codex 2 回目 N7)
        var parent = ParentOrNull(destPath) is { } parentPath ? Read(parentPath) : UndoRead.Unreachable;
        if (parent is not { Kind: UndoReadKind.Present, Id: { } parentId })
        {
            return (Effect.Unconfirmed, null);
        }
        if (!parent.IsDirectory || parent.IsReparse || parentId != item.BeforeParent)
        {
            return (Effect.WrongPlace, null);
        }

        // 戻した物が、控えた物か
        Effect effect;
        if (dest.IsDirectory != item.Stamp.IsDirectory)
        {
            return (Effect.WrongObject, null);
        }
        if (destId.Volume == item.Stamp.Id.Volume)
        {
            if (destId != item.Stamp.Id)
            {
                return (Effect.WrongObject, null);
            }
            effect = Effect.Done;
        }
        else
        {
            // ボリュームをまたいだ: 番号が変わるので、姿だけを見る (同じ物かどうかは確かめていない)。
            // 「別の物を動かしたかもしれない」は、読めて違ったときだけ。読めなかった・再解析点と読めた (先の中身を見ていない) は、確認できない
            if (item.Stamp.IsDirectory)
            {
                if (dest.IsReparse || reads.ChildNames(destPath) is not { } names)
                {
                    return (Effect.Unconfirmed, null);
                }
                if (names != item.Stamp.ChildNames)
                {
                    return (Effect.WrongObject, null);
                }
            }
            else if (dest.Size != item.Stamp.Size || dest.Modified != item.Stamp.Modified)
            {
                return (Effect.WrongObject, null);
            }
            effect = Effect.MovedUnverified;
        }

        // 名前: 頼んだ名前ではなく、親フォルダーに記されている綴りで見る (ぶつかって別の名前になった、シェルが末尾の「.」や空白を落とした)
        if (caseOnly)
        {
            // 大文字と小文字だけを戻したときは、記されている綴りが元の名前と一字一句同じと読めたときだけ「戻した」。読めなければ確認できない (Codex 2 回目 N7)
            return dest.StoredName is { } stored && string.Equals(stored, slot.Name, StringComparison.Ordinal) ? (effect, null) : (Effect.Unconfirmed, null);
        }
        var actual = dest.StoredName ?? Path.GetFileName(destPath);
        return (effect, string.Equals(actual, slot.Name, StringComparison.Ordinal) ? null : actual);
    }

    /// <summary>
    /// 実行のあと、後のパスから物が無くなったか (Codex 2 回目 N3): <c>Missing</c> → 無くなった (true)。<c>PathMissing</c> → 設計書 6.3 の分け方で、
    /// さかのぼって在る先祖か根を開けたら無くなった。開けなければ分からない (null。移した元の共有が切れたときも同じエラーが返る)。
    /// <c>Present</c> → 残っている (false)。ほかの読み → 分からない。<paramref name="read"/> は後のパスの読み、<paramref name="ancestorReachable"/> は
    /// <c>PathMissing</c> のときだけ聞く (読んだ物を引く・期限つきで読む、は呼ぶ側が決める)。
    /// </summary>
    private static bool? GoneAfterRun(UndoRead read, Func<bool> ancestorReachable) => read.Kind switch
    {
        UndoReadKind.Present => false,
        UndoReadKind.Missing => true,
        UndoReadKind.PathMissing => ancestorReachable() ? true : null,
        _ => null,
    };

    // ---- 作ったフォルダーを消す (設計書 7.2) ----

    /// <summary>
    /// 作ったフォルダーの記録を戻す (転送用のスレッドの上。<c>Go</c> の項目ごとに <see cref="RemoveIfEmptyAndSame(string, ItemId, out int, Action?)"/>)。
    /// 数える先は Task 8 の補いの表: 印を付けたあと後のパスが「無い」と読めたときだけ「元に戻しました」。それ以外の読みは「結果を確認できませんでした」
    /// (ほかの所が開いたままだと、相手が閉じるまで「見に行けなかった」と読める。設計書 7.2、11 章)。追加のデータも「中に物がある」として言う。
    /// 「確認できない」は項目ごとに数える (場所の一覧は、同じパスを 1 回だけ。Codex 2 回目 N12)。
    /// まだ 1 つも消していない時に最後の確かめが「確かめられない」なら、そこでやめて、何も消さずに確かめられないの結論を返す (報告なし。記録が残り、やり直せる。
    /// Codex 2 回目 N8)。もう消した物が在るときは、その項目を戻さなかった数 (確かめられない) に数えて続ける。
    /// </summary>
    private (UndoDecision Decision, UndoReport? Report) RemoveCreated(UndoRecord record, UndoDecision decision, bool unverifiableLastTime)
    {
        var skipped = SkippedOf(decision);
        var done = 0;
        var failed = 0;
        var unconfirmedCount = 0;
        var unconfirmed = new List<string>();
        var removedAny = false;
        long? effectDeadline = null;
        foreach (var i in decision.Go)
        {
            var item = record.Items[i];
            var error = 0;
            var result = RemoveForTest is { } remove ? remove(item.After) : RemoveIfEmptyAndSame(item.After, item.Stamp.Id, out error);
            if (result == RemoveEmptyResult.CannotCheck && !removedAny)
            {
                var verdicts = decision.Verdicts.ToArray();
                foreach (var g in decision.Go)
                {
                    verdicts[g] = UndoVerdict.Unverifiable;
                }
                _log.Warn(Module, $"作ったフォルダーを消す前に、中身を確かめられませんでした: {PathRedactor.Tail(item.After)}");
                return (new UndoDecision(unverifiableLastTime ? UndoOutcome.DropUnverifiable : UndoOutcome.KeepUnverifiable, Array.Empty<int>(), verdicts), null);
            }
            switch (result)
            {
                case RemoveEmptyResult.Removed:
                    removedAny = true;
                    // 効果の読みの期限は、段で 1 つ (最初に消せた時に決め、あとのフォルダーも同じ期限で読む。フォルダーごとに始め直さない。Codex 3 回目 S3)。
                    // RemoveIfEmptyAndSame そのものは期限の外 (上限の無い短い呼び出し。受け入れた限り)
                    effectDeadline ??= UndoCapture.DeadlineAfter(ReadLimit);
                    var removedDeadline = Observed(ReadPhase.AfterRun, effectDeadline.Value);
                    var gone = GoneAfterRun(
                        Within(removedDeadline, () => SafeRead(item.After), UndoRead.TimedOut),
                        () => Within(removedDeadline, () => SafeAncestorReachable(item.After), false));
                    if (gone == true)
                    {
                        done++;
                    }
                    else
                    {
                        unconfirmedCount++;
                        AddOnce(unconfirmed, item.After);
                        _log.Info(Module, $"作ったフォルダーに削除の印を付けましたが、消えたことを確かめられません: {PathRedactor.Tail(item.After)}");
                    }
                    break;
                case RemoveEmptyResult.NotEmpty:
                case RemoveEmptyResult.HasStreams:
                    skipped[UndoVerdict.NotEmpty] = skipped.GetValueOrDefault(UndoVerdict.NotEmpty) + 1;
                    break;
                case RemoveEmptyResult.DifferentObject:
                    skipped[UndoVerdict.Replaced] = skipped.GetValueOrDefault(UndoVerdict.Replaced) + 1;
                    break;
                case RemoveEmptyResult.CannotCheck:
                    skipped[UndoVerdict.Unverifiable] = skipped.GetValueOrDefault(UndoVerdict.Unverifiable) + 1;
                    break;
                default:
                    failed++;
                    _log.Warn(Module, $"作ったフォルダーを消せませんでした: {PathRedactor.Tail(item.After)} (エラー {error})");
                    break;
            }
        }
        return (decision, new UndoReport(
            Done: done,
            Destination: null,
            MovedUnverified: 0,
            Skipped: skipped,
            Stopped: 0,
            WrongObject: 0,
            WrongPlace: 0,
            Failed: failed,
            Unconfirmed: unconfirmedCount,
            MovedPlaces: Array.Empty<string>(),
            UnconfirmedPlaces: unconfirmed,
            RenamedTo: null,
            RenamedCount: 0));
    }

    /// <summary>
    /// 作ったフォルダーを、確かめた物そのものが空のときだけ消す (設計書 7.2。シェルの削除も、中身ごとの削除も使わない):
    /// 削除の権利つきで開き (再解析点はたどらない。ほかの人の読み書き・削除を妨げない共有)、開いた物から読む (番号が控えと同じ・フォルダー・
    /// 再解析点でない・名前の付いた追加のデータが無い)、<paramref name="afterCheckForTest"/> を呼び、開いた物に削除の印を付けて閉じる。
    /// 印はパスの名前ではなく開いた物に付くので、確かめたあとに同じ名前の別のフォルダーに入れ替わっても、それは消えない。空でなければ Windows が印を断る。
    /// </summary>
    internal static RemoveEmptyResult RemoveIfEmptyAndSame(string path, ItemId expected, Action? afterCheckForTest = null) =>
        RemoveIfEmptyAndSame(path, expected, out _, afterCheckForTest);

    /// <summary><see cref="RemoveIfEmptyAndSame(string, ItemId, Action?)"/> に、<see cref="RemoveEmptyResult.Failed"/> のときの Win32 のエラーの番号を足したもの (ログ用)。</summary>
    internal static RemoveEmptyResult RemoveIfEmptyAndSame(string path, ItemId expected, out int error, Action? afterCheckForTest = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var handle = UndoStat.Open(path, follow: false, out error, NativeMethods.DELETE | NativeMethods.FILE_READ_ATTRIBUTES);
        if (handle is null)
        {
            // 呼ぶ前の確かめで在ったので、「無い」で開けなかったときも、その間に変わった = 失敗
            return RemoveEmptyResult.Failed;
        }

        // 開いた物から読む (パスからではない)
        var opened = UndoStat.ReadHandle(handle);
        if (opened.Kind != UndoReadKind.Present)
        {
            return RemoveEmptyResult.CannotCheck;
        }
        if (!opened.IsDirectory || opened.IsReparse)
        {
            return RemoveEmptyResult.DifferentObject;
        }
        if (opened.Id is not { } id)
        {
            return RemoveEmptyResult.CannotCheck;
        }
        if (id != expected)
        {
            return RemoveEmptyResult.DifferentObject;
        }
        switch (NamedStreams(handle))
        {
            case StreamCheck.Some:
                return RemoveEmptyResult.HasStreams;
            case StreamCheck.Unknown:
                return RemoveEmptyResult.CannotCheck;
        }

        afterCheckForTest?.Invoke();

        // 開いた物に削除の印。閉じた時 (using の終わり) に消える
        byte delete = 1;
        if (!NativeMethods.SetFileInformationByHandle(handle, NativeMethods.FileDispositionInfo, ref delete, 1))
        {
            var refused = Marshal.GetLastPInvokeError();
            if (refused == NativeMethods.ERROR_DIR_NOT_EMPTY)
            {
                return RemoveEmptyResult.NotEmpty;
            }
            error = refused == 0 ? -1 : refused;
            return RemoveEmptyResult.Failed;
        }
        error = 0;
        return RemoveEmptyResult.Removed;
    }

    internal enum StreamCheck { None, Some, Unknown }

    /// <summary>
    /// 開いた物に、名前の付いた追加のデータ (代替データ ストリーム) が在るか (<c>FileStreamInfo</c>)。フォルダーで 1 つも無いときは
    /// <c>ERROR_HANDLE_EOF</c> で答える (2026-11-19 の試作 V9)。ファイルの名前の無い本体 (<c>::$DATA</c>) は数えない。
    /// 答えが大きすぎる (<c>ERROR_MORE_DATA</c>) のは、在るということ。ほかの失敗は「分からない」。
    /// </summary>
    private static StreamCheck NamedStreams(SafeFileHandle handle)
    {
        const int size = 64 * 1024;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileStreamInfo, buffer, size))
            {
                return Marshal.GetLastPInvokeError() switch
                {
                    NativeMethods.ERROR_HANDLE_EOF => StreamCheck.None,
                    NativeMethods.ERROR_MORE_DATA => StreamCheck.Some,
                    _ => StreamCheck.Unknown,
                };
            }
            var bytes = new byte[size];
            Marshal.Copy(buffer, bytes, 0, size);
            return ParseStreams(bytes);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// <c>FILE_STREAM_INFO</c> の並びを読む (Codex 2 回目 N13)。項目ごとに、読む前に確かめる: ヘッダーの全体 (24 バイト)・名前のバイト長 (0 以上、偶数) が
    /// 残りに収まる、次の項目までの距離が 0 (終わり) か、その項目の大きさ以上で残りに収まる。1 つでも外れたら「分からない」(消さない)。
    /// 名前の無い本体 (<c>::$DATA</c>) 以外の名前が 1 つでもあれば「在る」。
    /// </summary>
    internal static StreamCheck ParseStreams(ReadOnlySpan<byte> buffer)
    {
        var offset = 0;
        while (true)
        {
            var rest = buffer.Length - offset;
            if (rest < NativeMethods.StreamNameOffset)
            {
                return StreamCheck.Unknown;
            }
            var next = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset, 4));
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buffer.Slice(offset + 4, 4));
            if (length < 0 || length % 2 != 0 || length > rest - NativeMethods.StreamNameOffset)
            {
                return StreamCheck.Unknown;
            }
            var entry = NativeMethods.StreamNameOffset + length;
            if (next != 0 && (next < entry || next > rest))
            {
                return StreamCheck.Unknown;
            }
            var name = System.Text.Encoding.Unicode.GetString(buffer.Slice(offset + NativeMethods.StreamNameOffset, length));
            if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase))
            {
                return StreamCheck.Some;
            }
            if (next == 0)
            {
                return StreamCheck.None;
            }
            offset += next;
        }
    }

    /// <summary>シェルの窓で取りやめたか (<c>AnyOperationsAborted</c>) を、ログの 1 行に書く言い方: 「あり」「なし」、読めなければ「不明」(Codex 2 回目 N10)。</summary>
    internal static string AbortedNote(Func<bool> readAborted)
    {
        try
        {
            return readAborted() ? "あり" : "なし";
        }
#pragma warning disable CA1031 // 読めなければ「不明」と書くだけ (結果の数え方は変えない)
        catch (Exception)
        {
            return "不明";
        }
#pragma warning restore CA1031
    }

    /// <summary>確かめで戻さないと決めた項目の、理由ごとの数 (<see cref="UndoReport.Skipped"/> の元。数える所を 1 つにする)。</summary>
    private static Dictionary<UndoVerdict, int> SkippedOf(UndoDecision decision) =>
        decision.Verdicts.Where(v => v != UndoVerdict.Go).GroupBy(v => v).ToDictionary(g => g.Key, g => g.Count());

    // ---- 道具 ----

    /// <summary>読み 1 つを、<paramref name="deadline"/> (Stopwatch の時刻) までしか待たない (<see cref="UndoCapture.Bounded"/> と同じやり方。待ちきれなければ <paramref name="timedOut"/>)。</summary>
    private static T Within<T>(long deadline, Func<T> read, T timedOut) => UndoCapture.Bounded(read, timedOut, deadline);

    /// <summary>期限つきの読みの組に当てる期限を、そのまま返す (<see cref="ReadDeadlineForTest"/> に知らせてから)。</summary>
    private long Observed(ReadPhase phase, long deadline)
    {
        ReadDeadlineForTest?.Invoke(phase, deadline);
        return deadline;
    }

    private string? ChildNamesAfterRun(string path) => ChildNamesAfterRunForTest is { } names ? names(path) : SafeChildNames(path);

    private ShellFolder? OpenFolder(string path)
    {
        if (ParentItemFailsForTest?.Invoke(path) == true)
        {
            return null;
        }
        try
        {
            return new ShellFolder(path);
        }
        catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex) || ex is ArgumentException)
        {
            _log.Info(Module, $"戻す先のフォルダーの項目を作れませんでした: {PathRedactor.Tail(path)} ({ShellFileOps.Summarize(ex)})");
            return null;
        }
    }

    private ShellItem? OpenItem(string path)
    {
        try
        {
            return new ShellItem(path);
        }
        catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex) || ex is ArgumentException)
        {
            _log.Warn(Module, $"戻す項目を開けませんでした: {PathRedactor.Tail(path)} ({ShellFileOps.Summarize(ex)})");
            return null;
        }
    }

    private static UndoRead SafeRead(string path)
    {
        try
        {
            return UndoStat.Read(path);
        }
#pragma warning disable CA1031 // 読めなかった物は「見に行けなかった」= 戻さない・確かめていない側にする
        catch (Exception)
        {
            return UndoRead.Unreachable;
        }
#pragma warning restore CA1031
    }

    private static string? SafeChildNames(string path)
    {
        try
        {
            return UndoStat.ChildNames(path);
        }
#pragma warning disable CA1031 // 取れなかった = 確かめられない
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    private static bool SafeAncestorReachable(string path)
    {
        try
        {
            return UndoStat.AncestorReachable(path);
        }
#pragma warning disable CA1031 // 分からない = 確かめられない
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
    }

    private static string ParentOf(string path) => ParentOrNull(path) ?? path;

    private static string? ParentOrNull(string path)
    {
        try
        {
            return Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 戻した先のフォルダーが 1 つだけなら、それ (知らせの「〜に戻しました」)。2 つ以上・0 なら null。綴りは序数で比べる
    /// (大文字と小文字を区別する共有では、Draft と draft は別のフォルダーでありうる。Codex 3 回目 S1)。
    /// </summary>
    internal static string? OnlyPlace(IEnumerable<string> folders)
    {
        var distinct = new HashSet<string>(folders, StringComparer.Ordinal);
        return distinct.Count == 1 ? distinct.Single() : null;
    }

    /// <summary>
    /// 知らせに出す場所の一覧に、まだ無ければ足す。重なりは、末尾の区切りを除いて<b>序数</b>で比べる (大文字と小文字だけ違う 2 つの場所は両方残す。Codex 3 回目 S1)。
    /// </summary>
    internal static void AddOnce(List<string> list, string path)
    {
        var key = path.TrimEnd('\\', '/');
        if (!list.Any(p => string.Equals(p.TrimEnd('\\', '/'), key, StringComparison.Ordinal)))
        {
            list.Add(path);
        }
    }

    /// <summary>ログ用の対象 (末尾の名前だけ)。ごみ箱の中の解析名ではなく、元の名前を書く。</summary>
    private static string Describe(UndoRecord record)
    {
        if (record.Items.Count == 0)
        {
            return "(項目なし)";
        }
        var first = PathRedactor.Tail(record.Items[0].Before ?? record.Items[0].After);
        return record.Items.Count == 1 ? first : $"{first} ほか {record.Items.Count - 1} 件";
    }

    /// <summary>戻すたびに INFO を 1 行 (設計書 9.5): 種類、結論、戻した数、戻さなかった数と理由、先頭の項目の末尾の名前。</summary>
    private void LogOutcome(UndoRecord record, UndoDecision decision, UndoReport? report, string? aborted = null)
    {
        var reasons = (report?.Skipped ?? SkippedOf(decision))
            .Where(kv => kv.Value > 0)
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key} {kv.Value}");
        var text = $"元に戻す ({record.Kind}): {decision.Outcome}";
        if (report is not null)
        {
            text += $"、戻した {report.Done}、確かめずに移した {report.MovedUnverified}、別の場所 {report.WrongPlace}、別の物 {report.WrongObject}、"
                + $"途中で止まった {report.Stopped}、失敗 {report.Failed}、確認できない {report.Unconfirmed}";
        }
        if (aborted is not null)
        {
            // シェルの窓で取りやめたか (シェルに積んで実行したときだけ。Codex 2 回目 N10)
            text += $"、取りやめ {aborted}";
        }
        var skippedText = string.Join("、", reasons);
        if (skippedText.Length > 0)
        {
            text += $"、戻さなかった: {skippedText}";
        }
        _log.Info(Module, $"{text} ({Describe(record)})");
    }
}
