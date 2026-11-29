using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Tree;

namespace TndFinder.Core.Tests.Tree;

public class TreeListingSyncTests
{
    private static ListingEntry Folder(string name, uint attributes = 0) => new() { Name = name, IsDirectory = true, Attributes = attributes };

    private static ListingEntry File(string name, uint attributes = 0) => new() { Name = name, IsDirectory = false, Attributes = attributes };

    [Fact]
    public void FolderNames_SkipsFiles()
    {
        var items = new[] { Folder("見積"), File("一覧.xlsx"), Folder("請求"), File("メモ.txt") };

        Assert.Equal(new[] { "見積", "請求" }, TreeListingSync.FolderNames(items, showHidden: false));
        Assert.Equal(new[] { "見積", "請求" }, TreeListingSync.FolderNames(items, showHidden: true));
    }

    [Fact]
    public void FolderNames_HiddenOff_SkipsHiddenAndTildeDollarFolders()
    {
        var items = new[]
        {
            Folder("見積"),
            Folder("隠し_01", ItemFade.HiddenAttribute),
            Folder("~$作業"),
            Folder("~作業_02"),
            Folder("システム_03", 0x4),
        };

        // 隠し属性と ~$ は隠す。~ だけ・システム属性だけは隠さない (ItemFade.IsHiddenItem と同じ)
        Assert.Equal(new[] { "見積", "~作業_02", "システム_03" }, TreeListingSync.FolderNames(items, showHidden: false));
    }

    [Fact]
    public void FolderNames_HiddenOn_KeepsAll()
    {
        var items = new[]
        {
            Folder("見積"),
            Folder("隠し_01", ItemFade.HiddenAttribute),
            Folder("~$作業"),
            Folder("~隠し_02", ItemFade.HiddenAttribute),
        };

        // ~ で始まる隠しフォルダーも残す (一覧の L03 の決まりはファイルだけ。ツリーは IsHiddenItem の決まり)
        Assert.Equal(new[] { "見積", "隠し_01", "~$作業", "~隠し_02" }, TreeListingSync.FolderNames(items, showHidden: true));
    }

    [Fact]
    public void SameNames_IgnoresCaseAndOrder()
    {
        Assert.True(TreeListingSync.SameNames(new[] { "Alpha", "beta", "見積" }, new[] { "見積", "ALPHA", "Beta" }));
        Assert.True(TreeListingSync.SameNames(Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact]
    public void SameNames_DifferentCount_False()
    {
        Assert.False(TreeListingSync.SameNames(new[] { "見積", "請求" }, new[] { "見積", "請求", "納品" }));
        Assert.False(TreeListingSync.SameNames(new[] { "見積" }, Array.Empty<string>()));
    }

    [Fact]
    public void SameNames_SameCountDifferentName_False()
    {
        Assert.False(TreeListingSync.SameNames(new[] { "見積", "請求" }, new[] { "見積", "請求-済" }));
    }

    [Fact]
    public void SameNames_DuplicatesDifferingOnlyInCase_AreOneName()
    {
        // 大文字と小文字を区別しない集まり: 「A」と「a」は 1 つの名前
        Assert.True(TreeListingSync.SameNames(new[] { "A", "a" }, new[] { "A" }));
        Assert.True(TreeListingSync.SameNames(new[] { "A", "A", "B" }, new[] { "A", "B", "B" }));
        Assert.False(TreeListingSync.SameNames(new[] { "A", "a" }, new[] { "A", "B" }));
    }

    [Fact]
    public void Signature_Duplicates_SameValueAsTheSet()
    {
        // 同じ集まり (SameNames が true) なら同じ印
        Assert.Equal(TreeListingSync.Signature(new[] { "A" }), TreeListingSync.Signature(new[] { "A", "a" }));
        Assert.Equal(TreeListingSync.Signature(new[] { "A", "A", "B" }), TreeListingSync.Signature(new[] { "A", "B", "B" }));
    }

    [Fact]
    public void Signature_SameSet_SameValue_RegardlessOfOrderAndCase()
    {
        var a = TreeListingSync.Signature(new[] { "Alpha", "beta", "見積" });
        var b = TreeListingSync.Signature(new[] { "見積", "BETA", "alpha" });

        Assert.False(string.IsNullOrEmpty(a));
        Assert.Equal(a, b);
    }

    [Fact]
    public void Signature_DifferentSet_DifferentValue()
    {
        var baseSig = TreeListingSync.Signature(new[] { "見積", "請求" });

        // 名前 1 つの違い
        Assert.NotEqual(baseSig, TreeListingSync.Signature(new[] { "見積", "請求-済" }));
        // 個数の違い
        Assert.NotEqual(baseSig, TreeListingSync.Signature(new[] { "見積", "請求", "納品" }));
        Assert.NotEqual(baseSig, TreeListingSync.Signature(new[] { "見積" }));
        // 区切りをまたいでも別の集まり
        Assert.NotEqual(TreeListingSync.Signature(new[] { "ab", "c" }), TreeListingSync.Signature(new[] { "a", "bc" }));
    }
}
