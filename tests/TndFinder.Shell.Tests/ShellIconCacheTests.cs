using System.Windows.Media;
using TndFinder.Core.Paths;

namespace TndFinder.Shell.Tests;

public sealed class ShellIconCacheTests
{
    [Fact]
    public void Default_ReturnsFrozenImages_SameInstanceEachCall()
    {
        using var cache = new ShellIconCache();

        var folder = cache.Default(isDirectory: true);
        var file = cache.Default(isDirectory: false);

        Assert.True(folder.IsFrozen);
        Assert.True(file.IsFrozen);
        Assert.Same(folder, cache.Default(isDirectory: true));
    }

    [Fact]
    public async Task GetAsync_SameExtension_ReturnsCachedFrozenInstance()
    {
        using var cache = new ShellIconCache();

        ImageSource a = await cache.GetAsync(@"\\192.0.2.1\x\a.txt", false, 0x80, CancellationToken.None);
        ImageSource b = await cache.GetAsync(@"\\192.0.2.1\x\B.TXT", false, 0x80, CancellationToken.None);

        Assert.True(a.IsFrozen);
        Assert.Same(a, b);
    }

    [Fact]
    public async Task GetKnownFolderAsync_SameKind_SameInstance()
    {
        using var cache = new ShellIconCache();

        var a = await cache.GetKnownFolderAsync(KnownFolderKind.Documents, CancellationToken.None);
        var b = await cache.GetKnownFolderAsync(KnownFolderKind.Documents, CancellationToken.None);

        Assert.NotNull(a);
        Assert.True(a.IsFrozen);
        Assert.Same(a, b);
    }

    [Fact]
    public async Task GetKnownFolderAsync_Desktop_SameInstanceAsSpecialName()
    {
        using var cache = new ShellIconCache();

        var known = await cache.GetKnownFolderAsync(KnownFolderKind.Desktop, CancellationToken.None);
        var special = await cache.GetSpecialAsync("デスクトップ", CancellationToken.None);
        var knownDownloads = await cache.GetKnownFolderAsync(KnownFolderKind.Downloads, CancellationToken.None);
        var specialDownloads = await cache.GetSpecialAsync("ダウンロード", CancellationToken.None);

        Assert.NotNull(known);
        Assert.Same(known, special);
        Assert.NotNull(knownDownloads);
        Assert.Same(knownDownloads, specialDownloads);
    }

    [Fact]
    public async Task GetKnownFolderAsync_AllSixKinds_ReturnAnIcon()
    {
        using var cache = new ShellIconCache();
        // 登録に値が無い職場 PC を想定: 控えの表だけで 6 つとも引けること。
        cache.FolderIconResourceReader = _ => null;

        foreach (var kind in Enum.GetValues<KnownFolderKind>())
        {
            var icon = await cache.GetKnownFolderAsync(kind, CancellationToken.None);
            Assert.True(icon is not null, kind.ToString());
        }
    }

    [Fact]
    public async Task GetKnownFolderAsync_RegistryReaderFailure_IsNotTreatedAsMissingValue()
    {
        using var cache = new ShellIconCache();
        cache.FolderIconResourceReader = _ => throw new UnauthorizedAccessException();

        // 「値が無い」(控えの表を使う) と「読めなかった」(絵を出さず null、キャッシュもしない) を区別する。
        Assert.Null(await cache.GetKnownFolderAsync(KnownFolderKind.Music, CancellationToken.None));

        cache.FolderIconResourceReader = _ => null;
        Assert.NotNull(await cache.GetKnownFolderAsync(KnownFolderKind.Music, CancellationToken.None));
    }

    [Fact]
    public async Task GetAsync_LinkOffTheFixedDisk_IconFollowsTheTargetKind()
    {
        var dir = Path.Combine(Path.GetTempPath(), "TndFinderIconLnk-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "行き先のフォルダー"));
        File.WriteAllText(Path.Combine(dir, "行き先のファイル.txt"), "x");
        File.WriteAllText(Path.Combine(dir, "行き先の画像.bmp"), "x");
        var broken = Path.Combine(dir, "壊れた.lnk");
        File.WriteAllText(broken, "not a link");
        try
        {
            var folderLinkA = ShellLaunchLinkTests.CreateLink(dir, "フォルダーA.lnk", Path.Combine(dir, "行き先のフォルダー"));
            var folderLinkB = ShellLaunchLinkTests.CreateLink(dir, "フォルダーB.lnk", Path.Combine(dir, "行き先のフォルダー"));
            var fileLinkA = ShellLaunchLinkTests.CreateLink(dir, "ファイルA.lnk", Path.Combine(dir, "行き先のファイル.txt"));
            var fileLinkB = ShellLaunchLinkTests.CreateLink(dir, "ファイルB.lnk", Path.Combine(dir, "行き先のファイル.txt"));
            var imageLink = ShellLaunchLinkTests.CreateLink(dir, "画像.lnk", Path.Combine(dir, "行き先の画像.bmp"));
            using var cache = new ShellIconCache();
            cache.LocalFixedDriveCheck = _ => false; // 共有・USB に在る形

            var folderA = await cache.GetAsync(folderLinkA, false, 0x80, CancellationToken.None);
            var folderB = await cache.GetAsync(folderLinkB, false, 0x80, CancellationToken.None);
            var fileA = await cache.GetAsync(fileLinkA, false, 0x80, CancellationToken.None);
            var fileB = await cache.GetAsync(fileLinkB, false, 0x80, CancellationToken.None);
            var image = await cache.GetAsync(imageLink, false, 0x80, CancellationToken.None);
            var unreadable = await cache.GetAsync(broken, false, 0x80, CancellationToken.None);

            Assert.Same(folderA, folderB);
            Assert.Same(fileA, fileB);
            Assert.NotSame(folderA, fileA);
            Assert.NotSame(fileA, image);
            Assert.NotSame(fileA, unreadable);
            Assert.NotSame(folderA, unreadable);
            Assert.NotSame(cache.Default(isDirectory: true), folderA);
            Assert.NotSame(cache.Default(isDirectory: false), fileA);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task GetAsync_CancelledBeforeProcessing_Throws()
    {
        using var cache = new ShellIconCache();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cache.GetAsync(@"C:\x.unusedext", false, 0x80, cts.Token));
    }
}
