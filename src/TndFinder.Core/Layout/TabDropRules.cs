using TndFinder.Core.Theme;

namespace TndFinder.Core.Layout;

/// <summary>
/// 子タブをドラッグして離した (動かしている) ポインターの区画 (0.2.3 Task 12、設計書 2026-11-16 の 5.3 の 5)。画面の要素から区画を決めるのは App の
/// <c>TabStrip</c> の 1 か所で、ここは区画から何をするかだけを決める。
/// </summary>
public enum TabDropZone
{
    /// <summary>自分のペインのタブの帯 (上下 <see cref="DesignTokens.DragBandMargin"/> までを含む)。</summary>
    OwnStrip,

    /// <summary>同じ親タブの、ほかの見えるペインのタブの帯 (上下の余白を含む)。</summary>
    OtherStrip,

    /// <summary>同じ親タブの、ほかの見えるペインの帯以外の所 (アドレスの行・一覧)。</summary>
    OtherPaneBody,

    /// <summary>自分のペインの帯以外の所。</summary>
    OwnPaneBody,

    /// <summary>窓の中の、ペインでない所 (タイトルバー・サイドバーなど)。</summary>
    Elsewhere,

    /// <summary>窓の根の外。</summary>
    OutsideWindow,
}

/// <summary>区画で行うこと。</summary>
public enum TabDropAction
{
    /// <summary>帯の線の位置へ並べ替える・移す (線を出す)。</summary>
    MoveToLine,

    /// <summary>そのペインの末尾へ移す (ピン留めはピン留めの範囲の末尾。ペインの枠を強調する)。</summary>
    MoveToEndOfPane,

    /// <summary>取りやめ (線も枠も出さない。写しは元の場所へ戻る)。</summary>
    Cancel,
}

/// <summary>タブを落とす先の決まり (画面に依らない部分)。</summary>
public static class TabDropRules
{
    /// <summary>帯の上 (自分・相手) は線の位置へ、相手のペインの帯以外は末尾へ、ほかは取りやめ。</summary>
    public static TabDropAction ActionFor(TabDropZone zone) => zone switch
    {
        TabDropZone.OwnStrip or TabDropZone.OtherStrip => TabDropAction.MoveToLine,
        TabDropZone.OtherPaneBody => TabDropAction.MoveToEndOfPane,
        _ => TabDropAction.Cancel,
    };

    /// <summary>縦の位置 <paramref name="y"/> が、帯 (<paramref name="stripTop"/>〜<paramref name="stripBottom"/>) の上下 <see cref="DesignTokens.DragBandMargin"/> までの中か (端を含む)。</summary>
    public static bool InBand(double stripTop, double stripBottom, double y) =>
        y >= stripTop - DesignTokens.DragBandMargin && y <= stripBottom + DesignTokens.DragBandMargin;

    /// <summary>帯の外から帯までの縦の距離 (帯の中は 0)。</summary>
    public static double DistanceTo(double stripTop, double stripBottom, double y) =>
        y < stripTop ? stripTop - y : y > stripBottom ? y - stripBottom : 0;

    /// <summary>
    /// <paramref name="y"/> が入っている帯 (<see cref="InBand"/>) のうち、帯そのものまでの縦の距離 (<see cref="DistanceTo"/>) が一番近い物の位置。どれにも入っていなければ -1。
    /// 同じ距離なら前の物 (呼び出し側は自分の帯を先頭に置く: 自分の帯が勝つ)。帯どうしの余白が重なるのは、2×2 の下のペインの帯が上のペインの一覧のすぐ下にあるときなど。
    /// 横の位置 (ポインターがその帯のペインの幅の中か) は呼び出し側が先に選ぶ。
    /// </summary>
    public static int PickBand(IReadOnlyList<(double Top, double Bottom)> bands, double y)
    {
        var best = -1;
        var bestDistance = double.PositiveInfinity;
        for (var i = 0; i < bands.Count; i++)
        {
            var (top, bottom) = bands[i];
            if (!InBand(top, bottom, y))
            {
                continue;
            }
            var d = DistanceTo(top, bottom, y);
            if (d < bestDistance)
            {
                best = i;
                bestDistance = d;
            }
        }
        return best;
    }
}
