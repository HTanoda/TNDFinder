using TndFinder.Core.Paths;

namespace TndFinder.Shell;

/// <summary>
/// Win32 の W 版 API (FindFirstFileExW、GetFileAttributesW) に渡す直前のパスに、長いときだけ <c>\\?\</c> を付ける。
/// <para>
/// <c>app.manifest</c> の <c>longPathAware</c> は、OS の設定 (<c>LongPathsEnabled</c>) が 1 の PC でしか効かない (職場の PC は既定の 0 でありうる)。
/// <c>\\?\</c> は設定によらず 32,767 文字まで通す。付けるのはフォルダーの上限 248 文字 (MAX_PATH - 12) 以上のときだけで、
/// それより短いパスは今までどおり (誤りの分類・ネットワークの挙動を変えない)。
/// </para>
/// <para>
/// <c>\\?\</c> のパスは Win32 が正規化しない (<c>/</c>、<c>.</c>、<c>..</c> を直さない) ので、先に <see cref="Path.GetFullPath(string)"/>
/// (文字列の処理だけ。ファイルシステムに触れない) で完全なパスにしてから付ける。
/// 戻り値は Win32 の呼び出しの引数にだけ使う。画面・作業場・ログ・シェルへ渡すパスには使わない (接頭辞を外へ出さない)。
/// </para>
/// </summary>
internal static class LongPath
{
    /// <summary>フォルダーのパスの上限 (CreateDirectory の制限。ファイルの 260 より短い)。</summary>
    internal const int Threshold = 248;

    private const string DevicePrefix = @"\\?\";
    private const string UncDevicePrefix = @"\\?\UNC\";

    internal static string ForWin32(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < Threshold
            || path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return path;
        }
        var kind = PathNormalizer.Classify(path);
        if (kind is not (PathKind.Absolute or PathKind.Unc))
        {
            return path;
        }
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
        return kind == PathKind.Unc
            ? UncDevicePrefix + full.TrimStart('\\')
            : DevicePrefix + full;
    }

    /// <summary><c>\\?\C:\…</c> → <c>C:\…</c>、<c>\\?\UNC\srv\share</c> → <c>\\srv\share</c> (<see cref="ForWin32"/> の逆。それ以外はそのまま)。</summary>
    internal static string WithoutPrefix(string path)
    {
        if (path.StartsWith(UncDevicePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[UncDevicePrefix.Length..];
        }
        return path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path[DevicePrefix.Length..] : path;
    }
}
