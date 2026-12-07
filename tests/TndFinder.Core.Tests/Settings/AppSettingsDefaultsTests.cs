using TndFinder.Core.Settings;

namespace TndFinder.Core.Tests.Settings;

public class AppSettingsDefaultsTests
{
    [Fact]
    public void Defaults_TopChromeIsTwoRows_SidePaneShowsFavorites_TabsWithoutGenericIcons()
    {
        var s = new AppSettings();

        Assert.False(s.Features.FavoritesBar);
        Assert.Equal("Favorites", s.Tree.SideMode);
        Assert.Equal(TreeSettings.SideModeFavorites, s.Tree.SideMode);
        Assert.False(s.Tabs.ShowIcons);
    }

    [Fact]
    public void Features_PaneAddressRows_DefaultsToOff()
    {
        // 利用者の決定 (R09): 既定では、ペインの中にアドレスの行を出さない
        Assert.False(new AppSettings().Features.PaneAddressRows);
    }

    [Fact]
    public void Defaults_ListShowHidden_IsFalse()
    {
        Assert.False(new AppSettings().List.ShowHidden);
    }

    [Fact]
    public void Normalize_NullSideMode_FallsBackToFavorites()
    {
        var s = new AppSettings();
        s.Tree.SideMode = null!;

        s.Normalize();

        Assert.Equal("Favorites", s.Tree.SideMode);
    }

    [Theory]
    [InlineData("Tree", false)]
    [InlineData("tree", false)]
    [InlineData(" Tree ", false)]
    [InlineData("Favorites", true)]
    [InlineData("favorites", true)]
    [InlineData("", true)]
    [InlineData("List", true)]
    public void ShowsFavorites_OnlyTreeSelectsTheTree(string mode, bool favorites)
    {
        var t = new TreeSettings { SideMode = mode };

        Assert.Equal(favorites, t.ShowsFavorites);
    }
}
