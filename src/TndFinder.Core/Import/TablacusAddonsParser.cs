namespace TndFinder.Core.Import;

/// <summary>
/// addons.xml。ルート直下の要素名がアドオン名。Enabled が "1" または "3" なら有効、それ以外 (属性なしを含む) は無効。
/// TND Finder の機能への対応付けは呼び出し側で行う。
/// </summary>
public static class TablacusAddonsParser
{
    /// <summary>
    /// treeview アドオンの List 属性 (Tablacus の左ペインをツリーではなくリストで使う) が "1" か。
    /// <see cref="ParseEnabled"/> の結果に、アドオン名と並べてこの名前で入れる (treeview が無ければ入れない)。
    /// </summary>
    public const string TreeviewListKey = "treeview.List";

    public static IReadOnlyDictionary<string, bool> ParseEnabled(Stream xml)
    {
        var root = TablacusXml.Load(xml).Root;
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (root is null) return result;
        foreach (var addon in root.Elements())
        {
            var enabled = TablacusXml.Attr(addon, "Enabled");
            result[addon.Name.LocalName] = enabled is "1" or "3";
            if (addon.Name.LocalName == "treeview")
            {
                result[TreeviewListKey] = TablacusXml.Attr(addon, "List") == "1";
            }
        }
        return result;
    }
}
