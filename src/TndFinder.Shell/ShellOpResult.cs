using TndFinder.Core.Undo;

namespace TndFinder.Shell;

/// <summary>名前の変更・新しい項目の結果の分類 (<see cref="ShellFileOps"/>)。</summary>
public enum ShellOpOutcome
{
    /// <summary>できた。結果の項目のパスが分かっている。</summary>
    Done,

    /// <summary>シェルは成功を返したが、結果の項目を受け取れなかった (できたかどうかは断定しない)。</summary>
    Unconfirmed,

    /// <summary>利用者が中止した (確認ダイアログの「いいえ」・キャンセル)。失敗ではない。</summary>
    Cancelled,

    /// <summary>失敗した (理由はログ)。</summary>
    Failed,
}

/// <summary>
/// 削除・名前の変更の失敗がどの段で起きたか (Task 5 F5)。<see cref="BeforeShell"/> は、シェルの操作を始める前 (項目を開けない・COM の例外) に失敗した:
/// シェルは何も画面に出しておらず、何も変えていない (呼び出し元が利用者に知らせる)。それ以外 (成功・中止・シェルの中の失敗) は <see cref="None"/>
/// (シェルの中の失敗はシェルが自分のダイアログで説明する)。
/// </summary>
public enum ShellFailure
{
    None,

    BeforeShell,
}

/// <summary>
/// 見直しつきの削除の結果 (<see cref="ShellFileOps.DeleteCheckedAsync"/>。Task 5 修正 T1)。<see cref="Decision"/> は作業用スレッドの上で削除の直前に行った見直しの結論
/// (<see cref="TndFinder.Core.Dialogs.DeleteRecheckOutcome.Proceed"/> のときだけ削除を出した。null なら見直しまで行かなかった = 何も消していない)。
/// <para>
/// <see cref="Recycled"/> は、ごみ箱へ送れた項目の記録の値 (<see cref="UndoItem.After"/> はごみ箱の中の解析名。設計書 5.2・6.2)。
/// <see cref="NotRecycled"/> は、積んだ項目の成功の通知が来たのに、ごみ箱の中の項目が null だった (完全に消えた) か、控えを作れなかった数。
/// 失敗の通知・通知の来ない項目は、どちらにも数えない (シェルが説明する)。中の項目への通知 (フォルダーの完全削除) も数えない。
/// </para>
/// </summary>
public sealed record ShellDeleteResult(
    TndFinder.Core.Dialogs.DeleteRecheckDecision? Decision,
    ShellFailure Failure,
    IReadOnlyList<UndoItem> Recycled,
    int NotRecycled)
{
    /// <summary>記録の値の無い結果 (見直しでやめた・シェルの前で失敗した・確認用ハーネスの差し替え)。</summary>
    public ShellDeleteResult(TndFinder.Core.Dialogs.DeleteRecheckDecision? decision, ShellFailure failure)
        : this(decision, failure, Array.Empty<UndoItem>(), 0)
    {
    }
}

/// <summary>
/// 名前の変更の結果 (<see cref="ShellFileOps.RenameReportingAsync"/>)。<see cref="Path"/> は変更後のフルパスで、<see cref="Outcome"/> が
/// <see cref="ShellOpOutcome.Done"/> のときだけ null でない。<see cref="Undo"/> は記録の値 (設計書 5.2 の条件を満たしたときだけ。確認用ハーネスの差し替えを通ったときは null)。
/// <see cref="Outcome"/> が <see cref="ShellOpOutcome.Done"/> でなくても <see cref="Undo"/> が在ることがある (起きた変更の控え。Codex 1 回目 H)。
/// </summary>
public sealed record ShellRenameResult(string? Path, ShellFailure Failure, ShellOpOutcome Outcome = ShellOpOutcome.Failed, UndoItem? Undo = null)
{
    /// <summary>
    /// シェルの操作 (<c>PerformOperations</c>) を始めたあとに、想定内の例外で終わった (Codex 5 Z5)。起きたかどうかは、分からない
    /// (名前は変わっていることがある)。利用者の取りやめでは立たない。<see cref="Path"/>・<see cref="Outcome"/>・<see cref="Failure"/>・<see cref="Undo"/> の決め方は変えない。
    /// 確認用ハーネスの差し替え (<c>RenameOverrideForHarness</c>) を通った結果では false。<c>RenameResultOverrideForHarness</c> を通った結果では、差し替えが返した値のまま。
    /// </summary>
    public bool FaultedAfterStart { get; init; }
}

/// <summary>
/// 新しいフォルダー / ファイルの結果。<see cref="Path"/> は <see cref="ShellOpOutcome.Done"/> のときだけ。
/// <see cref="Undo"/> は記録の値 (設計書 5.2 の条件を満たしたときだけ。フォルダーの控えは直下の名前つき。確認用ハーネスの差し替えを通ったときは null)。
/// <see cref="Outcome"/> が <see cref="ShellOpOutcome.Done"/> でなくても <see cref="Undo"/> が在ることがある (起きた変更の控え。Codex 1 回目 H)。
/// </summary>
public sealed record ShellOpResult(ShellOpOutcome Outcome, string? Path, UndoItem? Undo = null)
{
    public static readonly ShellOpResult Cancelled = new(ShellOpOutcome.Cancelled, null);

    public static readonly ShellOpResult Failed = new(ShellOpOutcome.Failed, null);

    /// <summary>
    /// シェルの操作 (<c>PerformOperations</c>) を始めたあとに、想定内の例外で終わった (Codex 5 Z5)。起きたかどうかは、分からない
    /// (項目は作られていることがある)。利用者の取りやめでは立たない。<see cref="Path"/>・<see cref="Outcome"/>・<see cref="Undo"/> の決め方は変えない。
    /// 確認用ハーネスの差し替え (<c>CreateOverrideForHarness</c>) を通った結果では、差し替えが返した値のまま。
    /// </summary>
    public bool FaultedAfterStart { get; init; }
}
