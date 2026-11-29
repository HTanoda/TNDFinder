using TndFinder.Core.Network;

namespace TndFinder.Core.Tests.Network;

public class NetworkRootChipsTests
{
    [Fact]
    public void Select_UncMappedToShownDrive_KeepsOnlyDrive()
    {
        var result = NetworkRootChips.Select(
            new[] { "K:\\", "\\\\srv01\\share-a" },
            new[] { ("K:\\", (string?)"\\\\srv01\\share-a") });

        Assert.Equal(new[] { "K:\\" }, result);
    }

    [Fact]
    public void Select_CaseAndTrailingSlashIgnored()
    {
        var result = NetworkRootChips.Select(
            new[] { "K:\\", "\\\\srv01\\share-a" },
            new[] { ("K:\\", (string?)"\\\\SRV01\\Share-A\\") });

        Assert.Equal(new[] { "K:\\" }, result);
    }

    [Fact]
    public void Select_DriveNotInRoots_KeepsUnc()
    {
        var result = NetworkRootChips.Select(
            new[] { "\\\\srv01\\share-a" },
            new[] { ("K:\\", (string?)"\\\\srv01\\share-a") });

        Assert.Equal(new[] { "\\\\srv01\\share-a" }, result);
    }

    [Fact]
    public void Select_UncNull_KeepsBoth()
    {
        var result = NetworkRootChips.Select(
            new[] { "K:\\", "\\\\srv01\\share-a" },
            new[] { ("K:\\", (string?)null) });

        Assert.Equal(new[] { "K:\\", "\\\\srv01\\share-a" }, result);
    }

    [Fact]
    public void Select_SubfolderOfShare_NotAMatch()
    {
        var result = NetworkRootChips.Select(
            new[] { "K:\\", "\\\\srv01\\share-a" },
            new[] { ("K:\\", (string?)"\\\\srv01\\share-ab") });

        Assert.Equal(new[] { "K:\\", "\\\\srv01\\share-a" }, result);
    }

    [Fact]
    public void Select_PreservesOrder()
    {
        var result = NetworkRootChips.Select(
            new[] { "\\\\srv02\\data", "K:\\", "\\\\srv01\\share-a", "M:\\" },
            new[] { ("K:\\", (string?)"\\\\srv01\\share-a"), ("M:\\", (string?)null) });

        Assert.Equal(new[] { "\\\\srv02\\data", "K:\\", "M:\\" }, result);
    }
}
