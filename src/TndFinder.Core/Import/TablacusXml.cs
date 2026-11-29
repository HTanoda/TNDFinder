using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TndFinder.Core.Import;

/// <summary>
/// Tablacus の設定 XML の読み込み。実ファイルは BOM なし UTF-8 で XML 宣言も無いため、
/// 文字コードを UTF-8 に固定して読む (BOM があればそれに従う)。DTD は拒否する。
/// </summary>
internal static class TablacusXml
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
    };

    public static XDocument Load(Stream xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        using var text = new StreamReader(xml, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        using var reader = XmlReader.Create(text, Settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static string? Attr(XElement e, string name) => e.Attribute(name)?.Value;

    public static int IntAttr(XElement e, string name, int fallback)
    {
        var v = Attr(e, name);
        return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    }

    public static bool FlagAttr(XElement e, string name) => Attr(e, name) == "1";
}
