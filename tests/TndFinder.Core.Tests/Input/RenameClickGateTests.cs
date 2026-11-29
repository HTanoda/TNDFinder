using TndFinder.Core.Input;

namespace TndFinder.Core.Tests.Input;

/// <summary>「選択済みの項目の名前をゆっくりもう 1 回クリックすると名前の編集」の門 (<see cref="RenameClickGate"/>)。</summary>
public sealed class RenameClickGateTests
{
    // 項目の key は架空のパス
    private const string A = @"X:\架空\見積 A.txt";
    private const string B = @"X:\架空\メモ B.txt";

    /// <summary>選択済み・フォーカスあり・名前の上・修飾キーなし・シングルクリックで押して、同じ項目で離して武装する。</summary>
    private static RenameClickGate Armed(string key = A)
    {
        var gate = new RenameClickGate();
        gate.Press(key, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 1);
        Assert.True(gate.Release(key, dragged: false));
        return gate;
    }

    [Fact]
    public void SelectedItemNameClick_FiresForThatItem()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 1);

        Assert.True(gate.Release(A, dragged: false));
        Assert.Equal(A, gate.Fire(A));
    }

    [Fact]
    public void FirstClickThatSelects_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: false, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 1);

        Assert.False(gate.Release(A, dragged: false));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void ListWithoutFocus_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: false, onNameText: true, modifiers: false, clickCount: 1);

        Assert.False(gate.Release(A, dragged: false));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void ClickOnIconOrBlank_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: false, modifiers: false, clickCount: 1);

        Assert.False(gate.Release(A, dragged: false));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void ModifierHeld_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: true, clickCount: 1);

        Assert.False(gate.Release(A, dragged: false));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void SecondClickOfDoubleClick_CancelsArmed()
    {
        var gate = Armed();

        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 2);

        Assert.False(gate.Release(A, dragged: false));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void Dragged_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 1);

        Assert.False(gate.Release(A, dragged: true));
        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void ReleaseOnDifferentItem_DoesNotArm()
    {
        var gate = new RenameClickGate();
        gate.Press(A, wasSoleSelection: true, listHadFocus: true, onNameText: true, modifiers: false, clickCount: 1);

        Assert.False(gate.Release(B, dragged: false));
        Assert.Null(gate.Fire(A));
        Assert.Null(gate.Fire(B));
    }

    [Fact]
    public void Cancel_ClearsArmed()
    {
        var gate = Armed();

        gate.Cancel();

        Assert.Null(gate.Fire(A));
    }

    [Fact]
    public void SelectionChangedBeforeFire_ReturnsNull()
    {
        Assert.Null(Armed().Fire(B));
        Assert.Null(Armed().Fire(null));
    }

    [Fact]
    public void FireTwice_SecondIsNull()
    {
        var gate = Armed();

        Assert.Equal(A, gate.Fire(A));
        Assert.Null(gate.Fire(A));
    }
}
