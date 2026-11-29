using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

/// <summary>窓の中の重ね層の位置 (feedback-3 H10)。層は窓の中身 1280×800 (DIP)。</summary>
public class OverlayPlacementTests
{
    private const double W = 1280;
    private const double H = 800;

    [Fact]
    public void Plus_box_goes_under_the_button_left_aligned_when_it_fits()
    {
        // ペインの「＋」(28×28) の下に、幅 280 の箱 (すき間 0。今の Popup の Placement="Bottom")
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(100, 100, 28, 28), 280, 150, OverlayAlign.BottomLeft, 0);

        Assert.Equal(new OverlaySpot(100, 128, 672, false), spot);
    }

    [Fact]
    public void Tabs_list_goes_under_the_button_right_aligned_with_a_gap_of_2()
    {
        // 「他 N ▾」(右端 660、下端 86) の下 +2 に、右端をそろえて幅 320 の一覧
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(600, 60, 60, 26), 320, 420, OverlayAlign.BottomRight, 2);

        Assert.Equal(new OverlaySpot(340, 88, 712, false), spot);
    }

    [Fact]
    public void Exactly_the_room_below_still_goes_below()
    {
        // 下の余り 800 - 128 = 672 にちょうど入る
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(100, 100, 28, 28), 280, 672, OverlayAlign.BottomLeft, 0);

        Assert.Equal(new OverlaySpot(100, 128, 672, false), spot);
    }

    [Fact]
    public void Goes_above_when_it_does_not_fit_below_but_fits_above()
    {
        // 下の余り 800 - 728 = 72 には入らず、上の 700 には入る: 基準の上端に下端をそろえる
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(100, 700, 28, 28), 280, 150, OverlayAlign.BottomLeft, 0);

        Assert.Equal(new OverlaySpot(100, 550, 700, true), spot);
    }

    [Fact]
    public void Goes_above_with_the_gap_for_the_tabs_list_of_a_low_pane()
    {
        // 下端のペインの「他 N ▾」(下端 626): 下の余り 172、上は 600 - 2 = 598 → 上へ返し、すき間 2 を空ける
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(900, 600, 60, 26), 320, 420, OverlayAlign.BottomRight, 2);

        Assert.Equal(new OverlaySpot(640, 178, 598, true), spot);
    }

    [Fact]
    public void Fits_neither_side_takes_the_larger_side_below_and_limits_the_height()
    {
        // 層の高さ 500: 下の余り 500 - 228 = 272、上 198 → 下に置いて高さを 272 に詰める (中身は自分でスクロールする)
        var spot = OverlayPlacement.Place(W, 500, new OverlayBox(100, 200, 60, 26), 320, 420, OverlayAlign.BottomRight, 2);

        Assert.Equal(new OverlaySpot(0, 228, 272, false), spot);
    }

    [Fact]
    public void Fits_neither_side_takes_the_larger_side_above_and_starts_at_the_top()
    {
        // 層の高さ 500: 下の余り 500 - 308 = 192、上 280 - 2 = 278 → 上に置いて高さを 278 に詰める (上端は 0)
        var spot = OverlayPlacement.Place(W, 500, new OverlayBox(400, 280, 60, 26), 320, 420, OverlayAlign.BottomRight, 2);

        Assert.Equal(new OverlaySpot(140, 0, 278, true), spot);
    }

    [Fact]
    public void Shifts_left_to_stay_inside_the_right_edge()
    {
        // 右端の近くの「＋」: 左ぞろえだと 1100 + 280 = 1380 > 1280 → 1000 へずらす
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(1100, 100, 28, 28), 280, 150, OverlayAlign.BottomLeft, 0);

        Assert.Equal(new OverlaySpot(1000, 128, 672, false), spot);
    }

    [Fact]
    public void Shifts_right_to_stay_inside_the_left_edge()
    {
        // 左端の近くの「他 N ▾」(右端 80): 右ぞろえだと左端 -240 → 0 へずらす
        var spot = OverlayPlacement.Place(W, H, new OverlayBox(20, 100, 60, 26), 320, 300, OverlayAlign.BottomRight, 2);

        Assert.Equal(new OverlaySpot(0, 128, 672, false), spot);
    }

    [Theory]
    [InlineData(OverlayAlign.BottomLeft)]
    [InlineData(OverlayAlign.BottomRight)]
    public void Content_wider_than_the_layer_starts_at_the_left_edge(OverlayAlign align)
    {
        var spot = OverlayPlacement.Place(300, H, new OverlayBox(150, 100, 60, 26), 320, 200, align, 2);

        Assert.Equal(new OverlaySpot(0, 128, 672, false), spot);
    }

    [Fact]
    public void Kept_above_stays_above_with_the_same_top_when_the_content_shrinks()
    {
        // 下端のペインの一覧を上へ返して開いた (上端 178)。絞り込みで 100 に減ると下にも入るが、閉じるまで上・上端 178 のまま (打っている欄が動かない)
        var anchor = new OverlayBox(900, 600, 60, 26);
        var opened = OverlayPlacement.Place(W, H, anchor, 320, 420, OverlayAlign.BottomRight, 2);

        var kept = OverlayPlacement.Keep(W, H, anchor, 320, 100, OverlayAlign.BottomRight, 2, opened);

        Assert.Equal(new OverlaySpot(640, 178, 598, true), opened);
        Assert.Equal(new OverlaySpot(640, 178, 420, true), kept);
    }

    [Fact]
    public void Kept_above_limits_the_height_to_the_room_above_the_anchor_when_the_anchor_moves()
    {
        // 基準が 10 上へ動いた (上の行のタブを閉じた): 上端は 178 のまま、使える高さは 590 - 2 - 178 = 410
        var opened = new OverlaySpot(640, 178, 598, true);

        var kept = OverlayPlacement.Keep(W, H, new OverlayBox(900, 590, 60, 26), 320, 420, OverlayAlign.BottomRight, 2, opened);

        Assert.Equal(new OverlaySpot(640, 178, 410, true), kept);
    }

    [Fact]
    public void Kept_below_stays_below_and_limits_the_height_when_the_content_grows()
    {
        // 下に置いて開いた。中身が 900 に伸びても上へは返さず、下の余り 672 に詰める
        var anchor = new OverlayBox(100, 100, 28, 28);
        var opened = OverlayPlacement.Place(W, H, anchor, 280, 150, OverlayAlign.BottomLeft, 0);

        var kept = OverlayPlacement.Keep(W, H, anchor, 280, 900, OverlayAlign.BottomLeft, 0, opened);

        Assert.Equal(new OverlaySpot(100, 128, 672, false), kept);
    }

    [Fact]
    public void Content_taller_than_the_layer_gets_a_height_that_is_never_negative()
    {
        // 基準の下端が層の外 (318 > 300): 下の余りは 0 として扱い、上 290 に詰める
        var spot = OverlayPlacement.Place(W, 300, new OverlayBox(10, 290, 28, 28), 280, 1000, OverlayAlign.BottomLeft, 0);

        Assert.Equal(new OverlaySpot(10, 0, 290, true), spot);
    }

    [Fact]
    public void TopCenter_CentersInAnchor()
    {
        var spot = OverlayPlacement.Place(1200, 800, new OverlayBox(0, 0, 1200, 800), 640, 300, OverlayAlign.TopCenter, 56);

        Assert.Equal(280, spot.Left);
        Assert.Equal(56, spot.Top);
        Assert.False(spot.Above);
    }

    [Fact]
    public void TopCenter_AnchorOffset()
    {
        var spot = OverlayPlacement.Place(1200, 800, new OverlayBox(100, 40, 1000, 700), 640, 300, OverlayAlign.TopCenter, 56);

        Assert.Equal(280, spot.Left);
        Assert.Equal(96, spot.Top);
    }

    [Fact]
    public void TopCenter_NarrowLayer_StaysInside()
    {
        var spot = OverlayPlacement.Place(500, 800, new OverlayBox(0, 0, 500, 800), 468, 300, OverlayAlign.TopCenter, 56);

        Assert.Equal(16, spot.Left);
        Assert.True(spot.Left + 468 <= 500);
    }

    [Fact]
    public void TopCenter_LowLayer_ShrinksAndNeverFlips()
    {
        var spot = OverlayPlacement.Place(1200, 200, new OverlayBox(0, 0, 1200, 200), 640, 500, OverlayAlign.TopCenter, 56);

        Assert.Equal(56, spot.Top);
        Assert.False(spot.Above);
        Assert.True(spot.MaxHeight > 0 && spot.MaxHeight <= 144);
    }

    [Fact]
    public void TopCenter_Keep_ReturnsThePlaceSpot()
    {
        var anchor1 = new OverlayBox(0, 0, 1200, 800);
        var opened = OverlayPlacement.Place(1200, 800, anchor1, 640, 300, OverlayAlign.TopCenter, 56);

        var anchor2 = new OverlayBox(0, 0, 1000, 600);
        var kept = OverlayPlacement.Keep(1000, 600, anchor2, 640, 300, OverlayAlign.TopCenter, 56, opened);

        Assert.Equal(OverlayPlacement.Place(1000, 600, anchor2, 640, 300, OverlayAlign.TopCenter, 56), kept);
    }
}
