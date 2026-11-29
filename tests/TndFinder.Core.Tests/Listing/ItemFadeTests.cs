using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class ItemFadeTests
{
    [Theory]
    [InlineData("~$見積書.xlsx", 0x20u, true)]   // Office の一時ファイル (名前だけで沈める)
    [InlineData("見積書.xlsx", 0x22u, true)]     // 隠し + アーカイブ
    [InlineData("見積書.xlsx", 0x20u, false)]    // 普通のファイル
    [InlineData("02_文書", 0x12u, true)]         // 隠しフォルダー
    [InlineData("~見積書.xlsx", 0x20u, false)]   // ~ だけでは沈めない
    [InlineData("$~見積書.xlsx", 0x20u, false)]  // 順序が逆
    [InlineData("～＄見積書.xlsx", 0x20u, false)] // 全角の ～＄ (Ordinal で比べる。カルチャの比較で一致させない)
    [InlineData("", 0u, false)]
    [InlineData("見積書.xlsx", 0x4u, false)]     // システムだけ (隠しではない)
    public void IsFaded_NameAndAttributes(string name, uint attributes, bool expected)
    {
        Assert.Equal(expected, ItemFade.IsFaded(name, attributes));
    }

    [Theory]
    [InlineData("~$見積書.xlsx", 0x20u)]
    [InlineData("見積書.xlsx", 0x22u)]
    [InlineData("見積書.xlsx", 0x20u)]
    [InlineData("02_文書", 0x12u)]
    [InlineData("~見積書.xlsx", 0x20u)]
    [InlineData("$~見積書.xlsx", 0x20u)]
    [InlineData("～＄見積書.xlsx", 0x20u)]
    [InlineData("", 0u)]
    [InlineData("見積書.xlsx", 0x4u)]
    public void IsHiddenItem_SameAsIsFaded(string name, uint attributes)
    {
        Assert.Equal(ItemFade.IsFaded(name, attributes), ItemFade.IsHiddenItem(name, attributes));
    }

    // L03 (0.2.5 設計 5.1): 隠し属性が付いていて、名前が ~ で始まるファイルは、隠しファイルを表示するときも出さない (エクスプローラーと同じ)。フォルダーは対象外
    [Theory]
    [InlineData("~$見本.xlsx", 0x22u, false, true)]   // 隠し + ~$ のファイル
    [InlineData("~作業.tmp", 0x22u, false, true)]     // 隠し + ~ のファイル
    [InlineData("~$見本.xlsx", 0x20u, false, false)]  // 隠し属性なし (名前だけの ~$)
    [InlineData("~控え", 0x12u, true, false)]         // 隠し + ~ のフォルダー
    [InlineData("見本~.xlsx", 0x22u, false, false)]   // ~ が先頭でない
    [InlineData("$見本.xlsx", 0x22u, false, false)]   // $ だけ
    [InlineData(".設定", 0x22u, false, false)]        // 隠し + . で始まる
    public void IsProtectedLikeFile_NameAttributesAndKind(string name, uint attributes, bool isDirectory, bool expected)
    {
        Assert.Equal(expected, ItemFade.IsProtectedLikeFile(name, attributes, isDirectory));
    }

    [Theory]
    [InlineData("~$見本.xlsx", 0x22u, false, true, true)]
    [InlineData("~$見本.xlsx", 0x22u, false, false, true)]
    [InlineData("~作業.tmp", 0x22u, false, true, true)]
    [InlineData("~作業.tmp", 0x22u, false, false, true)]
    [InlineData("~$見本.xlsx", 0x20u, false, true, false)]
    [InlineData("~$見本.xlsx", 0x20u, false, false, true)]
    [InlineData("~控え", 0x12u, true, true, false)]
    [InlineData("~控え", 0x12u, true, false, true)]
    [InlineData("見本~.xlsx", 0x22u, false, true, false)]
    [InlineData("見本~.xlsx", 0x22u, false, false, true)]
    [InlineData("$見本.xlsx", 0x22u, false, true, false)]
    [InlineData("$見本.xlsx", 0x22u, false, false, true)]
    [InlineData(".設定", 0x22u, false, true, false)]
    [InlineData(".設定", 0x22u, false, false, true)]
    public void IsHiddenFromList_ByShowHidden(string name, uint attributes, bool isDirectory, bool showHidden, bool expected)
    {
        Assert.Equal(expected, ItemFade.IsHiddenFromList(name, attributes, isDirectory, showHidden));
        if (!showHidden)
        {
            // 表示しない設定の決まりは 0.2.4 のまま
            Assert.Equal(ItemFade.IsHiddenItem(name, attributes), ItemFade.IsHiddenFromList(name, attributes, isDirectory, showHidden));
        }
    }
}
