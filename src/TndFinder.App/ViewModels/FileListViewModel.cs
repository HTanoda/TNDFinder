using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Clipboard;
using TndFinder.Core.Dialogs;
using TndFinder.Core.Import;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;
using TndFinder.Core.Startup;
using TndFinder.Core.Undo;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>
/// タブ 1 つの一覧 (<see cref="TabViewModel.List"/>。最初に Activate したときに作る)。
/// <para>
/// 流れ: <see cref="MainViewModel"/> が見えているタブを <see cref="Activate"/> / <see cref="Deactivate"/> する →
/// <see cref="FolderListingService.Updated"/> (ワーカーのスレッド) が <see cref="OnListingUpdated"/> に届く →
/// 今の回 (タブ ID とパス) に合うものだけ受け取り、絞り込み・並べ替え・行の ViewModel 作りを UI の外で行う →
/// <see cref="Dispatcher.InvokeAsync(Action, DispatcherPriority)"/> (Background) で <see cref="Items"/> を一括で差し替える。
/// 途中で新しい一覧・絞り込み・並べ替えが来たら、古い組み立ては捨てる (番号 <c>_version</c>)。
/// </para>
/// <para>
/// 行の ViewModel は parsing name で使い回す (読み直しでアイコンがちらつかない)。並びも中身も同じなら Items は差し替えない
/// (スクロール位置と選択が動かない)。アイコンは差し替えのあと、見えている行を先に、残りを後から 1 件ずつ引く。
/// root が切断中の一覧ではアイコンを引かない。
/// </para>
/// <para>UI スレッドはファイル・ネットワークに触れない (一覧・プローブ・アイコン・ファイル操作はすべてサービス / ワーカー経由)。</para>
/// </summary>
public sealed partial class FileListViewModel : ObservableObject
{
    private const string Module = "list";
    private const string NewFolderName = "新しいフォルダー";
    private static readonly TimeSpan OpenProbeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>背景メニューの verb のあと、新しい項目を待つ時間 (<see cref="ExpectNewItem"/>)。</summary>
    private static readonly TimeSpan NewItemWindow = TimeSpan.FromSeconds(3);

    private readonly MainViewModel _main;
    private readonly TabViewModel _tab;
    private readonly AppServices _services;
    private readonly Dispatcher _dispatcher;
    private readonly ConcurrentQueue<FileItemViewModel> _iconPriority = new();

    private volatile bool _active;
    private volatile string? _expectedKey;
    private string _expectedPath = "";
    private TabListing? _latest;
    private TabListing? _listing;
    private int _version;
    private Query _query;
    private Dictionary<string, FileItemViewModel> _all = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _iconCts;
    private string? _viewPath;
    private bool _suppressRebuild;
    private PendingSelect? _pendingSelect;
    // 選択の持ち主 (R08。設計書 2026-12-03 の 5.5): 出した順の番号と、最後に _pendingSelect を書いた操作の番号。UI スレッドだけが触る
    private long _selectTicket;
    private long _selectWrittenBy;
    private NewItemWatch? _newItemWatch;
    private bool _pasteRunning;
    private string? _openBanner;
    private string? _folderParsingName;
    private string? _resolvedFor;
    private bool _restoringFilter;
    private DispatcherTimer? _filterSaveTimer;
    private int _hiddenCount;
    private bool _builtWithFilter;
    private List<object>? _groupRows;

    /// <summary>今の反映で、畳んだグループのために Rows から外した項目と、そのグループのキー (畳んだ物が無ければ null)。UI スレッド。</summary>
    private Dictionary<FileItemViewModel, string>? _folded;

    /// <summary>畳んだグループを開いたあとの反映で、見える位置へ送る項目 (<see cref="BeginRename"/> が控える)。UI スレッド。</summary>
    private FileItemViewModel? _scrollAfterReveal;

    // 計測 (tab.activate = 押してから最初の一覧を反映するまで)
    private long _activatedAt;
    private bool _firstApplied;
    private bool _firstItemsRecorded;

    [ObservableProperty]
    private ObservableCollection<FileItemViewModel> _items = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private ListingStatus _status = ListingStatus.Empty;

    /// <summary>一覧の上の帯 (切断・不在・失敗)。無ければ null。</summary>
    [ObservableProperty]
    private string? _banner;

    /// <summary>不在の帯に「親フォルダへ」「履歴から選ぶ」を出す。</summary>
    [ObservableProperty]
    private bool _showNotFoundActions;

    /// <summary>一覧が空のときの案内 (読み込み中 / 空のフォルダー / 一致なし)。</summary>
    [ObservableProperty]
    private string? _placeholderText;

    [ObservableProperty]
    private string _filterText = "";

    [ObservableProperty]
    private ViewMode _mode = ViewMode.Details;

    [ObservableProperty]
    private string _sortColumn = ListingColumns.Name;

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private IReadOnlyList<ColumnSpec> _columns = ListingColumns.Defaults;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private long _selectedBytes;

    public FileListViewModel(MainViewModel main, TabViewModel tab, AppServices services)
    {
        _main = main;
        _tab = tab;
        _services = services;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _query = new Query("", ListingColumns.Name, false, main.Settings.List.ShowHidden, tab.Model.GroupBy, CollapsedOf(tab.Model));
    }

    /// <summary>フィルタ欄にフォーカスを移してほしい (list.filter)。</summary>
    public event EventHandler? FocusFilterRequested;

    /// <summary>この行が見えるようにスクロールしてほしい (名前の変更の開始など)。</summary>
    public event EventHandler<FileItemViewModel>? ScrollIntoViewRequested;

    /// <summary>Items を差し替えた (または中身を更新した)。View は選択とスクロール位置を戻す。</summary>
    public event EventHandler<ItemsAppliedEventArgs>? ItemsApplied;

    /// <summary>
    /// アイコンの読み込みを始めた (反映のたび。前の読み込みと優先は捨ててある)。項目が入れ替わらない反映では <see cref="ItemsApplied"/> が来ないので、
    /// View が見えている行を先にしたいとき (隠れていた表示が見えた直後) はこれを待って <see cref="PrioritizeIcons"/> を呼ぶ。UI スレッド。
    /// </summary>
    public event EventHandler? IconsStarted;

    /// <summary>「履歴から選ぶ」(戻るボタンの履歴メニュー。Task 18 のパンくずが受ける)。</summary>
    public event EventHandler? HistoryMenuRequested;

    public TabViewModel Tab => _tab;

    public MainViewModel Main => _main;

    public AppServices Services => _services;

    public bool IsActive => _active;

    /// <summary>
    /// 表示の世代: 表示した (<see cref="Activate"/>。別のフォルダーへの移動を含む)・隠した (<see cref="Deactivate"/>) たびに進む。UI スレッドだけが読み書きする。
    /// 待ちのあとに「始めたときと同じ表示か」を見るのに使う (Task 5 F2・F3。A → B → A と戻っても、待つ前の頼みは古いもの)。
    /// </summary>
    internal int ViewGeneration => _viewGeneration;

    private int _viewGeneration;

    /// <summary>今の一覧のパス (Activate したときの IntendedPath)。</summary>
    public string Path => _expectedPath;

    /// <summary>最後のスクロール位置 (View の状態。タブを行き来したとき・ペインが作り直されたときに戻す)。</summary>
    internal double SavedOffset { get; set; }

    /// <summary>今の選択 (View が SelectionChanged で入れる)。</summary>
    public IReadOnlyList<FileItemViewModel> SelectedItems { get; private set; } = Array.Empty<FileItemViewModel>();

    /// <summary>
    /// このフォルダーのシェルの名前 (背景の右クリック・ドロップ先・「パスのコピー」)。PC は CLSID、デスクトップなどは実パス。
    /// Activate のときに決めたフィールドを読むだけ。ファイルシステムのパスはその場で正規形に、特別な場所 (デスクトップ・ダウンロードなど) は
    /// ワーカーで解決してから入る (UI スレッドで既知フォルダーを引かない)。最初の解決までは null。パスが前回の解決から変わっていなければ
    /// Activate し直しても解決済みの値を保つ。変わると UI スレッドで PropertyChanged (<see cref="FolderParsingName"/> と <see cref="CanModify"/>) を出す。
    /// </summary>
    public string? FolderParsingName => Volatile.Read(ref _folderParsingName);

    /// <summary>ファイルシステムのフォルダーで、届く状態か (名前の変更・削除・新しいフォルダーができる)。</summary>
    public bool CanModify => FolderParsingName is { } f && IsFileSystemPath(f) && Status is not (ListingStatus.Disconnected or ListingStatus.NotFound or ListingStatus.Empty) && !IsRootDown;

    /// <summary>root が切断中 (監視役の判定)。シェルのメニューやアイコンでネットワークに触れないための判定。</summary>
    public bool IsRootDown => _services.Drives.StateOf(_expectedPath) is DriveState.Disconnected or DriveState.Reconnecting;

    // ---- 表示 (MainViewModel から) ----

    /// <summary>このタブを表示した。UI スレッドで呼ぶ。</summary>
    internal void Activate(string path)
    {
        using var scope = UiScope.Enter(UiScopes.ListActivate);
        var tabModel = _tab.Model;
        var firstTime = _viewPath is null;
        var pathChanged = !SamePath(_viewPath ?? path, path);
        _active = true;
        _viewGeneration++;
        _expectedPath = path;
        _expectedKey = KeyOf(path);
        _openBanner = null;
        _activatedAt = Stopwatch.GetTimestamp();
        _firstApplied = false;
        _firstItemsRecorded = false;
        if (pathChanged)
        {
            _newItemWatch = null;
            // 前のフォルダーの絞り込みは持ち越さない。新しい一覧が届くまで (数十 ms) は前の行を見せたまま「読み込み中」にする
            // (空にするとちらつく)。
            _suppressRebuild = true;
            FilterText = "";
            _suppressRebuild = false;
            Status = ListingStatus.Loading;
            _tab.Status = ListingStatus.Loading;
            Banner = null;
            ShowNotFoundActions = false;
            // 上へ・戻る・パンくずで祖先へ移った (W01): 来たフォルダーを選ぶ (エクスプローラーと同じ)。作成のあとの選択と同じ控えに乗せる
            _pendingSelect = _viewPath is { } from && PathNormalizer.ChildToward(path, from) is { } came
                ? new PendingSelect(came, Rename: false, _viewGeneration, FromNavigation: true)
                : null;
        }
        if (firstTime)
        {
            // タブの絞り込みは作業場に残る (フォルダーごとの記憶には入れない)。ApplyView がタブの View を書き直す前に戻す。
            _restoringFilter = true;
            _suppressRebuild = true;
            FilterText = tabModel.View?.Filter ?? "";
            _suppressRebuild = false;
            _restoringFilter = false;
            ApplyView(tabModel.View, save: false);
        }
        _viewPath = path;
        OnPropertyChanged(nameof(Path));
        // 切り取りの印 (N01): 見えていない間に印が変わっていたら、今の項目 (次の一覧が届くまで見せる行) に当て直す
        ApplyCutMarks(_all.Values, force: false);

        // フォルダーの parsing name: ファイルシステムのパスはここで (文字列の処理だけ)、特別な場所はワーカーで解決する。
        // 特別な場所でパスが前回の解決から変わっていなければ、解決済みの値をそのまま使う (Activate のたびに null に戻さない)。
        var key = KeyOf(path);
        var quick = FileSystemFolderOf(path);
        var keepResolved = quick is null && _folderParsingName is not null
            && string.Equals(_resolvedFor, key, StringComparison.OrdinalIgnoreCase);
        var resolve = quick is null && !keepResolved;
        if (!keepResolved)
        {
            SetFolderParsingName(quick, quick is null ? null : key);
        }

        // 表示していない間に自分の操作で変わったと分かっているなら、キャッシュを使わずに読み直す
        var fresh = _tab.NeedsRefresh;
        _tab.NeedsRefresh = false;

        var memory = _services.ViewMemory;
        var lookUp = memory is not null && (firstTime || pathChanged);
        _services.Post(() =>
        {
            if (resolve)
            {
                string? resolved = null;
                try
                {
                    resolved = FolderParsingNameOf(path);
                }
                catch (Exception ex) when (ex is ExternalException or IOException or ArgumentException)
                {
                    _services.Log.Warn(Module, $"特別な場所を解決できませんでした ({ex.GetType().Name})");
                }
                _dispatcher.InvokeAsync(() =>
                {
                    if (SamePath(_expectedPath, path))
                    {
                        SetFolderParsingName(resolved, resolved is null ? null : key);
                        if (_active)
                        {
                            // 見張り (特別な場所の実パス) を付け直す
                            _main.OnListFolderResolved(this);
                        }
                    }
                }, DispatcherPriority.Background);
            }
            if (lookUp)
            {
                ViewSettings? found = null;
                try
                {
                    found = memory!.Find(key);
                }
                catch (Exception ex)
                {
                    _services.Log.Error(Module, "表示設定の記憶を読めませんでした", ex);
                }
                if (found is not null || pathChanged)
                {
                    var view = found;
                    _dispatcher.InvokeAsync(() =>
                    {
                        if (_active && SamePath(_expectedPath, path))
                        {
                            ApplyView(view ?? DefaultView(), save: false);
                        }
                    }, DispatcherPriority.Background);
                }
            }
            _services.Listing.Activate(tabModel, fresh);
        });
    }

    /// <summary>
    /// <see cref="FolderParsingName"/> を入れ替え、変わったら <see cref="FolderParsingName"/> と <see cref="CanModify"/> の変更を知らせる。
    /// <paramref name="resolvedFor"/> はその値を求めたパスの正規形 (解決できなかったときは null = 次の Activate で解決し直す)。UI スレッドで呼ぶ。
    /// </summary>
    private void SetFolderParsingName(string? value, string? resolvedFor)
    {
        _resolvedFor = resolvedFor;
        var old = Volatile.Read(ref _folderParsingName);
        if (string.Equals(old, value, StringComparison.Ordinal))
        {
            return;
        }
        Volatile.Write(ref _folderParsingName, value);
        OnPropertyChanged(nameof(FolderParsingName));
        OnPropertyChanged(nameof(CanModify));
        OnPropertyChanged(nameof(CanGroup));
        OnPropertyChanged(nameof(CanCollapseGroups));
    }

    /// <summary>このタブを隠した。UI スレッドで呼ぶ。今の Items は残す (次に表示したとき、読み直しまでそれを見せる)。</summary>
    internal void Deactivate()
    {
        if (!_active)
        {
            return;
        }
        _active = false;
        _viewGeneration++;
        _expectedKey = null;
        _newItemWatch = null;
        CancelIcons();
        var id = _tab.Id;
        _services.Post(() => _services.Listing.Deactivate(id));
    }

    /// <summary>F5 / 更新。表示していなければ何もしない (表示したときに読み直す)。</summary>
    public void Refresh()
    {
        if (!_active)
        {
            return;
        }
        var tabModel = _tab.Model;
        _openBanner = null;
        RefreshRequests++;
        _services.Post(() => _services.Listing.Refresh(tabModel));
    }

    /// <summary>
    /// 自分のファイル操作のあと: このフォルダーと <paramref name="folders"/> を表示しているすべてのタブを読み直す
    /// (<see cref="MainViewModel.RefreshFoldersAfterOperation"/>)。この一覧が含まれなかったとき (パスの綴りが一致しないなど) も自分は読み直す。
    /// </summary>
    internal void RefreshAfterOperation(IEnumerable<string> folders) => RefreshAfter(folders, twice: false);

    /// <summary>
    /// 次の読み直しの反映で <paramref name="fullPath"/> の項目を選ぶ (名前の変更には入らない)。<paramref name="generation"/> は操作を出した時点の
    /// <see cref="ViewGeneration"/> (今と違えば、反映が選ばずに捨てる。作成・名前の変更のあとの選択と同じ仕組み)。「元に戻す」(0.3.0 Task 9) が使う。UI スレッド。
    /// </summary>
    internal void SelectAfterOperation(string fullPath, int generation) =>
        _pendingSelect = new PendingSelect(fullPath, Rename: false, generation);

    /// <summary>
    /// ドラッグ元としてのドラッグが終わった (<c>DoDragDrop</c> から戻った) あと: 効果によらず、項目のフォルダーとこのフォルダーを表示している
    /// すべてのタブを今と 1.5 秒後の 2 回読み直す (最適化された移動ではシェルの先が移動して NONE を返し、操作は非同期に続きうるため)。
    /// </summary>
    internal void RefreshAfterDragSource(IEnumerable<string> folders) => RefreshAfter(folders, twice: true);

    private void RefreshAfter(IEnumerable<string> folders, bool twice)
    {
        var all = new List<string>(folders) { _expectedPath };
        if (FolderParsingName is { } f)
        {
            all.Add(f);
        }
        var hit = twice ? _main.RefreshNowAndLater(all) : _main.RefreshFoldersAfterOperation(all);
        if (!hit.Contains(_tab.Id))
        {
            Refresh();
        }
    }

    /// <summary>まだ書いていない絞り込みの保存 (400 ms 待ち) があれば今書く (終了時、作業場の保存の前に)。UI スレッドで呼ぶ。</summary>
    internal void FlushPendingFilterSave()
    {
        if (_filterSaveTimer is { IsEnabled: true } timer)
        {
            timer.Stop();
            SaveTabView();
        }
    }

    // ---- 一覧の受け取り ----

    /// <summary><see cref="FolderListingService.Updated"/> (ワーカーのスレッド)。今の回に合わないものは捨てる。</summary>
    internal void OnListingUpdated(TabListing listing)
    {
        var key = _expectedKey;
        if (!_active || key is null || listing.TabId != _tab.Id || !string.Equals(KeyOf(listing.Path), key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        Volatile.Write(ref _latest, listing);
        Rebuild();
    }

    private void Rebuild()
    {
        // 番号を先に進めてから最新の一覧を読む (一覧の受け取りと UI の並べ替えが同時に来ても、最後の番号が最新の一覧で組む)。
        var version = Interlocked.Increment(ref _version);
        var listing = Volatile.Read(ref _latest);
        if (listing is null)
        {
            return;
        }
        var query = Volatile.Read(ref _query);
        var previous = Volatile.Read(ref _all);
        _ = Task.Run(() =>
        {
            try
            {
                var built = Build(listing, query, previous, version);
                _dispatcher.InvokeAsync(() => Apply(built), DispatcherPriority.Background);
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, "一覧を組み立てられませんでした", ex);
            }
        });
    }

    private Built Build(TabListing listing, Query query, Dictionary<string, FileItemViewModel> previous, int version)
    {
        var folder = FolderBaseOf(listing.Path);
        var folderIcon = _services.Icons.FolderIcon;
        var fileIcon = _services.Icons.FileIcon;
        var all = new Dictionary<string, FileItemViewModel>(listing.Items.Count, StringComparer.OrdinalIgnoreCase);
        var byEntry = new Dictionary<ListingEntry, FileItemViewModel>(listing.Items.Count, ReferenceEqualityComparer.Instance);
        var reused = new List<(FileItemViewModel Vm, ListingEntry Entry)>();
        foreach (var e in listing.Items)
        {
            var parsing = !string.IsNullOrEmpty(e.ParsingName) ? e.ParsingName! : System.IO.Path.Combine(folder, e.Name ?? "");
            if (previous.TryGetValue(parsing, out var vm) && vm.IsDirectory == e.IsDirectory && !all.ContainsKey(parsing))
            {
                if (!ReferenceEquals(vm.Entry, e))
                {
                    reused.Add((vm, e));
                }
            }
            else
            {
                vm = new FileItemViewModel(e, parsing, e.IsDirectory ? folderIcon : fileIcon);
                // 普通のフォルダーは汎用のフォルダーアイコンが本物 (phase 1 の ShellIconCache の規則)
                vm.HasRealIcon = e.IsDirectory && !IsSpecialName(parsing) && !IsDriveRoot(parsing);
            }
            all.TryAdd(parsing, vm);
            byEntry[e] = vm;
        }

        // 隠し項目 (0.2.4 設計 4.3): _all (全部の項目の辞書) には残し、表示の並び (Items) からだけ外す。絞り込みと並べ替えは見える項目に掛ける
        var (visible, hiddenCount) = ListingFilter.SplitHidden(listing.Items, query.ShowHidden);
        var shown = ListingFilter.Apply(visible, query.Filter);
        List<FileItemViewModel> items;
        List<object>? rows = null;
        Dictionary<FileItemViewModel, string>? folded = null;
        if (query.GroupBy is { } groupBy && ListingColumns.IsKnown(groupBy) && IsFileSystemPath(folder))
        {
            // グループ化 (0.2.4 設計 3.3): 絞り込みと隠し項目の除外のあとで振り分ける。Items は項目だけ、Rows は見出しと項目を表示の順に。
            // ファイルシステムでない場所 (「PC」など) ではグループ化しない (値はタブに残す)
            var clock = new GroupClock(_services.Clock.UtcNow, TimeZoneInfo.Local, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);
            var groups = ListingGrouper.Group(shown, groupBy, query.SortColumn, query.Descending, _services.NameComparer, clock);
            // 折りたたみ (0.2.5 設計 4.3): 絞り込み欄が空のときだけ、畳んだグループは見出しだけを Rows に入れ、項目は Items にだけ入れる
            // (数は全部の項目の数のまま)。畳んで外した項目はグループのキーと一緒に控える (見せる必要があるときに開くため)
            var canCollapse = GroupCollapse.IsActive(query.Filter);
            items = new List<FileItemViewModel>();
            rows = new List<object>();
            foreach (var g in groups)
            {
                var collapsed = canCollapse && query.Collapsed.Contains(g.Key);
                rows.Add(new GroupHeaderRow(g.Key, g.Title, g.Items.Count, collapsed, canCollapse));
                foreach (var e in g.Items)
                {
                    var vm = byEntry[e];
                    items.Add(vm);
                    if (collapsed)
                    {
                        (folded ??= new Dictionary<FileItemViewModel, string>(ReferenceEqualityComparer.Instance)).Add(vm, g.Key);
                    }
                    else
                    {
                        rows.Add(vm);
                    }
                }
            }
        }
        else
        {
            var sorted = ListingSorter.Sort(shown, query.SortColumn, query.Descending, _services.NameComparer);
            items = new List<FileItemViewModel>(sorted.Count);
            foreach (var e in sorted)
            {
                items.Add(byEntry[e]);
            }
        }
        return new Built(version, listing, items, all, reused, hiddenCount, !string.IsNullOrWhiteSpace(query.Filter), query.ShowHidden, rows, folded);
    }

    /// <summary>
    /// 既知フォルダーの行に、その絵を入れる (J06、設計書 4.3)。このフォルダーが表のどれかの親のときだけ、フォルダーの行を 1 つずつ表で引く
    /// (文字列の比較と辞書だけ。シェルにもファイルにも触れない)。このフォルダーが表のどれの親でもなければ何もしない
    /// (表を入れるのは起動のあとの 1 回だけなので、外れた行を戻す場面は無い)。UI スレッド。
    /// </summary>
    private void ApplyKnownFolderIcons(IEnumerable<FileItemViewModel> items)
    {
        var icons = _services.Icons;
        if (!icons.KnownFolders.HasChildOf(FolderParsingName ?? _expectedPath))
        {
            return;
        }
        foreach (var vm in items)
        {
            if (vm.IsDirectory)
            {
                vm.Icon = icons.Relookup(vm.ParsingName, vm.Icon, () => icons.FolderIcon);
            }
        }
    }

    /// <summary>既知フォルダーの表が入った (<see cref="IconProvider.KnownFoldersChanged"/>): 今の行のアイコンを引き直す。UI スレッド。</summary>
    internal void RefreshKnownFolderIcons() => ApplyKnownFolderIcons(Items);

    /// <summary>最後に項目へ当てた切り取りの印の通し番号 (<see cref="CutMarkService.Version"/>)。UI スレッド。</summary>
    private int _cutVersion;

    /// <summary>
    /// 切り取りの印を、<paramref name="all"/> (この一覧の全部の項目。隠れている物を含む) へ当てる (N01、設計書 4.1)。UI スレッド
    /// (<see cref="Build"/> では当てない)。<paramref name="force"/> が false なら、印が無くて通し番号も最後に当てた物と同じとき何もしない
    /// (どの項目も、すでに IsCut でない)。
    /// </summary>
    private void ApplyCutMarks(IEnumerable<FileItemViewModel> all, bool force)
    {
        var marks = _services.CutMarks;
        if (!force && marks.Mark is null && marks.Version == _cutVersion)
        {
            return;
        }
        _cutVersion = marks.Version;
        foreach (var vm in all)
        {
            vm.IsCut = marks.IsCut(vm.ParsingName);
        }
    }

    /// <summary>
    /// 切り取りの印が変わった (<see cref="CutMarkService.Changed"/>。<see cref="MainViewModel"/> が全部の一覧へ配る)。UI スレッド。
    /// 見えていない一覧は当てない (次に見える時に、<see cref="Activate"/> と <see cref="Apply"/> が通し番号の違いで当て直す)。
    /// </summary>
    internal void OnCutMarksChanged()
    {
        if (!_active)
        {
            return;
        }
        ApplyCutMarks(_all.Values, force: true);
    }

    private void Apply(Built b)
    {
        if (b.Version != Volatile.Read(ref _version) || !_active || !SamePath(b.Listing.Path, _expectedPath))
        {
            return;
        }
        using var scope = UiScope.Enter(UiScopes.ListApply);

        foreach (var (vm, entry) in b.Reused)
        {
            vm.Update(entry);
        }
        foreach (var vm in b.Items)
        {
            if (!vm.HasRealIcon && IsDriveRoot(vm.ParsingName))
            {
                vm.Icon = _services.Icons.TabIcon(vm.ParsingName);
                vm.HasRealIcon = true;
            }
        }
        ApplyKnownFolderIcons(b.Items);

        // 切り取りの印 (N01): 全部の項目に、表示の並びを入れ替える前に当てる (Build は UI スレッドの外なので、そこでは当てない)
        ApplyCutMarks(b.All.Values, force: false);

        var sameFolder = _listing is not null && SamePath(_listing.Path, b.Listing.Path);
        _all = b.All;
        _listing = b.Listing;
        _hiddenCount = b.HiddenCount;
        _builtWithFilter = b.HasFilter;
        _folded = b.Folded;
        var previousSelection = SelectedItems;
        // 差し替えの判断は項目の並びと、見出しの入った並び (Rows) の両方で行う (グループ化だけを変えたときは項目の並びが同じでも見出しが変わる)
        var itemsReplaced = !Items.SequenceEqual(b.Items, ReferenceEqualityComparer.Instance);
        var rowsReplaced = !SameRows(_groupRows, b.Rows);
        var replaced = itemsReplaced || rowsReplaced;
        ApplyCount++;
        if (replaced)
        {
            // 畳んだグループの項目の編集も取りやめる (編集中の項目のグループを畳んだとき。0.2.5 設計 4.3)
            CancelRenameOfGoneItems(b.Items, b.Folded);
            // Items を先に、Rows をあとに入れる (グループ化なしの Rows は Items と同じインスタンス)
            var rowsBefore = Rows;
            if (itemsReplaced)
            {
                Items = new ObservableCollection<FileItemViewModel>(b.Items);
            }
            _groupRows = b.Rows;
            if (!ReferenceEquals(rowsBefore, Rows))
            {
                OnPropertyChanged(nameof(Rows));
            }
        }

        if (b.Listing.Status == ListingStatus.Error && Status != ListingStatus.Error)
        {
            _services.Log.Warn(Module, $"一覧を読み込めませんでした: {PathRedactor.Tail(_expectedPath)} ({ListingFailureText.Describe(b.Listing.Message, b.Listing.ErrorCode, PathNormalizer.Classify(_expectedPath))})");
        }
        Status = b.Listing.Status;
        _tab.Status = b.Listing.Status;
        UpdateBanner();
        UpdatePlaceholder();
        // ツリーへの反映 (0.2.5 設計 3.3、L04): 表示中のタブが本物の中身を受け取ったら、並びを差し替えたかに依らず、ツリーのその行と比べさせる
        // (行が無い・読み込み済みでないなら、ツリーは名前を取り出す前に抜ける。読むのは食い違ったときだけ)
        if (b.Listing.Status == ListingStatus.Live && _main.IsDisplayedTab(_tab.Id) && FolderParsingName is { } seen && IsFileSystemPath(seen))
        {
            _main.Tree.OnListingSeen(seen, b.Listing.Items);
        }

        MatchNewItem(b.Listing);
        FileItemViewModel? select = null;
        var beginRename = false;
        // 日付付きの新しいフォルダーの頭 (控えは下で消えるので先に写す。名前の編集をその後ろから始める)
        string? renamePrefix = null;
        string? reveal = null;
        if (_pendingSelect is { } pending)
        {
            // 控えた時点と同じ表示 (世代) で、今のフォルダーがその項目の親のときだけ選ぶ (Task 5 F3。別のフォルダーの同じ名前の項目に当てない)
            if (pending.Generation != _viewGeneration || FolderParsingName is not { } here
                || !SamePath(System.IO.Path.GetDirectoryName(pending.FullPath.TrimEnd('\\')) ?? "", here))
            {
                _pendingSelect = null;
                _services.Log.Info(Module, "作成・名前の変更のあとの選択を捨てました (タブが別のフォルダーへ移ったため)");
            }
            else
            {
                select = b.Items.FirstOrDefault(i => SamePath(i.ParsingName, pending.FullPath));
                beginRename = pending.Rename;
                renamePrefix = pending.RenamePrefix;
                if (pending.FromNavigation && (select is null || b.Folded?.ContainsKey(select) == true))
                {
                    // 来たフォルダーが見えない (畳んだグループ・隠し項目・絞り込み・まだ読み込み中): 畳みを開かず、知らせもしない。
                    // 読み込み中なら控えを残して次の反映を待つ
                    select = null;
                    if (b.Listing.Status is ListingStatus.Live or ListingStatus.Error)
                    {
                        _pendingSelect = null;
                    }
                }
                else if (select is not null && b.Folded is { } folded && folded.TryGetValue(select, out var foldedKey))
                {
                    // 一覧には在るが、畳んだグループの中 (0.2.5 設計 4.3): そのグループを開いて組み立て直し、控えは残して次の反映で選ぶ
                    select = null;
                    reveal = foldedKey;
                }
                else if (select is null && HiddenItemOf(b.All, pending.FullPath, b.ShowHidden) is not null)
                {
                    // 一覧には在るが、隠し項目なので表示していない (0.2.4 設計 4.3): 選ばず、名前の変更も始めず、1 回知らせる。
                    // 表示する設定でも、隠し属性つきの ~ で始まるファイルは出さないので知らせる (0.2.5 設計 5.1、L03)。
                    // それ以外で表示する設定の一覧から外れた理由は絞り込みなので知らせない (下の分岐で今までどおり黙ってあきらめる。修正 2)
                    _pendingSelect = null;
                    _main.StatusBar.ShowTransient(HiddenItemNotShownStatus, 5);
                    _services.Log.Info(Module, "作成・名前の変更のあとの選択を捨てました (隠し項目のため表示していません)");
                }
                else if (select is not null || b.Listing.Status is ListingStatus.Live or ListingStatus.Error)
                {
                    _pendingSelect = null;
                }
            }
        }

        // 畳んだグループの中だった項目を見える位置へ送る頼み (前に BeginRename が控えた): 開いたあとの反映で出す。まだ畳んだ中ならあきらめる。
        // この反映の中で BeginRename が新しく控える頼みは次の反映で扱うので、BeginRename より前に見る
        if (_scrollAfterReveal is { } scroll)
        {
            _scrollAfterReveal = null;
            if (b.Items.Contains(scroll) && b.Folded?.ContainsKey(scroll) != true)
            {
                ScrollIntoViewRequested?.Invoke(this, scroll);
            }
        }

        var applied = new ItemsAppliedEventArgs(previousSelection, sameFolder, select, select is not null && beginRename);
        if (replaced || select is not null)
        {
            ItemsApplied?.Invoke(this, applied);
        }
        // 表示が「キーボード フォーカスはよその生きている要素にある」と答えたら、読み直し由来の名前の変更は始めない (選ぶだけ。最終レビュー B の FB1)
        if (select is not null && beginRename && !applied.RenameDeclined)
        {
            BeginRename(select, DatedFolderName.RenameSelectionStart(select.Name, renamePrefix));
        }
        if (reveal is not null && !RevealGroup(reveal))
        {
            // 開けなかった (タブの値は変わっていないのに畳んだまま): 次の反映を待っても選べないので、控えを捨てる
            _pendingSelect = null;
            _services.Log.Info(Module, "作成・名前の変更のあとの選択を捨てました (畳んだグループを開けなかったため)");
        }

        StartIcons();
        RecordPerf(b);
    }

    private void RecordPerf(Built b)
    {
        var key = _tab.Id.ToString("N");
        if (!_firstApplied)
        {
            _firstApplied = true;
            _services.Perf.Record(PerfOps.TabActivate, key, Stopwatch.GetElapsedTime(_activatedAt).TotalMilliseconds);
        }
        if (!_firstItemsRecorded && (b.Items.Count > 0 || b.Listing.Status is not (ListingStatus.Loading or ListingStatus.Empty)))
        {
            _firstItemsRecorded = true;
            var started = _activatedAt;
            var count = b.Items.Count;
            _services.Perf.Record(PerfOps.TabFirstItems, key + ":" + count, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            // 差し替えの配置と描画 (Render) が終わったあと (Loaded の優先度) に、最初の描画までの時間を記録する
            _dispatcher.InvokeAsync(() =>
                _services.Perf.Record(PerfOps.TabFirstPaint, key + ":" + count, Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                DispatcherPriority.Loaded);
        }
        // 起動時に見えていたタブの最初の表示 (startup.firstListing / startup.visibleListings。MainViewModel が 1 回だけ書く)
        _main.NoteStartupListing(_tab.Id, b.Listing.Status);
    }

    private void UpdateBanner()
    {
        var listing = _listing;
        ShowNotFoundActions = false;
        if (_openBanner is not null)
        {
            Banner = _openBanner;
            return;
        }
        switch (listing?.Status)
        {
            case ListingStatus.Disconnected:
                Banner = listing.Message ?? DriveLabel(_expectedPath) + " が切断されています。接続が戻ると自動で再読み込みします";
                break;
            case ListingStatus.NotFound:
                Banner = FolderListingService.NotFoundMessage;
                ShowNotFoundActions = true;
                break;
            case ListingStatus.Error:
                Banner = "このフォルダーを読み込めませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";
                break;
            default:
                Banner = null;
                break;
        }
    }

    private void UpdatePlaceholder()
    {
        var listing = _listing;
        PlaceholderText = ListPlaceholder.Text(listing?.Status, Items.Count, listing?.Items.Count ?? 0, _hiddenCount, _builtWithFilter);
    }

    /// <summary>作成・名前の変更・貼り付けのあとに選ぼうとした項目が隠し項目で、表示していないときの状態バーの 1 行 (0.2.4 設計 4.3)。</summary>
    internal const string HiddenItemNotShownStatus = "隠し項目のため表示していません";

    /// <summary>
    /// <paramref name="all"/> (全部の項目) のうち <paramref name="fullPath"/> の項目が、<paramref name="showHidden"/> の設定で一覧から外れる項目
    /// (<see cref="ItemFade.IsHiddenFromList"/>) ならそれ、それ以外は null。
    /// </summary>
    private static FileItemViewModel? HiddenItemOf(Dictionary<string, FileItemViewModel> all, string fullPath, bool showHidden)
    {
        if (!all.TryGetValue(fullPath, out var vm))
        {
            vm = all.Values.FirstOrDefault(i => SamePath(i.ParsingName, fullPath));
        }
        return vm is not null && ItemFade.IsHiddenFromList(vm.Name, vm.Attributes, vm.IsDirectory, showHidden) ? vm : null;
    }

    // ---- アイコン ----

    /// <summary>見えている行のアイコンを先に引く (View がスクロールのたびに呼ぶ)。UI スレッド。</summary>
    public void PrioritizeIcons(IEnumerable<FileItemViewModel> visible)
    {
        foreach (var vm in visible)
        {
            if (!vm.HasRealIcon)
            {
                _iconPriority.Enqueue(vm);
            }
        }
    }

    private void StartIcons()
    {
        CancelIcons();
        var listing = _listing;
        if (listing is null || listing.Status == ListingStatus.Disconnected || IsRootDown)
        {
            return;
        }
        var items = Items.Where(i => !i.HasRealIcon).ToArray();
        if (items.Length == 0)
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _iconCts = cts;
        _ = Task.Run(() => PumpIconsAsync(items, cts.Token));
        IconsStarted?.Invoke(this, EventArgs.Empty);
    }

    private void CancelIcons()
    {
        var cts = _iconCts;
        _iconCts = null;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
        _iconPriority.Clear();
    }

    private async Task PumpIconsAsync(FileItemViewModel[] items, CancellationToken ct)
    {
        try
        {
            var cache = _services.Icons.Cache;
            var done = new HashSet<FileItemViewModel>(ReferenceEqualityComparer.Instance);
            var batch = new List<(FileItemViewModel, ImageSource)>();
            var next = 0;
            while (!ct.IsCancellationRequested)
            {
                FileItemViewModel? vm = null;
                while (_iconPriority.TryDequeue(out var p))
                {
                    if (!p.HasRealIcon && done.Add(p))
                    {
                        vm = p;
                        break;
                    }
                }
                if (vm is null)
                {
                    while (next < items.Length && (items[next].HasRealIcon || done.Contains(items[next])))
                    {
                        next++;
                    }
                    if (next >= items.Length)
                    {
                        break;
                    }
                    vm = items[next++];
                    done.Add(vm);
                }

                // 特別な場所の子 (::{CLSID} のフォルダー) はファイル扱いで PIDL の絵を引く
                var isDir = vm.IsDirectory && !IsSpecialName(vm.ParsingName);
                var task = cache.GetAsync(vm.ParsingName, isDir, vm.Attributes, ct);
                if (!task.IsCompleted)
                {
                    Flush(batch, ct);
                }
                ImageSource image;
                try
                {
                    image = await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                batch.Add((vm, image));
                if (batch.Count >= 64)
                {
                    Flush(batch, ct);
                }
            }
            Flush(batch, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _services.Log.Error(Module, "アイコンを読み込めませんでした", ex);
        }
    }

    private void Flush(List<(FileItemViewModel Vm, ImageSource Icon)> batch, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return;
        }
        var copy = batch.ToArray();
        batch.Clear();
        _dispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }
            foreach (var (vm, icon) in copy)
            {
                vm.Icon = icon;
                vm.HasRealIcon = true;
            }
        }, DispatcherPriority.Background);
    }

    // ---- 絞り込み・並べ替え・表示形式 ----

    partial void OnFilterTextChanged(string value)
    {
        QueryChanged();
        OnPropertyChanged(nameof(CanCollapseGroups));
        if (_restoringFilter)
        {
            return;
        }
        // 絞り込みはタブの View に残す (打つたびに書かないよう 400 ms 待つ)。フォルダーごとの記憶には入れない。
        _filterSaveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) =>
        {
            _filterSaveTimer!.Stop();
            SaveTabView();
        }, _dispatcher);
        _filterSaveTimer.Stop();
        _filterSaveTimer.Start();
    }

    partial void OnSortColumnChanged(string value) => QueryChanged();

    partial void OnSortDescendingChanged(bool value) => QueryChanged();

    /// <summary>設定 (隠し項目の表示) が変わった: 組み立ての条件を読み直して組み立て直す (読み直しはしない)。表示していない一覧は次に表示したときに組み立て直す。</summary>
    internal void RefreshQuery() => QueryChanged();

    /// <summary>今の一覧で隠している項目の数 (確認用)。</summary>
    internal int HiddenCount => _hiddenCount;

    /// <summary>反映 (<see cref="Apply"/>) が今の組み立てを受け取った回数 (確認用。差し替えたかどうかによらず数える)。</summary>
    internal int ApplyCount { get; private set; }

    /// <summary>
    /// 画面に結ぶ並び (0.2.4 設計 3.3)。グループ化が効いていないときは <see cref="Items"/> と同じインスタンス。
    /// 効いているときは、見出し (<see cref="GroupHeaderRow"/>) と項目 (<see cref="FileItemViewModel"/>) を表示の順に並べた物
    /// (<see cref="Items"/> は項目だけ。順は Rows から見出しを除いた順)。替わったら PropertyChanged。
    /// </summary>
    public System.Collections.IList Rows => (System.Collections.IList?)_groupRows ?? Items;

    /// <summary>タブのグループ化 (列のキー。null = なし)。ファイルシステムでない場所でも値は残る (並びには効かない)。</summary>
    public string? GroupBy => _tab.Model.GroupBy;

    /// <summary>今のフォルダーがファイルシステムのフォルダーで、グループ化が効く (「PC」などの特別な場所では false)。</summary>
    public bool CanGroup => FolderParsingName is { } f && IsFileSystemPath(f);

    /// <summary>グループ化を変える (タブの値。<see cref="WorkspaceService.SetGroupBy"/>。知らない値は null)。並べ替えを変えたときと同じ道で組み立て直す (読み直さない)。</summary>
    public void SetGroupBy(string? column)
    {
        var before = _tab.Model.GroupBy;
        _main.Guard(() => _tab.Service.SetGroupBy(_tab.Model, column));
        if (string.Equals(before, _tab.Model.GroupBy, StringComparison.Ordinal))
        {
            return;
        }
        OnPropertyChanged(nameof(GroupBy));
        OnPropertyChanged(nameof(CanCollapseGroups));
        QueryChanged();
    }

    /// <summary>
    /// 見出しを畳む・開くが効く (0.2.5 設計 4.3): グループ化が効く場所で、グループ化があり、絞り込み欄が空 (<see cref="GroupCollapse.IsActive"/>)。
    /// 「なし」・特別な場所 (「PC」など)・絞り込み中は false (「すべて折りたたむ」「すべて展開」も無効)。
    /// </summary>
    public bool CanCollapseGroups => CanGroup && GroupBy is not null && GroupCollapse.IsActive(FilterText);

    /// <summary>グループ <paramref name="key"/> を畳む・開く (タブの値。<see cref="WorkspaceService.SetGroupCollapsed"/>)。変わったら組み立て直す (読み直さない)。</summary>
    public void ToggleGroup(string key)
    {
        if (!CanCollapseGroups)
        {
            return;
        }
        var collapse = !IsGroupCollapsed(key);
        var changed = false;
        _main.Guard(() => changed = _tab.Service.SetGroupCollapsed(_tab.Model, key, collapse));
        if (changed)
        {
            QueryChanged();
        }
    }

    /// <summary>
    /// すべて折りたたむ: 今の畳んだキー (今の並び) のあとに、今の Rows に在る見出しのキーのうちまだ無い物を行の順に足して置き換える
    /// (<see cref="WorkspaceService.SetCollapsedGroups"/>。全部畳んだあとにもう一度呼んでも、並びが同じなので何も変えず保存も頼まない)。
    /// </summary>
    public void CollapseAllGroups()
    {
        if (!CanCollapseGroups)
        {
            return;
        }
        var keys = new List<string>(_tab.Model.CollapsedGroups ?? new List<string>());
        var present = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var h in Rows.OfType<GroupHeaderRow>())
        {
            if (present.Add(h.Key))
            {
                keys.Add(h.Key);
            }
        }
        SetCollapsed(keys);
    }

    /// <summary>すべて展開: 畳んだキーを空にする (このフォルダーに無いグループのキーも外す)。</summary>
    public void ExpandAllGroups()
    {
        if (CanCollapseGroups)
        {
            SetCollapsed(Array.Empty<string>());
        }
    }

    private void SetCollapsed(IReadOnlyCollection<string> keys)
    {
        var changed = false;
        _main.Guard(() => changed = _tab.Service.SetCollapsedGroups(_tab.Model, keys));
        if (changed)
        {
            QueryChanged();
        }
    }

    /// <summary>グループ <paramref name="key"/> が今畳まれている (畳むのが効いていて、タブの畳んだキーに在る)。絞り込み中は false。</summary>
    public bool IsGroupCollapsed(string key) => CanCollapseGroups && _tab.Model.CollapsedGroups?.Contains(key) == true;

    /// <summary>今の <see cref="Rows"/> で、見出し <paramref name="key"/> から次の見出しの前までの項目 (畳んでいれば空。見出しが無ければ空)。</summary>
    public IReadOnlyList<FileItemViewModel> ItemsOfGroup(string key)
    {
        var found = new List<FileItemViewModel>();
        var inside = false;
        foreach (var row in Rows)
        {
            if (row is GroupHeaderRow h)
            {
                if (inside)
                {
                    break;
                }
                inside = h.Key == key;
            }
            else if (inside && row is FileItemViewModel item)
            {
                found.Add(item);
            }
        }
        return found;
    }

    /// <summary>
    /// 見せる必要のある項目が入っている畳んだグループ <paramref name="key"/> を開き (畳んだ状態からも外して保存を頼む)、組み立て直す。
    /// 組み立て直しを頼めたら true。タブの値が開いた状態にならなかったら false。
    /// </summary>
    private bool RevealGroup(string key)
    {
        _main.Guard(() => _tab.Service.SetGroupCollapsed(_tab.Model, key, false));
        if (_tab.Model.CollapsedGroups?.Contains(key) == true)
        {
            return false;
        }
        // タブの値が既に開いていた (組み立ての条件が古かった) ときも、今の値で組み立て直す
        QueryChanged();
        return true;
    }

    /// <summary>
    /// 見出しの入った並びが同じか: 両方 null、または同じ長さで、項目は同じインスタンス・見出しは同じ値
    /// (レコードの等しさなので、畳んでいるか <see cref="GroupHeaderRow.Collapsed"/> と開閉が効くか <see cref="GroupHeaderRow.CanCollapse"/> も比べる)。
    /// </summary>
    private static bool SameRows(List<object>? a, List<object>? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }
        if (a.Count != b.Count)
        {
            return false;
        }
        for (var i = 0; i < a.Count; i++)
        {
            var same = (a[i], b[i]) switch
            {
                (GroupHeaderRow x, GroupHeaderRow y) => x == y,
                (FileItemViewModel x, FileItemViewModel y) => ReferenceEquals(x, y),
                _ => false,
            };
            if (!same)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 「表示」のメニュー (一覧の何もない所の右クリックの「表示」と、ツールバーの「表示形式 ▾」の共通の中身): 詳細 / 一覧 / アイコン / タイル (丸印は今の形式)、
    /// 区切り、「隠しファイルを表示」(印 = 設定の値、押すと <see cref="MainViewModel.ToggleShowHidden"/>)。
    /// </summary>
    public IReadOnlyList<CustomMenuItem> BuildViewMenu()
    {
        CustomMenuItem Choice(string text, ViewMode m) => new(text, () => SetMode(m)) { Checked = Mode == m };
        return new[]
        {
            Choice("詳細", ViewMode.Details),
            Choice("一覧", ViewMode.List),
            Choice("アイコン", ViewMode.Icons),
            Choice("タイル", ViewMode.Tiles),
            CustomMenuItem.Separator,
            new CustomMenuItem("隠しファイルを表示", _main.ToggleShowHidden) { Checked = _main.Settings.List.ShowHidden, CheckKind = MenuCheckKind.Check },
        };
    }

    private void QueryChanged()
    {
        Volatile.Write(ref _query, new Query(FilterText ?? "", SortColumn, SortDescending, _main.Settings.List.ShowHidden, _tab.Model.GroupBy, CollapsedOf(_tab.Model)));
        if (!_suppressRebuild)
        {
            Rebuild();
        }
    }

    /// <summary>列見出しのクリック: 同じ列なら向きを反転、別の列なら昇順。</summary>
    public void SortBy(string column)
    {
        if (!ListingColumns.IsKnown(column))
        {
            return;
        }
        _suppressRebuild = true;
        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = false;
        }
        _suppressRebuild = false;
        QueryChanged();
        SaveView();
    }

    public void SetSortDirection(bool descending)
    {
        if (SortDescending != descending)
        {
            SortDescending = descending;
            SaveView();
        }
    }

    public void SetMode(ViewMode mode)
    {
        if (Mode != mode)
        {
            Mode = mode;
            SaveView();
        }
    }

    /// <summary>列の幅・並びが変わった (見出しのドラッグ)。</summary>
    public void SetColumns(IReadOnlyList<ColumnSpec> columns)
    {
        if (columns.Count == 0 || columns.SequenceEqual(Columns))
        {
            return;
        }
        Columns = columns.ToArray();
        SaveView();
    }

    /// <summary>今の表示設定。<paramref name="includeFilter"/> はタブの View 用 (フォルダーごとの記憶には絞り込みを入れない)。</summary>
    private ViewSettings CurrentView(bool includeFilter) => new()
    {
        Mode = Mode,
        Columns = Columns.ToList(),
        SortColumn = SortColumn,
        SortDescending = SortDescending,
        Filter = includeFilter && !string.IsNullOrEmpty(FilterText) ? FilterText : null,
    };

    /// <summary>タブの View だけを書く (作業場に残る。Changed は中身が変わったときだけ)。</summary>
    private void SaveTabView()
    {
        var v = CurrentView(includeFilter: true);
        _main.Guard(() => _tab.Service.SetView(_tab.Model, v));
    }

    private static ViewSettings DefaultView() => new() { Mode = ViewMode.Details, Columns = ListingColumns.Defaults.ToList(), SortColumn = ListingColumns.Name };

    private void ApplyView(ViewSettings? view, bool save)
    {
        view ??= DefaultView();
        _suppressRebuild = true;
        Mode = view.Mode switch
        {
            ViewMode.Thumbnails => ViewMode.Icons,
            ViewMode m when Enum.IsDefined(m) => m,
            _ => ViewMode.Details,
        };
        var cols = (view.Columns ?? new()).Where(c => ListingColumns.IsKnown(c.PropertyKey) && c.Width > 0)
            .GroupBy(c => c.PropertyKey).Select(g => g.First()).ToList();
        if (!cols.Any(c => c.PropertyKey == ListingColumns.Name))
        {
            cols = ListingColumns.Defaults.ToList();
        }
        Columns = cols;
        SortColumn = ListingColumns.IsKnown(view.SortColumn) ? view.SortColumn : ListingColumns.Name;
        SortDescending = view.SortDescending;
        _suppressRebuild = false;
        QueryChanged();
        // タブにも持たせる (作業場の保存で残る)。記憶 (folder_view_memory) へは利用者が変えたときだけ書く。
        SaveTabView();
        if (save)
        {
            SaveView();
        }
    }

    private void SaveView()
    {
        SaveTabView();
        var v = CurrentView(includeFilter: false);
        var memory = _services.ViewMemory;
        var path = _expectedPath;
        if (memory is null || string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        var m = new FolderViewMemory(KeyOf(path), v, _services.Clock.UtcNow);
        _services.Post(() => memory.Upsert(m));
    }

    // ---- 選択 ----

    /// <summary>View の SelectionChanged から。UI スレッド。</summary>
    public void SetSelection(IReadOnlyList<FileItemViewModel> selected)
    {
        SelectedItems = selected;
        SelectedCount = selected.Count;
        long bytes = 0;
        foreach (var i in selected)
        {
            if (!i.IsDirectory)
            {
                bytes += i.Size;
            }
        }
        SelectedBytes = bytes;
    }

    // ---- コマンド ----

    public void FocusFilter() => FocusFilterRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 開く。フォルダー → このタブで移動 (ロック中は WorkspaceService が新しいタブで開く)。ファイル → シェルの既定の動作。
    /// 一覧が Stale / Disconnected のときは先にプローブし (2 秒)、届かなければ帯で知らせて開かない。
    /// </summary>
    public Task OpenAsync(FileItemViewModel item) => OpenAsync(item, _viewGeneration);

    /// <param name="item">開く項目。</param>
    /// <param name="generation">押した時点の表示の世代 (複数選択の Enter は頭で 1 回控えた値を渡す。最終レビュー B の FB5)。</param>
    private async Task OpenAsync(FileItemViewModel item, int generation)
    {
        if (!_active || generation != _viewGeneration)
        {
            return;
        }
        if (!await EnsureReachableAsync(item.ParsingName).ConfigureAwait(true))
        {
            return;
        }
        if (!_active || generation != _viewGeneration)
        {
            // 確認の間にタブが別のフォルダーへ移った・隠れた (修正 T5): 移ったばかりのタブを引き戻さない・見ていない項目を開かない
            _services.Log.Info(Module, "開く前の確認の間に表示が変わったため、開きませんでした");
            return;
        }
        if (item.IsDirectory)
        {
            var target = item.ParsingName;
            _main.Guard(() => _tab.Service.Navigate(_tab.Model, target));
            return;
        }
        if (await LinkedFolderAsync(item).ConfigureAwait(true) is { } linked)
        {
            // フォルダーへのショートカット (W02): エクスプローラーを開かず、このタブで移る
            if (_active && generation == _viewGeneration)
            {
                _main.Guard(() => _tab.Service.Navigate(_tab.Model, linked));
            }
            return;
        }
        try
        {
            // シェルに任せる (関連付け・失敗時の案内はエクスプローラーと同じ)。ShellLaunch は UI スレッド (STA) から呼ぶ契約。
            if (LaunchOverride is { } launch)
            {
                launch(item.ParsingName);
            }
            else
            {
                ShellLaunch.Open(item.ParsingName);
            }
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException)
        {
            _services.Log.Warn(Module, $"開けませんでした: {PathRedactor.Tail(item.ParsingName)} ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// Enter: 1 つならそれを開く。複数なら、フォルダーは新しいタブ (背景)、ファイルはそれぞれ開く。
    /// 表示の世代は頭で 1 回控え、各項目の前と後で比べる (最終レビュー B の FB5: 途中の確認の間にタブが別のフォルダーへ移った・隠れたら、残りを開かない)。
    /// </summary>
    public async Task OpenSelectionAsync()
    {
        var generation = _viewGeneration;
        var sel = SelectedItems.ToArray();
        if (sel.Length == 1)
        {
            await OpenAsync(sel[0], generation).ConfigureAwait(true);
            return;
        }
        foreach (var i in sel)
        {
            if (!_active || generation != _viewGeneration)
            {
                _services.Log.Info(Module, "複数の項目を開く途中で表示が変わったため、残りは開きませんでした");
                return;
            }
            if (i.IsDirectory)
            {
                OpenInNewTab(i, activate: false);
            }
            else if (await LinkedFolderAsync(i).ConfigureAwait(true) is { } linked)
            {
                // フォルダーへのショートカット (W02): フォルダーと同じく背景の新しいタブ
                if (_active && generation == _viewGeneration && _main.PaneOf(_tab) is { } pane)
                {
                    _main.Guard(() => _tab.Service.OpenTab(pane.Model, linked, false));
                }
            }
            else
            {
                await OpenAsync(i, generation).ConfigureAwait(true);
            }
        }
    }

    /// <summary>.lnk の行き先がフォルダーならそのパス (W02)。リンクのファイルを読むので UI スレッドの外で。.lnk でなければすぐ null。</summary>
    private static Task<string?> LinkedFolderAsync(FileItemViewModel item)
    {
        var path = item.ParsingName;
        return path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? Task.Run(() => ShellLaunch.LinkedFolderOf(path))
            : Task.FromResult<string?>(null);
    }

    /// <summary>
    /// フォルダーを同じペインの新しいタブで開く。<paramref name="activate"/>: メニューの「新しいタブで開く」は true (前面。
    /// 複数なら実際に開いた最初の 1 枚だけ)、中クリックと Enter (複数選択) は false (背景)。true = タブを開いた。
    /// </summary>
    public bool OpenInNewTab(FileItemViewModel item, bool activate)
    {
        if (!item.IsDirectory)
        {
            return false;
        }
        var pane = _main.PaneOf(_tab);
        if (pane is null)
        {
            return false;
        }
        var target = item.ParsingName;
        var opened = false;
        _main.Guard(() =>
        {
            _tab.Service.OpenTab(pane.Model, target, activate);
            opened = true;
        });
        return opened;
    }

    /// <summary>不在の帯の「親フォルダへ」。</summary>
    public void GoToParent() => _main.Guard(() => _tab.Service.GoUp(_tab.Model));

    /// <summary>不在の帯の「履歴から選ぶ」。</summary>
    public void ChooseFromHistory()
    {
        // BreadcrumbViewModel が購読し、パンくずの戻るボタンに履歴メニューを開く
        HistoryMenuRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 名前の変更を始める (F2、メニューの「名前の変更」)。項目を省略すると選択の先頭。<paramref name="selectionStart"/> は、
    /// 名前の編集の欄で選ぶ範囲の始まり (日付付きの新しいフォルダーでは日付の頭の長さ。0 なら今までどおり)。
    /// </summary>
    public void BeginRename(FileItemViewModel? item = null, int selectionStart = 0)
    {
        item ??= SelectedItems.FirstOrDefault();
        if (item is null || !CanModify || !item.IsFileSystem)
        {
            return;
        }
        item.RenameSelectionStart = selectionStart;
        foreach (var other in Items)
        {
            if (other.IsEditing && !ReferenceEquals(other, item))
            {
                other.IsEditing = false;
            }
        }
        item.EditName = item.Name;
        item.IsEditing = true;
        // 畳んだグループの中の項目 (0.2.5 設計 4.3): 先にそのグループを開いて組み立て直し、見える位置へ送る頼みは開いたあとの反映で出す
        if (_folded is { } folded && folded.TryGetValue(item, out var key) && RevealGroup(key))
        {
            _scrollAfterReveal = item;
            return;
        }
        ScrollIntoViewRequested?.Invoke(this, item);
    }

    public void CancelRename(FileItemViewModel item) => item.IsEditing = false;

    /// <summary>
    /// 名前の変更の欄の Tab / Shift+Tab (0.8.1 の試用の V02。エクスプローラーと同じ): 確定して、表示の順で次 (前) の項目の名前の変更に入る。
    /// 確定した名前の変更が終わったあとの「その項目を選ぶ」は捨てる (選択と名前の変更は次の項目へ移る。あとから出した操作として選択の持ち主になる。
    /// <see cref="SetPendingSelect"/>)。次 (前) が無い・名前を変えられない項目なら、確定だけで null。戻り値 = 名前の変更に入った項目。
    /// </summary>
    public FileItemViewModel? CommitRenameAndMove(FileItemViewModel item, bool backward)
    {
        var rows = Rows.OfType<FileItemViewModel>().ToList();
        var at = rows.IndexOf(item);
        var next = at < 0 ? null : rows.ElementAtOrDefault(backward ? at - 1 : at + 1);
        _ = CommitRenameAsync(item);
        if (next is null)
        {
            return null;
        }
        BeginRename(next);
        if (!next.IsEditing)
        {
            // 次へ入れなかった (名前を変えられない項目): 確定だけ。確定のあとの「選ぶ」は、今までどおり (外部の点検 (V01〜V03) の 1)
            return null;
        }
        // 選択と名前の変更は次の項目へ移った: 控えてある「選ぶ」(ほかの操作の分、同期で終わった確定の分) と、これより前に出した操作があとで書く「選ぶ」を捨てる
        _selectWrittenBy = ++_selectTicket;
        _pendingSelect = null;
        return next;
    }

    /// <summary>
    /// 名前の変更中の項目が、読み直しで一覧から消えた (ほかの人・ほかのプログラムが削除・改名した。見張りの読み直しで起こる)。
    /// 編集は取りやめる (確定しない: 何も改名しない)。編集の欄は一覧の差し替えで捨てられ、フォーカスを失っても確定は走らない。
    /// 残っている項目の編集はそのまま (欄へのフォーカスは View が <see cref="ItemsApplied"/> で戻す)。
    /// 一覧には残るが畳んだグループに入った項目 (<paramref name="folded"/>。行が無くなる) の編集も同じく取りやめる (0.2.5 設計 4.3)。
    /// </summary>
    private void CancelRenameOfGoneItems(IReadOnlyList<FileItemViewModel> next, Dictionary<FileItemViewModel, string>? folded)
    {
        HashSet<FileItemViewModel>? kept = null;
        foreach (var item in Items)
        {
            if (!item.IsEditing)
            {
                continue;
            }
            kept ??= new HashSet<FileItemViewModel>(next, ReferenceEqualityComparer.Instance);
            if (!kept.Contains(item))
            {
                CancelRename(item);
                _services.Log.Info(Module, $"名前の変更を取りやめました (項目が一覧から消えたため): {PathRedactor.Tail(item.ParsingName)}");
            }
            else if (folded?.ContainsKey(item) == true)
            {
                CancelRenameForFold(item);
            }
        }
    }

    /// <summary>
    /// 見出しの印でグループ <paramref name="key"/> を畳む直前に呼ぶ (View の押下から。0.2.5 最終の直し W6): そのグループの名前の変更中の項目の編集を、
    /// 一覧へフォーカスを移す前に取りやめる (移したあとでは、欄がフォーカスを失って確定してしまう)。畳めないとき・もう畳んであるときは何もしない。
    /// 取りやめた項目は組み立て直し (<see cref="CancelRenameOfGoneItems"/>) では編集中でないので、ログの行は 1 つだけ。
    /// </summary>
    public void CancelRenameBeforeFold(string key)
    {
        if (!CanCollapseGroups || IsGroupCollapsed(key))
        {
            return;
        }
        foreach (var item in ItemsOfGroup(key))
        {
            if (item.IsEditing)
            {
                CancelRenameForFold(item);
            }
        }
    }

    private void CancelRenameForFold(FileItemViewModel item)
    {
        CancelRename(item);
        _services.Log.Info(Module, $"名前の変更を取りやめました (グループを畳んだため): {PathRedactor.Tail(item.ParsingName)}");
    }

    /// <summary>
    /// 欄に打ってある名前を確定すると断られる理由 (<see cref="ItemNameRules.Validate"/>)。使える名前と、名前を変えずに終わる名前 (空・今と同じ) は null。
    /// Enter の確定の前に View が見て、理由があれば確定せず、欄を開いたまま欄のそばに出す (0.2.5 の試用、2026-11-20)。
    /// 付ける名前の決め方 (<see cref="ItemNameRules.RenameTarget"/>) は <see cref="CommitRenameAsync"/> と同じ。
    /// </summary>
    public string? RenameProblem(FileItemViewModel item) =>
        ItemNameRules.RenameTarget(item.EditName, item.Name) is { } newName ? ItemNameRules.Validate(newName) : null;

    /// <summary>
    /// 名前の変更を確定する。シェルが名前を変え (失敗の案内もシェル)、終わったら読み直して新しい名前を選ぶ。
    /// 付ける名前は <see cref="ItemNameRules.RenameTarget"/> が決める (前後の空白と末尾の「.」を落とす。エクスプローラーと同じ。打ち替えていなければ何もしない)。
    /// 使えない名前 (<see cref="RenameProblem"/>) は、シェルへ渡さずに編集を終え、名前は変えない。理由はステータスバーの 1 行で知らせる
    /// (欄を離れた・表示が隠れた・窓を閉じ始めたとき)。Enter は View が先に確かめるので、ここへは使える名前で来る。
    /// </summary>
    public async Task CommitRenameAsync(FileItemViewModel item)
    {
        if (!item.IsEditing)
        {
            return;
        }
        item.IsEditing = false;
        var ops = _services.FileOps;
        if (ItemNameRules.RenameTarget(item.EditName, item.Name) is not { } newName || ops is null)
        {
            return;
        }
        if (ItemNameRules.Validate(newName) is { } reason)
        {
            // シェルの名前の変更は「:」「/」「\」を含む名前で戻ってこない (ShellFileOps.RenameReportingAsync の守りと同じ規則を、先にここで見る)
            _services.Log.Info(Module, $"名前の変更を取りやめました (使えない名前のため): {PathRedactor.Tail(item.ParsingName)}");
            // 確認の窓は出さない: ここは欄がフォーカスを失った出来事の中 (クリックやタブの切り替えの途中) や、窓を閉じる途中でも通る
            _main.StatusBar.ShowTransient(RenameRefusedNotice(reason), RenameRefusedNoticeSeconds);
            return;
        }
        // 「元に戻す」の席 (0.3.0 Task 9): シェルへ渡すと決まったここで、最初の await の前に取る。どの出口でも finally で 1 回だけ埋めるか捨てる
        var undo = _services.UndoService;
        var slot = undo.Begin();
        UndoRecord? record = null;
        try
        {
            // 出した時点の表示の世代 (F3: 終わる前に別のフォルダーへ移ったら、戻ってきた結果で移った先の行を選ばない)
            var generation = _viewGeneration;
            var ticket = ++_selectTicket;
            // シェルへ渡したか (呼び出しそのものが投げた = 渡す前。最後の直しの X1)
            var handed = false;
            try
            {
                // 帳簿で、関わりの在る前の操作 (削除中のフォルダーなど) を待つときだけ知らせる: 黙って待たせない (R08。受け口は UI スレッドへ投げられる)
                var renaming = ops.RenameReportingAsync(item.ParsingName, newName,
                    onWaiting: () => _main.StatusBar.ShowTransient(RenameWaitingStatus, 5));
                handed = true;
                var renamed = await renaming.ConfigureAwait(true);
                record = UndoService.ForRename(renamed, newName);
                if (renamed.Path is { } result)
                {
                    SetPendingSelect(ticket, new PendingSelect(result, Rename: false, generation));
                }
                else if (renamed.Failure == ShellFailure.BeforeShell)
                {
                    // シェルの操作を始める前に失敗した (項目を開けない): シェルは何も出していない (F5)
                    Dialogs.Current.Notify(RenameFailedBeforeShellNotice);
                }
            }
            catch (OperationCanceledException)
            {
                // 終了の途中 (作業用スレッドが始まる前に取り消した。閉じたときの確定など)
                _services.Log.Info(Module, "名前の変更を取りやめました (終了中)");
            }
            catch (Exception ex)
            {
                // 想定外の型の例外 (修正 T6): 黙って流さず 1 回知らせる。シェルへ渡したあとなら、名前が変わったかもしれないので印を入れる (X1)
                _services.Log.Error(Module, "名前を変更できませんでした", ex);
                if (handed)
                {
                    record = UndoService.ForUnexpected(newName);
                }
                Dialogs.Current.Notify(RenameFailedNotice);
            }
            RefreshAfterOperation(RefreshTargets.ParentsOf(new[] { item.ParsingName }));
        }
        finally
        {
            undo.End(slot, record);
        }
    }

    /// <summary>
    /// 終わった操作の「選ぶ・名前の変更に入る」を置く。並べて走った操作が出した順と逆に終わっても、あとから出した操作
    /// (<paramref name="ticket"/> の大きい方) が既に書いていたら、書かない (R08。設計書 2026-12-03 の 5.5)。
    /// </summary>
    private void SetPendingSelect(long ticket, PendingSelect select)
    {
        if (ticket < _selectWrittenBy)
        {
            return;
        }
        if (select.Generation != _viewGeneration)
        {
            // 出したあとに別のフォルダーへ移った: どうせ選ばれない控えで、移った時の「来たフォルダーを選ぶ」(W01) を上書きしない
            _services.Log.Info(Module, "作成・名前の変更のあとの選択を捨てました (タブが別のフォルダーへ移ったため)");
            return;
        }
        _selectWrittenBy = ticket;
        _pendingSelect = select;
    }

    /// <summary>日付付きの新しいフォルダー (Ctrl+Shift+D)。日付の頭は押した時点の時計で求める (前もって覚えない。0.6.0 設計 5.1)。</summary>
    public Task NewDatedFolderAsync() =>
        NewFolderAsync(DatedFolderName.Prefix(_main.Settings.List.DatedFolderPrefix, _services.Clock.UtcNow.ToLocalTime().DateTime));

    /// <summary>
    /// 新しいフォルダーを作り、読み直したあと名前の変更に入る (Ctrl+Shift+N)。<paramref name="name"/> を渡すと、その名前で作り、
    /// 名前の編集はその頭の後ろから始める (日付付きの新しいフォルダー)。null なら今までどおり「新しいフォルダー」で、名前の全体を選ぶ。
    /// </summary>
    public async Task NewFolderAsync(string? name = null)
    {
        var ops = _services.FileOps;
        if (!CanModify || ops is null)
        {
            return;
        }
        var folderName = name ?? NewFolderName;
        var generation = _viewGeneration;
        var ticket = ++_selectTicket;
        // 「元に戻す」の席 (0.3.0 Task 9): 最初の await の前に取り、finally で 1 回だけ埋めるか捨てる
        var undo = _services.UndoService;
        var slot = undo.Begin();
        UndoRecord? record = null;
        try
        {
            // シェルへ渡したか (呼び出しそのものが投げた = 渡す前。最後の直しの X1)
            var handed = false;
            try
            {
                // 「+」と同じ CreateAsync (シェルの操作は NewFolderAsync と同じ。確認用ハーネスの差し込み口 CreateOverrideForHarness を通るように)
                var creating = ops.CreateAsync(FolderParsingName!, folderName, folder: true,
                    onWaiting: () => _main.StatusBar.ShowTransient(CreateWaitingStatus, 5));
                handed = true;
                var result = await creating.ConfigureAwait(true);
                record = UndoService.ForCreate(result, folderName, folder: true);
                if (result is { Outcome: ShellOpOutcome.Done, Path: { } path })
                {
                    SetPendingSelect(ticket, new PendingSelect(path, Rename: true, generation, RenamePrefix: name));
                }
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, "新しいフォルダーを作れませんでした", ex);
                // シェルへ渡したあとの想定外の例外 (取り消しを除く): できたかもしれないので印 (X1)
                record = handed && ex is not OperationCanceledException ? UndoService.ForUnexpected(folderName) : null;
            }
            RefreshAfterOperation(Array.Empty<string>());
        }
        finally
        {
            undo.End(slot, record);
        }
    }

    /// <summary>
    /// 「+」の Popup から: <paramref name="name"/> のフォルダー (<paramref name="folder"/>) か空のファイルを作り、読み直したあと選んで
    /// 見える位置へ (名前の変更には入らない。名前は Popup で決めてある)。作成は ShellFileOps の STA ワーカー。
    /// 作れたら <see cref="ShellOpOutcome.Done"/>。利用者がシェルの確認で取りやめたら <see cref="ShellOpOutcome.Cancelled"/> (失敗ではない)。
    /// 作れない状態・失敗・結果を確かめられなかったときはそれぞれの値 (理由はログ。パスは書かない)。
    /// </summary>
    internal async Task<ShellOpOutcome> CreateItemAsync(string name, bool folder)
    {
        var ops = _services.FileOps;
        if (!CanModify || ops is null)
        {
            return ShellOpOutcome.Failed;
        }
        var outcome = ShellOpOutcome.Failed;
        var generation = _viewGeneration;
        var ticket = ++_selectTicket;
        // 「元に戻す」の席 (0.3.0 Task 9): 最初の await の前に取り、finally で 1 回だけ埋めるか捨てる
        var undo = _services.UndoService;
        var slot = undo.Begin();
        UndoRecord? record = null;
        try
        {
            // シェルへ渡したか (呼び出しそのものが投げた = 渡す前。最後の直しの X1)
            var handed = false;
            try
            {
                var creating = ops.CreateAsync(FolderParsingName!, name, folder,
                    onWaiting: () => _main.StatusBar.ShowTransient(CreateWaitingStatus, 5));
                handed = true;
                var result = await creating.ConfigureAwait(true);
                outcome = result.Outcome;
                record = UndoService.ForCreate(result, name, folder);
                if (result is { Outcome: ShellOpOutcome.Done, Path: { } path })
                {
                    SetPendingSelect(ticket, new PendingSelect(path, Rename: false, generation));
                }
            }
            catch (Exception ex)
            {
                _services.Log.Error(Module, folder ? "新しいフォルダーを作れませんでした" : "新しいファイルを作れませんでした", ex);
                // シェルへ渡したあとの想定外の例外 (取り消しを除く): できたかもしれないので印 (X1)
                record = handed && ex is not OperationCanceledException ? UndoService.ForUnexpected(name) : null;
            }
            // 失敗・中止でもシェルが途中まで作った可能性があるので読み直す
            RefreshAfterOperation(Array.Empty<string>());
        }
        finally
        {
            undo.End(slot, record);
        }
        return outcome;
    }

    /// <summary>選択を削除する (Delete はごみ箱へ、<paramref name="permanent"/> = Shift+Delete は完全に削除)。確認はアプリが出す (<see cref="DeleteItemsAsync"/>)。</summary>
    public Task DeleteAsync(bool permanent) => DeleteItemsAsync(SelectedItems.ToArray(), permanent);

    /// <summary>
    /// 項目を削除する (Delete・Shift+Delete・右クリックメニューの「削除」)。ファイルシステムの項目だけが対象。
    /// 経路 (設計 5.12): (ワーカーで) ごみ箱へ送れるかの見分け → 文言 (<see cref="DeletePrompt.Build"/>) → <see cref="Dialogs.Current"/> の確認 →
    /// はいなら見直しつきの削除 (<see cref="ShellFileOps.DeleteCheckedAsync"/>。Task 5 F1・修正 T1: シェルの作業用スレッドの上で、削除を出す直前に、押した時点の行の姿と比べ、
    /// 変わっていた・見に行けなかった・時間内に読めなかったら出さない。シェルの確認は出さない)。キャンセルならシェルの中止と同じ INFO を 1 行書いて何もしない。
    /// 削除のあとに「削除しました」とは書かない (呼び出しが戻ったことは消えた証拠ではない。一覧の読み直しが今の状態を見せる)。
    /// <para>
    /// 確認は、呼び出し元 (右クリックのメニューの処理など) が戻ってから出す (<see cref="Task.Yield"/>。どの経路でも同じ順序)。
    /// 1 つの一覧で削除が進んでいる間 (見分けの待ち・確認・シェルの削除) に来た次の削除は無視する (確認が 2 つ続いて、2 つ目が消えたパスを消しに行かない)。
    /// </para>
    /// </summary>
    internal async Task DeleteItemsAsync(IReadOnlyList<FileItemViewModel> items, bool permanent)
    {
        if (_deleteInProgress)
        {
            _services.Log.Info(Module, "削除の途中のため、次の削除の要求は無視しました");
            // 動きは変えずに知らせる (最終レビュー B の FB2。Delete を押したのに何も起きない、にしない)
            _main.StatusBar.ShowTransient(DeleteBusyStatus, 5);
            return;
        }
        _deleteInProgress = true;
        // 「元に戻す」の席 (0.3.0 Task 9): 押した時、最初の await (確認を後へ回す Yield) の前に取る。確認で取りやめた・見直しでやめた・
        // 何も消さなかったときは捨てる。どの出口でも finally で 1 回だけ
        var undo = _services.UndoService;
        UndoSlot? slot = undo.Begin();
        // 席を 1 回だけ埋めるか捨てる (シェルの操作が返った直後に、本体が呼ぶ。届かなかった出口は finally の Fill(null)。最後の直しの X1)
        void Fill(UndoRecord? record)
        {
            if (slot is { } open)
            {
                slot = null;
                undo.End(open, record);
            }
        }
        try
        {
            // 押した時点で、行が見せていた姿を控える (確認のあとの見直しで比べる。Task 5 F1。読み直しで行の値が変わる前に)
            var seen = items.Select(i => new DeleteSeen(i.IsDirectory, i.Size, i.Modified)).ToArray();
            await Task.Yield();
            await DeleteItemsCoreAsync(items, seen, permanent, Fill).ConfigureAwait(true);
        }
        finally
        {
            _deleteInProgress = false;
            Fill(null);
        }
    }

    private bool _deleteInProgress;

    /// <summary>
    /// 確認用ハーネスだけが設定する: ごみ箱へ送れるかの見分けの代わり (ワーカーで呼ばれる)。製品のコードは設定しない (既定 null = <see cref="RecycleBinProbe.CanRecycle"/>)。
    /// </summary>
    internal Func<string, bool>? RecycleProbeOverride { get; set; }

    /// <summary>
    /// 削除の本体。「元に戻す」の席は、シェルの操作が返った直後に <paramref name="fill"/> で埋める (記録・印。<see cref="UndoService.ForDelete"/>)。そのあとで知らせと読み直しを行う
    /// (帳簿を、投げうる処理の前に。最後の直しの X1)。シェルへ渡したあとの想定外の例外は印「確かめられない」。何も消さなかった・シェルへ渡す前に終わった出口は、
    /// 埋めずに返る (呼び出し元の finally が捨てる)。
    /// </summary>
    private async Task DeleteItemsCoreAsync(IReadOnlyList<FileItemViewModel> items, IReadOnlyList<DeleteSeen> seenAll, bool permanent, Action<UndoRecord?> fill)
    {
        var ops = _services.FileOps;
        var chosen = items.Select((item, index) => (Item: item, Seen: seenAll[index])).Where(x => x.Item.IsFileSystem).ToArray();
        var targets = chosen.Select(x => x.Item).ToArray();
        if (!CanModify || ops is null || targets.Length == 0)
        {
            return;
        }
        var paths = targets.Select(i => i.ParsingName).ToArray();
        var seen = chosen.Select(x => x.Seen).ToArray();
        // Shift+Delete は「送れない」。それ以外は項目のある場所の根に問い合わせる (ネットワークの根で待つことがあるのでワーカー)
        // 根を見るのは先頭の項目だけ: 選択は 1 つのフォルダーの中なので根は同じ。違う根が混ざっても、「ごみ箱へ移動」と出したなら送れなかった分はシェルの
        // WantNukeWarning が拾い、「完全に削除」と出したなら送れた分がごみ箱へ入るだけ (どちらも利用者の同意より悪い側には外れない)
        // 待つのは RecycleBinProbe.TimeLimit (1.5 秒) まで: 答えなければ「送れない」(安全な側の文言。final F5)。置いていった問い合わせは自分で終わる
        var probe = RecycleProbeOverride ?? RecycleBinProbe.CanRecycle;
        var first = paths[0];
        // 待つ前の表示 (Task 5 F2): 見分けを待つ間にタブ・フォルダー・ペインが切り替わったら、元のフォルダーの確認を切り替えた先の上に出さない
        var generation = _viewGeneration;
        var folderKey = _expectedKey;
        var activePane = _main.ActivePane;
        // 修正 T1b: フォルダーは、押した時点にフォルダーを開いて読んだ更新日時も控える (見直しで同じ読み方どうしを比べるため)。
        // 見分けと同じ待ちの中で、UI の外で読む (上限と取り消しは見直しと同じ)
        var folderIndexes = Enumerable.Range(0, targets.Length).Where(i => targets[i].IsDirectory).ToArray();
        var captureTask = folderIndexes.Length == 0
            ? Task.FromResult(Array.Empty<DeleteNow>())
            : Task.Run(() => ops.ReadAtPress(folderIndexes.Select(i => paths[i]).ToArray()));
        var recyclable = !permanent && await RecycleBinProbe.WithinLimitAsync(() => probe(first), RecycleBinProbe.TimeLimit).ConfigureAwait(true);
        var captured = await captureTask.ConfigureAwait(true);
        if (!_active || generation != _viewGeneration || !string.Equals(folderKey, _expectedKey, StringComparison.OrdinalIgnoreCase)
            || !ReferenceEquals(activePane, _main.ActivePane))
        {
            _services.Log.Info(Module, "削除の確認を出さずに取りやめました (ごみ箱の見分けを待つ間に、タブ・フォルダー・ペインが切り替わったため)");
            // Delete を押したのに何も起きない、にしない (修正 T8)
            _main.StatusBar.ShowTransient(DeleteDroppedStatus, 5);
            return;
        }
        for (var k = 0; k < folderIndexes.Length; k++)
        {
            var now = captured[k];
            if (now.Kind is DeleteNowKind.Unreachable or DeleteNowKind.TimedOut)
            {
                // 押した時点のフォルダーを確かめられなかった: 確認を出さない (確かめられない物の削除に同意を求めない)
                _services.Log.Info(Module, $"削除の確認を出さずに取りやめました (押した時点のフォルダーを確認できなかったため: {now.Kind})");
                Dialogs.Current.Notify(now.Kind == DeleteNowKind.TimedOut ? DeleteTimedOutAtPressNotice : DeleteUnreachableAtPressNotice);
                return;
            }
            if (now is { Kind: DeleteNowKind.Present, IsDirectory: true, OpenedModified: { } opened })
            {
                seen[folderIndexes[k]] = seen[folderIndexes[k]] with { OpenedModified = opened };
            }
            // 無い・ファイルに入れ替わった: 控えはそのまま (見直しが「すでにありませんでした」「変わっていた」にする)
        }
        var prompt = DeletePrompt.Build(targets.Select(i => new DeleteTarget(i.Name, i.IsDirectory, i.Attributes)).ToArray(), recyclable);
        if (prompt is null)
        {
            return;
        }
        // 持ち主はメインの窓 (見分けを待つ間に設定の窓がアクティブになっても、その窓の上に出さない)。対象の入っているフォルダーを 1 行出す (F2)
        var request = ConfirmRequest.ForDelete(prompt, targets.Length == 1 ? DetailOf(targets[0]) : null) with
        {
            Owner = Dialogs.MainOwner,
            Folder = DisplayFolderOf(first),
        };
        if (!Dialogs.Current.Confirm(request))
        {
            ops.ReportDeleteCancelled(paths);
            return;
        }

        // 削除は見直しつき (Task 5 F1・修正 T1): 控えた行の姿を仕事に持たせ、シェルの作業用スレッドの上で、前の仕事が終わったあと・削除を出す直前に見直す。
        // 確認を開いている間・列で待つ間に入れ替わった物・中身が変わったフォルダーは消さない。もう無い物だけは外して続ける
        // 表示した文言どおりのフラグ: 「ごみ箱へ移動」と出したときだけ、送れなかった項目にシェルの警告を出す (final F1。
        // 「完全に削除」と出したあとに警告を足すと、ネットワーク ドライブで確認が 2 つになる)
        ShellDeleteResult? result = null;
        // シェルへ渡したか (呼び出しそのものが投げた = 渡す前。最後の直しの X1)
        var handed = false;
        try
        {
            // 帳簿で、関わりの在る前の操作 (前の削除など) を待つときだけ知らせる (R08。受け口は UI スレッドへ投げられる)
            var deleting = ops.DeleteCheckedAsync(paths, seen, permanent, warnIfNotRecycled: recyclable,
                onWaiting: () => _main.StatusBar.ShowTransient(DeleteWaitingStatus, 5));
            handed = true;
            result = await deleting.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 終了の途中 (作業用スレッドが始まる前に取り消した)
            _services.Log.Info(Module, "削除を取りやめました (終了中)");
        }
        catch (Exception ex)
        {
            // 想定外の型の例外 (修正 T6): 黙って流さず 1 回知らせる (起きたかどうかは言わない)。シェルへ渡したあとなら、消えたかもしれないので、知らせの前に印 (X1)
            _services.Log.Error(Module, "削除できませんでした", ex);
            if (handed)
            {
                fill(UndoService.ForUnexpected(targets[0].Name, targets.Length));
            }
            Dialogs.Current.Notify(DeleteFailedNotice);
        }
        var stoppedBeforeShell = result?.Decision is { Outcome: not DeleteRecheckOutcome.Proceed };
        if (result is not null)
        {
            // シェルの操作が返った直後: ごみ箱へ送れた項目があれば記録、送れた物が無く完全に消えた物があれば印 (シェルの窓で途中で取りやめても、済んだ項目は入る。設計書 5.2)。
            // 見直しでやめた削除は何も入れない。このあとの知らせ・読み直しが投げても、席の中身は変わらない (X1)
            fill(stoppedBeforeShell ? null : UndoService.ForDelete(result, targets[0].Name));
        }
        if (result?.Decision is { Outcome: not DeleteRecheckOutcome.Proceed } stoppedDecision)
        {
            _services.Log.Info(Module, $"削除を出さずにやめました ({stoppedDecision.Outcome}: 変更 {stoppedDecision.Changed} 個、無い {stoppedDecision.Gone} 個、全 {paths.Length} 個)");
            // 読み直しを知らせの前に頼む (最終レビュー B の FB4: 知らせを読んでいる間に一覧が新しくなる。届かない (切断) こともあるので文は「読み直します」)
            RefreshAfterOperation(RefreshTargets.ParentsOf(paths));
            if (stoppedDecision.Notice is { } stopped)
            {
                Dialogs.Current.Notify(stopped);
            }
            return;
        }
        else if (result is { } done)
        {
            if (done.Failure == ShellFailure.BeforeShell)
            {
                // シェルの操作を始める前に失敗した (項目を開けない): シェルは何も出していない・何も消していない (F5)
                Dialogs.Current.Notify(DeleteFailedBeforeShellNotice);
            }
            if (done.Decision?.Notice is { } goneNotice)
            {
                _services.Log.Info(Module, $"削除の対象のうち {done.Decision.Gone} 個は確認のあとに無くなっていたので外しました");
                Dialogs.Current.Notify(goneNotice);
            }
        }
        RefreshAfterOperation(RefreshTargets.ParentsOf(paths));
    }

    /// <summary>押した時点にフォルダーを確かめられなかったときの知らせ (修正 T1b。見直しと同じ文)。</summary>
    internal static string DeleteUnreachableAtPressNotice =>
        new DeleteRecheckDecision(DeleteRecheckOutcome.AbortUnreachable, Array.Empty<int>(), 0, 0).Notice!;

    internal static string DeleteTimedOutAtPressNotice =>
        new DeleteRecheckDecision(DeleteRecheckOutcome.AbortTimedOut, Array.Empty<int>(), 0, 0).Notice!;

    /// <summary>見分けを待つ間に表示が切り替わって削除の確認を取りやめたときの、ステータスバーの 1 行 (修正 T8)。</summary>
    internal const string DeleteDroppedStatus = "表示が切り替わったため、削除の確認を取りやめました";

    /// <summary>削除の途中に来た次の削除を無視したときの、ステータスバーの 1 行 (最終レビュー B の FB2)。</summary>
    internal const string DeleteBusyStatus = "前の削除が終わるまで、次の削除は受け付けません";

    /// <summary>承認した削除が、作業用スレッドの前の仕事を待つときの、ステータスバーの 1 行 (最終レビュー B の FB2)。</summary>
    internal const string DeleteWaitingStatus = "前の操作が終わってから削除します";

    /// <summary>名前の変更・新しいフォルダー / ファイルが、作業用スレッドの前の仕事を待つときの、ステータスバーの 1 行 (R08)。</summary>
    internal const string RenameWaitingStatus = "前の操作が終わってから名前を変更します";

    internal const string CreateWaitingStatus = "前の操作が終わってから作成します";

    /// <summary>削除・名前の変更が想定外の型の例外で抜けたときの知らせ (修正 T6。起きたかどうかは言わない)。</summary>
    internal const string DeleteFailedNotice = "削除できませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    internal const string RenameFailedNotice = "名前を変更できませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    /// <summary>
    /// 使えない名前で名前の変更を確定しようとしたときの、ステータスバーの 1 行 (欄を離れた・表示が隠れた・窓を閉じ始めた。
    /// <paramref name="reason"/> は <see cref="ItemNameRules.Validate"/> の理由)。
    /// </summary>
    internal static string RenameRefusedNotice(string reason) => $"名前を変更しませんでした。{reason}";

    /// <summary><see cref="RenameRefusedNotice"/> を出しておく秒数。</summary>
    internal const double RenameRefusedNoticeSeconds = 8;

    /// <summary>削除がシェルの操作を始める前に失敗したときの知らせ (F5)。</summary>
    internal const string DeleteFailedBeforeShellNotice =
        "削除できませんでした (項目を開けませんでした)。何も削除していません。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    /// <summary>名前の変更がシェルの操作を始める前に失敗したときの知らせ (F5)。</summary>
    internal const string RenameFailedBeforeShellNotice =
        "名前を変更できませんでした (項目を開けませんでした)。名前は変わっていません。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    /// <summary>削除の確認に出す、対象の入っているフォルダー (表示用。<c>\\?\</c> を付けない。文字列の処理だけ)。</summary>
    internal static string? DisplayFolderOf(string path)
    {
        var plain = WithoutDevicePrefix(path).TrimEnd('\\');
        var parent = System.IO.Path.GetDirectoryName(plain);
        return string.IsNullOrEmpty(parent) ? null : parent;
    }

    /// <summary>1 個の削除の確認に出す見た目 (一覧が持っている値だけ。共有を読みに行かない)。</summary>
    internal static ConfirmItemDetail DetailOf(FileItemViewModel item) =>
        new(item.Icon, item.Name, item.TypeText, item.SizeText, item.ModifiedText);

    /// <summary>
    /// 選択のフルパスを 1 行に 1 つずつクリップボードへ (Ctrl+Shift+C)。選択が無ければこのフォルダー (<see cref="CurrentFolderCopyText"/>、
    /// パンくずの右クリックの「パスをコピー」と同じ文字列)。
    /// </summary>
    public void CopyPath()
    {
        if (SelectedItems.Count == 0)
        {
            CopyText(CurrentFolderCopyText());
            return;
        }
        CopyText(string.Join("\r\n", SelectedItems.Select(i => WithoutDevicePrefix(i.ParsingName))));
    }

    /// <summary>
    /// このフォルダーをコピーするときの文字列。ファイルシステムのフォルダーは表示用の正規パス (<c>\\?\</c> は付けない。デスクトップなどの
    /// 特別な場所は解決した実パス)。PC など実パスの無い場所はパンくずと同じ表示名。
    /// </summary>
    internal string CurrentFolderCopyText()
    {
        var folder = FolderParsingName ?? _expectedPath;
        if (IsFileSystemPath(WithoutDevicePrefix(folder)))
        {
            return WithoutDevicePrefix(folder);
        }
        var crumbs = BreadcrumbViewModel.BuildCrumbs(_expectedPath, BreadcrumbViewModel.LabelForSpecial);
        return crumbs.Count > 0 ? crumbs[^1].Label : _expectedPath;
    }

    /// <summary><c>\\?\C:\…</c> → <c>C:\…</c>、<c>\\?\UNC\srv\share</c> → <c>\\srv\share</c> (利用者に見せる文字列に付けない)。</summary>
    internal static string WithoutDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path[8..];
        }
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    // ---- コピー・切り取り・貼り付け (Ctrl+C / Ctrl+X / Ctrl+V、背景メニューの「貼り付け」) ----

    /// <summary>
    /// 貼り付けられる状態か: 書き込める場所 (<see cref="CanModify"/>) で、クリップボードにシェルの項目 (<c>CF_HDROP</c> か
    /// <c>Shell IDList Array</c>) がある。背景メニューの「貼り付け」の有効 / 無効にも使う。クリップボードは形式の有無だけを見る (開かない)。
    /// 確認用ハーネスが貼り付けの差し替え (<see cref="FolderVerbOverride"/> など。<see cref="PasteSeams"/>) を設定しているときは、クリップボードの形式を見ずに、
    /// 変更できる場所なら true (クリップボードに触れない)。
    /// </summary>
    public bool CanPaste => CanModify && (PasteSeams || ShellContextMenuHost.ClipboardHasShellItems());

    /// <summary>
    /// 確認用ハーネスが、貼り付けの差し替え (<see cref="FolderVerbOverride"/>・<see cref="PlanOverride"/>・<see cref="TransferOverride"/>・<see cref="ClearClipboardOverride"/>) を
    /// 1 つでも設定しているか。true のあいだ、貼り付けのどの経路も、本物のクリップボード・シェルの verb・転送に触れない (差し替えの無い口は、触れずに断る)。
    /// </summary>
    internal bool PasteSeams => FolderVerbOverride is not null || PlanOverride is not null || TransferOverride is not null || ClearClipboardOverride is not null;

    /// <summary>
    /// 確認用ハーネスだけが設定する: 貼り付けの道を決める口 (<see cref="ShellContextMenuHost.PlanPasteAsync"/>) の代わり (貼り付け先と切り取りの覚えを受ける)。
    /// 製品のコードは設定しない (既定 null)。ほかの貼り付けの差し替えだけが在るときは、クリップボードを開けなかったときと同じ「シェルに任せる・読んだ物なし」で進む。
    /// </summary>
    internal Func<string, CutMemory?, Task<PastePlan>>? PlanOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 自前の貼り付けの転送 (<see cref="ShellTransfer.RunAsync"/>) の代わり。製品のコードは設定しない (既定 null)。
    /// ほかの貼り付けの差し替えだけが在るときに自前の道へ来たら、転送せずに投げる (本物の転送へ落とさない)。
    /// </summary>
    internal Func<TransferRequest, Task<TransferResult>>? TransferOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 切り取りの貼り付けのあとのクリップボードを空にする口 (<see cref="ShellContextMenuHost.ClearClipboardIfUnchangedAsync"/>) の代わり
    /// (求めの更新番号を受け、空にしたかを返す)。製品のコードは設定しない (既定 null)。ほかの貼り付けの差し替えだけが在るときは、空にせずに WARN を書く。
    /// </summary>
    internal Func<uint, Task<bool>>? ClearClipboardOverride { get; set; }

    /// <summary>
    /// 選択をクリップボードへ (Ctrl+C = コピー、Ctrl+X = 切り取り)。右クリックの「コピー」「切り取り」と同じシェルの verb を
    /// 専用の STA スレッドで実行する。選択が無い・シェルに触れない状態 (<see cref="CanTouchShellAsync"/>) なら何もしない。
    /// verb が実行できたら true (何もしなかった・失敗・取りやめは false)。
    /// </summary>
    public async Task<bool> CopyToClipboardAsync(bool cut)
    {
        var names = SelectedItems.Select(i => i.ParsingName).ToArray();
        var hwnd = _services.OwnerHwnd;
        var verbOverride = ItemsVerbOverride;
        if (names.Length == 0 || (hwnd == IntPtr.Zero && verbOverride is null) || !await CanTouchShellAsync().ConfigureAwait(true))
        {
            return false;
        }
        // 失敗のあと「クリップボードの中身は前のまま」と言えるかを確かめるため、更新番号を控える (中身は開かない。Task 5 F5)
        var readSequence = ClipboardSequenceOverride ?? ShellContextMenuHost.ClipboardSequence;
        var sequence = readSequence();
        // 切り取りの印 (N01、設計書 4.2): verb の直前の更新番号 (印の値を読む口で。上の番号とは別の口)。印は verb に渡した names に付ける
        var cutMarks = _services.CutMarks;
        var before = cutMarks.Before();
        try
        {
            var verb = cut ? "cut" : "copy";
            if (await (verbOverride is not null ? verbOverride(names, verb) : _services.Menus.InvokeItemsVerbAsync(hwnd, names, verb)).ConfigureAwait(true))
            {
                cutMarks.On(cut ? ClipboardEvent.CutSucceeded : ClipboardEvent.CopySucceeded, before, names);
                return true;
            }
            // シェルの verb が失敗した (理由は ShellContextMenuHost が WARN に書いた)
        }
        catch (OperationCanceledException)
        {
            // 終了の途中 (verb のスレッドが止まった)
            _services.Log.Info(Module, cut ? "切り取りを取りやめました (終了中)" : "コピーを取りやめました (終了中)");
            cutMarks.On(ClipboardEvent.VerbFailed, before);
            return false;
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, cut ? "切り取りできませんでした" : "コピーできませんでした", ex);
        }
        cutMarks.On(ClipboardEvent.VerbFailed, before);
        // 失敗を画面で知らせる (前の「切り取り」が残ったまま次の貼り付けで動かさないように。クリップボードは消さない)
        Dialogs.Current.Notify(CopyFailedNotice(cut, unchanged: readSequence() == sequence));
        return false;
    }

    /// <summary>
    /// 貼り付けの verb が失敗した (InvokeCommand が失敗を返した・投げた) ときの知らせ (最終レビュー B の FB6)。シェルが途中まで貼り付けたかは分からないので、
    /// 「何も貼り付けていません」とは言わない。
    /// </summary>
    internal const string PasteFailedNotice = "貼り付けできませんでした。一覧を確かめてください。詳細はログ (logs/app-YYYYMMDD.log) を確認してください";

    /// <summary>コピー / 切り取りの失敗の知らせ。クリップボードの更新番号が変わっていなければ「前のまま」と言う (変わっていたら言わない)。</summary>
    internal static string CopyFailedNotice(bool cut, bool unchanged) =>
        (cut ? "切り取りできませんでした。" : "コピーできませんでした。")
        + (unchanged ? "クリップボードの中身は前のままです" : "貼り付ける前に、クリップボードの中身を確かめてください");

    /// <summary>
    /// 確認用ハーネスだけが設定する: Ctrl+C / Ctrl+X のシェルの verb の代わり (項目と verb を受けて、実行できたかを返す)。クリップボードに触れずに
    /// 失敗を作るため。製品のコードは設定しない (既定 null = <see cref="ShellContextMenuHost.InvokeItemsVerbAsync"/>)。
    /// </summary>
    internal Func<string[], string, Task<bool>>? ItemsVerbOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: クリップボードの更新番号の読み取りの代わり (利用者がその間にコピーしても場面の結果が変わらないように。修正 T6)。
    /// 製品のコードは設定しない (既定 null = <see cref="ShellContextMenuHost.ClipboardSequence"/>)。
    /// </summary>
    internal Func<uint>? ClipboardSequenceOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 貼り付けのシェルの verb の代わり (フォルダー、verb、verb の直前に確かめる切り取りの覚え (<c>pastelink</c> と、覚えが無いときは null) を受けて
    /// 結果を返す)。設定されているときは、クリップボードの形式も見ない (クリップボードに触れずに貼り付けの後の読み直しを確かめるため。Task 5 F6)。
    /// 製品のコードは設定しない (既定 null = <see cref="ShellContextMenuHost.InvokeFolderVerbAsync"/>)。
    /// </summary>
    internal Func<string, string, CutMemory?, Task<ShellPasteResult>>? FolderVerbOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 自前の移動のあとの読み直し (<see cref="RefreshAfterOperation"/>) の代わり (読み直す先を受ける)。読み直しが投げたときの帳簿の順を確かめるため。
    /// 製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Action<IReadOnlyList<string>>? MoveRefreshOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: 貼り付けのあとの追加の読み直しの予約 (待つ時間と、そのあとにすることを受ける)。本物の時間を待たずに確かめるため。
    /// 製品のコードは設定しない (既定 null = <see cref="DispatcherTimer"/>)。
    /// </summary>
    internal Action<TimeSpan, Action>? DelayOverride { get; set; }

    /// <summary>
    /// 確認用ハーネスだけが設定する: このフォルダーに生きた見張りがあるかの答えの代わり。製品のコードは設定しない (既定 null = <see cref="FolderChangeWatcher.IsWatching"/>)。
    /// </summary>
    internal Func<string, bool>? IsWatchingOverride { get; set; }

    /// <summary>この一覧の読み直しを頼んだ回数 (<see cref="Refresh"/> が表示中に頼んだもの。確認用)。</summary>
    internal int RefreshRequests { get; private set; }

    /// <summary>自前の貼り付けの、始める直前の確かめで対象が変わっていたときの知らせ (設計書 8.2。何もしていない)。</summary>
    internal const string PasteChangedWhileWaitingNotice = "待っている間に対象が変わったため、貼り付けを取りやめました";

    /// <summary>シェルの verb を呼ぶ直前に、クリップボードの更新番号が読んだ時と違ったときの知らせ (設計書 8.1 の 5。verb は呼んでいない)。</summary>
    internal const string PasteClipboardChangedNotice = "クリップボードが変わったため、貼り付けを取りやめました";

    /// <summary>自前の貼り付けが、転送用のスレッドの前の転送か戻す操作の後ろで待つときの、状態バーの 1 行 (設計書 8.3)。</summary>
    internal const string PasteWaitingStatus = "前の貼り付けが終わってから始めます";

    /// <summary>自前の貼り付けで、同じ名前の物ができていたため別の名前で貼り付けたときの文 (設計書 9.4 の最後の行。数は <see cref="TransferResult.RenamedCount"/>)。</summary>
    internal static string PastedRenamedNotice(string name, int count) => count >= 2
        ? $"同じ名前の物ができていたため、「{name}」ほか {count - 1} 個を、別の名前で貼り付けました"
        : $"同じ名前の物ができていたため、「{name}」の名前で貼り付けました";

    /// <summary>
    /// クリップボードの項目をこのフォルダーへ貼り付ける (Ctrl+V、背景メニューの「貼り付け」)。<paramref name="link"/> = 「ショートカットの貼り付け」。
    /// <see cref="CanPaste"/> と <see cref="CanTouchShellAsync"/> の両方が通るときだけ。名前の編集には入らない。
    /// <para>
    /// 「貼り付け」は、先に道を決める (<see cref="ShellContextMenuHost.PlanPasteAsync"/>。verb のスレッドでクリップボードを 1 回読み、一部だけ移った切り取りの覚え
    /// (<see cref="PasteMoveService.Memory"/>) を確かめ、移動なら元の項目と貼り付け先を読む。設計書 8.1。0.3.0 Task 13)。結論ごとに:
    /// 覚えに当たった (<see cref="CutMemoryVerdict.Stop"/>) → 取りやめて窓で知らせる (道は見ない)。<see cref="PasteRoute.Nothing"/> (同じフォルダーへの切り取り) → 何もしない。
    /// <see cref="PasteRoute.OwnMove"/> → 自前の移動 (<see cref="MoveOwnAsync"/>。転送用のスレッドで順に 1 つずつ。記録「貼り付け (移動)」)。
    /// ただし、自前の移動が積まれている・走っていて、この貼り付けがそれと関わりが無い (<see cref="PasteMoveService.RelatedToInFlight"/>) ときは、待たせずに
    /// シェルの verb へ回して並べて走らせる (0.3.2 Q01。戻せない。関わりが在るときは、今までどおり後ろで待つ)。
    /// それ以外 → 今までどおりシェルの verb (<see cref="PasteWithShellAsync"/>。読んだクリップボードを渡す。コピーか移動か・進捗と競合のダイアログはシェルが行う)。
    /// 「ショートカットの貼り付け」は道を決めずに (クリップボードを読まずに) verb。
    /// 道を決める前の出口が 2 つ在る (Codex 5 Z1・Z3): 道を決めている間に、同じ切り取り (更新番号) の自前の移動が始まった・終わった・覚えになった
    /// (<see cref="PasteMoveService.PlanWatch"/>) → その決め方を捨てて、<see cref="PasteMoveService.PlanOverlappedNotice"/> を出す (ほかのどの判定よりも先)。
    /// 道を決める口が取り消し以外の例外で終わり、切り取りの覚えが在る → シェルの verb へ回さずに、<see cref="CutMemoryCheck.StopNotice"/> で止める。
    /// どちらも、席を捨てる (何も起きていない)。
    /// </para>
    /// <para>
    /// 「元に戻す」の席は最初の await の前に取り、どの出口でも 1 回だけ、埋めるか捨てる (設計書 5.5)。シェルの verb の道は、verb を呼ぶ直前に印「貼り付け」で埋める
    /// (Task 11)。自前の移動は、転送が終わるまで埋めない (その間の Ctrl+Z は断られる)。
    /// </para>
    /// 1 つの一覧で、道を決めている間 (シェルの道では verb が戻るまで) の次の貼り付けは捨てる。自前の移動へ渡したあとは捨てない (関わりの在る物は転送用のスレッドの後ろで待ち、
    /// 関わりの無い物はシェルの道へ。設計書 8.3、0.3.2 Q01)。
    /// Ctrl+V のキーの繰り返しは、そもそも貼り付けを始めない (<see cref="KeyBindingService.HandleKey"/>)。
    /// </summary>
    public async Task PasteAsync(bool link)
    {
        var hwnd = _services.OwnerHwnd;
        var seams = PasteSeams;
        if (_pasteRunning || FolderParsingName is not { } folder
            || (!seams && (!CanPaste || hwnd == IntPtr.Zero))
            || (seams && !CanModify))
        {
            return;
        }
        _pasteRunning = true;
        // 自前の移動へ渡したら下ろす (そのあとに、この一覧で始まった次の貼り付けの「走っている」を、この貼り付けの終わりで下ろさない)
        var holdsRunning = true;
        // 修正 T12: 読み直しの連なりの世代は、最初の待ちの前に控える (待ちの間に A → B → A と戻っても続けない)
        var generation = _viewGeneration;
        // 「元に戻す」の席 (0.3.0 Task 11・13。設計書 5.4、5.5): 最初の await の前に取る。どの出口でも Fill か finally で 1 回だけ埋めるか捨てる
        var undo = _services.UndoService;
        UndoSlot? slot = undo.Begin();
        void Fill(UndoRecord? record)
        {
            if (slot is { } open)
            {
                slot = null;
                undo.End(open, record);
            }
        }
        // 道を決めている間の見張り (Codex 5 Z1)。開いたら、どの出口でも finally で閉じる
        PasteMoveService.PlanWatch? planWatch = null;
        try
        {
            if (!await CanTouchShellAsync().ConfigureAwait(true) || !string.Equals(FolderParsingName, folder, StringComparison.Ordinal))
            {
                // 届かない、または確認の間に別のフォルダーへ移った
                return;
            }
            // 背景メニューの「新規作成」の待ちがあっても、貼り付けで増えた項目では名前の編集に入らない
            _newItemWatch = null;
            if (link)
            {
                // ショートカットの貼り付け: 道を決めない (クリップボードを読まない・比べない・切り取りの覚えも見ない)。今までどおり印を入れて verb
                await PasteWithShellAsync(folder, "pastelink", readBefore: null, memory: null, hwnd, generation, Fill).ConfigureAwait(true);
                return;
            }
            var moves = _services.PasteMoves;
            // 道を決める時の覚えを 1 回だけ控え、道を決める口へ渡す (Expired で消すのは、この覚えそのもののときだけ。Codex 5 Z1)
            var memoryAtPlan = moves.Memory;
            // 道を決めている間の見張り (Codex 5 Z1、台帳の Ruling 37): 下の判定のあと (と、どの出口でも finally で) 閉じる
            planWatch = moves.BeginPlan();
            PastePlan plan;
            try
            {
                plan = await PlanPasteAsync(folder, memoryAtPlan).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // 終了の途中 (verb のスレッドが止まった)。何も起きていない
                _services.Log.Info(Module, "貼り付けを取りやめました (終了中)");
                return;
            }
            catch (Exception ex)
            {
                if (memoryAtPlan is not null || moves.Memory is not null)
                {
                    // 切り取りの覚えが在る: クリップボードのパスと覚えを突き合わせられていないので、シェルの verb へ回さずに止める (Codex 5 Z3)
                    _services.Log.Warn(Module, $"貼り付けの道を決められませんでした。切り取りの覚えが在るため、取りやめます ({ex.GetType().Name})");
                    Fill(null);
                    Dialogs.Current.Notify(CutMemoryCheck.StopNotice);
                    return;
                }
                // 道を決める口の想定外の失敗: 確かめられなかった = シェルに任せる (自前の道へ倒さない)。読んだ物が無いので、verb の前に比べない
                _services.Log.Warn(Module, $"貼り付けの道を決められませんでした。シェルに任せます ({ex.GetType().Name})");
                plan = new PastePlan(PasteRoute.Shell, null, null, CutMemoryVerdict.NoMemory);
            }
            // 更新番号は 1 回だけ読み、見張りの判定と「同じ切り取りが走っているか」の判定の両方に使う
            var sequence = plan.Clipboard?.Sequence ?? CurrentClipboardSequence();
            // ほかのどの判定よりも先に: 道を決めている間に、同じ切り取りの自前の移動が始まった・終わった・覚えになった → この決め方を捨てる
            // (自前の道にもシェルの道にも回さない。覚えも消さない。Codex 5 Z1)
            var touched = planWatch.Touched(sequence);
            moves.EndPlan(planWatch);
            if (touched)
            {
                _services.Log.Info(Module, "道を決めている間に、同じ切り取りの貼り付けが進んだため、貼り付けを取りやめました");
                Fill(null);
                UndoService.Show(_main, new UndoNotice(PasteMoveService.PlanOverlappedNotice, false));
                return;
            }
            // 切り取りの覚えを、道より先に見る (Stop のとき Route は Nothing。Route だけを見ると、知らせずに黙って終わる)
            if (plan.CutMemory == CutMemoryVerdict.Stop)
            {
                Fill(null);
                Dialogs.Current.Notify(CutMemoryCheck.StopNotice);
                return;
            }
            if (plan.CutMemory == CutMemoryVerdict.Expired && memoryAtPlan is not null)
            {
                // 道を決める時に見た覚えそのもののときだけ消す (そのあいだに置き換わった新しい覚えは消さない。Codex 5 Z1)
                moves.ForgetIf(memoryAtPlan);
            }
            // 同じ切り取りの自前の移動が、まだ積まれている・走っている: 始めない (1 つ目が終わるまで覚えが無く、元の場所の入れ替わりを見られないため。
            // 自前の道にもシェルの道にも回さない。最後の直しの U1)。読めなかった番号 (0) は「同じかもしれない」。
            // 切り取り直すと更新番号が変わるので、読んだ切り取りのパスが、走っている移動の元のパスと 1 つでも同じときも同じ扱い (0.3.1 P03)
            if (moves.InFlight > 0
                && (moves.SameCutInFlight(sequence) || (PasteRouting.IsCut(plan.Clipboard) && moves.SourcesInFlight(plan.Clipboard!.Paths))))
            {
                _services.Log.Info(Module, "同じ切り取りの自前の貼り付けがまだ終わっていないため、貼り付けを始めませんでした");
                Fill(null);
                UndoService.Show(_main, new UndoNotice(PasteMoveService.SameCutBusyNotice, false));
                return;
            }
            switch (plan.Route)
            {
                case PasteRoute.Nothing:
                    // 切り取って、同じフォルダーへ貼り付け: 何もしない (クリップボードも触らない。設計書 8.1 の表の 1 行目)
                    return;
                case PasteRoute.OwnMove when plan.Request is { } request
                    && (moves.InFlight == 0 || undo.Running || moves.RelatedToInFlight(request)):
                    // 道を決め終えた: この一覧の次の貼り付けを受け付ける (走っている移動と関わりの在る 2 つ目は、転送用のスレッドの後ろで待つ)。
                    // 戻す操作が走っている間も、今までどおり待つ (戻している物との関わりを見る口が無いので、並べない。0.3.2 の再レビュー I1)
                    _pasteRunning = false;
                    holdsRunning = false;
                    await MoveOwnAsync(request, Fill).ConfigureAwait(true);
                    return;
                default:
                    if (plan.Route == PasteRoute.OwnMove && plan.Request is not null)
                    {
                        // 自前の移動が走っていて、それと関わりの無い切り取り: 待たせずにシェルに任せて並べて走らせる (0.3.2 Q01。この貼り付けは戻せない)
                        _services.Log.Info(Module, "自前の貼り付けが走っているため、別の切り取りの貼り付けをシェルに任せました");
                    }
                    // シェルに任せる (OwnCopy は 0.3.0 では返らない。返ってもシェルへ)
                    // 今の覚え (Expired で消したあとなら null) を verb の直前の確かめに渡す (Codex 3a の Q1 の 3)
                    await PasteWithShellAsync(folder, "paste", plan.Clipboard, moves.Memory, hwnd, generation, Fill).ConfigureAwait(true);
                    return;
            }
        }
        finally
        {
            if (planWatch is not null)
            {
                _services.PasteMoves.EndPlan(planWatch);
            }
            if (holdsRunning)
            {
                _pasteRunning = false;
            }
            try
            {
                Fill(null);
            }
            finally
            {
                // 切り取りの印の見直し (N01、設計書 2026-11-21 の 4.2「貼り付けが終わった」): どの出口でも、今ある帳簿の処理のあとに 1 回。投げない
                _services.CutMarks.On(ClipboardEvent.PasteFinished);
            }
        }
    }

    /// <summary>
    /// 道を決める口がクリップボードを開けなかったときの、開かずに読む更新番号 (確認用ハーネスは <see cref="ClipboardSequenceOverride"/>。
    /// ほかの貼り付けの差し替えだけが在るときは、本物を読まずに 0 = 読めない)。
    /// </summary>
    private uint CurrentClipboardSequence() =>
        ClipboardSequenceOverride?.Invoke() ?? (PasteSeams ? 0u : ShellContextMenuHost.ClipboardSequence());

    /// <summary>道を決める口 (確認用ハーネスの差し替えが在ればそれ。ほかの貼り付けの差し替えだけが在るときは、本物に触れずに「シェルに任せる・読んだ物なし」)。
    /// <paramref name="memory"/> は、呼ぶ側が道を決める直前に控えた切り取りの覚え (ここで読み直さない。Codex 5 Z1)。</summary>
    private Task<PastePlan> PlanPasteAsync(string folder, CutMemory? memory)
    {
        if (PlanOverride is { } plan)
        {
            return plan(folder, memory);
        }
        if (PasteSeams)
        {
            return Task.FromResult(new PastePlan(PasteRoute.Shell, null, null, CutMemoryVerdict.NoMemory));
        }
        return _services.Menus.PlanPasteAsync(folder, memory);
    }

    /// <summary>
    /// シェルの verb で貼り付ける (今までの道)。席に印「貼り付け」を入れてから verb を呼ぶ (Task 11 の場面 (29) が固定している順)。
    /// verb の直前にクリップボードが変わっていた (<see cref="ShellPasteResult.ClipboardChanged"/>) → verb は呼ばれていない。印は残し (台帳の Ruling 19)、窓で知らせ、読み直さない。
    /// verb の直前に切り取りの覚え <paramref name="memory"/> を確かめて止めた (<see cref="ShellPasteResult.CutMemoryStopped"/>。Codex 3a の Q1 の 3) → 同じ扱いで、
    /// <see cref="CutMemoryCheck.StopNotice"/> を窓で知らせる (失敗の知らせは出さない)。
    /// それ以外は、このフォルダーと、切り取りなら移動元 (クリップボードのパスの親) を表示しているタブを、今と 1.5 秒後の 2 回読み直す
    /// (<see cref="MainViewModel.RefreshNowAndLater"/>。シェルが仕事を自分のスレッドへ渡して続けることがあるため。表示していないタブは読まずに、次に表示したときに読み直す印を付ける)。
    /// 見張りの効かないフォルダーでは、間を広げて読み直す (F6)。verb が失敗した (取りやめを除く) ときは、読み直しを頼んだあとに 1 行知らせる (FB6)。
    /// </summary>
    private async Task PasteWithShellAsync(string folder, string verb, ClipboardFiles? readBefore, CutMemory? memory, IntPtr hwnd, int generation,
        Action<UndoRecord?> fill)
    {
        IReadOnlyList<string> movedFrom = Array.Empty<string>();
        var failed = false;
        try
        {
            fill(UndoRecord.MarkerOf(MarkerReason.ShellPaste));
            var result = await InvokePasteVerbAsync(hwnd, folder, verb, readBefore, memory).ConfigureAwait(true);
            if (result.ClipboardChanged)
            {
                // verb は呼んでいない (何も起きていない)。先に入れた印は残す: 害は「Ctrl+Z を 1 回余分に押す」だけ (設計書 5.4)
                Dialogs.Current.Notify(PasteClipboardChangedNotice);
                return;
            }
            if (result.CutMemoryStopped)
            {
                // verb の直前に、切り取った場所に別の物ができていた (か、読めなかった): verb は呼んでいない。印は残す (ClipboardChanged と同じ)
                Dialogs.Current.Notify(CutMemoryCheck.StopNotice);
                return;
            }
            movedFrom = result.MovedFrom;
            // シェルの verb が失敗した (理由は ShellContextMenuHost が WARN に書いた)。利用者の取りやめは失敗ではない
            failed = !result.Invoked && !result.Cancelled;
        }
        catch (OperationCanceledException)
        {
            _services.Log.Info(Module, "貼り付けを取りやめました (終了中)");
        }
        catch (Exception ex)
        {
            _services.Log.Error(Module, "貼り付けできませんでした", ex);
            failed = true;
        }
        var folders = new List<string>(RefreshTargets.ParentsOf(movedFrom)) { folder };
        RefreshAfter(folders, twice: true);
        // 見張りの効かないフォルダーでは、戻ったあとも続く転送の分を、間を広げながら読み直す (F6)
        ScheduleExtraRereads(folder, step: 0, generation);
        if (failed)
        {
            // 画面で 1 行知らせる (コピー / 切り取りと同じ出し方。最終レビュー B の FB6: 瞬断で「Ctrl+V が効かない」に見えないように)。読み直しを頼んだあとに出す
            Dialogs.Current.Notify(PasteFailedNotice);
        }
    }

    /// <summary>
    /// 貼り付けの verb (確認用ハーネスの差し替えが在ればそれ。ほかの貼り付けの差し替えだけが在るときは、本物の verb へ落とさずに投げる = 失敗の知らせ)。
    /// <c>paste</c> では、道を決める口が読んだクリップボード <paramref name="readBefore"/> と、verb の直前に確かめる切り取りの覚え <paramref name="memory"/> を渡す
    /// (もう一度読まない)。<c>pastelink</c> では両方 null (読まない・比べない・確かめない)。
    /// </summary>
    private Task<ShellPasteResult> InvokePasteVerbAsync(IntPtr hwnd, string folder, string verb, ClipboardFiles? readBefore, CutMemory? memory)
    {
        if (FolderVerbOverride is { } verbOverride)
        {
            return verbOverride(folder, verb, memory);
        }
        if (PasteSeams)
        {
            throw new InvalidOperationException("確認用ハーネスの貼り付けには、FolderVerbOverride が要ります (本物の verb へは落とさない)");
        }
        return _services.Menus.InvokeFolderVerbAsync(hwnd, folder, verb, readBefore, memory);
    }

    /// <summary>
    /// 自前の移動 (設計書 8.2)。転送用のスレッドが前の転送か戻す操作で埋まっていれば、状態バーに「前の貼り付けが終わってから始めます」。
    /// 席は転送が終わるまで埋めない。結論ごとに:
    /// <see cref="TransferOutcome.ChangedWhileWaiting"/> → 席を捨て、窓で知らせる。<see cref="TransferOutcome.FailedBeforeShell"/> → 席を捨て、<see cref="PasteFailedNotice"/>。
    /// <see cref="TransferOutcome.Done"/> と <see cref="TransferOutcome.Cancelled"/> (利用者が取りやめていなくても返る。「何も起きていない」と読まない) は同じに:
    /// 席に <see cref="UndoService.ForMove"/> を入れ、貼り付け先と元の親を 1 回読み直し、全部移ったならクリップボードを (更新番号が同じときだけ) 空にし、
    /// そうでなければ切り取りの覚えを作る。別の名前でできた物が在れば知らせる (状態バー。隠していれば窓)。
    /// 転送が想定外の例外で終わった → 何が起きたか分からないので、印「記録なし」・読み直し・覚え・<see cref="PasteFailedNotice"/>。
    /// 始まる前に取り消された (終了の途中) → 席を捨てる (何も起きていない)。
    /// </summary>
    private async Task MoveOwnAsync(TransferRequest request, Action<UndoRecord?> fill)
    {
        var moves = _services.PasteMoves;
        if (moves.InFlight > 0 || _services.UndoService.Running)
        {
            _main.StatusBar.ShowTransient(PasteWaitingStatus, 5);
        }
        var harness = TransferOverride is not null || PasteSeams;
        var firstName = UndoService.NameOf(request.Sources[0]);
        TransferResult result;
        // この切り取り (更新番号) を「走っている」に足す。どの出口でも finally で外す (外し忘れると、同じ切り取りの貼り付けがずっと断られる。最後の直しの U1)
        moves.Started(request, harness);
        try
        {
            // 帳簿に、待たせる側としてだけ載せる (R08。設計書 5.6): あとから出した、関わりの在る削除・名前の変更・新規作成が、転送の終わりまで待つ。
            // 載せるその時の帳簿を読む (確認用ハーネスの差し替えの間は、その場面の帳簿)。Ready は待たない。外すのは転送のタスクの終わり (UI スレッドへ戻らない)
            var touches = new List<FileOpTouch>(request.Sources.Count * 2);
            foreach (var source in request.Sources)
            {
                var touch = FileOpTouch.Of(source);
                touches.Add(touch);
                touches.Add(new FileOpTouch(request.Destination, touch.Name, Created: true));
            }
            var entry = _services.FileOpGate.Enter(FileOpKind.Move, touches);
            Task<TransferResult> transfer;
            try
            {
                transfer = RunTransferAsync(request);
            }
            catch
            {
                entry.Dispose();
                throw;
            }
            _ = transfer.ContinueWith(_ => entry.Dispose(), TaskScheduler.Default);
            result = await transfer.ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 終了が始まって、転送用のスレッドの門が閉じた・始まる前に取り消された: 何も起きていない (設計書 5.5)
            _services.Log.Info(Module, "貼り付け (移動) を取りやめました (終了中)");
            return;
        }
        catch (Exception ex)
        {
            // 何が起きたか分からない: 古い操作を黙って戻さないように印を入れ、画面を今の状態に合わせ、もう一度の貼り付けを確かめさせる
            _services.Log.Error(Module, "貼り付け (移動) の結果を確かめられませんでした", ex);
            // 帳簿 (席・覚え) を、投げうる読み直し・知らせより先に済ませる (レビュー B1)
            fill(UndoRecord.MarkerOf(MarkerReason.NothingRecorded, firstName, request.Sources.Count));
            RememberCut(request, harness);
            RefreshAfterMove(request);
            Dialogs.Current.Notify(PasteFailedNotice);
            return;
        }
        finally
        {
            moves.Ended(request, harness);
        }
        switch (result.Outcome)
        {
            case TransferOutcome.ChangedWhileWaiting:
                fill(null);
                Dialogs.Current.Notify(PasteChangedWhileWaitingNotice);
                return;
            case TransferOutcome.FailedBeforeShell:
                fill(null);
                Dialogs.Current.Notify(PasteFailedNotice);
                return;
        }
        // 帳簿 (席・覚え) を、投げうる読み直し・知らせより先に済ませる (レビュー B1。覚えは、あとの貼り付けを止めるための帳簿)
        fill(UndoService.ForMove(result, firstName));
        // 全部が移り終わったかに関わらず覚える: クリップボードを空にできなかったとき、切り取りが残っても、次の貼り付けの前に切り取った場所を確かめる
        // (設計書 8.2。消すのは、空にする口が「空にした」を返した時と、更新番号が違うと分かった時だけ。最後の直しの U2)
        var memory = RememberCut(request, harness);
        RefreshAfterMove(request);
        // 切り取りのあとの片付けは、知らせより先に始める (レビュー B2: 状態バーを隠すと知らせはモーダルの窓になり、閉じるまで待たされる)。
        // 更新番号が読んだ時と同じときだけ空にする (比べるのは空にする口の中)。番号 0 (読めなかった) は呼ばない (Codex 3a の Q11 の d)
        var clearing = result.AllMoved && request.ClipboardSequence != 0 ? ClearClipboardAsync(request.ClipboardSequence) : Task.FromResult(false);
        if (!string.IsNullOrEmpty(result.RenamedTo))
        {
            UndoService.Show(_main, new UndoNotice(PastedRenamedNotice(result.RenamedTo, result.RenamedCount), false));
        }
        if (await clearing.ConfigureAwait(true) && memory is not null)
        {
            // 空にできた: この切り取りは、もう貼り付けられない (そのあいだに置き換わった新しい覚えは消さない)
            moves.ForgetIf(memory);
            // 切り取りの印も消す (N01、設計書 2026-11-21 の 4.2。覚えを消したあと。投げない)
            _services.CutMarks.On(ClipboardEvent.Emptied);
        }
    }

    /// <summary>
    /// 自前の移動のあとの切り取りを覚え、覚えた物を返す。求めの更新番号が 0 (<c>GetClipboardSequenceNumber</c> が読めなかった) なら、当てる番号が無いので覚えずに
    /// WARN を 1 行書いて null (Codex 3a の Q11 の d。フルパスは書かない)。
    /// </summary>
    private CutMemory? RememberCut(TransferRequest request, bool harness)
    {
        if (request.ClipboardSequence == 0)
        {
            _services.Log.Warn(Module, $"切り取りの貼り付けのあと、クリップボードの更新番号が読めていなかったため、切り取りを覚えませんでした ({PathRedactor.Tail(request.Sources[0])} ほか {request.Sources.Count - 1} 個)");
            return null;
        }
        var memory = new CutMemory(request.ClipboardSequence, request.Sources, request.SourceIds);
        _services.PasteMoves.Remember(memory, harness);
        return memory;
    }

    /// <summary>自前の移動のあとの読み直し: 元の親と貼り付け先を 1 回 (確認用ハーネスの差し替えが在ればそれ)。</summary>
    private void RefreshAfterMove(TransferRequest request)
    {
        var folders = new List<string>(RefreshTargets.ParentsOf(request.Sources)) { request.Destination };
        if (MoveRefreshOverride is { } refresh)
        {
            refresh(folders);
            return;
        }
        RefreshAfterOperation(folders);
    }

    /// <summary>転送 (確認用ハーネスの差し替えが在ればそれ。ほかの貼り付けの差し替えだけが在るときは、本物の転送へ落とさずに投げる)。</summary>
    private Task<TransferResult> RunTransferAsync(TransferRequest request)
    {
        if (TransferOverride is { } transfer)
        {
            return transfer(request);
        }
        if (PasteSeams)
        {
            throw new InvalidOperationException("確認用ハーネスの自前の貼り付けには、TransferOverride が要ります (本物の転送へは落とさない)");
        }
        return _services.Transfer is { } shell
            ? shell.RunAsync(request)
            : throw new InvalidOperationException("自前の貼り付けの口がまだありません (窓につなぐ前)");
    }

    /// <summary>
    /// Esc で切り取りを取りやめる (0.3.1 P04。エクスプローラーと同じく、薄い表示を戻し、まだ自分の切り取りのままならクリップボードを空にする)。
    /// 切り取りの印が無ければ何もせずに false。在れば true を返し、待たずに続ける: 先に、印の持ち主が 0 でなく、今の持ち主が同じ (このプロセスの窓) で、
    /// 印の更新番号が今と同じときだけクリップボードを空にし (0.3.3。Codex 6 の指摘 4)、そのあとに結果に従って印を動かす (空にして、印が取りやめを始めた時の物のまま →
    /// <see cref="ClipboardEvent.Emptied"/>、それ以外 → <see cref="ClipboardEvent.ClipboardUpdated"/> の見直し。指摘 6)。
    /// 順を変えない: 印を先に消すと、空にできなかったとき、切り取りが生きているのに薄い表示だけが戻り、次の Ctrl+V でファイルが動く。投げない。
    /// </summary>
    internal bool TryCancelCut()
    {
        if (_services.CutMarks.Mark is not { } mark)
        {
            return false;
        }
        // 取りやめの最中 (空にする口の返りを待っている間) の次の Esc は、処理済みにするだけ (同じ番号でもう一度呼ぶと、ログに「取りやめられませんでした」が余分に出る)
        if (!_cancellingCut)
        {
            _ = CancelCutAsync(mark);
        }
        return true;
    }

    private bool _cancellingCut;

    /// <summary>確認用ハーネスのプロセスで、空にする口の差し替えが無かったため、Esc で本物の口を呼ばずに止めた回数 (確認用)。</summary>
    internal int CancelCutIsolated { get; private set; }

    private async Task CancelCutAsync(CutMark mark)
    {
        var sequence = mark.Sequence;
        var count = mark.Count;
        _cancellingCut = true;
        try
        {
            bool cleared;
            // 空にする前に、開かずに読める値を UI スレッドで 1 回読む (0.3.3。Codex 6 の指摘 4): 印の持ち主が 0 でなく、今の持ち主が同じで、このプロセスの窓で、
            // 番号が同じときだけ空にする (ほかのプログラムが置いた物を空にしない)
            var now = _services.CutMarks.ReadNow();
            if (mark.Owner == 0 || now.Owner != mark.Owner || !now.OwnerInThisProcess || now.Sequence != sequence)
            {
                _services.Log.Info(Module, "Esc で空にしませんでした。クリップボードの持ち主か番号が、切り取った時と違います");
                _services.CutMarks.On(ClipboardEvent.ClipboardUpdated);
                return;
            }
            if (ClearClipboardOverride is null && CutMarkService.IsolateForHarness)
            {
                // 確認用ハーネスが差し替えを忘れても、利用者の本物のクリップボードに触れない (ClearClipboardAsync は、貼り付けの差し替えが無いと本物へ進む)
                _services.Log.Warn(Module, "確認用ハーネスに、クリップボードを空にする口の差し替えが無いため、Esc で空にしませんでした");
                CancelCutIsolated++;
                cleared = false;
            }
            else
            {
                cleared = await ClearClipboardAsync(sequence).ConfigureAwait(true);
            }
            // 空にする間に新しい切り取りの印に置き換わっていたら、それを消さずに見直す (Codex 6 の指摘 6)
            _services.CutMarks.On(cleared && ReferenceEquals(_services.CutMarks.Mark, mark) ? ClipboardEvent.Emptied : ClipboardEvent.ClipboardUpdated);
            _services.Log.Info(Module, cleared
                ? $"Esc で切り取りを取りやめました ({count} 個)"
                : $"Esc で切り取りを取りやめられませんでした。クリップボードが変わったか、開けませんでした ({count} 個)");
        }
#pragma warning disable CA1031 // キーの処理から待たずに呼ぶので、投げない (ログだけ)
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"Esc での切り取りの取りやめに失敗しました ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
        finally
        {
            _cancellingCut = false;
        }
    }

    /// <summary>
    /// クリップボードを空にする口 (確認用ハーネスの差し替えが在ればそれ。ほかの貼り付けの差し替えだけが在るときは、空にせずに WARN)。
    /// 失敗はログだけ (片付けられなかっただけで、貼り付けは済んでいる)。空にしたときだけ true (空にできなかった・番号が違った・取り消し・例外は false)。
    /// </summary>
    private async Task<bool> ClearClipboardAsync(uint sequence)
    {
        try
        {
            if (ClearClipboardOverride is { } clear)
            {
                return await clear(sequence).ConfigureAwait(true);
            }
            if (PasteSeams)
            {
                _services.Log.Warn(Module, "確認用ハーネスの貼り付けに、クリップボードを空にする口の差し替えが無いため、空にしませんでした");
                return false;
            }
            return await _services.Menus.ClearClipboardIfUnchangedAsync(sequence).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // 終了の途中 (verb のスレッドが止まった)
            return false;
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"切り取りの貼り付けのあと、クリップボードを片付けられませんでした ({ex.GetType().Name})");
            return false;
        }
    }

    /// <summary>
    /// 貼り付けのあとの追加の読み直し (Task 5 F6、<see cref="PasteRefreshPlan"/>): <paramref name="folder"/> を表示したまま、そこに生きた見張りが無いときだけ、
    /// 次の時刻に読み直して、その次を予約する。見張りが付いた・別のフォルダーへ移った・タブを隠したら (次に表示したときは読み直されるので) やめる。
    /// 移動が 1 回でもあったら (表示の世代 <paramref name="generation"/> が進んだら)、同じフォルダーへ戻ってきても続けない (修正 T5)。UI スレッド。
    /// </summary>
    private void ScheduleExtraRereads(string folder, int step, int generation)
    {
        if (!PasteRefreshPlan.Continue(SameFolderShown(folder, generation), IsWatched(folder)) || PasteRefreshPlan.DelayBefore(step) is not { } delay)
        {
            return;
        }
        void Then()
        {
            if (!PasteRefreshPlan.Continue(SameFolderShown(folder, generation), IsWatched(folder)))
            {
                return;
            }
            Refresh();
            ScheduleExtraRereads(folder, step + 1, generation);
        }
        if (DelayOverride is { } schedule)
        {
            schedule(delay, Then);
            return;
        }
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Then();
        };
        timer.Start();
    }

    private bool SameFolderShown(string folder, int generation) =>
        _active && generation == _viewGeneration && FolderParsingName is { } now && string.Equals(now, folder, StringComparison.Ordinal);

    private bool IsWatched(string folder) => IsWatchingOverride?.Invoke(folder) ?? _services.Watcher.IsWatching(folder);

    /// <summary>この一覧から始めた貼り付けが走っているか (確認用ハーネス)。</summary>
    internal bool IsPasteRunning => _pasteRunning;

    // ---- シェルのメニューで作った項目の名前の編集 (背景メニューの「新規作成」など) ----

    /// <summary>
    /// 今の一覧の項目名 (絞り込みの前の全件)。背景メニューを開く直前に控え、verb のあとに <see cref="ExpectNewItem"/> へ渡す。UI スレッドで呼ぶ。
    /// </summary>
    internal IReadOnlyCollection<string> SnapshotItemNames() =>
        _listing?.Items.Select(e => e.Name ?? "").ToArray() ?? Array.Empty<string>();

    /// <summary>
    /// 背景メニューの verb が実行された (verb の種類は問わない。貼り付けを除く)。今から <see cref="NewItemWindow"/> 以内に届いた
    /// このフォルダーの読み直しで、<paramref name="namesBefore"/> から 1 つだけ増えた項目があれば、それを選んで名前の編集に入る
    /// (<see cref="Apply"/> が <c>_pendingSelect</c> に乗せる)。過ぎたら何もしない。タブを隠す・別のフォルダーへ移ると取りやめる。
    /// </summary>
    internal void ExpectNewItem(IReadOnlyCollection<string> namesBefore)
    {
        ArgumentNullException.ThrowIfNull(namesBefore);
        if (!_active || _pasteRunning)
        {
            // 貼り付けが走っている間は待たない (貼り付けた項目を名前の編集に入れない)
            return;
        }
        _newItemWatch = new NewItemWatch(KeyOf(_expectedPath), namesBefore, Stopwatch.GetTimestamp());
    }

    /// <summary>新しい項目を待っているか (確認用ハーネス)。</summary>
    internal bool IsExpectingNewItem => _newItemWatch is not null;

    /// <summary>
    /// <see cref="Apply"/> から: 待ちがあり、同じフォルダーの一覧で、期限内なら、1 つだけ増えた項目を <c>_pendingSelect</c> (名前の編集あり) に置く。
    /// 期限切れ・別のフォルダーなら待ちを捨てる。増えた項目が決まらない (0 個・2 個以上) ときは期限まで次の読み直しを待つ。
    /// </summary>
    private void MatchNewItem(TabListing listing)
    {
        if (_newItemWatch is not { } watch)
        {
            return;
        }
        if (Stopwatch.GetElapsedTime(watch.Started) > NewItemWindow || !SamePath(watch.FolderKey, listing.Path))
        {
            _newItemWatch = null;
            return;
        }
        if (_pendingSelect is not null)
        {
            return;
        }
        var after = listing.Items.Select(e => e.Name ?? "").ToArray();
        if (NewItemDetector.FindSingleNew(watch.Before, after) is { } name
            && _all.Values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) is { } found)
        {
            _newItemWatch = null;
            // この一覧 (今の表示) の項目なので、今の世代で控える
            _pendingSelect = new PendingSelect(found.ParsingName, Rename: true, _viewGeneration);
        }
    }

    internal void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException ex)
        {
            // 他のアプリがクリップボードを開いたまま (CLIPBRD_E_CANT_OPEN)
            _services.Log.Warn(Module, $"クリップボードに書けませんでした (HRESULT 0x{ex.HResult:X8})");
        }
    }

    /// <summary>プロパティ (Alt+Enter)。選択が無ければこのフォルダー。</summary>
    /// <summary>
    /// 確認用ハーネスだけが設定する: 開く前・シェルに触れる前の確認 (届くかのプローブ) の代わり。一覧の状態によらず、いつもこれを待つ
    /// (待ちの間に表示を変える、を作るため。Task 5 修正 T5)。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Func<Task<bool>>? ReachabilityOverride { get; set; }

    /// <summary>確認用ハーネスだけが設定する: プロパティのシートを出す代わり (本物のシートは出さない)。製品のコードは設定しない (既定 null)。</summary>
    internal Action<string[]>? ShowPropertiesOverride { get; set; }

    /// <summary>確認用ハーネスだけが設定する: ファイルを既定のアプリで開く代わり (本物のアプリは起動しない。最終レビュー B の FB5)。製品のコードは設定しない (既定 null)。</summary>
    internal Action<string>? LaunchOverride { get; set; }

    public async Task PropertiesAsync()
    {
        // 押したときの項目で出す (修正 T5: 確認を待つ間の選択・フォルダーではない)
        var names = SelectedItems.Count > 0
            ? SelectedItems.Select(i => i.ParsingName).ToArray()
            : FolderParsingName is { } folder ? new[] { folder } : Array.Empty<string>();
        var generation = _viewGeneration;
        if (IsRootDown || names.Length == 0)
        {
            return;
        }
        // 「元に戻す」の席 (0.3.0 Task 11。設計書 5.4): 最初の await の前に取る。シートを出す直前に印「プロパティ」で埋め (属性などを変えられる)、
        // 出さなかった (届かない・確認の間に表示が変わった) ときは finally で捨てる
        var undo = _services.UndoService;
        UndoSlot? slot = undo.Begin();
        try
        {
            // 先に届くかを確かめる (切断中・古い一覧のまま共有が止まっていると、シートを作るだけで UI が SMB の待ちに入る)
            if (!await CanTouchShellAsync().ConfigureAwait(true))
            {
                return;
            }
            if (!_active || generation != _viewGeneration)
            {
                // 確認の間にタブが別のフォルダーへ移った・隠れた: 出さない
                return;
            }
            undo.End(slot, UndoRecord.MarkerOf(MarkerReason.Properties));
            slot = null;
            try
            {
                if (ShowPropertiesOverride is { } show)
                {
                    show(names);
                    return;
                }
                ShellLaunch.ShowProperties(_services.OwnerHwnd, names);
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException)
            {
                _services.Log.Warn(Module, $"プロパティを開けませんでした ({ex.GetType().Name})");
            }
        }
        finally
        {
            if (slot is not null)
            {
                undo.End(slot, null);
            }
        }
    }

    /// <summary>
    /// シェルのオブジェクト (右クリックのメニュー・プロパティ) を UI スレッドで作ってよいか。作るだけで共有に問い合わせるため、
    /// 切断中・不在・未読み込み・フォルダーが未解決なら false。一覧が Stale / Loading (まだ届くと確かめていない) のときは
    /// 先にプローブし (2 秒)、届かなければ <see cref="DriveHealthMonitor.ReportFailure"/> して false。
    /// </summary>
    public async Task<bool> CanTouchShellAsync()
    {
        if (IsRootDown || Status is ListingStatus.Disconnected or ListingStatus.NotFound or ListingStatus.Empty || FolderParsingName is not { } folder)
        {
            return false;
        }
        if (ReachabilityOverride is { } check)
        {
            return await check().ConfigureAwait(true);
        }
        if (Status is not (ListingStatus.Stale or ListingStatus.Loading) || !IsFileSystemPath(folder))
        {
            return true;
        }
        ProbeResult r;
        try
        {
            r = await _services.Probe.ProbeAsync(folder, OpenProbeTimeout, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"メニューの前の確認に失敗しました ({ex.GetType().Name})");
            r = new ProbeResult(ProbeOutcome.Unreachable, 0, TimeSpan.Zero);
        }
        if (r.Outcome != ProbeOutcome.Unreachable)
        {
            return true;
        }
        _services.Drives.ReportFailure(folder, r.Win32Error);
        return false;
    }

    /// <summary>
    /// 開く前の確認: 一覧が Stale / Disconnected のときだけプローブする。届かなければ帯を出して false。
    /// </summary>
    private async Task<bool> EnsureReachableAsync(string parsingName)
    {
        if (ReachabilityOverride is { } check)
        {
            return await check().ConfigureAwait(true);
        }
        if (Status is not (ListingStatus.Stale or ListingStatus.Disconnected) || !IsFileSystemPath(parsingName))
        {
            return true;
        }
        ProbeResult r;
        try
        {
            r = await _services.Probe.ProbeAsync(parsingName, OpenProbeTimeout, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _services.Log.Warn(Module, $"開く前の確認に失敗しました ({ex.GetType().Name})");
            r = new ProbeResult(ProbeOutcome.Unreachable, 0, TimeSpan.Zero);
        }
        if (r.Outcome != ProbeOutcome.Unreachable)
        {
            return true;
        }
        _services.Drives.ReportFailure(parsingName, r.Win32Error);
        _openBanner = DriveLabel(parsingName) + " が切断されています。接続が戻ると自動で再読み込みします";
        UpdateBanner();
        return false;
    }

    // ---- パス ----

    internal static string KeyOf(string path) => PathNormalizer.Normalize(path ?? "", null);

    private static bool SamePath(string a, string b) =>
        string.Equals(KeyOf(a), KeyOf(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>項目のフルパスを作る元: デスクトップ・ダウンロードは実パス、ほかは正規形 (PC などは子が parsing name を持つ)。</summary>
    internal static string FolderBaseOf(string path)
    {
        var key = KeyOf(path);
        if (PathNormalizer.Classify(key) == PathKind.Special && KnownPaths.TryResolve(key, out var resolved) && IsFileSystemPath(resolved))
        {
            return resolved;
        }
        return key;
    }

    /// <summary>ファイルシステムのパスなら正規形 (文字列の処理だけ。UI スレッドで呼んでよい)、それ以外 (特別な場所) は null。</summary>
    internal static string? FileSystemFolderOf(string path)
    {
        var key = KeyOf(path);
        return IsFileSystemPath(key) ? key : null;
    }

    /// <summary>特別な場所も解決した parsing name。既知フォルダーを引くので UI スレッドでは呼ばない (ワーカー・列挙の組み立てから)。</summary>
    internal static string FolderParsingNameOf(string path)
    {
        var key = KeyOf(path);
        if (PathNormalizer.Classify(key) == PathKind.Special && KnownPaths.TryResolve(key, out var resolved))
        {
            return resolved;
        }
        return key;
    }

    internal static bool IsFileSystemPath(string p) =>
        PathNormalizer.Classify(p) is PathKind.Absolute or PathKind.Unc;

    private static bool IsSpecialName(string parsing) => parsing.StartsWith("::", StringComparison.Ordinal);

    internal static bool IsDriveRoot(string parsing) =>
        parsing.Length is 2 or 3 && char.IsAsciiLetter(parsing[0]) && parsing[1] == ':' && (parsing.Length == 2 || parsing[2] == '\\');

    /// <summary>利用者向けのドライブの呼び名: <c>K:</c> か <c>\\server\share</c>。</summary>
    internal static string DriveLabel(string path)
    {
        var root = PathNormalizer.RootOf(path ?? "");
        return root is null ? "このドライブ" : root.TrimEnd('\\');
    }

    /// <summary>
    /// 組み立ての条件。<paramref name="ShowHidden"/> は <c>list.showHidden</c> (変わったら <see cref="RefreshQuery"/> で組み立て直す)。
    /// <paramref name="GroupBy"/> はタブのグループ化 (<see cref="TabModel.GroupBy"/>。null = なし。変わったら <see cref="SetGroupBy"/> が組み立て直す)。
    /// <paramref name="Collapsed"/> はタブの畳んだ見出しのキー (<see cref="TabModel.CollapsedGroups"/> の写し。変わったら畳む・開く操作が組み立て直す)。
    /// 写しは組み立てのたびに作るので、等しさは集まりの中身で比べる (同じ中身なら同じ条件。0.2.5 R6)。
    /// </summary>
    private sealed record Query(string Filter, string SortColumn, bool Descending, bool ShowHidden, string? GroupBy, IReadOnlySet<string> Collapsed)
    {
        public bool Equals(Query? other) =>
            other is not null && Filter == other.Filter && SortColumn == other.SortColumn && Descending == other.Descending && ShowHidden == other.ShowHidden
            && GroupBy == other.GroupBy && Collapsed.SetEquals(other.Collapsed);

        public override int GetHashCode() => HashCode.Combine(Filter, SortColumn, Descending, ShowHidden, GroupBy, Collapsed.Count);
    }

    private static readonly IReadOnlySet<string> NoCollapsed = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>タブの畳んだ見出しのキーの写し (無ければ共有の空の集まり)。組み立ては別のスレッドで読むので、タブの一覧そのものは渡さない。</summary>
    private static IReadOnlySet<string> CollapsedOf(TabModel tab) =>
        tab.CollapsedGroups is { Count: > 0 } keys ? new HashSet<string>(keys, StringComparer.Ordinal) : NoCollapsed;

    /// <summary>
    /// 一覧の反映で選ぶ (<paramref name="Rename"/> なら名前の変更に入る) 項目の控え (Task 5 F3): 完全なパスと、操作を出した時点の表示の世代 (<see cref="ViewGeneration"/>)。
    /// 世代が進んでいた (別のフォルダーへ移った・隠れた) ・今のフォルダーがパスの親でなければ捨てる。
    /// </summary>
    /// <param name="FromNavigation">祖先へ移ったときの「来たフォルダーを選ぶ」(W01)。選べなくても知らせない。</param>
    private sealed record PendingSelect(string FullPath, bool Rename, int Generation, string? RenamePrefix = null, bool FromNavigation = false);

    /// <summary>背景メニューの verb のあとの「新しい項目を待っている」状態 (<see cref="ExpectNewItem"/>)。</summary>
    private sealed record NewItemWatch(string FolderKey, IReadOnlyCollection<string> Before, long Started);

    private sealed record Built(
        int Version,
        TabListing Listing,
        List<FileItemViewModel> Items,
        Dictionary<string, FileItemViewModel> All,
        List<(FileItemViewModel Vm, ListingEntry Entry)> Reused,
        int HiddenCount,
        bool HasFilter,
        bool ShowHidden,
        List<object>? Rows,
        Dictionary<FileItemViewModel, string>? Folded);
}

/// <summary>Items の差し替え。View が選択・スクロール位置を戻すための材料。</summary>
public sealed class ItemsAppliedEventArgs : EventArgs
{
    public ItemsAppliedEventArgs(IReadOnlyList<FileItemViewModel> previousSelection, bool sameFolder, FileItemViewModel? select, bool beginRename = false)
    {
        PreviousSelection = previousSelection;
        SameFolder = sameFolder;
        Select = select;
        BeginRename = beginRename;
    }

    /// <summary>このあと ViewModel が <see cref="Select"/> の名前の変更を始める (「新しいフォルダー」のあとの読み直し)。</summary>
    public bool BeginRename { get; }

    /// <summary>
    /// 表示が立てる: キーボード フォーカスがよその生きている要素 (「＋」の名前の欄など) にあるので、名前の変更を始めない (選ぶだけ。最終レビュー B の FB1)。
    /// 表示が無いときは立たない (今までどおり始める)。
    /// </summary>
    public bool RenameDeclined { get; set; }

    /// <summary>差し替え前の選択 (使い回した行はそのまま選び直せる)。</summary>
    public IReadOnlyList<FileItemViewModel> PreviousSelection { get; }

    /// <summary>同じフォルダーの読み直し (スクロール位置を保つ)。false なら別のフォルダーへ移った。</summary>
    public bool SameFolder { get; }

    /// <summary>選んで見せる行 (名前の変更・新しいフォルダーのあと)。</summary>
    public FileItemViewModel? Select { get; }
}
