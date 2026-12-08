using System.Text;

namespace TndFinder.Core.Paths;

public enum PathKind
{
    Absolute,
    Unc,
    Special,
    Invalid,
}

public static class PathNormalizer
{
    private static readonly string[] SpecialPrefixes = { "shell:", "search:", "search-ms:", "::{" };

    private static readonly HashSet<string> SpecialNames = new(StringComparer.Ordinal)
    {
        "デスクトップ", "PC", "ダウンロード", "ごみ箱", "コントロールパネル",
    };

    /// <summary>
    /// 正規形にする。空白除去、/ を \ に、連続 \ の圧縮 (UNC 先頭の \\ は保持)、末尾 \ の除去、
    /// ドライブ文字の大文字化。map があれば UNC をドライブ文字に寄せる。
    /// 文字の大小は OrdinalIgnoreCase で比較するため変換しない。
    /// Special / Invalid は前後の空白を除いただけで返す。
    /// </summary>
    public static string Normalize(string path, DriveMap? map)
    {
        var trimmed = TrimPath(path);
        var kind = Classify(trimmed);
        if (kind is PathKind.Special or PathKind.Invalid)
        {
            // パスではない (特殊な名前・不正な値) ので、前後の空白をすべて除く (今までどおり。「PC」の後ろに全角スペースを打っても通る)
            return trimmed.Trim();
        }

        var s = Canonicalize(trimmed, kind);

        if (kind == PathKind.Unc && map != null)
        {
            s = map.ToLetter(s);
        }

        if (s.Length == 2 && s[1] == ':')
        {
            s += "\\";
        }
        return s;
    }

    public static bool AreSame(string a, string b, DriveMap? map)
    {
        return string.Equals(Normalize(a, map), Normalize(b, map), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// パスの前後から、パスの一部ではない空白を除く。末尾で除くのは半角スペース・タブ・改行だけ。全角スペースなどは最後の名前の一部でありうる
    /// (Win32 が名前の末尾から落とすのは半角スペースとピリオドだけ)。<c>string.Trim()</c> は全角スペースまで削り、別のフォルダーを指してしまう。
    /// 既に在る物のパスを整えるときは、<c>Trim()</c> ではなくこれを使う。
    /// </summary>
    public static string TrimPath(string? path) => (path ?? string.Empty).TrimStart().TrimEnd(' ', '\t', '\r', '\n');

    public static PathKind Classify(string path)
    {
        var s = TrimPath(path);
        if (s.Length == 0)
        {
            return PathKind.Invalid;
        }

        // 特殊な名前の照合だけは、前後の空白をすべて除いて比べる (名前の末尾を守るのは、ドライブと UNC のパスだけ)
        if (IsSpecial(s.Trim()))
        {
            return PathKind.Special;
        }

        if (s.Length >= 3 && IsAsciiLetter(s[0]) && s[1] == ':' && IsSeparator(s[2]))
        {
            return PathKind.Absolute;
        }

        if (s.Length >= 2 && IsSeparator(s[0]) && IsSeparator(s[1]))
        {
            // サーバーと共有名の両方が必要。\\server だけは Invalid。
            var parts = s.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 ? PathKind.Unc : PathKind.Invalid;
        }

        return PathKind.Invalid;
    }

    /// <summary>K:\a\b は K:\、\\s\share\x は \\s\share。Special / Invalid は null。</summary>
    public static string? RootOf(string path)
    {
        var s = TrimPath(path);
        var kind = Classify(s);
        switch (kind)
        {
            case PathKind.Absolute:
                return char.ToUpperInvariant(s[0]) + ":\\";
            case PathKind.Unc:
                var parts = s.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
                return "\\\\" + parts[0] + "\\" + parts[1];
            default:
                return null;
        }
    }

    /// <summary>
    /// 「上へ」の移動先。正規化したパスの親 (K:\a → K:\、\\s\share\x → \\s\share)。ドライブのルート、共有のルート (\\s\share)、
    /// 特殊な場所、不正なパスは null。WorkspaceService.GoUp (nav.up: Backspace / Alt+↑) はこれを使う。
    /// </summary>
    public static string? ParentOf(string path)
    {
        var current = Normalize(path ?? string.Empty, null);
        if (Classify(current) is not (PathKind.Absolute or PathKind.Unc))
        {
            return null;
        }
        var parent = Path.GetDirectoryName(current);
        return string.IsNullOrEmpty(parent) ? null : Normalize(parent, null);
    }

    /// <summary>
    /// <paramref name="ancestor"/> が <paramref name="descendant"/> の祖先なら、その 1 段下の、<paramref name="descendant"/> へ向かう子
    /// (C:\a と C:\a\b\c → C:\a\b)。祖先でない・同じ・特殊な場所は null。上へ・戻るで祖先へ移ったとき、来たフォルダーを選ぶのに使う。
    /// </summary>
    public static string? ChildToward(string ancestor, string descendant)
    {
        var target = Normalize(ancestor ?? string.Empty, null);
        var child = Normalize(descendant ?? string.Empty, null);
        for (var parent = ParentOf(child); parent is not null; child = parent, parent = ParentOf(child))
        {
            if (string.Equals(parent, target, StringComparison.OrdinalIgnoreCase))
            {
                return child;
            }
        }
        return null;
    }

    private static bool IsSpecial(string s)
    {
        if (s.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        foreach (var prefix in SpecialPrefixes)
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return SpecialNames.Contains(s);
    }

    private static string Canonicalize(string s, PathKind kind)
    {
        var sb = new StringBuilder(s.Length);
        if (kind == PathKind.Unc)
        {
            sb.Append("\\\\");
        }

        var lastWasSeparator = kind == PathKind.Unc;
        var start = kind == PathKind.Unc ? CountLeadingSeparators(s) : 0;
        for (var i = start; i < s.Length; i++)
        {
            var c = IsSeparator(s[i]) ? '\\' : s[i];
            if (c == '\\')
            {
                if (lastWasSeparator)
                {
                    continue;
                }
                lastWasSeparator = true;
            }
            else
            {
                lastWasSeparator = false;
            }
            sb.Append(c);
        }

        var result = sb.ToString();
        if (kind == PathKind.Absolute)
        {
            result = char.ToUpperInvariant(result[0]) + result.Substring(1);
        }

        // 末尾 \ の除去。ドライブのルート (K:\) は残す。
        var isDriveRoot = kind == PathKind.Absolute && result.Length == 3;
        if (!isDriveRoot)
        {
            result = result.TrimEnd('\\');
        }
        return result;
    }

    private static int CountLeadingSeparators(string s)
    {
        var n = 0;
        while (n < s.Length && IsSeparator(s[n]))
        {
            n++;
        }
        return n;
    }

    private static bool IsSeparator(char c) => c == '\\' || c == '/';

    private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
}
