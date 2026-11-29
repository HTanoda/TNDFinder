using TndFinder.Core.Network;

namespace TndFinder.Core.Tests.Network;

public class Win32ErrorClassifierTests
{
    [Theory]
    [InlineData(53, true), InlineData(64, true), InlineData(67, true), InlineData(121, true), InlineData(1326, false), InlineData(2, false), InlineData(5, false)]
    public void IsDisconnect_Table(int code, bool expected)
    {
        Assert.Equal(expected, Win32ErrorClassifier.IsDisconnect(code));
    }

    [Theory]
    [InlineData(51), InlineData(55), InlineData(59), InlineData(1203), InlineData(1222), InlineData(1231), InlineData(1232), InlineData(1311)]
    public void IsDisconnect_RestOfTable_True(int code)
    {
        Assert.True(Win32ErrorClassifier.IsDisconnect(code));
    }

    [Theory]
    [InlineData(0, false), InlineData(2, true), InlineData(3, true), InlineData(267, true), InlineData(5, false), InlineData(53, false), InlineData(1326, false)]
    public void IsNotFound_Table(int code, bool expected)
    {
        Assert.Equal(expected, Win32ErrorClassifier.IsNotFound(code));
    }

    [Fact]
    public void IsDisconnect_And_IsNotFound_NeverBoth()
    {
        for (var code = 0; code < 20000; code++)
        {
            Assert.False(Win32ErrorClassifier.IsDisconnect(code) && Win32ErrorClassifier.IsNotFound(code), $"code {code}");
        }
    }
}
