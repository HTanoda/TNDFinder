using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;
using Vanara.Windows.Shell;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell;

/// <summary>
/// 自前の貼り付け (移動) の求め (設計書 8.1 の 4。道を決める口 <see cref="ShellContextMenuHost.PlanPasteAsync"/> が作る)。
/// <paramref name="Sources"/> はクリップボードの元のパス、<paramref name="SourceIds"/> はその 1 つずつの、道を決める時に読んだ物の番号 (同じ順・同じ数)。
/// <paramref name="Destination"/> は書いてある貼り付け先、<paramref name="DestinationId"/> はその番号 (再解析点をたどらずに読んだ物)。
/// <paramref name="ClipboardSequence"/> はクリップボードを開いている間に読んだ更新番号。
/// <paramref name="DestinationFinalPath"/> は <see cref="UndoStat.FinalPath"/> の値そのまま、<paramref name="DestinationAncestorIds"/> は本当のパスの親から根まで
/// (親が先・根が最後) の番号。<paramref name="Move"/> が false の求め (コピー) は、0.3.0 では受けない。
/// </summary>
public sealed record TransferRequest(
    bool Move,
    IReadOnlyList<string> Sources,
    string Destination,
    IReadOnlyList<ItemId> SourceIds,
    ItemId DestinationId,
    uint ClipboardSequence,
    string DestinationFinalPath,
    IReadOnlyList<ItemId> DestinationAncestorIds)
{
    /// <summary>
    /// 元の項目の親フォルダーの本当のパス (道を決めた時の <c>UndoStat.FinalPath</c> の値そのまま。<see cref="PasteFacts.SourceParentFinalPath"/>)。
    /// 始める直前に読み直して、序数で同じことを求める。<b>null の求めは始めない</b> (<see cref="TransferOutcome.ChangedWhileWaiting"/>。Codex 4 U5)。
    /// 「同じボリュームの中の移動 (名前の付け替え)」の決め方にも使う (ボリュームの番号が同じで、この根と貼り付け先の本当のパスの根が同じ。U8)。
    /// </summary>
    public string? SourceParentFinalPath { get; init; }
}

/// <summary>自前の貼り付けの結論。</summary>
public enum TransferOutcome
{
    /// <summary>シェルに積んで実行した (途中の失敗はシェルの窓が説明する)。</summary>
    Done,

    /// <summary>始める直前の確かめで、対象が変わっていた。何もしていない (設計書 8.2)。</summary>
    ChangedWhileWaiting,

    /// <summary>シェルに積む前に失敗した (項目を開けない・積めない)。何も起きていない。</summary>
    FailedBeforeShell,

    /// <summary>利用者がシェルの窓で取りやめた (済んだ項目は <see cref="TransferResult.Items"/> に入る)。</summary>
    Cancelled,
}

/// <summary>
/// 自前の貼り付けの結果 (設計書 5.2、8.2。値の決め方は Task 13 の補いの Ruling 21)。
/// <see cref="Items"/> = 記録に入る項目。<see cref="NotRecorded"/> = 記録に入らなかったが、起きた・起きたかもしれない項目の数
/// (<see cref="Items"/> が空で <see cref="NotRecorded"/> が 0 = 何も起きていないと言える)。
/// <see cref="AllMoved"/> = 全部の元の項目について、成功の通知・結果のパス・結果が貼り付け先の直下・返った直後に元のパスが「無い」がそろった (クリップボードを片付けてよい。
/// 番号の突き合わせは見ない。Codex 3a の直しの 2 回目 T2)。
/// <see cref="RenamedTo"/> = 別の名前でできた物の、最初の 1 つの名前 (無ければ null)。<see cref="RenamedCount"/> = 別の名前でできた物の数。
/// </summary>
public sealed record TransferResult(TransferOutcome Outcome, IReadOnlyList<UndoItem> Items, int NotRecorded, bool AllMoved, string? RenamedTo)
{
    /// <summary>別の名前でできた物の数 (<see cref="UndoReport.RenamedCount"/> にならう。2 つ以上のときに、知らせに数を足すため)。</summary>
    public int RenamedCount { get; init; }

    /// <summary>何も起きていない結果 (確かめでやめた・シェルの前の失敗)。</summary>
    internal static TransferResult Nothing(TransferOutcome outcome) => new(outcome, Array.Empty<UndoItem>(), 0, false, null);
}

/// <summary>
/// 自前の貼り付けの移動 (設計書 8.2) を、転送用のスレッド (設計書 8.3。<see cref="ShellUndo"/> と同じ 1 本) の上で行う。
/// <para>
/// 順番: <see cref="BeforeStartForTest"/> → 控えの操作の前の読み (元の項目と前の親) → 始める直前の確かめ (元の項目・貼り付け先・本当のパス・その先祖を読み直し、
/// 求めの番号・本当のパスと比べる。1 つでも違う・無い・読めない → <see cref="TransferOutcome.ChangedWhileWaiting"/>) → <see cref="BetweenCheckAndRunForTest"/> →
/// 項目を開いて積む → <c>PerformOperations</c> (通知の中で控えを読む) → 返った直後の読み (元のパス、ボリュームをまたいだフォルダーの中身) → 結果を決める。
/// </para>
/// <para>
/// <c>IFileOperation</c> を作って走らせる所は <see cref="ShellFileOps"/> のもの (<see cref="ShellFileOps.RunMoveAsync"/>。持ち主の窓、
/// <see cref="ShellFileOps.QuietForTests"/>、例外の分け方とログ)。このクラスは、転送用のスレッドに結んだ <see cref="ShellFileOps"/> を 1 つ持ち、種類
/// <see cref="FileOpKind.Move"/> で数える。
/// </para>
/// </summary>
public sealed class ShellTransfer
{
    private const string Module = "ShellTransfer";

    /// <summary>
    /// 自前の貼り付けの移動のフラグ (設計書 5.6、8.2): 同じ名前の物ができていたら別の名前で貼り付ける (上書きも統合もしない)、途中のフォルダーの作成は確認しない、
    /// 保存した Web ページの対を別々に扱う。<c>AllowUndo</c>・<c>AddUndoRecord</c> は付けない。進捗・失敗・「情報を捨てて移すか」の窓は、シェルの物を出す
    /// (<c>NoConfirmation</c>・<c>Silent</c>・<c>NoErrorUI</c> も付けない)。<see cref="ShellUndo.UndoFlags"/> と同じ 3 つ。
    /// </summary>
    internal const OperationFlags MoveFlags = OperationFlags.RenameOnCollision | OperationFlags.NoConfirmMkDir | OperationFlags.NoConnectedElements;

    /// <summary>始める直前の確かめの、読み取り全体の上限 (<see cref="ShellUndo.CheckLimit"/> と同じ)。返った直後の読みも、同じ長さを上限にする。</summary>
    public static readonly TimeSpan CheckLimit = ShellUndo.CheckLimit;

    private readonly AppLog _log;
    private readonly ShellFileOps _runner;
    private readonly ShellStaWorker _transfer;

    public ShellTransfer(IntPtr ownerHwnd, AppLog log, ShellStaWorker transferWorker)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _transfer = transferWorker ?? throw new ArgumentNullException(nameof(transferWorker));
        _runner = new ShellFileOps(ownerHwnd, log, transferWorker);
    }

    /// <summary>テストだけが設定する: 転送用のスレッドの上で、始める直前の確かめの前に呼ぶ (待っている間の変化を作るため)。製品のコードは設定しない。</summary>
    internal Action? BeforeStartForTest { get; set; }

    /// <summary>テストだけが設定する: 確かめのあと・項目を開いて積む前に呼ぶ (確かめと実行の間の変化を作るため)。製品のコードは設定しない。</summary>
    internal Action? BetweenCheckAndRunForTest { get; set; }

    /// <summary>テストだけが設定する: 積んだ項目の通知の処理の中 (控えを読んだあと) で、その項目の元のパスを渡して呼ぶ。製品のコードは設定しない。</summary>
    internal Action<string>? AfterNoticeForTest { get; set; }

    /// <summary>テストだけが設定する: 来た通知の元のパスを、来た順に足す (中の項目の通知を含む。通知の順を見るため)。製品のコードは設定しない。</summary>
    internal List<string>? NoticeSourcesForTest { get; set; }

    /// <summary>テストだけが設定する: 来た通知の HRESULT を、来た順に足す (<see cref="NoticeSourcesForTest"/> と同じ並び)。製品のコードは設定しない。</summary>
    internal List<int>? NoticeHResultsForTest { get; set; }

    /// <summary>テストだけが設定する: 通知の元のパスを、受け取ったパスから作り替える (null を返すと「読めなかった」= どの席にも当てられない通知)。製品のコードは設定しない。</summary>
    internal Func<string?, string?>? NoticeSourceOverrideForTest { get; set; }

    /// <summary>
    /// テストだけが設定する: 始める直前の確かめで、本当のパスを読む口 (貼り付け先と、元の項目の親) の代わり (既定 null = <see cref="UndoStat.FinalPath"/>)。
    /// 別の共有の名前空間 (根の違う本当のパス) を作るため。製品のコードは設定しない。
    /// </summary>
    internal Func<string, string?>? FinalPathOverrideForTest { get; set; }

    /// <summary>テストだけが設定する: 成功の通知の結果のパスを、受け取ったパスから作り替える (別の親の下の結果を作るため)。製品のコードは設定しない。</summary>
    internal Func<string?, string?>? NoticeResultOverrideForTest { get; set; }

    /// <summary>テストだけが設定する: <c>PerformOperations</c> が返ったあと・返った直後の読みの前に呼ぶ (想定外の例外を投げさせるため)。製品のコードは設定しない。</summary>
    internal Action? AfterRunForTest { get; set; }

    /// <summary>テストだけが設定する: 控えの読み取りの口 (既定 null = <see cref="UndoCapture.Readers.Default"/>)。</summary>
    internal UndoCapture.Readers? UndoReadersForTest { get; set; }

    /// <summary>始める直前の確かめと、返った直後の読みの上限 (既定 <see cref="CheckLimit"/>。テストだけが短くする)。</summary>
    internal TimeSpan ReadLimit { get; set; } = CheckLimit;

    /// <summary>最後の転送で、<c>IFileOperation</c> に実際に渡したフラグ (確認用。<see cref="ShellFileOps.QuietForTests"/> の足し分を含む)。</summary>
    internal OperationFlags? LastOptionsForTest { get; private set; }

    /// <summary>最後の転送の、控えの読み取りに使った時間 (計測用): 操作の前、通知の中、返った直後。</summary>
    internal (TimeSpan PreRead, TimeSpan InNotice, TimeSpan AfterReturn) LastReadTimes { get; private set; }

    /// <summary>最後の転送の、始める直前の確かめに使った時間 (計測用)。</summary>
    internal TimeSpan LastCheckTime { get; private set; }

    /// <summary>自前の貼り付けが、転送用のスレッドに積まれているか走っているか (どのスレッドから読んでもよい。終了の待ちと、次の求めの知らせに使う)。</summary>
    public bool Running => _runner.InFlight(FileOpKind.Move);

    /// <summary>自前の貼り付けの、走っている数と、終了時に始まる前に取り消した数 (<see cref="FileOpsExit.Warning"/> に足す。1 行だけ)。</summary>
    public IReadOnlyList<FileOpCount> Counts() => _runner.Counts().Where(c => c.Kind == FileOpKind.Move).ToArray();

    /// <summary>
    /// <paramref name="request"/> の移動を、転送用のスレッドに積んで行う。どのスレッドから呼んでもよい (UI スレッドを塞がない)。
    /// <see cref="TransferRequest.Move"/> が false (コピー) は <see cref="NotSupportedException"/>、並びの数の食い違い・空は <see cref="ArgumentException"/>
    /// (どれも、呼び出しそのものから。スレッドには積まない)。転送用のスレッドの門が閉じたあと (終了が始まった) は、積まずに取り消しのタスクを返す (設計書 5.5)。
    /// 終了で始まる前に取り消されたら、タスクは取り消し。
    /// </summary>
    public Task<TransferResult> RunAsync(TransferRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Move)
        {
            throw new NotSupportedException("コピーの貼り付けは、0.3.0 では自前の道で行いません");
        }
        ArgumentNullException.ThrowIfNull(request.Sources);
        ArgumentNullException.ThrowIfNull(request.SourceIds);
        ArgumentNullException.ThrowIfNull(request.DestinationAncestorIds);
        ArgumentException.ThrowIfNullOrEmpty(request.Destination);
        ArgumentException.ThrowIfNullOrEmpty(request.DestinationFinalPath);
        if (request.Sources.Count == 0 || request.Sources.Count != request.SourceIds.Count)
        {
            throw new ArgumentException("元の項目と番号の数が合いません", nameof(request));
        }
        if (_transfer.QueueClosed)
        {
            return Task.FromCanceled<TransferResult>(new CancellationToken(canceled: true));
        }
        return RunCoreAsync(request);
    }

    private async Task<TransferResult> RunCoreAsync(TransferRequest request)
    {
        var state = new RunState();
        TransferResult? result;
        try
        {
            result = await _runner.RunMoveAsync(Describe(request.Sources), MoveFlags, op => Run(op, request, state)).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // シェルに渡したあとの想定外の例外: 例外で終わらせず、起きたかもしれない側に倒す (レビュー M2)。渡す前なら今までどおり例外のまま
        catch (Exception ex) when (state.Performing)
        {
            _log.Warn(Module, $"貼り付け (移動) のあとの処理で想定外の失敗がありました。結果は確認できません ({ShellFileOps.Summarize(ex)}。{Describe(request.Sources)})");
            return MaybeChanged(request);
        }
#pragma warning restore CA1031
        if (result is not null)
        {
            return result;
        }
        // 想定内の例外が本体の外へ出た (ログは書いてある)。シェルに渡す前なら何も起きていない。渡したあとなら、起きたかもしれない側に倒す
        // (記録には入れず、全部を「起きたかもしれない」に数え、クリップボードは片付けない)
        return state.Performing ? MaybeChanged(request) : TransferResult.Nothing(TransferOutcome.FailedBeforeShell);
    }

    /// <summary>起きたかもしれないが、何も確かめられなかった結果 (記録なし、全部を「起きたかもしれない」に数える、全部が移ったとは言わない)。</summary>
    private static TransferResult MaybeChanged(TransferRequest request) =>
        new(TransferOutcome.Done, Array.Empty<UndoItem>(), request.Sources.Count, false, null);

    private sealed class RunState
    {
        public volatile bool Performing;
    }

    /// <summary>転送用のスレッドの上の本体。</summary>
    private TransferResult Run(ShellFileOperations op, TransferRequest request, RunState state)
    {
        LastOptionsForTest = op.Options;
        BeforeStartForTest?.Invoke();

        // 控えの操作の前の読み (元の項目と前の親。上限つき) は、確かめの前に済ませる (確かめから実行までの間を延ばさない。削除と同じ)
        var capture = UndoCapture.ForItems(request.Sources, UndoReadersForTest);
        capture.Log = _log;
        capture.ReadBeforeOperation();

        // 1) 始める直前の確かめ (設計書 8.2)
        var checkStart = System.Diagnostics.Stopwatch.GetTimestamp();
        var why = StillTheSame(request, UndoCapture.DeadlineAfter(ReadLimit));
        LastCheckTime = System.Diagnostics.Stopwatch.GetElapsedTime(checkStart);
        if (why is not null)
        {
            _log.Info(Module, $"貼り付け (移動): 待っている間に対象が変わったため、取りやめました ({why}。{Describe(request.Sources)})");
            return TransferResult.Nothing(TransferOutcome.ChangedWhileWaiting);
        }
        BetweenCheckAndRunForTest?.Invoke();

        // 2) 項目を開いて積む。1 つでも開けない・積めないなら、何もせずに返す (シェルは何も出していない)
        var tally = new NoticeTally();
        ShellFolder? folder = null;
        var items = new List<ShellItem>(request.Sources.Count);
        try
        {
            try
            {
                folder = new ShellFolder(request.Destination);
                foreach (var source in request.Sources)
                {
                    items.Add(new ShellItem(source));
                }
                op.PostMoveItem += (_, e) => OnPost(capture, e, tally);
                op.QueueMoveOperation(items, folder);
            }
            catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex) || ex is ArgumentException)
            {
                _log.Warn(Module, $"貼り付け (移動) を始められませんでした: {Describe(request.Sources)} ({ShellFileOps.Summarize(ex)})");
                return TransferResult.Nothing(TransferOutcome.FailedBeforeShell);
            }

            // 3) 実行。返った (か、例外を出した) あとで読む
            var userCancel = false;
            var returnedCleanly = false;
            state.Performing = true;
            try
            {
                op.PerformOperations();
                returnedCleanly = true;
            }
            catch (Exception ex) when (ShellFileOps.IsExpectedFailure(ex))
            {
                userCancel = ShellFileOps.IsUserCancel(ex);
                if (!userCancel)
                {
                    _log.Warn(Module, $"貼り付け (移動) が途中で失敗しました: {Describe(request.Sources)} ({ShellFileOps.Summarize(ex)})");
                }
            }
            bool? aborted = null;
            try
            {
                aborted = op.AnyOperationsAborted;
            }
#pragma warning disable CA1031 // 読めなければ「不明」(結果は通知と読み直しから決める)
            catch (Exception)
            {
            }
#pragma warning restore CA1031

            AfterRunForTest?.Invoke();

            // 4) 返った直後の読み (設計書 6.2): 元のパス (全部)、中身をあとで読むフォルダー (またいだ・中の項目の通知が来た)
            // 返った直後の読みと、結果を決める所の読み (貼り付け先の親) は、段で 1 つの期限 (通しのレビュー W1)
            var afterDeadline = UndoCapture.DeadlineAfter(ReadLimit);
            capture.ReadAfterReturn(i => Reread(request, capture.Slots[i], i), UndoCapture.RemainingUntil(afterDeadline));
            LastReadTimes = (capture.PreReadTime, capture.NoticeReadTime, capture.AfterReturnReadTime);

            // 通知を受けていない席を「手が付く前に止まった」と言えるのは、例外なしで返り、取りやめの印が立っておらず (読めて false)、
            // どの席にも当てられなかった通知が 1 つも無いときだけ (Codex 3a Q2)
            var noticesComplete = returnedCleanly && aborted == false && Volatile.Read(ref tally.Unmatched) == 0;
            var result = Settle(request, capture, userCancel || aborted == true, noticesComplete, afterDeadline);
            LogOutcome(request, result, aborted);
            return result;
        }
        finally
        {
            foreach (var item in items)
            {
                item.Dispose();
            }
            folder?.Dispose();
        }
    }

    /// <summary>
    /// 移動の通知 1 つ (積んだ元の項目の物は控えの席へ。それ以外は、積んだ項目の下の通知かを見る)。<see cref="ShellFileOps.GuardNotice"/> で包む
    /// (例外は外へ出さず、その項目を「控えなし」にする。フルパスは書かない)。
    /// </summary>
    private void OnPost(UndoCapture capture, ShellFileOpEventArgs e, NoticeTally tally)
    {
        UndoCapture.Slot? slot = null;
        var placed = false;
        ShellFileOps.GuardNotice(e, () =>
        {
            var hr = (int)e.Result;
            var source = ShellFileOps.ParsingNameOf(e.SourceItem);
            var result = hr >= 0 ? ShellFileOps.ParsingNameOf(e.DestItem) : null;
            if (NoticeSourceOverrideForTest is { } changeSource)
            {
                source = changeSource(source);
            }
            if (result is not null && NoticeResultOverrideForTest is { } changeResult)
            {
                result = changeResult(result);
            }
            NoticeSourcesForTest?.Add(source ?? "");
            NoticeHResultsForTest?.Add(hr);
            slot = capture.OnPost(source, hr, result);
            if (slot is null)
            {
                // 積んだ項目の下の通知でもなければ (元のパスが読めない・どこにも当たらない)、どの項目に手が付いたか分からない (Codex 3a Q2)
                placed = capture.MarkChildNotice(source);
                if (!placed)
                {
                    Interlocked.Increment(ref tally.Unmatched);
                }
                return;
            }
            placed = true;
            AfterNoticeForTest?.Invoke(slot.Source!);
        }, ex =>
        {
            _log.Warn(Module, $"貼り付け (移動) の通知の処理に失敗しました。この項目は元に戻せません ({ShellFileOps.Summarize(ex)})");
            UndoCapture.MarkUnstamped(slot);
            if (!placed)
            {
                // 席に当てる前に投げた通知も、当てられなかった通知に数える
                Interlocked.Increment(ref tally.Unmatched);
            }
        });
    }

    /// <summary>1 回の転送の、通知の数え (どの席にも、どの席の下にも当てられなかった通知の数)。</summary>
    private sealed class NoticeTally
    {
        public int Unmatched;
    }

    /// <summary>
    /// フォルダーの中身を、返った直後に読む項目か (設計書 6.2): 元の項目と貼り付け先のボリュームが違う、通知の中で読んだ結果のボリュームが元の項目と違う、
    /// または中の項目の通知が来た。
    /// </summary>
    private static bool Reread(TransferRequest request, UndoCapture.Slot slot, int index) =>
        !PlannedSameVolume(request, index)
        || slot.ChildNotices
        || (slot.InNotice is { Id: { } id } && id.Volume != request.SourceIds[index].Volume);

    /// <summary>
    /// 求めの上で「同じボリュームの中の移動 (名前の付け替え)」か (Codex 4 U8): 元の項目と貼り付け先のボリュームの番号が同じ、かつ、元の項目の親の本当のパスの根と、
    /// 貼り付け先の本当のパスの根が同じ (同じサーバーの同じボリュームの上の、別の共有の間の移動は、番号が同じでも写してから消す移動になる)。
    /// それ以外は「またぐ移動」として扱う (返った直後に読み直す、番号は比べない、何も起きていないの決まりが厳しい)。
    /// </summary>
    private static bool PlannedSameVolume(TransferRequest request, int index) =>
        request.SourceIds[index].Volume == request.DestinationId.Volume
        && PasteRouting.SameResolvedRoot(request.SourceParentFinalPath, request.DestinationFinalPath);

    // ---- 始める直前の確かめ (設計書 8.2) ----

    /// <summary>
    /// 求めを読んだ時から変わっていなければ null。変わっていれば理由 (ログ用。パスは書かない)。読みは全部 <paramref name="deadline"/> まで
    /// (読めなかった = 変わったかもしれない側)。比べる物: 本当のパス (序数で同じ)、元の項目の親の本当のパス (序数で同じ。求めに無ければ始めない。Codex 4 U5)、
    /// 元の項目 (在る・番号が同じ・再解析点でない)、貼り付け先 (在る・フォルダー・
    /// 再解析点でない・番号が同じ)、本当のパスの先祖 (数が同じ・1 つずつ在って番号が同じ)、先祖と貼り付け先の番号に元の項目の番号が無い。
    /// </summary>
    private string? StillTheSame(TransferRequest request, long deadline)
    {
        var readFinal = FinalPathOverrideForTest ?? SafeFinalPath;
        var final = UndoCapture.Bounded(() => readFinal(request.Destination), null, deadline);
        if (final is null)
        {
            return "貼り付け先の本当のパスを読めない";
        }
        if (!string.Equals(final, request.DestinationFinalPath, StringComparison.Ordinal))
        {
            return "貼り付け先の本当のパスが違う";
        }
        if (AncestorPathsOf(final) is not { } ancestors || ancestors.Count != request.DestinationAncestorIds.Count)
        {
            return "貼り付け先の先祖の数が違う";
        }
        // 元の項目の親の本当のパスも読み直す (道を決めたあとに、ドライブの割り当てが付け替わっていないか。Codex 4 U5)。求めに無ければ始めない
        if (request.SourceParentFinalPath is not { } plannedSourceParent)
        {
            return "元の親の本当のパスが求めに無い";
        }
        var sourceParent = ParentOrNull(request.Sources[0]);
        var sourceParentNow = sourceParent is null ? null : UndoCapture.Bounded(() => readFinal(sourceParent), null, deadline);
        if (sourceParentNow is null)
        {
            return "元の親の本当のパスを読めない";
        }
        if (!string.Equals(sourceParentNow, plannedSourceParent, StringComparison.Ordinal))
        {
            return "元の親の本当のパスが違う";
        }
        var paths = new List<string>(request.Sources.Count + 1 + ancestors.Count);
        paths.AddRange(request.Sources);
        paths.Add(request.Destination);
        paths.AddRange(ancestors);
        var remaining = UndoCapture.RemainingUntil(deadline);
        var reads = remaining <= TimeSpan.Zero
            ? Enumerable.Repeat(UndoRead.TimedOut, paths.Count).ToArray()
            : UndoStat.ReadEach(paths, remaining, SafeRead, UndoRead.TimedOut, UndoRead.Unreachable);

        var sourceIds = new HashSet<ItemId>(request.SourceIds);
        for (var i = 0; i < request.Sources.Count; i++)
        {
            if (reads[i] is not { Kind: UndoReadKind.Present, IsReparse: false, Id: { } id } || id != request.SourceIds[i])
            {
                return $"元の項目 {i + 1} つ目が {reads[i].Kind}";
            }
        }
        var dest = reads[request.Sources.Count];
        if (dest is not { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } destId } || destId != request.DestinationId)
        {
            return $"貼り付け先が {dest.Kind}";
        }
        if (sourceIds.Contains(destId))
        {
            return "貼り付け先が元の項目";
        }
        for (var n = 0; n < ancestors.Count; n++)
        {
            var read = reads[request.Sources.Count + 1 + n];
            // 先祖は、再解析点でないフォルダーだけ (Codex 3a Q6)
            if (read is not { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } ancestorId } || ancestorId != request.DestinationAncestorIds[n])
            {
                return $"貼り付け先の先祖 {n + 1} つ目が {read.Kind}";
            }
            if (sourceIds.Contains(ancestorId))
            {
                return "貼り付け先の先祖が元の項目";
            }
        }
        return null;
    }

    /// <summary>
    /// 本当のパスの親から根まで (親が先・根が最後。本当のパスそのものは含まない。設計書 8.1、Task 12 の <see cref="PasteFacts"/> の契約)。
    /// <c>C:\共有\案件A</c> → <c>C:\共有</c>・<c>C:\</c>。<c>\\192.0.2.10\共有\案件A</c> → <c>\\192.0.2.10\共有</c>。根そのもの → 空。形の誤ったパスは null。
    /// </summary>
    internal static IReadOnlyList<string>? AncestorPathsOf(string finalPath)
    {
        try
        {
            var list = new List<string>();
            var current = Path.GetDirectoryName(finalPath.TrimEnd('\\', '/'));
            if (Path.GetPathRoot(finalPath) is not { Length: > 0 } root)
            {
                return null;
            }
            if (finalPath.TrimEnd('\\', '/').Length <= root.TrimEnd('\\', '/').Length)
            {
                return list; // 根そのもの
            }
            while (!string.IsNullOrEmpty(current))
            {
                list.Add(current);
                current = Path.GetDirectoryName(current);
            }
            return list;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // ---- 結果 (Ruling 21) ----

    private TransferResult Settle(TransferRequest request, UndoCapture capture, bool cancelled, bool noticesComplete, long deadline)
    {
        var items = new List<UndoItem>();
        var notRecorded = 0;
        var allMoved = true;
        string? renamedTo = null;
        var renamedCount = 0;
        var readers = UndoReadersForTest ?? UndoCapture.Readers.Default;
        for (var i = 0; i < capture.Slots.Count; i++)
        {
            var slot = capture.Slots[i];
            var reread = Reread(request, slot, i);
            cancelled |= slot.Notified && ShellFileOps.IsUserCancelHResult(slot.HResult);
            // 「着いた」(AllMoved の元) は、成功の通知・結果のパス・貼り付け先の直下 (Codex 3a Q4 の 1) で決める (設計書 8.2)。番号の突き合わせ (Q3) は、
            // 記録に入る条件にだけ使う (移すと番号が変わるファイルシステムで、全部移ったのに片付けられない、を避ける。直しの 2 回目 T2)。
            // 控え (直下の名前など) を読めなかっただけの項目も、着いたには数える (記録には入らない)
            var arrived = slot.Succeeded && slot.Result is not null && UnderDestination(slot.Result, request, readers, deadline);
            var plannedSame = PlannedSameVolume(request, i);
            var item = arrived ? capture.MovedItemAt(i, reread, request.SourceIds[i], request.DestinationId.Volume, plannedSame) : null;
            if (!(arrived && slot.SourceAfterReturn is { Kind: UndoReadKind.Missing }))
            {
                allMoved = false;
            }
            if (item is not null)
            {
                items.Add(item);
            }
            else if (!Untouched(slot, request.SourceIds[i], reread, noticesComplete))
            {
                notRecorded++;
            }
            var named = slot.Succeeded && slot.Result is not null;
            if (named && !string.Equals(Path.GetFileName(slot.Result!.TrimEnd('\\')), Path.GetFileName(slot.Source!.TrimEnd('\\')), StringComparison.OrdinalIgnoreCase))
            {
                renamedTo ??= Path.GetFileName(slot.Result!.TrimEnd('\\'));
                renamedCount++;
            }
        }
        return new TransferResult(cancelled ? TransferOutcome.Cancelled : TransferOutcome.Done, items, notRecorded, allMoved, renamedTo)
        {
            RenamedCount = renamedCount,
        };
    }

    /// <summary>
    /// 何も起きていないと言える項目か (レビュー I1 の裁定):
    /// 同じボリュームの中の項目 (<paramref name="reread"/> が false) は、成功の通知を受けていない、中の項目の通知も来ていない、返った直後に元のパスが在り、
    /// 始める前と同じ番号だった、の 3 つがそろったとき。
    /// ボリュームをまたぐ項目・中身を読み直す項目 (<paramref name="reread"/> が true) は、それに加えて、通知を 1 つも受けていない (成功でも失敗でも。手が付く前に止まった) とき
    /// (写してから元を消す移動では、元を消すところだけが失敗すると、写しが残り、元も同じ番号で残りうるため)。
    /// さらに、通知を受けていない席でも、<paramref name="noticesComplete"/> (例外なしで返った・取りやめの印が読めて立っていない・当てられなかった通知が 0) で
    /// なければ、手が付く前に止まったとは言えない (Codex 3a Q2。同じボリュームの中の項目の決め方は変えない)。
    /// それ以外は、起きた・起きたかもしれない側。
    /// </summary>
    private static bool Untouched(UndoCapture.Slot slot, ItemId before, bool reread, bool noticesComplete) =>
        !slot.Succeeded && !slot.ChildNotices
        && !(reread && (slot.Notified || !noticesComplete))
        && slot.SourceAfterReturn is { Kind: UndoReadKind.Present, Id: { } now } && now == before;

    /// <summary>
    /// 結果が貼り付け先の直下か (Codex 3a Q4 の 1): 結果の親が、書いてある貼り付け先か本当のパスと序数で同じ (末尾の区切りは見ない) なら、そう。
    /// 序数では違い、大文字と小文字を畳めば同じときは、結果の親を上限つきで読み (再解析点をたどらない)、在る・フォルダー・再解析点でない・番号が求めの貼り付け先の番号と同じ
    /// ときだけ、そう (大文字と小文字を区別する共有では、綴りの違う別のフォルダーでありうるため)。それ以外・読めない → 違う。
    /// </summary>
    private static bool UnderDestination(string after, TransferRequest request, UndoCapture.Readers readers, long deadline)
    {
        string? parent;
        try
        {
            parent = Path.GetDirectoryName(after.TrimEnd('\\', '/'));
        }
        catch (ArgumentException)
        {
            return false;
        }
        if (parent is null)
        {
            return false;
        }
        var key = parent.TrimEnd('\\', '/');
        if (string.Equals(key, request.Destination.TrimEnd('\\', '/'), StringComparison.Ordinal)
            || string.Equals(key, request.DestinationFinalPath.TrimEnd('\\', '/'), StringComparison.Ordinal))
        {
            return true;
        }
        if (!UndoCapture.SamePath(parent, request.Destination) && !UndoCapture.SamePath(parent, request.DestinationFinalPath))
        {
            return false;
        }
        UndoRead read;
        try
        {
            read = UndoCapture.Bounded(() => readers.Read(parent), UndoRead.TimedOut, deadline);
        }
#pragma warning disable CA1031 // 読めなければ、直下とは言わない
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
        return read is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } id } && id == request.DestinationId;
    }

    // ---- 道具 ----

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

    private static UndoRead SafeRead(string path)
    {
        try
        {
            return UndoStat.Read(path);
        }
#pragma warning disable CA1031 // 読めなかった物は「見に行けなかった」= 変わったかもしれない側
        catch (Exception)
        {
            return UndoRead.Unreachable;
        }
#pragma warning restore CA1031
    }

    private static string? SafeFinalPath(string path)
    {
        try
        {
            return UndoStat.FinalPath(path);
        }
#pragma warning disable CA1031 // 得られなければ「見に行けなかった」
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    private static string Describe(IReadOnlyList<string> paths) =>
        paths.Count == 0 ? "(項目なし)"
        : paths.Count == 1 ? PathRedactor.Tail(paths[0])
        : $"{PathRedactor.Tail(paths[0])} ほか {paths.Count - 1} 件";

    /// <summary>転送のたびに INFO を 1 行 (設計書 9.5 にならう): 結論、記録に入った数、記録に入らなかった数、全部移ったか、別の名前の数、取りやめ、先頭の項目の末尾の名前。</summary>
    private void LogOutcome(TransferRequest request, TransferResult result, bool? aborted)
    {
        var abortedText = aborted is { } a ? (a ? "あり" : "なし") : "不明";
        _log.Info(Module,
            $"貼り付け (移動): {result.Outcome}、記録 {result.Items.Count}、記録なし {result.NotRecorded}、全部移った {(result.AllMoved ? "はい" : "いいえ")}、"
            + $"別の名前 {result.RenamedCount}、取りやめ {abortedText} ({Describe(request.Sources)})");
    }
}
