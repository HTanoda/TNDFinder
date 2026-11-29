namespace TndFinder.Core.Tree;

/// <summary>
/// フォルダーツリーの子を出すかの判定 (純粋関数。0.2.4 設計 4.3、K05)。節は読んだ子を全部持ち、平らな一覧にはこの判定で見える子だけを見せる。
/// </summary>
public static class TreeChildVisibility
{
    /// <summary>子の行を出すか。</summary>
    /// <param name="showHidden">設定 <c>list.showHidden</c> (隠しファイルと隠しフォルダーを表示する)。</param>
    /// <param name="isHiddenItem">子が隠す項目か (<see cref="TndFinder.Core.Listing.ItemFade.IsHiddenItem"/>。属性が分からない子は false)。</param>
    /// <param name="forced">アクティブなタブの場所までの道筋にあるので、設定が非表示でも出す。</param>
    public static bool IsVisible(bool showHidden, bool isHiddenItem, bool forced) => showHidden || !isHiddenItem || forced;
}
