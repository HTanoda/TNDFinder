using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class ListPlaceholderTests
{
    [Theory]
    [InlineData(ListingStatus.Live, 5, 5, 0, false)]
    [InlineData(ListingStatus.Loading, 1, 1, 0, true)]
    public void Text_ShownItems_ReturnsNull(ListingStatus status, int shown, int listing, int hidden, bool filter)
    {
        Assert.Null(ListPlaceholder.Text(status, shown, listing, hidden, filter));
    }

    [Theory]
    [InlineData(ListingStatus.Loading)]
    [InlineData(ListingStatus.Empty)]
    public void Text_LoadingOrEmpty_ReturnsLoading(ListingStatus status)
    {
        Assert.Equal("読み込み中…", ListPlaceholder.Text(status, 0, 0, 0, false));
    }

    [Fact]
    public void Text_NullStatus_ReturnsLoading()
    {
        Assert.Equal("読み込み中…", ListPlaceholder.Text(null, 0, 0, 0, false));
    }

    [Theory]
    [InlineData(ListingStatus.Live)]
    [InlineData(ListingStatus.Stale)]
    public void Text_EmptyFolder_WithoutHidden(ListingStatus status)
    {
        Assert.Equal("このフォルダーは空です", ListPlaceholder.Text(status, 0, 0, 0, false));
    }

    [Fact]
    public void Text_EmptyFolder_WithHidden_ShowsCount()
    {
        Assert.Equal("このフォルダーは空です (隠し項目 3 個)", ListPlaceholder.Text(ListingStatus.Live, 0, 3, 3, false));
        Assert.Equal("このフォルダーは空です (隠し項目 2 個)", ListPlaceholder.Text(ListingStatus.Stale, 0, 2, 2, false));
    }

    [Fact]
    public void Text_FilterHidesEverything_SaysNoMatch()
    {
        Assert.Equal("一致する項目はありません", ListPlaceholder.Text(ListingStatus.Live, 0, 3, 3, true));
        Assert.Equal("一致する項目はありません", ListPlaceholder.Text(ListingStatus.Stale, 0, 3, 0, true));
    }

    [Fact]
    public void Text_FilterOnEmptyFolder_SaysEmpty()
    {
        Assert.Equal("このフォルダーは空です", ListPlaceholder.Text(ListingStatus.Live, 0, 0, 0, true));
    }
}
