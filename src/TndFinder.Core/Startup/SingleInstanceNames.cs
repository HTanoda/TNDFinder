using System.Security.Cryptography;
using System.Text;

namespace TndFinder.Core.Startup;

/// <summary>
/// 単一起動のミューテックスとパイプの名前。データの置き場所を <c>--data-dir</c> で変えた起動は、置き場所ごとに別の名前を使う
/// (利用者のふだんの起動と互いに見えない: 2 つ目の起動としてパスを送ることも、受け取ることもない)。
/// </summary>
public static class SingleInstanceNames
{
    /// <summary>
    /// <paramref name="dataDir"/> が null なら元の名前。<paramref name="dataDir"/> が既定のデータフォルダー (<paramref name="defaultDataDir"/>) と
    /// 同じ場所 (下の正規形が等しい) なら、これも元の名前 (Task 6 A2: ふつうの起動と同時に同じデータを書かせない)。
    /// それ以外は、正規形 (絶対パスにして <c>..</c> と相対を解き、末尾の <c>\</c> を落とし大文字にした文字列。UTF-8) の
    /// SHA-256 の先頭 8 桁 (16 進、大文字) を <c>-</c> でつないで足す。ファイルシステムには触れない
    /// (ジャンクション・シンボリック リンク・SUBST などの別名は同じ場所と見なせない)。
    /// </summary>
    public static (string Mutex, string Pipe) For(string baseMutex, string basePipe, string? dataDir, string? defaultDataDir = null)
    {
        ArgumentNullException.ThrowIfNull(baseMutex);
        ArgumentNullException.ThrowIfNull(basePipe);
        if (dataDir is null)
        {
            return (baseMutex, basePipe);
        }
        var key = Key(dataDir);
        if (defaultDataDir is not null && string.Equals(key, Key(defaultDataDir), StringComparison.Ordinal))
        {
            return (baseMutex, basePipe);
        }
        var suffix = "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8];
        return (baseMutex + suffix, basePipe + suffix);
    }

    // \\?\ (と \\?\UNC\) の付いた書き方は外してから比べる (Task 6 E5)。8.3 形式の短い名前・ジャンクションは追わない (ファイルシステムに触れないため)
    private static string Key(string dir)
    {
        var s = Paths.PathNormalizer.TrimPath(dir);
        if (s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            s = @"\\" + s[8..];
        }
        else if (s.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            s = s[4..];
        }
        return Path.GetFullPath(s).TrimEnd('\\', '/').ToUpperInvariant();
    }
}
