namespace TndFinder.Core.Theme;

/// <summary>
/// WCAG 2 のコントラスト比 (相対輝度) と、半透明の色を下の面に重ねた色。配色トークンの文字が読めることを単体テストで主張し、
/// 確認用ハーネスが画素の期待の色をトークンから計算するために使う。色はすべて 0xAARRGGBB。
/// </summary>
public static class ContrastMath
{
    /// <summary>
    /// 前景と背景 (どちらも不透明 0xFFRRGGBB) のコントラスト比。1 (同じ色) から 21 (黒と白)。前景と背景を入れ替えても同じ。
    /// 半透明の色は比を持たないので受け付けない (先に <see cref="Over"/> で下の面に重ねる)。
    /// </summary>
    public static double Ratio(uint foreground, uint background)
    {
        RequireOpaque(foreground, nameof(foreground));
        RequireOpaque(background, nameof(background));
        var a = RelativeLuminance(foreground);
        var b = RelativeLuminance(background);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>
    /// 半透明の色 <paramref name="argb"/> を不透明の面 <paramref name="under"/> に 1 回重ねた色 (0xFFRRGGBB)。α = FF なら前景、00 なら下の面。
    /// WPF の描画と同じ丸め方にする (確認用ハーネスが画素をこの値と厳密に比べるため): sRGB の値のまま、前景に α を掛けた値 (乗算済みのアルファ) を
    /// 先に 8 ビットへ丸めてから、下の面の (255 − α) / 255 を足して丸める。round((前景 × α + 下 × (255 − α)) / 255) と 1 ずれることがある
    /// (例: ダークの accent-tint を surface に重ねると、こちらは #324254、一度に丸めると #314255)。
    /// </summary>
    public static uint Over(uint argb, uint under)
    {
        RequireOpaque(under, nameof(under));
        var alpha = argb >> 24;
        var result = 0xFF000000u;
        foreach (var shift in new[] { 16, 8, 0 })
        {
            var f = (argb >> shift) & 0xFF;
            var b = (under >> shift) & 0xFF;
            var premultiplied = (f * alpha + 127) / 255;
            var mixed = (premultiplied * 255 + b * (255 - alpha) + 127) / 255;
            result |= mixed << shift;
        }
        return result;
    }

    private static void RequireOpaque(uint argb, string name)
    {
        if (argb >> 24 != 0xFF)
        {
            throw new ArgumentException($"不透明の色 (0xFFRRGGBB) ではありません: #{argb:X8}。半透明の色は Over で下の面に重ねてから使います", name);
        }
    }

    private static double RelativeLuminance(uint argb)
    {
        var r = Linear((argb >> 16) & 0xFF);
        var g = Linear((argb >> 8) & 0xFF);
        var b = Linear(argb & 0xFF);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double Linear(uint channel)
    {
        var c = channel / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }
}
