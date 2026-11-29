using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class PathRedactorTests
{
    [Fact]
    public void Tail_ReturnsLastSegment()
    {
        Assert.Equal("x", PathRedactor.Tail(@"K:\02_文書\x"));
        Assert.Equal("x", PathRedactor.Tail(@"K:\02_文書\x\"));
    }

    [Fact]
    public void Tail_DriveRoot_Unchanged()
    {
        Assert.Equal(@"K:\", PathRedactor.Tail(@"K:\"));
        Assert.Equal(@"K:\", PathRedactor.Tail(@"k:\"));
    }

    [Fact]
    public void Tail_UncChild_ReturnsLastSegment()
    {
        Assert.Equal("dept", PathRedactor.Tail(@"\\192.0.2.10\share\dept"));
        Assert.Equal("dept", PathRedactor.Tail(@"\\192.0.2.10\share\dept\"));
    }

    [Fact]
    public void Tail_UncRoot_DoesNotExposeServerOrShare()
    {
        Assert.Equal(PathRedactor.UncRoot, PathRedactor.Tail(@"\\192.0.2.10\share"));
        Assert.Equal(PathRedactor.UncRoot, PathRedactor.Tail(@"\\192.0.2.10\share\"));
        Assert.Equal("UNC の根", PathRedactor.UncRoot);
    }

    [Fact]
    public void Tail_UncServerOnly_DoesNotExposeServer()
    {
        // サーバー名だけの形 (共有名なし。PathNormalizer は Invalid と見る) も、サーバー名を残さない
        Assert.Equal(PathRedactor.UncRoot, PathRedactor.Tail(@"\\192.0.2.10"));
        Assert.Equal(PathRedactor.UncRoot, PathRedactor.Tail(@"\\192.0.2.10\"));
        Assert.Equal(PathRedactor.UncRoot, PathRedactor.Tail(@"\\demo-sv"));
    }
}
