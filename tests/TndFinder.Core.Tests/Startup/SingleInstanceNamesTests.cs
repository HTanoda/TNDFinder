using TndFinder.Core.Startup;

namespace TndFinder.Core.Tests.Startup;

public class SingleInstanceNamesTests
{
    private const string BaseMutex = @"Local\TndFinder.SingleInstance.{00000000-0000-0000-0000-000000000000}";
    private const string BasePipe = "TndFinder.{00000000-0000-0000-0000-000000000000}";

    [Fact]
    public void Null_KeepsTheBaseNames()
    {
        var (mutex, pipe) = SingleInstanceNames.For(BaseMutex, BasePipe, null);
        Assert.Equal(BaseMutex, mutex);
        Assert.Equal(BasePipe, pipe);
    }

    [Fact]
    public void CaseAndTrailingBackslash_GiveTheSameNames()
    {
        var a = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x");
        var b = SingleInstanceNames.For(BaseMutex, BasePipe, @"c:\TMP\x\");
        Assert.Equal(a, b);
    }

    [Fact]
    public void NameEndingWithFullWidthSpace_IsADifferentFolder()
    {
        var x = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x");
        var wide = SingleInstanceNames.For(BaseMutex, BasePipe, "C:\\tmp\\x\u3000");
        Assert.NotEqual(x.Mutex, wide.Mutex);
        Assert.NotEqual(x.Pipe, wide.Pipe);
    }

    [Fact]
    public void DifferentFolders_GiveDifferentNames_AndDifferFromTheBase()
    {
        var x = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x");
        var y = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\y");
        Assert.NotEqual(x.Mutex, y.Mutex);
        Assert.NotEqual(x.Pipe, y.Pipe);
        Assert.NotEqual(BaseMutex, x.Mutex);
        Assert.NotEqual(BasePipe, x.Pipe);
        Assert.NotEqual(BaseMutex, y.Mutex);
        Assert.NotEqual(BasePipe, y.Pipe);
    }

    // Task 6 A2: --data-dir で既定のフォルダーそのものを指した起動は、ふつうの起動と同じ名前 (同時に同じデータを書かない)
    [Theory]
    [InlineData(@"C:\Users\someone\AppData\Local\TND Finder", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"c:\users\SOMEONE\appdata\local\tnd finder", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"C:\Users\someone\AppData\Local\TND Finder\", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"C:\Users\someone\AppData\Local\TND Finder", @"C:\Users\someone\AppData\Local\TND Finder\")]
    [InlineData(@"C:\Users\someone\AppData\Local\Temp\..\TND Finder", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"C:/Users/someone/AppData/Local/TND Finder/", @"C:\Users\someone\AppData\Local\TND Finder")]
    public void DataDirThatIsTheDefaultFolder_KeepsTheBaseNames(string dataDir, string defaultDir)
    {
        var (mutex, pipe) = SingleInstanceNames.For(BaseMutex, BasePipe, dataDir, defaultDir);

        Assert.Equal(BaseMutex, mutex);
        Assert.Equal(BasePipe, pipe);
    }

    // Task 6 E5: \\?\ の付いた書き方も同じ場所と見る (8.3 形式の短い名前とジャンクションは追わない)
    [Theory]
    [InlineData(@"\\?\C:\Users\someone\AppData\Local\TND Finder", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"\\?\c:\users\someone\appdata\local\tnd finder\", @"C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"C:\Users\someone\AppData\Local\TND Finder", @"\\?\C:\Users\someone\AppData\Local\TND Finder")]
    [InlineData(@"\\?\UNC\server\share\TND Finder", @"\\server\share\TND Finder")]
    public void ExtendedLengthPrefix_IsTheSamePlace(string dataDir, string defaultDir)
    {
        Assert.Equal(BaseMutex, SingleInstanceNames.For(BaseMutex, BasePipe, dataDir, defaultDir).Mutex);
    }

    [Fact]
    public void RelativeDataDirThatResolvesToTheDefaultFolder_KeepsTheBaseNames()
    {
        // 相対パスは今のフォルダーから絶対パスにする (AppPaths.UseDataDir と同じ)。ファイルシステムには触れない
        var defaultDir = Path.Combine(Environment.CurrentDirectory, "tnd-default-data");

        var (mutex, _) = SingleInstanceNames.For(BaseMutex, BasePipe, @".\sub\..\tnd-default-data", defaultDir);

        Assert.Equal(BaseMutex, mutex);
    }

    [Fact]
    public void DataDirOtherThanTheDefault_StillGetsItsOwnNames()
    {
        var (mutex, _) = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x", @"C:\Users\someone\AppData\Local\TND Finder");

        Assert.Equal(SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x").Mutex, mutex);
        Assert.NotEqual(BaseMutex, mutex);
    }

    [Fact]
    public void Suffix_IsDashAndEightHexDigitsOfSha256()
    {
        // SHA-256("C:\TMP\X") の先頭 8 桁 (UTF-8)。値はテストの中で計算して、形と値の両方を固定する
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(@"C:\TMP\X")))[..8];
        var (mutex, pipe) = SingleInstanceNames.For(BaseMutex, BasePipe, @"C:\tmp\x");
        Assert.Equal(BaseMutex + "-" + expected, mutex);
        Assert.Equal(BasePipe + "-" + expected, pipe);
    }
}
