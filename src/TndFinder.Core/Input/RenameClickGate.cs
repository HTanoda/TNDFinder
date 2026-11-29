namespace TndFinder.Core.Input;

/// <summary>
/// エクスプローラーの「ゆっくり 2 回目のクリック」で名前の編集に入るかを決める。WPF に依らない。
/// <para>
/// 押す (<see cref="Press"/>) の時点で条件 (押す前から単独選択・一覧にフォーカス・名前の文字の上・修飾キーなし・シングルクリック) を
/// 満たした項目だけを控え、同じ項目でドラッグせずに離す (<see cref="Release"/>) と武装する。呼び出し側はダブルクリックの時間の
/// タイマーを始め、切れたら <see cref="Fire"/> に今の単独選択を渡す。武装は 1 回しか撃てない。新しく押すと前の武装は消える
/// (2 回目の押下がダブルクリックなら取りやめ、シングルなら押し直しとして判定し直す)。
/// </para>
/// </summary>
public sealed class RenameClickGate
{
    // 押した時点で条件を満たした項目 (離すのを待っている)。満たさなければ null。
    private string? _pressed;

    // 武装した項目 (タイマーが切れるのを待っている)。
    private string? _armed;

    /// <summary>左ボタンを押した。key は項目を見分ける値 (パス)。</summary>
    /// <param name="key">押した項目を見分ける値 (パス)。</param>
    /// <param name="wasSoleSelection">押す前から、その項目だけが選択されていた。</param>
    /// <param name="listHadFocus">押す前から、一覧にキーボードのフォーカスがあった。</param>
    /// <param name="onNameText">押した場所が名前の文字の上 (アイコンや余白ではない)。</param>
    /// <param name="modifiers">Ctrl / Shift / Alt のどれかが押されている。</param>
    /// <param name="clickCount">1 = シングル、2 以上 = ダブルクリックの 2 回目以降。</param>
    public void Press(string key, bool wasSoleSelection, bool listHadFocus, bool onNameText, bool modifiers, int clickCount)
    {
        // 新しい押下は、どんな押下でも前の武装を消す (ダブルクリックの 2 回目・別の場所の押し直し)
        _armed = null;
        _pressed = clickCount == 1 && wasSoleSelection && listHadFocus && onNameText && !modifiers ? key : null;
    }

    /// <summary>左ボタンを離した。武装できたら true (呼び出し側はダブルクリックの時間のタイマーを始める)。</summary>
    public bool Release(string key, bool dragged)
    {
        var pressed = _pressed;
        _pressed = null;
        if (pressed is null || dragged || !string.Equals(pressed, key, StringComparison.Ordinal))
        {
            return false;
        }
        _armed = pressed;
        return true;
    }

    /// <summary>取りやめる (ダブルクリック、ドラッグ、選択の変化、スクロール、フォーカスを失った、一覧の差し替え、キー入力)。</summary>
    public void Cancel()
    {
        _pressed = null;
        _armed = null;
    }

    /// <summary>タイマーが切れた。currentSoleSelection は今その 1 つだけが選択されている項目 (無ければ null)。編集に入る項目の key、入らないなら null。</summary>
    public string? Fire(string? currentSoleSelection)
    {
        var armed = _armed;
        _armed = null;
        return armed is not null && string.Equals(armed, currentSoleSelection, StringComparison.Ordinal) ? armed : null;
    }
}
