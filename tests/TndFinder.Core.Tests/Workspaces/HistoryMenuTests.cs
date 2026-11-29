using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

public class HistoryMenuTests
{
    private static List<string> History(int count) => Enumerable.Range(0, count).Select(i => $@"C:\h{i}").ToList();

    [Fact]
    public void Window_FewerThanMax_AllNewestFirst()
    {
        var w = HistoryMenu.Window(History(5), 2, 20);
        Assert.Equal(new[] { 4, 3, 2, 1, 0 }, w);
    }

    [Fact]
    public void Window_AtEnd_LatestTwenty()
    {
        var w = HistoryMenu.Window(History(100), 99, 20);
        Assert.Equal(Enumerable.Range(80, 20).Reverse(), w);
    }

    [Fact]
    public void Window_AtStart_FirstTwentyIncludingCurrent()
    {
        var w = HistoryMenu.Window(History(100), 0, 20);
        Assert.Equal(Enumerable.Range(0, 20).Reverse(), w);
        Assert.Contains(0, w);
    }

    [Fact]
    public void Window_InMiddle_CentredOnCurrent()
    {
        var w = HistoryMenu.Window(History(100), 50, 20);
        Assert.Equal(20, w.Count);
        Assert.Equal(60, w[0]);
        Assert.Equal(41, w[^1]);
        Assert.Contains(50, w);
        Assert.Contains(49, w); // 戻る先
        Assert.Contains(51, w); // 進む先
    }

    [Fact]
    public void Window_Empty_IsEmpty()
    {
        Assert.Empty(HistoryMenu.Window(new List<string>(), 0, 20));
    }
}
