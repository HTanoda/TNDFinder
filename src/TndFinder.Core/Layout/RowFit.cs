namespace TndFinder.Core.Layout;

/// <summary>
/// 1 行に並べる項目 (タイトルバーの親タブ) の幅と、入りきらないときの横の送り (ui-refresh Task 3、設計書 5.1)。
/// 入りきらなければ、まず長い名前から縮め (最小の幅まで)、それでも入らなければ最小の幅のまま横に送る。
/// </summary>
public static class RowFit
{
    /// <summary>
    /// 各項目の幅。自然な幅 (<paramref name="natural"/>) の合計が <paramref name="available"/> 以下なら自然な幅のまま。
    /// 入らなければ共通の上限 c をかけ (幅 = c を最小 <paramref name="minimum"/> と自然な幅の間に収めた値)、合計を <paramref name="available"/> にそろえる。
    /// 最小の幅でも入らなければ最小の幅 (はみ出しは送りで見せる)。
    /// </summary>
    public static double[] Widths(IReadOnlyList<double> natural, IReadOnlyList<double> minimum, double available)
    {
        var n = natural.Count;
        if (minimum.Count != n)
        {
            throw new ArgumentException("natural と minimum の数が違います", nameof(minimum));
        }
        double Width(int i, double cap) => Math.Max(minimum[i], Math.Min(natural[i], cap));
        double Total(double cap)
        {
            var sum = 0.0;
            for (var i = 0; i < n; i++)
            {
                sum += Width(i, cap);
            }
            return sum;
        }

        var hi = 0.0;
        for (var i = 0; i < n; i++)
        {
            hi = Math.Max(hi, Math.Max(natural[i], minimum[i]));
        }
        double c;
        if (Total(hi) <= available)
        {
            c = hi;
        }
        else
        {
            // 合計は上限 c について単調に増える。合計が available を超えない最大の c を二分法で探す (c = 0 なら全部が最小の幅)
            var lo = 0.0;
            for (var k = 0; k < 64; k++)
            {
                var mid = (lo + hi) / 2;
                if (Total(mid) <= available)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }
            c = lo;
        }
        var widths = new double[n];
        for (var i = 0; i < n; i++)
        {
            widths[i] = Width(i, c);
        }
        return widths;
    }

    /// <summary>送りの量を 0〜(中身 − 見える幅) に収める。</summary>
    public static double ClampOffset(double offset, double content, double viewport) =>
        Math.Clamp(offset, 0, Math.Max(0, content - viewport));

    /// <summary>
    /// 項目 [<paramref name="left"/>, <paramref name="right"/>) (中身の座標) が見えるようにする送りの量。もう見えていれば変えない。
    /// 見える幅より広い項目は左端を見せる。
    /// </summary>
    public static double BringIntoView(double offset, double left, double right, double viewport)
    {
        if (left < offset || right - left > viewport)
        {
            return left;
        }
        return right > offset + viewport ? right - viewport : offset;
    }
}
