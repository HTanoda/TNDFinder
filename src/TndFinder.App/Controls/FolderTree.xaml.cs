using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;
using TndFinder.Core.Tree;

namespace TndFinder.App.Controls;

/// <summary>
/// フォルダーツリー (DataContext = <see cref="TreeViewModel"/>)。
/// <para>
/// 画面は木を平らにした行の列 (<see cref="TreeViewModel.Rows"/>) を、深さの分だけ字下げして 1 列に並べた ListBox (feedback-3 H09、設計書 2026-11-13)。
/// 行の高さはどれも同じなので、行の位置は「行の番号 × 高さ」で決まり、見える位置へ動かすのは計算した縦の位置へ 1 回動かすだけ
/// (<see cref="FlatTreeScroll"/>)。前の WPF の TreeView (入れ子の仮想化) と同じ見た目・動き・キーを、ここで自前で持つ。
/// </para>
/// <para>
/// 入力: 項目のクリック = アクティブなタブをそこへ移す (展開の印のクリックは移動しない)、行のダブルクリック = 開閉 (前の TreeViewItem と同じ。クリックの移動も起きる)、
/// Enter = 選んでいる項目へ移す、中クリック = 新しいタブ (切り替えない)、右クリック = 新しいタブで開く (前面) / エクスプローラーで開く / 新しいフォルダー… (0.2.4 K02) / 更新 / アクティブなタブに追従
/// (右クリックでは選択は動かない)。選択の変化 (矢印キー・追従) だけでは移動しない。
/// キー (前の TreeView / TreeViewItem と同じ): ↑↓ = 前後の行、Home / End = 最初 / 最後の行、PageUp / PageDown = 頁送り、
/// ← = 開いていれば閉じる / 閉じていれば親へ、→ = 閉じていれば開く / 開いていれば最初の子へ、テンキーの + / - = 開く / 閉じる、テンキーの * = 子孫をすべて開く、
/// Ctrl + (↑↓←→ Home End PageUp PageDown) = 選択を動かさずにスクロール、Shift+Tab = ツリーの外へ。文字での頭出しは無い (前と同じ)。
/// </para>
/// <para>
/// ドロップはウインドウの HWND に登録したシェルのドロップ先が受け、行き先は <c>MainWindow.FolderAtPoint</c> がここの
/// 行の器 (ListBoxItem、DataContext = 項目) から決める。この中のどの要素も AllowDrop を立てない。
/// </para>
/// <para>
/// 行の高さ (選択の背景の高さ) は左ペインのお気に入りのリストと同じ: 標準 28 px、List.Density = "Compact" で 24 px
/// (<see cref="ApplyDensity"/>)。文字の大きさと書体は一覧の名前と同じ <see cref="ListText"/> を明示的に使う。アイコン (16 px) とアイコンと名前の間 (6 px) も一覧と同じ。
/// 行のテンプレートは自前 (FolderTree.xaml の TreeRowTemplate。字下げ 14 / 階層、山形 10、選択は AccentTint + 縦棒 3×14)。
/// </para>
/// <para>
/// 横のスクロール位置: 追従のあとは <see cref="TreeFollowMath.HorizontalOffset"/> で決める。行をマウスで押して選んだとき (と、そのクリックの移動の追従) は
/// 横へ動かさない。キーボード (矢印キー) で選択を動かしたときは前の TreeView と同じ (その行のアイコンと名前が見える所まで縦横に最小の移動)。
/// </para>
/// </summary>
public partial class FolderTree : UserControl
{
    /// <summary>行の高さ (標準 28、詰める 24。<see cref="ListSettings"/> の定数。一覧・お気に入りのリストと同じ値)。</summary>
    public static readonly DependencyProperty RowHeightProperty = DependencyProperty.Register(
        nameof(RowHeight), typeof(double), typeof(FolderTree), new FrameworkPropertyMetadata(ListSettings.NormalRowHeight,
            (d, e) => ((FolderTree)d).OnRowHeightChanged((double)e.NewValue)));

    /// <summary>行の高さが変わった: 一覧が器を作り直すので、ツリーの中にフォーカスがあったなら選択中の行へ戻す (R1)。</summary>
    private void OnRowHeightChanged(double height)
    {
        var within = FocusWithinRemember();
        Tree.RowHeight = height;
        if (within)
        {
            ScheduleFocusRestore();
        }
    }

    private TreeViewModel? _vm;

    public FolderTree()
    {
        InitializeComponent();
        // 「新しいフォルダー…」の欄の中身は、開いている間だけ窓の重ね層に出す (ShowNewFolder)。XAML の入れ物から外しておく
        _newFolderContent = (FrameworkElement)NewFolderHolder.Child;
        NewFolderHolder.Child = null;
        DataContextChanged += OnDataContextChanged;
        Tree.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(OnTreeLostMouseCapture), handledEventsToo: true);
        Tree.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));
        Tree.SelectionChanged += OnListSelectionChanged;
        IsVisibleChanged += OnTreeIsVisibleChanged;
    }

    public double RowHeight
    {
        get => (double)GetValue(RowHeightProperty);
        set => SetValue(RowHeightProperty, value);
    }

    /// <summary>密度 (List.Density) を行の高さへ。"Compact" (大小無視) なら 24、それ以外は 28 (<see cref="ListSettings.RowHeightFor"/>。一覧・お気に入りのリストと同じ値)。</summary>
    public void ApplyDensity(string? density) => RowHeight = ListSettings.RowHeightFor(density);

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 別のツリーにつなぎ替わった: 開いていた「新しいフォルダー…」の欄は捨てる (フォーカスは動かさない)
        _newFolder?.Close();
        if (_vm is not null)
        {
            _vm.NodeSynced -= OnNodeSynced;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Rows.Splicing -= OnRowsSplicing;
            _vm.Rows.Spliced -= OnRowsSpliced;
        }
        _vm = DataContext as TreeViewModel;
        if (_vm is not null)
        {
            _vm.NodeSynced += OnNodeSynced;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Rows.Splicing += OnRowsSplicing;
            _vm.Rows.Spliced += OnRowsSpliced;
            SyncListSelection();
        }
    }

    // ---- 選択 (一覧の選択は読み上げのためだけに項目の選択の印へ合わせる。見た目は項目の IsSelected から) ----

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TreeViewModel.SelectedRow))
        {
            SyncListSelection();
        }
    }

    /// <summary>一覧 (Selector) の選択を、選択の印の項目に合わせる (列に無ければ選ばない。行が入ったあと <see cref="OnRowsSpliced"/> で合わせ直す)。</summary>
    private void SyncListSelection()
    {
        var marked = _vm?.SelectedRow;
        if (!ReferenceEquals(Tree.SelectedItem, marked))
        {
            _syncingList = true;
            try
            {
                Tree.SelectedItem = marked;
            }
            finally
            {
                _syncingList = false;
            }
        }
    }

    /// <summary>一覧の選択を自分で合わせている最中 (<see cref="SyncListSelection"/>)。</summary>
    private bool _syncingList;

    /// <summary>
    /// 一覧の選択が外から変わった (読み上げソフトの「選択」など。Task 4 のレビュー C3): 利用者の選択として項目の選択の印へ通す。
    /// 自分で合わせている最中と、行の列を直している最中 (器の作り直しで一覧の選択が外れる) の変化は通さない。選択が外れただけ (null) も通さない。
    /// </summary>
    private void OnListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingList || _splicing)
        {
            return;
        }
        if (Tree.SelectedItem is null)
        {
            // ツリーの選択は利用者が外せない (前の TreeView にも「選択なし」へ戻す操作は無かった。Task 4 の 2 回目のレビュー L6)。
            // 外から外されたら、一覧の選択をモデルの選択へ戻す (選択の変化の知らせの中で選び直さないよう、あとで)
            Dispatcher.BeginInvoke(SyncListSelection, DispatcherPriority.DataBind);
            return;
        }
        if (Tree.SelectedItem is TreeNodeViewModel node && !node.IsSelected)
        {
            SelectByUser(node);
        }
    }

    /// <summary>
    /// ツリーが出た (サイドバーをツリーにした・左ペインを出した): 隠れている間は位置合わせをしていないので、選択中の行が表示域の外なら見える位置へ (R4)。
    /// 追従が位置合わせを待っているとき (出したときの追従のやり直し) はそちらに任せる。
    /// </summary>
    private void OnTreeIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            return;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || LastScrollSteps == -2 || _vm?.SelectedRow is not { } selected || ScrollerOf() is not { } sv)
            {
                return;
            }
            var index = _vm.Rows.IndexOf(selected);
            if (index < 0)
            {
                return;
            }
            var current = EffectiveVerticalOffset(sv);
            var target = FlatTreeScroll.VerticalOffsetFor(index, RowHeight, sv.ViewportHeight, current);
            if (Math.Abs(target - current) > 0.01)
            {
                ScrollVertical(sv, target);
            }
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>利用者の選択 (クリック・キー)。項目の選択の印を立てる (前の印は TreeViewModel が倒し、追従の外なので利用者の選択として記録する)。</summary>
    private static void SelectByUser(TreeNodeViewModel node) => node.IsSelected = true;

    // ---- 追従 ----

    /// <summary>
    /// 追従で選んだ項目を見える位置へ (祖先を開いたあと)。利用者がツリーで行をクリックして移動した結果の追従
    /// (同じ項目) では横の位置を動かさない (縦は合わせる)。
    /// </summary>
    private void OnNodeSynced(object? sender, TreeNodeViewModel node)
    {
        var clicked = ReferenceEquals(node, _clickedNode);
        _clickedNode = null;
        ScrollToNode(node, adjustHorizontal: !clicked);
    }

    /// <summary>最後にクリックで開いた項目 (その移動の追従で横の位置を動かさないため。次の追従で消す)。</summary>
    private TreeNodeViewModel? _clickedNode;

    /// <summary>マウスのボタンを押している間 (クリックの選択・フォーカスで起きる見える位置合わせで、横の位置を動かさない)。</summary>
    private bool _pointerDown;

    /// <summary>最後の追従の横の位置合わせの値 (確認用。測れなかった・行っていないなら null)。</summary>
    internal FollowHorizontal? LastFollowHorizontal { get; private set; }

    /// <summary>追従の横の位置合わせに使った値 (縦棒の左端・名前の右端は中身の座標、Target は <see cref="TreeFollowMath.HorizontalOffset"/> の値)。</summary>
    internal readonly record struct FollowHorizontal(double BarX, double RowRight, double ViewportWidth, double Target);

    /// <summary>見える位置合わせを出し直している最中 (<see cref="OnItemRequestBringIntoView"/> の入れ子を止める)。</summary>
    private bool _reraising;

    private int _scrollVersion;

    /// <summary>
    /// 最後に追従で見える位置へ移したときの縦の手数 (確認用・計測の key): 0 = もう見えていた、1 = 縦の位置を 1 回動かした、
    /// -1 = やめた (選択が移った・新しい追従が来た・ツリーが隠れた・行が列に無い)、-2 = まだ動かしていない (追従の待ち)。
    /// </summary>
    internal int LastScrollSteps { get; private set; }

    /// <summary>
    /// 追従で選んだ項目を見える位置へ。行の高さはどれも同じなので、行の番号から縦の位置を計算して 1 回動かす (<see cref="FlatTreeScroll.VerticalOffsetFor"/>。
    /// もう全部見えていれば動かさない、上にはみ出していれば上端に、下なら下端に = 前の BringIntoView と同じ最小の移動)。
    /// 動かすのはアイドル (ApplicationIdle) で: 追従が祖先を開いて入れた行の知らせを、一覧が受け終えてから。
    /// <para>
    /// 横の位置 (ui-refresh 設計 5.4): 縦が決まったあとのアイドルで、選択中の行の縦棒の左端と名前の右端を中身の座標で測り、
    /// <see cref="TreeFollowMath.HorizontalOffset"/> の値へ動かす (<see cref="AdjustHorizontal"/>)。
    /// </para>
    /// 前の TreeView では、入れ子の仮想化の器を 1 段ずつ作らせる手順 (最大 40 手) が要り、数千行が開いていると配置が収まらなかった (H09)。
    /// </summary>
    private void ScrollToNode(TreeNodeViewModel node, bool adjustHorizontal)
    {
        var version = ++_scrollVersion;
        LastFollowHorizontal = null;
        LastScrollSteps = -2;
        Dispatcher.BeginInvoke(() => FollowScroll(node, version, adjustHorizontal), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>確認用: 追従が縦の位置を頼んだ直後 (配置の前) に呼ぶ (null = 何もしない)。ハーネスがここで行を入れ、配置の前の割り込みを作る。</summary>
    internal Action? AfterFollowScrollRequestedForHarness { get; set; }

    private void FollowScroll(TreeNodeViewModel node, int version, bool adjustHorizontal)
    {
        using var scope = UiScope.Enter(UiScopes.TreeScroll);
        var index = _vm?.Rows.IndexOf(node) ?? -1;
        if (version != _scrollVersion || !node.IsSelected || !IsVisible || index < 0 || ScrollerOf() is not { } sv)
        {
            if (version == _scrollVersion)
            {
                LastScrollSteps = -1;
            }
            _vm?.NoteFollowScrolled(node, -1);
            return;
        }
        var current = EffectiveVerticalOffset(sv);
        var target = FlatTreeScroll.VerticalOffsetFor(index, RowHeight, sv.ViewportHeight, current);
        var steps = 0;
        if (Math.Abs(target - current) > 0.01)
        {
            ScrollVertical(sv, target);
            steps = 1;
        }
        AfterFollowScrollRequestedForHarness?.Invoke();
        if (steps == 0)
        {
            FinishFollow(node, version, 0, adjustHorizontal);
            return;
        }
        // 頼んだ位置が配置で効いたあとに、選んだ行が本当に表示域の中にあるかを確かめてから終わる (Task 4 のレビュー C4)
        Dispatcher.BeginInvoke(() => ConfirmFollow(node, version, steps, adjustHorizontal), DispatcherPriority.ApplicationIdle);
    }

    /// <summary>追従の縦の位置を頼んで当てられたあと、行が表示域から外れていたら計算し直す回数の上限。</summary>
    private const int MaxFollowRetries = 3;

    /// <summary>
    /// 追従で頼んだ縦の位置が当たったか (配置のあとのアイドル): 選んだ行が表示域の中に無ければ (頼んでから配置までの間に、表示域の上端と選んだ行の間へ行が入った)、
    /// 今の行の番号で位置を計算し直して頼み直す (最大 <see cref="MaxFollowRetries"/> 回)。当たったら終わり (<see cref="FinishFollow"/>)。
    /// </summary>
    private void ConfirmFollow(TreeNodeViewModel node, int version, int steps, bool adjustHorizontal)
    {
        using var scope = UiScope.Enter(UiScopes.TreeScroll);
        var index = _vm?.Rows.IndexOf(node) ?? -1;
        if (version != _scrollVersion || !node.IsSelected || !IsVisible || index < 0 || ScrollerOf() is not { } sv)
        {
            if (version == _scrollVersion)
            {
                LastScrollSteps = -1;
            }
            _vm?.NoteFollowScrolled(node, -1);
            return;
        }
        var current = EffectiveVerticalOffset(sv);
        var target = FlatTreeScroll.VerticalOffsetFor(index, RowHeight, sv.ViewportHeight, current);
        if (Math.Abs(target - current) > 0.01 && steps > MaxFollowRetries)
        {
            // 上限まで頼み直しても行が表示域の外 (読み込みの完了が続いて行が入り続けた): 成功とせず「やめた」と記録する (L8)
            LastScrollSteps = -1;
            _vm!.NoteFollowScrolled(node, -1);
            return;
        }
        if (Math.Abs(target - current) > 0.01)
        {
            ScrollVertical(sv, target);
            AfterFollowScrollRequestedForHarness?.Invoke();
            Dispatcher.BeginInvoke(() => ConfirmFollow(node, version, steps + 1, adjustHorizontal), DispatcherPriority.ApplicationIdle);
            return;
        }
        FinishFollow(node, version, steps, adjustHorizontal);
    }

    /// <summary>追従の縦が終わった: 手数を記録し (<c>tree.follow</c>)、横の位置合わせを次のアイドルで。</summary>
    private void FinishFollow(TreeNodeViewModel node, int version, int steps, bool adjustHorizontal)
    {
        LastScrollSteps = steps;
        _vm!.NoteFollowScrolled(node, steps);
        if (adjustHorizontal)
        {
            Dispatcher.BeginInvoke(() => AdjustHorizontal(node, version), DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>追従の横の位置合わせ (縦が決まったあとのアイドル)。選択が移った・新しい追従が来たらやめる。</summary>
    private void AdjustHorizontal(TreeNodeViewModel node, int version)
    {
        using var scope = UiScope.Enter(UiScopes.TreeHorizontal);
        LastFollowHorizontal = null;
        if (version != _scrollVersion || !node.IsSelected || !IsVisible || ScrollerOf() is not { } sv
            || ContainerFor(node) is not { } item || MeasureRow(item) is not { } m)
        {
            return;
        }
        var target = TreeFollowMath.HorizontalOffset(m.BarX, m.RowRight, sv.ViewportWidth);
        LastFollowHorizontal = new FollowHorizontal(m.BarX, m.RowRight, sv.ViewportWidth, target);
        sv.ScrollToHorizontalOffset(target);
    }

    /// <summary>
    /// 行の縦棒の左端と名前の右端 (スクロールの中身の座標 = 表示域の座標 + 今の横の位置。今の横の位置に依らない)。
    /// 器のテンプレートがまだ無い・表示域に載っていないなら null。
    /// </summary>
    internal (double BarX, double RowRight)? MeasureRow(ListBoxItem item)
    {
        if (ScrollerOf() is not { } sv || ItemsHost() is not { } host
            || item.Template?.FindName("Bar", item) is not FrameworkElement bar
            || item.Template.FindName("Label", item) is not FrameworkElement label
            || !host.IsAncestorOf(bar) || !host.IsAncestorOf(label))
        {
            return null;
        }
        // パネル (IScrollInfo) の原点が表示域の左端。行は今の横の位置だけ左へずらして並ぶので、足すと中身の座標になる
        var barX = bar.TransformToAncestor(host).Transform(new Point(0, 0)).X + sv.HorizontalOffset;
        var right = label.TransformToAncestor(host).Transform(new Point(label.ActualWidth, 0)).X + sv.HorizontalOffset;
        return (barX, right);
    }

    // ---- 縦の位置 (作り直し・出し入れで、見えていた行を動かさない) ----

    /// <summary>頼んだがまだ配置で効いていない縦の位置 (ScrollViewer は位置の変更を次の配置まで溜める。その間の計算はこの値で)。</summary>
    private double? _pendingVertical;

    /// <summary>列を直す前に、表示域のいちばん上の行 (その行より上を直すときだけ) と、その行の上端からの距離。</summary>
    private (TreeNodeViewModel Node, double Remainder)? _anchor;

    private double EffectiveVerticalOffset(ScrollViewer sv) => _pendingVertical ?? sv.VerticalOffset;

    private void ScrollVertical(ScrollViewer sv, double target)
    {
        _pendingVertical = target;
        sv.ScrollToVerticalOffset(target);
        // 配置 (Render) のあとで、ScrollViewer の値が頼んだ位置になっている
        Dispatcher.BeginInvoke(() =>
        {
            if (_pendingVertical == target)
            {
                _pendingVertical = null;
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>縦の位置が実際に動いた (頼んだ位置が効いた、または利用者がスクロールした): これからは実際の位置で計算する。</summary>
    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange != 0)
        {
            _pendingVertical = null;
        }
    }

    /// <summary>
    /// 列を直す前 (<see cref="RowCollection{T}.Splicing"/>): 直す所が表示域のいちばん上の行より上 (かその行) なら、その行を覚える。
    /// 直したあと (<see cref="OnRowsSpliced"/>) にその行 (消えていれば、いちばん近い残っている祖先) を同じ位置に出す。
    /// 1 行ずつの出し入れでも作り直しでも同じ (作り直しの知らせのあとも、見えていた行が同じ位置にある)。
    /// </summary>
    private void OnRowsSplicing(object? sender, RowSplice<TreeNodeViewModel> splice)
    {
        if (!_splicing)
        {
            _splicing = true;
            _focusWasWithin = FocusWithinRemember();
        }
        // 隠れている間は位置合わせをしない (配置が走らないので、頼んだ位置が効く前に控えが消え、次の計算が古い位置で行われる。R4)。
        // 出したときに選択中の行を見える位置へ合わせ直す (OnTreeIsVisibleChanged)
        if (_anchor is not null || _vm is null || !IsVisible || ScrollerOf() is not { } sv)
        {
            return;
        }
        var (top, remainder) = FlatTreeScroll.TopRow(EffectiveVerticalOffset(sv), RowHeight);
        if (splice.Index > top || top >= _vm.Rows.Count)
        {
            return;
        }
        _anchor = (_vm.Rows[top], remainder);
    }

    /// <summary>行の同じ場所を指す鍵 (フォルダーのパス。仮の子・「さらに」は鍵なし)。</summary>
    private static string? PlaceKey(TreeNodeViewModel node) => node.ParsingName.Length > 0 ? node.ParsingName : null;

    /// <summary>
    /// 基準の行が消えて祖先に合わせたときの、元の行と前の距離と、合わせた祖先 (R2)。子の読み直しは「仮の子に戻す → 読み終えて入れる」の 2 回の直しで起きるので、
    /// 次の直しで同じ場所の新しい行が入ったら、そちらへ合わせ直す。表示域のいちばん上の行が祖先でなくなったら (利用者がスクロールした) 捨てる。
    /// </summary>
    private (TreeNodeViewModel Node, double Remainder, TreeNodeViewModel Fallback)? _lostAnchor;

    private void OnRowsSpliced(object? sender, RowSplice<TreeNodeViewModel> splice)
    {
        if (_vm is not null && IsVisible && ScrollerOf() is { } sv)
        {
            if (_anchor is { } anchor)
            {
                _anchor = null;
                var (index, same) = FlatTree.AnchorFor(_vm.Rows, anchor.Node, PlaceKey);
                var target = FlatTreeScroll.OffsetForAnchor(index, anchor.Remainder, RowHeight, same);
                _lostAnchor = !same && index >= 0 && PlaceKey(anchor.Node) is not null ? (anchor.Node, anchor.Remainder, _vm.Rows[index]) : null;
                if (Math.Abs(target - EffectiveVerticalOffset(sv)) > 0.01)
                {
                    ScrollVertical(sv, target);
                }
            }
            else if (_lostAnchor is { } lost)
            {
                // 「いちばん上の行が何か」からは利用者の操作を推し量らない (列の終わり近くでは、短くなった列で位置が端で切り詰められる。L5)。
                // 捨てるのは: 同じ場所の行が戻って合わせ直したとき・祖先の子が入れ替わったのに戻らなかったとき・祖先が列から消えたとき・
                // 利用者がスクロール / クリック / キーを使ったとき (OnPreviewMouseWheel など)
                var fallbackIndex = _vm.Rows.IndexOf(lost.Fallback);
                if (FlatTree.AnchorFor(_vm.Rows, lost.Node, PlaceKey) is { Same: true } found)
                {
                    _lostAnchor = null;
                    ScrollVertical(sv, FlatTreeScroll.OffsetForAnchor(found.Index, lost.Remainder, RowHeight, anchorSurvived: true));
                }
                else if (fallbackIndex < 0 || splice.Index == fallbackIndex + 1)
                {
                    _lostAnchor = null;
                }
            }
        }
        _anchor = null;
        _splicing = false;
        SyncListSelection();
        if (_focusWasWithin)
        {
            _focusWasWithin = false;
            ScheduleFocusRestore();
        }
    }

    // ---- キーボードのフォーカスを戻す (Task 4 のレビュー R1) ----

    /// <summary>列を直している最中 (Splicing から Spliced まで)。</summary>
    private bool _splicing;

    /// <summary>列を直す前に、ツリーの中にキーボードのフォーカスがあった。</summary>
    private bool _focusWasWithin;

    private bool _focusRestoreScheduled;

    /// <summary>キーボードのフォーカスの持ち主の分類。</summary>
    internal enum FocusOwner
    {
        /// <summary>どこにも無い (窓の根。持っていた要素が消えた。直す前にツリーの中で持っていた器が外れたまま持ち主として残っている場合も含む)。</summary>
        Nowhere,

        /// <summary>ツリーの中。</summary>
        Tree,

        /// <summary>ツリーの外のほかの要素 (アドレス欄・一覧など)。</summary>
        Elsewhere,
    }

    /// <summary>
    /// 確認用: キーボードのフォーカスの持ち主 (要素) の差し替え (差し込み口が null = 本物の Keyboard.FocusedElement。差し込み口が null を返す = どこにも無い)。
    /// 分類 (<see cref="FocusOwner"/>) は製品のコードが行う。
    /// </summary>
    internal Func<IInputElement?>? FocusOwnerOverride { get; set; }

    private FocusOwner FocusOwnerNow()
    {
        var focused = FocusOwnerOverride is { } seam ? seam() : Keyboard.FocusedElement;
        return focused switch
        {
            null or Window => FocusOwner.Nowhere,
            DependencyObject d when ReferenceEquals(d, Tree) || Tree.IsAncestorOf(d) => FocusOwner.Tree,
            DependencyObject d when IsDetachedFormerFocus(d) => FocusOwner.Nowhere,
            _ => FocusOwner.Elsewhere,
        };
    }

    /// <summary>
    /// 列を直す前 (と行の高さを変える前) にツリーの中でフォーカスを持っていた要素 (行の器など)。弱い参照で控え、予約したフォーカスを戻す処理が走ったら捨てる。
    /// </summary>
    private WeakReference<DependencyObject>? _formerFocus;

    /// <summary>
    /// ツリーの中にフォーカスがあるか。あれば、その持ち主を <see cref="_formerFocus"/> に控える (列を直す前・行の高さを変える前に呼ぶ)。
    /// 無いときは控えを消さない (先の作り直しで外れた器の控えを、予約が走る前の 2 回目の直しで捨てないため)。
    /// </summary>
    private bool FocusWithinRemember()
    {
        var focused = FocusOwnerOverride is { } seam ? seam() : Keyboard.FocusedElement;
        if (focused is DependencyObject d && (ReferenceEquals(d, Tree) || Tree.IsAncestorOf(d)))
        {
            _formerFocus = new WeakReference<DependencyObject>(d);
            return true;
        }
        return false;
    }

    /// <summary>
    /// 持ち主が、直す前にツリーの中でフォーカスを持っていて、いまは外れている (見た目の木につながっていない) 要素か (Task 4 の 3 回目のレビュー P1)。
    /// 作り直し (Reset) のあと、予約が走る時点では Keyboard.FocusedElement がまだ外れた古い器を指していることがある。それは利用者がほかへ移したのではないので、
    /// 「どこにも無い」と同じに扱って戻す。生きている別の要素 (アドレス欄など) は今までどおり「ほか」。
    /// </summary>
    private bool IsDetachedFormerFocus(DependencyObject d) =>
        _formerFocus is { } weak && weak.TryGetTarget(out var former) && ReferenceEquals(former, d)
        && (d is not System.Windows.Media.Visual v || PresentationSource.FromVisual(v) is null);

    /// <summary>
    /// 列を直す前にツリーの中にフォーカスがあったなら、配置のあと (Loaded) に、フォーカスを失っていれば選択中の行へ戻す。
    /// 作り直しの知らせ (51 行以上の出し入れ・「詰める」の切り替え) では一覧が器を全部作り直し、フォーカスのあった器が消えて、WPF はフォーカスを窓へ戻す。
    /// 祖先を閉じてフォーカスのあった行が抜けたときも同じ (選択は閉じた節へ移っている。前の TreeView も閉じた節へフォーカスを移した)。
    /// フォーカスがツリーの外にあったときは取りにいかない (呼ばれない)。
    /// </summary>
    private void ScheduleFocusRestore()
    {
        if (_focusRestoreScheduled)
        {
            return;
        }
        _focusRestoreScheduled = true;
        Dispatcher.BeginInvoke(() =>
        {
            _focusRestoreScheduled = false;
            // 走る直前にもう一度確かめる (Task 4 の 2 回目のレビュー L4): ツリーが見えている・マウスのボタンが押されていない (スクロールバーをつかんでいない)・
            // フォーカスが「どこにも無い」(直す前にツリーの中で持っていた、いまは外れた器のままを含む。3 回目のレビュー P1) か、ツリーの中でも行の器が外れた。
            // 生きているほかの要素が持っているなら、利用者か別の処理が移したので取り返さない
            var owner = FocusOwnerNow();
            _formerFocus = null;
            if (!IsVisible || PressedNow())
            {
                return;
            }
            if (owner == FocusOwner.Elsewhere || (owner == FocusOwner.Tree && !FocusLost()))
            {
                return;
            }
            FocusSelectedRowInPlace();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>マウスのボタンが押されているか、何かがマウスをつかんでいる (スクロールバーのつまみなど)。</summary>
    private bool PressedNow() =>
        MouseButtonsPressedOverride?.Invoke()
        ?? (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed
            || Mouse.MiddleButton == MouseButtonState.Pressed || Mouse.Captured is not null);

    /// <summary>
    /// 選択中の行がいま表示域の中にあれば、その器へフォーカスを移す。無ければスクロールしてまで戻さず、一覧そのものへフォーカスを置く
    /// (次のキーはツリーが受け、キーの処理が選択中の行から動いて見える位置へ出す)。選択が列に無ければ一覧そのものへ。
    /// </summary>
    private void FocusSelectedRowInPlace()
    {
        if (_vm?.SelectedRow is { } selected && ScrollerOf() is { } sv && _vm.Rows.IndexOf(selected) is var index && index >= 0)
        {
            var top = index * RowHeight;
            var offset = EffectiveVerticalOffset(sv);
            if (top >= offset - 0.5 && top + RowHeight <= offset + sv.ViewportHeight + 0.5
                && Tree.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row)
            {
                FocusRow(row);
                return;
            }
        }
        if (FocusListOverride is { } seam)
        {
            seam();
        }
        else
        {
            Tree.Focus();
        }
    }

    /// <summary>
    /// フォーカスを失ったか: 最後にフォーカスを移した行の器が一覧から外れた (作り直された・行が抜けた) か、本物のフォーカスがツリーの外へ出た
    /// (ハーネスでは本物のフォーカスを使わないので、器が外れたかだけを見る)。
    /// </summary>
    private bool FocusLost()
    {
        var detached = _lastFocusedRow is not { } row
            || !ReferenceEquals(Tree.ItemContainerGenerator.ContainerFromItem(row.DataContext), row);
        return FocusOwnerOverride is null ? detached || !Tree.IsKeyboardFocusWithin : detached;
    }

    /// <summary>確認用: 頼んだがまだ配置で効いていない縦の位置を含めた、今の縦の位置。</summary>
    internal double VerticalOffsetForHarness => ScrollerOf() is { } sv ? EffectiveVerticalOffset(sv) : 0;

    // ---- 見える位置合わせ (行の BringIntoView) ----

    /// <summary>
    /// 行の見える位置合わせ (RequestBringIntoView。ItemContainerStyle の EventSetter で行の器が受ける = ScrollViewer より先)。
    /// <list type="bullet">
    /// <item>マウスでの選択 (押した行にフォーカスが移ると WPF が行の BringIntoView を呼ぶ) によるものは、止めて「今見えている横の範囲 × 行の高さ」の矩形で出し直す:
    /// ScrollViewer は縦だけを合わせ、横は動かない。</item>
    /// <item>それ以外 (キーボードの選択・フォーカス) の行そのものへの要求は、行のアイコンと名前 (Content) の BringIntoView に言い換える
    /// (前の TreeViewItem が見出しの中身に言い換えていたのと同じ。縦横とも、アイコンと名前が見える所まで最小の移動)。</item>
    /// </list>
    /// </summary>
    private void OnItemRequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_reraising || sender is not ListBoxItem item || !ReferenceEquals(e.TargetObject, item)
            || ItemsHost() is not { } host || ScrollerOf() is not { } sv || !host.IsAncestorOf(item))
        {
            return;
        }
        e.Handled = true;
        _reraising = true;
        try
        {
            if (PointerHeld)
            {
                // 縦は行の帯 (行の器の高さ)。横は今の表示域そのもの (行の器の座標): 見える範囲の中なので、横へ動かす必要が無い
                var left = host.TransformToDescendant(item).Transform(new Point(0, 0)).X;
                item.BringIntoView(new Rect(left + 1, 0, Math.Max(1, sv.ViewportWidth - 2), Math.Max(1, item.ActualHeight)));
            }
            else if (item.Template?.FindName("Content", item) is FrameworkElement content)
            {
                content.BringIntoView();
            }
            else
            {
                item.BringIntoView(new Rect(item.RenderSize));
            }
        }
        finally
        {
            _reraising = false;
        }
    }

    /// <summary>ツリーの ScrollViewer (ListBox のテンプレートの中。テーマの切り替えでテンプレートが作り直されたら引き直す)。</summary>
    private ScrollViewer? ScrollerOf()
    {
        if (_scroller is null || !Tree.IsAncestorOf(_scroller))
        {
            _scroller = FindDescendant<ScrollViewer>(Tree);
        }
        return _scroller;
    }

    private ScrollViewer? _scroller;

    /// <summary>確認用: ツリーの ScrollViewer。</summary>
    internal ScrollViewer? Scroller => ScrollerOf();

    /// <summary>行を並べるパネル (表示域の原点。IScrollInfo)。</summary>
    private VirtualizingStackPanel? ItemsHost()
    {
        if (_host is null || !Tree.IsAncestorOf(_host))
        {
            _host = FindDescendant<VirtualizingStackPanel>(Tree);
        }
        return _host;
    }

    private VirtualizingStackPanel? _host;

    /// <summary>確認用: 行をマウスで押したときと同じ扱いで、その行の BringIntoView を呼ぶ (本物のフォーカスは動かさない)。</summary>
    internal void BringIntoViewAsPointer(ListBoxItem item)
    {
        var saved = MouseButtonsPressedOverride;
        // 本物のマウスは押していないので、押している間と同じ答えを返させる
        MouseButtonsPressedOverride = () => true;
        _pointerDown = true;
        try
        {
            item.BringIntoView();
        }
        finally
        {
            _pointerDown = false;
            MouseButtonsPressedOverride = saved;
        }
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var d = queue.Dequeue();
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
                if (c is T hit)
                {
                    return hit;
                }
                queue.Enqueue(c);
            }
        }
        return null;
    }

    /// <summary>項目の行の器 (仮想化で器がまだ無ければ null。器は作らない)。</summary>
    public ListBoxItem? ContainerFor(TreeNodeViewModel node) => Tree.ItemContainerGenerator.ContainerFromItem(node) as ListBoxItem;

    // ---- マウス ----

    private void OnPreviewLeftUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || e.OriginalSource is not DependencyObject source || IsOnExpander(source))
        {
            return;
        }
        if (NodeAt(source) is { } node)
        {
            NoteClicked(node);
            _vm.Open(node);
        }
    }

    /// <summary>クリックで開く項目に印を付ける (この移動の追従 = 同じ項目では横の位置を動かさない。<see cref="OnNodeSynced"/>)。</summary>
    private void NoteClicked(TreeNodeViewModel node)
    {
        _clickedNode = node;
        // 印はそのクリックの移動で起きる追従 (Open の中で同期的に、または同じ入力の処理の続きで来る) だけに効かせる。
        // 追従が切ってある・移動しなかったなどで追従が来なければ、次のアイドルで消す (あとで同じ項目へ追従したときに横の位置合わせを止めない)
        Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(_clickedNode, node))
            {
                _clickedNode = null;
            }
        }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>確認用: クリックで開いたときと同じ印を付ける (移動はしない)。</summary>
    internal void NoteClickedForHarness(TreeNodeViewModel node) => NoteClicked(node);

    /// <summary>確認用: クリックの印が付いている項目。</summary>
    internal TreeNodeViewModel? ClickedNode => _clickedNode;

    /// <summary>確認用: ツリーの中でマウスのボタンを押した (離すのはツリーの外 = PreviewMouseUp が来ない) ときと同じ印を立てる。</summary>
    internal void PressPointerForHarness() => _pointerDown = true;

    /// <summary>確認用: マウスのボタンが押されているかの答えの差し替え (null = 本物の Mouse の状態)。</summary>
    internal Func<bool>? MouseButtonsPressedOverride { get; set; }

    /// <summary>確認用: マウスを押している扱いか (見える位置合わせを縦だけにするか)。</summary>
    internal bool IsPointerHeld => PointerHeld;

    /// <summary>
    /// マウスを押している扱いか。ツリーで押してツリーの外で離すと PreviewMouseUp が来ないので、見るときにボタンの状態も確かめ、
    /// どのボタンも離れていれば印を倒す (キャプチャを失ったときにも倒す: <see cref="OnTreeLostMouseCapture"/>)。
    /// </summary>
    private bool PointerHeld
    {
        get
        {
            if (!_pointerDown)
            {
                return false;
            }
            var pressed = MouseButtonsPressedOverride?.Invoke()
                ?? (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed || Mouse.MiddleButton == MouseButtonState.Pressed);
            if (!pressed)
            {
                _pointerDown = false;
            }
            return pressed;
        }
    }

    /// <summary>ツリーの中の要素 (スクロールバーのつまみなど) がマウスのキャプチャを失った: 押している扱いを倒す。</summary>
    private void OnTreeLostMouseCapture(object sender, MouseEventArgs e) => _pointerDown = false;

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e) => _pointerDown = false;

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 押した行へフォーカスが移ると WPF は行の BringIntoView を呼ぶ: 横の位置は保つ (OnItemRequestBringIntoView)
        _pointerDown = true;
        // 利用者がツリーを操作した (行・スクロールバー): 「更新」の前に上端にあった行へ戻す控えは捨てる (L5)
        _lostAnchor = null;
        if (_vm is null || e.OriginalSource is not DependencyObject source || NodeAt(source) is not { } node)
        {
            return;
        }
        switch (e.ChangedButton)
        {
            case MouseButton.Middle when node.IsNavigable:
                e.Handled = true;
                _vm.OpenInNewTab(node, activate: false);
                break;
            case MouseButton.Left when !IsOnExpander(source) && ContainerFor(node) is { } row:
                // 一覧 (ListBox) の押下の扱い (選択・キャプチャ・ドラッグでの選択) は使わない: 前の TreeViewItem と同じ扱いにする
                e.Handled = true;
                PressRow(row, node, e.ClickCount);
                break;
            case MouseButton.Right:
                // 前の TreeView は右クリックで選択を動かさない (ListBox の右クリックの選択を止める)。メニューは離したとき (OnPreviewRightUp)
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// 行を左ボタンで押した (前の TreeViewItem.OnMouseLeftButtonDown と同じ): 行にフォーカスを移して選び、2 回目の押下 (ダブルクリック) なら開閉する。
    /// 移動はボタンを離したとき (<see cref="OnPreviewLeftUp"/>)。
    /// </summary>
    private void PressRow(ListBoxItem row, TreeNodeViewModel node, int clickCount)
    {
        SelectByUser(node);
        FocusRow(row);
        if (clickCount % 2 == 0)
        {
            node.IsExpanded = !node.IsExpanded;
        }
    }

    /// <summary>確認用: 行を左ボタンで押したときと同じ処理 (<paramref name="clickCount"/> = 2 でダブルクリック)。フォーカスは <see cref="FocusRowOverride"/> へ。</summary>
    internal void PressRowForHarness(ListBoxItem row, TreeNodeViewModel node, int clickCount) => PressRow(row, node, clickCount);

    private void OnPreviewRightUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || e.OriginalSource is not DependencyObject source || NodeAt(source) is not { } node)
        {
            return;
        }
        if (node.Kind is TreeNodeKind.More or TreeNodeKind.Dummy)
        {
            return;
        }
        e.Handled = true;
        BuildMenu(_vm, node).IsOpen = true;
    }

    /// <summary>項目の右クリックのメニュー (phase 1 は WPF のメニュー。シェルのメニューは出さない)。</summary>
    public ContextMenu BuildMenu(TreeViewModel vm, TreeNodeViewModel node)
    {
        var menu = new ContextMenu { PlacementTarget = Tree, Placement = PlacementMode.MousePoint };
        MenuItem Item(string header, bool enabled, Action run)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
            return mi;
        }
        Item("新しいタブで開く", node.IsNavigable, () => vm.OpenInNewTab(node, activate: true));
        Item("エクスプローラーで開く", node.IsNavigable, () => vm.OpenInExplorer(node));
        // 右クリックした行のフォルダーの中に作る (名前の欄は重ね層、その行の下。0.2.4 K02)。作れない行 (PC・切断中など) では無効
        Item("新しいフォルダー…", vm.CanCreateFolderIn(node), () => ShowNewFolder(node));
        Item("更新", node.Kind != TreeNodeKind.Favorite, () => vm.Refresh(node));
        menu.Items.Add(new Separator());
        var follow = Item("アクティブなタブに追従", true, () => vm.FollowActiveTab = !vm.FollowActiveTab);
        follow.IsCheckable = false;
        follow.IsChecked = vm.FollowActiveTab;
        return menu;
    }

    // ---- 「新しいフォルダー…」(0.2.4 設計 5.2、K02) ----

    /// <summary>名前の欄の中身 (XAML で組んだもの)。開いている間だけ窓の重ね層の子にし、DataContext (<see cref="TreeNewFolderViewModel"/>) もその間だけ入れる。</summary>
    private readonly FrameworkElement _newFolderContent;

    private TreeNewFolderViewModel? _newFolder;

    /// <summary>今開いている名前の欄の ViewModel (確認用。閉じていれば null)。</summary>
    internal TreeNewFolderViewModel? NewFolder => _newFolder;

    /// <summary>名前の欄の中身 (確認用)。</summary>
    internal FrameworkElement NewFolderContent => _newFolderContent;

    /// <summary>名前の欄の入力 (確認用)。</summary>
    internal TextBox NewFolderNameInput => TreeNewFolderNameBox;

    /// <summary>
    /// 右クリックした行 <paramref name="node"/> のフォルダーに作る名前の欄を、その行の器の下 (左端をそろえ、すき間 0) に窓の重ね層で出す
    /// (アドレスの行の「＋」と同じ出し方)。名前は「新しいフォルダー」で全体を選び、フォーカスは重ね層の確かめのあとに名前の欄へ
    /// (<see cref="FocusSeam"/> を通す)。作れない行・器が無い・窓に重ね層が無いときは出さない。
    /// </summary>
    internal void ShowNewFolder(TreeNodeViewModel node)
    {
        if (_vm is not { } vm || !vm.CanCreateFolderIn(node) || ContainerFor(node) is not { } row || OverlayHost.Find(this) is not { } host)
        {
            return;
        }
        _newFolder?.Close();
        var item = new TreeNewFolderViewModel(vm, node);
        item.Closed += OnNewFolderClosed;
        _newFolder = item;
        _newFolderContent.DataContext = item;
        host.Show(_newFolderContent, row, TndFinder.Core.Layout.OverlayAlign.BottomLeft, 0, OnNewFolderOverlayClosed);
        if (!ReferenceEquals(_newFolder, item) || !host.IsShowing(_newFolderContent))
        {
            // 出したその場で閉じた (行の器が見えていない)
            return;
        }
        host.FocusContent(_newFolderContent, () =>
        {
            if (!ReferenceEquals(_newFolder, item) || !item.IsOpen)
            {
                return;
            }
            if (!FocusSeam.Redirect("tree-new-folder-name", TreeNewFolderNameBox))
            {
                TreeNewFolderNameBox.Focus();
                Keyboard.Focus(TreeNewFolderNameBox);
            }
            TreeNewFolderNameBox.Select(0, Math.Min(item.SelectionLength, TreeNewFolderNameBox.Text.Length));
        }, DispatcherPriority.Input);
    }

    /// <summary>ViewModel が閉じた (どの経路でも): 重ね層から外す (重ね層の知らせ <see cref="OnNewFolderOverlayClosed"/> が中身の DataContext を外す)。</summary>
    private void OnNewFolderClosed(object? sender, EventArgs e)
    {
        if (sender is not TreeNewFolderViewModel item)
        {
            return;
        }
        item.Closed -= OnNewFolderClosed;
        if (ReferenceEquals(_newFolder, item))
        {
            _newFolder = null;
            OverlayHost.Find(this)?.Close(_newFolderContent);
            _newFolderContent.ClearValue(DataContextProperty);
        }
    }

    /// <summary>
    /// 重ね層が欄を閉じた (どの理由でも)。中身の DataContext を外し、ViewModel がまだ開いていれば閉じる。利用者が窓の中で閉じた (外側の押下など) なら、
    /// ツリーへフォーカスを戻す (形は <see cref="OverlayHost.ReturnFocus"/> が理由から決める。持ち主・差し替え・基準が消えた、では戻さない)。
    /// </summary>
    private void OnNewFolderOverlayClosed(TndFinder.Core.Layout.OverlayCloseReason reason)
    {
        _newFolderContent.ClearValue(DataContextProperty);
        _newFolder?.Close();
        ReturnFocusAfterNewFolder(reason);
    }

    /// <summary>
    /// 欄を閉じたあと、ツリーへフォーカスを戻すよう頼む (<paramref name="reason"/> が null = 持ち主の経路: Esc・キャンセル・確定)。
    /// 戻し方と確かめは重ね層が決める (このツリーが見えている・フォーカスがよそへ移っていない・マウスのボタンが離れている。窓が非アクティブなら論理フォーカスだけ)。
    /// </summary>
    private void ReturnFocusAfterNewFolder(TndFinder.Core.Layout.OverlayCloseReason? reason)
    {
        OverlayHost.Find(this)?.ReturnFocus(this, _newFolderContent, reason, FocusTreeAfterNewFolder, FocusTreeLogicalAfterNewFolder);
    }

    /// <summary>ツリーへ戻す (選択中の行が見えていればその行、見えていなければ一覧そのもの。<see cref="FocusSeam"/> を通す)。</summary>
    private void FocusTreeAfterNewFolder()
    {
        if (!FocusSeam.Redirect("tree-after-new-folder", Tree))
        {
            FocusSelectedRowInPlace();
        }
    }

    /// <summary>窓が非アクティブ: 窓の論理フォーカスだけをツリーへ (本物のフォーカスは取らない)。</summary>
    private void FocusTreeLogicalAfterNewFolder()
    {
        if (!FocusSeam.Redirect("tree-after-new-folder-logical", Tree))
        {
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(Tree), Tree);
        }
    }

    internal void OnNewFolderPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 名前の欄の編集のメニュー (Shift+F10 など) の中のキーは、メニューに任せる (「＋」と同じ)
        if (_newFolder is not { } item || OverlayHost.IsInContextMenu(e.OriginalSource))
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                CommitNewFolder(item);
                break;
            case Key.Escape:
                e.Handled = true;
                CancelNewFolder(item);
                break;
        }
    }

    private void OnNewFolderOkClick(object sender, RoutedEventArgs e)
    {
        if (_newFolder is { } item)
        {
            CommitNewFolder(item);
        }
    }

    private void OnNewFolderCancelClick(object sender, RoutedEventArgs e)
    {
        if (_newFolder is { } item)
        {
            CancelNewFolder(item);
        }
    }

    /// <summary>Enter と「OK」。確定で閉じたら (作れた・シェルで取りやめた) ツリーへフォーカスを戻す。</summary>
    private void CommitNewFolder(TreeNewFolderViewModel item) => _ = CommitNewFolderAsync(item);

    private async Task CommitNewFolderAsync(TreeNewFolderViewModel item)
    {
        await item.CommitAsync().ConfigureAwait(true);
        if (item.Finished)
        {
            ReturnFocusAfterNewFolder(null);
        }
    }

    /// <summary>Esc と「キャンセル」。閉じてツリーへフォーカスを戻す。</summary>
    private void CancelNewFolder(TreeNewFolderViewModel item)
    {
        item.Close();
        ReturnFocusAfterNewFolder(null);
    }

    private void OnNewFolderLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // 欄の中、または名前の欄の編集のメニュー (貼り付けなど) へ移ったのでなければ閉じる (「＋」と同じ判定)
        if (e.NewFocus is DependencyObject d && OverlayHost.IsOwnedByContent(d, _newFolderContent))
        {
            return;
        }
        _newFolder?.Close();
    }

    // ---- キー ----

    /// <summary>確認用: 修飾キーの状態の差し替え (null = 本物の Keyboard.Modifiers)。</summary>
    internal Func<ModifierKeys>? ModifiersOverride { get; set; }

    /// <summary>
    /// 確認用: 行へのフォーカスの差し替え (null = 本物の <c>Focus()</c>)。ハーネスは本物のフォーカスを使わず、ここで「頼まれた行」を控える。
    /// </summary>
    internal Action<ListBoxItem>? FocusRowOverride { get; set; }

    /// <summary>確認用: 一覧そのものへのフォーカスの差し替え (null = 本物の <c>Focus()</c>)。</summary>
    internal Action? FocusListOverride { get; set; }

    /// <summary>最後にフォーカスを移した (頼んだ) 行の器。列の作り直しでこの器が外れたら、フォーカスを失ったとみなす。</summary>
    private ListBoxItem? _lastFocusedRow;

    private void FocusRow(ListBoxItem row)
    {
        _lastFocusedRow = row;
        if (FocusRowOverride is { } seam)
        {
            seam(row);
        }
        else
        {
            row.Focus();
        }
    }

    /// <summary>ホイールでスクロールした: 「更新」の前に上端にあった行へ戻す控えは捨てる (L5)。</summary>
    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e) => _lostAnchor = null;

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        _pointerDown = false;
        _lostAnchor = null;
        if (_vm is null)
        {
            return;
        }
        var modifiers = ModifiersOverride?.Invoke() ?? Keyboard.Modifiers;
        if (HandleKey(e.Key, modifiers))
        {
            e.Handled = true;
        }
        // Space と修飾つきの Enter は処理済みにしない (前の TreeView も受けなかった。窓のほかの割り当てへ流れる)。
        // 一覧 (ListBox) がこれらのキーで選択を変える処理は、TreeRowList.OnKeyDown で止める (L7)
    }

    /// <summary>キーの処理 (前の TreeView / TreeViewItem が受けていたキー)。受けたら true。</summary>
    private bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var vm = _vm!;
        var rows = vm.Rows;
        var selected = vm.SelectedRow;
        var index = selected is null ? -1 : rows.IndexOf(selected);
        var ctrl = (modifiers & ModifierKeys.Control) != 0;
        switch (key)
        {
            case Key.Enter when modifiers == ModifierKeys.None && vm.Selected is { } node:
                vm.Open(node);
                return true;
            case Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown when ctrl:
                return ScrollByKey(key);
            case Key.Add:
                if (selected is { HasChildren: true, IsExpanded: false })
                {
                    selected.IsExpanded = true;
                    return true;
                }
                return false;
            case Key.Subtract:
                if (selected is { HasChildren: true, IsExpanded: true })
                {
                    selected.IsExpanded = false;
                    return true;
                }
                return false;
            case Key.Multiply when !ctrl:
                // 前の TreeView と同じく、Ctrl を押しているときは開かない (Task 4 のレビュー C7)
                if (selected is not null)
                {
                    vm.ExpandSubtree(selected);
                    return true;
                }
                return false;
            case Key.Tab when (modifiers & ModifierKeys.Shift) != 0 && Tree.IsKeyboardFocusWithin:
                return Tree.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
        }
        if (ctrl || key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown))
        {
            return false;
        }
        // ここからの移動のキーは、動けない (端の行、根で ←) ときも受ける: 一覧 (ListBox) の矢印の扱い (← → で横にスクロールする) を使わない
        switch (key)
        {
            case Key.Up:
            case Key.Down:
                MoveTo(index < 0 ? 0 : key == Key.Down ? index + 1 : index - 1);
                break;
            case Key.Home:
                MoveTo(0);
                break;
            case Key.End:
                MoveTo(rows.Count - 1);
                break;
            case Key.PageUp:
            case Key.PageDown:
                if (ScrollerOf() is { } sv)
                {
                    MoveTo(FlatTreeScroll.PageTarget(index, rows.Count, EffectiveVerticalOffset(sv), RowHeight, sv.ViewportHeight, down: key == Key.PageDown));
                }
                break;
            case Key.Left when selected is not null && index >= 0:
                if (selected is { HasChildren: true, IsExpanded: true })
                {
                    selected.IsExpanded = false;
                }
                else
                {
                    MoveTo(FlatTree.ParentIndex(rows, index));
                }
                break;
            case Key.Right when selected is { HasChildren: true } && index >= 0:
                if (!selected.IsExpanded)
                {
                    selected.IsExpanded = true;
                }
                else
                {
                    MoveTo(FlatTree.FirstChildIndex(rows, index));
                }
                break;
        }
        return true;
    }

    /// <summary>
    /// キーで行 <paramref name="index"/> へ選択を移す (前の TreeViewItem と同じく、フォーカスも移す)。範囲の外なら何もしない (false)。
    /// 見える位置合わせは前の TreeView と同じ: その行のアイコンと名前が見える所まで、縦横に最小の移動 (<see cref="BringRowIntoView"/>)。
    /// </summary>
    private bool MoveTo(int index)
    {
        var rows = _vm!.Rows;
        if (index < 0 || index >= rows.Count)
        {
            return false;
        }
        SelectByUser(rows[index]);
        BringRowIntoView(index);
        return true;
    }

    /// <summary>
    /// キーで選んだ行を見える位置へ出してフォーカスを移す: 器が無ければ (仮想化) 先に縦の位置を計算して動かし、配置してから器を引く。
    /// 器のアイコンと名前の BringIntoView (縦横とも最小の移動) のあとにフォーカス (本物の Focus は、ハーネスでは差し替え)。
    /// </summary>
    private void BringRowIntoView(int index)
    {
        if (ScrollerOf() is not { } sv)
        {
            return;
        }
        var current = EffectiveVerticalOffset(sv);
        var target = FlatTreeScroll.VerticalOffsetFor(index, RowHeight, sv.ViewportHeight, current);
        var row = Tree.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
        if (row is null || Math.Abs(target - current) > 0.01)
        {
            ScrollVertical(sv, target);
            // 前の ListBox / TreeView のキーの移動と同じく、その場で配置して器を作らせる (平らな一覧なので 1 回の配置で収まる)
            Tree.UpdateLayout();
            row = Tree.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
        }
        if (row is null)
        {
            return;
        }
        if (row.Template?.FindName("Content", row) is FrameworkElement content)
        {
            content.BringIntoView();
        }
        FocusRow(row);
    }

    /// <summary>Ctrl + 矢印 / Home / End / PageUp / PageDown: 選択を動かさずにスクロールする (前の TreeView の HandleScrollKeys と同じ)。</summary>
    private bool ScrollByKey(Key key)
    {
        if (ScrollerOf() is not { } sv)
        {
            return false;
        }
        _pendingVertical = null;
        switch (key)
        {
            case Key.Up: sv.LineUp(); break;
            case Key.Down: sv.LineDown(); break;
            case Key.Left: sv.LineLeft(); break;
            case Key.Right: sv.LineRight(); break;
            case Key.Home: sv.ScrollToTop(); break;
            case Key.End: sv.ScrollToBottom(); break;
            case Key.PageUp:
                if (sv.ExtentHeight > sv.ViewportHeight)
                {
                    sv.PageUp();
                }
                else
                {
                    sv.PageLeft();
                }
                break;
            case Key.PageDown:
                if (sv.ExtentHeight > sv.ViewportHeight)
                {
                    sv.PageDown();
                }
                else
                {
                    sv.PageRight();
                }
                break;
        }
        return true;
    }

    /// <summary>確認用: キーを押したときと同じ処理 (修飾キーは <see cref="ModifiersOverride"/>、フォーカスは <see cref="FocusRowOverride"/>)。受けたら true。</summary>
    internal bool PressKeyForHarness(Key key) => HandleKey(key, ModifiersOverride?.Invoke() ?? ModifierKeys.None);

    /// <summary>点の下の項目 (行の器 = ListBoxItem の項目)。</summary>
    internal static TreeNodeViewModel? NodeAt(DependencyObject source)
    {
        for (var d = source; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (d is ListBoxItem { DataContext: TreeNodeViewModel node })
            {
                return node;
            }
            if (d is ListBox)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>展開の印 (行のテンプレートの ToggleButton) の上か。</summary>
    private static bool IsOnExpander(DependencyObject source)
    {
        for (var d = source; d is not null; d = VisualTreeUtil.ParentOf(d))
        {
            if (d is ToggleButton)
            {
                return true;
            }
            if (d is ListBoxItem or ListBox)
            {
                return false;
            }
        }
        return false;
    }
}
