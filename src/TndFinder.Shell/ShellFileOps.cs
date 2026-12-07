using System.ComponentModel;
using System.Runtime.InteropServices;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell;

/// <summary>
/// コピー・移動・削除・名前の変更・新しいフォルダー / ファイルを、エクスプローラーと同じ <c>IFileOperation</c> (Vanara
/// <see cref="ShellFileOperations"/>) で行う。進捗・確認・競合のダイアログはシェル標準のものが出る (削除の確認だけはアプリが先に出す。<see cref="DeleteFlags"/>)。
/// <para>
/// すべて <see cref="ShellStaWorker"/> の STA スレッドで実行する (<c>IFileOperation</c> は STA を要求し、
/// 操作中はその呼び出しの中でダイアログのメッセージを汲む)。UI スレッドは塞がない。
/// 名前の変更・新規作成・削除は、帳簿 (<see cref="Gate"/>) に載せ、先に出した関わりの在る操作が終わるまで待つ (R08。設計書 5.5)。
/// 待ちが明けたら、名前の変更・新規作成は、その操作だけのスレッドで、削除は作業用スレッドで走る。移動と「元に戻す」の口は、帳簿を通さない。
/// </para>
/// <para>
/// 失敗 (<see cref="COMException"/>、利用者の中止など) は <see cref="AppLog.Warn"/> に記録して、戻り値のある操作は
/// <see langword="null"/> を返し、戻り値の無い操作は正常に完了する。シェルの操作の中の失敗は、シェルのダイアログが説明している。
/// 削除・名前の変更がシェルの操作を始める前に失敗したとき (項目を開けない) は、シェルは何も出していないので、それを結果で返す
/// (<see cref="ShellFailure.BeforeShell"/>。呼び出し元が知らせる。Task 5 F5)。
/// 引数の誤り (null など) だけは例外で返す。
/// </para>
/// </summary>
public sealed class ShellFileOps
{
    private const string Module = "ShellFileOps";

    /// <summary>
    /// 全部の操作の基本 (設計書 5.6): 途中のフォルダー作成は確認しない・保存した Web ページの <c>.html</c> と <c>_files</c> を別々の物として扱う
    /// (<c>FOF_NO_CONNECTED_ELEMENTS</c>。選んだ物だけを扱う)。エクスプローラーの「元に戻す」の記録 (<c>AddUndoRecord</c>) は、どこにも付けない
    /// (TND Finder が自分で記録する。利用者の決定 7)。<c>AllowUndo</c> は、ごみ箱へ送る削除だけ (<see cref="DeleteFlags"/>)。
    /// </summary>
    private const OperationFlags BaseFlags = OperationFlags.NoConfirmMkDir | OperationFlags.NoConnectedElements;

    /// <summary>名前の変更のフラグ。</summary>
    internal const OperationFlags RenameFlags = BaseFlags;

    /// <summary>
    /// 新しいフォルダー / ファイルのフラグ。RenameOnCollision はここだけ: コピー・移動・名前の変更は、シェルの競合ダイアログで利用者に選ばせる。
    /// 実測 (2026-11-09、Windows 11): IFileOperation.NewItem はこのフラグが無くても「alpha (2)」にする。意図を明示するために立てておく。
    /// </summary>
    internal const OperationFlags NewItemFlags = BaseFlags | OperationFlags.RenameOnCollision;

    private static volatile bool _quietForTests;

    /// <summary>
    /// テストだけが立てる (テストのアセンブリの読み込みの時に 1 回。製品のコードは立てない)。true の間、<c>IFileOperation</c> に渡す 1 か所
    /// (<see cref="QueueOnWorker"/>) で、全部の操作に窓を出さない 4 つのフラグ (<see cref="OperationFlags.NoUI"/> =
    /// <c>Silent | NoConfirmation | NoErrorUI | NoConfirmMkDir</c>) を足す。フラグを計算する関数 (<see cref="DeleteFlags"/> など) と
    /// <see cref="LastDeleteFlags"/> は製品のフラグのまま (テストが製品のフラグそのものを見られるように)。
    /// </summary>
    internal static bool QuietForTests
    {
        get => _quietForTests;
        set => _quietForTests = value;
    }

    private readonly IntPtr _ownerHwnd;
    private readonly AppLog _log;
    private readonly ShellStaWorker _worker;

    /// <param name="gate">終わっていない操作の帳簿 (R08。アプリに 1 つ)。null なら、このインスタンスだけの帳簿を作る。</param>
    public ShellFileOps(IntPtr ownerHwnd, AppLog log, ShellStaWorker worker, FileOpGate? gate = null)
    {
        _ownerHwnd = ownerHwnd;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        Gate = gate ?? new FileOpGate();
    }

    /// <summary>名前の変更・新規作成・見直しつきの削除が載る帳簿 (設計書 5.2・5.5)。</summary>
    public FileOpGate Gate { get; }

    /// <summary>
    /// 削除する。既定はごみ箱へ (元に戻せる)。<paramref name="permanent"/> のときは <c>FOF_ALLOWUNDO</c> を外す (完全に削除)。
    /// 削除の確認はアプリが先に出している (設計 5.12) ので、シェルの確認は出さない (<see cref="DeleteFlags"/>)。
    /// <paramref name="warnIfNotRecycled"/> は、アプリの確認が「ごみ箱へ移動」と表示したか (そのときだけ、送れなかった項目にシェルの完全削除の警告を出す)。
    /// 「完全に削除」と表示したときは <see langword="false"/> を渡す (利用者は完全な削除に同意済み。警告を足すと確認が 2 つになる)。
    /// 進捗・エラーのダイアログはシェルのまま。戻り値は、シェルの操作を始める前に失敗したか (<see cref="ShellFailure.BeforeShell"/>: 呼び出し元が知らせる。Task 5 F5)。
    /// </summary>
    public Task<ShellFailure> DeleteAsync(IReadOnlyList<string> paths, bool permanent = false, bool warnIfNotRecycled = true)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Interlocked.Increment(ref _deleteCalls);
        if (paths.Count == 0)
        {
            return Task.FromResult(ShellFailure.None);
        }

        var flags = DeleteFlags(permanent, warnIfNotRecycled);
        LastDeleteFlags = flags;
        if (DeleteOverrideForHarness is { } run)
        {
            // 確認用ハーネスだけ: シェルに渡さず、渡すはずだった引数を控えさせる (ごみ箱・ネットワークに触れずにフラグを確かめるため)。
            // 差し替えが投げたら、シェルの前 (項目を開く所) で投げたのと同じに扱う (RunAsync と同じ分け方)。帳簿は通る (設計書 5.5)
            return ThroughGateForHarness(FileOpKind.Delete, DeleteTouches(paths), null, () =>
            {
                try
                {
                    run(paths, flags);
                    return Task.FromResult(ShellFailure.None);
                }
                catch (Exception ex) when (IsExpectedFailure(ex) && !IsUserCancel(ex))
                {
                    _log.Warn(Module, $"delete に失敗しました: {Describe(paths)} ({Summarize(ex)})");
                    return Task.FromResult(ShellFailure.BeforeShell);
                }
            });
        }

        return DeleteCoreAsync(paths, flags);
    }

    private async Task<ShellFailure> DeleteCoreAsync(IReadOnlyList<string> paths, OperationFlags flags)
    {
        var route = new GateRoute(DeleteTouches(paths), null, OwnThread: false);
        var progress = new Progress();
        await RunAsync<object>("delete", Describe(paths), flags, op =>
        {
            var items = OpenAll(paths);
            try
            {
                op.QueueDeleteOperation(items);
                progress.Performing = true;
                op.PerformOperations();
                if (op.AnyOperationsAborted)
                {
                    ReportDeleteCancelled(paths);
                }

                return null;
            }
            finally
            {
                DisposeAll(items);
            }
        }, progress: progress, route: route).ConfigureAwait(false);
        return progress.FailedBeforeShell ? ShellFailure.BeforeShell : ShellFailure.None;
    }

    /// <summary>
    /// 見直しつきの削除 (Task 5 F1・修正 T1)。作業用スレッドの上で、前の仕事が終わったあと・削除を出す直前に、<paramref name="paths"/> を見直して
    /// <paramref name="seen"/> (押した時点の一覧の行の姿) と比べる (<see cref="ItemStat.ReadBatch"/> → <see cref="DeleteRecheck.Decide"/>)。
    /// 全部同じなら全部消す / 1 つでも違う・見に行けない・時間内に読めない → 何も消さない / 無くなっていた項目は外して残りを消す。
    /// フラグとシェルの扱いは <see cref="DeleteAsync"/> と同じ。確認用ハーネスの差し替え (<see cref="DeleteOverrideForHarness"/>) も、見直しのあと作業用スレッドの上で呼ぶ。
    /// </summary>
    public Task<ShellDeleteResult> DeleteCheckedAsync(IReadOnlyList<string> paths, IReadOnlyList<DeleteSeen> seen, bool permanent, bool warnIfNotRecycled,
        Action? onWaiting = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(seen);
        if (paths.Count != seen.Count)
        {
            throw new ArgumentException("控えの数が対象の数と違います", nameof(seen));
        }
        Interlocked.Increment(ref _deleteCalls);
        var flags = DeleteFlags(permanent, warnIfNotRecycled);
        LastDeleteFlags = flags;
        return paths.Count == 0
            ? Task.FromResult(new ShellDeleteResult(null, ShellFailure.None))
            : DeleteCheckedCoreAsync(paths, seen, flags, onWaiting);
    }

    private async Task<ShellDeleteResult> DeleteCheckedCoreAsync(IReadOnlyList<string> paths, IReadOnlyList<DeleteSeen> seen, OperationFlags flags, Action? onWaiting)
    {
        // 帳簿に載せて待ち、作業用スレッドに積む (見直しと差し替えは、今までどおり作業用スレッドの上。削除どうしの順は帳簿が決める。設計書 5.5)
        var route = new GateRoute(DeleteTouches(paths), onWaiting, OwnThread: false);
        var progress = new Progress();
        DeleteRecheckDecision? decision = null;
        UndoCapture? capture = null;
        string[]? harnessIssued = null;
        await RunAsync<object>("delete", Describe(paths), flags, op =>
        {
            // 控えの操作の前の読み (元の項目と前の親。上限つき) は、見直しの前に済ませる: 見直しから実行までの間を延ばさない (Codex 1 回目 F)。
            // 確認用ハーネスの差し替えでは読まない (記録の値を返さない。作り物のネットワークのパスに触れない)。
            // 完全削除 (AllowUndo が無い) でも読まない: 記録を作れないので使われない (直しの 2 回目 M)
            var before = DeleteOverrideForHarness is null && flags.HasFlag(OperationFlags.AllowUndo) ? UndoCapture.ForItems(paths, UndoReadersForTest) : null;
            if (before is not null)
            {
                before.Log = _log;
            }
            before?.ReadBeforeOperation();
            decision = DeleteRecheck.Decide(seen, ItemStat.ReadBatch(paths, RecheckOverrideForHarness, DeleteRecheck.TimeLimit));
            if (decision.Outcome != DeleteRecheckOutcome.Proceed)
            {
                return null;
            }
            var issue = decision.Keep.Select(i => paths[i]).ToArray();
            if (DeleteOverrideForHarness is { } run)
            {
                // 確認用ハーネスだけ: シェルに渡さず、渡すはずだった引数を控えさせる。投げたらシェルの前の失敗と同じ (RunAsync が分ける)。
                // 記録の値は返さない (Recycled は空、NotRecycled は 0)
                run(issue, flags);
                harnessIssued = issue;
                return null;
            }
            var items = OpenAll(issue);
            try
            {
                // 前の読みをしなかった (完全削除) ときは、控えの無い席だけを作る (成功の通知は NotRecycled に数える。今までと同じ)
                var notices = before?.Subset(decision.Keep) ?? UndoCapture.ForItems(issue, UndoReadersForTest);
                // 控えは、この通知の中で、ごみ箱の中の項目を読む (設計書 6.2。フォルダーは直下の名前も)。
                // 積んだ項目の通知だけを数える (フォルダーの完全削除では中の項目にも来る)
                op.PostDeleteItem += (_, e) => OnNotice("delete", notices, e, withSource: true);
                op.QueueDeleteOperation(items);
                capture = notices;
                progress.Performing = true;
                op.PerformOperations();
                if (op.AnyOperationsAborted)
                {
                    ReportDeleteCancelled(issue);
                }
                return null;
            }
            finally
            {
                DisposeAll(items);
            }
        }, progress: progress, route: route).ConfigureAwait(false);
        var failure = progress.FailedBeforeShell ? ShellFailure.BeforeShell : ShellFailure.None;
        if (harnessIssued is not null && UndoForHarness is { } attach)
        {
            // 確認用ハーネスだけ: 差し替えが「削除を出した」ときに、場面の架空の記録の値を付ける (UndoForHarness の説明)。
            // 場面が値を付けなかった分は「ごみ箱へ送れなかった」(NotRecycled) に数える (印「完全な削除」を作るため。0.3.0 Task 11)
            var attached = await attach("delete", harnessIssued).ConfigureAwait(false);
            return new ShellDeleteResult(decision, failure, attached, Math.Max(0, harnessIssued.Length - attached.Count));
        }
        if (capture is null)
        {
            return new ShellDeleteResult(decision, failure);
        }
        // 操作が途中で止まった・失敗したときも、通知を受けた (済んだ) 項目は返す (設計書 5.2)
        LastNoticeReadTime = capture.NoticeReadTime;
        LastPreReadTime = capture.PreReadTime;
        var (recycled, notRecycled) = capture.Recycled();
        return new ShellDeleteResult(decision, failure, recycled, notRecycled);
    }

    /// <summary>
    /// Delete を押した時点に、フォルダーを開いて読んだ更新日時を控えるための読み取り (修正 T1b。<see cref="ItemStat.ReadBatch"/>、見直しと同じ上限と取り消し)。
    /// 作業用スレッドには積まない (前の仕事を待たずに、確認を出す前に読む)。UI スレッドで呼ばない。
    /// </summary>
    public DeleteNow[] ReadAtPress(IReadOnlyList<string> paths) => ItemStat.ReadBatch(paths, RecheckOverrideForHarness, DeleteRecheck.TimeLimit);

    /// <summary>
    /// 確認用ハーネスだけが設定する: 見直しで 1 項目を読む処理の代わり (作業用スレッドから並べて呼ばれる。「見に行けなかった」「遅い」を作るため)。
    /// 製品のコードは設定しない (既定 null = <see cref="ItemStat.ReadForRecheck"/>)。
    /// </summary>
    internal Func<string, DeleteNow>? RecheckOverrideForHarness { get; set; }

    /// <summary>
    /// 1 回の操作の進み (Task 5 F5): 本体がシェルの操作 (<c>PerformOperations</c>) を始めたか。始める前に想定内の失敗で抜けたら <see cref="FailedBeforeShell"/>
    /// (シェルは何も出していない・何も変えていない)。始めたあとに想定内の失敗で抜けたら <see cref="FaultedAfterStart"/> (起きたかどうかは分からない。Codex 5 Z5)。
    /// </summary>
    private sealed class Progress
    {
        public volatile bool Performing;

        public volatile bool FailedBeforeShell;

        public volatile bool FaultedAfterStart;
    }

    private int _deleteCalls;

    /// <summary><see cref="DeleteAsync"/> が呼ばれた回数 (確認用: アプリの確認で「いいえ」なら増えない)。</summary>
    internal int DeleteCalls => Volatile.Read(ref _deleteCalls);

    /// <summary>最後の <see cref="DeleteAsync"/> がシェルに渡した (渡すはずだった) フラグ (確認用。まだ削除していなければ null)。</summary>
    internal OperationFlags? LastDeleteFlags { get; private set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 設定されていると <see cref="DeleteAsync"/> はシェルを呼ばず、対象とフラグをこれに渡すだけにする。
    /// 製品のコードは設定しない (既定 null = 何もしない)。
    /// </summary>
    internal Action<IReadOnlyList<string>, OperationFlags>? DeleteOverrideForHarness { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 設定されていると <see cref="RenameAsync"/> はシェルを呼ばず、対象と新しい名前をこれに渡し、戻り値 (変更後のフルパス、
    /// 失敗なら null) をそのまま返す (記録の値 <see cref="ShellRenameResult.Undo"/> は null)。ハーネスはシェルの名前の変更を使わない
    /// (0.2.x では <c>AddUndoRecord</c> で利用者のエクスプローラーの「元に戻す」の記録に入った。0.3.0 でフラグは外したが、利用者の環境に触れない決まりは同じ)。
    /// 製品のコードは設定しない (既定 null = シェル)。
    /// </summary>
    internal Func<string, string, string?>? RenameOverrideForHarness { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する。製品のコードは設定しない (既定 null)。設定されていると <see cref="RenameReportingAsync"/> は、名前の決まりの確かめのあと、
    /// シェルを呼ばずに、対象と新しい名前をこれに渡し、戻り値をそのまま返す (<see cref="RenameOverrideForHarness"/> より先に見る。<see cref="UndoForHarness"/> は付けない)。
    /// 場面が、<see cref="ShellRenameResult.FaultedAfterStart"/> などを立てた結果を作るため (Codex 5 Z5)。差し替えが投げた例外は、そのまま呼び出し元へ出る。
    /// </summary>
    internal Func<string, string, ShellRenameResult>? RenameResultOverrideForHarness { get; set; }

    /// <summary>
    /// 削除を利用者が取りやめた記録 (INFO 1 行。シェルの中止と、アプリの確認で「キャンセル」を選んだときで同じモジュール・同じ文言・伏せたパス)。
    /// </summary>
    public void ReportDeleteCancelled(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count > 0)
        {
            _log.Info(Module, $"delete は中止されました: {Describe(paths)}");
        }
    }

    /// <summary>
    /// 削除のフラグ。常に <c>FOF_NOCONFIRMATION</c> (確認はアプリが出す) と基本のフラグ (<see cref="BaseFlags"/>)。
    /// <list type="bullet">
    /// <item>Shift+Delete (<paramref name="permanent"/>): <c>FOF_ALLOWUNDO</c> を外す。警告も付けない。</item>
    /// <item>「ごみ箱へ移動」と表示した Delete (<paramref name="warnIfNotRecycled"/>): <c>FOF_ALLOWUNDO</c> と、送れなかったとき
    /// (アプリの見分けが外れた・大きすぎてごみ箱に入らない) にシェルが完全削除の警告を出す <c>FOF_WANTNUKEWARNING</c>。</item>
    /// <item>「完全に削除」と表示した Delete (見分けが「送れない」): <c>FOF_ALLOWUNDO</c> だけ (送れれば送る、送れなければ消す。
    /// 利用者は完全な削除に同意済みなので警告を足さない。足すと <c>FOF_WANTNUKEWARNING</c> が <c>FOF_NOCONFIRMATION</c> を一部打ち消し、
    /// シェルの白い警告が 2 つ目の確認として出る)。</item>
    /// </list>
    /// </summary>
    internal static OperationFlags DeleteFlags(bool permanent, bool warnIfNotRecycled) =>
        permanent
            ? BaseFlags | OperationFlags.NoConfirmation
            : warnIfNotRecycled
                ? BaseFlags | OperationFlags.AllowUndo | OperationFlags.NoConfirmation | OperationFlags.WantNukeWarning
                : BaseFlags | OperationFlags.AllowUndo | OperationFlags.NoConfirmation;

    /// <summary>最後の名前の変更・新規作成・見直しつきの削除で、通知の中の控えの読み取りに使った時間の合計 (計測用。<see cref="UndoCapture.NoticeReadTime"/>)。</summary>
    internal TimeSpan LastNoticeReadTime { get; private set; }

    /// <summary>名前を変える。変更後のフルパス (シェルが報告したもの) を返す。中止・失敗のときは <see langword="null"/>。</summary>
    public Task<string?> RenameAsync(string path, string newName) =>
        // 引数の誤りは今までどおりその場で投げる (RenameReportingAsync が呼び出しの中で確かめる)
        PathOfRename(RenameReportingAsync(path, newName));

    private static async Task<string?> PathOfRename(Task<ShellRenameResult> task) => (await task.ConfigureAwait(false)).Path;

    /// <summary>
    /// <see cref="RenameAsync"/> と同じ操作で、シェルの操作を始める前に失敗したか (<see cref="ShellFailure.BeforeShell"/>: 項目を開けない・COM の例外。
    /// シェルは何も出していないので呼び出し元が知らせる。Task 5 F5) も返す。
    /// 使えない名前 (<see cref="ItemNameRules"/>) は、作成と同じく呼び出しそのものから <see cref="ArgumentException"/> (シェルには触れない)。
    /// シェルの名前の変更は、「:」「/」「\」を含む名前を受け取ると戻ってこない (0.2.5 の試用、2026-11-20。進行状況の窓が 0% のまま止まった)。
    /// 呼び出し元は、先に同じ規則で確かめて利用者に理由を見せる (ここは、どの経路から来ても止まらないための最後の守り)。
    /// </summary>
    public Task<ShellRenameResult> RenameReportingAsync(string path, string newName, Action? onWaiting = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        if (ItemNameRules.Validate(newName) is { } reason)
        {
            throw new ArgumentException(reason, nameof(newName));
        }
        if (RenameResultOverrideForHarness is { } runResult)
        {
            // 確認用ハーネスだけ: シェルに渡さず、差し替えが返した結果をそのまま返す (RenameResultOverrideForHarness の説明)。帳簿は通る (設計書 5.5)
            return ThroughGateForHarness(FileOpKind.Rename, RenameTouches(path, newName), onWaiting, () => Task.FromResult(runResult(path, newName)));
        }
        if (RenameOverrideForHarness is { } run)
        {
            // 確認用ハーネスだけ: シェルに渡さない (RenameOverrideForHarness の説明)。
            // 差し替えが投げたら、シェルの前 (項目を開く所) で投げたのと同じに扱う。
            // 差し替えを通ったときは記録の値を返さない (ハーネスは Task 9 の差し替えで記録を作る)
            return ThroughGateForHarness(FileOpKind.Rename, RenameTouches(path, newName), onWaiting, () =>
            {
                try
                {
                    var renamedPath = run(path, newName);
                    var renamed = new ShellRenameResult(renamedPath, ShellFailure.None, renamedPath is null ? ShellOpOutcome.Failed : ShellOpOutcome.Done);
                    return renamedPath is not null && UndoForHarness is { } attach
                        ? WithHarnessUndo(renamed, attach("rename", new[] { renamedPath }))
                        : Task.FromResult(renamed);
                }
                catch (Exception ex) when (IsExpectedFailure(ex) && !IsUserCancel(ex))
                {
                    _log.Warn(Module, $"rename に失敗しました: {PathRedactor.Tail(path)} ({Summarize(ex)})");
                    return Task.FromResult(new ShellRenameResult(null, ShellFailure.BeforeShell, ShellOpOutcome.Failed));
                }
            });
        }

        return RenameCoreAsync(path, newName, onWaiting);
    }

    private async Task<ShellRenameResult> RenameCoreAsync(string path, string newName, Action? onWaiting)
    {
        // 帳簿に載せて待ち、その操作だけのスレッドで走らせる (設計書 5.5)
        var route = new GateRoute(RenameTouches(path, newName), onWaiting, OwnThread: true);
        var progress = new Progress();
        var capture = UndoCapture.ForItems(new[] { path }, UndoReadersForTest);
        capture.Log = _log;
        var renamed = await RunAsync("rename", PathRedactor.Tail(path), RenameFlags, op =>
        {
            var trail = new NoticeTrail();
            // 控えは、この通知の中で読む (設計書 6.2)。積んだ元の項目の通知だけを使う
            op.PostRenameItem += (_, e) => OnNotice("rename", capture, e, withSource: true, trail);

            using var item = new ShellItem(path);
            op.QueueRenameOperation(item, newName);
            capture.ReadBeforeOperation();
            progress.Performing = true;
            op.PerformOperations();
            AfterPerformForTest?.Invoke("rename");
            return Settle(op, "rename", PathRedactor.Tail(path), trail);
        }, cancelled: ShellOpResult.Cancelled, failed: ShellOpResult.Failed, progress: progress, route: route).ConfigureAwait(false);
        LastNoticeReadTime = capture.NoticeReadTime;
        LastPreReadTime = capture.PreReadTime;
        return RenameResultOf(renamed, progress.FailedBeforeShell ? ShellFailure.BeforeShell : ShellFailure.None, capture)
            with { FaultedAfterStart = progress.FaultedAfterStart };
    }

    /// <summary>
    /// テストだけが設定する: 名前の変更・新規作成で、シェルの操作 (<c>PerformOperations</c>) の直後、結果を決める (<see cref="Settle"/>) 前に、作業用スレッドの上で呼ばれる
    /// (引数は操作の名前 "rename" / "new-folder" / "new-file")。投げさせて、操作を始めたあとの想定内の失敗を作る (Codex 5 Z5)。製品のコードは設定しない。
    /// </summary>
    internal Action<string>? AfterPerformForTest { get; set; }

    /// <summary>
    /// 名前の変更の結果を組む。<c>Path</c> と <c>Outcome</c> は全体の結果から (<c>Path</c> が null でないのは <c>Done</c> のときだけ)。
    /// 全体が中止・失敗でも、受け取った成功の通知から作れた控えは返す (起きた変更の控え。Codex 1 回目 H)。
    /// </summary>
    internal static ShellRenameResult RenameResultOf(ShellOpResult? settled, ShellFailure failure, UndoCapture capture)
    {
        var s = settled ?? ShellOpResult.Failed;
        return new ShellRenameResult(s.Path, failure, s.Outcome, UndoFor(s, capture));
    }

    /// <summary>
    /// 名前の変更・新規作成の、操作の結果を決める値 (<see cref="Settle"/> に渡す HRESULT と結果のパス)。0.2.7 までと同じ決め方 (直しの 2 回目 L):
    /// その操作に来た通知ごとに、成否を書き、成功なら結果のパスも書く (控えの席に受け取られたかどうかに関係なく)。
    /// 控えの突き合わせ (<see cref="UndoCapture"/>) は、<c>Undo</c> だけを決める。
    /// </summary>
    internal sealed class NoticeTrail
    {
        public int HResult { get; private set; }

        public string? Result { get; private set; }

        public void Take(int hresult, string? result)
        {
            HResult = hresult;
            if (hresult >= 0)
            {
                Result = result;
            }
        }
    }

    /// <summary>通知 1 つ分: 操作の結果の値を控え (<paramref name="trail"/>。どの通知でも)、控えの席に渡す (受け取るかは席が決める)。</summary>
    internal static UndoCapture.Slot? TakeNotice(NoticeTrail? trail, UndoCapture capture, string? source, int hresult, string? result)
    {
        trail?.Take(hresult, result);
        return capture.OnPost(source, hresult, result);
    }

    /// <summary>操作の結果 (<see cref="Classify"/>。<c>Path</c> は <see cref="ShellOpOutcome.Done"/> のときだけ)。ログは書かない。</summary>
    internal static ShellOpResult SettledOf(NoticeTrail trail, bool anyAborted)
    {
        var outcome = Classify(trail.HResult, anyAborted, trail.Result is not null);
        return outcome switch
        {
            ShellOpOutcome.Cancelled => ShellOpResult.Cancelled,
            ShellOpOutcome.Failed => ShellOpResult.Failed,
            ShellOpOutcome.Unconfirmed => new ShellOpResult(ShellOpOutcome.Unconfirmed, null),
            _ => new ShellOpResult(ShellOpOutcome.Done, trail.Result),
        };
    }

    /// <summary>
    /// 名前の変更・新規作成の控え: 席が受け取った通知からだけ作る。返す <c>Path</c> が在って、控えの <c>After</c> と一字一句同じパス (末尾の区切りは見ない)
    /// でなければ null (控えと返すパスが別の項目を指さないように。Codex の指摘 10。大文字と小文字だけの違いも、区別するフォルダーでは別の物。Codex 2 回目 N6)。
    /// <c>Path</c> が null (全体が <c>Done</c> でない) なら比べずに返す (直し H)。
    /// </summary>
    internal static UndoItem? UndoFor(ShellOpResult settled, UndoCapture capture) =>
        capture.ItemAt(0) is { } undo
        && (settled.Path is null || string.Equals(undo.After.TrimEnd('\\', '/'), settled.Path.TrimEnd('\\', '/'), StringComparison.Ordinal))
            ? undo
            : null;

    /// <summary>
    /// 名前の変更・新規作成・削除の通知の中身 (Codex 1 回目 J)。全体を包み、例外は外へ出さない (WARN を書き、その項目を「控えなし」にする。フルパスは書かない)。
    /// 結果のパスは、成功の通知のときだけ受け取る。項目の解放は、1 つが投げても残りを解放する (<see cref="DisposeItems"/>)。包み方は <see cref="GuardNotice"/>。
    /// </summary>
    private void OnNotice(string what, UndoCapture capture, ShellFileOpEventArgs e, bool withSource, NoticeTrail? trail = null)
    {
        UndoCapture.Slot? slot = null;
        GuardNotice(e, () =>
        {
            var hr = (int)e.Result;
            var source = withSource ? ParsingNameOf(e.SourceItem) : null;
            var result = hr >= 0 ? ParsingNameOf(e.DestItem) : null;
            slot = TakeNotice(trail, capture, source, hr, result);
            NoticeProbeForTest?.Invoke(what);
        }, ex =>
        {
            _log.Warn(Module, $"{what} の通知の処理に失敗しました。この項目は元に戻せません ({Summarize(ex)})");
            UndoCapture.MarkUnstamped(slot);
        });
    }

    /// <summary>
    /// シェルの <c>Post…Item</c> の通知の処理の包み方 (Codex 1 回目 J。この クラスの 3 つの通知と、戻す操作の通知 <c>ShellUndo</c> が使う):
    /// <paramref name="body"/> の全体を包み、出た例外は外へ出さずに <paramref name="onFailure"/> へ渡す (ログと、その項目の倒し方は呼ぶ側が決める)。
    /// どの戻り方でも、イベント引数の項目を 1 つずつ解放する (<see cref="DisposeItems"/>)。
    /// </summary>
    internal static void GuardNotice(ShellFileOpEventArgs e, Action body, Action<Exception> onFailure)
    {
        try
        {
            body();
        }
#pragma warning disable CA1031 // シェルの操作の途中で、通知の処理を切らない
        catch (Exception ex)
        {
            onFailure(ex);
        }
#pragma warning restore CA1031
        finally
        {
            DisposeItems(e);
        }
    }

    /// <summary>テストだけが設定する: 控えの読み取りの口 (既定 null = <see cref="UndoCapture.Readers.Default"/>)。</summary>
    internal UndoCapture.Readers? UndoReadersForTest { get; set; }

    /// <summary>テストだけが設定する: 通知の処理の中 (控えを取ったあと) で呼ばれる (投げさせて、通知の外へ例外が出ないことを確かめるため)。</summary>
    internal Action<string>? NoticeProbeForTest { get; set; }

    /// <summary>最後の名前の変更・見直しつきの削除で、操作の前の読み取り (元の項目と前の親) に使った時間 (計測用。<see cref="UndoCapture.PreReadTime"/>)。</summary>
    internal TimeSpan LastPreReadTime { get; private set; }

    /// <summary>
    /// <paramref name="parentDir"/> にフォルダーを作る。同じ名前が在るときは「新しいフォルダー (2)」の規則でシェルが名前を決める。
    /// 作られたフォルダーのフルパスを返す。中止・失敗のときは <see langword="null"/>。
    /// </summary>
    public Task<string?> NewFolderAsync(string parentDir, string name) =>
        PathOf(NewItemAsync("new-folder", parentDir, name, FileAttributes.Directory));

    /// <summary>
    /// <paramref name="parentDir"/> に空のファイルを作る (<c>IFileOperation.NewItem</c>、<c>FILE_ATTRIBUTE_NORMAL</c>、テンプレート無し)。
    /// 同じ名前が在るときは「memo (2).txt」の規則でシェルが名前を決める。作られたファイルのフルパスを返す。中止・失敗のときは <see langword="null"/>。
    /// </summary>
    public Task<string?> NewFileAsync(string parentDir, string name) =>
        PathOf(NewItemAsync("new-file", parentDir, name, FileAttributes.Normal));

    /// <summary>
    /// <see cref="NewFolderAsync"/> / <see cref="NewFileAsync"/> と同じ操作で、中止と失敗を分けて返す (「+」の Popup: 中止なら何も言わない)。
    /// 使えない名前は呼び出しそのものから <see cref="ArgumentException"/>。
    /// </summary>
    public Task<ShellOpResult> CreateAsync(string parentDir, string name, bool folder, Action? onWaiting = null) =>
        CreateOverrideForHarness is { } run
            // 確認用ハーネスだけ: シェルに渡さない (「+」の小窓の確定の経路を、シェルの新規作成の記録に入れずに通す。feedback-3 H10)。帳簿は通る (設計書 5.5)
            ? ThroughGateForHarness(FileOpKind.Create, CreateTouches(parentDir, name), onWaiting, () => CreatedForHarness(run(parentDir, name, folder)))
            : folder
                ? NewItemAsync("new-folder", parentDir, name, FileAttributes.Directory, onWaiting)
                : NewItemAsync("new-file", parentDir, name, FileAttributes.Normal, onWaiting);

    /// <summary>
    /// 確認用ハーネスだけが設定する: 設定されていると <see cref="CreateAsync"/> はシェルを呼ばず、親フォルダー・名前・フォルダーかをこれに渡し、戻り値をそのまま返す
    /// (<see cref="RenameOverrideForHarness"/> と同じ形)。製品のコードは設定しない (既定 null = シェル)。
    /// </summary>
    internal Func<string, string, bool, ShellOpResult>? CreateOverrideForHarness { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する (Task 9 の場面 undo): 名前の変更・新規作成・見直しつきの削除の差し替え (<see cref="RenameOverrideForHarness"/>・
    /// <see cref="CreateOverrideForHarness"/>・<see cref="DeleteOverrideForHarness"/>) を通った結果に付ける、架空の記録の値。
    /// 引数は操作 ("rename" / "create" / "delete") と、結果のパス (名前の変更・新規作成は変更後・作ったパス 1 つ、削除はシェルへ渡すはずだった対象)。
    /// 返す並びの先頭が名前の変更・新規作成の <c>Undo</c>、並び全体が削除の <c>Recycled</c> になる (削除で、対象より少なく返した分は <c>NotRecycled</c> に数える)。
    /// 返すタスクを場面が止めておけば、操作がまだ終わっていない間を作れる (差し替えそのものは UI スレッド・作業用スレッドで同期に呼ばれるので、止められない)。
    /// 差し替えが結果のパスを返さなかった・削除を出さなかったときは呼ばない。製品のコードは設定しない (既定 null = 記録の値を付けない。今までと同じ)。
    /// </summary>
    internal Func<string, IReadOnlyList<string>, Task<IReadOnlyList<UndoItem>>>? UndoForHarness { get; set; }

    private Task<ShellOpResult> CreatedForHarness(ShellOpResult created) =>
        created.Path is { } path && UndoForHarness is { } attach
            ? WithHarnessUndo(created, attach("create", new[] { path }))
            : Task.FromResult(created);

    private static async Task<ShellRenameResult> WithHarnessUndo(ShellRenameResult renamed, Task<IReadOnlyList<UndoItem>> items) =>
        renamed with { Undo = (await items.ConfigureAwait(false)).FirstOrDefault() };

    private static async Task<ShellOpResult> WithHarnessUndo(ShellOpResult created, Task<IReadOnlyList<UndoItem>> items) =>
        created with { Undo = (await items.ConfigureAwait(false)).FirstOrDefault() };

    private static async Task<string?> PathOf(Task<ShellOpResult> task) => (await task.ConfigureAwait(false)).Path;

    /// <summary>
    /// 新しいフォルダー / ファイルの共通部分。名前は <see cref="ItemNameRules"/> で先に確かめ、使えなければ <see cref="ArgumentException"/>
    /// (ワーカーに積む前なので、シェルには触れない)。
    /// </summary>
    private Task<ShellOpResult> NewItemAsync(string what, string parentDir, string name, FileAttributes attributes, Action? onWaiting = null)
    {
        ArgumentNullException.ThrowIfNull(parentDir);
        if (ItemNameRules.Validate(name) is { } reason)
        {
            throw new ArgumentException(reason, nameof(name));
        }

        // 元の項目は無い: 結果が求めた親の直下で、求めた種類の通知だけが席を使う (設計書 5.2、Codex 1 回目 I)
        var capture = UndoCapture.ForNew(parentDir, attributes.HasFlag(FileAttributes.Directory), UndoReadersForTest);
        var progress = new Progress();
        // 競合のときの名前の付け方は NewItemFlags の説明
        return WithFaultedAfterStart(WithUndo(RunAsync(what, PathRedactor.Tail(parentDir), NewItemFlags, op =>
        {
            var trail = new NoticeTrail();
            // 控えは、この通知の中で読む (フォルダーは直下の名前も。設計書 6.2)
            op.PostNewItem += (_, e) => OnNotice(what, capture, e, withSource: false, trail);

            using var folder = new ShellFolder(parentDir);
            op.QueueNewItemOperation(folder, name, attributes);
            progress.Performing = true;
            op.PerformOperations();
            AfterPerformForTest?.Invoke(what);
            LastNoticeReadTime = capture.NoticeReadTime;
            return Settle(op, what, PathRedactor.Tail(parentDir), trail);
        }, cancelled: ShellOpResult.Cancelled, failed: ShellOpResult.Failed, progress: progress,
            // 帳簿に載せて待ち、その操作だけのスレッドで走らせる (設計書 5.5)
            route: new GateRoute(CreateTouches(parentDir, name), onWaiting, OwnThread: true)), capture), progress);
    }

    /// <summary>全体が中止・失敗でも、受け取った成功の通知から作れた控えは返す (起きた変更の控え。Codex 1 回目 H)。</summary>
    internal static async Task<ShellOpResult> WithUndo(Task<ShellOpResult?> task, UndoCapture capture)
    {
        var settled = await task.ConfigureAwait(false) ?? ShellOpResult.Failed;
        return UndoFor(settled, capture) is { } undo ? settled with { Undo = undo } : settled;
    }

    /// <summary>新規作成の結果 (<see cref="WithUndo"/> のあと) に、シェルの操作を始めたあとの想定内の失敗か (<see cref="ShellOpResult.FaultedAfterStart"/>) を足す (Codex 5 Z5)。</summary>
    private static async Task<ShellOpResult> WithFaultedAfterStart(Task<ShellOpResult> task, Progress progress)
    {
        var result = await task.ConfigureAwait(false);
        return progress.FaultedAfterStart ? result with { FaultedAfterStart = true } : result;
    }

    /// <summary>
    /// STA ワーカーで <see cref="ShellFileOperations"/> を作って <paramref name="body"/> を実行する。
    /// 想定内の失敗は記録して <paramref name="failed"/> (既定 <see langword="null"/>) に、利用者の中止は <paramref name="cancelled"/> に落とす
    /// (呼び出し元の UI へ例外を出さない)。
    /// </summary>
    private Task<T?> RunAsync<T>(string what, string redactedTarget, OperationFlags flags, Func<ShellFileOperations, T?> body,
        T? cancelled = null, T? failed = null, Progress? progress = null, GateRoute? route = null)
        where T : class
    {
        // 種類ごとに「積んだ・走っている・始まる前に取り消した」を数える (終了時の待ちと WARN。Task 5 F7)。
        // 帳簿を通る操作も、載せた時 (ここ。同期) から、走り始めるか取り消すまでが「積んだ」(設計書 5.5。0 に見える間を作らない)
        var kind = (int)KindOf(what);
        Interlocked.Increment(ref _queuedByKind[kind]);
        try
        {
            if (route is not null)
            {
                // 載せる (同期。出した順に並ぶ)。門が閉じていれば、onCancelled がその場で 1 回数える
                var entry = EnterGate((FileOpKind)kind, route.Touches, route.OnWaiting, () => CountCancelled(kind));
                return RunGatedAsync(entry, route.OwnThread, what, redactedTarget, flags, body, cancelled, failed, progress, kind);
            }
            return QueueOnWorker(_worker, what, redactedTarget, flags, body, cancelled, failed, progress, kind);
        }
        catch
        {
            // 積めずに同期で投げた (作業用スレッドが終わったあと): 積んだと数えたままにしない (最終レビュー B の FB7)。例外はそのまま上へ
            Interlocked.Decrement(ref _queuedByKind[kind]);
            throw;
        }
    }

    /// <summary>帳簿を通る操作の、触る場所と知らせの受け口と、走らせるスレッド (true = その操作だけのスレッド。名前の変更・新規作成。false = 作業用スレッド。削除)。</summary>
    private sealed record GateRoute(IReadOnlyList<FileOpTouch> Touches, Action? OnWaiting, bool OwnThread);

    /// <summary>始まる前に取り消した (帳簿の門が閉じた・渡せなかった): 「積んだ」を減らし、「取り消した」を増やす。1 つの操作で 1 回だけ呼ぶ。</summary>
    private void CountCancelled(int kind)
    {
        Interlocked.Decrement(ref _queuedByKind[kind]);
        Interlocked.Increment(ref _cancelledByKind[kind]);
    }

    /// <summary>
    /// 帳簿に載せ、待つ知らせの受け口を付ける。知らせは、呼んだ時の同期コンテキストへ投げるだけで、届くのを待たない (無ければ、その場で呼ぶ。設計書 5.2 の決まり)。
    /// </summary>
    private FileOpGate.Entry EnterGate(FileOpKind kind, IReadOnlyList<FileOpTouch> touches, Action? onWaiting, Action? onCancelled)
    {
        var entry = Gate.Enter(kind, touches, onCancelled);
        if (onWaiting is not null)
        {
            var context = SynchronizationContext.Current;
            entry.OnWaiting(context is null ? onWaiting : () => context.Post(_ => onWaiting(), null));
        }
        return entry;
    }

    /// <summary>
    /// 帳簿で待ち、明けたら走らせるスレッドに渡し、本体が終わったら外す (設計書 5.2 の表、5.5)。数えは 1 つの操作で 1 回だけ動かす:
    /// 門が閉じた (待っている間でも、待ちが明けて渡す前でも) = 帳簿の onCancelled が数えた。帳簿の中の想定外の失敗 = ここで数える。
    /// 渡した = スレッドの onStarted / onSkipped が数える。
    /// 続きは呼んだスレッド (UI) へ戻さない。その操作だけのスレッドは、本体が終わったあとの続き (スレッドプールの上) で終える。
    /// </summary>
    private async Task<T?> RunGatedAsync<T>(FileOpGate.Entry entry, bool ownThread, string what, string redactedTarget, OperationFlags flags,
        Func<ShellFileOperations, T?> body, T? cancelled, T? failed, Progress? progress, int kind)
        where T : class
    {
        ShellStaWorker? own = null;
        try
        {
            try
            {
                await entry.Ready.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 帳簿の中の想定外の失敗 (この操作は走らせない): 始まる前に取り消したと 1 回数える。門が閉じた取り消しは、onCancelled が数えた
                CountCancelled(kind);
                throw;
            }

            Task<T?>? work = null;
            bool dispatched;
            try
            {
                // 帳簿の鍵の中: スレッドを作って積む所まで (待たない・UI に触らない)
                dispatched = entry.TryDispatch(() =>
                {
                    own = ownThread ? new ShellStaWorker() : null;
                    work = QueueOnWorker(own ?? _worker, what, redactedTarget, flags, body, cancelled, failed, progress, kind);
                    return own;
                });
            }
            catch
            {
                // 積めずに投げた (作業用スレッドが終わったあと): 積んだと数えたままにしない (最終レビュー B の FB7 と同じ)
                Interlocked.Decrement(ref _queuedByKind[kind]);
                throw;
            }
            if (!dispatched)
            {
                // 明けたあと、渡す前に門が閉じた: 取り消しは、Close が onCancelled で数えて在る (ここでは数えない。外部の点検 (実装) の B4)
                throw new OperationCanceledException();
            }
            return await work!.ConfigureAwait(false);
        }
        finally
        {
            entry.Dispose();
            own?.Dispose();
        }
    }

    /// <summary>
    /// 確認用ハーネスの差し替えを通る道 (設計書 5.5): 帳簿に載せる → 待つ → 呼んだ時の同期コンテキストへ戻って差し替えを呼ぶ → 外す。
    /// 種類ごとの数えは動かさない (差し替えは、今までも数えていない)。
    /// </summary>
    private Task<T> ThroughGateForHarness<T>(FileOpKind kind, IReadOnlyList<FileOpTouch> touches, Action? onWaiting, Func<Task<T>> run) =>
        HarnessAfterGateAsync(EnterGate(kind, touches, onWaiting, onCancelled: null), run);

    private static async Task<T> HarnessAfterGateAsync<T>(FileOpGate.Entry entry, Func<Task<T>> run)
    {
        try
        {
            // 確認用ハーネスだけの道: ConfigureAwait(false) を付けない (場面の差し替えは、UI の物に触ることが在る)
            await entry.Ready;
            // 製品の道と同じ門を通る: 待ちが明けたあとに門が閉じていたら、差し替えを呼ばない (外部の点検 (実装) の B7)
            if (!entry.TryDispatch(() => null))
            {
                throw new OperationCanceledException();
            }
            return await run().ConfigureAwait(false);
        }
        finally
        {
            entry.Dispose();
        }
    }

    private static IReadOnlyList<FileOpTouch> RenameTouches(string path, string newName)
    {
        var item = FileOpTouch.Of(path);
        return new[] { item, new FileOpTouch(item.Parent, newName, Created: true) };
    }

    private static IReadOnlyList<FileOpTouch> CreateTouches(string parentDir, string name) => new[] { new FileOpTouch(parentDir, name, Created: true) };

    private static IReadOnlyList<FileOpTouch> DeleteTouches(IReadOnlyList<string> paths) => 
        // null の項目は「分からない」で載せる (引数の誤りは、今までどおり作業用スレッドの上の OpenAll が投げる)
        paths.Select(p => FileOpTouch.Of(p ?? string.Empty)).ToArray();

    /// <summary>
    /// 戻す操作 (<see cref="ShellUndo"/>) が、自分の <c>IFileOperation</c> を、このクラスと同じ走らせ方 (持ち主の窓、<see cref="QuietForTests"/> のフラグ、
    /// 例外の分け方とログ、種類 <see cref="FileOpKind.Undo"/> の数え) で、このインスタンスのスレッドの上で走らせる口 (Task 7。走らせ方を 2 つにしない)。
    /// 想定内の例外が <paramref name="body"/> から出たら null (中止・失敗。ログは書いてある)。
    /// </summary>
    internal Task<T?> RunUndoAsync<T>(string redactedTarget, OperationFlags flags, Func<ShellFileOperations, T?> body)
        where T : class =>
        RunAsync("undo", redactedTarget, flags, body);

    /// <summary>
    /// 自前の貼り付けの移動 (<see cref="ShellTransfer"/>) が、自分の <c>IFileOperation</c> を、<see cref="RunUndoAsync"/> と同じ走らせ方 (持ち主の窓、
    /// <see cref="QuietForTests"/> のフラグ、例外の分け方とログ) で、このインスタンスのスレッドの上で走らせる口 (Task 13。走らせ方を 2 つにしない)。
    /// 種類 <see cref="FileOpKind.Move"/> で数える。想定内の例外が <paramref name="body"/> から出たら null (ログは書いてある)。
    /// </summary>
    internal Task<T?> RunMoveAsync<T>(string redactedTarget, OperationFlags flags, Func<ShellFileOperations, T?> body)
        where T : class =>
        RunAsync("move", redactedTarget, flags, body);

    private Task<T?> QueueOnWorker<T>(ShellStaWorker worker, string what, string redactedTarget, OperationFlags flags, Func<ShellFileOperations, T?> body,
        T? cancelled, T? failed, Progress? progress, int kind)
        where T : class
    {
        return worker.RunAsync(() =>
        {
            try
            {
                using var op = new ShellFileOperations(new HWND(_ownerHwnd)) { Options = QuietForTests ? flags | OperationFlags.NoUI : flags };
                return body(op);
            }
            catch (Exception ex) when (IsUserCancel(ex))
            {
                // 確認ダイアログで「いいえ」/ キャンセル: 失敗ではない。利用者への案内もしない。
                _log.Info(Module, $"{what} は中止されました: {redactedTarget}");
                return cancelled;
            }
            catch (Exception ex) when (IsExpectedFailure(ex))
            {
                _log.Warn(Module, $"{what} に失敗しました: {redactedTarget} ({Summarize(ex)})");
                if (progress is { Performing: false })
                {
                    // シェルの操作を始める前 (項目を開けない・COM の例外): シェルは何も出していない (Task 5 F5)
                    progress.FailedBeforeShell = true;
                }
                else if (progress is not null)
                {
                    // シェルの操作を始めたあと: 起きたかどうかは分からない (Codex 5 Z5。呼び出し元が、記録の席を捨てずに印にするため)
                    progress.FaultedAfterStart = true;
                }
                return failed;
            }
            finally
            {
                Interlocked.Decrement(ref _runningByKind[kind]);
            }
        },
        onStarted: () =>
        {
            // 走っている数を先に増やし、そのあとで積んだ数を減らす (間に読んでも 0 に見えない。一瞬、両方に数わるだけ。Codex 3a Q10)
            Interlocked.Increment(ref _runningByKind[kind]);
            Interlocked.Decrement(ref _queuedByKind[kind]);
        },
        onSkipped: () =>
        {
            Interlocked.Decrement(ref _queuedByKind[kind]);
            Interlocked.Increment(ref _cancelledByKind[kind]);
        });
    }

    private static readonly int KindCount = Enum.GetValues<FileOpKind>().Length;
    private readonly int[] _queuedByKind = new int[KindCount];
    private readonly int[] _runningByKind = new int[KindCount];
    private readonly int[] _cancelledByKind = new int[KindCount];

    private static FileOpKind KindOf(string what) => what switch
    {
        "delete" => FileOpKind.Delete,
        "rename" => FileOpKind.Rename,
        "copy" => FileOpKind.Copy,
        "move" => FileOpKind.Move,
        "undo" => FileOpKind.Undo,
        _ => FileOpKind.Create,
    };

    /// <summary>この種類の操作が、積まれているか走っているか (どのスレッドから読んでもよい)。</summary>
    public bool InFlight(FileOpKind kind) =>
        Volatile.Read(ref _queuedByKind[(int)kind]) + Volatile.Read(ref _runningByKind[(int)kind]) > 0;

    /// <summary>走っている操作があるか (どれもファイルを変える操作)。</summary>
    public bool AnyRunning => Enumerable.Range(0, KindCount).Any(k => Volatile.Read(ref _runningByKind[k]) > 0);

    /// <summary>種類ごとの、走っている数と、終了時に始まる前に取り消した数 (<see cref="FileOpsExit.Warning"/> に渡す)。</summary>
    public IReadOnlyList<FileOpCount> Counts() =>
        Enum.GetValues<FileOpKind>()
            .Select(k => new FileOpCount(k, Volatile.Read(ref _runningByKind[(int)k]), Volatile.Read(ref _cancelledByKind[(int)k])))
            .ToArray();

    /// <summary>
    /// <paramref name="kind"/> の操作が積まれてもいない・走ってもいなくなるまで、<paramref name="timeout"/> まで待つ (終了時の名前の変更の待ち。Task 5 F7)。
    /// 窓を閉じたあとの UI スレッドから呼ぶ (待つ間は 50 ms ずつ眠るだけ。作業用スレッドは止めない)。終わっていたら true。
    /// </summary>
    public bool WaitUntilIdle(FileOpKind kind, TimeSpan timeout)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (InFlight(kind))
        {
            if (watch.Elapsed >= timeout)
            {
                return false;
            }
            Thread.Sleep(50);
        }
        return true;
    }

    /// <summary>イベントで受けた結果と「中止されたか」を合わせて、戻り値を決める (分類は <see cref="Classify"/>)。</summary>
    private ShellOpResult Settle(ShellFileOperations op, string what, string redactedTarget, NoticeTrail trail)
    {
        var settled = SettledOf(trail, op.AnyOperationsAborted);
        switch (settled.Outcome)
        {
            case ShellOpOutcome.Cancelled:
                _log.Info(Module, $"{what} は中止されました: {redactedTarget}");
                break;
            case ShellOpOutcome.Failed:
                _log.Warn(Module, $"{what} に失敗しました: {redactedTarget} (HRESULT 0x{(uint)trail.HResult:X8})");
                break;
            case ShellOpOutcome.Unconfirmed:
                // 成功が返ったのに結果の項目を受け取れなかった。作られた / 変わったと断定しない。
                _log.Warn(Module, $"{what} の結果を確認できませんでした: {redactedTarget}");
                break;
        }
        return settled;
    }

    internal static string? ParsingNameOf(ShellItem? item)
    {
        if (item is null)
        {
            return null;
        }

        try
        {
            return item.FileSystemPath ?? item.ParsingName;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>イベント引数が Vanara の中で開いた ShellItem (元・先のフォルダー・結果) を、パスを読み終えた後に閉じる。</summary>
    internal static void DisposeItems(ShellFileOpEventArgs e)
    {
        // 注釈は非 null だが、シェルが渡さなかった項目は null のまま。1 つの解放が投げても、残りを解放する (Codex 1 回目 J)
        DisposeQuietly(e.SourceItem as IDisposable);
        DisposeQuietly(e.DestFolder as IDisposable);
        DisposeQuietly(e.DestItem as IDisposable);
    }

    /// <summary>解放して、投げても外へ出さない (通知の中で使う。解放の失敗で、シェルの操作の途中の通知の処理を切らない)。</summary>
    internal static void DisposeQuietly(IDisposable? item)
    {
        try
        {
            item?.Dispose();
        }
#pragma warning disable CA1031 // 解放の失敗は、残りの解放と通知の処理を止める理由にならない
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    private static List<ShellItem> OpenAll(IReadOnlyList<string> paths)
    {
        var items = new List<ShellItem>(paths.Count);
        try
        {
            foreach (var p in paths)
            {
                ArgumentNullException.ThrowIfNull(p, nameof(paths));
                items.Add(new ShellItem(p));
            }

            return items;
        }
        catch
        {
            DisposeAll(items);
            throw;
        }
    }

    private static void DisposeAll(List<ShellItem> items)
    {
        foreach (var i in items)
        {
            i.Dispose();
        }
    }

    /// <summary>COPYENGINE_E_USER_CANCELLED。</summary>
    internal const int HResultUserCancelled = unchecked((int)0x80270000);

    /// <summary>HRESULT_FROM_WIN32(ERROR_CANCELLED)。</summary>
    internal const int HResultErrorCancelled = unchecked((int)0x800704C7);

    /// <summary>利用者が確認ダイアログなどで中止したときの HRESULT か (失敗として数えない)。</summary>
    internal static bool IsUserCancelHResult(int hresult) =>
        hresult is HResultUserCancelled or HResultErrorCancelled;

    /// <summary>
    /// 名前の変更・新しい項目の結果の分類。中止 (イベントで届いた中止の HRESULT か、AnyOperationsAborted) を失敗より先に見る:
    /// 中止はイベントの結果 (0x80270000) だけで届くことがあり、それを「失敗しました」と書かない。
    /// </summary>
    internal static ShellOpOutcome Classify(int hresult, bool anyAborted, bool hasResult) =>
        IsUserCancelHResult(hresult) || anyAborted ? ShellOpOutcome.Cancelled
        : hresult < 0 ? ShellOpOutcome.Failed
        : hasResult ? ShellOpOutcome.Done
        : ShellOpOutcome.Unconfirmed;

    internal static bool IsUserCancel(Exception ex) =>
        ex is ExternalException && IsUserCancelHResult(ex.HResult);

    internal static bool IsExpectedFailure(Exception ex) =>
        // ExternalException は COMException・Win32Exception・SEHException (壊れたシェル拡張) をまとめて受ける。
        ex is ExternalException or OperationCanceledException or IOException or UnauthorizedAccessException;

    internal static string Summarize(Exception ex) => $"{ex.GetType().Name}, HRESULT 0x{ex.HResult:X8}";

    private static string Describe(IReadOnlyList<string> paths) =>
        paths.Count == 1 ? PathRedactor.Tail(paths[0]) : $"{PathRedactor.Tail(paths[0])} ほか {paths.Count - 1} 件";
}
