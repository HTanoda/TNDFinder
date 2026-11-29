using TndFinder.Core.Paths;

namespace TndFinder.Core.Listing;

/// <summary>
/// 一覧を読み込めなかったときの、アプリのログ用の 1 文。例外の型名、Windows のエラーコード、場所の種類だけを書く
/// (パス・利用者名・サーバー名は含めない)。
/// </summary>
public static class ListingFailureText
{
    public static string Describe(string? typeName, int? code, PathKind kind)
    {
        var type = string.IsNullOrEmpty(typeName) ? "不明" : typeName;
        var codeText = code is int c ? c.ToString(System.Globalization.CultureInfo.InvariantCulture) : "なし";
        return $"{type}、コード {codeText}、{KindText(kind)}";
    }

    private static string KindText(PathKind kind) => kind switch
    {
        PathKind.Absolute => "ドライブ",
        PathKind.Unc => "UNC",
        PathKind.Special => "特別な場所",
        PathKind.Invalid => "不正なパス",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
