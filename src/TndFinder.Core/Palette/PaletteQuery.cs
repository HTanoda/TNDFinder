namespace TndFinder.Core.Palette;

/// <summary>検索の窓の相手。</summary>
public enum PaletteMode { Tabs, Commands, Favorites }

/// <summary>欄の文字を、相手と語に切り出した物。</summary>
public readonly record struct PaletteQuery(PaletteMode Mode, IReadOnlyList<string> Terms)
{
    /// <summary>先頭の 1 文字 (前に空白が在れば、先頭の文字として扱わない) で相手を決め、残りを空白で語に区切る。</summary>
    public static PaletteQuery Parse(string? text)
    {
        text ??= "";
        var mode = PaletteMode.Tabs;
        if (text.Length > 0)
        {
            if (text[0] is '>' or '＞') mode = PaletteMode.Commands;
            else if (text[0] is '/' or '／') mode = PaletteMode.Favorites;
        }
        var rest = mode == PaletteMode.Tabs ? text : text[1..];
        return new(mode, rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
