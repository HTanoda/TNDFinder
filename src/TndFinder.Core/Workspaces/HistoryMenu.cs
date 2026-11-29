namespace TndFinder.Core.Workspaces;

/// <summary>戻るボタンの履歴メニューに出す範囲。</summary>
public static class HistoryMenu
{
    /// <summary>
    /// 履歴の位置を新しい順に最大 <paramref name="max"/> 個返す。今の位置 (<paramref name="index"/>、範囲外なら収める) を中心に、
    /// その前後 (戻る先・進む先) を含む窓にする。端に寄ったときは反対側で埋めて、取れるだけ max 個にする。
    /// 履歴には上限が無いので、末尾から max 個を取ると、何十回も戻ったあとは今の位置も戻る先も出なくなる。
    /// </summary>
    public static IReadOnlyList<int> Window(IReadOnlyList<string> history, int index, int max)
    {
        var count = history.Count;
        if (count == 0 || max <= 0)
        {
            return Array.Empty<int>();
        }
        var current = Math.Clamp(index, 0, count - 1);
        var start = Math.Min(count - 1, current + max / 2);
        var end = Math.Max(0, start - max + 1);
        start = Math.Min(count - 1, end + max - 1);
        var result = new int[start - end + 1];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = start - i;
        }
        return result;
    }
}
