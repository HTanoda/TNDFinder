namespace TndFinder.Core.Listing;

/// <summary>
/// グループ化した一覧で、キーの移動の行き先が見出しの行になったとき、代わりに選ぶ項目の行 (純粋関数。0.2.4 K03、Task 6 の修正 1)。
/// WPF の一覧は Home・PageUp・PageDown で、器がまだ作られていない行を「フォーカスできる」と見なしてそこへ移り、
/// フォーカスに失敗しても選ぶ。その行が見出しだと、見出しだけが選ばれる。そのときに、進んでいた向きの項目へ移す。
/// </summary>
public static class GroupHeaderLanding
{
    /// <summary>
    /// 見出しの行 <paramref name="headerIndex"/> の代わりに選ぶ行の番号。
    /// 来た行 <paramref name="originIndex"/> が見出しより下 (上へ動いた: ↑・PageUp・Home) なら見出しより前の最も近い項目、
    /// 前に項目が無ければ (見出しが先頭の行) 見出しより後の最初の項目。来た行が見出しより上か、来た行が無い (選択が空だった) なら
    /// 下へ動いたとみなして見出しより後の最初の項目。
    /// 「いつも見出しの次の項目」にしないのは、見出しの器が作られていないグループの最初の項目で ↑ を押したとき、同じ項目を選び直して
    /// 上へ抜けられなくなるため。
    /// 項目の無いグループは並ばない (見出しの次の行は必ず項目) ので、見出しが続くことは無い。項目が 1 つも無ければ -1。
    /// </summary>
    /// <param name="count">行の数。</param>
    /// <param name="isHeader">行 i が見出しか。</param>
    /// <param name="headerIndex">選ばれた見出しの行。</param>
    /// <param name="originIndex">選択が来た行 (無ければ null)。</param>
    public static int ItemIndexFor(int count, Func<int, bool> isHeader, int headerIndex, int? originIndex)
    {
        if (originIndex is { } origin && origin > headerIndex)
        {
            for (var i = headerIndex - 1; i >= 0; i--)
            {
                if (!isHeader(i))
                {
                    return i;
                }
            }
        }
        for (var i = headerIndex + 1; i < count; i++)
        {
            if (!isHeader(i))
            {
                return i;
            }
        }
        // 後ろに項目が無い (起こらない並び): 前の項目
        for (var i = headerIndex - 1; i >= 0; i--)
        {
            if (!isHeader(i))
            {
                return i;
            }
        }
        return -1;
    }
}
