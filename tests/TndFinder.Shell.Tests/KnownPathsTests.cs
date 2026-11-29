using TndFinder.Core.Paths;

namespace TndFinder.Shell.Tests;

public sealed class KnownPathsTests
{
    [Fact]
    public void KnownPaths_Pc_ResolvesToClsid()
    {
        Assert.True(KnownPaths.TryResolve("PC", out var parsingName));
        Assert.Equal("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", parsingName);
    }

    [Fact]
    public void KnownPaths_Desktop_ResolvesToExistingDirectory()
    {
        Assert.True(KnownPaths.TryResolve("デスクトップ", out var parsingName));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), parsingName);
    }

    [Fact]
    public void KnownPaths_Downloads_ResolvesToExistingDirectory()
    {
        Assert.True(KnownPaths.TryResolve("ダウンロード", out var parsingName));
        Assert.True(Directory.Exists(parsingName), parsingName);
    }

    [Fact]
    public void KnownPaths_RecycleBinAndControlPanel_ResolveToClsid()
    {
        Assert.True(KnownPaths.TryResolve("ごみ箱", out var bin));
        Assert.Equal("::{645FF040-5081-101B-9F08-00AA002F954E}", bin);
        Assert.True(KnownPaths.TryResolve("コントロールパネル", out var cp));
        Assert.Equal("::{26EE0668-A00A-44D7-9371-BEB064C98683}", cp);
    }

    [Fact]
    public void ReadKnownFolders_ReturnsDesktopAndDownloads_MatchingTryResolve()
    {
        var folders = KnownPaths.ReadKnownFolders();

        Assert.True(KnownPaths.TryResolve("デスクトップ", out var desktop));
        Assert.True(KnownPaths.TryResolve("ダウンロード", out var downloads));
        var desktopEntry = Assert.Single(folders, f => f.Kind == KnownFolderKind.Desktop);
        var downloadsEntry = Assert.Single(folders, f => f.Kind == KnownFolderKind.Downloads);
        Assert.Equal(desktop, desktopEntry.Path);
        Assert.Equal(downloads, downloadsEntry.Path);
        Assert.All(folders, f => Assert.False(string.IsNullOrEmpty(f.Path)));
    }

    [Fact]
    public void KnownPaths_Unknown_ReturnsFalse()
    {
        Assert.False(KnownPaths.TryResolve("C:\\Windows", out var parsingName));
        Assert.Equal("", parsingName);
    }

    [Fact]
    public void DisplayName_Pc_IsNotTheClsid_AndUnknownFallsBack()
    {
        var name = KnownPaths.DisplayName("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}");
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.DoesNotContain("20D04FE0", name, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("::{00000000-0000-0000-0000-000000000001}", KnownPaths.DisplayName("::{00000000-0000-0000-0000-000000000001}"));
    }
}
