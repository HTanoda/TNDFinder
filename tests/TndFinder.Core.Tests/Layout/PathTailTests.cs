using TndFinder.Core.Layout;

namespace TndFinder.Core.Tests.Layout;

public sealed class PathTailTests
{
    private static Func<string, bool> Max(int length) => s => s.Length <= length;

    [Fact]
    public void A_path_that_fits_is_shown_as_it_is()
    {
        Assert.Equal(@"D:\共有_サンプル課\02_文書", PathTail.Fit(@"D:\共有_サンプル課\02_文書", Max(100)));
    }

    [Fact]
    public void A_long_path_keeps_as_many_trailing_folders_as_fit()
    {
        const string path = @"\\192.0.2.10\共有_サンプル課\02_文書\2026年度\20261106_【ABC】見積\作業中";

        Assert.Equal(@"…\20261106_【ABC】見積\作業中", PathTail.Fit(path, Max(@"…\20261106_【ABC】見積\作業中".Length)));
        Assert.Equal(@"…\2026年度\20261106_【ABC】見積\作業中", PathTail.Fit(path, Max(@"…\2026年度\20261106_【ABC】見積\作業中".Length + 3)));
    }

    [Fact]
    public void When_nothing_fits_the_last_folder_alone_is_kept()
    {
        Assert.Equal(@"…\作業中", PathTail.Fit(@"C:\02_文書\作業中", Max(2)));
    }

    [Fact]
    public void A_trailing_separator_does_not_count_as_a_folder()
    {
        Assert.Equal(@"…\b\c", PathTail.Fit(@"C:\a\b\c\", Max(5)));
    }

    [Fact]
    public void A_path_with_one_part_after_the_root_cannot_lose_anything_but_the_root()
    {
        Assert.Equal(@"…\見積", PathTail.Fit(@"C:\見積", Max(4)));
    }
}
