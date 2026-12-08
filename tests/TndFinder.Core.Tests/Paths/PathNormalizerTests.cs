using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class PathNormalizerTests
{
    private const string KRoot = @"\\192.0.2.10\共有_サンプル課";

    private static DriveMap MakeMap()
    {
        var map = new DriveMap();
        map.Add('K', KRoot);
        return map;
    }

    [Theory]
    [InlineData(@"k:\02_文書\x\", @"K:\02_文書\x")]
    [InlineData(@"K:/02_文書//x", @"K:\02_文書\x")]
    [InlineData(@"\\192.0.2.10\共有_サンプル課\02_文書\", @"\\192.0.2.10\共有_サンプル課\02_文書")]
    [InlineData(@"K:\", @"K:\")]
    [InlineData(@"  k:\Abc\  ", @"K:\Abc")]
    [InlineData(@"\\s\share\", @"\\s\share")]
    [InlineData(@"\\\\s\\share\\x", @"\\s\share\x")]
    public void Normalize_CanonicalForm(string input, string expected)
    {
        Assert.Equal(expected, PathNormalizer.Normalize(input, null));
    }

    // 名前の末尾の全角スペース (や NBSP) は名前の一部。Win32 が落とすのは半角スペースとピリオドだけなので、削ると別のフォルダーを指す
    [Theory]
    [InlineData("K:\\a\\資料\u3000", "K:\\a\\資料\u3000")]
    [InlineData("K:\\a\\資料\u3000\\", "K:\\a\\資料\u3000")]
    [InlineData("  K:\\a\\資料\u3000 \r\n", "K:\\a\\資料\u3000")]
    [InlineData("\u3000K:\\a\\資料", "K:\\a\\資料")]
    [InlineData("\\\\s\\share\\資料\u00A0", "\\\\s\\share\\資料\u00A0")]
    public void Normalize_KeepsTrailingNonAsciiSpaceOfTheName(string input, string expected)
    {
        Assert.Equal(expected, PathNormalizer.Normalize(input, null));
        Assert.Equal(PathNormalizer.Classify(expected), PathNormalizer.Classify(input));
        Assert.Equal(PathNormalizer.RootOf(expected), PathNormalizer.RootOf(input));
    }

    // 特殊な名前は、今までどおり前後の空白をすべて除く (アドレスに「PC」と全角スペースを打っても PC が開く)
    [Theory]
    [InlineData("PC　", "PC")]
    [InlineData("　デスクトップ　 ", "デスクトップ")]
    [InlineData("shell:Downloads　", "shell:Downloads")]
    public void Normalize_SpecialName_IgnoresFullWidthSpaceAround(string input, string expected)
    {
        Assert.Equal(PathKind.Special, PathNormalizer.Classify(input));
        Assert.Equal(expected, PathNormalizer.Normalize(input, null));
    }

    [Theory]
    [InlineData("about:blank")]
    [InlineData("デスクトップ")]
    [InlineData(@"0")]
    public void Normalize_SpecialOrInvalid_ReturnsTrimmedInput(string input)
    {
        Assert.Equal(input, PathNormalizer.Normalize("  " + input + "  ", null));
    }

    [Fact]
    public void Normalize_WithMap_UncBecomesLetter()
    {
        var map = MakeMap();
        Assert.Equal(@"K:\02_文書", PathNormalizer.Normalize(KRoot + @"\02_文書", map));
        Assert.Equal(@"K:\", PathNormalizer.Normalize(KRoot + @"\", map));
    }

    [Fact]
    public void AreSame_LetterAndUnc_True()
    {
        var map = MakeMap();
        Assert.True(PathNormalizer.AreSame(@"K:\02_文書\x", KRoot + @"\02_文書\x\", map));
    }

    [Fact]
    public void AreSame_CaseDiffers_True()
    {
        Assert.True(PathNormalizer.AreSame(@"K:\A", @"k:\a", MakeMap()));
    }

    [Fact]
    public void AreSame_Different_False()
    {
        Assert.False(PathNormalizer.AreSame(@"K:\A", @"K:\B", MakeMap()));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("作業メモ")]
    [InlineData(@"下書き\R7集計")]
    public void Classify_RelativeOrGarbage_Invalid(string p)
    {
        Assert.Equal(PathKind.Invalid, PathNormalizer.Classify(p));
    }

    [Theory]
    [InlineData("about:blank")]
    [InlineData("デスクトップ")]
    [InlineData("search:x")]
    [InlineData("search-ms:query=x")]
    [InlineData("shell:Downloads")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("PC")]
    public void Classify_Special(string p)
    {
        Assert.Equal(PathKind.Special, PathNormalizer.Classify(p));
    }

    [Theory]
    [InlineData(@"K:\a\b")]
    [InlineData(@"k:/a")]
    public void Classify_Absolute(string p)
    {
        Assert.Equal(PathKind.Absolute, PathNormalizer.Classify(p));
    }

    [Theory]
    [InlineData(@"\\s\share\x")]
    public void Classify_Unc(string p)
    {
        Assert.Equal(PathKind.Unc, PathNormalizer.Classify(p));
    }

    [Fact]
    public void Classify_ServerOnlyUnc_Invalid()
    {
        Assert.Equal(PathKind.Invalid, PathNormalizer.Classify(@"\\server"));
    }

    [Theory]
    [InlineData(@"K:\a\b", @"K:\")]
    [InlineData(@"\\s\share\x\y", @"\\s\share")]
    [InlineData("about:blank", null)]
    [InlineData("作業メモ", null)]
    public void RootOf_Cases(string p, string? root)
    {
        Assert.Equal(root, PathNormalizer.RootOf(p));
    }

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"k:")]
    public void ParentOf_DriveRoot_Null(string p)
    {
        Assert.Null(PathNormalizer.ParentOf(p));
    }

    [Theory]
    [InlineData(@"\\srv\share")]
    [InlineData(@"\\srv\share\")]
    public void ParentOf_UncShareRoot_Null(string p)
    {
        Assert.Null(PathNormalizer.ParentOf(p));
    }

    [Theory]
    [InlineData(@"C:\a", @"C:\")]
    [InlineData(@"C:\a\b\", @"C:\a")]
    [InlineData(@"\\srv\share\x", @"\\srv\share")]
    [InlineData(@"\\srv\share\x\y", @"\\srv\share\x")]
    public void ParentOf_Nested(string p, string parent)
    {
        Assert.Equal(parent, PathNormalizer.ParentOf(p));
    }

    [Theory]
    [InlineData(@"C:\a", @"C:\a\b", @"C:\a\b")]
    [InlineData(@"c:\A\", @"C:\a\b\c", @"C:\a\b")]
    [InlineData(@"C:\", @"C:\a\b", @"C:\a")]
    [InlineData(@"\\srv\share", @"\\srv\share\x\y", @"\\srv\share\x")]
    public void ChildToward_Ancestor_ReturnsChildOnTheWay(string ancestor, string descendant, string expected)
    {
        Assert.Equal(expected, PathNormalizer.ChildToward(ancestor, descendant));
    }

    [Theory]
    [InlineData(@"C:\a\b", @"C:\a")]
    [InlineData(@"C:\a", @"C:\a")]
    [InlineData(@"C:\a", @"C:\ab\c")]
    [InlineData(@"D:\a", @"C:\a\b")]
    [InlineData("PC", @"C:\a")]
    public void ChildToward_NotAnAncestor_Null(string ancestor, string descendant)
    {
        Assert.Null(PathNormalizer.ChildToward(ancestor, descendant));
    }

    [Theory]
    [InlineData("PC")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    [InlineData("relative")]
    [InlineData("")]
    public void ParentOf_SpecialOrInvalid_Null(string p)
    {
        Assert.Null(PathNormalizer.ParentOf(p));
    }
}
