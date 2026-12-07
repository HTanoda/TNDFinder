namespace TndFinder.Core.Import;

/// <summary>
/// closedtabs.xml。各 Item のテキストは改行区切りのパス列で、1 行目がパス、以降が履歴 (未加工)。
/// 空行は捨てる。文書の順 (先頭 = 最近閉じたもの) を保つ。
/// </summary>
public static class TablacusClosedTabsParser
{
    private static readonly char[] LineBreaks = { '\r', '\n' };

    public static IReadOnlyList<(string Path, IReadOnlyList<string> History)> Parse(Stream xml)
    {
        var root = TablacusXml.Load(xml).Root;
        if (root is null) return Array.Empty<(string, IReadOnlyList<string>)>();

        var result = new List<(string Path, IReadOnlyList<string> History)>();
        foreach (var item in root.Elements("Item"))
        {
            var lines = item.Value
                .Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries)
                // TrimEntries は名前の末尾の全角スペースまで削る (別のフォルダーを指す)。パスの前後だけを整える
                .Select(Paths.PathNormalizer.TrimPath)
                .Where(line => line.Length > 0)
                .ToList();
            if (lines.Count == 0) continue;
            result.Add((lines[0], lines.Skip(1).ToList()));
        }
        return result;
    }
}
