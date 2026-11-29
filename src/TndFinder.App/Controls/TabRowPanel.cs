using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;

namespace TndFinder.App.Controls;

/// <summary>
/// タブを並べるパネル (ペインのタブバーとグループのタブ)。WrapPanel の派生だが、測定と配置はすべて自前 (base の測定・配置は呼ばない。<c>Orientation</c> は効かない):
/// ペインのタブは WrapPanel と同じ規則で折り返し (間 <see cref="ItemGap"/> を空ける。Task U-B)、グループのタブは <see cref="SingleRow"/> で 1 行に並べる (縮める・横に送る)。
/// ペインのタブは <see cref="MaxRows"/> 行までにし、入りきらないタブを「他 N ▾」(<see cref="MoreButton"/>) にまとめる (ui-refresh Task 13)。
/// <see cref="SeparatorBrush"/> を入れたときだけ、タブの間に短い縦線を、このパネル自身が描く (feedback-1 Task 9。グループのタブと、Task U-B からペインのタブ。
/// ペインのタブは <c>tabs.separators</c> がオフなら SeparatorBrush を入れない)。タブ 1 枚ごとの要素も束縛も増やさない: 線は項目どうしの間 (<see cref="ItemGap"/>) の中央に
/// 1 デバイス ピクセルの幅で、タブの枠の上下から <see cref="SeparatorInset"/> だけ内側に描く。子より先に描くが、間にはタブの面が
/// 無いので隠れない。
/// <para>
/// 線を出す所は Core の <see cref="TabSeparatorMath.Lines"/> で決める: 同じ行で隣り合う 2 枚がどちらもアクティブ (<see cref="ActiveItem"/>) でもホバー中 (<see cref="HoverItem"/>)
/// でもないところだけ (項目は子の DataContext と参照で比べる)。行の末尾と次の行の先頭の間、「他 N ▾」の手前には出さない。並びは表示の順
/// (行の数の上限でアクティブなタブを最後に回したときはその順)。
/// 線の位置は配置 (Arrange) のたびに集め、変わったときだけ描き直す。アクティブ・ホバーが変わったときは描き直すだけ (配置は変えない)。
/// 折り返すときのタブの位置 (間 = ItemGap) と、並べ替えの線の計算 (<see cref="TabDropMath"/>、同じ ItemGap を渡す) は食い違わない。
/// </para>
/// </summary>
public sealed class TabRowPanel : WrapPanel
{
    public static readonly DependencyProperty SeparatorBrushProperty = DependencyProperty.Register(
        nameof(SeparatorBrush), typeof(Brush), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveItemProperty = DependencyProperty.Register(
        nameof(ActiveItem), typeof(object), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) =>
        {
            // 1 行のときは配置し直す (アクティブな項目が見える位置まで送る)。行の数に上限があるときは測り直す (隠れていたタブを見える側へ)。
            // 制限なしの折り返しのときは描き直すだけ
            if (d is TabRowPanel { SingleRow: true } panel)
            {
                panel.InvalidateArrange();
            }
            else if (d is TabRowPanel { IsLimited: true } limited)
            {
                limited.InvalidateMeasure();
            }
        }));

    /// <summary>
    /// 折り返しの行の数の上限 (ペインのタブの列、ui-refresh Task 13、設計書 8 章。<c>tabs.maxRows</c>)。0 (既定) は制限なし (全部を WrapPanel と同じ規則で折り返す)。
    /// 1 以上なら <see cref="TabOverflowMath.Layout"/> で並べ、入りきらないタブは配置しない (大きさ 0)、最後の行の末尾に <see cref="MoreButton"/> を置く。
    /// <see cref="SingleRow"/> のときは使わない。
    /// </summary>
    public static readonly DependencyProperty MaxRowsProperty = DependencyProperty.Register(
        nameof(MaxRows), typeof(int), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>
    /// 「他 N ▾」のボタン (<see cref="MaxRows"/> が 1 以上で隠れるタブがあるときだけ配置する)。項目ではなく、このパネルの見た目の子として持つ
    /// (項目の入れ物の並びに混ぜない)。中身 (<see cref="ContentControl.Content"/>) はこのパネルが「他 N」に書き換える。
    /// </summary>
    public static readonly DependencyProperty MoreButtonProperty = DependencyProperty.Register(
        nameof(MoreButton), typeof(FrameworkElement), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, (d, e) =>
        {
            var panel = (TabRowPanel)d;
            panel._moreWidths.Clear();
            panel.ReleaseMore();
            if (e.NewValue is FrameworkElement added)
            {
                // 前のパネル (タブバーの ItemsControl のテンプレートが張り直されて、木から外れた古いパネル) がまだ持っていれば、そこから外してから。
                // 古いパネルの値はテンプレートの結び (ParentTemplate) なので ClearValue では消えず、古いパネルの結びは木から外れても値を落とさない (tabs-more-reparent)
                if (VisualTreeHelper.GetParent(added) is TabRowPanel previous && !ReferenceEquals(previous, panel))
                {
                    previous.ReleaseMore();
                }
                panel.AddVisualChild(added);
                panel._more = added;
            }
        }));

    // 見た目の子として今持っている「他 N ▾」(MoreButton の値と違うことがある: 新しいパネルへ渡したあとの古いパネルは null)。
    // 見た目の子の数え方・測定・配置はこれだけを使う
    private FrameworkElement? _more;

    private void ReleaseMore()
    {
        if (_more is { } held)
        {
            _more = null;
            RemoveVisualChild(held);
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// 配置で項目の枠が変わった (<see cref="Collect"/> が true)。配置が済んでから 1 回だけ上へ流れる (タブバーが今のマウスの位置でホバー中のタブを取り直す:
    /// マウスを動かさずにタブを閉じると、ポインターの下へ別のタブが詰まってくる。最終レビュー C の 6)。
    /// </summary>
    public static readonly RoutedEvent FramesChangedEvent = EventManager.RegisterRoutedEvent(
        "FramesChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(TabRowPanel));

    private bool _framesChangedPending;

    public static readonly DependencyProperty HoverItemProperty = DependencyProperty.Register(
        nameof(HoverItem), typeof(object), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ItemGapProperty = DependencyProperty.Register(
        nameof(ItemGap), typeof(double), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty SeparatorInsetProperty = DependencyProperty.Register(
        nameof(SeparatorInset), typeof(Thickness), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 1 行だけに並べる (タイトルバーの親タブ。ui-refresh Task 3)。渡された幅に入りきらなければ長い名前から縮め (子の最小の幅まで。
    /// <see cref="RowFit.Widths"/>)、それでも入らなければ最小の幅のまま横に送る (<see cref="ScrollBy"/>。はみ出しは切り取る)。
    /// <see cref="ActiveItem"/> が変わったら、その項目が見える位置まで送る。false (既定) ならペインのタブバーと同じ折り返し。
    /// </summary>
    public static readonly DependencyProperty SingleRowProperty = DependencyProperty.Register(
        nameof(SingleRow), typeof(bool), typeof(TabRowPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    // 線を決めるための枠 (表示の順。「他 N ▾」を含む)、その項目 (子の DataContext。ボタンは null)、枠の上端・下端。配置のたびに集め直す (Collect)
    private List<TabCell> _cells = new();
    private List<object?> _cellItems = new();
    private List<double> _cellTops = new();
    private List<double> _cellBottoms = new();

    // 行の数に上限があるとき: 子ごとの配置 (隠れる子は Rect.Empty)、表示する子の番号 (表示の順)、隠れた数、「他 N」の配置
    private Rect[] _slots = Array.Empty<Rect>();
    private int[] _display = Array.Empty<int>();
    private int _hidden;
    private Rect _moreSlot = Rect.Empty;

    // 「他 N」のボタンの幅の控え (N の桁ごと) と、控えたときの字体・大きさ・DPI
    private readonly Dictionary<int, double> _moreWidths = new();
    private object? _moreWidthsKey;

    // 1 行のとき: 子ごとの幅 (見えている子の順)、中身の幅、送りの量、最後に見せたアクティブな項目
    private double[] _rowWidths = Array.Empty<double>();
    private double _rowContent;
    private double _rowOffset;
    private object? _shownActive;

    // 1 行のとき: 前回の配置の見える幅と項目の幅 (変わったら、アクティブな項目が見えているかを確かめ直す)
    private double _arrangedViewport = double.NaN;
    private double[] _arrangedWidths = Array.Empty<double>();

    public TabRowPanel()
    {
        // パネルの原点をデバイス ピクセルにそろえる (線の位置は OnRender でデバイス ピクセルに丸める)
        SnapsToDevicePixels = true;
    }

    /// <summary>線の色 (グループのタブは <c>Tnd.Stroke</c>、ペインのタブは <c>Tnd.TabSeparator</c>)。null (既定) なら線を描かない。</summary>
    public Brush? SeparatorBrush
    {
        get => (Brush?)GetValue(SeparatorBrushProperty);
        set => SetValue(SeparatorBrushProperty, value);
    }

    /// <summary>アクティブな項目 (その左右に線を出さない)。</summary>
    public object? ActiveItem
    {
        get => GetValue(ActiveItemProperty);
        set => SetValue(ActiveItemProperty, value);
    }

    /// <summary>ホバー中の項目 (その左右に線を出さない)。親のコントロールがマウスの移動で入れる (<see cref="TrackHover"/>)。</summary>
    public object? HoverItem
    {
        get => GetValue(HoverItemProperty);
        set => SetValue(HoverItemProperty, value);
    }

    /// <summary>
    /// 項目どうしの間 (線はこの中央)。折り返すとき (ペインのタブ) はこのパネルが項目の間に空ける (行の先頭と末尾には付けない。<c>tabs.separators</c> で 9 か 2、Task U-B)。
    /// 1 行のとき (グループのタブ) は各項目の右の余白の幅で、線の位置にだけ使う (グループのタブは 2)。既定 0。
    /// </summary>
    public double ItemGap
    {
        get => (double)GetValue(ItemGapProperty);
        set => SetValue(ItemGapProperty, value);
    }

    /// <summary>線の上端・下端を、項目の枠 (余白込み) の上端・下端からどれだけ内側に置くか (Top と Bottom だけを使う)。</summary>
    public Thickness SeparatorInset
    {
        get => (Thickness)GetValue(SeparatorInsetProperty);
        set => SetValue(SeparatorInsetProperty, value);
    }

    /// <summary>
    /// マウスの下の要素 (<paramref name="source"/>、例: MouseMove の OriginalSource) を含む項目を <see cref="HoverItem"/> にする。
    /// 項目の外 (余白・パネルの外) や null なら null。
    /// </summary>
    public void TrackHover(DependencyObject? source)
    {
        object? item = null;
        for (var d = source; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (d is FrameworkElement child && ReferenceEquals(VisualTreeHelper.GetParent(child), this))
            {
                item = child.DataContext;
                break;
            }
            if (ReferenceEquals(d, this))
            {
                break;
            }
        }
        if (!ReferenceEquals(item, HoverItem))
        {
            HoverItem = item;
        }
    }

    /// <summary>別の DPI のモニターへ移った: 線の太さ・位置はデバイス ピクセルで決めるので描き直す。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _moreWidths.Clear();
        InvalidateVisual();
    }

    public bool SingleRow
    {
        get => (bool)GetValue(SingleRowProperty);
        set => SetValue(SingleRowProperty, value);
    }

    public int MaxRows
    {
        get => (int)GetValue(MaxRowsProperty);
        set => SetValue(MaxRowsProperty, value);
    }

    public FrameworkElement? MoreButton
    {
        get => (FrameworkElement?)GetValue(MoreButtonProperty);
        set => SetValue(MoreButtonProperty, value);
    }

    /// <summary>「他 N」の文字 (▾ はボタンのテンプレートが描く)。</summary>
    public static string MoreLabel(int hidden) => $"他 {hidden}";

    /// <summary>行の数に上限がある並べ方か (折り返しで <see cref="MaxRows"/> が 1 以上)。</summary>
    internal bool IsLimited => !SingleRow && MaxRows > 0;

    /// <summary>
    /// 表示している子の番号 (<see cref="Panel.InternalChildren"/> の番号、表示の順)。上限が無ければ全部の子を元の順に。確認用・並べ替えの線の計算用。
    /// </summary>
    internal IReadOnlyList<int> DisplayOrder => !SingleRow ? _display : Enumerable.Range(0, InternalChildren.Count).ToArray();

    /// <summary>子 (<see cref="Panel.InternalChildren"/> の <paramref name="index"/> 番目)。範囲の外なら null。</summary>
    internal UIElement? ChildAt(int index) => index >= 0 && index < InternalChildren.Count ? InternalChildren[index] : null;

    /// <summary>隠れているタブの数 (「他 N」の N。上限が無ければ 0)。</summary>
    internal int HiddenCount => IsLimited ? _hidden : 0;

    /// <summary>「他 N ▾」を配置しているか。</summary>
    internal bool IsMoreShown => IsLimited && _hidden > 0 && _more is not null;

    protected override int VisualChildrenCount => base.VisualChildrenCount + (_more is null ? 0 : 1);

    protected override Visual GetVisualChild(int index) =>
        _more is { } more && index == base.VisualChildrenCount ? more : base.GetVisualChild(index);

    /// <summary>1 行のとき、中身 (全部の子の幅の合計) が見える幅より広いか。</summary>
    internal bool CanScroll => SingleRow && _rowContent > RenderSize.Width + 0.5;

    /// <summary>1 行のときの送りの量 (確認用)。</summary>
    internal double RowOffset => _rowOffset;

    /// <summary>1 行のときの中身の幅 (確認用)。</summary>
    internal double RowContentWidth => _rowContent;

    /// <summary>1 行のときの、縮める前の自然な幅の合計 (確認用)。</summary>
    internal double RowNaturalWidth { get; private set; }

    /// <summary>1 行のとき、横に <paramref name="delta"/> だけ送る (正 = 右の項目が見える向き)。入りきっていれば何もしない。</summary>
    internal void ScrollBy(double delta)
    {
        var next = RowFit.ClampOffset(_rowOffset + delta, _rowContent, RenderSize.Width);
        if (next != _rowOffset)
        {
            _rowOffset = next;
            InvalidateArrange();
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        using var scope = UiScope.Enter(UiScopes.TabsMeasure);
        if (!SingleRow)
        {
            return MeasureWrapped(constraint);
        }
        ShowMore(false);
        var children = VisibleChildren();
        var natural = new double[children.Count];
        var minimum = new double[children.Count];
        var height = 0.0;
        for (var i = 0; i < children.Count; i++)
        {
            // 自然な幅 (縮めない) と最小の幅 (MinWidth と余白。狭い幅で測ると DesiredSize はその幅に切り詰められるので、測らずに読む)
            // (先に測る: 項目の入れ物は最初の測定でボタンを作る)
            children[i].Measure(new Size(double.PositiveInfinity, constraint.Height));
            natural[i] = children[i].DesiredSize.Width;
            minimum[i] = MinimumWidthOf(children[i], 0);
        }
        RowNaturalWidth = natural.Sum();
        _rowWidths = double.IsPositiveInfinity(constraint.Width) ? natural : RowFit.Widths(natural, minimum, constraint.Width);
        _rowContent = 0;
        for (var i = 0; i < children.Count; i++)
        {
            children[i].Measure(new Size(_rowWidths[i], constraint.Height));
            _rowContent += _rowWidths[i];
            height = Math.Max(height, children[i].DesiredSize.Height);
        }
        return new Size(Math.Min(_rowContent, constraint.Width), height);
    }

    /// <summary>
    /// 折り返すときの測定 (行の数の上限あり・なしの両方): 子を WrapPanel と同じ制約で測り、上限があれば <see cref="TabOverflowMath.Layout"/> で表示する子を決めて
    /// (無ければ全部を元の順に)、表示の順に <see cref="TabOverflowMath.Place"/> で折り返した配置を控える。タブどうしの間は <see cref="ItemGap"/>
    /// (Task U-B。子の余白には含めない: 行の先頭と末尾に間を付けない)。
    /// 「他 N」の幅は N の桁で変わる: まず全部の数の桁の幅で並べ、隠れた数の桁の幅で並べ直す (場所が広がるので隠れた数は減るか同じ。
    /// 桁は増えないので、最後の文字の幅は空けた場所に入る)。幅は桁ごとの控え (<see cref="MoreWidth"/>) から引き、ボタンの文字は最後の値で 1 回だけ書く。
    /// </summary>
    private Size MeasureWrapped(Size constraint)
    {
        var count = InternalChildren.Count;
        var widths = new double[count];
        var heights = new double[count];
        var active = -1;
        var childConstraint = new Size(constraint.Width, constraint.Height);
        for (var i = 0; i < count; i++)
        {
            if (InternalChildren[i] is not { } child)
            {
                continue;
            }
            child.Measure(childConstraint);
            widths[i] = child.DesiredSize.Width;
            heights[i] = child.DesiredSize.Height;
            if (active < 0 && ActiveItem is not null && ReferenceEquals((child as FrameworkElement)?.DataContext, ActiveItem))
            {
                active = i;
            }
        }

        var gap = ItemGap;
        var limited = IsLimited;
        var more = limited ? _more : null;
        var moreConstraint = new Size(double.PositiveInfinity, constraint.Height);
        var maxRows = limited ? MaxRows : 0;
        var available = constraint.Width;
        TabOverflowLayout layout;
        if (limited)
        {
            layout = TabOverflowMath.Layout(widths, available, gap, maxRows, MoreWidth(more, count, moreConstraint), active);
            if (layout.HiddenCount > 0)
            {
                layout = TabOverflowMath.Layout(widths, available, gap, maxRows, MoreWidth(more, layout.HiddenCount, moreConstraint), active);
            }
        }
        else
        {
            layout = new TabOverflowLayout(Enumerable.Range(0, count).ToArray(), 0);
        }
        if (layout.HiddenCount > 0 && more is not null)
        {
            // 文字は最後の値で 1 回だけ書き換える (同じなら書かない)
            if (more is ContentControl cc && !Equals(cc.Content, MoreLabel(layout.HiddenCount)))
            {
                cc.Content = MoreLabel(layout.HiddenCount);
                MoreContentWrites++;
            }
            more.Measure(moreConstraint);
            var digits = Digits(layout.HiddenCount);
            if (!_moreWidths.TryGetValue(digits, out var known))
            {
                // 控えに無い桁 (2 回目の並べ直しで隠れた数の桁が減った): 今の文字の幅を控え、次の配置で合わせ直す (測定の中の例外はアプリを落とすので、
                // 引かずに測り直す。feedback-3 Task 2 の修正 S13。再現していない守り)
                _moreWidths[digits] = more.DesiredSize.Width;
                Dispatcher.BeginInvoke(InvalidateMeasure, System.Windows.Threading.DispatcherPriority.Render);
            }
            else if (more.DesiredSize.Width > known + 0.01)
            {
                // 同じ桁の代表より広かった (数字の幅がそろっていない字体): 控えを広げ、次の配置で空ける場所を合わせ直す
                _moreWidths[digits] = more.DesiredSize.Width;
                Dispatcher.BeginInvoke(InvalidateMeasure, System.Windows.Threading.DispatcherPriority.Render);
            }
        }
        _hidden = layout.HiddenCount;
        _display = layout.Visible.ToArray();
        ShowMore(_hidden > 0);

        // 表示の順に折り返す (Layout と同じ規則。上限の行に入ったら、それ以上は折り返さない: 幅の広いアクティブなタブを最後の行に置いたとき)
        var place = TabOverflowMath.Place(widths, _display, available, gap, maxRows);
        var showMore = _hidden > 0 && more is not null;
        // 「他 N ▾」は最後の行の末尾か、最後の行に 1 枚も入らなかったときは次の行の先頭 (place.MoreRow。修正 W4)
        var lastRow = showMore ? Math.Max(place.MoreRow, place.Rows - 1) : Math.Max(0, place.Rows - 1);
        var rowHeights = new double[lastRow + 1];
        for (var k = 0; k < _display.Length; k++)
        {
            rowHeights[place.Row[k]] = Math.Max(rowHeights[place.Row[k]], heights[_display[k]]);
        }
        if (showMore)
        {
            rowHeights[place.MoreRow] = Math.Max(rowHeights[place.MoreRow], more!.DesiredSize.Height);
        }
        var rowTops = new double[rowHeights.Length];
        for (var r = 1; r < rowHeights.Length; r++)
        {
            rowTops[r] = rowTops[r - 1] + rowHeights[r - 1];
        }
        _slots = new Rect[count];
        Array.Fill(_slots, Rect.Empty);
        var width = 0.0;
        for (var k = 0; k < _display.Length; k++)
        {
            var i = _display[k];
            _slots[i] = new Rect(place.X[k], rowTops[place.Row[k]], widths[i], heights[i]);
            width = Math.Max(width, place.X[k] + widths[i]);
        }
        _moreSlot = Rect.Empty;
        if (showMore)
        {
            _moreSlot = new Rect(place.MoreX, rowTops[place.MoreRow], more!.DesiredSize.Width, more.DesiredSize.Height);
            width = Math.Max(width, place.MoreX + more.DesiredSize.Width);
        }
        var height = place.Rows == 0 && !showMore ? 0 : rowTops[lastRow] + rowHeights[lastRow];
        return new Size(width, height);
    }

    /// <summary>
    /// 「他 N」のボタンの幅 (N の桁ごとに 1 回だけ測って控える)。控えが無い桁だけ、その桁の代表 (9、99、999…) を入れて測る。
    /// 字体・文字の大きさ・太さ・余白・DPI が変わったら控えを捨てる (<see cref="MoreFontKey"/>)。テーマの切り替えは色だけで幅を変えない。
    /// 実際の文字が代表より広かったときは、測定のあとに控えを広げて測り直す (<see cref="MeasureLimited"/>)。
    /// </summary>
    private double MoreWidth(FrameworkElement? more, int hidden, Size constraint)
    {
        if (more is null)
        {
            return 0;
        }
        var key = MoreFontKey(more);
        if (!Equals(key, _moreWidthsKey))
        {
            _moreWidths.Clear();
            _moreWidthsKey = key;
        }
        var digits = Digits(hidden);
        if (!_moreWidths.TryGetValue(digits, out var width))
        {
            if (more is ContentControl cc)
            {
                cc.Content = MoreLabel((int)Math.Min(int.MaxValue, Math.Pow(10, digits) - 1));
                MoreContentWrites++;
            }
            more.Measure(constraint);
            width = more.DesiredSize.Width;
            _moreWidths[digits] = width;
        }
        return width;
    }

    private static int Digits(int n) => Math.Max(1, n).ToString(System.Globalization.CultureInfo.InvariantCulture).Length;

    private object MoreFontKey(FrameworkElement more) => more is Control c
        ? (c.FontFamily?.Source, c.FontSize, c.FontWeight, c.FontStyle, c.Padding, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        : VisualTreeHelper.GetDpi(this).PixelsPerDip;

    /// <summary>「他 N」のボタンを書き換えた回数 (確認用。測定のたびに書き換えていないことを見る)。</summary>
    internal int MoreContentWrites { get; private set; }

    /// <summary>
    /// 「他 N」のボタンを押せる・押せないようにする。出さないときは大きさ 0 で置く (<see cref="ArrangeOverride"/>)。Visibility は変えない
    /// (Collapsed のボタンは幅 0 と測られ、測定の中で切り替えると測り直しが止まらない)。
    /// </summary>
    private void ShowMore(bool show)
    {
        if (_more is { } more && more.IsHitTestVisible != show)
        {
            more.IsHitTestVisible = show;
        }
    }

    /// <summary>折り返すときの配置: 測定で控えた位置へ。隠れる子 (行の数の上限) は大きさ 0 で置く (入れ物と束縛は残す。見えず、押せない)。</summary>
    private Size ArrangeWrapped(Size finalSize)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (InternalChildren[i] is not { } child)
            {
                continue;
            }
            child.Arrange(i < _slots.Length && !_slots[i].IsEmpty ? _slots[i] : new Rect(0, 0, 0, 0));
        }
        return finalSize;
    }

    /// <summary>
    /// 子の最小の幅 (余白込み): 子の MinWidth と、子の見た目の子 (1 つだけのとき。項目の入れ物 → タブのボタン) の最小の幅の大きいほうに、子の左右の余白を足す。
    /// </summary>
    private static double MinimumWidthOf(UIElement element, int depth)
    {
        if (element is not FrameworkElement fe)
        {
            return 0;
        }
        var inner = depth < 4 && VisualTreeHelper.GetChildrenCount(fe) == 1 && VisualTreeHelper.GetChild(fe, 0) is UIElement child
            ? MinimumWidthOf(child, depth + 1)
            : 0;
        return Math.Max(fe.MinWidth, inner) + fe.Margin.Left + fe.Margin.Right;
    }

    private List<UIElement> VisibleChildren()
    {
        var list = new List<UIElement>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            if (child is not null && child.Visibility != Visibility.Collapsed)
            {
                list.Add(child);
            }
        }
        return list;
    }

    /// <summary>
    /// 1 行のときの配置: 送りの量だけ左へずらして並べる。アクティブな項目が変わったとき、または見える幅か項目の幅が変わったとき
    /// (窓を狭めた・名前を変えた・増えた) は、アクティブな項目が見える範囲の外にあれば見える位置まで送ってから
    /// (<see cref="RowFit.BringIntoView"/> は見えていれば送りを変えない。利用者がホイールで送っただけの配置では何もしない)。
    /// </summary>
    private Size ArrangeSingleRow(Size finalSize)
    {
        var children = VisibleChildren();
        if (children.Count != _rowWidths.Length)
        {
            // 測定と配置の間に子が増減した (次の測定で直る)。今回は自然な幅で並べる
            _rowWidths = children.Select(c => c.DesiredSize.Width).ToArray();
            _rowContent = _rowWidths.Sum();
        }
        var viewport = finalSize.Width;
        var layoutChanged = viewport != _arrangedViewport || !_rowWidths.AsSpan().SequenceEqual(_arrangedWidths);
        _arrangedViewport = viewport;
        _arrangedWidths = _rowWidths.ToArray();
        if (!ReferenceEquals(ActiveItem, _shownActive) || layoutChanged)
        {
            var left = 0.0;
            for (var i = 0; i < children.Count; i++)
            {
                if (ReferenceEquals((children[i] as FrameworkElement)?.DataContext, ActiveItem))
                {
                    _rowOffset = RowFit.BringIntoView(_rowOffset, left, left + _rowWidths[i], viewport);
                    _shownActive = ActiveItem;
                    break;
                }
                left += _rowWidths[i];
            }
        }
        _rowOffset = RowFit.ClampOffset(_rowOffset, _rowContent, viewport);
        var x = -_rowOffset;
        for (var i = 0; i < children.Count; i++)
        {
            children[i].Arrange(new Rect(x, 0, _rowWidths[i], finalSize.Height));
            x += _rowWidths[i];
        }
        return finalSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        using var scope = UiScope.Enter(UiScopes.TabsArrange);
        var size = SingleRow ? ArrangeSingleRow(finalSize) : ArrangeWrapped(finalSize);
        if (_more is { } more)
        {
            more.Arrange(IsMoreShown && !_moreSlot.IsEmpty ? _moreSlot : new Rect(0, 0, 0, 0));
        }
        if (Collect())
        {
            // 線の位置が変わった: この配置のあとに描き直す (配置中の InvalidateVisual は配置をやり直させない)
            InvalidateVisual();
            // 枠が変わったことを、配置が済んでから知らせる (配置の中でホバー中の項目を変えない)
            if (!_framesChangedPending)
            {
                _framesChangedPending = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                {
                    _framesChangedPending = false;
                    RaiseEvent(new RoutedEventArgs(FramesChangedEvent, this));
                });
            }
        }
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (SeparatorBrush is not { } brush || _cells.Count < 2)
        {
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        foreach (var s in Separators())
        {
            // 1 デバイス ピクセルの幅で、端をピクセルの境目に合わせる (125 % などでもぼけた 2 px にしない)。長さはパネルの中で
            // デバイス ピクセルの整数倍にそろえ、パネルの原点が画面のピクセルの境目に無いとき (分割の比率で半端な位置にあるペイン、
            // スクロールの余白) のために、4 辺に GuidelineSet を置いて描画の側でも画面のピクセルの境目へ寄せる。
            var x = Math.Floor(s.X * dpi.DpiScaleX) / dpi.DpiScaleX;
            var top = Math.Round(s.Top * dpi.DpiScaleY, MidpointRounding.AwayFromZero) / dpi.DpiScaleY;
            var bottom = Math.Round(s.Bottom * dpi.DpiScaleY, MidpointRounding.AwayFromZero) / dpi.DpiScaleY;
            var rect = new Rect(x, top, 1 / dpi.DpiScaleX, Math.Max(0, bottom - top));
            dc.PushGuidelineSet(new GuidelineSet(new[] { rect.Left, rect.Right }, new[] { rect.Top, rect.Bottom }));
            dc.DrawRectangle(brush, null, rect);
            dc.Pop();
        }
    }

    /// <summary>
    /// 今描く線。どこに出すかは <see cref="TabSeparatorMath.Lines"/> (選択中・ホバー中の項目の左右、行の境、「他 N ▾」の手前を除く。
    /// 線の色が無い = <c>tabs.separators</c> がオフなら 1 本も出さない: その判定も Lines の enabled に渡す) で決め、位置は配置で集めた枠 (<see cref="Collect"/>) から出す。
    /// 描画と確認用 (<see cref="DrawnSeparators"/>) が共有する。
    /// </summary>
    private IEnumerable<Separator> Separators()
    {
        var inset = SeparatorInset;
        var lines = TabSeparatorMath.Lines(_cells, IndexOfItem(ActiveItem), IndexOfItem(HoverItem), enabled: SeparatorBrush is not null);
        foreach (var k in lines)
        {
            yield return new Separator(_cellItems[k], _cellItems[k + 1], TabSeparatorMath.CenterX(_cells[k], _cells[k + 1]),
                _cellTops[k] + inset.Top, _cellBottoms[k] - inset.Bottom);
        }
    }

    /// <summary>今描いている線 (中心の X・上端・下端はパネルの座標。デバイス ピクセルへ寄せる前)。確認用。</summary>
    internal IReadOnlyList<(object? Left, object? Right, double X, double Top, double Bottom)> DrawnSeparators() =>
        Separators().Select(s => (s.Left, s.Right, s.X, s.Top, s.Bottom)).ToList();

    private int IndexOfItem(object? item)
    {
        if (item is null)
        {
            return -1;
        }
        for (var k = 0; k < _cellItems.Count; k++)
        {
            if (ReferenceEquals(_cellItems[k], item))
            {
                return k;
            }
        }
        return -1;
    }

    /// <summary>
    /// 線を決めるための枠を表示の順に集める (配置のあと)。折り返すときは測定で控えた位置 (表示の順。行の数の上限でアクティブなタブを最後に回した順も)、
    /// 最後に「他 N ▾」(<see cref="TabCell.IsMore"/>)。1 行のときは見えている子の順で、枠の右端は子の右の余白 (<see cref="ItemGap"/>) を除いた所。
    /// 前回と変わったら true。
    /// </summary>
    private bool Collect()
    {
        var cells = new List<TabCell>(InternalChildren.Count + 1);
        var items = new List<object?>(InternalChildren.Count + 1);
        var tops = new List<double>(InternalChildren.Count + 1);
        var bottoms = new List<double>(InternalChildren.Count + 1);
        void Add(Rect slot, double right, object? item, bool isMore)
        {
            cells.Add(new TabCell(slot.Left, right, slot.Top, isMore));
            items.Add(item);
            tops.Add(slot.Top);
            bottoms.Add(slot.Bottom);
        }
        if (SingleRow)
        {
            var gap = ItemGap;
            foreach (var child in VisibleChildren())
            {
                var slot = LayoutInformation.GetLayoutSlot((FrameworkElement)child);
                if (slot.Width > 0 || slot.Height > 0)
                {
                    Add(slot, slot.Right - gap, (child as FrameworkElement)?.DataContext, false);
                }
            }
        }
        else
        {
            foreach (var i in _display)
            {
                if (i < _slots.Length && !_slots[i].IsEmpty && InternalChildren[i] is FrameworkElement child && child.Visibility == Visibility.Visible)
                {
                    Add(_slots[i], _slots[i].Right, child.DataContext, false);
                }
            }
            if (IsMoreShown && !_moreSlot.IsEmpty)
            {
                Add(_moreSlot, _moreSlot.Right, null, true);
            }
        }
        var changed = !cells.SequenceEqual(_cells) || !items.SequenceEqual(_cellItems, ReferenceEqualityComparer.Instance)
            || !bottoms.SequenceEqual(_cellBottoms);
        _cells = cells;
        _cellItems = items;
        _cellTops = tops;
        _cellBottoms = bottoms;
        return changed;
    }

    /// <summary>線 1 本: 左右の項目、中心の X、上端、下端 (パネルの座標)。</summary>
    private readonly record struct Separator(object? Left, object? Right, double X, double Top, double Bottom);
}
