using System.Globalization;
using System.Xml.Linq;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;

namespace TndFinder.Core.Import;

/// <summary>Tablacus のタブ 1 つ (window1.xml の Ctrl Type="1")。Path は未加工。</summary>
public sealed record TablacusTab(
    string Path,
    bool Locked,
    IReadOnlyList<string> Log,
    int LogIndex,
    ViewMode ViewMode,
    string Filter);

/// <summary>
/// Tablacus のペイン 1 つ (Ctrl Type="196608")。Group は 1 始まり (別ウィンドウのファイルでは 0 のことがある)。
/// Rect の各値は "0" → 0、"NN.NN%" → 0.NNNN。それ以外の書式は NaN (配置を推定できない印)。
/// </summary>
public sealed record TablacusPane(
    PaneRect Rect,
    int SelectedIndex,
    int Group,
    IReadOnlyList<TablacusTab> Tabs)
{
    public bool Visible { get; init; }
}

public sealed record TablacusGroupInfo(string Name, string? Color, bool Locked);

/// <summary>ActiveGroup は Group/@Index (1 始まり)。無ければ 0。</summary>
public sealed record TablacusWindow(
    IReadOnlyList<TablacusPane> Panes,
    IReadOnlyList<TablacusGroupInfo> Groups,
    int ActiveGroup);

public static class TablacusWindowParser
{
    private const string PaneType = "196608";
    private const string TabType = "1";

    public static TablacusWindow Parse(Stream xml)
    {
        var root = TablacusXml.Load(xml).Root
            ?? throw new InvalidDataException("Tablacus window XML has no root element.");

        var panes = new List<TablacusPane>();
        foreach (var ctrl in root.Elements("Ctrl"))
        {
            if (TablacusXml.Attr(ctrl, "Type") != PaneType) continue;
            var tabs = ctrl.Elements("Ctrl")
                .Where(t => TablacusXml.Attr(t, "Type") == TabType)
                .Select(ParseTab)
                .ToList();
            var rect = new PaneRect(
                ParseFraction(TablacusXml.Attr(ctrl, "Left")),
                ParseFraction(TablacusXml.Attr(ctrl, "Top")),
                ParseFraction(TablacusXml.Attr(ctrl, "Width")),
                ParseFraction(TablacusXml.Attr(ctrl, "Height")));
            panes.Add(new TablacusPane(
                rect,
                TablacusXml.IntAttr(ctrl, "SelectedIndex", 0),
                TablacusXml.IntAttr(ctrl, "Group", 0),
                tabs)
            {
                Visible = TablacusXml.FlagAttr(ctrl, "Visible"),
            });
        }

        var groups = new List<TablacusGroupInfo>();
        var activeGroup = 0;
        var groupElement = root.Element("Group");
        if (groupElement != null)
        {
            activeGroup = TablacusXml.IntAttr(groupElement, "Index", 0);
            foreach (var item in groupElement.Elements("Item"))
            {
                var color = TablacusXml.Attr(item, "Color");
                groups.Add(new TablacusGroupInfo(
                    TablacusXml.Attr(item, "Name") ?? "",
                    string.IsNullOrEmpty(color) ? null : color,
                    TablacusXml.FlagAttr(item, "Lock")));
            }
        }

        return new TablacusWindow(panes, groups, activeGroup);
    }

    private static TablacusTab ParseTab(XElement t)
    {
        var log = t.Elements("Log")
            .Select(l => TablacusXml.Attr(l, "Path") ?? "")
            .ToList();
        var mode = TablacusXml.IntAttr(t, "ViewMode", (int)ViewMode.Details);
        return new TablacusTab(
            TablacusXml.Attr(t, "Path") ?? "",
            TablacusXml.FlagAttr(t, "Lock"),
            log,
            TablacusXml.IntAttr(t, "LogIndex", 0),
            Enum.IsDefined(typeof(ViewMode), mode) ? (ViewMode)mode : ViewMode.Details,
            TablacusXml.Attr(t, "FilterView") ?? "");
    }

    /// <summary>"0" → 0、"NN.NN%" → 0.NNNN。それ以外は NaN。</summary>
    internal static double ParseFraction(string? value)
    {
        if (value == "0") return 0.0;
        if (value != null && value.Length > 1 && value[^1] == '%'
            && double.TryParse(value.AsSpan(0, value.Length - 1), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var pct))
        {
            return pct / 100.0;
        }
        return double.NaN;
    }
}
