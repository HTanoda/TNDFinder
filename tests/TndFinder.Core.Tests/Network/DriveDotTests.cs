using TndFinder.Core.Network;

namespace TndFinder.Core.Tests.Network;

public class DriveDotTests
{
    [Theory]
    [InlineData(DriveState.Unknown)]
    [InlineData(DriveState.Connected)]
    [InlineData(DriveState.Disconnected)]
    [InlineData(DriveState.Reconnecting)]
    public void Local_NeverHasDot(DriveState state)
    {
        Assert.Equal(DotKind.None, DriveDot.Of(isNetwork: false, state));
    }

    [Fact]
    public void Network_Unknown_HasNoDot()
    {
        Assert.Equal(DotKind.None, DriveDot.Of(isNetwork: true, DriveState.Unknown));
    }

    [Fact]
    public void Network_Connected_IsOk()
    {
        Assert.Equal(DotKind.Ok, DriveDot.Of(isNetwork: true, DriveState.Connected));
    }

    [Fact]
    public void Network_Reconnecting_IsCaution()
    {
        Assert.Equal(DotKind.Caution, DriveDot.Of(isNetwork: true, DriveState.Reconnecting));
    }

    [Fact]
    public void Network_Disconnected_IsOutline()
    {
        Assert.Equal(DotKind.Outline, DriveDot.Of(isNetwork: true, DriveState.Disconnected));
    }
}
