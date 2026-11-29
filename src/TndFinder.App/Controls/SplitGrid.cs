using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TndFinder.Core.Layout;
using TndFinder.Core.Logging;

namespace TndFinder.App.Controls;

/// <summary>
/// ペインを <see cref="SplitGridMath.Cells"/> の矩形に並べるパネル。
/// <see cref="ItemsSource"/> の各要素を <see cref="ItemTemplate"/> で表示する。表示 (ContentPresenter → PaneView) は「組」= ItemsSource のインスタンス
/// (1 つの親タブのペインの並び) ごとに、最近見せた <see cref="MaxSets"/> 組まで残す (feedback-2 H02、設計書 2026-11-12-group-view-cache-design.md 3.1・3.2)。
/// 残っている組へ切り替えるときは、前の組を Collapsed にして、その組を Visible にするだけ (中身はつなぎ替えない)。残っていない組へは、
/// 上限に届くまでは新しく作り、届いたらいちばん長く見せていない組の表示の Content を差し替える (つなぎ替え)。どれをするかは
/// <see cref="ViewSetPlanner"/> が決め、このパネルは結果を当てはめるだけ。<see cref="MaxSets"/> が 1 なら、生きている親タブの間の切り替えは
/// 1 組を位置ごとにつなぎ替える (親タブの表示を 1 組だけ使い回す)。ただし上限 1 でも 0.2.0 と同じ動きではない: 1 つの親タブの中でペインの並びが
/// 変わったときは、表示が要素について行く (要素で突き合わせる)。見えている親タブを消したとき・作業場の置き換えでは、消えたペインの表示を外して
/// 作り直す (つなぎ替えない)。一覧の列の使い回し・隠れたときの後始末 (中の View の変更) も上限に依らない。
/// <see cref="LiveItems"/> (全部の親タブの生きているペイン) に無い要素の表示は外す (ペインを閉じた・親タブを消した・作業場の置き換え)。
/// 見えている組の表示だけを、その組の位置 (スロット) の順にセルへ測り・並べる。隠れた組の表示は子に残したまま測らない・並べない。
/// 分割線ごとに <see cref="Thumb"/> を重ねる。ドラッグ中はその場で並べ直し (アニメーションなし)、
/// 動くたびに <see cref="LayoutChanged"/> で新しい比率を通知する。
/// ペインは分割線の太さの半分ずつ内側に寄せるので、つかみ領域がペインの中身 (スクロールバーなど) に重ならない。
/// <see cref="Spotlight"/> (0.5.0) の間は、見えている組のうち <see cref="ActiveItem"/> の表示 1 つだけを全面に並べ、ほかを Collapsed にする
/// (畳むのは Visibility だけ。組の計画・表示の作成・付け替えは変えない。分割線のつかみは大きさ 0 で並べる)。
/// </summary>
public sealed class SplitGrid : Panel
{
    /// <summary>
    /// 分割線のつかみ領域の太さ = ペインどうしの間 (ペイン自身は余白を持たない)。ui-refresh Task 5 (設計 5.5「ペインの間隔 8」): カードの外の輪
    /// (非アクティブでは Base で見えない。100 % と 125 % で 1 デバイス px) が両側にあるので、見える枠 (Stroke) の間は 6 + 1 + 1 = 8。
    /// </summary>
    public const double SplitterThickness = 6;

    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
        nameof(Layout), typeof(PaneLayout), typeof(SplitGrid),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, OnLayoutPropertyChanged));

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(IEnumerable), typeof(SplitGrid),
        new FrameworkPropertyMetadata(null, OnItemsSourceChanged));

    public static readonly DependencyProperty ItemTemplateProperty = DependencyProperty.Register(
        nameof(ItemTemplate), typeof(DataTemplate), typeof(SplitGrid),
        new FrameworkPropertyMetadata(null, OnItemTemplateChanged));

    /// <summary>
    /// 生きている要素の全体 (全部の親タブのペインの ViewModel。MainViewModel.LivePanes に束縛)。ここに無い要素の表示は外す。
    /// null は「持っている表示の要素はどれも生きている」。
    /// </summary>
    public static readonly DependencyProperty LiveItemsProperty = DependencyProperty.Register(
        nameof(LiveItems), typeof(IEnumerable), typeof(SplitGrid),
        new FrameworkPropertyMetadata(null, OnLiveItemsChanged));

    /// <summary>表示を残す組 (親タブ) の数の上限 (1 以上。起動時に設定 tabs.keptGroups から 1 回入れる。動いている間は変えない)。</summary>
    public static readonly DependencyProperty MaxSetsProperty = DependencyProperty.Register(
        nameof(MaxSets), typeof(int), typeof(SplitGrid),
        new FrameworkPropertyMetadata(1, null, (_, v) => Math.Max(1, (int)v)));

    /// <summary>スポットライト (0.5.0): 見えている組のうち、<see cref="ActiveItem"/> の表示だけを全面に出す (ほかは Collapsed。Layout には触らない)。</summary>
    public static readonly DependencyProperty SpotlightProperty = DependencyProperty.Register(
        nameof(Spotlight), typeof(bool), typeof(SplitGrid),
        new FrameworkPropertyMetadata(false, OnShownInputChanged));

    /// <summary>見えている組の要素のうち、アクティブな物 (スポットライトで見せる物。組に無ければ位置 0)。</summary>
    public static readonly DependencyProperty ActiveItemProperty = DependencyProperty.Register(
        nameof(ActiveItem), typeof(object), typeof(SplitGrid),
        new FrameworkPropertyMetadata(null, OnShownInputChanged));

    /// <summary>持っている組 (最後に見せた順。先頭がいま見えている組。ItemsSource が null の間は全部隠している)。</summary>
    private IReadOnlyList<ViewSet> _sets = Array.Empty<ViewSet>();

    /// <summary>表示の番号 (<see cref="ViewSlot.Handle"/>、このパネルが振る) から ContentPresenter へ。</summary>
    private readonly Dictionary<int, ContentPresenter> _views = new();
    private int _nextHandle;

    /// <summary>見えている組の表示 (位置の順。i 番目をセル i に並べる)。ItemsSource が null の間は空。</summary>
    private List<ContentPresenter> _shown = new();
    private readonly List<Thumb> _thumbs = new();
    private SplitKind? _thumbKind;
    private double[]? _dragRatios;
    private double _grabOffset;

    public SplitGrid()
    {
        ClipToBounds = true;
    }

    /// <summary>オートメーション ピアの子の控えを作り直した回数 (確認用)。</summary>
    internal int PeerRefreshes { get; private set; }

    /// <summary>最後の作り直しにかかった時間と、作り直したピアの持ち主 (確認用)。</summary>
    internal TimeSpan LastPeerRefreshDuration { get; private set; }

    internal string LastPeerRefreshOwner { get; private set; } = "";

    /// <summary>ドラッグで比率が変わるたびに発生する (Kind は今の Layout と同じ)。</summary>
    public event EventHandler<PaneLayout>? LayoutChanged;

    public PaneLayout? Layout
    {
        get => (PaneLayout?)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public DataTemplate? ItemTemplate
    {
        get => (DataTemplate?)GetValue(ItemTemplateProperty);
        set => SetValue(ItemTemplateProperty, value);
    }

    public IEnumerable? LiveItems
    {
        get => (IEnumerable?)GetValue(LiveItemsProperty);
        set => SetValue(LiveItemsProperty, value);
    }

    public int MaxSets
    {
        get => (int)GetValue(MaxSetsProperty);
        set => SetValue(MaxSetsProperty, value);
    }

    public bool Spotlight
    {
        get => (bool)GetValue(SpotlightProperty);
        set => SetValue(SpotlightProperty, value);
    }

    public object? ActiveItem
    {
        get => GetValue(ActiveItemProperty);
        set => SetValue(ActiveItemProperty, value);
    }

    /// <summary>
    /// スポットライトかアクティブな要素が変わった: 見せる表示を決め直す (<see cref="ApplyShown"/>。表示の作成・付け替え・Content の差し替えはしない)。
    /// ItemsSource が null の間は全部を隠したまま (<see cref="SyncItems"/> の決まり)。
    /// <list type="bullet">
    /// <item>スポットライトを入れたら、進行中の分割線のドラッグを終わらせる (見えないつかみから比率を書かない。設計書 2026-11-27 の 5.3・5.7)。</item>
    /// <item>アクティブな要素だけが替わったとき: スポットライトが切れていれば何もしない (見せる表示は変わらない。測り直しを起こさない)。
    /// 新しい要素が見えている組に無ければ (親タブの切り替えの途中) 当てはめない。あとから来る ItemsSource の当てはめ (<see cref="SyncItems"/>) に任せる
    /// (先に古い組の位置 0 を見せてから畳む、の 2 回の決め直しを作らない)。これは MainWindow.xaml で ActiveItem の束縛が ItemsSource より前に在ることに頼る。</item>
    /// </list>
    /// </summary>
    private static void OnShownInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var grid = (SplitGrid)d;
        if (e.Property == SpotlightProperty && (bool)e.NewValue)
        {
            grid.EndDrag();
        }
        if (e.Property == ActiveItemProperty
            && (!grid.Spotlight || grid._sets.Count == 0 || !grid._sets[0].Slots.Any(s => ReferenceEquals(s.Item, e.NewValue))))
        {
            return;
        }
        if (grid.ItemsSource is not null)
        {
            grid.ApplyShown();
        }
    }

    /// <summary>進行中の分割線のドラッグを取りやめる (つかみの取り込みを放す。DragCompleted が来なくても、ドラッグの比率は捨てる)。</summary>
    private void EndDrag()
    {
        foreach (var thumb in _thumbs.Where(t => t.IsDragging))
        {
            thumb.CancelDrag();
        }
        _dragRatios = null;
    }

    /// <summary><see cref="ApplyShown"/> を走らせた回数 (確認用。見せる表示の決め直しと測り直しの回数)。</summary>
    internal int ApplyShownCount { get; private set; }

    /// <summary>今の並べ方がスポットライトの全面か (入っていて、見せる表示が 1 つ)。</summary>
    private bool SpotlightFills => Spotlight && _shown.Count == 1;

    private SplitKind Kind => Layout?.Kind ?? SplitKind.Single;

    private double[] CurrentRatios => _dragRatios ?? Layout?.Ratios ?? Array.Empty<double>();

    // ---- 要素 ----

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var grid = (SplitGrid)d;
        if (e.OldValue is INotifyCollectionChanged oldIncc)
        {
            oldIncc.CollectionChanged -= grid.OnItemsCollectionChanged;
        }
        if (e.NewValue is INotifyCollectionChanged newIncc)
        {
            newIncc.CollectionChanged += grid.OnItemsCollectionChanged;
        }
        grid.SyncItems();
    }

    private static void OnItemTemplateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var grid = (SplitGrid)d;
        foreach (var p in grid._views.Values)
        {
            p.ContentTemplate = (DataTemplate?)e.NewValue;
        }
    }

    private static void OnLiveItemsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((SplitGrid)d).SyncItems();

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncItems();

    /// <summary>
    /// ItemsSource (切り替え先の組) と LiveItems に合わせて表示を当てはめる。ItemsSource が替わったとき・その中身が変わったとき・LiveItems が替わったときに呼ぶ
    /// MainViewModel.Sync の中で ItemsSource と LiveItems のどちらが先に変わっても、表示 (どのペインがどのセルに見えるか) は同じになる
    /// (判定は切り替え先の要素を生きているとみなす)。ただし表示の物の寿命は順に頼っている: 作業場の置き換えで ItemsSource が先に変わると、
    /// 古い組がまだ生きて見えるので、上限に届いていれば古い表示をつなぎ替えに使い、その物が生き残る。だから MainViewModel.SyncCore は
    /// LivePanes (UpdateLivePanes) を ActiveGroup より先に入れる (MainViewModel.cs の SyncCore の「生きているペインは ActiveGroup より先に出す」の行)。
    /// 当てはめの順は <see cref="ViewSetPlanner"/> の決まり: 外す → つなぎ替える (Content の差し替え。中の View は DataContextChanged で
    /// 前の中身の後始末と購読のつなぎ替えをする) → 作る → 先頭の組だけを Visible、ほかの組を全部 Collapsed。
    /// 外すときは先に Content を null にして、中の View に古い ViewModel の購読を外させてから子から外す
    /// (外しただけでは DataContext が残り、見えない View が ViewModel のイベントで動き続ける)。
    /// ItemsSource が null (作業場の置き換えの途中、終了時) の間は全部を隠し、組は持ったまま。その間も LiveItems に無い要素の表示は外す。
    /// </summary>
    private void SyncItems()
    {
        using var scope = UiScope.Enter(UiScopes.SplitApply);
        Recover();
        var source = ItemsSource;
        if (source is null)
        {
            if (LiveItems is { } liveNow)
            {
                try
                {
                    FaultForHarness?.Invoke("prune", liveNow);
                    var pruned = ViewSetPlanner.Prune(_sets, liveNow.Cast<object>());
                    _sets = pruned.Sets;
                    Release(pruned.Releases);
                }
                catch
                {
                    // 組の整理が投げた (修正 T7。F11 の前提の外の入力など): 組を空にして表示を全部外してから上へ出す
                    // (残すと、ItemsSource が null になるたびに同じ例外が出続け、前の表示が見えたまま残る)。次に ItemsSource が来たら 1 組を新しく作る
                    _sets = Array.Empty<ViewSet>();
                    ReleaseAllQuietly();
                    _shown = new List<ContentPresenter>();
                    InvalidateMeasure();
                    throw;
                }
            }
            foreach (var p in _views.Values)
            {
                SetShown(p, false);
            }
            _shown = new List<ContentPresenter>();
            InvalidateMeasure();
            return;
        }

        // 計画の組を先に入れる (作る位置はまだ番号が無いので抜く)。当てはめの途中で例外が出たとき (中の View の DataContextChanged が投げる):
        // - 例外はそのまま上へ出す (ここでは握らない)。
        // - 残してある組を全部捨て、見せる 1 組を新しく作り直す (RebuildAfterFault。Task 5 F10: 前は計画の組をそのまま見せたので、
        //   つなぎ替えで止まると、まだつなぎ替えていない表示が前の親タブのペインを表示したまま新しい親タブの下に出た)。
        //   作り直しでも投げたら全部外して空にする。見せる・隠すは finally で、その時点の _sets (作り直した組・空) に合わせる。
        // - 次の SyncItems の Recover は、ふだんどおり組と表示の対応を合わせ直す (作り直したあとは食い違いが無い)。
        try
        {
            var items = source.Cast<object>().ToList();
            var live = LiveItems?.Cast<object>() ?? _sets.SelectMany(s => s.Slots).Select(s => s.Item).ToList();
            var plan = ViewSetPlanner.Plan(_sets, source, items, live, MaxSets);
            _sets = WithoutPending(plan.Sets);
            Release(plan.Releases);
            foreach (var r in plan.Rebindings)
            {
                if (_views.TryGetValue(r.Handle, out var view))
                {
                    FaultForHarness?.Invoke("rebind", r.Item);
                    view.Content = r.Item;
                }
            }
            _sets = plan.FillCreated(c => Create(c.Item));
        }
        catch
        {
            // 当てはめが途中で止まった (Task 5 F10): 付けかけの表示 (前の親タブのペインを表示したままの物) を使い回さない。残してある組を全部捨て、
            // 見せる 1 組を新しく作り直す。作り直しでも投げたら空にする (誤ったフォルダーを見せない)。元の例外はそのまま上へ出す
            RebuildAfterFault(source);
            throw;
        }
        finally
        {
            ApplyShown();
        }
    }

    /// <summary>
    /// 当てはめの例外のあと (<see cref="SyncItems"/> の catch の中): 表示を全部外し、<paramref name="source"/> の 1 組を新しく作る。ここで出た例外は
    /// 元の例外を消さないように外へ出さず、WARN に書く (作り直しに失敗したら、作りかけも含めて全部外して空の組にする)。
    /// </summary>
    private void RebuildAfterFault(System.Collections.IEnumerable source)
    {
        _sets = Array.Empty<ViewSet>();
        ReleaseAllQuietly();
        try
        {
            var items = source.Cast<object>().ToList();
            var plan = ViewSetPlanner.Plan(Array.Empty<ViewSet>(), source, items, items, MaxSets);
            _sets = plan.FillCreated(c => Create(c.Item));
            Log?.Warn("split", "表示の当てはめが途中で失敗したため、表示を作り直しました");
        }
#pragma warning disable CA1031 // 元の例外を上へ出すため、作り直しの例外は外へ出さない (記録して空にする)
        catch (Exception ex)
        {
            _sets = Array.Empty<ViewSet>();
            ReleaseAllQuietly();
            Log?.Warn("split", $"表示の当てはめと作り直しが失敗したため、表示を空にしました ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
    }

    /// <summary>表示を全部外す。1 つの外しで投げても残りを外す (外しの例外は WARN に書いて外へ出さない)。</summary>
    private void ReleaseAllQuietly()
    {
        foreach (var handle in _views.Keys.ToList())
        {
            try
            {
                Release(new[] { handle });
            }
#pragma warning disable CA1031 // 外しの途中の例外 (中の View の後始末) で残りを外し損ねない
            catch (Exception ex)
            {
                Log?.Warn("split", $"表示を外す途中で失敗しました ({ex.GetType().Name})");
            }
#pragma warning restore CA1031
        }
    }

    /// <summary>
    /// <see cref="_sets"/> の先頭の組の表示だけを見せ、ほかの表示を全部隠し、<see cref="_shown"/> をその組の位置の順にする。
    /// スポットライト (0.5.0) の間は、その組のうち <see cref="PaneSpotlight.VisibleIndexes"/> の答え (<see cref="ActiveItem"/> の位置の 1 つ。組に無ければ位置 0) だけを見せる
    /// (読み込みの判定 MainViewModel.ReconcileActivations と同じ決まり)。位置は表示の在る枠だけで数える (ReconcileActivations はペインの番号で数える)。
    /// 表示の無い枠 (作る途中の失敗で抜けた位置) が在る間は、2 つの数え方がずれうる。
    /// 組が無ければ全部を隠す。<see cref="SyncItems"/> の当てはめが途中で投げても、その時点の組に合わせて呼ぶ。
    /// </summary>
    private void ApplyShown()
    {
        ApplyShownCount++;
        var all = new List<ContentPresenter>();
        var active = -1;
        if (_sets.Count > 0)
        {
            foreach (var slot in _sets[0].Slots)
            {
                if (slot.Handle is int handle && _views.TryGetValue(handle, out var view))
                {
                    if (ReferenceEquals(slot.Item, ActiveItem))
                    {
                        active = all.Count;
                    }
                    all.Add(view);
                }
            }
        }
        var shown = PaneSpotlight.VisibleIndexes(all.Count, active, Spotlight).Select(i => all[i]).ToList();
        // 1 つの表示の Visibility は 1 回だけ決める (隠してから見せ直すと IsVisibleChanged が余計に 2 回来る)
        var shownSet = new HashSet<ContentPresenter>(shown);
        foreach (var p in _views.Values)
        {
            SetShown(p, shownSet.Contains(p));
        }
        _shown = shown;
        InvalidateMeasure();
    }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 当てはめの途中 (つなぎ替え "rebind" の Content の差し替えの直前・作る "create" の直前) に呼ぶ。投げると、
    /// 中の View の DataContextChanged が投げたのと同じ所で当てはめが止まる (Task 5 F10)。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal static Action<string, object>? FaultForHarness { get; set; }

    private int Create(object item)
    {
        FaultForHarness?.Invoke("create", item);
        var presenter = new ContentPresenter { Content = item, ContentTemplate = ItemTemplate };
        var handle = _nextHandle++;
        // ContentPresenter は分割線の Thumb より前に入れる (Thumb が z 順で上)
        Children.Insert(Children.Count - _thumbs.Count, presenter);
        _views.Add(handle, presenter);
        return handle;
    }

    /// <summary>
    /// 表示を外す: 番号の表から先に除き、Content を null にしてから子から外す。Content = null の途中で例外が出ても、子からは外し
    /// (例外はそのまま上へ出す)、番号の表と子は食い違わない。
    /// </summary>
    private void Release(IEnumerable<int> handles)
    {
        var removed = false;
        try
        {
            foreach (var handle in handles)
            {
                if (!_views.Remove(handle, out var presenter))
                {
                    continue;
                }
                removed = true;
                try
                {
                    presenter.Content = null;
                }
                finally
                {
                    Children.Remove(presenter);
                }
            }
        }
        finally
        {
            if (removed)
            {
                QueuePeerRefresh();
            }
        }
    }

    // ---- UI オートメーションのピアの控え (feedback-3 Task 2 の修正 S5b) ----

    /// <summary>記録の書き先 (MainWindow が入れる。ピアの作り直しに失敗したときの WARN に使う)。</summary>
    internal AppLog? Log { get; set; }

    private bool _peerRefreshQueued;
    private bool _peerRefreshWarned;

    /// <summary>
    /// 表示を外したあと、UI オートメーションのピアの子の控えを作り直すよう予約する (外した 1 回の当てはめにつき 1 回。切り替えの経路の外 = Background)。
    /// ピアがある窓では、いちばん近い祖先 (ふつうは窓) のピアが子の控えに外した PaneView のピアを持ち続け、外した表示が回収されなかった
    /// (UI オートメーションのクライアント・IME などが一度でも窓をたどると起きる。ハーネスの group-views-peers: 修正前は 4 / 4 が生き残った)。
    /// </summary>
    private void QueuePeerRefresh()
    {
        if (_peerRefreshQueued)
        {
            return;
        }
        _peerRefreshQueued = true;
        Dispatcher.BeginInvoke(RefreshPeers, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// このパネルか、いちばん近い祖先のうち、ピアがもうあるもの (<see cref="System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement"/>。ピアは作らない) の
    /// 子の控えを作り直す。ピアが無ければ何もしない。窓を閉じる途中などで失敗しても、外した表示はもう子ではないので回収の妨げにならない (1 回だけ WARN)。
    /// </summary>
    private void RefreshPeers()
    {
        _peerRefreshQueued = false;
        try
        {
            for (DependencyObject? d = this; d is not null; d = VisualTreeHelper.GetParent(d))
            {
                if (d is UIElement element && System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(element) is { } peer)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    peer.ResetChildrenCache();
                    watch.Stop();
                    PeerRefreshes++;
                    LastPeerRefreshDuration = watch.Elapsed;
                    LastPeerRefreshOwner = d.GetType().Name;
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Windows.Automation.ElementNotAvailableException)
        {
            if (!_peerRefreshWarned)
            {
                _peerRefreshWarned = true;
                Log?.Warn("split", $"UI オートメーションの控えを作り直せませんでした ({ex.GetType().Name})");
            }
        }
    }

    /// <summary>組から、表示の番号がまだ無い位置 (これから作る位置) を抜く。位置が 0 になった組は残さない。</summary>
    private static IReadOnlyList<ViewSet> WithoutPending(IReadOnlyList<ViewSet> sets)
    {
        var result = new List<ViewSet>(sets.Count);
        foreach (var set in sets)
        {
            var slots = set.Slots.Where(s => s.Handle is not null).ToArray();
            if (slots.Length > 0)
            {
                result.Add(slots.Length == set.Slots.Count ? set : set with { Slots = slots });
            }
        }
        return result;
    }

    /// <summary>
    /// 前の当てはめが途中の例外で止まっていたら、組と表示を合わせ直す (ふだんは何も変えない)。
    /// 番号の表に無い表示の位置を組から抜き、位置の要素と Content が違えば Content を入れ直し、どの組にも無い表示は外す。
    /// </summary>
    private void Recover()
    {
        var referenced = new HashSet<int>();
        var changed = false;
        var sets = new List<ViewSet>(_sets.Count);
        foreach (var set in _sets)
        {
            var slots = set.Slots.Where(s => s.Handle is int h && _views.ContainsKey(h)).ToArray();
            changed |= slots.Length != set.Slots.Count;
            foreach (var slot in slots)
            {
                referenced.Add(slot.Handle!.Value);
                var view = _views[slot.Handle!.Value];
                if (!ReferenceEquals(view.Content, slot.Item))
                {
                    view.Content = slot.Item;
                }
            }
            if (slots.Length > 0)
            {
                sets.Add(slots.Length == set.Slots.Count ? set : set with { Slots = slots });
            }
        }
        if (changed)
        {
            _sets = sets;
        }
        if (referenced.Count != _views.Count)
        {
            Release(_views.Keys.Where(h => !referenced.Contains(h)).ToList());
        }
    }

    private static void SetShown(ContentPresenter presenter, bool shown)
    {
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (presenter.Visibility != visibility)
        {
            presenter.Visibility = visibility;
        }
    }

    // ---- 分割線 ----

    private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var grid = (SplitGrid)d;
        // ドラッグ中に自分の通知で戻ってきた Layout は、Kind が同じなら Thumb を作り直さない (ドラッグが切れる)。
        if (grid._thumbKind != grid.Kind)
        {
            grid._dragRatios = null;
            grid.RebuildThumbs();
        }
    }

    private void RebuildThumbs()
    {
        foreach (var t in _thumbs)
        {
            t.DragStarted -= OnThumbDragStarted;
            t.DragDelta -= OnThumbDragDelta;
            t.DragCompleted -= OnThumbDragCompleted;
            Children.Remove(t);
        }
        _thumbs.Clear();

        var kind = Kind;
        _thumbKind = kind;
        foreach (var (ratioIndex, vertical) in SplitGridMath.Splitters(kind))
        {
            var thumb = new Thumb
            {
                Tag = ratioIndex,
                Cursor = vertical ? Cursors.SizeWE : Cursors.SizeNS,
                Template = CreateThumbTemplate(),
                Focusable = false,
            };
            thumb.DragStarted += OnThumbDragStarted;
            thumb.DragDelta += OnThumbDragDelta;
            thumb.DragCompleted += OnThumbDragCompleted;
            _thumbs.Add(thumb);
            Children.Add(thumb);
        }
        InvalidateMeasure();
    }

    /// <summary>
    /// 透明なつかみ領域だけ (ui-refresh Task 5: ペインの間は Base の地のまま。カードの枠で区切りが分かるので、中央の 1 px の線はやめた)。
    /// 向き (縦か横か) はカーソルで示す。
    /// </summary>
    private static ControlTemplate CreateThumbTemplate()
    {
        var hit = new FrameworkElementFactory(typeof(Border));
        hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        return new ControlTemplate(typeof(Thumb)) { VisualTree = hit };
    }

    private (int RatioIndex, bool Vertical) SplitterOf(Thumb t)
    {
        var index = (int)t.Tag;
        return SplitGridMath.Splitters(Kind)[index];
    }

    /// <summary>確認用ハーネスだけが設定する: 分割線のドラッグが読むポインターの位置 (このパネルの座標)。製品は設定しない (既定 null = 本物のマウスの位置)。</summary>
    internal Func<Point>? PointerForHarness { get; set; }

    private Point Pointer() => PointerForHarness?.Invoke() ?? Mouse.GetPosition(this);

    private void OnThumbDragStarted(object sender, DragStartedEventArgs e)
    {
        if (Spotlight) return; // スポットライトの間は、配置より前に届いたドラッグでも比率を書かない
        var (ratioIndex, vertical) = SplitterOf((Thumb)sender);
        var ratios = CurrentRatios;
        if (ratioIndex >= ratios.Length)
        {
            return;
        }
        // つかんだ位置と線の中心のずれを覚えておき、線がポインターに飛びつかないようにする。
        var pos = Pointer();
        var center = ratios[ratioIndex] * (vertical ? ActualWidth : ActualHeight);
        _grabOffset = (vertical ? pos.X : pos.Y) - center;
        _dragRatios = (double[])ratios.Clone();
    }

    private void OnThumbDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (Spotlight) return; // 同上
        if (_dragRatios is null || Layout is null)
        {
            return;
        }
        var (ratioIndex, vertical) = SplitterOf((Thumb)sender);
        var extent = vertical ? ActualWidth : ActualHeight;
        if (extent <= 0)
        {
            return;
        }
        var pos = Pointer();
        var value = ((vertical ? pos.X : pos.Y) - _grabOffset) / extent;
        var moved = SplitGridMath.WithSplitterMoved(Kind, _dragRatios, ratioIndex, value);
        if (moved.SequenceEqual(_dragRatios))
        {
            return;
        }
        _dragRatios = moved;
        InvalidateMeasure();
        LayoutChanged?.Invoke(this, new PaneLayout { Kind = Kind, Ratios = (double[])moved.Clone() });
    }

    private void OnThumbDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragRatios = null;
        InvalidateMeasure();
    }

    // ---- レイアウト ----

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(
            double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
        var cells = PaneRects(size);
        // 見えている組の表示だけ、位置の順に (隠れた組の表示は Collapsed のまま測らない)
        for (var i = 0; i < _shown.Count; i++)
        {
            var r = i < cells.Count ? cells[i] : Rect.Empty;
            _shown[i].Measure(r.IsEmpty ? new Size(0, 0) : r.Size);
        }
        var bounds = SplitterRects(size);
        for (var i = 0; i < _thumbs.Count; i++)
        {
            _thumbs[i].Measure(i < bounds.Count ? bounds[i].Size : new Size(0, 0));
        }
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cells = PaneRects(finalSize);
        for (var i = 0; i < _shown.Count; i++)
        {
            // ペイン数と要素数が食い違う瞬間 (分割の変更の途中) は、余った要素を大きさ 0 にしておく。
            _shown[i].Arrange(i < cells.Count ? cells[i] : new Rect(0, 0, 0, 0));
        }
        var bounds = SplitterRects(finalSize);
        for (var i = 0; i < _thumbs.Count; i++)
        {
            _thumbs[i].Arrange(i < bounds.Count ? bounds[i] : new Rect(0, 0, 0, 0));
        }
        return finalSize;
    }

    private List<Rect> PaneRects(Size size)
    {
        if (SpotlightFills)
        {
            // スポットライト: 見せる 1 つをパネルの全面に (分割線の分の内寄せは無い。Layout には触らない)
            return new List<Rect> { new(0, 0, size.Width, size.Height) };
        }
        var half = SplitterThickness / 2;
        var cells = SplitGridMath.Cells(Kind, CurrentRatios, new LayoutSize(size.Width, size.Height));
        var result = new List<Rect>(cells.Count);
        foreach (var c in cells)
        {
            double x0 = c.X, y0 = c.Y, x1 = c.X + c.Width, y1 = c.Y + c.Height;
            // 外周以外の辺 (分割線に接する辺) だけ内側へ寄せる
            if (x0 > 0.5) x0 += half;
            if (y0 > 0.5) y0 += half;
            if (x1 < size.Width - 0.5) x1 -= half;
            if (y1 < size.Height - 0.5) y1 -= half;
            result.Add(new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0)));
        }
        return result;
    }

    /// <summary>分割線のつかみの矩形。スポットライトの間は空 (つかみは作り直さず、大きさ 0 で並べる。比率は変わらない)。</summary>
    private List<Rect> SplitterRects(Size size) => Spotlight
        ? new List<Rect>()
        : SplitGridMath.SplitterBounds(Kind, CurrentRatios, new LayoutSize(size.Width, size.Height), SplitterThickness)
            .Select(b => new Rect(b.X, b.Y, Math.Max(0, b.Width), Math.Max(0, b.Height)))
            .ToList();
}
