using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public class CrumbFoldTests
{
    private const double Overflow = 24;

    private static double[] Widths(int n, double w) => Enumerable.Repeat(w, n).ToArray();

    private static void AssertWidths(IReadOnlyList<double> actual, params double[] expected)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 6);
        }
    }

    [Fact]
    public void Empty_HidesNothing()
    {
        var f = CrumbFold.Compute(Array.Empty<double>(), 100, Overflow);
        Assert.Equal(0, f.HiddenCount);
        Assert.Empty(f.VisibleWidths);
    }

    [Fact]
    public void FitsAll_HidesNothing()
    {
        // 6 × 50 = 300 がちょうど入る
        var f = CrumbFold.Compute(Widths(6, 50), 300, Overflow);
        Assert.Equal(0, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 50, 50, 50, 50, 50, 50);
    }

    [Fact]
    public void Short_FoldsFromTheRoot_AndShowsAsManyAsFit()
    {
        // 300 > 280。« の 24 を除いた 256 に末尾から 5 個 (250) が入る → 先頭の 1 個だけ畳む
        var f = CrumbFold.Compute(Widths(6, 50), 280, Overflow);
        Assert.Equal(1, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 50, 50, 50, 50, 50);
    }

    [Fact]
    public void ExactlyThreeFit_HidesTheRest_WithoutShrinking()
    {
        // 予算 = 174 - 24 = 150 = 末尾 3 個ちょうど
        var f = CrumbFold.Compute(Widths(6, 50), 174, Overflow);
        Assert.Equal(3, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 50, 50, 50);
    }

    [Fact]
    public void FewerThanThreeFit_KeepsTheLastThree_AndShrinksTheLeftmostOfThem()
    {
        // 予算 = 174 - 24 = 150。末尾 3 個 (120, 60, 30 = 210) は入らないが、それ以上は畳まない。
        // 足りない 60 を左端 (今の場所ではない) から詰める: 120 → 60 (下限 48 より上なので左端だけ)
        var f = CrumbFold.Compute(new double[] { 60, 60, 120, 60, 30 }, 174, Overflow);
        Assert.Equal(2, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 60, 60, 30);
    }

    [Fact]
    public void Narrow_ShrinksTheParentsBeforeHidingThem_AndNeverPushesTheCurrentOut()
    {
        // 10 個、どれも 100。予算 220 - 24 = 196 に末尾 3 個 (300) を入れる: 親 2 つを下限 48 まで詰めればちょうど 196 で入る。今の場所 (100) は詰めない
        var f = CrumbFold.Compute(Widths(10, 100), 220, Overflow);
        Assert.Equal(7, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 48, 48, 100);
    }

    [Fact]
    public void VeryNarrow_HidesTheParentsToKeepTheCurrentWhole()
    {
        // 10 個、どれも 100。予算 150 - 24 = 126。親 2 つを下限まで詰めても 196 で今の場所が押し出されるので、親を畳む (ui-refresh Task 6)。
        // 親 1 つを残しても 48 + 100 = 148 > 126 なので、今の場所 (100) だけが見える
        var f = CrumbFold.Compute(Widths(10, 100), 150, Overflow);
        Assert.Equal(9, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 100);
    }

    [Fact]
    public void NarrowPane_LongAncestor_ShowsOnlyTheCurrent()
    {
        // 幅 360 のペインのパンくず欄 (約 88 px) の形: ルート 44、長い名前の祖先 175、今の場所 52。予算 88 - 24 = 64 に今の場所だけが入る
        var f = CrumbFold.Compute(new double[] { 44, 175, 52 }, 88, Overflow);
        Assert.Equal(2, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 52);
    }

    [Fact]
    public void CurrentLongerThanTheBudget_IsStillTheOnlyOneShown()
    {
        // 今の場所だけで予算より長い: 親はすべて畳み、今の場所は並べる側が幅で切り詰める (詰めた幅は割り当てない)
        var f = CrumbFold.Compute(new double[] { 44, 60, 200 }, 100, Overflow);
        Assert.Equal(2, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 200);
    }

    [Fact]
    public void ThreeOrFewerCrumbs_TooNarrow_HideNothing_AndShrinkTheLeftmost()
    {
        // 3 個しかない: 畳む先が無いので « は出さない (予算は幅そのまま)。足りない 30 を左端から: 80 → 50
        var f = CrumbFold.Compute(new double[] { 80, 40, 30 }, 120, Overflow);
        Assert.Equal(0, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 50, 40, 30);
    }

    [Fact]
    public void TwoCrumbs_ShrinkOnlyTheParent()
    {
        // 親と今の場所。足りない 30 のうち、親は下限 48 まで (52 まで詰められる) 詰めれば入る。畳まない
        var f = CrumbFold.Compute(new double[] { 100, 80 }, 150, Overflow);
        Assert.Equal(0, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 70, 80);
    }

    [Fact]
    public void TwoCrumbs_TooNarrowEvenShrunk_HideTheParent()
    {
        // 親を下限 48 まで詰めても 48 + 80 = 128 > 120: 今の場所が押し出されるので親を畳む (予算は « の分を引いた 96 で、今の場所 80 が入る)
        var f = CrumbFold.Compute(new double[] { 100, 80 }, 120, Overflow);
        Assert.Equal(1, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 80);
    }

    [Fact]
    public void SingleCrumb_TooNarrow_IsNeverShrunkHere()
    {
        // 今の場所だけ: 詰めない (並べる側が幅で切り詰める)
        var f = CrumbFold.Compute(new double[] { 200 }, 100, Overflow);
        Assert.Equal(0, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 200);
    }

    [Fact]
    public void NarrowCrumbs_AreNotWidenedToTheMinimum()
    {
        // 下限より細いクラムは広げない。予算 = 120 - 24 = 96、末尾 3 個 = 40 + 40 + 30 = 110 → 足りない 14 は、40 → 40 のまま (下限 48 より細い) 詰められない。
        // 今の場所が押し出されるので親を 1 つ畳む: 40 + 30 = 70 が入る
        var f = CrumbFold.Compute(new double[] { 30, 40, 40, 30 }, 120, Overflow);
        Assert.Equal(2, f.HiddenCount);
        AssertWidths(f.VisibleWidths, 40, 30);
    }
}
