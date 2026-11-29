using TndFinder.Core.Theme;

namespace TndFinder.Core.Tests.Theme;

public class BackgroundThemeTests
{
    /// <summary>
    /// UI 仕様書 (docs/ui/TND_Finder_UI_spec.md) の「テーマカラー（背景の色）」の 2 つの表 (ライト / ダーク) を 1 行ずつ写したもの (chrome / base / surface、0xRRGGBB)。
    /// 値を変えるときは仕様書と同時に直す。
    /// </summary>
    private static readonly (BackgroundTheme Theme, bool Dark, uint Chrome, uint Base, uint Surface)[] Table =
    {
        (BackgroundTheme.Default, false, 0xF3F4F6, 0xF3F4F6, 0xFFFFFF),
        (BackgroundTheme.Blue, false, 0xCFE0F5, 0xEDF3FB, 0xFBFDFF),
        (BackgroundTheme.Seafoam, false, 0xC9E8E6, 0xECF7F6, 0xFAFEFD),
        (BackgroundTheme.Green, false, 0xD3E8D2, 0xEFF7EE, 0xFBFEFB),
        (BackgroundTheme.Iris, false, 0xDEDAF3, 0xF3F1FB, 0xFDFCFF),
        (BackgroundTheme.Rose, false, 0xF6D3E0, 0xFCEFF4, 0xFFFCFD),
        (BackgroundTheme.Gold, false, 0xF5E6B8, 0xFDF7E6, 0xFFFEF9),
        (BackgroundTheme.Default, true, 0x1B1D21, 0x1B1D21, 0x25272C),
        (BackgroundTheme.Blue, true, 0x14233C, 0x1B2536, 0x243044),
        (BackgroundTheme.Seafoam, true, 0x11302F, 0x18292A, 0x213535),
        (BackgroundTheme.Green, true, 0x17301B, 0x1B2A1E, 0x243527),
        (BackgroundTheme.Iris, true, 0x25224A, 0x23223A, 0x2D2C47),
        (BackgroundTheme.Rose, true, 0x3D1B2C, 0x2E1F28, 0x3A2833),
        (BackgroundTheme.Gold, true, 0x352C12, 0x2B2618, 0x363022),
    };

    public static IEnumerable<object[]> TableRows() => Table.Select(r => new object[] { r.Theme, r.Dark, r.Chrome, r.Base, r.Surface });

    [Theory]
    [MemberData(nameof(TableRows))]
    public void Chrome_base_and_surface_follow_the_spec_table(BackgroundTheme theme, bool dark, uint chrome, uint baseColor, uint surface)
    {
        // 不透明 (FF) で、表の値
        Assert.Equal($"#{0xFF000000u | chrome:X8}", $"#{DesignTokens.Get(Token.Chrome, dark, theme):X8}");
        Assert.Equal($"#{0xFF000000u | baseColor:X8}", $"#{DesignTokens.Get(Token.Base, dark, theme):X8}");
        Assert.Equal($"#{0xFF000000u | surface:X8}", $"#{DesignTokens.Get(Token.Surface, dark, theme):X8}");
    }

    [Fact]
    public void The_table_lists_every_theme_in_light_and_dark_once()
    {
        foreach (var dark in new[] { false, true })
        {
            Assert.Equal(BackgroundThemes.All, Table.Where(r => r.Dark == dark).Select(r => r.Theme));
        }
    }

    [Fact]
    public void The_default_theme_is_the_token_table()
    {
        foreach (var token in Enum.GetValues<Token>())
        {
            foreach (var dark in new[] { false, true })
            {
                Assert.Equal(DesignTokens.Get(token, dark), DesignTokens.Get(token, dark, BackgroundTheme.Default));
            }
        }
    }

    /// <summary>仕様書: 「テーマカラーで変わるのは chrome／base／surface の3つだけ」(accent、文字、ピン・ロック・フォルダー・接続中、半透明のトークンも同じ値)。</summary>
    [Fact]
    public void Only_chrome_base_and_surface_change_with_the_theme()
    {
        var varying = new HashSet<Token>();
        foreach (var theme in BackgroundThemes.All)
        {
            foreach (var dark in new[] { false, true })
            {
                foreach (var token in Enum.GetValues<Token>())
                {
                    if (DesignTokens.Get(token, dark, theme) != DesignTokens.Get(token, dark))
                    {
                        varying.Add(token);
                    }
                }
            }
        }
        Assert.Equal(new[] { Token.Chrome, Token.Base, Token.Surface }, varying.OrderBy(t => t));
    }

    [Theory]
    [InlineData("default", BackgroundTheme.Default)]
    [InlineData("blue", BackgroundTheme.Blue)]
    [InlineData("seafoam", BackgroundTheme.Seafoam)]
    [InlineData("green", BackgroundTheme.Green)]
    [InlineData("iris", BackgroundTheme.Iris)]
    [InlineData("rose", BackgroundTheme.Rose)]
    [InlineData("gold", BackgroundTheme.Gold)]
    [InlineData(" Blue ", BackgroundTheme.Blue)]
    [InlineData("ROSE", BackgroundTheme.Rose)]
    public void Parse_reads_the_setting_names(string name, BackgroundTheme expected)
    {
        Assert.Equal(expected, BackgroundThemes.Parse(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("purple")]
    [InlineData("Blue2")]
    [InlineData("3")]
    [InlineData("gray")]
    public void Unknown_names_are_the_default(string? name)
    {
        Assert.Equal(BackgroundTheme.Default, BackgroundThemes.Parse(name));
    }

    [Fact]
    public void Names_round_trip_and_are_lower_case()
    {
        Assert.Equal(new[] { "default", "blue", "seafoam", "green", "iris", "rose", "gold" }, BackgroundThemes.All.Select(BackgroundThemes.NameOf));
        foreach (var theme in BackgroundThemes.All)
        {
            Assert.Equal(theme, BackgroundThemes.Parse(BackgroundThemes.NameOf(theme)));
        }
        Assert.Equal(BackgroundThemes.DefaultName, BackgroundThemes.NameOf(BackgroundTheme.Default));
    }

    [Fact]
    public void Display_names_follow_the_spec()
    {
        Assert.Equal(new[] { "既定", "ブルー", "シーフォーム", "グリーン", "アイリス", "ローズ", "イエローゴールド" },
            BackgroundThemes.All.Select(BackgroundThemes.DisplayName));
    }
}
