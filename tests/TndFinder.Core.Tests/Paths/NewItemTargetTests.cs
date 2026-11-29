using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

/// <summary>「＋」の作り先の確かめ (開いたときのフォルダーと確定のときのフォルダー)。名前は架空。</summary>
public class NewItemTargetTests
{
    private const string Docs = @"C:\作業\02_文書";

    [Fact]
    public void The_same_folder_passes_and_another_folder_does_not()
    {
        Assert.Equal((true, false), (NewItemTarget.SameFolder(Docs, Docs), NewItemTarget.SameFolder(Docs, @"C:\作業")));
    }

    [Fact]
    public void Case_and_a_trailing_separator_do_not_make_another_folder()
    {
        Assert.Equal((true, true), (NewItemTarget.SameFolder(@"C:\作業\Report", @"c:\作業\REPORT"), NewItemTarget.SameFolder(Docs, Docs + @"\")));
    }

    [Fact]
    public void An_unknown_folder_on_either_side_does_not_pass()
    {
        // 開いたとき・確定のときのどちらかが分からない (一覧が無い・PC など) なら作らない
        Assert.Equal((true, false, false, false),
            (NewItemTarget.SameFolder(Docs, Docs), NewItemTarget.SameFolder(null, Docs), NewItemTarget.SameFolder(Docs, null), NewItemTarget.SameFolder("", "")));
    }
}
