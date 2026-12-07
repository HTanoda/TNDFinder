using TndFinder.Core.Listing;

namespace TndFinder.Core.Input;

/// <summary>矩形選択の修飾キーごとの合わせ方 (始めたときの選択に対して)。</summary>
public enum MarqueeMode
{
    /// <summary>修飾キーなし: 矩形に触れた項目だけ。</summary>
    Replace,

    /// <summary>Shift: 始めたときの選択に足す。</summary>
    Add,

    /// <summary>Ctrl: 始めたときの選択に対して、触れた項目の選択を反転する。</summary>
    Toggle,
}

/// <summary>
/// ファイル一覧の矩形選択の計算 (ui-refresh Task 10、設計書 5.10)。WPF に依らない。
/// 詳細・リスト表示は行の高さが一定で仮想化されているので、触れた行を番号の範囲で求める (画面に無い行も入る)。
/// </summary>
public static class MarqueeMath
{
    /// <summary>
    /// 中身の座標の縦の区間 [<paramref name="y1"/>, <paramref name="y2"/>] (順不同) に触れる行の番号の範囲。行 i は [i × h, (i + 1) × h)。
    /// 高さ 0 の区間はその点を含む行。全部が範囲の外・<paramref name="count"/> == 0・<paramref name="rowHeight"/> &lt;= 0 なら null。
    /// </summary>
    public static (int First, int Last)? RowRange(double y1, double y2, double rowHeight, int count)
    {
        if (count <= 0 || rowHeight <= 0 || double.IsNaN(y1) || double.IsNaN(y2))
        {
            return null;
        }
        var lo = Math.Min(y1, y2);
        var hi = Math.Max(y1, y2);
        if (hi < 0 || lo >= count * rowHeight)
        {
            return null;
        }
        var first = (int)Math.Floor(Math.Max(lo, 0) / rowHeight);
        var last = (int)Math.Min(Math.Floor(hi / rowHeight), count - 1);
        return (Math.Min(first, count - 1), last);
    }

    /// <summary>始めたときの選択 <paramref name="initial"/> と触れた行の範囲から、今の選択 (Replace = 範囲だけ、Add = 和、Toggle = 対称差)。</summary>
    public static IReadOnlyCollection<int> Compose(IReadOnlyCollection<int> initial, (int First, int Last)? range, MarqueeMode mode)
    {
        var touched = new List<int>();
        if (range is { } r)
        {
            for (var i = r.First; i <= r.Last; i++)
            {
                touched.Add(i);
            }
        }
        return ComposeTouched(initial, touched, mode);
    }

    /// <summary><see cref="Compose"/> の、触れた項目が番号の範囲にならないとき (アイコン表示・タイルの折り返し) の版。規則は同じ。</summary>
    public static IReadOnlyCollection<int> ComposeTouched(IReadOnlyCollection<int> initial, IReadOnlyCollection<int> touched, MarqueeMode mode)
    {
        switch (mode)
        {
            case MarqueeMode.Add:
            {
                var set = new HashSet<int>(initial);
                set.UnionWith(touched);
                return set;
            }
            case MarqueeMode.Toggle:
            {
                var set = new HashSet<int>(initial);
                set.SymmetricExceptWith(touched);
                return set;
            }
            default:
                return new HashSet<int>(touched);
        }
    }

    /// <summary>
    /// 押した場所から動かしたら矩形選択になるか (そうでなければドラッグ &amp; ドロップ)。行の無い所 → true。
    /// 行の上では、最後の列より右 → true、名前の列の中で名前の中身 (アイコン + 文字) より右の空き → true、それ以外 (名前の文字・アイコン・
    /// 更新日時・種類・サイズの列) → false。アイコン表示 / 小アイコン / タイルは項目の上なら false (<paramref name="onRow"/> だけで決まる)。
    /// </summary>
    public static bool StartsMarquee(bool onRow, bool onNameContent, bool inNameColumn, bool rightOfColumns)
    {
        if (!onRow)
        {
            return true;
        }
        if (rightOfColumns)
        {
            return true;
        }
        return inNameColumn && !onNameContent;
    }

    /// <summary>詳細表示で、名前が短くても「名前の上」と数える幅 (名前の列の左から。アイコンを含む。DIP。0.8.1 の試用の V01、作者の答え「200」)。</summary>
    public const double NameHitMinWidth = 200;

    /// <summary>
    /// 名前の文字の左端からの横の位置 <paramref name="x"/> が「名前の上」か (V01)。名前の文字の幅 <paramref name="textWidth"/> までか、
    /// 名前の列の左から <see cref="NameHitMinWidth"/> まで (列の右の端を超えない) のどちらか広いほう。<paramref name="columnLeft"/> と
    /// <paramref name="columnWidth"/> は名前の列の左端 (文字の左端からの位置。ふつうは負) と幅。列が分からない (詳細表示でない) ときは null で、文字の幅だけ。
    /// </summary>
    public static bool OnNameText(double x, double textWidth, double? columnLeft, double columnWidth) =>
        // 列の右の端ちょうどは、隣の列 (ColumnAtX と同じ、右を含まない区間。外部の点検 (V01〜V03) の 2 回目の 5)
        x >= 0 && (x <= textWidth || (columnLeft is { } left && x < Math.Min(left + NameHitMinWidth, left + columnWidth)));

    /// <summary>
    /// 右クリックで、行の上でも「何もない所」として扱う、文字が空のセルか (L07)。詳細表示で、更新日時・種類・サイズの列のセルで、その文字が空のとき true。
    /// 名前の列と、列の外 (<paramref name="columnKey"/> が null) は false (名前の列の空きは <see cref="StartsMarquee"/> が決める)。
    /// </summary>
    public static bool IsEmptyCell(bool onRow, bool details, string? columnKey, string? cellText) =>
        onRow && details
        && columnKey is ListingColumns.Modified or ListingColumns.Type or ListingColumns.Size
        && string.IsNullOrEmpty(cellText);

    /// <summary>自動スクロールの 1 回の量の上限 (行の数)。</summary>
    public const double AutoScrollMaxRows = 8;

    /// <summary>
    /// 自動スクロールの 1 回 (20 ms) の量 (DIP、上へは負)。ポインター (表示域の座標の Y) が端を越えた距離の半分、最小 2、上限
    /// <see cref="AutoScrollMaxRows"/> 行。表示域の中 (端ちょうどを含む) なら 0。
    /// </summary>
    public static double AutoScrollStep(double pointerY, double viewportHeight, double rowHeight)
    {
        double distance;
        if (pointerY < 0)
        {
            distance = -pointerY;
        }
        else if (pointerY > viewportHeight)
        {
            distance = pointerY - viewportHeight;
        }
        else
        {
            return 0;
        }
        var step = Math.Clamp(distance / 2, 2, Math.Max(2, AutoScrollMaxRows * rowHeight));
        return pointerY < 0 ? -step : step;
    }
}
