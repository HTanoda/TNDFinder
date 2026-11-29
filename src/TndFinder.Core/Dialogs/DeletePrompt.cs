using System.Globalization;

namespace TndFinder.Core.Dialogs;

/// <summary>削除の確認に出す 1 項目 (名前・フォルダーか・ファイルの属性 <c>FILE_ATTRIBUTE_*</c>)。</summary>
public sealed record DeleteTarget(string Name, bool IsDirectory, uint Attributes);

/// <summary>
/// 削除の確認の文言 (設計 5.12)。<see cref="Names"/> は先頭から 3 個まで、<see cref="MoreCount"/> はその残りの数。
/// <see cref="ProtectedNote"/> は読み取り専用かシステムの項目があるときだけ (シェルの確認を止めると、シェルが出していたこの種の確認も出なくなるため)。
/// </summary>
public sealed record DeletePrompt(
    string Title,
    string Message,
    string ActionLabel,
    bool IsPermanent,
    IReadOnlyList<string> Names,
    int MoreCount,
    string? ProtectedNote)
{
    public const int MaxNames = 3;

    private const uint FileAttributeReadOnly = 0x1;
    private const uint FileAttributeSystem = 0x4;

    /// <summary>
    /// 確認の文言を作る。<paramref name="recyclable"/> = ごみ箱へ送れると見分けた (Shift+Delete や見分けの失敗は false = 完全に削除の文言)。
    /// 項目が 0 個なら null (確認を出さない)。
    /// </summary>
    public static DeletePrompt? Build(IReadOnlyList<DeleteTarget> targets, bool recyclable)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0)
        {
            return null;
        }

        var subject = targets.Count == 1
            ? "この項目を"
            : string.Create(CultureInfo.InvariantCulture, $"{targets.Count} 個の項目を");
        var message = recyclable ? subject + "ごみ箱へ移動しますか?" : subject + "完全に削除しますか? 元に戻せません。";
        var names = targets.Take(MaxNames).Select(t => t.Name).ToArray();
        var hasProtected = targets.Any(t => (t.Attributes & (FileAttributeReadOnly | FileAttributeSystem)) != 0);
        return new DeletePrompt(
            "削除の確認",
            message,
            recyclable ? "ごみ箱へ移動" : "完全に削除",
            !recyclable,
            names,
            targets.Count - names.Length,
            hasProtected ? "読み取り専用またはシステムの項目が含まれています。" : null);
    }
}
