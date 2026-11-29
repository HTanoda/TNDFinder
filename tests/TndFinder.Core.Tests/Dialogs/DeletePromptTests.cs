using TndFinder.Core.Dialogs;

namespace TndFinder.Core.Tests.Dialogs;

public sealed class DeletePromptTests
{
    private const uint ReadOnly = 0x1;
    private const uint Archive = 0x20;

    private static DeleteTarget File(string name, uint attributes = Archive) => new(name, false, attributes);

    [Fact]
    public void No_targets_gives_no_prompt()
    {
        Assert.Null(DeletePrompt.Build(Array.Empty<DeleteTarget>(), recyclable: true));
    }

    [Fact]
    public void One_recyclable_item_asks_to_move_it_to_the_recycle_bin()
    {
        var prompt = DeletePrompt.Build(new[] { File("20261106_【ABC】見積.xlsx") }, recyclable: true);

        Assert.NotNull(prompt);
        Assert.Equal("削除の確認", prompt.Title);
        Assert.Equal("この項目をごみ箱へ移動しますか?", prompt.Message);
        Assert.Equal("ごみ箱へ移動", prompt.ActionLabel);
        Assert.False(prompt.IsPermanent);
        Assert.Equal(new[] { "20261106_【ABC】見積.xlsx" }, prompt.Names);
        Assert.Equal(0, prompt.MoreCount);
        Assert.Null(prompt.ProtectedNote);
    }

    [Fact]
    public void One_item_that_cannot_be_recycled_is_deleted_permanently()
    {
        var prompt = DeletePrompt.Build(new[] { new DeleteTarget("02_文書", true, 0x10) }, recyclable: false);

        Assert.NotNull(prompt);
        Assert.Equal("この項目を完全に削除しますか? 元に戻せません。", prompt.Message);
        Assert.Equal("完全に削除", prompt.ActionLabel);
        Assert.True(prompt.IsPermanent);
    }

    [Fact]
    public void Several_recyclable_items_say_how_many()
    {
        var prompt = DeletePrompt.Build(new[] { File("a.txt"), File("b.txt") }, recyclable: true);

        Assert.NotNull(prompt);
        Assert.Equal("2 個の項目をごみ箱へ移動しますか?", prompt.Message);
        Assert.Equal("ごみ箱へ移動", prompt.ActionLabel);
    }

    [Fact]
    public void Five_permanent_items_list_three_names_and_count_the_rest()
    {
        var targets = new[] { File("1.txt"), File("2.txt"), File("3.txt"), File("4.txt"), File("5.txt") };

        var prompt = DeletePrompt.Build(targets, recyclable: false);

        Assert.NotNull(prompt);
        Assert.Equal("5 個の項目を完全に削除しますか? 元に戻せません。", prompt.Message);
        Assert.Equal("完全に削除", prompt.ActionLabel);
        Assert.True(prompt.IsPermanent);
        Assert.Equal(new[] { "1.txt", "2.txt", "3.txt" }, prompt.Names);
        Assert.Equal(2, prompt.MoreCount);
    }

    [Theory]
    [InlineData(ReadOnly)]
    [InlineData(0x4u)] // System
    [InlineData(ReadOnly | 0x4u | Archive)]
    public void A_read_only_or_system_item_adds_the_protected_note(uint attributes)
    {
        var prompt = DeletePrompt.Build(new[] { File("a.txt"), File("~$見積書.xlsx", attributes) }, recyclable: true);

        Assert.NotNull(prompt);
        Assert.Equal("読み取り専用またはシステムの項目が含まれています。", prompt.ProtectedNote);
    }

    [Fact]
    public void Hidden_or_archive_items_do_not_add_the_note()
    {
        var prompt = DeletePrompt.Build(new[] { File("a.txt", Archive), File("b.txt", 0x2) }, recyclable: false);

        Assert.NotNull(prompt);
        Assert.Null(prompt.ProtectedNote);
    }
}
