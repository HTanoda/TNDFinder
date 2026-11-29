using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class DriveMapTests
{
    private const string KRoot = @"\\192.0.2.10\共有_サンプル課";

    [Fact]
    public void Add_UppercasesLetter_StripsTrailingBackslash()
    {
        var map = new DriveMap();
        map.Add('k', KRoot + @"\");
        Assert.Equal(KRoot, map.Entries['K']);
    }

    [Fact]
    public void ToUnc_ReplacesMappedLetter()
    {
        var map = new DriveMap();
        map.Add('K', KRoot);
        Assert.Equal(KRoot + @"\02_文書", map.ToUnc(@"K:\02_文書"));
        Assert.Equal(KRoot + @"\02_文書", map.ToUnc(@"k:\02_文書"));
        Assert.Equal(KRoot, map.ToUnc("K:"));
    }

    [Fact]
    public void ToUnc_UnmappedUnchanged()
    {
        var map = new DriveMap();
        map.Add('K', KRoot);
        Assert.Equal(@"C:\x", map.ToUnc(@"C:\x"));
    }

    [Fact]
    public void ToLetter_ReplacesUncRoot_CaseInsensitive()
    {
        var map = new DriveMap();
        map.Add('K', KRoot);
        Assert.Equal(@"K:\02_文書", map.ToLetter(KRoot.ToUpperInvariant() + @"\02_文書"));
        Assert.Equal("K:", map.ToLetter(KRoot));
    }

    [Fact]
    public void ToLetter_PrefixOfLongerShareName_Unchanged()
    {
        var map = new DriveMap();
        map.Add('K', KRoot);
        var other = KRoot + "2" + @"\x";
        Assert.Equal(other, map.ToLetter(other));
    }
}
