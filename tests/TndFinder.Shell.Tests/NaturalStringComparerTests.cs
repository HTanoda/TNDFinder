using TndFinder.Shell;

namespace TndFinder.Shell.Tests;

public class NaturalStringComparerTests
{
    [Fact]
    public void Compare_NumbersAsNumbers_CaseInsensitive()
    {
        var names = new[] { "file10.txt", "File2.txt", "file1.txt", "案件03", "案件3a", "a" };

        var sorted = names.OrderBy(n => n, NaturalStringComparer.Instance).ToArray();

        Assert.Equal(new[] { "a", "file1.txt", "File2.txt", "file10.txt" }, sorted.Take(4).ToArray());
        Assert.True(NaturalStringComparer.Instance.Compare("ABC", "abc") == 0);
        Assert.True(NaturalStringComparer.Instance.Compare(null, "") == 0);
    }
}
