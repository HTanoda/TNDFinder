using System.Text;
using System.Text.Json;
using TndFinder.Core.Interop;

namespace TndFinder.Core.Tests.Interop;

public class TabListMessageTests
{
    private static readonly DateTimeOffset T = new(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(9));

    private static JsonElement Parse(byte[] message)
    {
        Assert.Equal(TabListMessage.EndOfMessage, message[^1]);
        Assert.Equal(message.Length - 1, Array.IndexOf(message, TabListMessage.EndOfMessage));
        return JsonDocument.Parse(message.AsMemory(0, message.Length - 1)).RootElement;
    }

    [Fact]
    public void WritesOnlyTheFourFields()
    {
        var root = Parse(TabListMessage.Encode(new[] { new TabListRow("見本", @"C:\見本\a", "親", T) }));
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal(1, root.GetProperty("total").GetInt32());
        var tab = Assert.Single(root.GetProperty("tabs").EnumerateArray());
        Assert.Equal(new[] { "name", "path", "group", "lastActivated" }, tab.EnumerateObject().Select(p => p.Name));
        Assert.Equal("見本", tab.GetProperty("name").GetString());
        Assert.Equal(@"C:\見本\a", tab.GetProperty("path").GetString());
        Assert.Equal("親", tab.GetProperty("group").GetString());
        Assert.Equal(T.ToUnixTimeMilliseconds(), tab.GetProperty("lastActivated").GetInt64());
    }

    [Fact]
    public void NewestFirst_NeverUsedIsZeroAndLast()
    {
        var root = Parse(TabListMessage.Encode(new[]
        {
            new TabListRow("never", "a", "", default),
            new TabListRow("old", "b", "", T),
            new TabListRow("new", "c", "", T.AddMinutes(1)),
        }));
        var tabs = root.GetProperty("tabs").EnumerateArray().ToList();
        Assert.Equal(new[] { "new", "old", "never" }, tabs.Select(t => t.GetProperty("name").GetString()));
        Assert.Equal(0, tabs[2].GetProperty("lastActivated").GetInt64());
    }

    [Fact]
    public void JapaneseStaysReadable_ControlCharactersAreEscaped()
    {
        var message = TabListMessage.Encode(new[] { new TabListRow("見\0本\n", "", "", T) });
        Assert.Contains("見", Encoding.UTF8.GetString(message));
        Assert.Equal("見\0本\n", Parse(message).GetProperty("tabs")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Empty_IsAnEmptyList() =>
        Assert.Equal(0, Parse(TabListMessage.Encode(Array.Empty<TabListRow>())).GetProperty("tabs").GetArrayLength());

    [Fact]
    public void OverTheLimit_KeepsTheNewestAndReportsTheTotal()
    {
        var rows = Enumerable.Range(0, TabListMessage.MaxTabs + 2).Select(i => new TabListRow($"{i}", "", "", T.AddSeconds(i))).ToList();
        var root = Parse(TabListMessage.Encode(rows));
        Assert.Equal(rows.Count, root.GetProperty("total").GetInt32());
        Assert.Equal(TabListMessage.MaxTabs, root.GetProperty("tabs").GetArrayLength());
        Assert.Equal($"{rows.Count - 1}", root.GetProperty("tabs")[0].GetProperty("name").GetString());
    }
}
