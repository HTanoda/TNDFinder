using TndFinder.Core.Listing;
using TndFinder.Core.Network;

namespace TndFinder.Core.Tests.Listing;

public class WatchPolicyTests
{
    private static readonly Dictionary<string, DriveType> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"C:\"] = DriveType.Fixed,
        [@"E:\"] = DriveType.Removable,
        [@"F:\"] = DriveType.CDRom,
        [@"K:\"] = DriveType.Network,
    };

    private static DriveType? TypeOf(string root) => Types.TryGetValue(root, out var t) ? t : null;

    // 根の状態はどれも同じ値を返す (どの根を聞いたかは個別のテストで見る)
    private static bool Watch(string path, DriveState state = DriveState.Connected, bool remote = true) =>
        WatchPolicy.ShouldWatch(path, TypeOf, _ => state, remote);

    private static WatchKind Kind(string path, DriveState state = DriveState.Connected, bool remote = true) =>
        WatchPolicy.Decide(path, TypeOf, _ => state, remote);

    [Theory]
    [InlineData(@"C:\work\data")]
    [InlineData(@"c:/work/data/")]
    [InlineData(@"C:\")]
    public void ShouldWatch_LocalFixedDrive_True(string path)
    {
        Assert.True(Watch(path));
        Assert.Equal(WatchKind.Local, Kind(path));
    }

    [Theory]
    [InlineData(DriveState.Unknown, true)]
    [InlineData(DriveState.Disconnected, true)]
    [InlineData(DriveState.Connected, false)]
    public void ShouldWatch_LocalFixedDrive_IgnoresRootStateAndSetting(DriveState state, bool remote)
    {
        Assert.Equal(WatchKind.Local, Kind(@"C:\work", state, remote));
    }

    [Fact]
    public void ShouldWatch_LocalFixedDrive_DoesNotAskTheRootState()
    {
        var asked = 0;
        WatchPolicy.Decide(@"C:\work", TypeOf, _ => { asked++; return DriveState.Connected; }, true);

        Assert.Equal(0, asked);
    }

    [Fact]
    public void ShouldWatch_NetworkDrive_Connected_SettingOn_Remote()
    {
        Assert.True(Watch(@"K:\share\dir", DriveState.Connected, remote: true));
        Assert.Equal(WatchKind.Remote, Kind(@"K:\share\dir"));
    }

    [Theory]
    [InlineData(DriveState.Disconnected)]
    [InlineData(DriveState.Reconnecting)]
    [InlineData(DriveState.Unknown)]
    public void ShouldWatch_NetworkDrive_NotKnownConnected_NotWatched(DriveState state)
    {
        Assert.False(Watch(@"K:\share\dir", state));
        Assert.Equal(WatchKind.None, Kind(@"K:\share\dir", state));
    }

    [Fact]
    public void ShouldWatch_NetworkDrive_SettingOff_NotWatched()
    {
        Assert.False(Watch(@"K:\share\dir", DriveState.Connected, remote: false));
    }

    [Fact]
    public void ShouldWatch_Unc_Connected_Remote()
    {
        Assert.True(Watch(@"\\fileserv01\projects\dir"));
        Assert.Equal(WatchKind.Remote, Kind(@"\\fileserv01\projects\dir"));
    }

    [Theory]
    [InlineData(DriveState.Disconnected, true)]
    [InlineData(DriveState.Unknown, true)]
    [InlineData(DriveState.Connected, false)]
    public void ShouldWatch_Unc_NotConnectedOrSettingOff_NotWatched(DriveState state, bool remote)
    {
        Assert.False(Watch(@"\\fileserv01\projects\dir", state, remote));
    }

    [Fact]
    public void ShouldWatch_Unc_AsksTheShareRoot_NotTheDriveType()
    {
        string? askedState = null;
        var askedType = 0;

        var kind = WatchPolicy.Decide(@"\\fileserv01\projects\a\b", _ => { askedType++; return null; },
            r => { askedState = r; return DriveState.Connected; }, true);

        Assert.Equal(WatchKind.Remote, kind);
        Assert.Equal(@"\\fileserv01\projects", askedState);
        Assert.Equal(0, askedType);
    }

    [Fact]
    public void ShouldWatch_NetworkDrive_AsksTheDriveRoot()
    {
        string? askedState = null;

        WatchPolicy.Decide(@"k:\share\dir", TypeOf, r => { askedState = r; return DriveState.Connected; }, true);

        Assert.Equal(@"K:\", askedState);
    }

    [Fact]
    public void ShouldWatch_RootStateLookupThrows_NotWatched()
    {
        Assert.False(WatchPolicy.ShouldWatch(@"K:\share", TypeOf, _ => throw new InvalidOperationException("x"), true));
    }

    [Theory]
    [InlineData(@"E:\photos")]
    [InlineData(@"F:\disc")]
    public void ShouldWatch_RemovableOrCdRom_NotWatched(string path)
    {
        Assert.False(Watch(path, DriveState.Connected, remote: true));
    }

    [Theory]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("PC")]
    [InlineData("デスクトップ")]
    [InlineData("shell:Downloads")]
    public void ShouldWatch_ShellNamespace_NotWatched(string path)
    {
        Assert.False(Watch(path));
    }

    [Theory]
    [InlineData(@"\\?\C:\work")]
    [InlineData(@"\\?\UNC\fileserv01\projects")]
    [InlineData(@"\\.\C:\work")]
    public void ShouldWatch_DevicePrefix_NotWatched(string path)
    {
        Assert.False(Watch(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative\\dir")]
    [InlineData(@"Z:\unknown")]
    public void ShouldWatch_InvalidOrUnknownDrive_NotWatched(string path)
    {
        Assert.False(Watch(path));
    }

    [Fact]
    public void ShouldWatch_DriveTypeLookupThrows_NotWatched()
    {
        Assert.False(WatchPolicy.ShouldWatch(@"C:\work", _ => throw new IOException("x"), _ => DriveState.Connected, true));
    }

    [Fact]
    public void ShouldWatch_AsksForTheRoot()
    {
        string? asked = null;
        WatchPolicy.ShouldWatch(@"c:\work\data", r => { asked = r; return DriveType.Fixed; }, _ => DriveState.Connected, true);

        Assert.Equal(@"C:\", asked);
    }
}
