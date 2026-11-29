using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Startup;

/// <summary>ファイルを変える操作の種類 (終了時の待ちと WARN の数え方。Task 5 F7)。</summary>
public enum FileOpKind
{
    Delete,
    Rename,
    Create,
    Copy,
    Move,

    /// <summary>貼り付け (右クリックのメニューと同じ verb のスレッドで走る。Task 5 修正 T3)。</summary>
    Paste,

    /// <summary>元に戻す (転送用のスレッドで走る。<c>ShellUndo</c>。設計書 8.3)。</summary>
    Undo,
}

/// <summary>終了時に、種類ごとの「まだ走っている」数と「始まる前に取り消した」数。</summary>
public readonly record struct FileOpCount(FileOpKind Kind, int Running, int Cancelled);

/// <summary>
/// 終了時のファイル操作の待ち (Task 5 F7。<see cref="ExitStep.FinishFileOperations"/>)。シェルの作業用スレッド (STA) は、窓を閉じたあとも、
/// 書き込みの列を待つ間 (<see cref="ExitDrain.TotalWait"/>) も、そのまま操作を進めている。ここでの待ちはそのあと:
/// <list type="number">
/// <item>窓を閉じたときに確定した名前の変更 (<see cref="ClosingStep.CommitRenames"/>) の完了を、閉じ始めてから <see cref="RenameDeadline"/> まで待つ。</item>
/// <item>まだ始まっていない操作を取り消し、走っている操作を待つ。ファイルを変える操作が走っていれば、閉じ始めてから <see cref="ModifyingDeadline"/> まで
/// (ただし <see cref="MinJoin"/> より短くはしない)。走っていなければ今までどおり <see cref="MinJoin"/>。</item>
/// <item>終わらなかった・取り消した操作があれば WARN を 1 行 (<see cref="Warning"/>。種類と個数だけ。パスは書かない。「起きていない」とは書かない)。</item>
/// </list>
/// どちらの締め切りも <see cref="ExitDrain.TotalWait"/> 以下なので、書き込みの列を上限まで待ったあとの待ちは <see cref="MinJoin"/> を超えない
/// (前の起動の終了の最悪値は変わらない。<see cref="SingleInstanceGate.MutexWait"/>)。
/// </summary>
public static class FileOpsExit
{
    /// <summary>窓を閉じたときに確定した名前の変更を待つ締め切り (閉じ始めてから)。</summary>
    public static readonly TimeSpan RenameDeadline = TimeSpan.FromSeconds(5);

    /// <summary>ファイルを変える操作が走っているときに待つ締め切り (閉じ始めてから)。</summary>
    public static readonly TimeSpan ModifyingDeadline = TimeSpan.FromSeconds(10);

    /// <summary>作業用スレッドの終わりを待つ最短 (今までの Join の 3 秒)。貼り付け (verb のスレッド) の待ちも同じ上限の中で行う (Task 5 修正 T3)。</summary>
    public static readonly TimeSpan MinJoin = TimeSpan.FromSeconds(3);

    /// <summary>verb のスレッドを止めるときの待ち (<c>ShellVerbThread</c> の Join。この段の中で、作業用スレッドのあとに止める)。</summary>
    public static readonly TimeSpan VerbThreadStop = TimeSpan.FromSeconds(1);

    /// <summary>verb のスレッドを止めたあと、取り消した貼り付けの数えが入るのを待つ上限。</summary>
    public static readonly TimeSpan PasteCountSettle = TimeSpan.FromMilliseconds(200);

    /// <summary>閉じ始めてから <paramref name="elapsed"/> たった今、名前の変更をあとどれだけ待つか。</summary>
    public static TimeSpan RenameWait(TimeSpan elapsed) => Remaining(RenameDeadline, elapsed);

    /// <summary>閉じ始めてから <paramref name="elapsed"/> たった今、作業用スレッドの終わりをどれだけ待つか。</summary>
    public static TimeSpan JoinWait(TimeSpan elapsed, bool modifyingRunning)
    {
        if (!modifyingRunning)
        {
            return MinJoin;
        }
        var rest = Remaining(ModifyingDeadline, elapsed);
        return rest > MinJoin ? rest : MinJoin;
    }

    /// <summary>
    /// 終わらなかった・取り消した操作の WARN の 1 行 (無ければ null)。種類と個数だけを書く (パスは書かない)。
    /// 走ったまま終えた操作は「実行中のまま」(起きたかどうかは分からない。「起きていない」とは書かない)。
    /// </summary>
    public static string? Warning(IReadOnlyList<FileOpCount> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var running = counts.Where(c => c.Running > 0).Select(c => $"{LabelOf(c.Kind)} {c.Running} 件").ToArray();
        var cancelled = counts.Where(c => c.Cancelled > 0).Select(c => $"{LabelOf(c.Kind)} {c.Cancelled} 件").ToArray();
        if (running.Length == 0 && cancelled.Length == 0)
        {
            return null;
        }
        var text = $"終了時に終わっていない操作がありました (実行中のまま: {(running.Length == 0 ? "なし" : string.Join("、", running))}";
        if (cancelled.Length > 0)
        {
            text += $"。始まる前に取り消した: {string.Join("、", cancelled)}";
        }
        return text + ")";
    }

    private static TimeSpan Remaining(TimeSpan deadline, TimeSpan elapsed)
    {
        var e = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        return e >= deadline ? TimeSpan.Zero : deadline - e;
    }

    /// <summary>種類の呼び名 (ログ用)。</summary>
    public static string LabelOf(FileOpKind kind) => kind switch
    {
        FileOpKind.Delete => "削除",
        FileOpKind.Rename => "名前の変更",
        FileOpKind.Create => "作成",
        FileOpKind.Copy => "コピー",
        FileOpKind.Move => "移動",
        FileOpKind.Paste => "貼り付け",
        FileOpKind.Undo => "元に戻す",
        _ => kind.ToString(),
    };
}
