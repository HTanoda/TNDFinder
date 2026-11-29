using System.Diagnostics;
using TndFinder.Core.Palette;

namespace TndFinder.Core.Tests.Palette;

public class PaletteSearchTests
{
    private sealed record Row(string Name, string Path, string Group);

    private static PaletteResult<Row> Run(IReadOnlyList<Row> rows, params string[] terms)
        => PaletteSearch.Filter(rows, terms, r => r.Name, r => new[] { r.Path, r.Group });

    [Theory]
    [InlineData("ミツモリ_2026", "みつもり")]
    [InlineData("ﾐﾂﾓﾘ_2026", "ミツモリ")]
    [InlineData("ＡＢＣ見積", "abc")]
    [InlineData("abc見積", "ＡＢＣ")]
    [InlineData("2026年度", "２０２６")]
    public void Contains_IgnoresCaseWidthAndKanaType(string source, string term)
        => Assert.True(PaletteSearch.Contains(source, term));

    [Theory]
    [InlineData("パーツ", "ハーツ")]
    [InlineData("ガイド", "カイト")]
    [InlineData("データ", "テータ")]
    public void Contains_DistinguishesVoicedMarks(string source, string term)
        => Assert.False(PaletteSearch.Contains(source, term));

    [Fact]
    public void Contains_TermMayCrossABackslash()
        => Assert.True(PaletteSearch.Contains(@"K:\業務\見積", @"業務\見"));

    [Theory]
    [InlineData("a*b", "*", true)]
    [InlineData("ab", "*", false)]
    [InlineData("a?b", "?", true)]
    [InlineData("ab", "?", false)]
    [InlineData("見積(控え)", "(控", true)]
    [InlineData("[済] 見積", "[済]", true)]
    [InlineData("ab", @"\", false)]
    public void Contains_SymbolsAreOrdinaryCharacters(string source, string term, bool expected)
        => Assert.Equal(expected, PaletteSearch.Contains(source, term));

    [Theory]
    [InlineData("𠮷野_見積", "𠮷野", true)]
    [InlineData("見積 📁", "📁", true)]
    [InlineData("見積", "📁", false)]
    public void Contains_SurrogatePairs(string source, string term, bool expected)
        => Assert.Equal(expected, PaletteSearch.Contains(source, term));

    [Fact]
    public void Filter_EveryTermMustHitSomeField()
    {
        var a = new Row("2026年度_見積", @"K:\業務\営業\2026年度_見積", "営業");
        var b = new Row("見積_控え", @"K:\共通\見積_控え", "共通");

        var r = Run(new[] { a, b }, "2026", "業務");

        Assert.Equal(new[] { a }, r.Shown);
        Assert.Equal(1, r.Total);
    }

    [Fact]
    public void Filter_RowHittingOnlySomeTerms_IsDropped()
    {
        var b = new Row("見積_控え", @"K:\x\見積_控え", "共通");
        var c = new Row("見積_下書き", @"K:\業務\営業\見積_下書き", "業務");

        var r = Run(new[] { b, c }, "見積", "共通");

        Assert.Equal(new[] { b }, r.Shown);
        Assert.Equal(1, r.Total);
    }

    [Fact]
    public void Filter_TermsMayHitDifferentFields()
    {
        var b = new Row("見積_控え", @"K:\x\見積_控え", "共通");

        var r = Run(new[] { b }, "見積", "共通");

        Assert.Equal(new[] { b }, r.Shown);
    }

    [Fact]
    public void Filter_NameHitsComeFirst_ThenSourceOrder()
    {
        var p = new Row("A", @"K:\見積\A", "g");
        var n1 = new Row("見積1", @"K:\n1", "g");
        var q = new Row("B", @"K:\見積\B", "g");
        var n2 = new Row("見積2", @"K:\n2", "g");

        var r = Run(new[] { p, n1, q, n2 }, "見積");

        Assert.Equal(new[] { n1, n2, p, q }, r.Shown);
    }

    [Fact]
    public void Filter_NoTerms_KeepsEverythingInSourceOrder()
    {
        var rows = new[] { new Row("c", "p", "g"), new Row("a", "p", "g"), new Row("b", "p", "g") };

        var r = Run(rows);

        Assert.Equal(rows, r.Shown);
        Assert.Equal(3, r.Total);
    }

    [Fact]
    public void Filter_CutsAtMaxShown_ButCountsAll()
    {
        var rows = Enumerable.Range(0, 250).Select(i => new Row($"見積{i}", $@"K:\業務\{i}", "g")).ToArray();

        var r = Run(rows, "見積");

        Assert.Equal(PaletteSearch.MaxShown, r.Shown.Count);
        Assert.Equal(rows.Take(100), r.Shown);
        Assert.Equal(250, r.Total);
    }

    [Fact]
    public void Filter_NothingMatches()
    {
        var r = Run(new[] { new Row("見積", "p", "g") }, "存在しない語");

        Assert.Empty(r.Shown);
        Assert.Equal(0, r.Total);
    }

    private sealed record Tab(string Id, DateTimeOffset At, bool Current = false);

    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static string[] Recent(params Tab[] tabs)
        => PaletteSearch.RecentFirst(tabs, t => t.At, t => t.Current).Select(t => t.Id).ToArray();

    [Fact]
    public void RecentFirst_NewestFirst_StableForEqualTimes()
        => Assert.Equal(new[] { "b", "d", "a", "c" }, Recent(
            new Tab("a", T0), new Tab("b", T0.AddHours(2)), new Tab("c", T0), new Tab("d", T0.AddHours(1))));

    [Fact]
    public void RecentFirst_CurrentGoesLast_EvenIfNewest()
        => Assert.Equal(new[] { "d", "a", "c", "b" }, Recent(
            new Tab("a", T0), new Tab("b", T0.AddHours(2), Current: true), new Tab("c", T0), new Tab("d", T0.AddHours(1))));

    [Fact]
    public void Filter_2000Tabs_3Terms_Within50ms()
    {
        var rows = Enumerable.Range(0, 2000)
            .Select(i => new Row($"{2000 + i % 30}年度_見積_{i}", $@"K:\業務\第{i % 40}課\{2000 + i % 30}年度_見積_{i}", $"親タブ{i % 8}"))
            .ToArray();
        var terms = new[] { "2020", "見積", "第20課" };

        Run(rows, terms); // 1 回目は、JIT と照合の準備の分を捨てる
        var best = double.MaxValue;
        PaletteResult<Row> last = Run(rows, terms);
        for (var k = 0; k < 5; k++)
        {
            var sw = Stopwatch.StartNew();
            last = Run(rows, terms);
            sw.Stop();
            best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
        }

        Assert.True(last.Total > 0);
        Assert.True(best < 50, $"最短 {best} ms");
        Console.WriteLine($"best={best}ms total={last.Total}");
    }
}
