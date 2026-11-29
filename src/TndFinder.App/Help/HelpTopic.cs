namespace TndFinder.App.Help;

/// <summary>「使い方」の窓の右の面に並べる部品 1 つ (設計書 2026-11-22 の 5.3。型ごとの DataTemplate は <see cref="Views.HelpWindow"/> の根に在る)。</summary>
public abstract record HelpBlock;

/// <summary>小見出し (14、SemiBold)。</summary>
public sealed record HelpHeading(string Text) : HelpBlock;

/// <summary>文 (13、行の高さ 20)。</summary>
public sealed record HelpText(string Text) : HelpBlock;

/// <summary>箇条書き (行頭に「・」)。</summary>
public sealed record HelpBullets(IReadOnlyList<string> Lines) : HelpBlock;

/// <summary>絵 (<c>Assets/Help/</c> の PNG。本体の DLL に埋め込む)。<see cref="Description"/> は読み上げの名前。</summary>
public sealed record HelpImage(string File, string Description) : HelpBlock
{
    /// <summary>アセンブリを名指しする形 (確認用ハーネスでは <c>pack://application:,,,/</c> が入口の UiShots を指すため)。</summary>
    public string Source => "/TndFinder;component/Assets/Help/" + File;
}

/// <summary>目次の 1 項目。</summary>
public sealed record HelpTopic(string Title, IReadOnlyList<HelpBlock> Blocks)
{
    /// <summary>読み上げ・UI オートメーションの名前 (左の目次の項目)。</summary>
    public override string ToString() => Title;
}
