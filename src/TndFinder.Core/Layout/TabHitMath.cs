namespace TndFinder.Core.Layout;

/// <summary>
/// タブの列のある点がどのタブの当たりか (Task U-B の修正 W2。WPF に依存しない)。
/// タブの見た目の枠の中はそのタブ。同じ行で隣り合う 2 枚のタブの間は、左半分を左のタブ・右半分を右のタブの当たりにする
/// (間 9 を「タブの列の余白」にすると、中クリックで閉じたタブが戻る・ダブルクリックで新しいタブが開く幅が広がるため)。
/// 行の先頭より左・行の末尾より右 (「他 N ▾」との間を含む)・行と行の間は、どのタブにも当たらない (余白)。
/// </summary>
public static class TabHitMath
{
    // 行の見分けの誤差 (文字の幅の小数)
    private const double Tolerance = 0.5;

    /// <summary>
    /// 点 (<paramref name="x"/>, <paramref name="y"/>) が当たるタブの番号 (<paramref name="tabs"/> の番号。どれにも当たらなければ -1)。
    /// <paramref name="tabs"/> は表示しているタブの見た目の枠 (余白を除く) を表示の順に。「他 N ▾」は入れない。
    /// </summary>
    public static int TabAt(IReadOnlyList<LayoutRect> tabs, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        for (var k = 0; k < tabs.Count; k++)
        {
            var r = tabs[k];
            if (y < r.Y || y >= r.Y + r.Height)
            {
                continue;
            }
            if (x >= r.X && x < r.X + r.Width)
            {
                return k;
            }
            if (k + 1 < tabs.Count)
            {
                var next = tabs[k + 1];
                var right = r.X + r.Width;
                if (Math.Abs(next.Y - r.Y) < Tolerance && next.X >= right - Tolerance && x >= right && x < next.X)
                {
                    return x < (right + next.X) / 2 ? k : k + 1;
                }
            }
        }
        return -1;
    }
}
