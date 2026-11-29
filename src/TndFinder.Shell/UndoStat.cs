using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using TndFinder.Core.Undo;

namespace TndFinder.Shell;

/// <summary>
/// 「元に戻す」用の読み取り (設計書 6.1)。名前で引かず、項目そのものを<b>開いて</b>読む: 属性を読むだけの権利、ほかの人の読み書き・削除を妨げない共有、
/// フォルダーも開ける指定、再解析点 (ジャンクション、シンボリック リンク) はたどらずにそれ自体を開く指定。
/// <para>
/// 結論の分け方: <c>ERROR_FILE_NOT_FOUND</c> だけが「無い」、<c>ERROR_PATH_NOT_FOUND</c> は「途中のフォルダーが無い」、ほかの失敗は「見に行けなかった」
/// (エラーの番号を <see cref="UndoRead.Error"/> で返す。ここではログを書かない。呼ぶ側が書く)。
/// </para>
/// <para>ネットワークでは待つことがあるので、UI スレッドから呼ばない (検査はしない)。</para>
/// </summary>
public static class UndoStat
{
    /// <summary>空のフォルダーの <see cref="ChildNames"/> (Core の値そのもの。2 つの値を別々に持たない)。</summary>
    public const string EmptyChildNames = UndoStamp.EmptyChildNames;

    /// <summary>直下の名前の集まりを数える上限。超えたら「取れない」(null)。</summary>
    internal const int ChildNamesLimit = 5000;

    /// <summary>まとめて読むときに同時に走らせる数 (削除の見直しと同じ)。</summary>
    internal const int MaxParallel = 8;

    private const uint ShareAll = NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE | NativeMethods.FILE_SHARE_DELETE;

    private static Func<string, UndoRead>? _readOverride;

    /// <summary>
    /// テストと確認用ハーネスだけが設定する (「見に行けなかった」「番号なし」を作るため)。設定すると <see cref="Read"/>・<see cref="ReadBatch"/>・
    /// <see cref="AncestorReachable"/> の読み取りが全部これを通る。静的なので、設定した側が必ず null に戻す。
    /// </summary>
    internal static Func<string, UndoRead>? ReadOverrideForTest
    {
        get => Volatile.Read(ref _readOverride);
        set => Volatile.Write(ref _readOverride, value);
    }

    /// <summary>1 つのパスを開いて読む。</summary>
    public static UndoRead Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (ReadOverrideForTest is { } read)
        {
            return read(path);
        }
        using var handle = Open(path, follow: false, out var error);
        if (handle is null)
        {
            return error switch
            {
                NativeMethods.ERROR_FILE_NOT_FOUND => UndoRead.Missing,
                NativeMethods.ERROR_PATH_NOT_FOUND => UndoRead.PathMissing,
                _ => UndoRead.UnreachableWith(error),
            };
        }
        return ReadHandle(handle);
    }

    /// <summary>
    /// 項目を同時に <see cref="MaxParallel"/> 個まで読む (<see cref="ItemStat.ReadBatch"/> と同じ形。返す並びは <paramref name="paths"/> と同じ)。
    /// 全体で <paramref name="limit"/> を過ぎたら、まだ始めていない読み取りを止め、読めていない項目を <see cref="UndoRead.TimedOut"/> にして返す
    /// (走っている読み取り 1 つ 1 つは止められないので、終わり次第捨てる)。読み取りが投げても「見に行けなかった」。呼んだスレッドは最長 <paramref name="limit"/> 待つ。
    /// </summary>
    public static UndoRead[] ReadBatch(IReadOnlyList<string> paths, TimeSpan limit) =>
        ReadEach(paths, limit, Read, UndoRead.TimedOut, UndoRead.Unreachable);

    /// <summary>
    /// <see cref="ReadBatch"/> の作り (同時に <see cref="MaxParallel"/> 個、全体の上限、過ぎた分は <paramref name="timedOut"/>、投げた読みは <paramref name="failed"/>、
    /// 結果の並びは入力と同じ) を、任意の読みに当てる。<paramref name="read"/> はパスの文字列だけを受けて、Win32 の読みだけを行う物にする
    /// (スレッド プールの上で走る。COM の物を渡さない)。呼んだスレッドは最長 <paramref name="limit"/> 待つ。
    /// </summary>
    internal static T[] ReadEach<T>(IReadOnlyList<string> paths, TimeSpan limit, Func<string, T> read, T timedOut, T failed)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(read);
        var results = new T[paths.Count];
        var done = new bool[paths.Count];
        // 時間切れのあとも走っている読み取りが見るので Dispose しない (時計も待ちのハンドルも使わないので、捨てる物は無い)
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        var work = Task.Run(() =>
        {
            try
            {
                Parallel.For(0, paths.Count, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = token }, (i, state) =>
                {
                    if (token.IsCancellationRequested)
                    {
                        state.Stop();
                        return;
                    }
                    T now;
                    try
                    {
                        now = read(paths[i]);
                    }
#pragma warning disable CA1031 // 読めなかった項目は「見に行けなかった」= 戻さない側にする
                    catch (Exception)
                    {
                        now = failed;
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
            var copy = new T[results.Length];
            for (var i = 0; i < copy.Length; i++)
            {
                copy[i] = done[i] ? results[i] : timedOut;
            }
            return copy;
        }
    }

    /// <summary>
    /// フォルダーの直下の名前の集まり: 空なら <see cref="EmptyChildNames"/>、そうでなければ <c>"&lt;個数&gt;:&lt;SHA-256 の 16 進&gt;"</c>。
    /// 名前は列挙が返した綴りのまま (大文字と小文字を畳まない)、序数で並べ、NUL を挟んでつなぐ (UTF-16 のまま。名前に NUL は使えない)。
    /// 「.」と「..」は入れない。<see cref="ChildNamesLimit"/> を超えたら数え終わるのを待たずに null、列挙に失敗しても null (「取れない」)。
    /// </summary>
    public static string? ChildNames(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        string pattern;
        try
        {
            pattern = LongPath.ForWin32(Path.Combine(Normalize(folder), "*"));
        }
        catch (ArgumentException)
        {
            return null;
        }
        var names = new List<string>();
        using (var handle = NativeMethods.FindFirstFileEx(
                   pattern,
                   NativeMethods.FindExInfoBasic,
                   out var data,
                   NativeMethods.FindExSearchNameMatch,
                   IntPtr.Zero,
                   NativeMethods.FIND_FIRST_EX_LARGE_FETCH))
        {
            if (handle.IsInvalid)
            {
                // 「*」に何も当たらないのは、「.」も返らない根 (ドライブ・共有) の空のときだけ、空の証拠になる。根でないフォルダーは「.」と「..」を必ず返すので、
                // 何も当たらないのは、無いフォルダーか絞られた列挙 = 取れない (Codex 1 回目 D)
                return Marshal.GetLastPInvokeError() == NativeMethods.ERROR_FILE_NOT_FOUND && IsRoot(folder) ? EmptyChildNames : null;
            }
            while (true)
            {
                if (data.cFileName is not ("." or ".."))
                {
                    names.Add(data.cFileName);
                    if (names.Count > ChildNamesLimit)
                    {
                        return null;
                    }
                }
                if (!NativeMethods.FindNextFile(handle, out data))
                {
                    if (Marshal.GetLastPInvokeError() != NativeMethods.ERROR_NO_MORE_FILES)
                    {
                        return null; // 途中で切れた
                    }
                    break;
                }
            }
        }
        if (names.Count == 0)
        {
            return EmptyChildNames;
        }
        names.Sort(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadOnlySpan<byte> separator = [0, 0];
        for (var i = 0; i < names.Count; i++)
        {
            if (i > 0)
            {
                hash.AppendData(separator);
            }
            hash.AppendData(MemoryMarshal.AsBytes(names[i].AsSpan()));
        }
        return names.Count + ":" + Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// <paramref name="path"/> の親から上へ 1 つずつ読み、在る先祖 (根を含む) が見つかれば true。
    /// 根まで行って根も在らなければ false。途中で「見に行けなかった」「時間切れ」が出たら、そこで false (在るかどうか分からない)。
    /// </summary>
    public static bool AncestorReachable(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string? current;
        try
        {
            current = Path.GetDirectoryName(Normalize(path));
        }
        catch (ArgumentException)
        {
            return false;
        }
        while (!string.IsNullOrEmpty(current))
        {
            var read = Read(current);
            switch (read.Kind)
            {
                case UndoReadKind.Present:
                    return true;
                case UndoReadKind.Unreachable:
                case UndoReadKind.TimedOut:
                    return false;
            }
            current = Path.GetDirectoryName(current);
        }
        return false;
    }

    /// <summary>
    /// フォルダーの本当のパス (設計書 6.1。貼り付け先だけに使う): 再解析点を<b>たどって</b>開き、<c>GetFinalPathNameByHandle</c> の答えから
    /// <c>\\?\</c> の前置きを外して返す。開けない・得られないときは null (「見に行けなかった」)。
    /// </summary>
    public static string? FinalPath(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        using var handle = Open(folder, follow: true, out _);
        if (handle is null)
        {
            return null;
        }
        var final = FinalPathOf(handle);
        return final is null ? null : LongPath.WithoutPrefix(final);
    }

    /// <summary>
    /// <paramref name="folder"/> がドライブか共有の根 (<c>C:\</c>、<c>C:</c>、<c>\\srv\share</c>、<c>\\srv\share\</c>) か。
    /// 区切りの後ろに名前が 1 つでもあれば根ではない。形の誤ったパスは根ではない。
    /// </summary>
    internal static bool IsRoot(string folder)
    {
        try
        {
            var trimmed = folder.TrimEnd('\\', '/');
            var root = Path.GetPathRoot(folder);
            return !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root.Length == 2 && root[1] == ':' ? root + "\\" : root)
                && trimmed.Length <= root.TrimEnd('\\', '/').Length;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    // ---- 中身 ----

    /// <summary>根 (<c>C:\</c>、<c>\\srv\share\</c>) は区切りで終わる形に、それ以外は末尾の区切りを外した形にする。</summary>
    private static string Normalize(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root) && trimmed.Length <= root.TrimEnd('\\', '/').Length)
        {
            return root.TrimEnd('\\', '/') + "\\";
        }
        return trimmed;
    }

    /// <summary>開けなければ null と、Win32 のエラーの番号。<paramref name="access"/> は既定で属性を読む権利だけ (作ったフォルダーを消すときは削除の権利を足す。<c>ShellUndo</c>)。</summary>
    internal static SafeFileHandle? Open(string path, bool follow, out int error, uint access = NativeMethods.FILE_READ_ATTRIBUTES)
    {
        string target;
        try
        {
            target = LongPath.ForWin32(Normalize(path));
        }
        catch (ArgumentException)
        {
            error = NativeMethods.ERROR_INVALID_NAME;
            return null;
        }
        var flags = NativeMethods.FILE_FLAG_BACKUP_SEMANTICS | (follow ? 0 : NativeMethods.FILE_FLAG_OPEN_REPARSE_POINT);
        var handle = NativeMethods.CreateFile(target, access, ShareAll, IntPtr.Zero, NativeMethods.OPEN_EXISTING, flags, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error == 0)
            {
                error = -1; // 番号が返らなかった失敗も「見に行けなかった」に寄せる
            }
            return null;
        }
        error = 0;
        return handle;
    }

    /// <summary>開いた物から読む (パスからではない)。<see cref="ReadOverrideForTest"/> は通らない。</summary>
    internal static UndoRead ReadHandle(SafeFileHandle handle)
    {
        if (!NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileBasicInfo, out NativeMethods.FILE_BASIC_INFO basic, (uint)Marshal.SizeOf<NativeMethods.FILE_BASIC_INFO>()))
        {
            return UndoRead.UnreachableWith(ErrorOrUnknown());
        }
        var isDirectory = (basic.FileAttributes & NativeMethods.FILE_ATTRIBUTE_DIRECTORY) != 0;
        var isReparse = (basic.FileAttributes & NativeMethods.FILE_ATTRIBUTE_REPARSE_POINT) != 0;
        long size = 0;
        if (!isDirectory)
        {
            if (!NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileStandardInfo, out NativeMethods.FILE_STANDARD_INFO standard, (uint)Marshal.SizeOf<NativeMethods.FILE_STANDARD_INFO>()))
            {
                return UndoRead.UnreachableWith(ErrorOrUnknown());
            }
            size = standard.EndOfFile;
        }
        var created = FromFileTime(basic.CreationTime);
        var id = ReadId(handle, created);
        var stored = FinalPathOf(handle) is { } final ? LastPart(final) : null;
        return new UndoRead(UndoReadKind.Present, isDirectory, isReparse, size, FromFileTime(basic.LastWriteTime), id, stored);
    }

    /// <summary>128 ビットの番号を先に試し、だめなら 64 ビット。ボリュームかファイルの番号が 0、またはどちらも失敗なら null (「番号なし」)。</summary>
    private static ItemId? ReadId(SafeFileHandle handle, DateTimeOffset created)
    {
        if (NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileIdInfo, out NativeMethods.FILE_ID_INFO info, (uint)Marshal.SizeOf<NativeMethods.FILE_ID_INFO>()))
        {
            var file = new UInt128(info.FileIdHigh, info.FileIdLow);
            return info.VolumeSerialNumber == 0 || file == UInt128.Zero ? null : new ItemId(info.VolumeSerialNumber, file, created);
        }
        if (NativeMethods.GetFileInformationByHandle(handle, out var legacy))
        {
            var file = new UInt128(0, ((ulong)legacy.nFileIndexHigh << 32) | legacy.nFileIndexLow);
            return legacy.dwVolumeSerialNumber == 0 || file == UInt128.Zero ? null : new ItemId(legacy.dwVolumeSerialNumber, file, created);
        }
        return null;
    }

    /// <summary>開いた物のパス (<c>\\?\</c> つき)。得られなければ null。</summary>
    private static string? FinalPathOf(SafeFileHandle handle)
    {
        var buffer = new char[512];
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var n = NativeMethods.GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, NativeMethods.FILE_NAME_NORMALIZED);
            if (n == 0)
            {
                return null;
            }
            if (n < buffer.Length)
            {
                return new string(buffer, 0, (int)n);
            }
            buffer = new char[n + 1];
        }
        return null;
    }

    /// <summary>パスの最後の部分。根 (最後の部分が無い) なら null。</summary>
    private static string? LastPart(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(name) || name.EndsWith(':') ? null : name;
    }

    private static DateTimeOffset FromFileTime(long fileTime) =>
        fileTime is > 0 and <= 2650467743999999999 ? DateTimeOffset.FromFileTime(fileTime) : default;

    private static int ErrorOrUnknown()
    {
        var error = Marshal.GetLastPInvokeError();
        return error == 0 ? -1 : error;
    }
}
