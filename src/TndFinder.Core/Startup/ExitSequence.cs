namespace TndFinder.Core.Startup;

/// <summary>窓を閉じ始めたとき (MainWindow.Closing) の段 (<see cref="ExitSequence.Closing"/>)。</summary>
public enum ClosingStep
{
    /// <summary>閉じ始めの印 (受け口が読んでいる最中の受け取りに「処理できない」と返す。Task 6 N4)。終了を始めた時刻もここで控える。</summary>
    MarkClosing,

    /// <summary>受け渡しの受け口に、閉じる合図を出す (待たない。D8・N10)。</summary>
    StopHandOff,

    /// <summary>UI スレッドの見張りを止める (終了時の保存で UI スレッドを止めるのは意図したもの)。</summary>
    StopWatchdog,

    /// <summary>設定 (窓の位置・設定画面の変更) を書く。</summary>
    SaveSettings,

    /// <summary>表示中の一覧が待たせている保存 (絞り込みの 400 ms) を作業場へ書く。</summary>
    FlushViewSaves,

    /// <summary>作業場と「終了時」の復元ポイントを保存する (最大 3 秒待つ)。</summary>
    SaveWorkspace,

    /// <summary>フォルダーの変更の見張りを外す。</summary>
    DetachWatchers,

    /// <summary>窓につないだ物 (ファイル操作・ドロップ受け) を外す。</summary>
    DetachWindow,

    /// <summary>
    /// 打っている途中の名前の変更を確定する (欄を離れたときと同じ。0.2.1 の「窓を閉じたら確定する」を、閉じ始めの時点で出す。
    /// 完了は <see cref="ExitStep.FinishFileOperations"/> が待つ。Task 5 F7)。
    /// </summary>
    CommitRenames,
}

/// <summary>終了の最後 (App.OnExit) の段 (<see cref="ExitSequence.Exit"/>)。</summary>
public enum ExitStep
{
    /// <summary>受け渡しの受け口を片付ける (ループを最大 1 秒待つ)。</summary>
    DisposeHandOff,

    DisposeTheme,

    DisposeDiagnostics,

    /// <summary>自動保存を止める (以後は列に積まない)。</summary>
    StopAutosave,

    /// <summary>書き込みの列が空になるのを、閉じ始めてから合計 10 秒まで待つ (B2)。</summary>
    DrainQueue,

    /// <summary>計測ログの書き手の残りを書く (最大 1 秒)。</summary>
    FlushPerfLog,

    DisposeIcons,

    /// <summary>列が空ならデータベースを閉じ、閉じられたときだけミューテックスを放す (<c>ExitDrain.Finish</c>。N2)。</summary>
    CloseDatabasesThenReleaseMutex,

    /// <summary>
    /// シェルの作業用スレッドを終える (<see cref="FileOpsExit"/>): 閉じたときに確定した名前の変更を待ち、始まっていない操作を取り消し、走っている操作を待つ。
    /// 終わらなかった・取り消した操作は WARN (種類と個数)。Task 5 F7。
    /// </summary>
    FinishFileOperations,
}

/// <summary>
/// 終了の段の順番 (Task 6 N13)。App はこの表を順に実行する (<see cref="Run{TStep}"/>)。順番の決まり (テストで固定):
/// 閉じ始めの印 → 打ちかけの名前の変更を出す → 受け口を止める → (見張り・設定・一覧の待ち) → 作業場の保存 → 見張り・窓のつなぎを外す。
/// OnExit: (受け口・テーマ・診断) → 自動保存を止める → 列を待つ → ファイル操作を終える (<see cref="FileOpsExit"/>) → (計測ログ・アイコン)
/// → データベースを閉じてからミューテックスを放す (いちばん最後)。
/// </summary>
public static class ExitSequence
{
    public static readonly IReadOnlyList<ClosingStep> Closing = new[]
    {
        ClosingStep.MarkClosing,
        ClosingStep.CommitRenames,
        ClosingStep.StopHandOff,
        ClosingStep.StopWatchdog,
        ClosingStep.SaveSettings,
        ClosingStep.FlushViewSaves,
        ClosingStep.SaveWorkspace,
        ClosingStep.DetachWatchers,
        ClosingStep.DetachWindow,
    };

    public static readonly IReadOnlyList<ExitStep> Exit = new[]
    {
        ExitStep.DisposeHandOff,
        ExitStep.DisposeTheme,
        ExitStep.DisposeDiagnostics,
        ExitStep.StopAutosave,
        ExitStep.DrainQueue,
        ExitStep.FinishFileOperations,
        ExitStep.FlushPerfLog,
        ExitStep.DisposeIcons,
        ExitStep.CloseDatabasesThenReleaseMutex,
    };

    /// <summary>
    /// 閉じ始めの表 (<see cref="Closing"/>) の回し方 (最終レビュー A の FA4): 段が例外を出しても <paramref name="onError"/> に渡して (ERROR に書く)、次の段へ進む
    /// (前の段の失敗に関係なく、設定と作業場の保存を走らせる)。OnExit の表は <see cref="Run{TStep}"/> のまま (例外は上へ)。
    /// </summary>
    public static void RunContinuing<TStep>(IReadOnlyList<TStep> order, Func<TStep, Action?> action, Action<TStep, Exception> onError) where TStep : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(onError);
        foreach (var step in order)
        {
            try
            {
                action(step)?.Invoke();
            }
#pragma warning disable CA1031 // 閉じ始めの段の失敗で、後ろの保存を飛ばさない (例外は onError が ERROR に書く)
            catch (Exception ex)
            {
                onError(step, ex);
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>
    /// <paramref name="order"/> の順に、<paramref name="action"/> が返す処理を呼ぶ (null はその起動に無い物として飛ばす)。
    /// 例外は止めずに上へ出す (前と同じ: 後ろの段は走らない。ミューテックスはプロセスの終了で放棄される = 消さない側)。
    /// </summary>
    public static void Run<TStep>(IReadOnlyList<TStep> order, Func<TStep, Action?> action) where TStep : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(action);
        foreach (var step in order)
        {
            action(step)?.Invoke();
        }
    }
}
