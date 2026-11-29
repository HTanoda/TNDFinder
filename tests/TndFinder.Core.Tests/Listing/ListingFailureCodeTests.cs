using System.ComponentModel;
using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class ListingFailureCodeTests
{
    private sealed class WithHResult : Exception
    {
        public WithHResult(int hr) { HResult = hr; }
    }

    [Fact]
    public void Of_UnauthorizedAccess_TakesCodeFromHResult()
    {
        Assert.Equal(5, ListingFailureCode.Of(new UnauthorizedAccessException()));
    }

    [Fact]
    public void Of_Win32Exception_UsesNativeErrorCode()
    {
        Assert.Equal(5, ListingFailureCode.Of(new Win32Exception(5)));
    }

    [Fact]
    public void Of_IOExceptionWithWin32HResult_Is32()
    {
        Assert.Equal(32, ListingFailureCode.Of(new IOException("x", unchecked((int)0x80070020))));
    }

    [Fact]
    public void Of_IOException_ClassifierWins()
    {
        // CodeOf は IOException の HResult の下位 16 ビットを施設に関わらず返す。HResult 側の規則はそれに従う。
        Assert.Equal(0x1234, ListingFailureCode.Of(new IOException("x", unchecked((int)0x80131234))));
    }

    [Fact]
    public void Of_NonWin32FacilityHResult_IsNull()
    {
        Assert.Null(ListingFailureCode.Of(new InvalidOperationException()));
    }

    [Fact]
    public void Of_HResultZero_IsNull()
    {
        Assert.Null(ListingFailureCode.Of(new WithHResult(0)));
    }
}
