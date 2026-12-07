using System.ComponentModel;
using TndFinder.Core.Model;

namespace TndFinder.Shell.Tests;

public sealed class ShellEnumeratorTests : IDisposable
{
    private readonly string _root;

    public ShellEnumeratorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "tndfinder-enum-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task<List<ListingEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var list = new List<ListingEntry>();
        await foreach (var e in new ShellEnumerator().EnumerateAsync(path, ct))
        {
            list.Add(e);
        }
        return list;
    }

    [Fact]
    public async Task Enumerate_TempDirWithFiles_ReturnsAll()
    {
        File.WriteAllBytes(Path.Combine(_root, "empty.txt"), Array.Empty<byte>());
        File.WriteAllBytes(Path.Combine(_root, "one.bin"), new byte[1]);
        File.WriteAllBytes(Path.Combine(_root, "kilo.dat"), new byte[1024]);
        Directory.CreateDirectory(Path.Combine(_root, "dirA"));
        Directory.CreateDirectory(Path.Combine(_root, "dirB"));

        var entries = await ListAsync(_root);

        Assert.Equal(
            new[] { "dirA", "dirB", "empty.txt", "kilo.dat", "one.bin" },
            entries.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(entries, e => e.Name is "." or "..");

        var expectedSizes = new Dictionary<string, long> { ["empty.txt"] = 0, ["one.bin"] = 1, ["kilo.dat"] = 1024 };
        foreach (var e in entries)
        {
            var full = Path.Combine(_root, e.Name);
            var isDir = e.Name.StartsWith("dir", StringComparison.Ordinal);
            Assert.Equal(isDir, e.IsDirectory);
            if (!isDir)
            {
                Assert.Equal(expectedSizes[e.Name], e.Size);
            }
            var expectedModified = isDir ? Directory.GetLastWriteTimeUtc(full) : File.GetLastWriteTimeUtc(full);
            Assert.True(
                (e.Modified.UtcDateTime - expectedModified).Duration() <= TimeSpan.FromSeconds(2),
                $"{e.Name}: {e.Modified.UtcDateTime:o} vs {expectedModified:o}");
            Assert.Null(e.ParsingName);
            Assert.False(string.IsNullOrEmpty(e.TypeText), $"{e.Name} has no TypeText");
            Assert.Equal(isDir, (e.Attributes & (uint)FileAttributes.Directory) != 0);
        }
    }

    [Fact]
    public async Task Enumerate_DirNameEndsWithFullWidthSpace_ListsThatDir()
    {
        var dir = Path.Combine(_root, "末尾　");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "inside.txt"), Array.Empty<byte>());

        var entries = await ListAsync(dir);

        Assert.Equal(new[] { "inside.txt" }, entries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public async Task Enumerate_EmptyDir_ReturnsNoItems_NoThrow()
    {
        var entries = await ListAsync(_root);

        Assert.Empty(entries);
    }

    [Fact]
    public async Task Enumerate_MissingPath_ThrowsWin32_3()
    {
        var missing = Path.Combine(_root, "no-such");

        var ex = await Assert.ThrowsAsync<Win32Exception>(() => ListAsync(missing));

        Assert.Equal(3, ex.NativeErrorCode);
    }

    [Fact]
    public async Task Enumerate_Cancelled_ThrowsOperationCanceled()
    {
        File.WriteAllBytes(Path.Combine(_root, "a.txt"), new byte[1]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ListAsync(_root, cts.Token));
    }

    [Fact]
    public async Task Enumerate_PathLongerThanMaxPath_ListsItems()
    {
        // 260 文字を超えるフォルダー (.NET の Directory は内部で \\?\ を付けて作れる)
        var deep = _root;
        while (deep.Length <= 300)
        {
            deep = Path.Combine(deep, new string('d', 60));
        }
        Directory.CreateDirectory(deep);
        File.WriteAllBytes(Path.Combine(deep, "inside.txt"), new byte[3]);

        var entries = await ListAsync(deep);

        var e = Assert.Single(entries);
        Assert.Equal("inside.txt", e.Name);
        Assert.Equal(3, e.Size);
        Assert.Null(e.ParsingName);
    }

    [Fact]
    public async Task Enumerate_EmptyFolderLongerThanMaxPath_ReturnsNoItems()
    {
        var deep = _root;
        while (deep.Length <= 300)
        {
            deep = Path.Combine(deep, new string('e', 60));
        }
        Directory.CreateDirectory(deep);

        var entries = await ListAsync(deep);

        Assert.Empty(entries);
    }

    [Fact]
    public async Task Enumerate_Pc_ReturnsSystemDriveWithParsingName()
    {
        var entries = await ListAsync("PC");

        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Contains(entries, e => e.IsDirectory
            && string.Equals(e.ParsingName, systemRoot, StringComparison.OrdinalIgnoreCase));
    }
}
