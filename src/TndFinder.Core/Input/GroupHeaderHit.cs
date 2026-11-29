namespace TndFinder.Core.Input;

/// <summary>見出しの行のどこを押したか (0.2.5 設計 4.3「マウス」)。</summary>
public enum GroupHeaderPart
{
    /// <summary>見出しの行の外。</summary>
    None,

    /// <summary>開閉の印 (当たりは見た目より広い: 行の左端から印の右 4 px まで、行の高さいっぱい)。</summary>
    Chevron,

    /// <summary>見出しの、印でない所。</summary>
    Body,
}

/// <summary>見出しの押下・放しで一覧がすること。</summary>
public enum GroupHeaderAction
{
    None,
    Toggle,
    SelectGroup,
    AddGroupToSelection,
    ClearSelection,
}

/// <summary>
/// 見出しの行の当たりと、押下・放しの答え (0.2.5 設計 4.3、利用者の求め: エクスプローラーに合わせる)。
/// 印の押下は押すたびに開閉、印でない所のクリック (押して、動かさずに離す) はグループの全選択 (Ctrl で足す、畳んでいれば選択を外すだけ)、
/// 2 回目の押下 (ダブルクリック) は開閉。1 回目のクリックは待たずに効く。
/// </summary>
public static class GroupHeaderHit
{
    /// <summary>印の当たりを、見た目の印の右端から右へ広げる幅。</summary>
    public const double ChevronSlop = 4;

    /// <summary>
    /// 見出しの行の中の横の位置 <paramref name="x"/> (行の左端から) がどこか。<paramref name="chevronRight"/> は行の左端から印の右端まで。
    /// 開閉が効かない (<paramref name="canCollapse"/> = false。印が出ていない) ときは、どこも <see cref="GroupHeaderPart.Body"/>。
    /// 行の外かどうかは呼ぶ側が先に決める。
    /// </summary>
    public static GroupHeaderPart PartAt(double x, double chevronRight, bool canCollapse) =>
        canCollapse && x <= chevronRight + ChevronSlop ? GroupHeaderPart.Chevron : GroupHeaderPart.Body;

    /// <summary>押したとき: 印は回数に依らず開閉。印でない所は 2 回目の押下だけ開閉 (開閉が効くとき)。ほかは何もしない (離したときに決める)。</summary>
    public static GroupHeaderAction OnPress(GroupHeaderPart part, int clickCount, bool canCollapse) =>
        canCollapse && (part == GroupHeaderPart.Chevron || (part == GroupHeaderPart.Body && clickCount == 2))
            ? GroupHeaderAction.Toggle
            : GroupHeaderAction.None;

    /// <summary>
    /// 押して、動かさずに同じ見出しの上で離したとき (矩形選択は始まっていない): 印でない所なら、畳んでいれば選択を外す、
    /// 開いていて Ctrl ならグループを今の選択に足す、Ctrl なしならグループを選ぶ。印は何もしない (押したときに開閉した)。
    /// </summary>
    public static GroupHeaderAction OnClickRelease(GroupHeaderPart part, bool collapsed, bool ctrl) =>
        part != GroupHeaderPart.Body ? GroupHeaderAction.None
        : collapsed ? GroupHeaderAction.ClearSelection
        : ctrl ? GroupHeaderAction.AddGroupToSelection
        : GroupHeaderAction.SelectGroup;
}
