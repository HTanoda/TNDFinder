using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Time;
using TndFinder.Core.Workspaces;
using TndFinder.Storage;

namespace TndFinder.App.Services;

/// <summary>復元ポイントの一覧の 1 行。</summary>
public sealed record RestorePoint(long Id, DateTimeOffset TakenAt, string Reason);

/// <summary>
/// 作業場の自動保存・終了時の保存・復元ポイント (Task 22)。
/// <para>
/// 1 秒の <see cref="DispatcherTimer"/> (UI スレッド) が 2 つを回す: ドライブの監視 (<see cref="AppServices.TickDrivesAsync"/>、
/// 待たずに投げる) と、<see cref="AutosaveScheduler.ShouldSave"/> の判定。変更の印は <see cref="WorkspaceService.Changed"/> のたびに付ける
/// (タブのクリックや分割線のドラッグが続いても、保存は最後の変更から 2 秒後の 1 回)。
/// </para>
/// <para>
/// スレッド: モデルは UI スレッドのものなので、JSON への変換は UI スレッドで行い、SQLite への書き込み
/// (workspace.db の行、snapshots.db の追加と間引き) は <see cref="AppServices.Post"/> のワーカーで行う (投入順に 1 つずつ)。
/// 書き込み側は UI スレッドを同期的に待たないので、終了時に UI スレッドがワーカーを待っても詰まらない。
/// </para>
/// </summary>
public sealed class AutosaveService : IDisposable
{
    private const string Module = "autosave";

    /// <summary>終了時の保存を待つ上限。超えたら WARN を残して閉じる。</summary>
    public static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(3);

    public const string ReasonPeriodic = "periodic";
    public const string ReasonExit = "exit";
    public const string ReasonBeforeRestore = "before-restore";
    public const string ReasonBeforeImport = "before-import";
    public const string ReasonBeforeImportBundle = "before-import-bundle";
    public const string ReasonImport = "import";

    private readonly WorkspaceService _service;
    private readonly AppServices _services;
    private readonly WorkspaceRepository _workspace;
    private readonly SnapshotAccess? _snapshots;
    private readonly AppLog _log;
    private readonly Dispatcher _dispatcher;
    private readonly AutosaveScheduler _scheduler;
    private DispatcherTimer? _timer;
    private volatile bool _stopped;

    /// <summary>作業場の行の書き込みが失敗中か (ワーカーだけが触る。Post は 1 つずつ順に走る)。</summary>
    private bool _writeFailing;

    /// <summary>JSON への変換が失敗中か (UI スレッドだけが触る)。</summary>
    private bool _serializeFailing;

    // 間引きの失敗を WARN に残したか (種類ごとに 1 回。_retentionLiveFailed は UI スレッド、ほかはワーカー)
    private bool _retentionLiveFailed;
    private bool _retentionLogFailed;
    private bool _retentionCacheFailed;
    private bool _retentionViewFailed;

    /// <param name="snapshots">
    /// snapshots.db (初めて要るときにワーカーで開く)。null、または開けなかったときは作業場の保存だけ行う。
    /// </param>
    public AutosaveService(WorkspaceService service, AppServices services, WorkspaceRepository workspace,
        SnapshotAccess? snapshots, IClock clock, AppLog log, AutosaveScheduler? scheduler = null)
    {
        _service = service;
        _services = services;
        _workspace = workspace;
        _snapshots = snapshots;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _scheduler = scheduler ?? new AutosaveScheduler(clock);
        service.Changed += OnChanged;
    }

    /// <summary>まだ保存していない変更があるか (確認用)。</summary>
    public bool IsDirty => _scheduler.IsDirty;

    /// <summary>
    /// 復元ポイントを使えるか (snapshots.db を開けた、またはまだ開いていない)。開こうとして開けなかったときだけ false。
    /// まだ開いていない間に使う操作は、ワーカーで開くのを待ってから行う。
    /// </summary>
    public bool HasSnapshots => _snapshots is { Failed: false };

    /// <summary>ワーカーへ書き込みを頼んだ回数 (確認用: 作業場の行、復元ポイント)。</summary>
    public int SavesRequested { get; private set; }

    public int SnapshotsRequested { get; private set; }

    /// <summary>
    /// 復元ポイントの削除 (期限・個数) を止めているか (Task 6 A3)。起動のときに、ウィンドウを出す前に 1 回だけ決める (以後はワーカーが読むだけ)。
    /// </summary>
    public bool SnapshotPruneHeld
    {
        get => Volatile.Read(ref _snapshotPruneHeld);
        set => Volatile.Write(ref _snapshotPruneHeld, value);
    }

    private bool _snapshotPruneHeld;

    /// <summary>削除を止める印のファイル (利用者が復元ポイントから戻すのに成功したら外す。null なら外さない)。</summary>
    public SnapshotPruneHold? PruneHold { get; init; }

    // UI スレッド: 利用者が復元ポイントから戻せた。印が立っていれば外す (ワーカーで消し、消せたときだけ削除を再開する)
    private void ReleaseHoldAfterUserRestore()
    {
        if (!SnapshotPruneHeld || PruneHold is not { } hold
            || !StartupRecovery.ShouldReleaseHold(null, DateTimeOffset.UtcNow, userRestored: true))
        {
            return;
        }
        _services.Post(() =>
        {
            try
            {
                hold.TurnOff();
                SnapshotPruneHeld = false;
                _log.Info(Module, "復元ポイントから戻したため、復元ポイントの削除を再開します");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warn(Module, "復元ポイントの削除を止める印を消せませんでした。止めたままにします", ex);
            }
        });
    }

    /// <summary>変更が無くても保存する印を付ける (起動時に復元ポイントから戻したとき、作り直した workspace.db へ書くため)。UI スレッド。</summary>
    public void MarkDirty() => _scheduler.MarkDirty();

    /// <summary>1 秒のタイマーを始める。UI スレッドで 1 回だけ呼ぶ。</summary>
    public void Start()
    {
        if (_timer is not null)
        {
            throw new InvalidOperationException("Autosave is already started.");
        }
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick(), _dispatcher);
        _timer.Start();
    }

    /// <summary>1 秒ごと (確認用ハーネスからも直接呼ぶ)。</summary>
    internal void Tick()
    {
        if (_stopped)
        {
            return;
        }
        // ドライブの監視の同期の部分と、作業場の JSON への変換 (UI スレッド) の印
        using var scope = UiScope.Enter(UiScopes.Autosave);
        _ = _services.TickDrivesAsync();
        if (_scheduler.ShouldSave(out var takeSnapshot))
        {
            SaveNow(takeSnapshot ? ReasonPeriodic : null);
        }
    }

    /// <summary>今の作業場を保存する (必要なら復元ポイントも)。UI スレッドで JSON にし、書き込みはワーカー。</summary>
    private void SaveNow(string? snapshotReason)
    {
        if (Serialize() is not { } json)
        {
            // 変換に失敗した: 未保存に戻して 10 秒後以降に取り戻す
            _scheduler.MarkFailed();
            return;
        }
        SavesRequested++;
        if (snapshotReason is not null && HasSnapshots)
        {
            SnapshotsRequested++;
        }
        _services.Post(() => Write(json, snapshotReason));
        if (snapshotReason is not null)
        {
            // 定期の復元ポイント (1 時間に 1 回) に、ログ・一覧キャッシュ・表示設定の記憶の間引きを乗せる (日をまたぐ運用で効かせる)
            RequestRetention();
        }
    }

    /// <summary>
    /// 終了時 (MainWindow.Closing): タイマーを止め、作業場の保存と「終了時」の復元ポイントを、ワーカーの列の後ろに入れて
    /// 最大 <paramref name="timeout"/> (既定 3 秒) 待つ。間に合わなければ WARN を残して false (閉じるのは止めない)。
    /// ワーカーは UI スレッドを同期的に待たないので、ここで UI スレッドを止めても詰まらない。
    /// </summary>
    public bool FlushOnExit(TimeSpan? timeout = null)
    {
        Stop();
        if (_halted)
        {
            // 画面の作り直しにも元への戻しにも失敗した (Task 6 N5): 作りかけの状態を書かない
            _log.Warn(Module, "画面を作り直せなかったため、終了時の保存はしません (作りかけの状態を書かないため)");
            return false;
        }
        if (Serialize() is not { } json)
        {
            return false;
        }
        var wait = timeout ?? ExitWait;
        var done = new TaskCompletionSource<(bool WorkspaceSaved, bool? SnapshotTaken)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // 0 = まだ、1 = 行を書き終えた、2 = 窓の側が待ちを諦めた (どちらが先かを 1 回で決める)
        var race = new System.Runtime.CompilerServices.StrongBox<int>();
        SavesRequested++;
        var snapshotRequested = HasSnapshots;
        if (snapshotRequested)
        {
            SnapshotsRequested++;
        }
        _services.Post(() =>
        {
            (bool WorkspaceSaved, bool SnapshotTaken) written = (false, false);
            try
            {
                written = Write(json, ReasonExit);
            }
            finally
            {
                // 「保存が終わった」は行を書いた時点で決める (Task 6 N5: チェックポイントが遅くても、書けた行を「終わらなかった」にしない)
                var result = (written.WorkspaceSaved, snapshotRequested ? written.SnapshotTaken : (bool?)null);
                if (Interlocked.CompareExchange(ref race.Value, 1, 0) == 2)
                {
                    // 窓の側はもう「時間内に終わらなかった」と書いた: 書き終えたことを 1 行残す
                    var ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    LogReport(SaveReports.LateExitSave(result.WorkspaceSaved, result.Item2, ms));
                }
                done.TrySetResult(result);
            }
            // ディスクへの書き出しは行の結果を返したあと (終了の中の列の待ちで終わる)
            FlushToDisk();
        });
        // 間引きは保存の後ろに並べる (終了時の保存の待ちには含めない。ワーカーは終了時に列を流し切る)
        RequestRetention();
        var finished = done.Task.Wait(wait);
        if (!finished && Interlocked.CompareExchange(ref race.Value, 2, 0) == 1)
        {
            // 待ちが切れた瞬間に書き終えていた
            finished = done.Task.Wait(TimeSpan.FromSeconds(1));
        }
        var elapsedMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // 「済ませました」は作業場の行を書けて、頼んだ復元ポイントも撮れたときだけ (Task 6 B3・N5)
        var (saved, snapshot) = finished ? done.Task.Result : (false, (bool?)null);
        LogReport(SaveReports.ExitSave(finished, saved, snapshot, elapsedMs, wait));
        return finished && saved;
    }

    // ワーカー: 入れ替える前の復元ポイントの書き出しが終わりきらなかった (ほかの読み手がいる)。入れ替えはやめない
    // (Task 6 N5: 復元ポイントは確定済みで -wal にある。困るのは、書き出しの前の停電だけ)
    private void WarnIfFlushIncomplete(bool complete)
    {
        if (!complete)
        {
            _log.Warn(Module, "入れ替える前の復元ポイントのディスクへの書き出しが完了していません (ほかの読み取りが使用中)。復元ポイントは確定しているため、続けます");
        }
    }

    private void LogReport((bool IsWarning, string Message) report)
    {
        if (report.IsWarning)
        {
            _log.Warn(Module, report.Message);
        }
        else
        {
            _log.Info(Module, report.Message);
        }
    }

    // 画面の作り直しにも元への戻しにも失敗した (Task 6 N5)。以後は保存しない (UI スレッドで立て、ワーカーは読まない)
    private bool _halted;

    /// <summary>
    /// 入れ替えのあとの画面の作り直しにも、元への戻しにも失敗した (<see cref="WorkspaceSwap"/> の AggregateException。Task 6 N5)。
    /// 両方の例外をログに書き、自動保存を止め (終了時の保存もしない: 作りかけの状態を書かない)、利用者に起動し直すよう知らせる。UI スレッド。
    /// </summary>
    private void OnSwapUnrecoverable(AggregateException ex, string what)
    {
        _halted = true;
        Stop();
        var inner = ex.InnerExceptions;
        _log.Error(Module, $"{what}を画面に反映できず、元の作業場にも戻せませんでした。自動保存を止めます", inner.Count > 0 ? inner[0] : ex);
        for (var i = 1; i < inner.Count; i++)
        {
            _log.Error(Module, "元の作業場へ戻すときの失敗", inner[i]);
        }
        Dialogs.Current.Notify(SaveReports.SwapUnrecoverableNotice);
    }

    /// <summary>復元ポイントの一覧 (新しい順)。読み込みはワーカー。snapshots.db が無ければ空。</summary>
    public Task<IReadOnlyList<RestorePoint>> ListAsync()
    {
        var access = _snapshots;
        if (access is null)
        {
            return Task.FromResult<IReadOnlyList<RestorePoint>>(Array.Empty<RestorePoint>());
        }
        var tcs = new TaskCompletionSource<IReadOnlyList<RestorePoint>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
        {
            try
            {
                // まだ開いていなければここ (ワーカー) で開く
                if (access.Get() is not { } snapshots)
                {
                    tcs.TrySetResult(Array.Empty<RestorePoint>());
                    return;
                }
                var rows = snapshots.List(out var skipped);
                if (skipped > 0)
                {
                    _log.Warn(Module, $"日時の壊れた復元ポイントを {skipped} 件飛ばしました");
                }
                tcs.TrySetResult(rows.Reverse().Select(r => new RestorePoint(r.Id, r.TakenAt, r.Reason)).ToArray());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    /// <summary>
    /// 復元ポイントから戻す。今の作業場を「復元前」として撮り (撮れなければ戻さない)、選んだものを読み (どちらもワーカー)、
    /// UI スレッドで作業場を置き換えて全ペインを作り直す (<see cref="MainViewModel.ReloadWorkspace"/>)。
    /// 置き換えは <see cref="WorkspaceService.Changed"/> を出すので、戻した状態は 2 秒後に保存される。UI スレッドで呼ぶ。
    /// </summary>
    public Task<bool> RestoreAsync(long id, MainViewModel main)
    {
        var access = _snapshots;
        if (_stopped || access is null || !HasSnapshots)
        {
            return Task.FromResult(false);
        }
        // 表示中の一覧が待たせている保存 (絞り込みの 400 ms) を作業場へ書いてから、今の作業場を控える (Task 6 N5)
        main.FlushPendingViewSaves();
        if (Serialize() is not { } current)
        {
            return Task.FromResult(false);
        }
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
        {
            Workspace restored;
            try
            {
                if (access.Get() is not { } snapshots)
                {
                    _log.Warn(Module, "復元ポイントを使えないため、戻せません");
                    done.TrySetResult(false);
                    return;
                }
                snapshots.TakeJson(current, ReasonBeforeRestore);
                // 入れ替える前の復元ポイントを、入れ替えより先にディスクへ (Task 6 B4。書き出せなければ戻さない)
                WarnIfFlushIncomplete(snapshots.Flush());
                restored = snapshots.Load(id);
            }
            catch (Exception ex)
            {
                _log.Error(Module, $"復元ポイント {id} から戻せませんでした", ex);
                done.TrySetResult(false);
                return;
            }
            // 置き換えは UI スレッドへ戻して行う (モデルと ViewModel は UI スレッドのもの)。ワーカーは待たない
            _dispatcher.InvokeAsync(() =>
            {
                if (_stopped)
                {
                    done.TrySetResult(false);
                    return;
                }
                try
                {
                    main.ReloadWorkspace(restored);
                    _log.Info(Module, $"復元ポイント {id} から戻しました");
                    ReleaseHoldAfterUserRestore();
                    done.TrySetResult(true);
                }
                catch (WorkspaceRolledBackException ex)
                {
                    // 画面の作り直しで失敗したので、元の作業場へ戻した (Task 6 D3)
                    _log.Error(Module, $"復元ポイント {id} の作業場を画面に反映できなかったため、元の作業場に戻しました", ex.InnerException ?? ex);
                    main.StatusBar.ShowTransient(ex.Message, 10);
                }
                catch (AggregateException ex)
                {
                    // 作り直しにも、元への戻しにも失敗した (Task 6 N5): 捨てられた処理の中で消さない
                    OnSwapUnrecoverable(ex, $"復元ポイント {id} の作業場");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    _log.Error(Module, $"復元ポイント {id} の作業場を画面に反映できませんでした", ex);
                }
                finally
                {
                    // 想定外の例外でも画面を「戻しています…」のままにしない (成功していれば何もしない)
                    done.TrySetResult(false);
                }
            });
        });
        return done.Task;
    }

    /// <summary>
    /// 直前の <see cref="ReplaceAsync"/> が true を返したときの、置き換えた作業場の保存と「取り込み」の復元ポイントの成否
    /// (Task 6 B3。ReplaceAsync の Task が終わる前に書く。UI スレッドで、await のあとに読む)。
    /// </summary>
    public (bool WorkspaceSaved, bool SnapshotTaken) LastReplaceSave { get; private set; }

    /// <summary>
    /// 取り込んだ作業場で今の作業場を置き換える (Task 23)。順に: beforeReason があれば今の作業場をその理由の復元ポイントに撮る
    /// (ワーカー。撮れなければ置き換えずに false) → UI スレッドで置き換えて全ペインを作り直す (<see cref="MainViewModel.ReloadWorkspace"/>)
    /// → 置き換えた作業場を保存し、afterReason の復元ポイントを撮る (ワーカー。終わるまで待つ)。
    /// beforeReason を渡したのに snapshots.db が無いときは、今の作業場を残せないので置き換えない (false)。UI スレッドで呼ぶ。
    /// </summary>
    public Task<bool> ReplaceAsync(Workspace replacement, MainViewModel main, string? beforeReason, string afterReason)
    {
        LastReplaceSave = (false, false);
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(main);
        ArgumentException.ThrowIfNullOrEmpty(afterReason);
        if (_stopped)
        {
            return Task.FromResult(false);
        }
        // 表示中の一覧が待たせている保存 (絞り込みの 400 ms) を作業場へ書いてから、今の作業場を控える (Task 6 N5)
        main.FlushPendingViewSaves();
        var access = _snapshots;
        string? current = null;
        if (beforeReason is not null)
        {
            if (access is null || !HasSnapshots)
            {
                _log.Warn(Module, "復元ポイントを使えないため、今の作業場を残せません。取り込みで置き換えません");
                return Task.FromResult(false);
            }
            current = Serialize();
            if (current is null)
            {
                return Task.FromResult(false);
            }
        }
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _services.Post(() =>
        {
            if (current is not null)
            {
                try
                {
                    // まだ開いていなければここ (ワーカー) で開く。開けなければ今の作業場を残せないので置き換えない
                    if (access!.Get() is not { } snapshots)
                    {
                        _log.Warn(Module, "復元ポイントを使えないため、今の作業場を残せません。取り込みで置き換えません");
                        done.TrySetResult(false);
                        return;
                    }
                    var id = snapshots.TakeJson(current, beforeReason!);
                    // 入れ替える前の復元ポイントを、入れ替えより先にディスクへ (Task 6 B4。書き出せなければ置き換えない)
                    WarnIfFlushIncomplete(snapshots.Flush());
                    _log.Info(Module, $"復元ポイント {id} ({beforeReason}) を作りました");
                }
                catch (Exception ex)
                {
                    _log.Error(Module, $"復元ポイント ({beforeReason}) を作れなかったため、取り込みで置き換えません", ex);
                    done.TrySetResult(false);
                    return;
                }
            }
            _dispatcher.InvokeAsync(() =>
            {
                var posted = false;
                try
                {
                    if (_stopped)
                    {
                        return;
                    }
                    main.ReloadWorkspace(replacement);
                    if (Serialize() is not { } json)
                    {
                        // 置き換えは済んだ (「できなかった」とは言わない)。保存は変更の印で 2 秒後に試みる (変換の失敗は記録済み)
                        posted = true;
                        LastReplaceSave = (false, false);
                        done.TrySetResult(true);
                        return;
                    }
                    SavesRequested++;
                    if (HasSnapshots)
                    {
                        SnapshotsRequested++;
                    }
                    _services.Post(() =>
                    {
                        (bool, bool) result = (false, false);
                        try
                        {
                            result = Write(json, afterReason);
                        }
                        finally
                        {
                            // 置き換えは済んでいる (true)。保存と復元ポイントの成否は LastReplaceSave で返す (Task 6 B3)
                            LastReplaceSave = result;
                            done.TrySetResult(true);
                        }
                    });
                    posted = true;
                }
                catch (WorkspaceRolledBackException ex)
                {
                    // 画面の作り直しで失敗したので、元の作業場へ戻した (Task 6 D3)。取り込みは「置き換えられませんでした」で終わる
                    _log.Error(Module, "取り込んだ作業場を画面に反映できなかったため、元の作業場に戻しました", ex.InnerException ?? ex);
                    main.StatusBar.ShowTransient(ex.Message, 10);
                }
                catch (AggregateException ex)
                {
                    // 作り直しにも、元への戻しにも失敗した (Task 6 N5): 捨てられた処理の中で消さない
                    OnSwapUnrecoverable(ex, "取り込んだ作業場");
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    _log.Error(Module, "取り込んだ作業場を画面に反映できませんでした", ex);
                }
                finally
                {
                    // 保存を頼めていれば、その完了で true になる。頼めなかった経路 (想定外の例外を含む) だけここで false
                    if (!posted)
                    {
                        done.TrySetResult(false);
                    }
                }
            });
        });
        return done.Task;
    }

    /// <summary>
    /// 保持・間引き (設計書 §6.5 / §6.23): 14 日より古いログ、今の作業場に無いタブ (開いているタブと閉じたタブの一覧の外) の一覧キャッシュ、
    /// 最近使った 2000 件より古い表示設定の記憶を消す。残すタブの ID は UI スレッドで決め (<see cref="WorkspaceRetention.LiveTabIds"/>)、
    /// 削除はワーカー。起動後 (ウィンドウを描いた後) に 1 回と、定期・終了時の復元ポイントのたびに呼ぶ。
    /// 失敗は種類ごとに最初の 1 回だけ WARN に残し、呼び出し元 (タイマー) へは投げない。UI スレッドで呼ぶ。
    /// </summary>
    public void RequestRetention()
    {
        HashSet<Guid> live;
        try
        {
            live = WorkspaceRetention.LiveTabIds(_service.Workspace);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
        {
            WarnRetentionOnce(ref _retentionLiveFailed, "間引きの対象を決められませんでした", ex);
            return;
        }
        var cache = _services.ListingCache;
        var viewMemory = _services.ViewMemory;
        _services.Post(() =>
        {
            var removedLogs = 0;
            var removedCache = 0;
            var removedViews = 0;
            try
            {
                removedLogs = _log.Prune(WorkspaceRetention.LogKeepDays);
            }
            catch (Exception ex)
            {
                WarnRetentionOnce(ref _retentionLogFailed, "古いログを削除できませんでした", ex);
            }
            try
            {
                removedCache = cache?.RemoveExcept(live) ?? 0;
            }
            catch (Exception ex)
            {
                WarnRetentionOnce(ref _retentionCacheFailed, "使われない一覧キャッシュを削除できませんでした", ex);
            }
            try
            {
                removedViews = viewMemory?.PruneTo(WorkspaceRetention.ViewMemoryKeep) ?? 0;
            }
            catch (Exception ex)
            {
                WarnRetentionOnce(ref _retentionViewFailed, "古い表示設定の記憶を削除できませんでした", ex);
            }
            if (removedLogs + removedCache + removedViews > 0)
            {
                _log.Info(Module, $"間引きました (ログ {removedLogs} 件、一覧キャッシュ {removedCache} 件、表示設定の記憶 {removedViews} 件)");
            }
        });
    }

    private void WarnRetentionOnce(ref bool warned, string message, Exception ex)
    {
        if (warned)
        {
            return;
        }
        warned = true;
        _log.Warn(Module, message, ex);
    }

    /// <summary>タイマーを止める (以後は保存しない)。</summary>
    public void Stop()
    {
        _stopped = true;
        _timer?.Stop();
    }

    public void Dispose()
    {
        Stop();
        _service.Changed -= OnChanged;
    }

    private void OnChanged()
    {
        if (_dispatcher.CheckAccess())
        {
            _scheduler.MarkDirty();
        }
        else
        {
            _dispatcher.BeginInvoke(_scheduler.MarkDirty);
        }
    }

    private string? Serialize()
    {
        try
        {
            var json = WorkspaceJson.Serialize(_service.Workspace);
            if (_serializeFailing)
            {
                _serializeFailing = false;
                _log.Info(Module, "作業場を保存用に変換できるようになりました");
            }
            return json;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // 失敗が続く間の ERROR は最初の 1 回だけ (UI スレッドだけが触る印)
            if (!_serializeFailing)
            {
                _serializeFailing = true;
                _log.Error(Module, "作業場を保存用に変換できませんでした", ex);
            }
            return null;
        }
    }

    /// <summary>
    /// ワーカー: 作業場の行を置き換え、reason があれば復元ポイントを撮って間引く (30 日 / 100 件)。片方の失敗で他方を止めない。
    /// 作業場の行の失敗は UI スレッドで <see cref="AutosaveScheduler.MarkFailed"/> を呼び、10 秒後以降に保存し直す
    /// (ERROR は失敗が続く間の最初の 1 回、戻ったら INFO を 1 回)。
    /// </summary>
    // ワーカー: 終了時の保存の最後に、2 つのデータベースの -wal を本体へ書き戻してディスクへ (Task 6 B4)。
    // 2 つは別々に試し (片方の失敗で他方を止めない)、ログの文は結果からだけ作る (N5: 保存の成否はここでは言わない)
    private void FlushToDisk()
    {
        var workspace = TryFlush(_workspace.Flush, "作業場");
        var snapshots = DiskFlush.NotTried;
        if (_snapshots is not null && HasSnapshots && _snapshots.Get() is { } repo)
        {
            snapshots = TryFlush(repo.Flush, "復元ポイント");
        }
        LogReport(SaveReports.ExitFlush(workspace, snapshots));
    }

    private DiskFlush TryFlush(Func<bool> flush, string what)
    {
        try
        {
            return flush() ? DiskFlush.Done : DiskFlush.Incomplete;
        }
        catch (Exception ex)
        {
            _log.Warn(Module, $"終了時に{what}のデータベースをディスクへ書き出せませんでした", ex);
            return DiskFlush.Failed;
        }
    }

    /// <returns>作業場の行を書けたか・復元ポイントを撮れたか (撮らない保存では true)。Task 6 B3: 呼び出し元が結果で書き分ける。</returns>
    private (bool WorkspaceSaved, bool SnapshotTaken) Write(string json, string? snapshotReason)
    {
        var saved = false;
        try
        {
            _workspace.SaveJson(json);
            saved = true;
            if (_writeFailing)
            {
                _writeFailing = false;
                _log.Info(Module, "作業場を保存できるようになりました");
            }
        }
        catch (Exception ex)
        {
            // 失敗が続く間の ERROR は最初の 1 回だけ。未保存の印を UI スレッドで戻し、10 秒後以降に取り戻す (AutosaveScheduler.MarkFailed)
            if (!_writeFailing)
            {
                _writeFailing = true;
                _log.Error(Module, "作業場を保存できませんでした。10 秒後から保存をやり直します", ex);
            }
            if (!_stopped)
            {
                _dispatcher.BeginInvoke(_scheduler.MarkFailed);
            }
        }
        if (snapshotReason is null)
        {
            return (saved, true);
        }
        if (_snapshots is null)
        {
            return (saved, false);
        }
        var taken = false;
        try
        {
            // ワーカー: まだ開いていなければここで開く (開けなければ記録済み。作業場の保存だけ)
            if (_snapshots.Get() is not { } snapshots)
            {
                return (saved, false);
            }
            var id = snapshots.TakeJson(json, snapshotReason);
            taken = true;
            // 立て直しに失敗した起動のあとは、利用者が復元ポイントから戻すか 30 日たつまで削除を止める (Task 6 A3。印は App が起動のときに決める)
            var pruned = SnapshotPruneHeld ? 0 : snapshots.Prune();
            _log.Info(Module, $"復元ポイント {id} ({snapshotReason}) を作りました" + (pruned > 0 ? $"。古いものを {pruned} 件削除しました" : ""));
        }
        catch (Exception ex)
        {
            _log.Error(Module, taken ? "古い復元ポイントを削除できませんでした" : $"復元ポイント ({snapshotReason}) を作れませんでした", ex);
        }
        return (saved, taken);
    }
}
