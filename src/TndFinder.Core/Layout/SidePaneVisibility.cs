namespace TndFinder.Core.Layout;

/// <summary>左ペイン (フォルダー ツリー / お気に入り) を出すかの決まり (親タブごとに覚える機能 R07。設計書 5.2)。</summary>
public static class SidePaneVisibility
{
    /// <summary>
    /// 機能がオフならいつも出さない。親タブごとがオンで、その親タブが値を覚えていれば、その値。それ以外は全体の値。
    /// </summary>
    public static bool Shown(bool featureOn, bool perGroup, bool? remembered, bool globalVisible) =>
        featureOn && (perGroup && remembered is { } v ? v : globalVisible);
}
