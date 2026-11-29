using TndFinder.Core.Import;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Import;

public class TablacusWindowParserTests
{
    private static TablacusWindow ParseFixture()
    {
        using var s = TablacusFixtures.Open("window1.xml");
        return TablacusWindowParser.Parse(s);
    }

    [Fact]
    public void Parse_Fixture_PaneAndTabCounts()
    {
        var w = ParseFixture();
        Assert.Equal(5, w.Panes.Count);
        Assert.Equal(8, w.Panes.Sum(p => p.Tabs.Count));
        Assert.Equal(new[] { "Temp", "グループ C" }, w.Groups.Select(g => g.Name).ToArray());
        Assert.Equal(2, w.ActiveGroup);

        Assert.Null(w.Groups[0].Color);
        Assert.False(w.Groups[0].Locked);
        Assert.Equal("#ff0000", w.Groups[1].Color);
        Assert.True(w.Groups[1].Locked);
        Assert.Equal(new[] { 1, 1, 1, 1, 2 }, w.Panes.Select(p => p.Group).ToArray());
        Assert.Equal(new[] { 0, 1, 1, 0, 1 }, w.Panes.Select(p => p.SelectedIndex).ToArray());
    }

    [Fact]
    public void Parse_PercentAndZero_RectParsed()
    {
        var w = ParseFixture();
        var first = w.Panes[0].Rect;   // Left="50%" Top="49.84%" Width="50%" Height="50.16%"
        Assert.Equal(0.5, first.Left, 6);
        Assert.Equal(0.4984, first.Top, 6);
        Assert.Equal(0.5, first.Width, 6);
        Assert.Equal(0.5016, first.Height, 6);

        var second = w.Panes[1].Rect;  // Left="0" Top="0"
        Assert.Equal(0.0, second.Left);
        Assert.Equal(0.0, second.Top);

        var full = w.Panes[4].Rect;    // 100%
        Assert.Equal(1.0, full.Width, 6);
        Assert.Equal(1.0, full.Height, 6);
    }

    [Fact]
    public void Parse_LogAndLogIndex()
    {
        var w = ParseFixture();
        var tab = w.Panes[0].Tabs[0];
        Assert.Equal(@"K:\Dept\ProjA", tab.Path);
        Assert.True(tab.Locked);
        Assert.Equal(3, tab.Log.Count);
        Assert.Equal(new[] { @"K:\Dept\ProjA", "作業メモ", @"K:\Dept\ProjA\Sub" }, tab.Log.ToArray());
        Assert.Equal(0, tab.LogIndex);

        var unc = w.Panes[2].Tabs[0];
        Assert.Equal(1, unc.LogIndex);
        Assert.Equal(ViewMode.Icons, unc.ViewMode);
        Assert.Equal("*.pdf", unc.Filter);

        var noLog = w.Panes[1].Tabs[0];
        Assert.Empty(noLog.Log);
        Assert.Equal(0, noLog.LogIndex);
        Assert.Equal("", noLog.Filter);
    }

    [Fact]
    public void Parse_UnknownRectForm_YieldsNaN()
    {
        const string xml = "<TablacusExplorer><Ctrl Type=\"196608\" Left=\"10px\" Top=\"0\" Width=\"50%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\\"/></Ctrl><Group Index=\"1\"><Item Name=\"A\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        using var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xml));
        var w = TablacusWindowParser.Parse(s);
        Assert.True(double.IsNaN(w.Panes[0].Rect.Left));
        Assert.Equal(0.0, w.Panes[0].Rect.Top);
    }
}
