using System.Text;

namespace TndFinder.Core.Logging;

/// <summary>
/// Dispatcher の処理の呼び先の名前を、ログに書ける短い形 (<c>型名.メソッド名</c>) にする (feedback-3 H09。純粋な関数)。
/// 型と メソッドの取り出し (反射) は App の <c>DispatcherActivity</c>。ここは文字列の整形だけ。
/// <list type="bullet">
/// <item>コンパイラーが作った名前 (<c>&lt;ScrollToNode&gt;b__32_0</c>、<c>&lt;FollowAsync&gt;d__55</c>、<c>&lt;&lt;Main&gt;$&gt;g__Named|0_5</c>) は、
/// いちばん外の山かっこの中 (元のメソッドの名前) にする。</item>
/// <item>使える文字は英数字と <c>_ . `</c> だけ (ほかは <c>_</c>)。区切りの <c>| , &gt; :</c> が名前に入らない。長さは <see cref="MaxLength"/> まで。</item>
/// <item>型が分からなければ <c>?</c>、メソッドが分からなければ <c>?</c>。</item>
/// </list>
/// </summary>
public static class DispatcherNames
{
    public const int MaxLength = 80;

    /// <summary><paramref name="typeName"/> (コンパイラーが作った入れ子の型を外した型の名前) と <paramref name="methodName"/> から <c>型.メソッド</c>。</summary>
    public static string Describe(string? typeName, string? methodName)
    {
        var type = string.IsNullOrEmpty(typeName) ? "?" : Clean(typeName);
        var method = string.IsNullOrEmpty(methodName) ? "?" : Clean(OriginalName(methodName));
        var s = type + "." + method;
        return s.Length <= MaxLength ? s : s[..MaxLength];
    }

    /// <summary>コンパイラーが作った名前なら、いちばん外の山かっこの中を (入れ子なら繰り返し) 取る。山かっこが閉じていなければそのまま。</summary>
    public static string OriginalName(string name)
    {
        var s = name;
        while (s.Length > 0 && s[0] == '<')
        {
            var depth = 0;
            var end = -1;
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '<')
                {
                    depth++;
                }
                else if (s[i] == '>' && --depth == 0)
                {
                    end = i;
                    break;
                }
            }
            if (end <= 1)
            {
                break;
            }
            s = s[1..end];
        }
        return s;
    }

    /// <summary>コンパイラーが作った型・メソッドの名前か (山かっこで始まる)。</summary>
    public static bool IsCompilerGenerated(string? name) => name is { Length: > 0 } && name[0] == '<';

    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '`' ? c : '_');
        }
        return sb.ToString();
    }
}
