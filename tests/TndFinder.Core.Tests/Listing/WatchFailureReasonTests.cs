using System.ComponentModel;
using TndFinder.Core.Listing;
using TndFinder.Core.Network;

namespace TndFinder.Core.Tests.Listing;

public class WatchFailureReasonTests
{
    [Fact]
    public void Describe_ProbeReturns_Exists()
    {
        var text = WatchFailureReason.Describe(() => FileAttributes.Directory);

        Assert.Equal("フォルダーは在ります", text);
    }

    [Fact]
    public void Describe_DirectoryNotFound_NotFound()
    {
        var text = WatchFailureReason.Describe(() => throw new DirectoryNotFoundException("x"));

        Assert.Equal("フォルダーが見つかりません", text);
    }

    [Fact]
    public void Describe_IOExceptionWithCode53_Unreachable()
    {
        var text = WatchFailureReason.Describe(() => throw new IOException("x", unchecked((int)0x80070035)));

        Assert.Equal("届きません: コード 53", text);
    }

    [Fact]
    public void Describe_IOExceptionWithNotFoundCode_NotFound()
    {
        var text = WatchFailureReason.Describe(() => throw new IOException("x", unchecked((int)0x80070003)));

        Assert.Equal("フォルダーが見つかりません", text);
    }

    [Fact]
    public void Describe_UnauthorizedAccess_Unreachable()
    {
        var text = WatchFailureReason.Describe(() => throw new UnauthorizedAccessException("x"));

        Assert.Equal("届きません: コード なし (UnauthorizedAccessException)", text);
    }

    [Fact]
    public void Describe_Win32Exception53_Unreachable()
    {
        var text = WatchFailureReason.Describe(() => throw new Win32Exception(53));

        Assert.Equal("届きません: コード 53", text);
    }

    [Fact]
    public void CodeOf_MatchesTheListingService()
    {
        Assert.Equal(53, Win32ErrorClassifier.CodeOf(new IOException("x", unchecked((int)0x80070035))));
        Assert.Equal(1326, Win32ErrorClassifier.CodeOf(new Win32Exception(1326)));
        Assert.Null(Win32ErrorClassifier.CodeOf(new InvalidOperationException("x")));
    }
}
