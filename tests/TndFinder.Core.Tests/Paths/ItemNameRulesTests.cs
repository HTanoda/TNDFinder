using TndFinder.Core.Paths;

namespace TndFinder.Core.Tests.Paths;

public class ItemNameRulesTests
{
    [Theory]
    [InlineData("新しいフォルダー")]
    [InlineData("新しいテキスト ドキュメント.txt")]
    [InlineData("a.b.c")]
    [InlineData(".gitignore")]
    [InlineData("名前 (2)")]
    public void Validate_AcceptsOrdinaryNames(string name)
    {
        Assert.Null(ItemNameRules.Validate(name));
    }

    [Theory]
    [InlineData("a\\b")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("a\tb")]
    public void Validate_RejectsForbiddenCharacters(string name)
    {
        Assert.Equal(ItemNameRules.ForbiddenCharacterMessage, ItemNameRules.Validate(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Validate_RejectsEmptyOrWhitespace(string? name)
    {
        Assert.Equal(ItemNameRules.EmptyMessage, ItemNameRules.Validate(name));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public void Validate_RejectsDotNames(string name)
    {
        Assert.Equal(ItemNameRules.DotNameMessage, ItemNameRules.Validate(name));
    }

    [Theory]
    [InlineData("memo.")]
    [InlineData("memo ")]
    [InlineData("memo. ")]
    public void Validate_RejectsTrailingDotOrSpace(string name)
    {
        Assert.Equal(ItemNameRules.TrailingMessage, ItemNameRules.Validate(name));
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con")]
    [InlineData("Prn")]
    [InlineData("AUX")]
    [InlineData("nul")]
    [InlineData("COM1")]
    [InlineData("com0")]
    [InlineData("LPT9")]
    [InlineData("lpt¹")]
    [InlineData("COM³")]
    [InlineData("CONIN$")]
    [InlineData("conout$")]
    public void Validate_RejectsReservedDeviceNames(string name)
    {
        Assert.Equal(ItemNameRules.ReservedNameMessage, ItemNameRules.Validate(name));
    }

    // エクスプローラー (Windows 11) と同じ: 拡張子が付いた予約の名前は、ふつうの名前として通す (利用者の指示、2026-11-20)
    [Theory]
    [InlineData("CON.log")]
    [InlineData("con.txt")]
    [InlineData("NUL.txt")]
    [InlineData("nul.tar.gz")]
    [InlineData("CON .txt")]
    [InlineData("com0.log")]
    [InlineData("lpt¹.log")]
    [InlineData("conout$.txt")]
    [InlineData("AUX.h")]
    public void Validate_AcceptsReservedDeviceNamesWithAnExtension(string name)
    {
        Assert.Null(ItemNameRules.Validate(name));
    }

    // 末尾の「.」と半角の空白は Windows が落とすので、落としたあとの名前で見る (Validate は末尾の決まりで先に断る。ここは判定そのもの)
    [Theory]
    [InlineData("CON.", true)]
    [InlineData("CON ", true)]
    [InlineData("nul. .", true)]
    [InlineData("CON.log.", false)]
    [InlineData("CON", true)]
    [InlineData("CON.log", false)]
    public void IsReservedDeviceName_IgnoresTrailingDotsAndSpaces(string name, bool expected)
    {
        Assert.Equal(expected, ItemNameRules.IsReservedDeviceName(name));
    }

    [Theory]
    [InlineData("CONTROL")]
    [InlineData("CON1")]
    [InlineData("COM")]
    [InlineData("COM10")]
    [InlineData("COMA")]
    [InlineData("LPT")]
    [InlineData("NULL")]
    [InlineData("memo.CON")]
    [InlineData("memo.nul.txt")]
    [InlineData("_NUL")]
    [InlineData("ＣＯＮ")]
    public void Validate_AcceptsNamesThatOnlyLookLikeReservedOnes(string name)
    {
        Assert.Null(ItemNameRules.Validate(name));
    }

    // ---- 名前の変更の入力欄 (0.2.5 の試用: 「:」を含む名前を確定すると、シェルの名前の変更が戻らなかった) ----

    [Theory]
    [InlineData('\\')]
    [InlineData('/')]
    [InlineData(':')]
    [InlineData('*')]
    [InlineData('?')]
    [InlineData('"')]
    [InlineData('<')]
    [InlineData('>')]
    [InlineData('|')]
    public void IsForbiddenCharacter_IsTrueForEachOfTheNineCharactersOfTheMessage(char c)
    {
        Assert.True(ItemNameRules.IsForbiddenCharacter(c));
        // 知らせの文に出している文字と、判定が同じ 9 つであること (文と判定が別々に変わらない)
        Assert.Contains(c.ToString(), ItemNameRules.ForbiddenCharacterMessage);
        Assert.Equal(ItemNameRules.ForbiddenCharacterMessage, ItemNameRules.Validate("a" + c + "b"));
    }

    [Theory]
    [InlineData('a')]
    [InlineData(' ')]
    [InlineData('.')]
    [InlineData('：')]
    [InlineData('？')]
    [InlineData('￥')]
    [InlineData('\r')]
    [InlineData('\b')]
    public void IsForbiddenCharacter_IsFalseForOrdinaryFullWidthAndControlCharacters(char c)
    {
        // 制御文字は、打鍵のふるいでは見ない (Enter や BackSpace も文字として届く)。確定のときの Validate が断る
        Assert.False(ItemNameRules.IsForbiddenCharacter(c));
    }

    [Theory]
    [InlineData("見積書.txt", false)]
    [InlineData("", false)]
    [InlineData("見積書：控え.txt", false)]
    [InlineData("見積書:控え.txt", true)]
    [InlineData("?", true)]
    [InlineData("\r", false)]
    public void ContainsForbiddenCharacter_LooksOnlyForTheNineCharacters(string text, bool expected)
    {
        Assert.Equal(expected, ItemNameRules.ContainsForbiddenCharacter(text));
    }

    [Theory]
    // 何も落とさない: 元の文字列のまま、Removed は false
    [InlineData("見積書_控え.txt", "見積書_控え.txt", false)]
    [InlineData("", "", false)]
    // 9 つの文字を落とす
    [InlineData("見積書:控え.txt", "見積書控え.txt", true)]
    [InlineData("a\\b/c:d*e?f\"g<h>i|j", "abcdefghij", true)]
    [InlineData(":::", "", true)]
    // 最初の行だけを使う (1 行の入力欄の貼り付けと同じ)。行の区切りだけなら「落とした」と数えない
    [InlineData("見積書.txt\r\n", "見積書.txt", false)]
    [InlineData("見積書.txt\n請求書.txt", "見積書.txt", false)]
    [InlineData("見積:書.txt\r\n請求書.txt", "見積書.txt", true)]
    // 行の区切りは CR・LF だけではない (1 行の入力欄が切る文字の全部)。区切りを先に見て、2 行目を 1 行目につなげない
    [InlineData("見積書\v請求書", "見積書", false)]
    [InlineData("見積書\f請求書", "見積書", false)]
    // 行の区切りでない制御文字 (タブなど) も落とす
    [InlineData("見積\t書.txt", "見積書.txt", true)]
    public void CleanPasted_KeepsTheFirstLineAndDropsForbiddenCharacters(string pasted, string text, bool removed)
    {
        var result = ItemNameRules.CleanPasted(pasted);

        Assert.Equal(text, result.Text);
        Assert.Equal(removed, result.Removed);
        if (text.Length > 0)
        {
            // 落としたあとの文字だけでできた名前は、文字の決まりでは断られない
            Assert.NotEqual(ItemNameRules.ForbiddenCharacterMessage, ItemNameRules.Validate("a" + text));
        }
    }

    [Theory]
    [InlineData(0x000D)]
    [InlineData(0x000A)]
    [InlineData(0x000B)]
    [InlineData(0x000C)]
    [InlineData(0x0085)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void CleanPasted_CutsAtEveryLineSeparatorOfASingleLineBox(int separator)
    {
        // 文字は番号で作る (ソースに行の区切りの文字そのものを書かない)
        var result = ItemNameRules.CleanPasted("見積書" + (char)separator + "請求書");

        Assert.Equal("見積書", result.Text);
        Assert.False(result.Removed);
    }

    [Theory]
    [InlineData("見積書.txt", "見積書.txt")]
    [InlineData("  見積書.txt  ", "見積書.txt")]
    [InlineData("見積書.", "見積書")]
    [InlineData("見積書. . ", "見積書")]
    // 「.」の手前の全角の空白は残す (0.2.5 までと同じ結果: 前は Trim だけで、末尾の「.」はシェルが落としていた)
    [InlineData("見積書　.", "見積書　")]
    [InlineData("見積書　", "見積書")]
    [InlineData("見積書 .txt", "見積書 .txt")]
    [InlineData(".gitignore", ".gitignore")]
    [InlineData(".", "")]
    [InlineData("..", "")]
    [InlineData("   ", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void TrimTyped_DropsSurroundingSpaceAndTrailingDots(string? typed, string expected)
    {
        // エクスプローラー (シェルの名前の変更) と同じ: 末尾の「.」と空白は黙って落ちる (2026-11-20 に試作で確かめた)
        var trimmed = ItemNameRules.TrimTyped(typed);

        Assert.Equal(expected, trimmed);
        if (trimmed.Length > 0)
        {
            Assert.Null(ItemNameRules.Validate(trimmed));
        }
    }

    [Theory]
    // 打ち替えていない → 変えない
    [InlineData("見積書.txt", "見積書.txt", null)]
    [InlineData("  見積書.txt ", "見積書.txt", null)]
    // 末尾が「.」の名前の項目 (ほかの OS から来た物) は、欄を開いて閉じただけでは改名しない (整える前に比べる)
    [InlineData("見積書.", "見積書.", null)]
    [InlineData(" 見積書. ", "見積書.", null)]
    // 空・「.」だけ → 変えない
    [InlineData("", "見積書.txt", null)]
    [InlineData("   ", "見積書.txt", null)]
    [InlineData("..", "見積書.txt", null)]
    [InlineData(null, "見積書.txt", null)]
    // 整えると今の名前と同じ → 変えない
    [InlineData("見積書.txt.", "見積書.txt", null)]
    // 打ち替えた → 整えた名前
    [InlineData("請求書.txt", "見積書.txt", "請求書.txt")]
    [InlineData(" 請求書.txt. ", "見積書.txt", "請求書.txt")]
    [InlineData("見積書", "見積書.", "見積書")]
    [InlineData("見積書_控え.", "見積書.", "見積書_控え")]
    [InlineData("見積書.TXT", "見積書.txt", "見積書.TXT")]
    // 先頭が空白の名前の項目も、打ち替えていなければ変えない (整える前の文字のままで比べる)
    [InlineData(" 見積書.txt", " 見積書.txt", null)]
    [InlineData(" 見積書_控え.txt", " 見積書.txt", "見積書_控え.txt")]
    // 使えない名前もそのまま返す (断るのは Validate)
    [InlineData("見積:書.txt", "見積書.txt", "見積:書.txt")]
    public void RenameTarget_IsNullWhenNothingWouldChange(string? typed, string current, string? expected)
    {
        Assert.Equal(expected, ItemNameRules.RenameTarget(typed, current));
    }

    [Theory]
    [InlineData("新しいテキスト ドキュメント.txt", 14)]
    [InlineData("新しいフォルダー", 8)]
    [InlineData(".gitignore", 10)]
    [InlineData("a.tar.gz", 5)]
    public void NamePartLength_StopsBeforeTheLastExtension(string name, int length)
    {
        // 入力欄で最初に選んでおく範囲 (先頭から)。エクスプローラーの名前の変更と同じく最後の拡張子の手前まで。先頭の「.」だけなら全体。
        Assert.Equal(length, ItemNameRules.NamePartLength(name));
    }
}
