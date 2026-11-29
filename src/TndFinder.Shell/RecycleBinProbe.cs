using System.Runtime.InteropServices;

namespace TndFinder.Shell;

/// <summary>
/// その場所の項目をごみ箱へ送れるかの見分け (削除の確認の文言を決めるため。設計 5.12)。
/// 項目のある場所の根 (<see cref="Path.GetPathRoot(string)"/>) について <c>SHQueryRecycleBinW</c> が S_OK を返したら「送れる」。
/// 失敗・例外は「送れない」(「分からない」を含む。完全に削除の文言 = 安全な側にする)。
/// 実行のフラグは見分けにかかわらず「送れるなら送る」(<c>FOF_ALLOWUNDO</c>)。「送れる」と表示したのに外れたときだけ、シェルの <c>FOF_WANTNUKEWARNING</c> が拾う
/// (<see cref="ShellFileOps.DeleteFlags"/>)。
/// ネットワークの根では応答を待つことがあるので、UI スレッドで呼ばない (ワーカーで呼ぶ)。
/// </summary>
public static class RecycleBinProbe
{
    public static bool CanRecycle(string path)
    {
        try
        {
            if (RootOf(path) is not { } root)
            {
                return false;
            }
            var info = new ShQueryRbInfo { cbSize = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBinW(root, ref info) == 0;
        }
#pragma warning disable CA1031 // 見分けの失敗は「送れない」の文言にするだけ (安全な側)。例外を呼び出し元へ出さない。
        catch (Exception)
        {
            return false;
        }
#pragma warning restore CA1031
    }

    /// <summary>見分けを待つ時間の上限 (final F5。応答の遅い共有で Delete を押しても何も出ない、を避ける)。</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// 見分け (<paramref name="probe"/>、ふつうは <see cref="CanRecycle"/>) をワーカーで呼び、<paramref name="limit"/> までに答えなければ「送れない」
    /// (安全な側の文言。フラグは <see cref="ShellFileOps.DeleteFlags"/> の「完全に削除と表示した」組)。投げても「送れない」。
    /// 置いていった問い合わせは、ワーカーの上で自分で終わる (答えはどこにも渡さない。呼び出し元の画面の状態に触れない)。
    /// </summary>
    public static async Task<bool> WithinLimitAsync(Func<bool> probe, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(probe);
        var task = Task.Run(() =>
        {
            try
            {
                return probe();
            }
#pragma warning disable CA1031 // 見分けの失敗は「送れない」の文言にするだけ (安全な側)。
            catch (Exception)
            {
                return false;
            }
#pragma warning restore CA1031
        });
        var first = await Task.WhenAny(task, Task.Delay(limit)).ConfigureAwait(false);
        return ReferenceEquals(first, task) && task.Result;
    }

    /// <summary>
    /// 問い合わせる根 (<c>C:\</c>、<c>\\server\share</c>)。相対パス・シェルの名前 (<c>::{CLSID}</c>)・空は null。
    /// 長いパスの <c>\\?\</c> / <c>\\?\UNC\</c> は外してから取る (<see cref="Path.GetPathRoot(string)"/> は <c>\\?\C:\</c> を返し、API が受け付けないことがある)。
    /// </summary>
    internal static string? RootOf(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }
        var plain = LongPath.WithoutPrefix(path);
        if (!Path.IsPathFullyQualified(plain))
        {
            return null;
        }
        var root = Path.GetPathRoot(plain);
        return string.IsNullOrEmpty(root) ? null : root;
    }

    // SHQUERYRBINFO: 64 ビットでは 8 バイト境界 (cbSize の後に詰め物が入る)。
    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ShQueryRbInfo
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string pszRootPath, ref ShQueryRbInfo pSHQueryRBInfo);
}
