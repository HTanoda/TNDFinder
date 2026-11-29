namespace TndFinder.Core.Tree;

/// <summary>ツリーの追従のあとの横のスクロール位置 (純粋関数。ui-refresh 設計 5.4)。</summary>
public static class TreeFollowMath
{
    /// <summary>
    /// 追従で選んだ行の横のスクロール位置。<paramref name="barX"/> = 行の選択の縦棒の左端、<paramref name="rowRight"/> = 名前の右端
    /// (どちらもスクロールの中身の座標。今の横の位置に依らない)、<paramref name="viewportWidth"/> = 表示域の幅。
    /// <c>min(max(0, barX - margin), max(0, rowRight - viewportWidth))</c>: 行の全体が収まるなら 0 (動かさない)、
    /// 収まらなければ名前の右端が見える所まで。ただし縦棒の左に <paramref name="margin"/> を残す位置より先へは動かさない。
    /// 表示域の幅が 0 以下 (まだ並べていない) なら 0。
    /// </summary>
    public static double HorizontalOffset(double barX, double rowRight, double viewportWidth, double margin = 8)
    {
        if (!(viewportWidth > 0))
        {
            return 0;
        }
        return Math.Min(Math.Max(0, barX - margin), Math.Max(0, rowRight - viewportWidth));
    }
}
