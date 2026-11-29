using System.Runtime.InteropServices;
using TndFinder.Core.Dialogs;

namespace TndFinder.Shell;

/// <summary>
/// 削除を出す直前の見直し (Task 5 F1、修正 T1) で、項目の今の種類・大きさ・更新日時を読む。一覧の列挙 (<see cref="ShellEnumerator"/>) と同じ
/// <c>FindFirstFileExW</c> で読む (更新日時の刻みが一覧の行と同じになる。Shell のテストで一致を固定)。フォルダーは、それに加えてフォルダーそのものを開いて
/// (<c>GetFileAttributesExW</c>) 更新日時を読む: 親の索引の値は、中に物が足された直後はまだ前のまま (ローカルの NTFS で約 2 秒遅れて追いつく)。
/// ネットワークでは待つことがあるので UI スレッドで呼ばない。
/// <para>
/// 「無い」と「見に行けなかった」を分ける (<c>File.Exists</c> のように失敗を false に潰さない): <c>ERROR_FILE_NOT_FOUND</c> だけを「無い」とする。
/// <c>ERROR_PATH_NOT_FOUND</c> (途中のフォルダーが無い) は、切断したドライブ文字でも返ることがあるので「見に行けなかった」(= 削除をやめる側)。
/// </para>
/// </summary>
public static class ItemStat
{
    private const int GetFileExInfoStandard = 0;

    public static DeleteNow ReadForRecheck(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string target;
        try
        {
            target = LongPath.ForWin32(path.TrimEnd('\\', '/'));
        }
        catch (ArgumentException)
        {
            return DeleteNow.Unreachable;
        }
        if (LongPath.WithoutPrefix(path).AsSpan().IndexOfAny('*', '?') >= 0)
        {
            // 名前の一致の記号は FindFirstFileEx が別の項目に当ててしまう (ファイルシステムの名前には使えない)
            return DeleteNow.Unreachable;
        }
        NativeMethods.WIN32_FIND_DATAW data;
        using (var handle = NativeMethods.FindFirstFileEx(
                   target,
                   NativeMethods.FindExInfoBasic,
                   out data,
                   NativeMethods.FindExSearchNameMatch,
                   IntPtr.Zero,
                   0))
        {
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                return error == NativeMethods.ERROR_FILE_NOT_FOUND ? DeleteNow.Missing : DeleteNow.Unreachable;
            }
        }
        var isDirectory = (data.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
        var modified = DateTimeOffset.FromFileTime(data.ftLastWriteTime.ToInt64());
        if (!isDirectory)
        {
            return DeleteNow.Present(false, ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow, modified);
        }
        // フォルダー: 開いて読む値も (中身が変わった直後は、索引の値より先にこちらが新しくなる)
        if (!NativeMethods.GetFileAttributesEx(target, GetFileExInfoStandard, out var opened))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == NativeMethods.ERROR_FILE_NOT_FOUND ? DeleteNow.Missing : DeleteNow.Unreachable;
        }
        if ((opened.dwFileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) == 0)
        {
            // 2 つの読み取りの間にフォルダーがファイルに入れ替わった: 種類が違う (変わった) として返す
            return DeleteNow.Present(false, ((long)opened.nFileSizeHigh << 32) | opened.nFileSizeLow, DateTimeOffset.FromFileTime(opened.ftLastWriteTime.ToInt64()));
        }
        return DeleteNow.Present(true, 0, modified, DateTimeOffset.FromFileTime(opened.ftLastWriteTime.ToInt64()));
    }

    /// <summary>
    /// 項目を同時に <see cref="DeleteRecheck.MaxParallel"/> 個まで読む (<paramref name="read"/> は確認用ハーネスの差し替え。null = <see cref="ReadForRecheck"/>)。
    /// 全体で <paramref name="limit"/> を過ぎたら、まだ始めていない読み取りを止め (取り消し)、読めていない項目を <see cref="DeleteNow.TimedOut"/> にして返す
    /// (走っている読み取り 1 つ 1 つは止められないので、終わり次第捨てる)。読み取りが投げても「見に行けなかった」。呼んだスレッドは最長 <paramref name="limit"/> 待つ。
    /// </summary>
    public static DeleteNow[] ReadBatch(IReadOnlyList<string> paths, Func<string, DeleteNow>? read, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(paths);
        read ??= ReadForRecheck;
        var results = new DeleteNow[paths.Count];
        var done = new bool[paths.Count];
        // 時間切れのあとも走っている読み取りが見るので Dispose しない (時計も待ちのハンドルも使わないので、捨てる物は無い)
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var work = Task.Run(() =>
        {
            try
            {
                Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = DeleteRecheck.MaxParallel, CancellationToken = token }, (i, state) =>
                {
                    if (token.IsCancellationRequested)
                    {
                        state.Stop();
                        return;
                    }
                    DeleteNow now;
                    try
                    {
                        now = read(paths[i]);
                    }
#pragma warning disable CA1031 // 読めなかった項目は「見に行けなかった」= 削除をやめる側にする
                    catch (Exception)
                    {
                        now = DeleteNow.Unreachable;
                    }
#pragma warning restore CA1031
                    lock (done)
                    {
                        results[i] = now;
                        done[i] = true;
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // 時間切れ: 残りは始めない
            }
        });
        if (!work.Wait(limit))
        {
            cts.Cancel();
        }
        lock (done)
        {
            var copy = new DeleteNow[results.Length];
            for (var i = 0; i < copy.Length; i++)
            {
                copy[i] = done[i] ? results[i] : DeleteNow.TimedOut;
            }
            return copy;
        }
    }
}
