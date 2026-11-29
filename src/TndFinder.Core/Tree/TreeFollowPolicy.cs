namespace TndFinder.Core.Tree;

/// <summary>
/// フォルダーツリーの追従 (アクティブなタブの場所を選ぶ) で、まだ読んでいない節の子を読みに行ってよいかの判定 (純粋関数)。
/// </summary>
public static class TreeFollowPolicy
{
    /// <summary>追従の途中で、まだ読んでいない節の子を読んでよいか。</summary>
    /// <param name="isLocalFixed">根がローカルの固定ディスク。</param>
    /// <param name="rootState">根の接続状態: true = つながっている、false = 切断、null = 不明。</param>
    /// <param name="followLoadsNetwork">設定 Tree.FollowLoadsNetwork。</param>
    /// <remarks>
    /// 切断なら常に false。ローカルの固定ディスクは切断でなければ true (状態不明でも: 監視役はローカルを調べない)。
    /// それ以外 (ネットワーク・取り外し可能) は、設定がオンで、かつ根が「つながっている」と分かっているときだけ true
    /// (読み込み自体はワーカーで、UI スレッドは待たない)。
    /// </remarks>
    public static bool MayLoad(bool isLocalFixed, bool? rootState, bool followLoadsNetwork)
    {
        if (rootState == false)
        {
            return false;
        }
        if (isLocalFixed)
        {
            return true;
        }
        return followLoadsNetwork && rootState == true;
    }

    /// <summary>
    /// 追従で、読み済みの親の子に次の区切りが無かったとき、その親を 1 回読み直してよいか (0.2.4 設計 5.1)。
    /// </summary>
    /// <param name="mayLoad">まだ読んでいない親を読んでよいか (<see cref="MayLoad"/> の答え。同じ条件のときだけ読み直す)。</param>
    /// <param name="parentHasMore">親の子の末尾が「…さらに N 件」(上限で切った親は、読み直さずにパスから節を作って進む)。</param>
    /// <param name="missedRecently">同じ親・同じ名前で、少し前 (<see cref="FollowMissMemo.Window"/>) に読み直しても見つからなかった。</param>
    public static bool MayReload(bool mayLoad, bool parentHasMore, bool missedRecently) => mayLoad && !parentHasMore && !missedRecently;
}
