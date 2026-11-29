using TndFinder.Core.Undo;

namespace TndFinder.Core.Tests.Undo;

public class UndoMarkersTests
{
    [Theory]
    [InlineData("open")]
    [InlineData("opennewwindow")]
    [InlineData("opennewtab")]
    [InlineData("openas")]
    [InlineData("edit")]
    [InlineData("print")]
    [InlineData("copy")]
    [InlineData("Copy")]
    [InlineData("CUT")]
    [InlineData("copyaspath")]
    [InlineData("explore")]
    [InlineData("find")]
    [InlineData("runas")]
    [InlineData("pintohome")]
    [InlineData("pintohomefile")]
    public void IsHarmlessVerb_True(string verb) => Assert.True(UndoMarkers.IsHarmlessVerb(verb));

    [Theory]
    [InlineData("paste")]
    [InlineData("pasteshortcut")]
    [InlineData("properties")]
    [InlineData("delete")]
    [InlineData("NewFolder")]
    [InlineData("sendto")]
    [InlineData("opens")]
    [InlineData(" open")]
    [InlineData("")]
    [InlineData(null)]
    public void IsHarmlessVerb_False(string? verb) => Assert.False(UndoMarkers.IsHarmlessVerb(verb));
}
