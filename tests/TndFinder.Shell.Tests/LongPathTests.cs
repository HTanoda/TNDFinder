namespace TndFinder.Shell.Tests;

public sealed class LongPathTests
{
    private static string Deep(string root, int over)
    {
        var s = root;
        while (s.Length <= over)
        {
            s += @"\" + new string('x', 50);
        }
        return s;
    }

    [Theory]
    [InlineData(@"C:\work\data")]
    [InlineData(@"\\server\share\dir")]
    [InlineData(@"C:\")]
    public void ForWin32_ShortPath_Unchanged(string path)
    {
        Assert.Equal(path, LongPath.ForWin32(path));
    }

    [Fact]
    public void ForWin32_LongDrivePath_GetsDevicePrefix()
    {
        var p = Deep(@"C:\work", 300);

        Assert.Equal(@"\\?\" + p, LongPath.ForWin32(p));
    }

    [Fact]
    public void ForWin32_LongUncPath_GetsUncDevicePrefix()
    {
        var p = Deep(@"\\server\share", 300);

        Assert.Equal(@"\\?\UNC\" + p.Substring(2), LongPath.ForWin32(p));
    }

    [Fact]
    public void ForWin32_LongPathWithForwardSlashesAndDots_IsCanonicalizedFirst()
    {
        // \\?\ では Win32 が区切りの / や . / .. を直さない: 先に完全なパスにしてから付ける
        var p = Deep(@"C:\work", 300);
        var messy = p.Replace('\\', '/') + "/sub/../end";

        Assert.Equal(@"\\?\" + p + @"\end", LongPath.ForWin32(messy));
    }

    [Theory]
    [InlineData(@"\\?\C:\already")]
    [InlineData(@"\\.\PIPE\x")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("")]
    public void ForWin32_PrefixedOrNonFileSystem_Unchanged(string path)
    {
        Assert.Equal(path, LongPath.ForWin32(path));
    }

    [Fact]
    public void ForWin32_BoundaryAt248_DirectoryLimit()
    {
        // CreateDirectory などフォルダーの上限は 248 (MAX_PATH - 12)。それ未満はそのまま、以上は接頭辞
        var p247 = @"C:\" + new string('a', 244);
        var p248 = @"C:\" + new string('a', 245);
        Assert.Equal(247, p247.Length);
        Assert.Equal(248, p248.Length);

        Assert.Equal(p247, LongPath.ForWin32(p247));
        Assert.Equal(@"\\?\" + p248, LongPath.ForWin32(p248));
    }
}
