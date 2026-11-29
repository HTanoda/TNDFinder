using TndFinder.Core.Layout;
using TndFinder.Core.Theme;

namespace TndFinder.Core.Tests.Layout;

public class TabDropRulesTests
{
    [Fact]
    public void ActionFor_OwnStrip_moves_to_the_line() => Assert.Equal(TabDropAction.MoveToLine, TabDropRules.ActionFor(TabDropZone.OwnStrip));

    [Fact]
    public void ActionFor_OtherStrip_moves_to_the_line() => Assert.Equal(TabDropAction.MoveToLine, TabDropRules.ActionFor(TabDropZone.OtherStrip));

    [Fact]
    public void ActionFor_OtherPaneBody_moves_to_the_end_of_that_pane() =>
        Assert.Equal(TabDropAction.MoveToEndOfPane, TabDropRules.ActionFor(TabDropZone.OtherPaneBody));

    [Fact]
    public void ActionFor_OwnPaneBody_cancels() => Assert.Equal(TabDropAction.Cancel, TabDropRules.ActionFor(TabDropZone.OwnPaneBody));

    [Fact]
    public void ActionFor_Elsewhere_cancels() => Assert.Equal(TabDropAction.Cancel, TabDropRules.ActionFor(TabDropZone.Elsewhere));

    [Fact]
    public void ActionFor_OutsideWindow_cancels() => Assert.Equal(TabDropAction.Cancel, TabDropRules.ActionFor(TabDropZone.OutsideWindow));

    [Fact]
    public void InBand_IncludesMargin()
    {
        // 帯 100〜130、上下の余白 24
        Assert.Equal(24, DesignTokens.DragBandMargin);
        Assert.True(TabDropRules.InBand(100, 130, 115));
        Assert.True(TabDropRules.InBand(100, 130, 100 - 24));
        Assert.False(TabDropRules.InBand(100, 130, 100 - 25));
        Assert.True(TabDropRules.InBand(100, 130, 130 + 24));
        Assert.False(TabDropRules.InBand(100, 130, 130 + 25));
    }

    [Fact]
    public void PickBand_none_in_band_is_minus_one()
    {
        var bands = new[] { (100.0, 130.0), (400.0, 430.0) };

        Assert.Equal(-1, TabDropRules.PickBand(bands, 250));
        Assert.Equal(-1, TabDropRules.PickBand(Array.Empty<(double, double)>(), 115));
    }

    [Fact]
    public void PickBand_the_one_band_the_pointer_is_in()
    {
        var bands = new[] { (100.0, 130.0), (400.0, 430.0) };

        Assert.Equal(0, TabDropRules.PickBand(bands, 150));
        Assert.Equal(1, TabDropRules.PickBand(bands, 390));
    }

    [Fact]
    public void PickBand_overlapping_bands_take_the_nearest_strip()
    {
        // 上のペインの帯 0〜30 (余白込みで 54 まで) と、下のペインの帯 40〜70 (余白込みで 16 から)。どちらの余白にも入る点は近い方
        var bands = new[] { (0.0, 30.0), (40.0, 70.0) };

        Assert.Equal(0, TabDropRules.PickBand(bands, 33));
        Assert.Equal(1, TabDropRules.PickBand(bands, 38));
        // 帯の中は距離 0 (ほかの帯の余白に入っていても、その帯)
        Assert.Equal(1, TabDropRules.PickBand(bands, 45));
    }

    [Fact]
    public void PickBand_a_tie_goes_to_the_first_band()
    {
        // 呼び出し側は自分の帯を先頭に置く: 同じ距離なら自分の帯
        var bands = new[] { (40.0, 70.0), (0.0, 30.0) };

        Assert.Equal(0, TabDropRules.PickBand(bands, 35));
    }
}
