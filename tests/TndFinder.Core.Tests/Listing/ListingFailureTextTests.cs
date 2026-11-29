using TndFinder.Core.Listing;
using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Listing;

public class ListingFailureTextTests
{
    [Fact]
    public void Describe_WithCode_ShowsTypeCodeAndKind()
    {
        Assert.Equal("Win32Exception、コード 123、特別な場所",
            ListingFailureText.Describe("Win32Exception", 123, PathKind.Special));
    }

    [Fact]
    public void Describe_NoCode_ShowsCodeNashi()
    {
        Assert.Equal("UnauthorizedAccessException、コード なし、ドライブ",
            ListingFailureText.Describe("UnauthorizedAccessException", null, PathKind.Absolute));
    }

    [Theory]
    [InlineData(PathKind.Absolute, "ドライブ")]
    [InlineData(PathKind.Unc, "UNC")]
    [InlineData(PathKind.Special, "特別な場所")]
    [InlineData(PathKind.Invalid, "不正なパス")]
    public void Describe_KindText(PathKind kind, string expected)
    {
        Assert.Equal($"IOException、コード 5、{expected}", ListingFailureText.Describe("IOException", 5, kind));
    }

    [Fact]
    public void Describe_NullTypeName_ShowsFumei()
    {
        Assert.Equal("不明、コード 5、UNC", ListingFailureText.Describe(null, 5, PathKind.Unc));
    }
}
