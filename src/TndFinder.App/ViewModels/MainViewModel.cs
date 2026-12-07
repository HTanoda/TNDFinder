using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TndFinder.App.Services;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Core.Workspaces;

namespace TndFinder.App.ViewModels;

/// <summary>
/// ウィンドウ全体の ViewModel。<see cref="WorkspaceService.Changed"/> のたびに <see cref="Sync"/> で
/// モデルの状態へ差分で寄せる。グループ・ペイン・タブの ViewModel はモデルの Id で使い回し
/// (タブがペイン・グループ間を移動しても同じインスタンス)、コレクションは Move / Insert / RemoveAt で直す。
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private const string Module = "ui";

    private readonly Dispatcher _dispatcher;
    private readonly AppLog _log;
    private readonly Dictionary<Guid, GroupViewModel> _groupVms = new();
    private readonly Dictionary<Guid, PaneViewModel> _paneVms = new();
    private readonly Dictionary<Guid, TabViewModel> _tabVms = new();
    private readonly HashSet<Guid> _seenGroups = new();
    private readonly HashSet<Guid> _seenPanes = new();
    private readonly HashSet<Guid> _seenTabs = new();

    // 一覧の表示状態 (spec §6.1): Activate 済みのタブとそのときのパス。UI スレッドだけが触る。
    private readonly Dictionary<Guid, (TabViewModel Tab, string Path)> _activated = new();

    // FolderListingService.Updated (ワーカーのスレッド) からタブ ID で一覧を引くための表。
    private readonly ConcurrentDictionary<Guid, FileListViewModel> _lists = new();

    private bool _syncing;
    private bool _resyncRequested;

    [ObservableProperty]
    private GroupViewModel? _activeGroup;

    /// <summary>
    /// 親タブを並べ替えのドラッグでつかんでいる間、ほかの親タブの中身を薄くする (0.2.3 Task 13、設計書 5.3 の 2。<c>GroupBar</c> だけが立て・下ろす)。
    /// ハイコントラストでは立てない (つかんだ親タブの枠だけで示す)。
    /// </summary>
    [ObservableProperty]
    private bool _groupDragDim;

    public MainViewModel(WorkspaceService service, AppSettings settings, AppLog log, CommandRegistry commands)
    {
        Service = service;
        Settings = settings;
        _appliedShowHidden = settings.List.ShowHidden;
        // スポットライト (0.5.0) は最初の Sync より前に決める (起動で読み込むタブを、見せるペインの 1 つだけにする)
        _isSpotlight = settings.Panes.Spotlight;
        _log = log;
        Commands = commands;
        _dispatcher = Dispatcher.CurrentDispatcher;
        // ツリーは Sync より前に作る (ActivePane の通知で追従するため。サービスが来るまでは何も読まない)
        Tree = new TreeViewModel(this);
        // バー (Task 20) も Sync より前に作る (Sync が合わせる)
        StatusBar = new StatusBarViewModel(this);
        Favorites = new FavoritesViewModel(this);
        DriveBar = new DriveBarViewModel(this);
        Toolbar = new ToolbarViewModel(this);
        Sync();
        service.Changed += OnServiceChanged;
    }

    public WorkspaceService Service { get; }

    public AppSettings Settings { get; }

    public CommandRegistry Commands { get; }

    public ObservableCollection<GroupViewModel> Groups { get; } = new();

    /// <summary>フォルダーツリー (Task 19)。</summary>
    public TreeViewModel Tree { get; }

    /// <summary>ツールバー (Task 20)。</summary>
    public ToolbarViewModel Toolbar { get; }

    /// <summary>ドライブバー (Task 20)。</summary>
    public DriveBarViewModel DriveBar { get; }

    /// <summary>お気に入りバー (Task 20)。</summary>
    public FavoritesViewModel Favorites { get; }

    /// <summary>ステータスバー (Task 20)。</summary>
    public StatusBarViewModel StatusBar { get; }

    /// <summary>エクスプローラーを起動する (タブ・パンくずの「エクスプローラーで開く」。ワーカーから呼ぶ)。確認用に差し替えられる。</summary>
    internal Func<string, bool> LaunchExplorer { get; set; } = TndFinder.Shell.ShellLaunch.OpenInExplorer;

    public PaneViewModel? ActivePane => ActiveGroup?.ActivePane;

    internal AppLog Log => _log;

    /// <summary>
    /// 一覧まわりのサービス。<see cref="AttachServices"/> で入れる。null の間 (確認用ハーネスなど) は一覧を読み込まない。
    /// </summary>
    public AppServices? Services { get; private set; }

    /// <summary>
    /// サービスをつなぎ、見えているタブの一覧を読み始める。UI スレッドで 1 回だけ呼ぶ。
    /// </summary>
    public void AttachServices(AppServices services)
    {
        if (Services is not null)
        {
            throw new InvalidOperationException("Services are already attached.");
        }
        Services = services;
        services.Listing.Updated += OnListingUpdated;
        services.Watcher.FolderChanged += OnWatchedFolderChanged;
        services.Icons.KnownFoldersChanged += OnKnownFoldersChanged;
        services.CutMarks.Changed += OnCutMarksChanged;
        Tree.Attach(services);
        DriveBar.Attach(services);
        Favorites.Attach(services);
        StatusBar.Attach(services);
        // 元に戻す (Ctrl+Z) の知らせ・読み直し・選択の先
        services.UndoService.Attach(this);
        // Sync を通す (Activate が表示設定を書いて Changed が来ても、入れ子にせず回し直す)
        Sync();
        // 起動の計測: ここで Activate したタブ (アクティブなグループの見えているタブ) の最初の表示を待つ
        if (services.Perf.Enabled && _activated.Count > 0)
        {
            _startupTabs = new HashSet<Guid>(_activated.Keys);
            _startupTabCount = _startupTabs.Count;
            _startupLiveTabs = new HashSet<Guid>(_startupTabs);
        }
    }

    // 起動の計測 (startup.liveListings)。startup.visibleListings はキャッシュ (Stale) でも済むので、実体の一覧を別に数える。
    // UI スレッドだけが触る。書いたら null (以後は何も数えない)。
    private HashSet<Guid>? _startupLiveTabs;
    private int _startupLiveSeen;

    /// <summary>
    /// 起動時に見えていたタブが「実体の一覧」(Live / 見つからない / 失敗 / 切断 = 本当の答え) を受け取った。Loading / Empty / Stale
    /// (キャッシュ) は数えない。全部そろったら startup.liveListings を 1 回だけ書く。key = 起動時のタブの数。
    /// </summary>
    private void NoteStartupLive(Guid tabId, ListingStatus status)
    {
        if (_startupLiveTabs is not { } pending || !pending.Contains(tabId)
            || status is ListingStatus.Loading or ListingStatus.Empty or ListingStatus.Stale)
        {
            return;
        }
        pending.Remove(tabId);
        _startupLiveSeen++;
        TryRecordStartupLive();
    }

    // 起動時のタブが表示から外れた (閉じた・見えなくなった): もう待たない。
    private void ForgetStartupLive(Guid tabId)
    {
        if (_startupLiveTabs is { } pending && pending.Remove(tabId))
        {
            TryRecordStartupLive();
        }
    }

    private void TryRecordStartupLive()
    {
        if (_startupLiveTabs is not { Count: 0 } || Services is not { } services)
        {
            return;
        }
        _startupLiveTabs = null;
        if (_startupLiveSeen > 0)
        {
            var key = _startupTabCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            services.Perf.Record(PerfOps.StartupLiveListings, key, StartupClock.ElapsedMs());
        }
    }

    // 起動の計測 (startup.firstListing / startup.visibleListings)。UI スレッドだけが触る。両方書いたら null。
    private HashSet<Guid>? _startupTabs;
    private int _startupTabCount;
    private bool _startupFirstRecorded;

    /// <summary>
    /// 一覧が反映された (UI スレッド、<see cref="FileListViewModel"/> の Apply から)。起動時に見えていたタブについて、
    /// 最初の Live / Stale で startup.firstListing を、全部が読み込み中を抜けたら startup.visibleListings を 1 回だけ書く。
    /// どちらもプロセスの開始から。key は起動時に見えていたタブの数 (パスは書かない)。
    /// </summary>
    internal void NoteStartupListing(Guid tabId, ListingStatus status)
    {
        NoteStartupLive(tabId, status);
        if (_startupTabs is not { } pending || !pending.Contains(tabId) || Services is not { } services)
        {
            return;
        }
        var key = _startupTabCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!_startupFirstRecorded && status is ListingStatus.Live or ListingStatus.Stale)
        {
            _startupFirstRecorded = true;
            services.Perf.Record(PerfOps.StartupFirstListing, key, StartupClock.ElapsedMs());
        }
        if (status is ListingStatus.Loading or ListingStatus.Empty)
        {
            return;
        }
        pending.Remove(tabId);
        if (pending.Count == 0)
        {
            services.Perf.Record(PerfOps.StartupVisibleListings, key, StartupClock.ElapsedMs());
            _startupTabs = null;
        }
    }

    /// <summary>このタブを含むペイン (アクティブなグループ以外も探す)。</summary>
    internal PaneViewModel? PaneOf(TabViewModel tab)
    {
        foreach (var g in Groups)
        {
            foreach (var p in g.Panes)
            {
                if (p.Tabs.Contains(tab))
                {
                    return p;
                }
            }
        }
        return null;
    }

    /// <summary>タブに対するコマンドの文脈 (そのタブのペインで、選択はそのタブの一覧の選択)。</summary>
    public CommandContext ContextFor(TabViewModel tab)
    {
        var selected = tab.List?.SelectedItems.Select(i => i.ParsingName).ToArray() ?? Array.Empty<string>();
        return new CommandContext(this, PaneOf(tab), tab, selected);
    }

    private void OnListingUpdated(TabListing listing)
    {
        if (_lists.TryGetValue(listing.TabId, out var list))
        {
            list.OnListingUpdated(listing);
        }
    }

    /// <summary>
    /// 表示の方針 (spec §6.1): アクティブなグループの各ペインのアクティブなタブだけを Activate する。
    /// 見えなくなったタブは Deactivate、パスが変わった (移動した) タブは Activate し直す。
    /// 起動時・グループの切り替え・タブの切り替え・移動・タブの移動のどれも、ここで差分を取って決める。
    /// </summary>
    private void ReconcileActivations()
    {
        var services = Services;
        if (services is null)
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.MainReconcile);

        var desired = new Dictionary<Guid, TabViewModel>();
        if (ActiveGroup is { } g)
        {
            // 見せるペインだけ (スポットライトの間は、アクティブな 1 つ。並べるパネル SplitGrid と同じ決まり。設計書 2026-11-27 の 5.2・5.6)
            var active = g.ActivePane is { } ap ? g.Panes.IndexOf(ap) : -1;
            foreach (var index in PaneSpotlight.VisibleIndexes(g.Panes.Count, active, IsSpotlight))
            {
                if (g.Panes[index].ActiveTab is { } t)
                {
                    desired.TryAdd(t.Id, t);
                }
            }
        }

        foreach (var (id, entry) in _activated.ToList())
        {
            if (!desired.TryGetValue(id, out var t) || !ReferenceEquals(t, entry.Tab))
            {
                entry.Tab.List?.Deactivate();
                _activated.Remove(id);
                ForgetStartupLive(id);
            }
        }

        foreach (var t in desired.Values)
        {
            var path = t.Model.IntendedPath ?? "";
            if (_activated.TryGetValue(t.Id, out var entry) && string.Equals(entry.Path, path, StringComparison.Ordinal))
            {
                continue;
            }
            var list = t.EnsureList(this, services);
            _lists[t.Id] = list;
            _activated[t.Id] = (t, path);
            list.Activate(path);
        }

        // 閉じたタブの一覧は表から外す (表示中でないことは上で済んでいる)
        foreach (var id in _lists.Keys)
        {
            if (!_tabVms.ContainsKey(id))
            {
                _lists.TryRemove(id, out _);
            }
        }

        UpdateWatches();
    }

    /// <summary>
    /// フォルダーの変更の見張り (<see cref="FolderChangeWatcher"/>) を表示中のタブに合わせる。「表示中」= <c>_activated</c>
    /// (アクティブなグループの各ペインのアクティブなタブ) で、見張るフォルダーはその一覧の <see cref="FileListViewModel.FolderParsingName"/>
    /// (特別な場所は解決できてから。<see cref="OnListFolderResolved"/> でもう一度呼ぶ)。UI スレッド。
    /// </summary>
    private void UpdateWatches()
    {
        if (Services is not { } services)
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.Watches);
        services.Watcher.SetVisible(_activated.Values.Select(e => (e.Tab.Id, e.Tab.List?.FolderParsingName)).ToList());
    }

    /// <summary>一覧が特別な場所の実パスを解決した (表示中のとき)。見張りを付け直す。UI スレッド。</summary>
    internal void OnListFolderResolved(FileListViewModel list)
    {
        if (_activated.ContainsKey(list.Tab.Id))
        {
            UpdateWatches();
        }
    }

    /// <summary>見張っているフォルダーの中身が変わった (500 ms にまとめた後、UI スレッド)。</summary>
    private void OnWatchedFolderChanged(string folder) => RefreshFolders(new[] { folder });

    /// <summary>
    /// 自分のファイル操作 (削除・名前の変更・新しいフォルダー・シェルのメニュー・ドラッグ・ドロップ) のあと、影響を受けたフォルダーを
    /// 表示しているすべてのタブ (全グループ・全ペイン) を読み直す。判定は <see cref="RefreshTargets.AffectedTabs"/>
    /// (タブの IntendedPath と、一覧があれば解決した <see cref="FileListViewModel.FolderParsingName"/> の両方で照らす)。
    /// 表示中のタブ (<c>_activated</c>) は今読み直し、それ以外は <see cref="TabViewModel.NeedsRefresh"/> を付けて次の Activate で
    /// キャッシュを使わずに読み直させる。読み直す (印を付けた) タブの ID を返す。UI スレッドで呼ぶ。
    /// </summary>
    public IReadOnlyList<Guid> RefreshFoldersAfterOperation(IEnumerable<string> folders) => RefreshFolders(folders);

    /// <summary>
    /// <see cref="RefreshFoldersAfterOperation(IEnumerable{string})"/> と同じ。ツリーへの直接の突き合わせからは、<paramref name="treeOwnedRow"/> の行のインスタンスだけを除く
    /// (ツリーからの作成: その行の読み直しはツリーの作成の経路が自分で行う。同じフォルダーを指すほかの行には頼む。0.2.5 Task 6 修正 2)。
    /// </summary>
    internal IReadOnlyList<Guid> RefreshFoldersAfterOperation(IEnumerable<string> folders, TreeNodeViewModel? treeOwnedRow) => RefreshFolders(folders, treeOwnedRow);

    private IReadOnlyList<Guid> RefreshFolders(IEnumerable<string> folders, TreeNodeViewModel? treeOwnedRow = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        // 2 回なめる (タブの判定と、ツリーへの反映の判定)
        var targets = folders as IReadOnlyCollection<string> ?? folders.ToList();
        var open = new List<(Guid, string)>(_tabVms.Count * 2);
        foreach (var t in _tabVms.Values)
        {
            open.Add((t.Id, t.Model.IntendedPath ?? ""));
            if (t.List?.FolderParsingName is { } f)
            {
                open.Add((t.Id, f));
            }
        }
        var hit = RefreshTargets.AffectedTabs(targets, open);
        var reread = new HashSet<Guid>();
        foreach (var id in hit)
        {
            if (!_tabVms.TryGetValue(id, out var t))
            {
                continue;
            }
            if (_activated.ContainsKey(id) && t.List is { IsActive: true } list)
            {
                list.Refresh();
                reread.Add(id);
            }
            else
            {
                t.NeedsRefresh = true;
            }
        }
        // ツリーへの反映 (0.2.5 設計 3.3): 表示中で今読み直したタブに 1 つも当たらなかったフォルダーは、ツリーの当たる行を直接突き合わせる。
        // 当たったフォルダーは、その一覧の読み直しが Live の中身でツリーと比べる (FileListViewModel の Apply → Tree.OnListingSeen)
        var unseen = new List<string>();
        foreach (var f in targets)
        {
            if (!string.IsNullOrWhiteSpace(f) && !RefreshTargets.AffectedTabs(new[] { f }, open).Any(reread.Contains))
            {
                unseen.Add(f);
            }
        }
        if (unseen.Count > 0)
        {
            Tree.ReconcileFolders(unseen, treeOwnedRow);
        }
        return hit;
    }

    /// <summary>タブが表示中か (<c>_activated</c> = アクティブなグループの各ペインのアクティブなタブ。Activate 済み)。</summary>
    internal bool IsDisplayedTab(Guid tabId) => _activated.ContainsKey(tabId);

    /// <summary>
    /// シェルのドロップ先へ Drop を渡した (<see cref="TndFinder.Shell.ShellDropTargetHost.DroppedOnFolder"/>)。シェルのコピー / 移動は非同期に続き
    /// 終わりを知る手段が無いので、ドロップ先のフォルダーを今と <see cref="DropRefreshDelay"/> 後の 2 回読み直す (見張りの無いネットワーク先も追う)。
    /// </summary>
    public void RefreshAfterDrop(string folder) => RefreshNowAndLater(new[] { folder });

    /// <summary>
    /// シェルが非同期に続けうる操作 (ドロップ先・ドラッグ元) のあと: <paramref name="folders"/> を表示しているタブを今と
    /// <see cref="DropRefreshDelay"/> 後の 2 回読み直す。2 回目は対象のタブをその時点で求め直す (間に閉じたタブ・別のフォルダーへ移ったタブは読まない)。
    /// 今読み直したタブの ID を返す。UI スレッドで呼ぶ。
    /// </summary>
    public IReadOnlyList<Guid> RefreshNowAndLater(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var list = folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
        if (list.Length == 0)
        {
            return Array.Empty<Guid>();
        }
        var hit = RefreshFolders(list);
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = DropRefreshDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            RefreshFolders(list);
        };
        timer.Start();
        return hit;
    }

    /// <summary>ドロップのあとの 2 回目の読み直しまでの時間。</summary>
    internal static readonly TimeSpan DropRefreshDelay = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// 終了時 (窓を閉じ始めたとき): 打っている途中の名前の変更を、欄を離れたときと同じく確定する (シェルの作業用スレッドに積むだけで待たない。
    /// 完了は App の終了の段 FinishFileOperations が待つ。Task 5 F7)。UI スレッド。
    /// </summary>
    public void CommitRenamesOnClose()
    {
        foreach (var list in _lists.Values)
        {
            if (list.Items.FirstOrDefault(i => i.IsEditing) is { } item)
            {
                _ = list.CommitRenameAsync(item);
            }
        }
    }

    /// <summary>終了時: まだ書いていない絞り込みの保存をすべてのタブで今書く (作業場の終了時の保存の前に呼ぶ)。UI スレッド。</summary>
    public void FlushPendingViewSaves()
    {
        foreach (var t in _tabVms.Values)
        {
            t.List?.FlushPendingFilterSave();
        }
    }

    /// <summary>
    /// 最後に閉じたタブを元のペインの元の位置に戻す (Ctrl+Shift+T、tab.reopenClosed、タブバーの余白の中クリック)。
    /// Features.UndoCloseTab が false なら何もしない (閉じたタブの記録は続ける: オンに戻せばそこから戻せる)。
    /// </summary>
    public void ReopenClosed()
    {
        if (!Settings.Features.UndoCloseTab)
        {
            return;
        }
        Guard(() => Service.ReopenLastClosed());
    }

    /// <summary>このペインを含むグループ (無ければ null)。</summary>
    internal GroupViewModel? GroupOf(PaneViewModel pane) => Groups.FirstOrDefault(g => g.Panes.Contains(pane));

    /// <summary>
    /// アクティブなペインのアクティブなタブに対する文脈 (<see cref="ContextFor"/> と同じく選択はその一覧の選択)。
    /// タブが無いとき (ペインが空など) はペインだけの文脈。キー割当 (<see cref="KeyBindingService"/>) が使う。
    /// </summary>
    public CommandContext ContextForActive() =>
        ActivePane?.ActiveTab is { } tab ? ContextFor(tab) : CreateContext();

    public CommandContext CreateContext(IReadOnlyList<string>? selectedPaths = null) =>
        new(this, ActivePane, ActivePane?.ActiveTab, selectedPaths ?? Array.Empty<string>());

    // ---- コマンド ----

    [RelayCommand]
    private void ActivateGroup(GroupViewModel? group)
    {
        if (group is not null)
        {
            Guard(() => Service.ActivateGroup(group.Model));
        }
    }

    [RelayCommand]
    private void AddGroup() => Guard(() =>
    {
        var g = Service.AddGroup("新しい親タブ");
        Service.ActivateGroup(g);
    });

    [RelayCommand]
    private void ChangeLayout(SplitKind kind) => ActiveGroup?.ChangeLayout(kind);

    /// <summary>
    /// 親タブを並べ替える (0.2.3 Task 13、親タブのドラッグ)。<paramref name="index"/> は移動前の並びでの挿入位置 (<see cref="WorkspaceService.MoveGroup"/> と同じ:
    /// 自分の位置とその次は「動かない」で、何も知らせない。末尾は <c>Groups.Count</c>)。アクティブな親タブは変えない。
    /// </summary>
    public void MoveGroup(GroupViewModel group, int index) => Guard(() => Service.MoveGroup(group.Model, index));

    public void NextGroup() => StepGroup(+1);

    public void PrevGroup() => StepGroup(-1);

    /// <summary>アクティブなグループの number 番目 (1 始まり) のペインをアクティブにする。無ければ何もしない。</summary>
    public void ActivatePaneNumber(int number)
    {
        var g = Service.ActiveGroup;
        if (number >= 1 && number <= g.Panes.Count)
        {
            Guard(() => Service.ActivatePane(g.Panes[number - 1]));
        }
    }

    /// <summary>
    /// 検索の窓の Shift+Enter と、非表示のペインのタブの Enter (設計書 2026-11-23 の 4.2・5.3): アクティブなペインの末尾に、<paramref name="source"/> と同じフォルダーを
    /// 新しいタブで開いてアクティブにする。グループ化と折りたたんだ見出しは、タブの「複製」(<see cref="PaneViewModel.DuplicateTab"/>) と同じ物を写す。
    /// </summary>
    public void OpenCopyInActivePane(TabViewModel source) => Guard(() =>
    {
        // 元のタブがもう作業場に無ければ、何もしない (外したタブのパスを開かない)
        if (ActivePane is { } pane && Groups.Any(g => g.AllPanes.Any(p => p.Tabs.Contains(source))))
        {
            Service.OpenTab(pane.Model, source.Model.IntendedPath, activate: true, groupBy: source.Model.GroupBy, collapsedGroups: source.Model.CollapsedGroups);
        }
    });

    /// <summary>アクティブなグループの次のペインへ (最後なら最初へ)。</summary>
    public void CyclePane()
    {
        var g = Service.ActiveGroup;
        if (g.Panes.Count > 1)
        {
            Guard(() => Service.ActivatePane(g.Panes[(g.ActivePaneIndex + 1) % g.Panes.Count]));
        }
    }

    public bool CanSwapPanes => (ActiveGroup?.Panes.Count ?? 0) > 1;

    /// <summary>ペインのドラッグの途中か (窓がつなぐ。つながっていなければ null)。途中は、入れ替えない。</summary>
    public Func<bool>? PaneGestureInProgress { get; set; }

    /// <summary>アクティブなペインを、<paramref name="step"/> (+1 か -1) 先の位置と入れ替える (端は回り込む)。見えているペインが 2 つ未満、またはドラッグの途中なら何もしない。</summary>
    public void SwapActivePane(int step)
    {
        if (!CanSwapPanes || GestureInProgress())
        {
            return;
        }
        var g = Service.ActiveGroup;
        var n = g.Panes.Count;
        var i = g.ActivePaneIndex;
        Guard(() => Service.SwapPanes(g, i, ((i + step) % n + n) % n));
    }

    /// <summary>同じ親タブの見えているペイン 2 つを、今の位置で入れ替える (ペインのメニューから)。片方でも見えていない・同じペイン・ドラッグの途中なら何もしない。</summary>
    public void SwapPanes(PaneViewModel from, PaneViewModel other)
    {
        if (GestureInProgress() || ReferenceEquals(from, other))
        {
            return;
        }
        var g = Service.ActiveGroup;
        var a = g.Panes.IndexOf(from.Model);
        var b = g.Panes.IndexOf(other.Model);
        if (a >= 0 && b >= 0)
        {
            Guard(() => Service.SwapPanes(g, a, b));
        }
    }

    private bool GestureInProgress() => PaneGestureInProgress?.Invoke() == true;

    /// <summary>
    /// UI 操作から Core を呼ぶ入口。二重クリックなどで既に無いタブ・ペイン・グループを渡したとき
    /// WorkspaceService は ArgumentException を投げる: 利用者の操作としては無害なので記録だけして捨てる。
    /// </summary>
    public void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException ex)
        {
            // 例外のメッセージは AppLog の秘匿 (パスを末尾要素だけに) を通す
            _log.Warn(Module, "古い対象への操作を無視しました", ex);
        }
    }

    // ---- 同期 ----

    /// <summary>
    /// モデルの状態を ViewModel に反映し、一覧の表示状態を合わせる。UI スレッドで呼ぶ。
    /// 反映の途中で Changed が来たら (一覧の Activate が表示設定を書くなど)、今の反映が終わってからもう一度回す。
    /// </summary>
    public void Sync()
    {
        if (_syncing)
        {
            _resyncRequested = true;
            return;
        }
        _syncing = true;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var previousGroup = ActiveGroup;
        var passes = 0;
        try
        {
            using var scope = UiScope.Enter(UiScopes.MainSync);
            do
            {
                passes++;
                _resyncRequested = false;
                try
                {
                    SyncCore();
                }
                catch (Exception ex)
                {
                    // 表示の当てはめが投げても、見えているタブの Activate / Deactivate とバーは合わせる (最終レビュー B の FB3)。元の例外はそのまま上へ
                    AfterFailedSync(ex);
                    throw;
                }
                ReconcileActivations();
                SyncBars();
            }
            while (_resyncRequested);
        }
        finally
        {
            _syncing = false;
        }
        RecordGroupSwitch(previousGroup, started, passes);
    }

    /// <summary>
    /// group.switch: アクティブなグループが別のグループに変わった Sync (クリック・キー・タブの移動のどれでも同じ道) の始まりから、
    /// 新しいグループの配置と描画が終わる (Loaded の優先度) まで。一覧の表示 (キャッシュ) は各タブの tab.activate / tab.firstPaint で見る。
    /// 起動時と作業場の置き換え (前のグループが無い) は数えない。key は「ペインの数:新しいグループのペインのタブの合計」(例 <c>4:200</c>)。
    /// 切り替えの時間はタブの数でほぼ決まるので (feedback-2 Task 1)、職場 PC の計測ログからタブの数との関係を読めるようにする。
    /// <para>
    /// 同じ切り替えで、ほかに 3 つ書く (feedback-3 H09): <c>sync.passes</c> (この Sync の繰り返しの回数。ms の欄が回数。すぐ書く)、
    /// <c>mem</c> (group.switch を書いた直後のメモリの様子。値はスレッドプールで取る)、<c>group.switch.idle</c> (同じ起点から、待ち列が優先度 ApplicationIdle まで空くまで)。key は同じ。
    /// </para>
    /// </summary>
    private void RecordGroupSwitch(GroupViewModel? previous, long started, int passes)
    {
        if (previous is null || ActiveGroup is not { } current || ReferenceEquals(previous, current)
            || Services is not { Perf.Enabled: true } services)
        {
            return;
        }
        var tabs = current.Panes.Sum(p => p.Tabs.Count);
        var key = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{current.Panes.Count}:{tabs}");
        services.Perf.Record(PerfOps.SyncPasses, key, passes);
        _dispatcher.InvokeAsync(() =>
        {
            services.Perf.Record(PerfOps.GroupSwitch, key, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            // プロセスのメモリの問い合わせは重いので UI スレッドの外で取って書く (group.switch.idle に乗せない)
            _ = Task.Run(() => services.Perf.Record(PerfOps.Mem, MemorySample.Take(TndFinder.Shell.SystemMemory.LoadPercent()).PerfKey, 0));
        }, DispatcherPriority.Loaded);
        _dispatcher.InvokeAsync(
            () => services.Perf.Record(PerfOps.GroupSwitchIdle, key, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds),
            DispatcherPriority.ApplicationIdle);
    }

    /// <summary>
    /// <see cref="SyncCore"/> が投げたあと (catch の中): <see cref="ReconcileActivations"/> と <see cref="SyncBars"/> を走らせる。ここで投げた例外は
    /// ERROR に書いて飲み込む (元の例外 <paramref name="original"/> を取って代わらせない。呼び出し元が元の例外を投げ直す)。
    /// </summary>
    private void AfterFailedSync(Exception original)
    {
        // 元の例外の記録は、上で受けた所が行う (ここで書くと 2 回になる)
        _log.Warn(Module, $"表示の反映の途中で失敗しました ({original.GetType().Name})。見えているタブとバーだけ合わせます");
        foreach (var (name, step) in new (string, Action)[] { (nameof(ReconcileActivations), ReconcileActivations), (nameof(SyncBars), SyncBars) })
        {
            try
            {
                step();
            }
#pragma warning disable CA1031 // 元の例外を上へ出すため、後始末の例外は記録だけにする
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _log.Error(Module, $"表示の反映の失敗のあとの {name} も失敗しました", ex);
            }
        }
    }

    /// <summary>バーとツリーのお気に入りを作業場に合わせる (どれも差分で、変わっていなければ何もしない)。</summary>
    private void SyncBars()
    {
        using var scope = UiScope.Enter(UiScopes.MainBars);
        Favorites.Sync();
        Tree.SyncFavorites();
        StatusBar.Sync();
        // ドライブのバーの末尾の UNC の根は、タブを開いて監視役に足されたときに出る (状態の変化だけでは足りない)。
        // バーを出していないときは合わせない (出したときに 1 回合わせる: DriveBarViewModel.IsShown。final F10)
        if (DriveBar.IsShown)
        {
            DriveBar.Sync();
        }
        Toolbar.Refresh();
    }

    private void SyncCore()
    {
        _seenGroups.Clear();
        _seenPanes.Clear();
        _seenTabs.Clear();

        var ws = Service.Workspace;
        var canRemove = ws.Groups.Count > 1;
        var desired = new List<GroupViewModel>(ws.Groups.Count);
        for (var i = 0; i < ws.Groups.Count; i++)
        {
            var g = ws.Groups[i];
            var vm = GetOrCreate(_groupVms, _seenGroups, g.Id, () => new GroupViewModel(this, g));
            vm.Sync(g, i == ws.ActiveGroupIndex, canRemove);
            desired.Add(vm);
        }
        CollectionSync.Apply(Groups, desired);

        Prune(_groupVms, _seenGroups);
        Prune(_paneVms, _seenPanes);
        Prune(_tabVms, _seenTabs);

        // 生きているペインは ActiveGroup より先に出す (SplitGrid は先に消えた表示を外し、作業場の置き換えでは古い表示をつなぎ替えに使わない)
        UpdateLivePanes(desired);
        ActiveGroup =desired.Count == 0 ? null : desired[Math.Clamp(ws.ActiveGroupIndex, 0, desired.Count - 1)];
        // 左ペインの答えは、アクティブなペインの知らせ (ツリーの追従が始まる) より先に当てる (設計書 5.3)
        if (ActiveGroup is not null)
        {
            SidePaneCheckRequested?.Invoke(this, EventArgs.Empty);
        }
        OnPropertyChanged(nameof(ActivePane));
        // 親タブ・ペインの数・入り切り (ApplySpotlight も Sync を通す) のどれが変わっても、ここを通る
        ShowsPaneStrip = PaneSpotlight.ShowsStrip(ActiveGroup?.Panes.Count ?? 0, IsSpotlight);
    }

    /// <summary>ペインの帯 (スポットライトの間、ペインの並ぶ所の上の 1 行。設計書 2026-11-27 の 5.4) を出すか。</summary>
    [ObservableProperty]
    private bool _showsPaneStrip;

    /// <summary>
    /// 生きているペイン: 全部の親タブのペインの ViewModel (最後の <see cref="SyncCore"/> の時点)。ペインを表示する SplitGrid が、
    /// ここに無いペインの表示を外す (feedback-2 H02、設計書 3.2)。中身 (インスタンスの集合) が変わったときだけ新しいリストにして通知する。
    /// 同じ Id のペインが 2 つある壊れたデータでは、2 つ目が反映のたびに新しいインスタンスになるので、そのたびに変わる (その表示は外して作り直す)。
    /// </summary>
    public IReadOnlyList<PaneViewModel> LivePanes { get; private set; } = Array.Empty<PaneViewModel>();

    private void UpdateLivePanes(IReadOnlyList<GroupViewModel> groups)
    {
        var live = groups.SelectMany(g => g.Panes).ToList();
        if (live.Count == LivePanes.Count)
        {
            var old = new HashSet<PaneViewModel>(LivePanes, ReferenceEqualityComparer.Instance);
            if (live.All(old.Contains))
            {
                return;
            }
        }
        LivePanes = live;
        OnPropertyChanged(nameof(LivePanes));
    }

    /// <summary>
    /// 全部の親タブの全ペインのタブ (表示していない親タブも、分割を減らして隠したペイン <see cref="GroupViewModel.HiddenPanes"/> も。0.2.3 J08)。
    /// 見えるペインは <see cref="LivePanes"/> から、非表示のペインは各親タブから引く (どちらも最後の <see cref="SyncCore"/> の時点)。
    /// </summary>
    internal IEnumerable<TabViewModel> AllTabs() => LivePanes.Concat(Groups.SelectMany(g => g.HiddenPanes)).SelectMany(p => p.Tabs);

    /// <summary>設定を保存してほしい (隠し項目の表示の切り替え。<see cref="MainWindow"/> が保存の口につなぐ)。</summary>
    public event EventHandler? SettingsSaveRequested;

    /// <summary>
    /// 隠し項目の表示 (<c>list.showHidden</c>) を、開いている全部の一覧に反映する (読み直さない。0.2.4 設計 4.3)。
    /// 全部のタブ (表示していない親タブ・隠したペインのも) の一覧に組み立ての条件を読み直させ、ツリーの見える子を合わせ直し (<see cref="TreeViewModel.ApplyShowHidden"/>)、
    /// ツールバーを合わせる。UI スレッド。
    /// </summary>
    public void ApplyShowHidden()
    {
        _appliedShowHidden = Settings.List.ShowHidden;
        foreach (var tab in AllTabs())
        {
            tab.List?.RefreshQuery();
        }
        Tree.ApplyShowHidden();
        Toolbar.Refresh();
    }

    /// <summary>最後に <see cref="ApplyShowHidden"/> で反映した (または起動したときの) <c>list.showHidden</c> の値。</summary>
    private bool _appliedShowHidden;

    /// <summary>
    /// <c>list.showHidden</c> が最後に反映した値と違うときだけ <see cref="ApplyShowHidden"/> を走らせる (<see cref="Services.SettingsApplier"/> の List の範囲から。
    /// 密度・絞り込み欄・取り込みでは、全部のタブの組み立て直しとツリーの追従をしない。最終レビューの F6)。走らせたら true。
    /// </summary>
    internal bool ApplyShowHiddenIfChanged()
    {
        if (Settings.List.ShowHidden == _appliedShowHidden)
        {
            return false;
        }
        ApplyShowHidden();
        return true;
    }

    /// <summary>スポットライト (0.5.0。<c>panes.spotlight</c>): アクティブなペイン 1 つだけを全面に出しているか。起動のとき、設定の値で始まる。</summary>
    public bool IsSpotlight
    {
        get => _isSpotlight;
        private set => SetProperty(ref _isSpotlight, value);
    }

    private bool _isSpotlight;

    /// <summary>スポットライトを反転し、反映して保存を頼む (コマンド <c>view.spotlight</c>。<see cref="ToggleShowHidden"/> と同じ形)。</summary>
    public void ToggleSpotlight()
    {
        Settings.Panes.Spotlight = !Settings.Panes.Spotlight;
        ApplySpotlight();
        RequestSettingsSave();
    }

    /// <summary>
    /// <see cref="IsSpotlight"/> を設定の値に合わせ、読み込みと見張りを決め直す (設定画面と取り込みからは <see cref="Services.SettingsApplier"/> が呼ぶ)。
    /// 値が変わったときだけ動く。通知 (並べるパネルが見せる表示を決め直す) のあとに <see cref="Sync"/> を通す (読み込みの判定 <see cref="ReconcileActivations"/> を、
    /// 反映の途中の Changed の回し直しと同じ道で走らせる)。
    /// </summary>
    public void ApplySpotlight()
    {
        if (IsSpotlight == Settings.Panes.Spotlight)
        {
            return;
        }
        IsSpotlight = Settings.Panes.Spotlight;
        Sync();
    }

    /// <summary>隠し項目の表示を反転し、反映して保存を頼む (右クリックの「表示」・ツールバーの「表示形式」・コマンド <c>view.toggleHidden</c>)。</summary>
    public void ToggleShowHidden()
    {
        Settings.List.ShowHidden = !Settings.List.ShowHidden;
        ApplyShowHidden();
        RequestSettingsSave();
    }

    /// <summary>
    /// 設定を保存してほしいと知らせる (<see cref="SettingsSaveRequested"/>)。設定画面の外で設定を変えた入口 (隠し項目の切り替え、
    /// ツリーの表示 / 左ペインの切り替え) は、直接 <see cref="Services.SettingsSaver"/> を呼ばずにこれを使う: 開いている設定画面も同じ知らせで項目を読み直す。
    /// </summary>
    internal void RequestSettingsSave() => SettingsSaveRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// いま左ペインを出すか (R07、設計書 5.2)。App の中で答えるのはここだけ: 窓の出し入れ (<see cref="MainWindow"/>)、ツールバーの印、切り替えが読む。
    /// </summary>
    public bool SidePaneShown => SidePaneVisibility.Shown(Settings.Features.Tree, Settings.Tree.PerGroupVisible, ActiveGroup?.Model.SideVisible, Settings.Tree.Visible);

    /// <summary>
    /// view.toggleTree の書き込み (設計書 5.3): 機能「フォルダーツリー」がオフなら何も書かない。親タブごとがオンなら今の親タブに「今の答えの逆」を覚える
    /// (<c>tree.visible</c> は変えない)。それ以外は <c>tree.visible</c> を反転する。窓への反映と保存は呼び出し側 (<see cref="MainWindow"/>)。
    /// </summary>
    public void ToggleSidePaneVisible()
    {
        if (!Settings.Features.Tree)
        {
            return;
        }
        if (Settings.Tree.PerGroupVisible)
        {
            // 今の親タブが無い間は、何も書かない (設計書 5.3)
            if (ActiveGroup is { } g)
            {
                Guard(() => Service.SetSideVisible(g.Model, !SidePaneShown));
            }
            return;
        }
        Settings.Tree.Visible = !Settings.Tree.Visible;
    }

    /// <summary>
    /// 親タブが確定したあと、アクティブなペインの知らせより前に上げる (左ペインの答えを、ツリーの追従より先に当てるため。設計書 5.3)。
    /// 作業場の置き換えの途中 (<see cref="ActiveGroup"/> が null) では上げない。
    /// </summary>
    public event EventHandler? SidePaneCheckRequested;

    /// <summary>
    /// 既知フォルダーの表が入った (起動のあとの 1 回、UI スレッド。J06): 開いているタブ (全部の親タブ)・その一覧の行・お気に入り・ツリーの行の
    /// アイコンを引き直す (同じフォルダーはどこでも同じ絵。設計書 4.3)。
    /// </summary>
    private void OnKnownFoldersChanged()
    {
        foreach (var tab in AllTabs())
        {
            tab.RefreshKnownFolderIcon();
            tab.List?.RefreshKnownFolderIcons();
        }
        Favorites.RefreshKnownFolderIcons();
        Tree.RefreshKnownFolderIcons();
    }

    /// <summary>
    /// 切り取りの印が変わった (<see cref="CutMarkService.Changed"/>。UI スレッド。N01): 開いているタブ (全部の親タブ) の一覧へ配る
    /// (一覧には解除の口が無いので、一覧がイベントを直接つかまない。見えていない一覧は、次に見える時に当て直す)。
    /// </summary>
    private void OnCutMarksChanged()
    {
        foreach (var tab in AllTabs())
        {
            tab.List?.OnCutMarksChanged();
        }
    }

    internal PaneViewModel PaneFor(PaneModel model) =>
        GetOrCreate(_paneVms, _seenPanes, model.Id, () => new PaneViewModel(this, model));

    internal TabViewModel TabFor(TabModel model) =>
        GetOrCreate(_tabVms, _seenTabs, model.Id, () => new TabViewModel(model, Service, this));

    /// <summary>
    /// Id で使い回す。同じ Sync の中で同じ Id が 2 回出たら (取り込んだデータの重複など)、
    /// 2 つ目以降は使い回さずに新しく作る (同じインスタンスを 2 か所に置かない)。
    /// </summary>
    private static T GetOrCreate<T>(Dictionary<Guid, T> cache, HashSet<Guid> seen, Guid id, Func<T> create)
    {
        if (!seen.Add(id))
        {
            return create();
        }
        if (!cache.TryGetValue(id, out var vm))
        {
            vm = create();
            cache[id] = vm;
        }
        return vm;
    }

    private static void Prune<T>(Dictionary<Guid, T> cache, HashSet<Guid> seen)
    {
        if (cache.Count == seen.Count)
        {
            return;
        }
        foreach (var id in cache.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            cache.Remove(id);
        }
    }

    private void StepGroup(int delta)
    {
        var groups = Service.Workspace.Groups;
        if (groups.Count < 2)
        {
            return;
        }
        var next = ((Service.Workspace.ActiveGroupIndex + delta) % groups.Count + groups.Count) % groups.Count;
        Guard(() => Service.ActivateGroup(groups[next]));
    }

    /// <summary>
    /// 作業場を丸ごと置き換えて (復元ポイントから戻す、Task 22)、グループ・ペイン・タブの ViewModel を作り直す。UI スレッドで呼ぶ。
    /// 順: 表示中の一覧をすべて Deactivate (ワーカーの列に入る) → <see cref="WorkspaceService.Replace"/> (この間の Changed では
    /// 差分の Sync をしない: 古い ViewModel を新しいモデルに寄せない) → ViewModel の表をすべて捨てる → <see cref="Sync"/> で組み直す。
    /// 組み直しの Sync が、アクティブなグループの見えているタブを新しい一覧で Activate する (列挙はワーカー。前の Deactivate の後に並ぶ)。
    /// バー (お気に入り・ツリー・ステータスバー) も同じ Sync で新しい作業場に合わせる。サービスはつないだまま (Attach し直さない)。
    /// </summary>
    /// <para>
    /// 画面の作り直し (Sync) まで含めて 1 つの単位 (<see cref="WorkspaceSwap"/>。Task 6 D3): 作り直しが例外を出したら、控えた元の作業場へ戻して
    /// 作り直し直し、<see cref="WorkspaceRolledBackException"/> を投げる (戻した作業場は Changed で保存され、入ってきた物の保存の予約を上書きする)。
    /// 戻すのにも失敗したら、両方の例外を AggregateException で投げる。
    /// </para>
    public void ReloadWorkspace(Workspace restored)
    {
        ArgumentNullException.ThrowIfNull(restored);
        // 今の状態 (表示中の一覧も) に触る前に、入ってきた物を写しの上で検査して直す (Task 6 A5)。使えなければ何も変えずに投げる
        var check = WorkspaceCheck.Prepare(restored);
        if (check.Workspace is not { } clean)
        {
            throw new InvalidWorkspaceException(check.Problem ?? "作業場の形が正しくありません");
        }
        // 表示中の一覧が待たせている保存 (絞り込みの 400 ms) を作業場へ書いてから、元の作業場を控える (Task 6 N5。控えた元に入る)
        FlushPendingViewSaves();
        WorkspaceSwap.Run(Service.Workspace, clean, ReplaceModelAndDropViews, Sync);
    }

    // 表示中の一覧を止め、モデルを入れ替え (この間の Changed では差分の Sync をしない)、ViewModel の表をすべて捨てる
    private void ReplaceModelAndDropViews(Workspace incoming)
    {
        foreach (var entry in _activated.Values)
        {
            entry.Tab.List?.Deactivate();
        }
        _activated.Clear();
        _lists.Clear();

        _reloading = true;
        try
        {
            Service.Replace(incoming);
        }
        finally
        {
            _reloading = false;
        }

        _groupVms.Clear();
        _paneVms.Clear();
        _tabVms.Clear();
        ActiveGroup = null;
        Groups.Clear();
    }

    private bool _reloading;

    private void OnServiceChanged()
    {
        if (_reloading)
        {
            return;
        }
        if (_dispatcher.CheckAccess())
        {
            Sync();
        }
        else
        {
            _dispatcher.BeginInvoke(Sync);
        }
    }
}
