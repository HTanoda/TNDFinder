using TndFinder.Core.Palette;

namespace TndFinder.Core.Tests.Palette;

public class PaletteQueryTests
{
    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("   ")]
    public void Empty_is_tabs_without_terms(string? text)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Tabs, q.Mode);
        Assert.Empty(q.Terms);
    }

    [Theory]
    [InlineData("2026 見積")]
    [InlineData("2026　見積")]
    public void Plain_text_is_tabs_split_on_half_and_full_width_spaces(string text)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Tabs, q.Mode);
        Assert.Equal(new[] { "2026", "見積" }, q.Terms);
    }

    [Fact]
    public void Tabs_and_newlines_also_separate_terms()
    {
        var q = PaletteQuery.Parse("2026\t見積\n控え");
        Assert.Equal(PaletteMode.Tabs, q.Mode);
        Assert.Equal(new[] { "2026", "見積", "控え" }, q.Terms);
    }

    [Theory]
    [InlineData(">")]
    [InlineData("＞")]
    public void Lone_greater_than_is_commands_without_terms(string text)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Commands, q.Mode);
        Assert.Empty(q.Terms);
    }

    [Theory]
    [InlineData("> 名前 変更", "名前", "変更")]
    [InlineData(">名前", "名前", null)]
    public void Greater_than_prefix_is_commands_with_the_rest_as_terms(string text, string first, string? second)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Commands, q.Mode);
        Assert.Equal(second is null ? new[] { first } : new[] { first, second }, q.Terms);
    }

    [Theory]
    [InlineData("/共通")]
    [InlineData("／共通")]
    public void Slash_prefix_is_favorites(string text)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Favorites, q.Mode);
        Assert.Equal(new[] { "共通" }, q.Terms);
    }

    [Theory]
    [InlineData(" >名前", ">名前")]
    [InlineData("a>b", "a>b")]
    [InlineData("業務/共通", "業務/共通")]
    public void Prefix_char_not_at_the_very_start_is_an_ordinary_character(string text, string term)
    {
        var q = PaletteQuery.Parse(text);
        Assert.Equal(PaletteMode.Tabs, q.Mode);
        Assert.Equal(new[] { term }, q.Terms);
    }
}
