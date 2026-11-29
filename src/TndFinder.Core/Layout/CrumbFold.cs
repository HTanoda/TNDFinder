namespace TndFinder.Core.Layout;

/// <summary>
/// パンくずの畳み方の答え。<see cref="HiddenCount"/> は先頭 (ルート) 側から「«」に畳む数。<see cref="VisibleWidths"/> は見えている要素
/// (<see cref="HiddenCount"/> 番目から末尾まで) に割り当てる幅で、希望の幅より狭いものは省略記号で詰める。
/// </summary>
public sealed record CrumbFold(int HiddenCount, IReadOnlyList<double> VisibleWidths)
{
    /// <summary>幅が足りなくても必ず見せる末尾の数 (今の場所とその親 2 つ)。</summary>
    public const int KeepLast = 3;

    /// <summary>詰めるときの下限 (クラムの右の「›」16 px と余白 10 px を除いて、1 文字と「…」が残る幅)。</summary>
    public const double MinShrunkWidth = 48;

    /// <summary>
    /// 各要素の希望の幅 <paramref name="widths"/> (左 = ルートから) と使える幅から畳み方を決める。全部入れば何も畳まない。
    /// 入らなければルート側から畳み、「«」の幅 <paramref name="overflowWidth"/> を空けたうえで末尾から入るだけ見せる。ただし末尾
    /// <see cref="KeepLast"/> 個は入らなくても畳まない。そのときは左端から順に (今の場所の手前まで) <see cref="MinShrunkWidth"/> まで詰める。
    /// 今の場所は詰めない。ただし親を下限まで詰めても今の場所が押し出されるときは、親を左端から畳み (今の場所だけになるまで)、今の場所を必ず見せる
    /// (今の場所そのものが予算より長いときだけ、並べる側が幅で切り詰める)。畳むものが無い (要素が <see cref="KeepLast"/> 個以下) ときは
    /// 「«」を出さないので、幅をそのまま使う (畳むことになったら「«」の分を引く)。
    /// </summary>
    public static CrumbFold Compute(IReadOnlyList<double> widths, double available, double overflowWidth)
    {
        ArgumentNullException.ThrowIfNull(widths);
        var n = widths.Count;
        var total = 0.0;
        foreach (var w in widths)
        {
            total += w;
        }
        if (n == 0 || total <= available)
        {
            return new CrumbFold(0, widths.ToArray());
        }

        var keep = Math.Min(KeepLast, n);
        var firstVisible = n - keep;
        var budget = firstVisible > 0 ? available - overflowWidth : available;
        var used = 0.0;
        for (var i = firstVisible; i < n; i++)
        {
            used += widths[i];
        }
        while (firstVisible > 0 && used + widths[firstVisible - 1] <= budget)
        {
            firstVisible--;
            used += widths[firstVisible];
        }

        // 親を下限まで詰めても今の場所が押し出されるときは、親を左端から畳む (今の場所は必ず残す。畳んだら « の分だけ予算が減る)。
        // 幅の狭いペインで、絞り込み欄にパンくず欄が削られたときの道 (ui-refresh Task 6)
        while (firstVisible < n - 1 && used - ShrinkCapacity(widths, firstVisible) > budget)
        {
            used -= widths[firstVisible];
            firstVisible++;
            budget = available - overflowWidth;
        }

        var result = new double[n - firstVisible];
        for (var i = firstVisible; i < n; i++)
        {
            result[i - firstVisible] = widths[i];
        }
        // 末尾 keep 個も入らない: 左端から (今の場所の手前まで) 下限まで詰める
        var deficit = used - budget;
        for (var v = 0; v < result.Length - 1 && deficit > 0; v++)
        {
            var floor = Math.Min(result[v], MinShrunkWidth);
            var cut = Math.Min(deficit, result[v] - floor);
            result[v] -= cut;
            deficit -= cut;
        }
        return new CrumbFold(firstVisible, result);
    }

    /// <summary>
    /// <paramref name="firstVisible"/> 番目から末尾までを並べたとき、今の場所の手前の要素を <see cref="MinShrunkWidth"/> まで詰めて減らせる幅の合計
    /// (下限より細い要素は詰められない)。
    /// </summary>
    private static double ShrinkCapacity(IReadOnlyList<double> widths, int firstVisible)
    {
        var capacity = 0.0;
        for (var i = firstVisible; i < widths.Count - 1; i++)
        {
            capacity += widths[i] - Math.Min(widths[i], MinShrunkWidth);
        }
        return capacity;
    }
}
