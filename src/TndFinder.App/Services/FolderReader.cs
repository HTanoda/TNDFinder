using System.ComponentModel;
using TndFinder.App.ViewModels;

namespace TndFinder.App.Services;

/// <summary>フォルダーの直下のフォルダーを読んだ結果。失敗のときは例外の型の名前と Win32 のコード (取れれば)。ログは呼び出し側が書く (パスは書かない)。</summary>
internal sealed record FolderReadResult(bool Ok, IReadOnlyList<(string Name, string ParsingName, uint Attributes)> Folders, string? ErrorType, int? Win32Code);

/// <summary>
/// ツリーの子の読み込みと、パンくずの兄弟フォルダーのメニューが共通に使う、直下のフォルダーの読み取り (設計書 2026-11-28 の 5.6)。
/// ワーカーで呼ぶ (UI スレッドで呼ばない)。上限・計測・ログの文は呼び出し側に残す。
/// </summary>
internal static class FolderReader
{
    private static readonly IReadOnlyList<(string, string, uint)> None = Array.Empty<(string, string, uint)>();

    /// <summary>
    /// 直下のフォルダーだけを読み、ドライブ (PC の子) を文字の順で先に、ほかを名前の自然順で並べる。<paramref name="network"/> なら根を接続の見張りに入れ、
    /// 失敗の Win32 コードを見張りに渡す。取り消し (<paramref name="ct"/> が立った <see cref="OperationCanceledException"/>) は外へ出す。
    /// </summary>
    internal static async Task<FolderReadResult> ReadAsync(AppServices s, string path, string? root, bool network, IComparer<string> comparer,
        Func<string, bool>? skip, CancellationToken ct)
    {
        if (s.Enumerator is not { } enumerator)
        {
            return new FolderReadResult(false, None, null, null);
        }
        try
        {
            if (network && root is not null)
            {
                // 監視役に登録しておく (UNC などドライブの一覧に無い root。登録済みなら何もしない)。
                // try の中に置く: 例外でも失敗の結果を返し、呼び出し側の読み込み中の印が残らないように
                s.Drives.Track(root);
            }
            var basePath = FileListViewModel.FolderBaseOf(path);
            var folders = new List<(string Name, string ParsingName, uint Attributes)>();
            await foreach (var e in enumerator.EnumerateAsync(path, ct).ConfigureAwait(false))
            {
                if (!e.IsDirectory || (skip is not null && skip(e.Name)))
                {
                    continue;
                }
                var parsing = e.ParsingName ?? Path.Combine(basePath, e.Name);
                folders.Add((e.Name, parsing, e.Attributes));
            }
            // ドライブ (PC の子) は文字の順で先に、ほかは名前の自然順 (エクスプローラーと同じ)
            folders.Sort((a, b) =>
            {
                var da = FileListViewModel.IsDriveRoot(a.ParsingName);
                var db = FileListViewModel.IsDriveRoot(b.ParsingName);
                if (da != db)
                {
                    return da ? -1 : 1;
                }
                return da ? string.Compare(a.ParsingName, b.ParsingName, StringComparison.OrdinalIgnoreCase) : comparer.Compare(a.Name, b.Name);
            });
            return new FolderReadResult(true, folders, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 取り消しは失敗ではない (ツリーは取り消さないので、ここへは来ない)
            throw;
        }
        catch (Exception ex)
        {
            var code = Win32CodeOf(ex);
            if (code is { } win32 && root is not null)
            {
                s.Drives.ReportFailure(root, win32);
            }
            return new FolderReadResult(false, None, ex.GetType().Name, code);
        }
    }

    /// <summary>例外から Win32 のコード (取れなければ null)。</summary>
    internal static int? Win32CodeOf(Exception ex) => ex switch
    {
        Win32Exception w => w.NativeErrorCode,
        IOException io => io.HResult & 0xFFFF,
        _ => null,
    };
}
