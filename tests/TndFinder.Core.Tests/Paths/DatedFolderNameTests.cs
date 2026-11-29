using System.Globalization;
using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class DatedFolderNameTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 9, 30, 0);

    [Fact]
    public void Prefix_Default() =>
        Assert.Equal("20261128_", DatedFolderName.Prefix("yyyyMMdd_", Now));

    [Theory]
    [InlineData("yyyy-MM-dd_", "2026-11-28_")]
    [InlineData("yyMMdd_", "261128_")]
    [InlineData("yyyyMMdd", "20261128")]
    public void Prefix_OtherFormats(string format, string expected) =>
        Assert.Equal(expected, DatedFolderName.Prefix(format, Now));

    [Theory]
    [InlineData("yyyy-MM-dd ")]
    [InlineData("yyyy/MM/dd_")]
    [InlineData("yyyy:MM")]
    [InlineData("d")]
    // 見張り (直しの 1 回目 F8): 予約名になる書式、末尾が「.」になる書式
    [InlineData("'CON'")]
    [InlineData("yyyyMMdd'.'")]
    public void Prefix_UnusableResult_FallsBackToDefault(string format) =>
        Assert.Equal("20261128_", DatedFolderName.Prefix(format, Now));

    // 見張り (直しの 2 回目 G3): 境の長さ。ちょうど 100 文字はそのまま、101 文字は既定へ
    [Fact]
    public void Prefix_LengthBoundary()
    {
        var hundred = new string('x', DatedFolderName.MaxPrefixLength);
        Assert.Equal(hundred, DatedFolderName.Prefix("'" + hundred + "'", Now));
        Assert.Equal("20261128_", DatedFolderName.Prefix("'" + hundred + "x'", Now));
    }

    [Fact]
    public void Prefix_TooLongResult_FallsBackToDefault() =>
        Assert.Equal("20261128_", DatedFolderName.Prefix("'" + new string('x', 256) + "'", Now));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Prefix_NullOrEmpty_FallsBackToDefault(string? format) =>
        Assert.Equal("20261128_", DatedFolderName.Prefix(format, Now));

    [Fact]
    public void Prefix_BrokenFormat_DoesNotThrow() =>
        Assert.Equal("20261128_", DatedFolderName.Prefix("yyyy\\", Now));

    [Fact]
    public void Prefix_IgnoresCurrentCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            var ja = new CultureInfo("ja-JP") { DateTimeFormat = { Calendar = new JapaneseCalendar() } };
            CultureInfo.CurrentCulture = ja;
            Assert.Equal("20261128_", DatedFolderName.Prefix("yyyyMMdd_", Now));
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            Assert.Equal("20261128_", DatedFolderName.Prefix("yyyyMMdd_", Now));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [InlineData("20261128_", "20261128_", 9)]
    [InlineData("20261128_ (2)", "20261128_", 9)]
    [InlineData("見積", "20261128_", 0)]
    [InlineData("見積", null, 0)]
    public void RenameSelectionStart_Cases(string name, string? prefix, int expected) =>
        Assert.Equal(expected, DatedFolderName.RenameSelectionStart(name, prefix));
}
