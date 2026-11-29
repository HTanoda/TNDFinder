namespace TndFinder.Core.Layout;

/// <summary>重ね層の中身を基準のどちらの角にそろえるか (<see cref="OverlayPlacement.Place"/>)。</summary>
public enum OverlayAlign
{
    /// <summary>基準の下に、左端をそろえる (ペインの「＋」。WPF の Popup の Placement="Bottom" と同じ)。</summary>
    BottomLeft,

    /// <summary>基準の下に、右端をそろえる (「他 N ▾」のタブの一覧)。</summary>
    BottomRight,

    /// <summary>基準の上端 + すき間 に、左右の中央をそろえる (検索の窓)。上へは返さず、高さを層の下端までに詰める。</summary>
    TopCenter,
}

/// <summary>重ね層の座標の矩形 (DIP)。</summary>
public readonly record struct OverlayBox(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;
}

/// <summary><see cref="OverlayPlacement.Place"/> の結果: 中身の左上と、中身に使える最大の高さ。<paramref name="Above"/> は基準の上へ返したとき true。</summary>
public readonly record struct OverlaySpot(double Left, double Top, double MaxHeight, bool Above);

/// <summary>
/// 窓の中の重ね層 (feedback-3 H10) に出す中身の位置の計算。WPF の要素に依存しない。
/// 規則: 基準の下 (すき間 <c>gap</c>) に置く。下に入らなければ上へ返す (中身の下端を基準の上端 - すき間に)。どちらにも入らなければ、
/// 広いほう (同じなら下) に置いて高さをその側の余りに詰める (中身は自分でスクロールする)。左右はそろえ方で決め、層の中に収まるようにずらす
/// (層より広い中身は左端 0)。余りが負 (基準が層の外) なら 0 として扱う。
/// </summary>
public static class OverlayPlacement
{
    /// <summary>
    /// 開いたあとの置き直し (中身の大きさが変わった・基準が動いた)。開いたときに決めた側 (<paramref name="opened"/> の Above) を閉じるまで保つ
    /// (絞り込みで行が減っても、上から下へ飛び移らない)。上なら開いたときの上端を保ち (打っている欄が動かない)、使える高さは基準の上端 - すき間 までの残り。
    /// 下なら基準の下 + すき間、使える高さは下の余り。左右は <see cref="Place"/> と同じ。
    /// </summary>
    public static OverlaySpot Keep(double layerWidth, double layerHeight, OverlayBox anchor, double contentWidth, double contentHeight,
        OverlayAlign align, double gap, OverlaySpot opened)
    {
        if (align == OverlayAlign.TopCenter)
        {
            return PlaceTopCenter(layerWidth, layerHeight, anchor, contentWidth, gap);
        }

        double top, maxHeight;
        if (opened.Above)
        {
            top = Math.Max(0, opened.Top);
            maxHeight = Math.Max(0, anchor.Top - gap - top);
        }
        else
        {
            top = anchor.Bottom + gap;
            maxHeight = Math.Max(0, layerHeight - top);
        }
        return new OverlaySpot(Horizontal(layerWidth, anchor, contentWidth, align), top, maxHeight, opened.Above);
    }

    // 上寄りの中央: 上へは返さない。高さは層の下端までに詰める (中身が自分でスクロールする)。
    private static OverlaySpot PlaceTopCenter(double layerWidth, double layerHeight, OverlayBox anchor, double contentWidth, double gap)
    {
        var top = anchor.Top + gap;
        return new OverlaySpot(Horizontal(layerWidth, anchor, contentWidth, OverlayAlign.TopCenter), top, Math.Max(0, layerHeight - top), false);
    }

    private static double Horizontal(double layerWidth, OverlayBox anchor, double contentWidth, OverlayAlign align)
    {
        var left = align switch
        {
            OverlayAlign.BottomRight => anchor.Right - contentWidth,
            OverlayAlign.TopCenter => anchor.Left + (anchor.Width - contentWidth) / 2,
            _ => anchor.Left,
        };
        if (left + contentWidth > layerWidth)
        {
            left = layerWidth - contentWidth;
        }
        return left < 0 ? 0 : left;
    }

    /// <param name="layerWidth">層の幅。</param>
    /// <param name="layerHeight">層の高さ。</param>
    /// <param name="anchor">基準の矩形 (層の座標)。</param>
    /// <param name="contentWidth">中身の幅 (自然な大きさ)。</param>
    /// <param name="contentHeight">中身の高さ (自然な大きさ)。</param>
    /// <param name="align">基準のどちらの角にそろえるか。</param>
    /// <param name="gap">基準と中身の間のすき間。</param>
    /// <returns>中身の左上と、中身に使える最大の高さ (置いた側の余り)。</returns>
    public static OverlaySpot Place(double layerWidth, double layerHeight, OverlayBox anchor, double contentWidth, double contentHeight,
        OverlayAlign align, double gap)
    {
        if (align == OverlayAlign.TopCenter)
        {
            return PlaceTopCenter(layerWidth, layerHeight, anchor, contentWidth, gap);
        }

        var below = Math.Max(0, layerHeight - (anchor.Bottom + gap));
        var above = Math.Max(0, anchor.Top - gap);
        double top, maxHeight;
        bool isAbove;
        if (contentHeight <= below)
        {
            (top, maxHeight, isAbove) = (anchor.Bottom + gap, below, false);
        }
        else if (contentHeight <= above)
        {
            (top, maxHeight, isAbove) = (anchor.Top - gap - contentHeight, above, true);
        }
        else if (below >= above)
        {
            (top, maxHeight, isAbove) = (anchor.Bottom + gap, below, false);
        }
        else
        {
            (top, maxHeight, isAbove) = (anchor.Top - gap - above, above, true);
        }

        return new OverlaySpot(Horizontal(layerWidth, anchor, contentWidth, align), top, maxHeight, isAbove);
    }
}
