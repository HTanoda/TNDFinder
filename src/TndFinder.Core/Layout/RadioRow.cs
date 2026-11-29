namespace TndFinder.Core.Layout;

/// <summary>
/// ラジオボタンの組と同じ矢印キーの動き (設定画面の背景の色の見本の列、U-C の修正 X4): ←→ は並びの前 / 次へ、端で反対の端へ回る。
/// 見本が折り返して 2 行になっても、←→ だけで全部に届く (WPF の方向の移動は 2 次元なので、行をまたげない)。
/// </summary>
public static class RadioRow
{
    /// <summary>
    /// <paramref name="index"/> (今の位置。選択が無ければ -1) から 1 つ進めた位置。<paramref name="forward"/> が true なら次、false なら前。
    /// 数が 0 なら -1。選択が無いときは、次なら先頭、前なら末尾。
    /// </summary>
    public static int Step(int index, int count, bool forward)
    {
        if (count <= 0)
        {
            return -1;
        }
        if (index < 0 || index >= count)
        {
            return forward ? 0 : count - 1;
        }
        return forward ? (index + 1) % count : (index - 1 + count) % count;
    }
}
