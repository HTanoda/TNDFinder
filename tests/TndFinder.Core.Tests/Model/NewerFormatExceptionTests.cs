using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Model;

/// <summary>
/// 最終レビュー A の FA5: 「より新しい版で作られています」の文に、心当たりが無いとき (頭の 4 バイトだけが壊れた場合など) に先へ進む方法を足す。
/// 消させない (別の名前に変える)。どのファイルかはファイル名だけ (パスは書かない)。
/// </summary>
public sealed class NewerFormatExceptionTests
{
    [Theory]
    [InlineData("workspace.db", "workspace.db")]
    [InlineData("snapshots.db", "snapshots.db")]
    [InlineData("workspace.db の作業場", "workspace.db")]
    public void The_message_names_the_file_to_rename_and_says_not_to_delete_it(string what, string file)
    {
        var text = new NewerFormatException(what, 3, 1).UserText;

        Assert.StartsWith(NewerFormatException.UserMessage, text, StringComparison.Ordinal);
        Assert.EndsWith($"心当たりが無いときは、データ フォルダーの {file} を別の名前に変えてから起動してください (消さないでください)。", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_file_name_only_the_first_sentence_is_shown()
    {
        Assert.Equal(NewerFormatException.UserMessage, new NewerFormatException("復元ポイント 架空の印", 3, 1).UserText);
    }
}
