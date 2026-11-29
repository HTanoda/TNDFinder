namespace TndFinder.Core.Workspaces;

/// <summary>
/// 終了のときに、書き込みの列 (ワーカー) が空になるのを待つ決まり (Task 6 B2)。
/// 待つのは終了を始めてから合計 <see cref="TotalWait"/> まで。それでも書き込みが走っていれば、データベースを閉じずに終える
/// (使っている最中の接続を閉じない。SQLite のトランザクションが途中の書き込みを守る)。
/// </summary>
public static class ExitDrain
{
    /// <summary>終了を始めてから、列が空になるのを待つ合計の上限。</summary>
    public static readonly TimeSpan TotalWait = TimeSpan.FromSeconds(10);

    /// <summary>終了を始めてから <paramref name="elapsed"/> たった今、あとどれだけ列を待つか。</summary>
    public static TimeSpan RemainingWait(TimeSpan elapsed)
    {
        var e = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        return e >= TotalWait ? TimeSpan.Zero : TotalWait - e;
    }

    /// <summary>データベースを閉じてよいか (列が空になったときだけ)。</summary>
    public static bool ShouldCloseDatabases(bool queueDrained) => queueDrained;

    /// <summary>
    /// 接続の鍵 (<c>WorkspaceDb.SyncRoot</c>) が空くのを、データベース 1 つにつき待つ上限 (Task 6 N2)。
    /// 列を通らない書き込み (一覧のキャッシュの Put) は 1 件ずつ短いので、短くてよい。
    /// </summary>
    public static readonly TimeSpan DatabaseCloseWait = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// 単一起動のミューテックスを放してよいか (Task 6 N2): 列が空になり、データベースをすべて閉じられたときだけ。
    /// 放さなければ、ミューテックスはプロセスの終了で放棄され、待っている次の起動は <c>AbandonedMutexException</c> で取れる。
    /// 先に放すと、待っていた次の起動がすぐ取り、まだ書いている途中の前の起動より古い行を読んで、2 秒後の自動保存で書き戻しうる
    /// (閉じて 2〜5 秒で起動し直すと、次の起動はちょうど待っている)。
    /// </summary>
    public static bool MayReleaseMutex(bool queueDrained, bool databasesClosed) => queueDrained && databasesClosed;

    /// <summary>
    /// 終了の最後の段の順番 (Task 6 N2 / N13): 列が空でなければ何も閉じず、ミューテックスも放さない。
    /// 空なら <paramref name="tryCloseDatabases"/> (接続の鍵を取れたら閉じる。全部閉じたら true) を呼び、全部閉じられたときだけ
    /// <paramref name="releaseMutex"/> を呼ぶ。
    /// </summary>
    public static ExitFinish Finish(bool queueDrained, Func<bool> tryCloseDatabases, Action releaseMutex)
    {
        ArgumentNullException.ThrowIfNull(tryCloseDatabases);
        ArgumentNullException.ThrowIfNull(releaseMutex);
        if (!ShouldCloseDatabases(queueDrained))
        {
            return ExitFinish.QueueStillRunning;
        }
        var closed = tryCloseDatabases();
        if (!MayReleaseMutex(queueDrained, closed))
        {
            return ExitFinish.DatabaseInUse;
        }
        releaseMutex();
        return ExitFinish.Released;
    }
}

/// <summary>終了の最後の段の結果 (<see cref="ExitDrain.Finish"/>)。</summary>
public enum ExitFinish
{
    /// <summary>データベースを閉じて、ミューテックスを放した。</summary>
    Released,

    /// <summary>書き込みの列が空にならなかった: データベースを閉じず、ミューテックスも放さない。</summary>
    QueueStillRunning,

    /// <summary>列は空になったが、接続をほかの書き込みが使っていて閉じられなかった: ミューテックスを放さない。</summary>
    DatabaseInUse,
}
