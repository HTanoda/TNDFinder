namespace TndFinder.Core.Layout;

/// <summary>タブの列の並び (<see cref="TabOverflowMath.Layout"/> の結果)。</summary>
/// <param name="Visible">表示するタブの、元の並びの番号 (表示する順)。</param>
/// <param name="HiddenCount">隠れるタブの数 (「他 N ▾」の N)。</param>
public sealed record TabOverflowLayout(IReadOnlyList<int> Visible, int HiddenCount);

/// <summary>折り返したタブの位置 (<see cref="TabOverflowMath.Place"/> の結果。どの並びも表示の順)。</summary>
/// <param name="X">各タブの左端 (行の中の位置)。</param>
/// <param name="Row">各タブの行 (0 から)。</param>
/// <param name="Rows">行の数 (タブが無ければ 0)。</param>
/// <param name="MoreX">「他 N ▾」を置くときの左端 (最後の行の最後のタブの右 + 間。次の行の先頭に置くときは 0)。</param>
/// <param name="MoreRow">「他 N ▾」を置く行 (0 から。最後の行か、上限の行がタブで埋まらなかったときは次の行)。</param>
public sealed record TabRowPlacement(IReadOnlyList<double> X, IReadOnlyList<int> Row, int Rows, double MoreX, int MoreRow);

/// <summary>
/// ペインのタブの列を最大 N 行にする計算 (ui-refresh Task 13、設計書 8 章)。WPF の要素に依存しない。
/// 折り返しの規則: 元の順に左から詰め、行の先頭でなければ「今の幅 + 間 + 幅」が使える幅を超えたら次の行へ。
/// 幅が使える幅を超えるタブは、行の先頭に置いて 1 行を 1 つで使う。
/// </summary>
public static class TabOverflowMath
{
    // 文字の幅の小数の誤差で、ちょうど入る行を次の行へ送らない
    private const double Epsilon = 1e-6;

    /// <summary>
    /// <paramref name="maxRows"/> が 0 か、全部が <paramref name="maxRows"/> 行に入るなら全部を表示する。
    /// 入らないときは、最後の行の末尾に <paramref name="moreWidth"/> + <paramref name="gap"/> の場所を空けて、元の順に入るだけを表示する。
    /// アクティブなタブ (<paramref name="activeIndex"/>) が隠れる側に入ったら、最後の行の表示の最後から 1 つずつ外して
    /// (入るまで)、アクティブなタブを表示の最後に置く (本当の並び順は変えない)。外さずに入るなら、何も外さずに末尾に足すだけ。
    /// タブがあって <paramref name="available"/> が正なら、表示は空にならない (最後の行しかなく、そこに 1 つも入らないときは最初のタブを出す)。
    /// <paramref name="available"/> が 0 以下なら何も表示せず、全部を隠れた数にする。
    /// </summary>
    public static TabOverflowLayout Layout(IReadOnlyList<double> widths, double available, double gap, int maxRows, double moreWidth, int activeIndex)
    {
        ArgumentNullException.ThrowIfNull(widths);
        var n = widths.Count;
        if (!(available > 0))
        {
            return new TabOverflowLayout(Array.Empty<int>(), n);
        }
        if (maxRows <= 0 || RowsOf(widths, available, gap) <= maxRows)
        {
            return new TabOverflowLayout(Enumerable.Range(0, n).ToArray(), 0);
        }

        // 最後の行より前の行は普通に詰める
        var visible = new List<int>(n);
        var row = 1;
        var x = 0.0;
        var i = 0;
        for (; i < n && row < maxRows; i++)
        {
            if (x > 0 && x + gap + widths[i] > available + Epsilon)
            {
                row++;
                x = 0;
                if (row == maxRows)
                {
                    break;
                }
            }
            x = x > 0 ? x + gap + widths[i] : widths[i];
            visible.Add(i);
        }

        // 最後の行: 末尾に「他 N」の場所を空けて、入るだけ
        var reserve = gap + moreWidth;
        var lastRow = new List<int>();
        var lastX = 0.0;
        for (; i < n; i++)
        {
            var next = lastRow.Count > 0 ? lastX + gap + widths[i] : widths[i];
            if (next + reserve > available + Epsilon)
            {
                break;
            }
            lastX = next;
            lastRow.Add(i);
        }

        if (activeIndex >= 0 && activeIndex < n && activeIndex >= i)
        {
            // アクティブなタブが隠れる側: 最後の行の後ろから外して、入ったら最後に置く (最後の行が空になっても置く)
            while (lastRow.Count > 0 && WidthOf(lastRow, widths, gap) + gap + widths[activeIndex] + reserve > available + Epsilon)
            {
                lastRow.RemoveAt(lastRow.Count - 1);
            }
            lastRow.Add(activeIndex);
        }
        if (visible.Count == 0 && lastRow.Count == 0 && i < n)
        {
            // 1 行だけで、最初のタブと「他 N」が並ばない (アクティブなタブが無い・範囲の外): 「他 N」だけにせず、最初のタブを出す
            lastRow.Add(i);
        }
        visible.AddRange(lastRow);
        return new TabOverflowLayout(visible.ToArray(), n - visible.Count);
    }

    /// <summary>
    /// 表示するタブ (<paramref name="order"/>、元の並びの番号を表示の順に) を折り返して置く位置 (<see cref="Layout"/> と同じ規則: 行の先頭でなければ
    /// 「今の右端 + 間 + 幅」が使える幅を超えたら次の行へ。ただし <paramref name="maxRows"/> が 1 以上なら、その行に入ったらそれ以上は折り返さない
    /// = 幅の広いアクティブなタブを最後の行へ回したとき)。タブどうしの間は <paramref name="gap"/> (行の先頭と末尾には付けない)。
    /// 「他 N ▾」を置くなら、その行は <see cref="TabRowPlacement.MoreRow"/>、左端は <see cref="TabRowPlacement.MoreX"/> (最後の行の最後のタブの右 + 間。
    /// <paramref name="maxRows"/> が 1 以上で、行の数がそれに届かない = 最後の行に 1 枚も入らなかったときは、次の行の先頭 0)。
    /// </summary>
    public static TabRowPlacement Place(IReadOnlyList<double> widths, IReadOnlyList<int> order, double available, double gap, int maxRows)
    {
        ArgumentNullException.ThrowIfNull(widths);
        ArgumentNullException.ThrowIfNull(order);
        var x = new double[order.Count];
        var rowOf = new int[order.Count];
        var row = 0;
        var right = 0.0;
        var inRow = 0;
        // 使える幅が 0 以下 (ペインがほとんど無い) なら折り返さない (WrapPanel と同じく 1 行。タブ 1 枚ごとに行を作らない。修正 W5)
        var canWrap = available > 0;
        for (var k = 0; k < order.Count; k++)
        {
            var w = widths[order[k]];
            if (w <= 0)
            {
                // 幅 0 の項目 (Collapsed の入れ物など) は今の右端に置き、間を数えない (行も変えない)
                x[k] = right;
                rowOf[k] = row;
                continue;
            }
            if (canWrap && inRow > 0 && right + gap + w > available + Epsilon && (maxRows <= 0 || row + 1 < maxRows))
            {
                row++;
                right = 0;
                inRow = 0;
            }
            x[k] = inRow > 0 ? right + gap : 0;
            right = x[k] + w;
            rowOf[k] = row;
            inRow++;
        }
        var rows = order.Count == 0 ? 0 : row + 1;
        if (maxRows > 0 && rows < maxRows)
        {
            // 上限の行までタブで埋まらなかった (最後の行に 1 枚も入らない並び。アクティブなタブを最後へ回し、それが前の行に入ったときも):
            // 「他 N ▾」は次の行の先頭 (前の行の右に置くと、はみ出して切れることがある。Task U-B の修正 W4)
            return new TabRowPlacement(x, rowOf, rows, 0, rows);
        }
        return new TabRowPlacement(x, rowOf, rows, inRow > 0 ? right + gap : 0, Math.Max(0, rows - 1));
    }

    /// <summary>全部を折り返したときの行の数 (タブが無ければ 0)。</summary>
    private static int RowsOf(IReadOnlyList<double> widths, double available, double gap)
    {
        var rows = 0;
        var x = 0.0;
        foreach (var w in widths)
        {
            if (rows == 0 || x + gap + w > available + Epsilon)
            {
                rows++;
                x = w;
            }
            else
            {
                x += gap + w;
            }
        }
        return rows;
    }

    private static double WidthOf(List<int> items, IReadOnlyList<double> widths, double gap)
    {
        var x = 0.0;
        for (var k = 0; k < items.Count; k++)
        {
            x += (k > 0 ? gap : 0) + widths[items[k]];
        }
        return x;
    }
}
