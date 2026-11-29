using System.Globalization;

namespace TndFinder.Core.Paths;

/// <summary>
/// 日付付きの新しいフォルダー (0.6.0) の名前の決まり。名前の頭に入れる日付と、名前の編集の欄で最初に選ぶ範囲。
/// ファイルにも時計にも触れない (日時は呼び出し側が渡す)。
/// </summary>
public static class DatedFolderName
{
    /// <summary>設定 <c>list.datedFolderPrefix</c> の既定の書式。</summary>
    public const string DefaultFormat = "yyyyMMdd_";

    /// <summary>日付の頭の長さの上限。これを超える物は書式の書き間違いと見なす (名前の長さの上限に近づくと、作成が失敗する)。</summary>
    public const int MaxPrefixLength = 100;

    /// <summary>
    /// 名前の頭に入れる日付。<paramref name="format"/> で <paramref name="now"/> (ローカルの日時) を書式化する (文化は固定)。
    /// 書式が空、壊れている、結果が名前に使えない (<see cref="ItemNameRules.Validate"/> が断る)、<see cref="MaxPrefixLength"/> 文字を超えるときは既定の書式。例外を外へ出さない。
    /// </summary>
    public static string Prefix(string? format, DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(format))
        {
            try
            {
                var text = now.ToString(format, CultureInfo.InvariantCulture);
                if (text.Length <= MaxPrefixLength && ItemNameRules.Validate(text) is null)
                {
                    return text;
                }
            }
            catch (FormatException)
            {
                // 壊れた書式は既定へ
            }
        }
        return now.ToString(DefaultFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>名前の編集の欄で選び始める位置: <paramref name="name"/> が <paramref name="prefix"/> で始まれば日付の頭の直後、そうでなければ 0。</summary>
    public static int RenameSelectionStart(string name, string? prefix) =>
        !string.IsNullOrEmpty(prefix) && name.StartsWith(prefix, StringComparison.Ordinal) ? prefix.Length : 0;
}
