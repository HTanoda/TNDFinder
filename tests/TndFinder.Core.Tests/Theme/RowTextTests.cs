using TndFinder.Core.Theme;

namespace TndFinder.Core.Tests.Theme;

public class RowTextTests
{
    /// <summary>2026-11-14 の利用者の方針 2: ホバー中の行では text-3 の文字を text-2、選択中の行では text-1 (選択がホバーより勝つ)。</summary>
    [Theory]
    [InlineData(false, false, Token.Text3)]
    [InlineData(true, false, Token.Text2)]
    [InlineData(false, true, Token.Text1)]
    [InlineData(true, true, Token.Text1)]
    public void Faded_text_follows_the_row_state(bool hovered, bool selected, Token expected)
    {
        Assert.Equal(expected, RowText.Faded(hovered, selected));
    }

    /// <summary>方針のあと、ホバーと選択の地の上には text-3 が乗らない。ホバーの上の text-2・選択の上の text-1 は、どのテーマでも 4.5 以上。</summary>
    [Fact]
    public void The_faded_text_on_hover_and_selection_is_readable_in_every_theme()
    {
        foreach (var theme in BackgroundThemes.All)
        {
            foreach (var dark in new[] { false, true })
            {
                foreach (var under in new[] { Token.Surface, Token.Base })
                {
                    var ground = DesignTokens.Get(under, dark, theme);
                    var hover = ContrastMath.Over(DesignTokens.Get(Token.Hover, dark, theme), ground);
                    var tint = ContrastMath.Over(DesignTokens.Get(Token.AccentTint, dark, theme), ground);
                    var subtle = ContrastMath.Over(DesignTokens.Get(Token.Subtle, dark, theme), ground);
                    var onHover = ContrastMath.Ratio(DesignTokens.Get(RowText.Faded(true, false), dark, theme), hover);
                    var onTint = ContrastMath.Ratio(DesignTokens.Get(RowText.Faded(false, true), dark, theme), tint);
                    var onSubtle = ContrastMath.Ratio(DesignTokens.Get(RowText.Faded(false, true), dark, theme), subtle);
                    Assert.True(onHover >= 4.5 && onTint >= 4.5 && onSubtle >= 4.5,
                        $"{theme} dark={dark} on {under}: hover {onHover:F2} / selection tint {onTint:F2} / inactive selection {onSubtle:F2}");
                }
            }
        }
    }
}
