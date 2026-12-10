using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Input;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.App.Controls;

/// <summary>
/// ファイル一覧の矩形選択 (ui-refresh Task 10、設計 5.10)。空いた所 (行の無い所・最後の列より右・名前の文字より右) から押して、ドラッグの
/// しきい値を超えて動かすと始まる。押す・動かすの入口は <c>FileListView.xaml.cs</c> のマウスのハンドラー (<see cref="StartsMarqueeAt"/> で
/// 「待ち」にし、しきい値で <see cref="BeginMarqueeCore"/>)。ここは始めてから確定・取りやめまで。
/// </summary>
public partial class FileListView
{
    /// <summary>自動スクロールの間隔 (ms)。1 回の量は <see cref="MarqueeMath.AutoScrollStep"/>。</summary>
    private const int MarqueeScrollIntervalMs = 20;

    // 押した場所が矩形選択の場所なら、しきい値を超えて動くまで「待ち」(押した時点の修飾キーと選択を控える)
    private bool _marqueeArmed;
    private ModifierKeys _pressMods;
    private FileItemViewModel[] _pressSelection = Array.Empty<FileItemViewModel>();
    private MarqueeState? _marquee;
    private bool _marqueeBatch;
    private bool _suppressRightUp;
    private DispatcherTimer _marqueeScrollTimer = null!;

    /// <summary>コンストラクターから: 自動スクロールのタイマーと、矩形選択の間のマウス・キーの受け口をつなぐ。</summary>
    private void InitializeMarquee()
    {
        _marqueeScrollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(MarqueeScrollIntervalMs), DispatcherPriority.Input, OnMarqueeScrollTick, Dispatcher);
        _marqueeScrollTimer.Stop();
        // 矩形選択の間はこの UserControl がマウスを捕まえる (一覧 = ListBox に捕まえさせると、ListBox 自身のドラッグでの選択と自動スクロールが動く)
        PreviewMouseMove += OnMarqueeMouseMove;
        PreviewMouseLeftButtonUp += OnMarqueeLeftUp;
        PreviewMouseDown += OnMarqueeOtherButton;
        // キャプチャを失った (別の窓が出た・Alt+Tab など) = 取りやめ。子 (一覧) が失った知らせも上がってくるので、自分のものだけ
        LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this))
            {
                EndMarquee(commit: false);
            }
        };
        AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnMarqueeKey), handledEventsToo: true);
        PreviewTextInput += OnMarqueeTextInput;
        // 窓から外れた (SplitGrid がペインの表示を外した: ペインを閉じた・親タブを消した・作業場の置き換え。窓を閉じる): タイマーと矩形を残さない。
        // 親タブの切り替えで表示を隠すだけのときは来ない
        Unloaded += (_, _) => EndMarquee(commit: false);
    }

    /// <summary>矩形選択の途中の状態 (始めてから確定・取りやめまで)。座標は一覧の中身の座標 (表示域の座標 + スクロールの位置)。</summary>
    private sealed class MarqueeState
    {
        public required ScrollViewer Scroller { get; init; }

        /// <summary>表示域 (中身の座標の原点はここの左上 − スクロールの位置)。</summary>
        public required ScrollContentPresenter Viewport { get; init; }

        public required MarqueeMode Mode { get; init; }

        /// <summary>詳細・リスト表示 (行の高さが一定: 番号の範囲で求める)。false はアイコン・小アイコン・タイル (項目の器の矩形との交差)。</summary>
        public required bool Rows { get; init; }

        public required double RowHeight { get; init; }

        /// <summary>行 0 の上端の、中身の座標の Y (ListView の余白の分)。</summary>
        public required double RowOrigin { get; init; }

        public required Point Anchor { get; init; }

        public Point End { get; set; }

        /// <summary>終点の、表示域の座標 (スクロールしても動かない: ポインターの位置)。</summary>
        public Point ViewportEnd { get; set; }

        /// <summary>始めたときの選択 (番号)。</summary>
        public required HashSet<int> Initial { get; init; }

        /// <summary>始めたときの選択 (項目。一覧が差し替わったとき・タブが変わったときに選び直す)。</summary>
        public required FileItemViewModel[] InitialItems { get; init; }

        /// <summary>今、一覧に反映している選択 (番号)。</summary>
        public required HashSet<int> Current { get; set; }

        public (int First, int Last)? LastRange { get; set; }

        public HashSet<int>? LastTouched { get; set; }

        public bool Applied { get; set; }

        public bool Pending { get; set; }
    }

    /// <summary>矩形選択の途中か。</summary>
    internal bool IsMarqueeActive => _marquee is not null;

    /// <summary>矩形を描く層 (確認用ハーネスが矩形の位置を主張する)。</summary>
    internal MarqueeLayer MarqueeLayerControl => Marquee;

    /// <summary>
    /// 矩形選択のマウスのキャプチャの差し替え口 (確認用ハーネス専用。製品では null)。引数 true = 捕まえる (成功を返す)、false = 放す。
    /// 画面外の窓でマウスを捕まえると利用者のマウスの入力を奪うので、ハーネスは呼ばれたことを控えるだけの処理に差し替える
    /// (<see cref="FocusRenameBoxOverride"/> と同じ形)。
    /// </summary>
    internal Func<bool, bool>? MarqueeCaptureOverride { get; set; }

    /// <summary>
    /// 一覧の中の点 <paramref name="inList"/> (<paramref name="source"/> はそこで当たった要素) で押して動かしたら矩形選択になるか
    /// (<see cref="MarqueeMath.StartsMarquee"/>)。詳細・リスト表示: 行の無い所・最後の列より右・名前の列の中で名前の文字より右の空き。
    /// 名前の文字より左 (アイコン・アイコンと文字の間・列の左の余白) は名前の中身として数える (ドラッグ &amp; ドロップ)。
    /// アイコン表示 / 小アイコン / タイル: 項目の無い所だけ。スクロールバー・列見出し・名前の編集の欄・名前の編集中の行では始めない。
    /// </summary>
    internal bool StartsMarqueeAt(DependencyObject? source, Point inList)
    {
        if (IsInChrome(source) || IsInRenameBox(source))
        {
            return false;
        }
        var row = ContainerOf(ItemAt(source));
        if (row is null)
        {
            return MarqueeMath.StartsMarquee(onRow: false, onNameContent: false, inNameColumn: false, rightOfColumns: false);
        }
        if (!ReferenceEquals(List.View, _grid))
        {
            return MarqueeMath.StartsMarquee(onRow: true, onNameContent: false, inNameColumn: false, rightOfColumns: false);
        }
        if (row.DataContext is FileItemViewModel { IsEditing: true } || row.Template?.FindName("Cells", row) is not GridViewRowPresenter cells)
        {
            return false;
        }
        var x = List.TranslatePoint(inList, cells).X;
        var (columnKey, left) = ColumnAtX(x);
        var inName = columnKey == ListingColumns.Name;
        var onContent = true;
        if (inName && FindDescendant<TextBlock>(row, t => t.Name == "NameText") is { } text)
        {
            // 名前の文字の上 (IsOnNameText)、またはそれより左 (アイコンと列の左の余白)
            onContent = IsOnNameText(text, inList) || List.TranslatePoint(inList, text).X < 0;
        }
        return MarqueeMath.StartsMarquee(onRow: true, onNameContent: onContent, inNameColumn: inName, rightOfColumns: x >= left);
    }

    /// <summary>
    /// 行の中の横の位置 <paramref name="x"/> (行の <c>Cells</c> からの座標。横スクロールは行ごと動くので、その分は含まれている) が入る列のキー
    /// (<c>Header.Tag</c>。列の外なら null) と、全部の列の幅の合計 (<c>x</c> がこれ以上なら最後の列より右)。<see cref="StartsMarqueeAt"/> と
    /// <see cref="EmptyCellAt"/> の共通の列の求め方。
    /// </summary>
    private (string? Key, double TotalWidth) ColumnAtX(double x)
    {
        var left = 0.0;
        string? key = null;
        foreach (var c in _grid.Columns)
        {
            var w = c.ActualWidth;
            if (x >= left && x < left + w)
            {
                key = (c.Header as GridViewColumnHeader)?.Tag as string;
            }
            left += w;
        }
        return (key, left);
    }

    /// <summary>
    /// 詳細表示で、名前の文字 <paramref name="text"/> から見た、名前の列の左端 (ふつうは負) と幅 (V01)。詳細表示でない・列が見つからないときは null。
    /// 「一覧」表示も同じ <see cref="_grid"/> を使うが、見出しの無い 1 列で、名前の右の空きの決まりは変えない (外部の点検 (V01〜V03) の 3)。
    /// </summary>
    private (double Left, double Width)? NameColumnFromText(TextBlock text)
    {
        if (_vm?.Mode != ViewMode.Details || !ReferenceEquals(List.View, _grid) || ContainerOf(text.DataContext as FileItemViewModel) is not { } row
            || row.Template?.FindName("Cells", row) is not GridViewRowPresenter cells)
        {
            return null;
        }
        var left = 0.0;
        foreach (var c in _grid.Columns)
        {
            if ((c.Header as GridViewColumnHeader)?.Tag as string == ListingColumns.Name)
            {
                return (cells.TranslatePoint(new Point(left, 0), text).X, c.ActualWidth);
            }
            left += c.ActualWidth;
        }
        return null;
    }

    /// <summary>
    /// 詳細表示で、点 <paramref name="inList"/> が文字の空のセル (更新日時・種類・サイズの列で、その文字が空) の中か (<see cref="MarqueeMath.IsEmptyCell"/>、L07)。
    /// 右クリックだけが使う: 左ボタンの <see cref="StartsMarqueeAt"/> は変えない。列の求め方は <see cref="StartsMarqueeAt"/> と同じ (<see cref="ColumnAtX"/>)。
    /// スクロールバー・列見出し・名前の編集の欄・名前の編集中の行では false。
    /// </summary>
    internal bool EmptyCellAt(DependencyObject? source, Point inList)
    {
        if (!ReferenceEquals(List.View, _grid) || IsInChrome(source) || IsInRenameBox(source))
        {
            return false;
        }
        var item = ItemAt(source);
        if (item is not { IsEditing: false } || ContainerOf(item) is not { } row || row.Template?.FindName("Cells", row) is not GridViewRowPresenter cells)
        {
            return false;
        }
        var key = ColumnAtX(List.TranslatePoint(inList, cells).X).Key;
        var text = key switch
        {
            ListingColumns.Modified => item.ModifiedText,
            ListingColumns.Type => item.TypeText,
            ListingColumns.Size => item.SizeText,
            _ => null,
        };
        return MarqueeMath.IsEmptyCell(onRow: true, details: true, key, text);
    }

    /// <summary>
    /// 矩形選択を始める (確認用ハーネスもここを呼ぶ)。<paramref name="contentPoint"/> は始点 (中身の座標)、<paramref name="mods"/> は
    /// 修飾キー (Ctrl = 反転、Shift = 足す、なし = 触れたものだけ)、<paramref name="initialSelectionOverride"/> は始めたときの選択の番号
    /// (null なら今の選択)。名前の編集中・一覧のつなぎ替えの途中・キャプチャを取れないときは始めず false。
    /// </summary>
    internal bool BeginMarqueeAt(Point contentPoint, ModifierKeys mods, IReadOnlyCollection<int>? initialSelectionOverride = null) =>
        BeginMarqueeCore(contentPoint, mods, initialSelectionOverride, null);

    private bool BeginMarqueeCore(Point contentPoint, ModifierKeys mods, IReadOnlyCollection<int>? initialIndices, IReadOnlyList<FileItemViewModel>? initialItems)
    {
        EndMarquee(commit: false);
        if (_vm is not { } vm || !ReferenceEquals(List.ItemsSource, vm.Rows) || CurrentScroller() is not { } sv || ViewportOf(sv) is not { } viewport)
        {
            return false;
        }
        if (vm.Items.Any(i => i.IsEditing))
        {
            return false;
        }
        var count = List.Items.Count;
        var index = new Dictionary<FileItemViewModel, int>(count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < count; i++)
        {
            if (List.Items[i] is FileItemViewModel item)
            {
                index[item] = i;
            }
        }
        HashSet<int> IndicesOf(IEnumerable<FileItemViewModel> items)
        {
            var set = new HashSet<int>();
            foreach (var item in items)
            {
                if (index.TryGetValue(item, out var i))
                {
                    set.Add(i);
                }
            }
            return set;
        }
        // 番号は一覧の行の番号 (見出しの行を含む。行の高さはみな同じなので「行 i の上端 = i × 行の高さ」のまま)。見出しの番号は選択に入れない
        var current = IndicesOf(List.SelectedItems.OfType<FileItemViewModel>());
        var initial = initialIndices is not null
            ? new HashSet<int>(initialIndices.Where(i => i >= 0 && i < count && List.Items[i] is FileItemViewModel))
            : initialItems is not null ? IndicesOf(initialItems) : new HashSet<int>(current);
        var rows = ReferenceEquals(List.View, _grid);
        var rowHeight = RowHeight;
        if (!MarqueeCapture(true))
        {
            return false;
        }
        _marquee = new MarqueeState
        {
            Scroller = sv,
            Viewport = viewport,
            Mode = (mods & ModifierKeys.Control) != 0 ? MarqueeMode.Toggle : (mods & ModifierKeys.Shift) != 0 ? MarqueeMode.Add : MarqueeMode.Replace,
            Rows = rows,
            RowHeight = rowHeight,
            RowOrigin = rows ? RowOriginOf(sv, viewport, rowHeight) : 0,
            Anchor = contentPoint,
            Initial = initial,
            InitialItems = initial.OrderBy(i => i).Select(i => List.Items[i]).OfType<FileItemViewModel>().ToArray(),
            Current = current,
        };
        _marqueeArmed = false;
        _deferredSelect = null;
        _openOnRelease = null;
        CancelRenameClick();
        UpdateMarqueeTo(contentPoint);
        return true;
    }

    /// <summary>矩形選択の終点を動かす (中身の座標)。矩形を描き直し、選択の更新を次のフレームに 1 回だけ予約する。端を越えていれば自動スクロール。</summary>
    internal void UpdateMarqueeTo(Point contentPoint)
    {
        if (_marquee is not { } m)
        {
            return;
        }
        m.End = contentPoint;
        m.ViewportEnd = new Point(contentPoint.X - m.Scroller.HorizontalOffset, contentPoint.Y - m.Scroller.VerticalOffset);
        DrawMarquee(m);
        ScheduleMarquee(m);
        if (MarqueeMath.AutoScrollStep(m.ViewportEnd.Y, m.Viewport.ActualHeight, m.RowHeight) != 0)
        {
            if (!_marqueeScrollTimer.IsEnabled)
            {
                _marqueeScrollTimer.Start();
            }
        }
        else
        {
            _marqueeScrollTimer.Stop();
        }
    }

    /// <summary>
    /// 矩形選択を終える。<paramref name="commit"/> = true なら今の矩形の選択で確定 (離した)、false なら始めたときの選択に戻す
    /// (Esc・キャプチャを失った・右 / 中ボタン・表示形式の切り替え)。途中でなければ何もしない。
    /// </summary>
    internal void EndMarquee(bool commit)
    {
        if (_marquee is not { } m)
        {
            return;
        }
        if (commit)
        {
            ApplyMarquee(m);
        }
        else
        {
            var count = List.Items.Count;
            SetMarqueeSelection(m, new HashSet<int>(m.Initial.Where(i => i < count)));
        }
        StopMarquee();
    }

    /// <summary>選択に触れずに矩形選択をやめる (一覧が差し替わった・タブが変わった)。途中だったなら始めたときの選択 (項目) を返す。</summary>
    private FileItemViewModel[]? AbortMarquee()
    {
        if (_marquee is not { } m)
        {
            return null;
        }
        StopMarquee();
        return m.InitialItems;
    }

    private void StopMarquee()
    {
        // 先に状態を消す (放したキャプチャの知らせで取りやめを二度しない)
        _marquee = null;
        _marqueeScrollTimer.Stop();
        Marquee.Hide();
        MarqueeCapture(false);
    }

    private bool MarqueeCapture(bool capture)
    {
        if (MarqueeCaptureOverride is { } over)
        {
            return over(capture);
        }
        if (capture)
        {
            return CaptureMouse();
        }
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        return true;
    }

    private void ScheduleMarquee(MarqueeState m)
    {
        if (m.Pending)
        {
            return;
        }
        m.Pending = true;
        // 1 フレームに 1 回まで (マウスの移動はフレームより細かく来る。描画の直前の優先度でまとめて 1 回)
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (ReferenceEquals(_marquee, m) && m.Pending)
            {
                ApplyMarquee(m);
            }
        });
    }

    /// <summary>今の矩形に触れた項目を求め、前回と変わっていれば合わせた選択との差分を一覧に足す・外す。</summary>
    private void ApplyMarquee(MarqueeState m)
    {
        m.Pending = false;
        var count = List.Items.Count;
        IReadOnlyCollection<int> composed;
        if (m.Rows)
        {
            var range = MarqueeMath.RowRange(m.Anchor.Y - m.RowOrigin, m.End.Y - m.RowOrigin, m.RowHeight, count);
            if (m.Applied && range == m.LastRange)
            {
                return;
            }
            m.LastRange = range;
            composed = MarqueeMath.Compose(m.Initial, range, m.Mode);
        }
        else
        {
            var touched = TouchedItems(m, count);
            if (m.Applied && m.LastTouched is { } last && last.SetEquals(touched))
            {
                return;
            }
            m.LastTouched = touched;
            composed = MarqueeMath.ComposeTouched(m.Initial, touched, m.Mode);
        }
        m.Applied = true;
        SetMarqueeSelection(m, composed as HashSet<int> ?? new HashSet<int>(composed));
    }

    /// <summary>アイコン表示 / 小アイコン / タイル: 矩形と器の矩形が交わる項目 (仮想化していないので器は全部ある)。</summary>
    private HashSet<int> TouchedItems(MarqueeState m, int count)
    {
        var rect = new Rect(m.Anchor, m.End);
        var offset = new Vector(m.Scroller.HorizontalOffset, m.Scroller.VerticalOffset);
        var touched = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            if (List.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c && c.IsVisible && m.Viewport.IsAncestorOf(c))
            {
                var bounds = c.TransformToAncestor(m.Viewport).TransformBounds(new Rect(c.RenderSize));
                bounds.Offset(offset);
                if (rect.IntersectsWith(bounds))
                {
                    touched.Add(i);
                }
            }
        }
        return touched;
    }

    /// <summary>
    /// 一覧の選択を <paramref name="target"/> (番号) にする。前回の選択との差分だけを足す・外し、ViewModel へは最後に 1 回だけ渡す。
    /// 見出しの行の番号 (矩形が見出しをまたいだ) は外す: 選択に入れるのは項目だけ。
    /// </summary>
    private void SetMarqueeSelection(MarqueeState m, HashSet<int> target)
    {
        var rows = List.Items;
        target = new HashSet<int>(target.Where(i => i >= 0 && i < rows.Count && rows[i] is FileItemViewModel));
        var remove = m.Current.Where(i => !target.Contains(i)).ToList();
        var add = target.Where(i => !m.Current.Contains(i)).ToList();
        if (remove.Count == 0 && add.Count == 0)
        {
            return;
        }
        var count = List.Items.Count;
        _marqueeBatch = true;
        try
        {
            foreach (var i in remove)
            {
                if (i < count)
                {
                    List.SelectedItems.Remove(List.Items[i]);
                }
            }
            foreach (var i in add)
            {
                if (i < count)
                {
                    List.SelectedItems.Add(List.Items[i]);
                }
            }
        }
        finally
        {
            _marqueeBatch = false;
        }
        m.Current = target;
        PushSelection();
    }

    /// <summary>矩形を層に描く (表示域の中だけ。始点・終点は中身の座標からスクロールの位置を引いた表示域の座標)。</summary>
    private void DrawMarquee(MarqueeState m)
    {
        if (!m.Viewport.IsVisible)
        {
            Marquee.Hide();
            return;
        }
        var origin = m.Viewport.TranslatePoint(new Point(0, 0), Marquee);
        var clip = new Rect(origin, m.Viewport.RenderSize);
        var offset = new Vector(m.Scroller.HorizontalOffset, m.Scroller.VerticalOffset);
        var a = m.Anchor - offset + (Vector)origin;
        var b = m.End - offset + (Vector)origin;
        var rect = new Rect(new Point(Math.Round(Math.Min(a.X, b.X)), Math.Round(Math.Min(a.Y, b.Y))),
            new Point(Math.Round(Math.Max(a.X, b.X)), Math.Round(Math.Max(a.Y, b.Y))));
        Marquee.Show(rect, clip);
    }

    /// <summary>スクロールした: 終点 (ポインター) は表示域の同じ位置のまま、中身の座標を求め直す。</summary>
    private void OnMarqueeScrolled()
    {
        if (_marquee is not { } m)
        {
            return;
        }
        m.End = new Point(m.ViewportEnd.X + m.Scroller.HorizontalOffset, m.ViewportEnd.Y + m.Scroller.VerticalOffset);
        DrawMarquee(m);
        ScheduleMarquee(m);
    }

    private void OnMarqueeScrollTick(object? sender, EventArgs e)
    {
        if (_marquee is not { } m)
        {
            _marqueeScrollTimer.Stop();
            return;
        }
        var step = MarqueeMath.AutoScrollStep(m.ViewportEnd.Y, m.Viewport.ActualHeight, m.RowHeight);
        if (step == 0)
        {
            _marqueeScrollTimer.Stop();
            return;
        }
        m.Scroller.ScrollToVerticalOffset(Math.Clamp(m.Scroller.VerticalOffset + step, 0, m.Scroller.ScrollableHeight));
    }

    private void OnMarqueeMouseMove(object sender, MouseEventArgs e)
    {
        if (_marquee is not { } m)
        {
            return;
        }
        e.Handled = true;
        var p = e.GetPosition(m.Viewport);
        UpdateMarqueeTo(new Point(p.X + m.Scroller.HorizontalOffset, p.Y + m.Scroller.VerticalOffset));
    }

    private void OnMarqueeLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_marquee is not { } m)
        {
            return;
        }
        e.Handled = true;
        var p = e.GetPosition(m.Viewport);
        UpdateMarqueeTo(new Point(p.X + m.Scroller.HorizontalOffset, p.Y + m.Scroller.VerticalOffset));
        EndMarquee(commit: true);
        _pressItem = null;
        _deferredSelect = null;
    }

    /// <summary>矩形選択の途中に右・中 (・X) ボタンを押した: 取りやめ (右ボタンなら、離したときのメニューも出さない)。</summary>
    private void OnMarqueeOtherButton(object sender, MouseButtonEventArgs e)
    {
        if (_marquee is null || e.ChangedButton == MouseButton.Left)
        {
            return;
        }
        e.Handled = true;
        _suppressRightUp = e.ChangedButton == MouseButton.Right;
        EndMarquee(commit: false);
    }

    private void OnMarqueeKey(object sender, KeyEventArgs e)
    {
        if (_marquee is null)
        {
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            EndMarquee(commit: false);
            return;
        }
        // 一覧 (ListBox) が自分で選択を動かすキーは、矩形選択の間は渡さない (渡すと差分の計算と、取りやめで戻す選択が合わなくなる)
        if (IsSelectionKey(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
        }
    }

    /// <summary>
    /// 矩形選択の間の文字の入力: 一覧の名前の頭出し (TextSearch。キーではなく TextInput で選択を動かす) に渡さない
    /// (渡すと矩形選択のまとめの外で選択が動き、差分と取りやめで戻す選択が合わなくなる。final F4)。矩形選択の外では何もしない。
    /// </summary>
    private void OnMarqueeTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_marquee is not null)
        {
            e.Handled = true;
        }
    }

    /// <summary>ListBox が選択を動かすキー: 矢印・Home / End・PageUp / PageDown・Space・Ctrl+A。</summary>
    internal static bool IsSelectionKey(Key key, ModifierKeys mods) => key switch
    {
        Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Space => true,
        Key.A => (mods & ModifierKeys.Control) != 0,
        _ => false,
    };

    /// <summary>
    /// 一覧の中の点 (一覧の座標) を、中身の座標にする (表示域の座標 + スクロールの位置)。押した点からの始点と、確認用ハーネスが
    /// 行の位置から作る始点・終点に使う。
    /// </summary>
    internal Point? ContentPointFromList(Point inList)
    {
        if (CurrentScroller() is not { } sv || ViewportOf(sv) is not { } viewport)
        {
            return null;
        }
        var p = List.TranslatePoint(inList, viewport);
        return new Point(p.X + sv.HorizontalOffset, p.Y + sv.VerticalOffset);
    }

    /// <summary>今の一覧の ScrollViewer (表示形式を変えるとテンプレートごと作り直されるので、控えない)。</summary>
    private ScrollViewer? CurrentScroller() => FindDescendant<ScrollViewer>(List);

    /// <summary>ScrollViewer の中身の表示域 (詳細表示では列見出しの行の下。列見出しの ScrollViewer の中の表示域ではない)。</summary>
    private static ScrollContentPresenter? ViewportOf(ScrollViewer sv) =>
        FindDescendant<ScrollContentPresenter>(sv, p => ReferenceEquals(p.TemplatedParent, sv));

    /// <summary>行 0 の上端の中身の座標 (実体化している行から逆算する。行が無ければ 0)。</summary>
    private double RowOriginOf(ScrollViewer sv, ScrollContentPresenter viewport, double rowHeight)
    {
        if (FindDescendant<VirtualizingStackPanel>(List) is not { } panel)
        {
            return 0;
        }
        foreach (var child in panel.Children)
        {
            if (child is ListViewItem c && List.ItemContainerGenerator.IndexFromContainer(c) is var i and >= 0)
            {
                return c.TranslatePoint(new Point(0, 0), viewport).Y + sv.VerticalOffset - i * rowHeight;
            }
        }
        return 0;
    }
}
