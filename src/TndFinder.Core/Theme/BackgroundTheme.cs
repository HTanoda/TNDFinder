namespace TndFinder.Core.Theme;

/// <summary>
/// 背景の色のテーマ (UI 仕様書「テーマカラー（背景の色）」、設定 <c>appearance.background</c>)。ライト / ダークとは独立で、変わるのは
/// chrome / base / surface の 3 つだけ (<see cref="DesignTokens.Get(Token, bool, BackgroundTheme)"/>)。
/// </summary>
public enum BackgroundTheme
{
    Default,
    Blue,
    Seafoam,
    Green,
    Iris,
    Rose,
    Gold,
}

/// <summary>背景の色のテーマの、設定ファイルの名前・画面の名前との対応。</summary>
public static class BackgroundThemes
{
    /// <summary>設定の既定値 (<c>appearance.background</c> の <c>"default"</c>)。</summary>
    public const string DefaultName = "default";

    /// <summary>並び (設定画面の見本の順)。</summary>
    public static IReadOnlyList<BackgroundTheme> All { get; } = Enum.GetValues<BackgroundTheme>();

    /// <summary>設定ファイルの名前から。知らない名前・空・null は <see cref="BackgroundTheme.Default"/>。</summary>
    public static BackgroundTheme Parse(string? name)
    {
        var key = name?.Trim();
        return All.FirstOrDefault(t => string.Equals(NameOf(t), key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>設定ファイルに書く名前 (小文字)。</summary>
    public static string NameOf(BackgroundTheme theme) => theme switch
    {
        BackgroundTheme.Default => DefaultName,
        BackgroundTheme.Blue => "blue",
        BackgroundTheme.Seafoam => "seafoam",
        BackgroundTheme.Green => "green",
        BackgroundTheme.Iris => "iris",
        BackgroundTheme.Rose => "rose",
        BackgroundTheme.Gold => "gold",
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, null),
    };

    /// <summary>画面に出す名前 (見本の下・読み上げ。仕様書のテーマ名)。</summary>
    public static string DisplayName(BackgroundTheme theme) => theme switch
    {
        BackgroundTheme.Default => "既定",
        BackgroundTheme.Blue => "ブルー",
        BackgroundTheme.Seafoam => "シーフォーム",
        BackgroundTheme.Green => "グリーン",
        BackgroundTheme.Iris => "アイリス",
        BackgroundTheme.Rose => "ローズ",
        BackgroundTheme.Gold => "イエローゴールド",
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, null),
    };
}
