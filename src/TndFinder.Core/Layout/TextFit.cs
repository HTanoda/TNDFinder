namespace TndFinder.Core.Layout;

/// <summary>
/// 文字が置き場所に収まらず省略・切れているか (ui-refresh Task 11)。測る側 (WPF の <c>FormattedText</c>) は App にあり、ここは数の比べ方だけ。
/// </summary>
public static class TextFit
{
    /// <summary>必要な長さが、使える長さを許容 (既定 0.5 DIP。丸めの誤差) より超えていれば true。</summary>
    public static bool IsClipped(double needed, double available, double tolerance = 0.5) => needed > available + tolerance;
}
