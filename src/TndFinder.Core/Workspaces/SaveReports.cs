namespace TndFinder.Core.Workspaces;

/// <summary>データベース 1 つ分の、ディスクへの書き出し (チェックポイント) の結果 (Task 6 N5)。</summary>
public enum DiskFlush
{
    /// <summary>試していない (復元ポイントの置き場所を使えない)。</summary>
    NotTried,

    /// <summary>終わりきった。</summary>
    Done,

    /// <summary>ほかの読み手がいて終わりきらなかった (確定した書き込みは -wal にある)。</summary>
    Incomplete,

    /// <summary>失敗した (例外)。</summary>
    Failed,
}

/// <summary>
/// 保存の結果をどう書き分けるか (Task 6 B3)。保存の中でデータベースの失敗を握っても、呼び出し元には成否を返し、
/// 「済ませました」は成功のときだけ書く。取り込みは、できた物とできなかった物を利用者に見せる。
/// </summary>
public static class SaveReports
{
    public const string WorkspaceNotSavedCaveat =
        "作業場は取り込めましたが、保存できませんでした (自動保存で書き直します)。詳細はログを確認してください";

    /// <summary>入れ替えのあとの画面の作り直しにも、元への戻しにも失敗したときの知らせ (Task 6 N5)。</summary>
    public const string SwapUnrecoverableNotice =
        "画面を作り直せませんでした。TND Finder を起動し直してください (この状態は保存しません)。詳細はログを確認してください";

    public const string SnapshotNotTakenCaveat =
        "作業場は取り込めましたが、取り込んだ状態の復元ポイントを作れませんでした。詳細はログを確認してください";

    /// <summary>
    /// 終了時の保存 (行の書き込み) のログ (WARN か INFO か、文。Task 6 B3・N5・N11)。<paramref name="finished"/> は、窓を閉じる前の待ち
    /// (<paramref name="wait"/>) のうちに行を書き終えたか。<paramref name="snapshotTaken"/> は「終了時」の復元ポイントを撮れたか (撮らない = null)。
    /// 「済ませました」は、作業場の行を書けて、頼んだ復元ポイントも撮れたときだけ。ディスクへの書き出しの結果は <see cref="ExitFlush"/> が別に言う。
    /// </summary>
    public static (bool IsWarning, string Message) ExitSave(bool finished, bool workspaceSaved, bool? snapshotTaken, long elapsedMs, TimeSpan wait)
    {
        if (!finished)
        {
            // 窓は閉じるが、終了の中で書き込みの列を合計 ExitDrain.TotalWait まで待つ (N11: 「待たずに閉じる」ではない)
            return (true, $"終了時の保存が {wait.TotalSeconds:0} 秒以内に終わりませんでした。窓は閉じますが、書き込みは終了の中で、閉じ始めてから合計 {ExitDrain.TotalWait.TotalSeconds:0} 秒まで待ちます (書き終えたら記録します)");
        }
        if (workspaceSaved && snapshotTaken != false)
        {
            return (false, $"終了時の保存を済ませました ({elapsedMs} ms)");
        }
        return (true, $"終了時の保存: {Rows(workspaceSaved, snapshotTaken)} ({elapsedMs} ms)。詳細は直前のエラーを確認してください");
    }

    /// <summary>窓を閉じる前の待ちが時間切れになったあとに、行を書き終えたときの 1 行 (N5)。</summary>
    public static (bool IsWarning, string Message) LateExitSave(bool workspaceSaved, bool? snapshotTaken, long elapsedMs) =>
        (!workspaceSaved || snapshotTaken == false,
            $"終了時の保存を、待ちの時間切れのあとに書き終えました ({elapsedMs} ms): {Rows(workspaceSaved, snapshotTaken)}");

    /// <summary>
    /// 終了時のディスクへの書き出し (2 つのチェックポイント。別々に試した結果) のログ (N5)。保存の成否はここでは言わない (<see cref="ExitSave"/> が言う)。
    /// 終わりきらなかった (<see cref="DiskFlush.Incomplete"/>) は「完了していない」、失敗は「書き出せなかった」。
    /// </summary>
    public static (bool IsWarning, string Message) ExitFlush(DiskFlush workspace, DiskFlush snapshots)
    {
        var problems = new List<string>();
        AddFlushProblem(problems, "作業場", workspace);
        AddFlushProblem(problems, "復元ポイント", snapshots);
        return problems.Count == 0
            ? (false, "終了時の保存をディスクへ書き出しました")
            : (true, "終了時の保存のディスクへの書き出し: " + string.Join("。", problems) + " (書けた行は -wal にあり、次の起動で読めます。困るのは書き出しの前の停電だけです)");
    }

    private static void AddFlushProblem(List<string> problems, string what, DiskFlush result)
    {
        switch (result)
        {
            case DiskFlush.Incomplete:
                problems.Add($"{what}のデータベースは、ほかの読み取りが使っていたため書き出しが完了していません");
                break;
            case DiskFlush.Failed:
                problems.Add($"{what}のデータベースを書き出せませんでした");
                break;
        }
    }

    // 作業場の行と復元ポイントの成否を、それぞれ言う
    private static string Rows(bool workspaceSaved, bool? snapshotTaken) => (workspaceSaved, snapshotTaken) switch
    {
        (true, true) => "作業場は保存しました。終了時の復元ポイントも作りました",
        (true, null) => "作業場は保存しました",
        (true, false) => "作業場は保存しました。終了時の復元ポイントを作れませんでした",
        (false, true) => "作業場を保存できませんでした。終了時の復元ポイントは作りました",
        (false, null) => "作業場を保存できませんでした",
        (false, false) => "作業場を保存できませんでした。終了時の復元ポイントも作れませんでした",
    };

    /// <summary>取り込みで置き換えたあとの、作業場の保存と復元ポイントの注意 (利用者に見せる文。無ければ空)。</summary>
    public static IReadOnlyList<string> ImportCaveats(bool workspaceSaved, bool snapshotTaken)
    {
        var list = new List<string>();
        if (!workspaceSaved)
        {
            list.Add(WorkspaceNotSavedCaveat);
        }
        if (!snapshotTaken)
        {
            list.Add(SnapshotNotTakenCaveat);
        }
        return list;
    }
}
