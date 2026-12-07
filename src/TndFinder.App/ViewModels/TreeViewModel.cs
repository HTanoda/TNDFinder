using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;
using TndFinder.Core.Paths;
using TndFinder.Core.Tree;
using TndFinder.Core.Undo;
using TndFinder.Core.Workspaces;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

/// <summary>
/// フォルダーツリー。最上位は PC・デスクトップ・お気に入り・ドライブの順。
/// <para>
/// 読み込み: 項目は初めて展開したときにだけ、その項目の直下のフォルダーをワーカー (<c>Task.Run</c>) で
/// <see cref="TndFinder.Core.Listing.IFolderEnumerator"/> から読む (自然順、最大 <see cref="MaxChildren"/> 件)。
/// root が切断中 (<see cref="DriveState.Disconnected"/> / <see cref="DriveState.Reconnecting"/>) なら展開を断る。
/// ドライブの一覧は <see cref="DriveCatalog"/> (ドライブバーと共有。ワーカーで読み、WM_DEVICECHANGE で読み直す) の変化に差分で合わせる。
/// UI スレッドはディスクにもネットワークにも触れない。
/// </para>
/// <para>
/// 追従 (<c>Tree.FollowActiveTab</c>): アクティブなタブのパスが変わったら、その祖先をたどって選ぶ。
/// まだ読んでいない祖先を読むかは <see cref="TreeFollowPolicy.MayLoad"/>: ローカルの固定ドライブは切断でなければ読む。
/// ネットワーク ドライブは <c>Tree.FollowLoadsNetwork</c> (既定 true) がオンで、根が「接続」と分かっているときだけ読む
/// (読み込みはワーカー。状態が分かる前に止まった追従は、接続と分かったときにやり直す)。読まない場合と特別な場所では、
/// 読み済みの祖先だけをたどり、いちばん深いものを選ぶ (列挙しない)。割り当て済みの共有の UNC はドライブ文字の側の節をたどる。
/// 選択は移動を起こさない (移動はクリックだけ)。
/// </para>
/// <para>
/// 画面 (FolderTree) は木を平らにした見えている行の列 <see cref="Rows"/> を描く (feedback-3 H09)。開閉・読み込み・追加・削除・最上位の変化のたびに、
/// <see cref="FlatTree"/> の答えのとおりに列を直す。選択の印 (<see cref="TreeNodeViewModel.IsSelected"/>) は 1 つだけで、閉じた項目・抜けた子の下に選択があれば
/// その項目へ移す (前の WPF の TreeView と同じ)。
/// </para>
/// </summary>
public sealed partial class TreeViewModel : ObservableObject
{
    public const int MaxChildren = 2000;

    private const string Module = "tree";

    private readonly MainViewModel _main;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<TreeNodeViewModel, Task<bool>> _loads = new();
    private readonly Dictionary<string, DriveEntry> _drives = new(StringComparer.OrdinalIgnoreCase);
    private string _favoritesSignature = "";
    private AppServices? _services;
    private TreeNodeViewModel? _selected;
    private bool _syncing;
    private bool _started;
    private bool _isShown;
    private long _followVersion;
    private string? _lastFollowed;

    /// <summary>最後の追従が、読まずに止まった根 (止まらなかった・追従していないなら null)。</summary>
    private string? _followStoppedAt;

    public TreeViewModel(MainViewModel main)
    {
        _main = main;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _rows = new FlatTreeRows<TreeNodeViewModel>(Rows, Roots) { Verify = VerifyRows };
        _rows.Repaired += (_, reason) => _services?.Log.Warn(Module, $"ツリーの行を作り直しました ({reason})");
        PcNode = new TreeNodeViewModel(this, TreeNodeKind.Pc, "PC", WorkspaceService.PcPath, expandable: true);
        DesktopNode = new TreeNodeViewModel(this, TreeNodeKind.Desktop, "デスクトップ", "デスクトップ", expandable: true);
        FavoritesNode = new TreeNodeViewModel(this, TreeNodeKind.Favorites, "お気に入り", "", expandable: false) { IsLoaded = true };
        Roots.Add(PcNode);
        Roots.Add(DesktopNode);
        Roots.Add(FavoritesNode);
        RebuildFavorites();
        _rows.Rebuild();
        Roots.CollectionChanged += OnRootsChanged;
        main.PropertyChanged += OnMainPropertyChanged;
    }

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = new();

    /// <summary>
    /// 見えている行の列 (画面の一覧が描く。feedback-3 H09)。木 (<see cref="Roots"/> と各項目の <see cref="TreeNodeViewModel.Children"/>) を
    /// 開いている所まで上から並べたもの。開閉・子の変化・最上位の変化のたびに <see cref="FlatTree"/> の答えのとおりに直す
    /// (<see cref="FlatTree.ResetThreshold"/> 行以下は 1 行ずつ、超えると作り直しの知らせ 1 回)。
    /// </summary>
    public RowCollection<TreeNodeViewModel> Rows { get; } = new();

    /// <summary>木の変化を受けて <see cref="Rows"/> を直す (直している最中の変化・まとめて開く間の変化の扱いも、Core の <see cref="FlatTreeRows{T}"/>)。</summary>
    private readonly FlatTreeRows<TreeNodeViewModel> _rows;

    /// <summary>
    /// 行の列を直すたびに、根から作り直した列と同じかを確かめる (食い違いを早く見つける。Debug ビルドと確認用ハーネスだけ。製品の Release では走らせない)。
    /// 食い違ったら <see cref="RowsMismatches"/> を数え、警告を 1 行書いて作り直す。TreeViewModel を作る前に入れる。
    /// </summary>
#if DEBUG
    internal static bool VerifyRows { get; set; } = true;
#else
    internal static bool VerifyRows { get; set; }
#endif

    /// <summary>行の列の食い違い (<see cref="VerifyRows"/> の検査、または見えているはずの行が列に無かった) を見つけた回数。</summary>
    internal int RowsMismatches => _rows.Mismatches;

    /// <summary>今 <see cref="TreeNodeViewModel.IsSelected"/> が立っている項目 (選択の印は 1 つだけ。画面の一覧の選択もこれに合わせる)。</summary>
    public TreeNodeViewModel? SelectedRow => _marked;

    private TreeNodeViewModel? _marked;

    public TreeNodeViewModel PcNode { get; }

    public TreeNodeViewModel DesktopNode { get; }

    public TreeNodeViewModel FavoritesNode { get; }

    /// <summary>デスクトップの実パス (ワーカーで解決するまでは null)。ドロップ先と、「デスクトップ」の行の「新しいフォルダー…」の作る場所 (<see cref="CreateTargetOf"/>) に使う。</summary>
    public string? DesktopFolder { get; private set; }

    /// <summary>確認用: <see cref="DesktopFolder"/> を差し替える (ハーネスの架空のデスクトップ。本物のデスクトップに作らないため。null = 求まっていない形)。</summary>
    internal void SetDesktopFolderForHarness(string? folder) => DesktopFolder = folder;

    /// <summary>
    /// 確認用: 「デスクトップ」の行の子を、シェルのデスクトップではなくこのフォルダーから読む (null = 差し替えない)。
    /// ハーネスが架空のデスクトップ (<see cref="SetDesktopFolderForHarness"/>) に作ったフォルダーを、その行の下に出すため (利用者のデスクトップを読まない)。
    /// </summary>
    internal string? DesktopListingForHarness { get; set; }

    /// <summary>節の子を読む場所 (ふつうは行の名前。<see cref="DesktopListingForHarness"/> があれば「デスクトップ」の行だけそこ)。</summary>
    private string ListingPathOf(TreeNodeViewModel node) =>
        node.Kind == TreeNodeKind.Desktop && DesktopListingForHarness is { } harness ? harness : node.ParsingName;

    /// <summary>選択を追従で変えている最中 (この間の選択の変化は利用者の操作ではない)。</summary>
    public bool IsSyncing => _syncing;

    /// <summary>ドライブの一覧を引き終えた (ハーネス・テスト向け)。</summary>
    public bool DrivesLoaded { get; private set; }

    /// <summary>アクティブなタブに追従するか (<c>Tree.FollowActiveTab</c>)。変えると設定の保存を頼む。</summary>
    public bool FollowActiveTab
    {
        get => _main.Settings.Tree.FollowActiveTab;
        set
        {
            if (_main.Settings.Tree.FollowActiveTab == value)
            {
                return;
            }
            _main.Settings.Tree.FollowActiveTab = value;
            if (!value)
            {
                // 待っている追従 (読み込み・走っている読み取りへの加わり・「更新」の前の読み取りの終わり) を古くする: 待ちが明けても読まず、選ばない (最終の直し W2)
                ++_followVersion;
            }
            OnPropertyChanged();
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            if (value)
            {
                FollowNow();
            }
        }
    }

    /// <summary>ツリーが画面に出ているか (MainWindow が入れる)。出ていない間はドライブも読まず、追従もしない。</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
            {
                return;
            }
            _isShown = value;
            if (!value)
            {
                // 隠したら、待っている追従を古くする (「アクティブなタブに追従」をオフにしたときと同じ。最終の直し W2)
                ++_followVersion;
            }
            OnPropertyChanged();
            if (value)
            {
                EnsureStarted();
                // 見えていない間にタブの一覧との食い違いを見つけた行を、追従より先に突き合わせ始める (1 行ずつ。追従が同じ行を読み直すときは、その突き合わせを待つ)
                _ = DrainPendingSyncAsync();
                FollowNow();
            }
        }
    }

    /// <summary>設定 (追従) を変えた。MainWindow が保存する。</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>view.toggleTree。MainWindow が表示を切り替えて保存する。</summary>
    public event EventHandler? ToggleRequested;

    /// <summary>追従で選んだ項目 (View が見える位置へスクロールする)。</summary>
    public event EventHandler<TreeNodeViewModel>? NodeSynced;

    public void RequestToggle() => ToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>サービスをつなぐ (MainViewModel.AttachServices から 1 回だけ)。</summary>
    internal void Attach(AppServices services)
    {
        _services = services;
        services.Drives.StateChanged += OnDriveStateChanged;
        PcNode.Icon = services.Icons.TabIcon(WorkspaceService.PcPath);
        SetIcon(services.Icons, DesktopNode, services.Icons.StockFolderIcon);
        FavoritesNode.Icon = services.Icons.StockFolderIcon;
        foreach (var f in FavoritesNode.AllChildren)
        {
            SetIcon(services.Icons, f, services.Icons.TabIcon(f.ParsingName));
        }
        services.DriveCatalog.Changed += (_, _) => SyncDrives();
        if (services.DriveCatalog.IsLoaded)
        {
            SyncDrives();
        }
        if (_isShown)
        {
            EnsureStarted();
            FollowNow();
        }
    }

    // ---- 起動 (ドライブの一覧) ----

    private void EnsureStarted()
    {
        if (_started || _services is null)
        {
            return;
        }
        _started = true;
        var log = _services.Log;
        _ = Task.Run(() =>
        {
            try
            {
                var desktop = FileListViewModel.FolderBaseOf("デスクトップ");
                _dispatcher.BeginInvoke(() => DesktopFolder = FileListViewModel.IsFileSystemPath(desktop) ? desktop : null);
            }
            catch (Exception ex)
            {
                log.Warn(Module, $"デスクトップの場所を引けませんでした ({ex.GetType().Name})");
            }
        });
        // ドライブの一覧 (ネットワーク ドライブの Track もここ) はドライブバーと共有の DriveCatalog が読む
        _services.DriveCatalog.EnsureLoaded();
    }

    /// <summary>
    /// ドライブの最上位の項目を <see cref="DriveCatalog.Drives"/> に差分で合わせる: 消えたドライブは外し、新しいドライブは文字の順の位置へ入れ、
    /// 残ったドライブは名前・UNC・種類を直す (読み込んだ子はそのまま)。
    /// </summary>
    private void SyncDrives()
    {
        if (_services is not { } services)
        {
            return;
        }
        var icons = services.Icons;
        var drives = services.DriveCatalog.Drives;
        var wanted = drives.ToDictionary(d => d.Root, StringComparer.OrdinalIgnoreCase);
        var added = false;

        foreach (var node in Roots.Where(n => n.Kind == TreeNodeKind.Drive).ToList())
        {
            if (!wanted.ContainsKey(node.ParsingName))
            {
                Roots.Remove(node);
                _drives.Remove(node.ParsingName);
                _loads.Remove(node);
                if (ReferenceEquals(_selected, node))
                {
                    _selected = null;
                }
            }
        }

        foreach (var d in drives)
        {
            _drives[d.Root] = d;
            var node = Roots.FirstOrDefault(n => n.Kind == TreeNodeKind.Drive && string.Equals(n.ParsingName, d.Root, StringComparison.OrdinalIgnoreCase));
            if (node is null)
            {
                node = new TreeNodeViewModel(this, TreeNodeKind.Drive, d.Name, d.Root, expandable: true)
                {
                    IsNetwork = d.IsNetwork,
                    Icon = icons.DriveIcon(d.Type),
                    Detail = d.Unc,
                };
                node.IsDown = IsRootDown(node);
                // ドライブの項目どうしは文字の順 (固定の最上位 3 つのあと)
                var at = Roots.Count;
                for (var i = 0; i < Roots.Count; i++)
                {
                    if (Roots[i].Kind == TreeNodeKind.Drive && string.Compare(Roots[i].ParsingName, d.Root, StringComparison.OrdinalIgnoreCase) > 0)
                    {
                        at = i;
                        break;
                    }
                }
                Roots.Insert(at, node);
                added = true;
            }
            else
            {
                node.Name = d.Name;
                node.Detail = d.Unc;
                if (node.IsNetwork != d.IsNetwork)
                {
                    node.IsNetwork = d.IsNetwork;
                    node.Icon = icons.DriveIcon(d.Type);
                }
            }
        }

        if (!DrivesLoaded)
        {
            DrivesLoaded = true;
            OnPropertyChanged(nameof(DrivesLoaded));
        }
        if (added)
        {
            // ドライブが出る前に来た追従をやり直す
            FollowNow();
        }
    }

    // ---- お気に入り ----

    /// <summary>作業場のお気に入りが変わっていれば作り直す (MainViewModel.Sync から。名前・パス・並びが同じなら何もしない)。</summary>
    internal void SyncFavorites()
    {
        if (!string.Equals(FavoritesSignature(), _favoritesSignature, StringComparison.Ordinal))
        {
            RebuildFavorites();
        }
    }

    private string FavoritesSignature() =>
        string.Join("\n", _main.Service.Workspace.Favorites.Select(f => f.Name + "\t" + f.Path));

    private void RebuildFavorites()
    {
        _favoritesSignature = FavoritesSignature();
        var icons = _services?.Icons;
        var children = new List<TreeNodeViewModel>();
        foreach (var f in _main.Service.Workspace.Favorites)
        {
            if (string.IsNullOrWhiteSpace(f.Path))
            {
                continue;
            }
            var name = string.IsNullOrWhiteSpace(f.Name) ? TabViewModel.TitleFor(f.Path) : f.Name;
            var node = new TreeNodeViewModel(this, TreeNodeKind.Favorite, name, f.Path, expandable: false, FavoritesNode)
            {
                Detail = f.Path,
                IsLoaded = true,
            };
            if (icons is not null)
            {
                SetIcon(icons, node, icons.TabIcon(f.Path));
            }
            children.Add(node);
        }
        FavoritesNode.SetAllChildren(children, ShowHidden);
    }

    // ---- アイコン (既知フォルダー、J06) ----

    /// <summary>
    /// 行のアイコン (タブと同じ流れ、設計書 4.3): 即時の絵 → 既知フォルダーの絵 → 後からの絵 (特別な名前・既知フォルダー)。
    /// 行のパス (ParsingName) は作ったあと変わらないので、後からの絵はそのまま入れる。UI スレッド。
    /// </summary>
    private static void SetIcon(IconProvider icons, TreeNodeViewModel node, ImageSource immediate) =>
        node.Icon = icons.Resolve(node.ParsingName, immediate, static () => true, image => node.Icon = image);

    /// <summary>既知フォルダーの表が入った (<see cref="IconProvider.KnownFoldersChanged"/>): 読み込んである行のアイコンを引き直す。UI スレッド。</summary>
    internal void RefreshKnownFolderIcons()
    {
        if (_services is not { } services)
        {
            return;
        }
        var icons = services.Icons;
        var pending = new Stack<TreeNodeViewModel>(Roots);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            // 隠れている節も (表示へ切り替えたときに、古い絵で出さない)
            foreach (var child in node.AllChildren)
            {
                pending.Push(child);
            }
            if (node.Kind is TreeNodeKind.Folder or TreeNodeKind.Favorite or TreeNodeKind.Desktop)
            {
                var path = node.ParsingName;
                node.Icon = icons.Relookup(path, node.Icon, () => icons.TabIcon(path));
            }
        }
    }

    // ---- 展開・読み込み ----

    /// <summary>展開してよいか (TreeNodeViewModel.IsExpanded の setter から)。初めてなら読み込みを始める。</summary>
    internal bool OnExpanding(TreeNodeViewModel node)
    {
        if (node.Kind == TreeNodeKind.Favorites)
        {
            RebuildFavorites();
            return true;
        }
        if (IsRootDown(node))
        {
            // 断る (読み済みの項目でも): 閉じたまま灰色に。エラーとしては扱わない
            node.IsDown = true;
            return false;
        }
        node.IsDown = false;
        if (node.IsLoaded || node.IsLoading || !node.HasDummyChild)
        {
            return true;
        }
        _ = LoadAsync(node);
        return true;
    }

    /// <summary>あとで (今の入力・バインドの更新が終わってから) UI スレッドで実行する。</summary>
    internal void Defer(Action action) => _dispatcher.BeginInvoke(action, DispatcherPriority.Background);

    /// <summary>子を読む (読み済み・読んでいる最中ならその結果)。true = 読めた。UI スレッドで呼ぶ。</summary>
    internal Task<bool> LoadAsync(TreeNodeViewModel node)
    {
        if (node.IsLoaded)
        {
            return Task.FromResult(true);
        }
        if (_loads.TryGetValue(node, out var running))
        {
            return running;
        }
        var services = _services;
        if (services is null || !node.HasDummyChild)
        {
            return Task.FromResult(false);
        }
        node.IsLoading = true;
        var gen = node.LoadGeneration;
        var task = LoadCoreAsync(node, services, gen);
        if (!task.IsCompleted)
        {
            _loads[node] = task;
        }
        return task;
    }

    private async Task<bool> LoadCoreAsync(TreeNodeViewModel node, AppServices services, int gen)
    {
        var path = ListingPathOf(node);
        var root = node.RootPath;
        var network = node.IsNetwork;
        var comparer = services.NameComparer;
        var gate = LoadGateForHarness?.Invoke(node);
        var skip = TreeReadSkipsForHarness;
        var result = await Task.Run(() => EnumerateFolders(services, path, root, network, comparer, skip)).ConfigureAwait(false);
        if (gate is not null)
        {
            await gate.ConfigureAwait(false);
        }
        return await _dispatcher.InvokeAsync(() => ApplyChildren(node, result, gen));
    }

    /// <summary>
    /// 確認用: 読み込みの結果を当てる前に待たせる口 (null = 待たない。UI スレッドで、読み込みを始めるときに呼ぶ)。
    /// ハーネスが「追従が読み込みを待っている間に、利用者が更新した・閉じた」を作るために使う。
    /// </summary>
    internal Func<TreeNodeViewModel, Task?>? LoadGateForHarness { get; set; }

    /// <summary>
    /// 確認用: ツリーの読み取り (最初の読み込みと突き合わせの列挙) が、この判定で true になる名前の子を返さない (null = 差し替えない。UI スレッドで、読み取りを始めるときに読む)。
    /// ハーネスが「一覧とツリーの読み方が食い違う」(在るフォルダーをツリーの読み取りだけが返さない) を作るために使う (0.2.5 設計 3.3 の歯止め)。製品のコードは設定しない。
    /// </summary>
    internal Func<string, bool>? TreeReadSkipsForHarness { get; set; }

    /// <summary>
    /// 確認用: この判定で true になる根を切断中として扱う (null = 差し替えない。<see cref="IsRootDown"/> が読む)。ハーネスが本物のドライブの状態を変えずに
    /// 「根が切断中」を作るために使う。製品のコードは設定しない。
    /// </summary>
    internal Func<string, bool>? RootDownForHarness { get; set; }

    /// <summary>列挙の結果。属性 (Attributes) は項目を沈めるか (<see cref="TreeNodeViewModel.IsFaded"/>) に使う。</summary>
    private sealed record FolderResult(bool Ok, IReadOnlyList<(string Name, string ParsingName, uint Attributes)> Folders, int Total);

    /// <summary>
    /// ワーカー: 直下のフォルダーだけを読み、自然順で並べて先頭から最大 <see cref="MaxChildren"/> 件。読み取り・並べ・切断の見張りへの知らせは
    /// パンくずの兄弟フォルダーのメニューと共通 (<see cref="FolderReader.ReadAsync"/>)。上限・計測・ログの文は、ここ。
    /// </summary>
    private static async Task<FolderResult> EnumerateFolders(AppServices s, string path, string? root, bool network, IComparer<string> comparer, Func<string, bool>? skip)
    {
        var sw = Stopwatch.StartNew();
        var read = await FolderReader.ReadAsync(s, path, root, network, comparer, skip, CancellationToken.None).ConfigureAwait(false);
        if (!read.Ok)
        {
            if (read.ErrorType is { } type)
            {
                s.Log.Warn(Module, $"ツリーのフォルダーを読めませんでした ({type}{(read.Win32Code is { } c ? $", コード {c}" : "")})");
            }
            return new FolderResult(false, Array.Empty<(string, string, uint)>(), 0);
        }
        try
        {
            var total = read.Folders.Count;
            var folders = total > MaxChildren ? read.Folders.Take(MaxChildren).ToList() : read.Folders;
            s.Perf.Record(TndFinder.Core.Logging.PerfOps.TreeEnumerate, TndFinder.Core.Logging.PerfKeys.ForPath(path), sw.Elapsed.TotalMilliseconds);
            return new FolderResult(true, folders, total);
        }
        catch (Exception ex)
        {
            // 乗せ替えの前と同じ扱い: 切る所と計測で投げても、失敗の結果を返す (節の IsLoading を残さない)
            var code = FolderReader.Win32CodeOf(ex);
            s.Log.Warn(Module, $"ツリーのフォルダーを読めませんでした ({ex.GetType().Name}{(code is { } c ? $", コード {c}" : "")})");
            if (code is { } win32 && root is not null)
            {
                s.Drives.ReportFailure(root, win32);
            }
            return new FolderResult(false, Array.Empty<(string, string, uint)>(), 0);
        }
    }

    private bool ApplyChildren(TreeNodeViewModel node, FolderResult r, int gen)
    {
        if (node.LoadGeneration != gen)
        {
            // 読んでいる間に「更新」された: 結果は捨てる (新しい読み込みの帳簿には触れない)
            return false;
        }
        _loads.Remove(node);
        node.IsLoading = false;
        if (!r.Ok)
        {
            // 子は出さず、仮の子を残して閉じる (もう一度展開すると読み直す)
            node.SetExpandedSilently(false);
            node.IsDown = IsRootDown(node);
            return false;
        }
        var children = new List<TreeNodeViewModel>(r.Folders.Count + 1);
        foreach (var (name, parsing, attributes) in r.Folders)
        {
            children.Add(NewFolderChild(node, name, parsing, attributes));
        }
        if (r.Total > r.Folders.Count)
        {
            children.Add(NewMore(node, r));
        }
        // 仮の子を読んだ子に入れ替える (行の列への知らせは 1 回。2000 件でも 1 件ずつ知らせない)。
        // 上限と「さらに」は読んだ全部の子で数えた (隠すフォルダーも数に入る)。見える子は設定で決まる
        CarryForced(node, children);
        node.SetAllChildren(children, ShowHidden);
        node.IsLoaded = true;
        // 子を全部読み直した: 一覧との突き合わせの歯止め・失敗の数は、前の子に対する物 (Task 6 修正 2)
        node.Sync.Reset();
        return true;
    }

    /// <summary>
    /// 子を読み直して節を作り直すとき (右クリックの「更新」のあと・祖先の「更新」で作り直した節を開いたとき)、このフォルダーの前の子で
    /// 道筋として出していた隠しフォルダー (<see cref="_forced"/>) の印を、同じパスの新しい子へ移す (タブが中に居る間は、ふつうのフォルダーと同じく行が残る。
    /// Review Focus 5)。同じパスの子が無くなっていたら印を捨てる (木から外れた節を指したままにしない)。前の子は読み直しの前にもう外れている
    /// (<see cref="LoadAsync"/> は仮の子だけの節しか読まない) ので、親の節が同じでも別でも、親のパスで見分ける。
    /// </summary>
    private void CarryForced(TreeNodeViewModel node, IReadOnlyList<TreeNodeViewModel> children)
    {
        if (_forced.Count == 0)
        {
            return;
        }
        // 木から外れた節だけ (同じフォルダーが別の枝にも節を持つとき、つながっている方の印は取らない: デスクトップの下とドライブの下など)
        foreach (var old in _forced.Where(n => n.Parent is { } p && string.Equals(p.ParsingName, node.ParsingName, StringComparison.OrdinalIgnoreCase) && !IsInTree(n)).ToList())
        {
            _forced.Remove(old);
            old.ForcedVisible = false;
            var heir = children.FirstOrDefault(c => c.Kind == TreeNodeKind.Folder && c.IsHiddenItem
                && string.Equals(c.ParsingName, old.ParsingName, StringComparison.OrdinalIgnoreCase));
            if (heir is not null)
            {
                heir.ForcedVisible = true;
                _forced.Add(heir);
            }
        }
    }

    /// <summary>列挙の結果の 1 つから、子の節を作る (読み込みと突き合わせで同じ作り方)。</summary>
    private TreeNodeViewModel NewFolderChild(TreeNodeViewModel node, string name, string parsing, uint attributes)
    {
        var icons = _services?.Icons;
        var child = new TreeNodeViewModel(this, TreeNodeKind.Folder, name, parsing, expandable: true, node) { Attributes = attributes };
        child.IsNetwork = node.IsNetwork || IsNetworkRoot(child.RootPath);
        if (child.RootPath is { } croot && _drives.TryGetValue(croot, out var d) && FileListViewModel.IsDriveRoot(parsing))
        {
            child.Icon = icons?.DriveIcon(d.Type);
        }
        else if (icons is not null)
        {
            SetIcon(icons, child, icons.TabIcon(parsing));
        }
        return child;
    }

    private TreeNodeViewModel NewMore(TreeNodeViewModel node, FolderResult r) =>
        new(this, TreeNodeKind.More, MoreText(r), "", expandable: false, node) { IsLoaded = true };

    private static string MoreText(FolderResult r) => $"…さらに {r.Total - r.Folders.Count} 件";

    // ---- 突き合わせの読み直し (0.2.4 設計 5.1、J15) ----

    /// <summary>突き合わせの結果 (追従が「見つからなかった」を覚えるかを、追従が今も最新かではなく、ここで決める。修正 1 回目 F1)。</summary>
    private enum ReconcileOutcome
    {
        /// <summary>列挙して当てた (列挙が上限で切られたときも)。</summary>
        Applied,

        /// <summary>列挙に失敗した (子は変えていない)。</summary>
        Failed,

        /// <summary>当てずに捨てた・始めなかった (待つ間の「更新」、対象外の節)。</summary>
        Discarded,
    }

    /// <summary>
    /// 読み済みの節の子を列挙し直して突き合わせる (追従が次の区切りを見つけられなかったとき。0.2.4 設計 5.1)。同じパスの子は<b>同じインスタンスのまま</b>残し
    /// (読み済み・展開・子孫・道筋の印 <see cref="TreeNodeViewModel.ForcedVisible"/> を保つ。名前と属性は列挙の結果に直す)、足りない子を足し、無くなった子を外し、
    /// 「…さらに N 件」を作り直す。子孫は読み直さない。利用者の「更新」(<see cref="Refresh"/>、子を捨てる) とは別の経路。
    /// 列挙はワーカー (<see cref="EnumerateFolders"/>)。待っている間に読み込みの世代 (<see cref="TreeNodeViewModel.LoadGeneration"/>) が変わったら (「更新」された) 結果を捨てて false。
    /// 列挙に失敗したら子を変えずに false。まだ読んでいない節は、ふつうの読み込み (<see cref="LoadAsync"/>) と同じ。同じ節の突き合わせの最中
    /// (結果を当てたあと、終わりの受けの前も) なら、その結果。UI スレッドで呼ぶ。
    /// </summary>
    internal Task<bool> ReconcileAsync(TreeNodeViewModel node)
    {
        if (node.Kind is not (TreeNodeKind.Favorites or TreeNodeKind.Favorite or TreeNodeKind.More or TreeNodeKind.Dummy) && !node.IsLoaded)
        {
            return LoadAsync(node);
        }
        var task = ReconcileOutcomeAsync(node);
        // 失敗した Task は、同期に投げずに失敗した Task のまま返す (呼び出し側の await が受ける)
        return task.IsCompletedSuccessfully ? Task.FromResult(task.Result == ReconcileOutcome.Applied) : AsBool(task);

        static async Task<bool> AsBool(Task<ReconcileOutcome> t) => await t == ReconcileOutcome.Applied;
    }

    /// <summary>
    /// <see cref="ReconcileAsync"/> の中身 (読み済みの節だけ)。結果の種類を返す。<paramref name="token"/> は一覧との突き合わせが始める読み直しの札
    /// (その読み直しの終わりで <see cref="TreeRowSync.Settled"/> に返す。ほかの経路は null)。
    /// <para>
    /// 行に走っている呼び出しが登録されていれば (<see cref="_reads"/>)、新しい呼び出しを始めず、登録も替えない (修正 4):
    /// 同じ世代の呼び出しなら、その結果を使う (結果を当てたあと、終わりの受けの前でも)。「更新」の前に始まった呼び出しなら (結果は捨てられる)、
    /// それが終わって登録が外れるのを待ち、登録を見直してから始める。<paramref name="stillWanted"/> (追従だけが渡す) があれば、その待ちのあと、
    /// 登録を見直す前に呼ぶ: false なら (待つ間に、頼んだ側の前提が崩れた) 読まずに「始めなかった」を返す (修正 5)。
    /// </para>
    /// </summary>
    private Task<ReconcileOutcome> ReconcileOutcomeAsync(TreeNodeViewModel node, TreeSyncDecision? token = null, Func<bool>? stillWanted = null)
    {
        if (node.Kind is TreeNodeKind.Favorites or TreeNodeKind.Favorite or TreeNodeKind.More or TreeNodeKind.Dummy || !node.IsLoaded)
        {
            return Task.FromResult(ReconcileOutcome.Discarded);
        }
        if (_reads.TryGetValue(node, out var running))
        {
            // 一覧との突き合わせ (token あり) は、行が最中でない (登録が無い) ときだけ始まるので、ここへは来ない
            return running.Generation == node.LoadGeneration ? running.Completion : AfterReleaseAsync(node, running, token, stillWanted);
        }
        if (_services is not { } services)
        {
            return Task.FromResult(ReconcileOutcome.Discarded);
        }
        // 登録は最初の await の前 (同期のうち) に足す。上で登録が無いことを確かめたので、ほかの呼び出しの登録を替えることは無い。
        // 登録は、足した時点から本物の終わり (Completion) を持つ: 加わった側は、いつ加わっても、この呼び出しの本当の結果を待つ (修正 5)
        var invocation = new ReadInvocation(token, node.LoadGeneration);
        _reads.Add(node, invocation);
        _ = RunReadAsync(node, services, invocation);
        return invocation.Completion;
    }

    /// <summary>
    /// 「更新」の前に始まった呼び出し <paramref name="stale"/> の登録が外れるのを待ってから、登録を見直して突き合わせる (<see cref="ReconcileOutcomeAsync"/>)。
    /// 待ちは長いことがある (古い列挙が戻るまで)。待ったあと、新しい読み取りを始める前に、頼んだ側がまだ読んでほしいか (<paramref name="stillWanted"/>) を確かめる。
    /// </summary>
    private async Task<ReconcileOutcome> AfterReleaseAsync(TreeNodeViewModel node, ReadInvocation stale, TreeSyncDecision? token, Func<bool>? stillWanted)
    {
        _waitingForRelease++;
        try
        {
            await stale.Released.Task.ConfigureAwait(true);
        }
        finally
        {
            _waitingForRelease--;
        }
        if (stillWanted is not null && !stillWanted())
        {
            return ReconcileOutcome.Discarded;
        }
        return await ReconcileOutcomeAsync(node, token, stillWanted).ConfigureAwait(true);
    }

    /// <summary>「更新」の前に始まった呼び出しの終わりを待っている突き合わせの頼みの数 (確認用の <see cref="WaitingForReleaseForHarness"/> だけが読む。決定には使わない)。</summary>
    private int _waitingForRelease;

    /// <summary>確認用: 「更新」の前に始まった呼び出しの終わりを待っている突き合わせの頼みの数。ハーネスが「待ちに入った」ことを確かめてから次へ進むために使う。</summary>
    internal int WaitingForReleaseForHarness => _waitingForRelease;

    /// <summary>
    /// 突き合わせの呼び出し 1 回 (修正 3・修正 4)。行ごとに 1 つだけ登録する (<see cref="_reads"/>)。始めるときに登録し、結果を当てたあと、
    /// 終わりの受け (<see cref="SettleRead"/>) が帳簿を付け、決め直す直前まで残す。登録を外せるのは、その呼び出しだけ (同一性で確かめる)。
    /// 一覧との突き合わせの札 (<see cref="Token"/>) を <see cref="TreeRowSync.Settled"/> に返せるのも、その呼び出しだけ。
    /// </summary>
    private sealed class ReadInvocation(TreeSyncDecision? token, int generation)
    {
        public TreeSyncDecision? Token { get; } = token;

        /// <summary>始めたときの行の読み込みの世代 (<see cref="TreeNodeViewModel.LoadGeneration"/>)。行の世代が進んでいたら (「更新」)、この呼び出しの結果は捨てられる。</summary>
        public int Generation { get; } = generation;

        // 継続は、async メソッドの Task が終わるときと同じ扱い (既定) にする: 待っている側の続きの走り方を、修正 4 までと変えない
        private readonly TaskCompletionSource<ReconcileOutcome> _completion = new();

        /// <summary>
        /// この呼び出しの終わり (終わりの受けまで済むと、結果か例外で終わる)。始めた側が受け取り、同じ行の追従・明示の突き合わせも、
        /// 新しい呼び出しを始める代わりにこれを待つ。登録を足す前に作るので、作りかけの結果を見せることは無い (修正 5)。
        /// </summary>
        public Task<ReconcileOutcome> Completion => _completion.Task;

        /// <summary>呼び出しを終える (<see cref="RunReadAsync"/> だけが、終わりの受けのあとに 1 回呼ぶ)。<paramref name="error"/> があれば、その例外で終える。</summary>
        public void Complete(ReconcileOutcome outcome, Exception? error)
        {
            if (error is null)
            {
                _completion.TrySetResult(outcome);
            }
            else
            {
                _completion.TrySetException(error);
            }
        }

        /// <summary>登録を外した (帳簿が済んだ) とき終わる。行が読み直しの最中でなくなるのを待つのに使う (控えの流し、ツリーからの作成、「更新」のあとの突き合わせ)。</summary>
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// 行 → その行で走っている突き合わせの呼び出し (どの経路の物も。行ごとに 1 つ)。これ 1 つが、「読み直しの最中」の印 (<see cref="IsReading"/>) と、
    /// 追従・明示の突き合わせ・ツリーからの作成が「加わる・待つ」相手を兼ねる (修正 4)。足すのは呼び出しを始めるとき、外すのはその呼び出しの終わりの受けだけ
    /// (結果を当てたときにも、「更新」でも、ほかの呼び出しからも外さない)。UI スレッドだけが触る。
    /// </summary>
    private readonly Dictionary<TreeNodeViewModel, ReadInvocation> _reads = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// 確認用: 突き合わせの結果を当てたあと、終わりの受けの前に待たせる口 (null = 待たない。UI スレッドで呼ぶ)。ハーネスが「当てたあと、帳簿の前」に一覧を届けるために使う。
    /// 製品のコードは設定しない。
    /// </summary>
    internal Func<TreeNodeViewModel, Task?>? SettleGateForHarness { get; set; }

    /// <summary>
    /// 登録済みの呼び出し <paramref name="invocation"/> を走らせる (投げない: 結果も例外も <see cref="ReadInvocation.Completion"/> に渡す)。
    /// <see cref="ReconcileCoreAsync"/> が例外で終わっても、終わりの受け (<see cref="SettleRead"/>) を通って自分の登録を外してから、その例外で終える (UI スレッドで)。
    /// 外さないと、失敗した Task が残り、同じ節の次の突き合わせがいつまでもその失敗を返す (0.2.4 Task 10: 作ったあとの突き合わせの失敗)。
    /// </summary>
    private async Task RunReadAsync(TreeNodeViewModel node, AppServices services, ReadInvocation invocation)
    {
        _reconcilesOpen++;
        var outcome = ReconcileOutcome.Failed;
        Exception? error = null;
        try
        {
            try
            {
                outcome = await ReconcileCoreAsync(node, services, invocation.Generation);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            try
            {
                if (SettleGateForHarness?.Invoke(node) is { } gate)
                {
                    await gate.ConfigureAwait(true);
                }
            }
            catch (Exception)
            {
                // 確認用の口の失敗は終わりの受けを止めない
            }
            // 突き合わせの終わりはどの経路の物もここを通る (一覧との突き合わせ・追従・ツリーからの作成)。UI スレッドで。
            // 帳簿を付け、自分の登録を外し、決め直す。ここで投げても突き合わせの結果は変えない
            try
            {
                SettleRead(node, outcome, invocation);
            }
            catch (Exception ex)
            {
                // 決め直しで投げても、行を最中のまま残さない
                Unregister(node, invocation);
                services.Log.Error(Module, "ツリーの読み直しのあと、一覧との突き合わせを決め直せませんでした", ex);
            }
        }
        finally
        {
            _reconcilesOpen--;
            // 結果を渡すのは、終わりの受け (帳簿・登録を外す・決め直し) のあと
            invocation.Complete(outcome, error);
        }
    }

    /// <summary>始めてから、終わりの受け (<see cref="SettleRead"/>) まで済んでいない突き合わせの呼び出しの数 (確認用の <see cref="SyncBusyCountForHarness"/> だけが読む。決定には使わない)。</summary>
    private int _reconcilesOpen;

    private async Task<ReconcileOutcome> ReconcileCoreAsync(TreeNodeViewModel node, AppServices services, int gen)
    {
        ReconcileCount++;
        var path = ListingPathOf(node);
        var root = node.RootPath;
        var network = node.IsNetwork;
        var comparer = services.NameComparer;
        var gate = ReconcileGateForHarness?.Invoke(node);
        var skip = TreeReadSkipsForHarness;
        var result = await Task.Run(() => EnumerateFolders(services, path, root, network, comparer, skip)).ConfigureAwait(false);
        ReconcileEnumeratedForHarness?.Invoke(node);
        if (gate is not null)
        {
            await gate.ConfigureAwait(false);
        }
        return await _dispatcher.InvokeAsync(() => ApplyReconciled(node, result, gen));
    }

    /// <summary>
    /// 確認用: 突き合わせの列挙の結果を受け取ったあと (当てる前。ワーカーのスレッドで呼ぶ。null = 呼ばない)。ハーネスが「列挙のあとで中身を変える」を作るために使う。
    /// 製品のコードは設定しない。
    /// </summary>
    internal Action<TreeNodeViewModel>? ReconcileEnumeratedForHarness { get; set; }

    private ReconcileOutcome ApplyReconciled(TreeNodeViewModel node, FolderResult r, int gen)
    {
        if (node.LoadGeneration != gen)
        {
            // 待っている間に「更新」された: 結果は捨てる (新しい読み込みには触れない)
            return ReconcileOutcome.Discarded;
        }
        // 行の登録 (_reads) はここでは外さない: 終わりの受けが帳簿を付けるまで、行は「最中」のままで、追従・明示の突き合わせはこの呼び出しに加わる (修正 4)
        if (!node.IsLoaded || !IsInTree(node))
        {
            // 待っている間に、親の「更新」・ドライブの抜けで木から外れた (Task 6 修正 2): 外れた節には書かない
            return ReconcileOutcome.Discarded;
        }
        if (!r.Ok)
        {
            // 読めなかった: 子は変えない (閉じもしない。追従は今までどおり親で止まる)
            return ReconcileOutcome.Failed;
        }
        // 列挙が上限 (MaxChildren) で切られた: 切られた列に無い子は「消えた」とは限らない (列の後ろに居るだけかもしれない)。
        // 今の子は 1 つも外さず、切られた列の後ろにそのまま残し、末尾に「…さらに」を置く (修正 1 回目 F2)。
        // 節の数は、今の子 + 列挙の結果 (上限まで) に収まる
        var cut = r.Total > r.Folders.Count;
        var existing = node.AllChildren.Where(c => c.Kind == TreeNodeKind.Folder).ToList();
        var match = TreeReconcile.Match(existing.Select(c => c.ParsingName).ToList(), r.Folders.Select(f => f.ParsingName).ToList());
        var kept = new HashSet<TreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        var children = new List<TreeNodeViewModel>(r.Folders.Count + 1);
        for (var i = 0; i < r.Folders.Count; i++)
        {
            var (name, parsing, attributes) = r.Folders[i];
            if (match[i] >= 0)
            {
                // 同じ節のまま。列挙で変わりうる表示の値だけ直す (パスの大小の綴りは作ったときのまま: ParsingName は変えられない)
                var same = existing[match[i]];
                if (!string.Equals(same.Name, name, StringComparison.Ordinal))
                {
                    same.Name = name;
                }
                same.Attributes = attributes;
                kept.Add(same);
                children.Add(same);
            }
            else
            {
                children.Add(NewFolderChild(node, name, parsing, attributes));
            }
        }
        var unmatched = existing.Where(c => !kept.Contains(c)).ToList();
        if (cut)
        {
            // 列の後ろの子 (今の並びの順)。読み直さない
            children.AddRange(unmatched);
            unmatched.Clear();
            var more = node.AllChildren.FirstOrDefault(c => c.Kind == TreeNodeKind.More);
            if (more is null)
            {
                more = NewMore(node, r);
            }
            else
            {
                more.Name = MoreText(r);
            }
            children.Add(more);
        }
        DropForcedUnder(unmatched);
        ForceSelectedPath(kept);
        // 残る子の行は抜かずに、足りない子・無くなった子だけを行の列に出し入れする (変わる子が多いときは入れ替えの知らせ 1 回)
        node.SetAllChildren(children, ShowHidden, keepRows: true);
        return ReconcileOutcome.Applied;
    }

    /// <summary>
    /// 突き合わせで残した子のうち、選択中の節かその祖先で、新しい属性では隠す項目になったものに道筋の印を立てる (修正 1 回目 F3)。
    /// 見える子を作り直す前に立てるので、設定が非表示でも行は抜けず、選択も動かない (フォルダーが在る限り、突き合わせは選択を動かさない)。
    /// 印は <see cref="_forced"/> に入り、タブが離れた追従の終わりに倒れる (<see cref="ReleaseForced"/>)。
    /// </summary>
    private void ForceSelectedPath(IReadOnlySet<TreeNodeViewModel> kept)
    {
        if (_marked is not { } marked)
        {
            return;
        }
        for (var n = marked; n is not null; n = n.Parent)
        {
            if (kept.Contains(n) && n.IsHiddenItem)
            {
                n.ForcedVisible = true;
                _forced.Add(n);
            }
        }
    }

    /// <summary>
    /// 突き合わせで外した子 (とその子孫) が道筋の印 (<see cref="_forced"/>) を持っていたら、印を倒して帳簿から外す
    /// (外れた節を指したままにしない。同じパスの子は同じインスタンスで残るので、移す先は無い)。
    /// </summary>
    private void DropForcedUnder(IEnumerable<TreeNodeViewModel> removed)
    {
        if (_forced.Count == 0)
        {
            return;
        }
        var gone = new HashSet<TreeNodeViewModel>(removed, ReferenceEqualityComparer.Instance);
        if (gone.Count == 0)
        {
            return;
        }
        foreach (var n in _forced.ToList())
        {
            for (var a = n; a is not null; a = a.Parent)
            {
                if (gone.Contains(a))
                {
                    _forced.Remove(n);
                    n.ForcedVisible = false;
                    break;
                }
            }
        }
    }

    /// <summary>突き合わせの読み直しを始めた回数 (確認用)。最初の読み込み (<see cref="LoadAsync"/>) は数えない。</summary>
    internal int ReconcileCount { get; private set; }

    /// <summary><see cref="FollowNow"/> が頼まれた回数 (確認用。追従を始めたかどうかによらず数える)。</summary>
    internal int FollowNowCount { get; private set; }

    /// <summary>
    /// 確認用: 突き合わせの結果を当てる前に待たせる口 (null = 待たない。UI スレッドで、突き合わせを始めるときに呼ぶ)。
    /// 最初の読み込みの口 <see cref="LoadGateForHarness"/> とは別 (あちらは最初の読み込みだけを数える)。
    /// </summary>
    internal Func<TreeNodeViewModel, Task?>? ReconcileGateForHarness { get; set; }

    /// <summary>確認用: 追従の覚え (<see cref="FollowMissMemo"/>) の「今」を差し替える時計 (null = サービスの時計)。</summary>
    internal TndFinder.Core.Time.IClock? ClockForHarness { get; set; }

    /// <summary>追従で、読み直しても見つからなかった組 (親・名前) の覚え。同じ組は 30 秒の間読み直さない。</summary>
    private readonly FollowMissMemo _followMisses = new();

    /// <summary>確認用: 追従の「見つからなかった」の覚え (読むだけに使う)。</summary>
    internal FollowMissMemo FollowMissesForHarness => _followMisses;

    /// <summary>確認用: 覚えの「今」(<see cref="ClockForHarness"/> があればその時刻)。</summary>
    internal DateTimeOffset NowForHarness => Now();

    private DateTimeOffset Now() => (ClockForHarness ?? _services?.Clock)?.UtcNow ?? DateTimeOffset.UtcNow;

    /// <summary>木につながっているか (設定で隠れている子も含めて、親の読んだ子の全部と最上位の列にたどれる)。</summary>
    private bool IsInTree(TreeNodeViewModel node)
    {
        var n = node;
        for (; n.Parent is { } p; n = p)
        {
            if (!p.AllChildren.Contains(n))
            {
                return false;
            }
        }
        return Roots.Contains(n);
    }

    /// <summary>右クリックの「更新」: 子を捨てて、開いていれば読み直す。お気に入りは作業場から作り直す。</summary>
    public void Refresh(TreeNodeViewModel node)
    {
        if (node.Kind == TreeNodeKind.Favorites)
        {
            RebuildFavorites();
            return;
        }
        if (node.Kind is TreeNodeKind.Favorite or TreeNodeKind.More or TreeNodeKind.Dummy)
        {
            return;
        }
        node.LoadGeneration++;
        _loads.Remove(node);
        // 待っている突き合わせの結果は世代で捨てる (帳簿も付けない)。その呼び出しの登録は、その呼び出しが終わるときに自分で外す。
        // 次の突き合わせは、それを待ってから新しく始める (ReconcileOutcomeAsync)
        // 利用者が読み直した: 追従の「見つからなかった」の覚えを消す (次の追従は、また見つからなければ 1 回読み直してよい)
        _followMisses.Forget(node.ParsingName);
        // タブの一覧との突き合わせの状態も全部消す (同じ集まりでも、次に食い違えばまた 1 回読み直す)。待っている一覧との突き合わせの帳簿は付けない
        node.Sync.Reset();
        node.IsLoading = false;
        node.ResetToDummy();
        if (!node.IsExpanded)
        {
            return;
        }
        if (IsRootDown(node))
        {
            node.IsDown = true;
            node.SetExpandedSilently(false);
            return;
        }
        _ = LoadAsync(node);
    }

    // ---- タブの一覧との突き合わせ (0.2.5 設計 3.3、L04) ----

    // 決めるのは行ごとの TreeRowSync (Core) だけ。ここは、きっかけ (一覧が届いた・操作の読み直しの頼み・読み直しが終わった・ツリーを表示した) を
    // その状態へ渡し、返った決定 (何もしない・読む・控える) を行う。控えはフォルダーのパスだけを持ち、行の状態は行が持つ (Task 6 修正 2)。

    /// <summary>
    /// ツリーが見えていない間に「読むべき」と決まった行のフォルダーのパス (古い順。行を探したパスで、「デスクトップ」の行なら <see cref="DesktopFolder"/>)。
    /// ツリーを表示したとき、古い順に 1 件ずつ行を探し直し、行の状態で決め直す。印も一覧の集まりも持たない。
    /// </summary>
    private readonly List<string> _pendingSync = new();

    /// <summary>控え (<see cref="_pendingSync"/>) の上限。超えたら古い物から捨てる (捨てたのは順番だけで、行の状態は行に残る。次の一覧でまた決まる)。</summary>
    private const int PendingSyncCapacity = 64;

    /// <summary>確認用: 控えの上限を差し替える (null = <see cref="PendingSyncCapacity"/>)。製品のコードは設定しない。</summary>
    internal int? PendingSyncCapacityForHarness { get; set; }

    /// <summary>確認用: ツリーが見えていない間に控えた行の数。</summary>
    internal int PendingSyncCountForHarness => _pendingSync.Count;

    /// <summary>控えを流している最中 (1 つだけ。1 行ずつ読み終えてから次へ)。</summary>
    private bool _drainingSync;

    /// <summary>確認用: 終わりの受けまで済んでいない突き合わせの呼び出しの数 (どの経路の物も) と、控えを流している最中か。</summary>
    internal int SyncBusyCountForHarness => _reconcilesOpen + (_drainingSync ? 1 : 0);

    /// <summary>
    /// 表示中のタブの一覧が本物の中身 (Live) を受け取った (<see cref="FileListViewModel"/> の Apply から。UI スレッド)。<paramref name="items"/> は一覧の中身の全部
    /// (一覧の隠し項目の除外の前)。<paramref name="folder"/> に当たる行の全部 (<see cref="SyncRowsOf"/>) のうち、読み込み済み・読み込み中でない・「…さらに」で切れていない・
    /// 根が生きている行に、一覧の側のフォルダーの名前の集まりを渡し (<see cref="TreeRowSync.Observe"/>)、返った決定を行う。当たらない行は名前を取り出す前に抜ける。
    /// ここではディスクを読まない (読むのは突き合わせの中だけ)。
    /// </summary>
    internal void OnListingSeen(string folder, IReadOnlyList<TndFinder.Core.Model.ListingEntry> items)
    {
        IReadOnlyList<string>? listed = null;
        foreach (var row in SyncRowsOf(folder))
        {
            if (!IsSyncEligible(row, folder))
            {
                continue;
            }
            listed ??= TreeListingSync.FolderNames(items, ShowHidden);
            Act(row, folder, row.Sync.Observe(listed, TreeNamesOf(row), IsReading(row), _isShown));
        }
    }

    /// <summary>行が一覧との突き合わせの対象か (読み込み済み・読み込み中でない・「…さらに」で切れていない・<paramref name="key"/> の根が生きている)。</summary>
    private bool IsSyncEligible(TreeNodeViewModel row, string key) =>
        row.IsLoaded && !row.IsLoading && !EndsWithMore(row) && !IsRootDownAt(key);

    /// <summary>
    /// 行が読み直しの最中か: 突き合わせの呼び出しが行に登録されている (<see cref="_reads"/>。どの経路の物も)。登録は、結果を当てたあと、帳簿を付けて決め直す
    /// 直前まで残る (修正 3)。最中は何も決めない (<see cref="TreeRowSync.Decide"/>)。
    /// </summary>
    private bool IsReading(TreeNodeViewModel row) => _reads.ContainsKey(row);

    /// <summary>確認用: 行にいま登録されている突き合わせの呼び出し (無ければ null)。ハーネスは同じ物かどうか (同一性) と、有るか無いかだけを見る。</summary>
    internal object? RunningReadForHarness(TreeNodeViewModel row) => _reads.GetValueOrDefault(row);

    /// <summary>行の子の名前: 読んだ子の全部から今の設定で見える物 (道筋のために出している隠しフォルダーは、設定が非表示なら数えない。一覧の側も数えないので)。</summary>
    private List<string> TreeNamesOf(TreeNodeViewModel row)
    {
        var show = ShowHidden;
        return row.AllChildren.Where(c => c.Kind == TreeNodeKind.Folder && (show || !c.IsHiddenItem)).Select(c => c.Name).ToList();
    }

    /// <summary>
    /// 行の状態が返した決定を行う。読む: 追従の「見つからなかった」の覚えを消し、突き合わせを始める (待たない。<see cref="DrainPendingSyncAsync"/> だけが待つ)。
    /// 控える: 行を探したパス <paramref name="key"/> を控えに足す。
    /// </summary>
    private Task Act(TreeNodeViewModel row, string key, TreeSyncDecision decision)
    {
        switch (decision.Action)
        {
            case TreeSyncAction.StartRead:
                return StartSyncRead(row, decision);
            case TreeSyncAction.Queue:
                NotePendingSync(key);
                return Task.CompletedTask;
            default:
                return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 一覧との突き合わせの読み直しを始める。札 (<paramref name="token"/>) は、その突き合わせの呼び出しの登録が持ち、終わりの受け (<see cref="SettleRead"/>) が
    /// <see cref="TreeRowSync.Settled"/> に返す。返す Task は読み直しが終わる (帳簿まで済む) と終わる。投げない (ログだけ)。
    /// </summary>
    private Task StartSyncRead(TreeNodeViewModel row, TreeSyncDecision token)
    {
        // 作ったフォルダーへすぐタブを移したとき、30 秒の覚えで止まらないように
        _followMisses.Forget(row.ParsingName);
        Task<ReconcileOutcome> task;
        try
        {
            // 行は最中でない (登録が無い) ときだけここへ来るので、走っている突き合わせを返されることは無く、必ず新しい呼び出しになる
            task = ReconcileOutcomeAsync(row, token);
        }
        catch (Exception ex)
        {
            _services?.Log.Error(Module, "タブの一覧に合わせてツリーを読み直せませんでした", ex);
            return Task.CompletedTask;
        }
        return LogFaultAsync(task);

        async Task LogFaultAsync(Task<ReconcileOutcome> t)
        {
            try
            {
                await t.ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _services?.Log.Error(Module, "タブの一覧に合わせてツリーを読み直せませんでした", ex);
            }
        }
    }

    /// <summary>
    /// 突き合わせの呼び出しが終わった (どの経路の物も。<see cref="RunReadAsync"/> の終わりで、UI スレッド)。修正 3 の 1 つの決まり: 走っている読み直しは
    /// まだ行を変えうるので、それが終わるまで行について何も決めず、帳簿も付けない。終わりを受けるのは、その読み直しを始めた呼び出しだけ。
    /// <list type="bullet">
    /// <item>帳簿: 一覧との突き合わせの札を持つ呼び出しで、行が木につながり世代が同じなら、自分の札を <see cref="TreeRowSync.Settled"/> に返す
    /// (「更新」で世代が進んでいたら付けない)。</item>
    /// <item>登録: 帳簿のあと、決め直す直前に、自分の登録を外す (<see cref="Unregister"/>。行の登録は呼び出しの間ずっと自分の物: ほかの呼び出しは加わるか待つ。修正 4)。</item>
    /// <item>決め直し: 行が木につながっていて、言われた (ほかの経路の物・世代が変わった物は常に) なら、今の子で決め直す。ほかの呼び出しを理由に飛ばすことは無い。</item>
    /// </list>
    /// </summary>
    private void SettleRead(TreeNodeViewModel node, ReconcileOutcome outcome, ReadInvocation invocation)
    {
        var attached = IsInTree(node);
        var valid = attached && node.LoadGeneration == invocation.Generation;
        var again = true;
        if (invocation.Token is { } token && valid)
        {
            again = node.Sync.Settled(token, outcome switch
            {
                ReconcileOutcome.Applied => TreeSyncOutcome.Applied,
                ReconcileOutcome.Failed => TreeSyncOutcome.Failed,
                _ => TreeSyncOutcome.Discarded,
            });
        }
        Unregister(node, invocation);
        if (attached && again)
        {
            DecideRow(node);
        }
    }

    /// <summary>呼び出しの登録を外す (行に登録されているのがその呼び出しのときだけ。同一性で確かめる)。待っている物 (<see cref="ReadInvocation.Released"/>) を進める。</summary>
    private void Unregister(TreeNodeViewModel node, ReadInvocation invocation)
    {
        if (_reads.TryGetValue(node, out var current) && ReferenceEquals(current, invocation))
        {
            _reads.Remove(node);
        }
        invocation.Released.TrySetResult();
    }

    /// <summary>行に登録されている突き合わせの呼び出しが無くなるまで待つ (控えの流しが、行の終わりの受けが始めた次の読み直しまで待つため)。</summary>
    private async Task WaitIdleAsync(TreeNodeViewModel row)
    {
        while (_reads.TryGetValue(row, out var invocation))
        {
            await invocation.Released.Task.ConfigureAwait(true);
        }
    }

    /// <summary>行の状態で決め直す (読み直しが終わったとき)。することが無い・対象外の行は何もしない。</summary>
    private void DecideRow(TreeNodeViewModel row)
    {
        if (!row.Sync.HasWork || SyncKeyOf(row) is not { } key || !IsSyncEligible(row, key))
        {
            return;
        }
        _ = Act(row, key, row.Sync.Decide(TreeNamesOf(row), IsReading(row), _isShown));
    }

    /// <summary>行のフォルダーのファイルシステムのパス (「デスクトップ」の行は <see cref="DesktopFolder"/>。求まっていなければ null)。</summary>
    private string? SyncKeyOf(TreeNodeViewModel row) =>
        row.Kind == TreeNodeKind.Desktop ? DesktopFolder : FileListViewModel.IsFileSystemPath(row.ParsingName) ? row.ParsingName : null;

    /// <summary>
    /// 自分の操作の行き先のうち、表示中のタブで読み直さなかったフォルダー (<see cref="MainViewModel"/> の RefreshFolders から。UI スレッド)。
    /// 当たる行の全部 (<paramref name="except"/> の行のインスタンスだけは除く: ツリーからの作成が自分で読み直す行) のうち、対象の行に「比べずに読み直す」を頼む
    /// (<see cref="TreeRowSync.RequestRead"/>)。読み直しの最中なら、終わったときに決め直して読む。ツリーが見えていなければ控える。
    /// </summary>
    internal void ReconcileFolders(IEnumerable<string> folders, TreeNodeViewModel? except = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !FileListViewModel.IsFileSystemPath(folder) || !seen.Add(Path.TrimEndingDirectorySeparator(folder)))
            {
                continue;
            }
            foreach (var row in SyncRowsOf(folder))
            {
                if (ReferenceEquals(row, except) || !IsSyncEligible(row, folder))
                {
                    continue;
                }
                _ = Act(row, folder, row.Sync.RequestRead(TreeNamesOf(row), IsReading(row), _isShown));
            }
        }
    }

    /// <summary>控えにパスを足す (区切りの末尾をそろえて同じパスは新しい側へ移す。上限を超えたら古い物から捨てる: 捨てたのは順番だけ)。</summary>
    private void NotePendingSync(string key, bool front = false)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(key);
        var at = _pendingSync.FindIndex(p => string.Equals(Path.TrimEndingDirectorySeparator(p), trimmed, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            _pendingSync.RemoveAt(at);
        }
        if (front)
        {
            _pendingSync.Insert(0, key);
        }
        else
        {
            _pendingSync.Add(key);
        }
        var capacity = PendingSyncCapacityForHarness ?? PendingSyncCapacity;
        while (_pendingSync.Count > capacity)
        {
            _pendingSync.RemoveAt(0);
        }
    }

    /// <summary>
    /// ツリーを表示した (<see cref="IsShown"/>): 控えを古い順に 1 件ずつ取り出して行を探し直し、行の状態で決め直す (<see cref="TreeRowSync.Decide"/>)。
    /// 読むと決まった行は、読み終える (帳簿まで済む) のを待ってから次へ (同時に走る流しの読み直しは 1 つ)。途中でツリーがまた隠れたら、その行の決定が
    /// 「控える」になり、パスを控えに戻して止まる (残りは控えたまま)。行ごとに例外を受けてログに書き、続ける。流しは同時に 1 つだけ。
    /// </summary>
    private async Task DrainPendingSyncAsync()
    {
        if (_drainingSync || _pendingSync.Count == 0)
        {
            return;
        }
        _drainingSync = true;
        try
        {
            while (_isShown && _pendingSync.Count > 0)
            {
                var key = _pendingSync[0];
                _pendingSync.RemoveAt(0);
                List<TreeNodeViewModel> rows;
                try
                {
                    rows = SyncRowsOf(key);
                }
                catch (Exception ex)
                {
                    _services?.Log.Error(Module, "ツリーを表示したあと、控えた行を探せませんでした", ex);
                    continue;
                }
                foreach (var row in rows)
                {
                    try
                    {
                        // 前の行を待つ間に、親の「更新」でこの行が木から外れたかもしれない: 外れた行は読まない
                        if (!IsInTree(row) || !IsSyncEligible(row, key))
                        {
                            continue;
                        }
                        var decision = row.Sync.Decide(TreeNamesOf(row), IsReading(row), _isShown);
                        if (decision.Action == TreeSyncAction.Queue)
                        {
                            // また隠れた: このパスを控えの先頭に戻して止まる (次に表示したとき、ほかのパスより先に)
                            NotePendingSync(key, front: true);
                            break;
                        }
                        await Act(row, key, decision).ConfigureAwait(true);
                        // その行の終わりの受けが次の読み直しを始めていれば、それも終わるまで待ってから次の行へ (同時に走る流しの読み直しは 1 つ)
                        await WaitIdleAsync(row).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        _services?.Log.Error(Module, "ツリーを表示したあと、控えた行を読み直せませんでした", ex);
                    }
                }
            }
        }
        finally
        {
            _drainingSync = false;
        }
    }

    /// <summary>
    /// 一覧のフォルダー <paramref name="folder"/> に当たる行の全部。デスクトップの実パス (<see cref="DesktopFolder"/>) なら「デスクトップ」の行と、
    /// 木の中でパスがちょうど一致する行 (ドライブの最上位と「PC」の下のドライブ、デスクトップの実フォルダーの行など)。お気に入りの行は含めない。
    /// 探し方は、最上位からパスの区切りをたどって降りるだけ (パスの道筋の行と、その兄弟の名前を比べる。閉じた行の下の、道筋から外れた枝はたどらない)。
    /// 読んだ子の全部 (<see cref="TreeNodeViewModel.AllChildren"/>) をたどる: 設定で隠れている読み込み済みの隠しフォルダーの行も見つける。
    /// 最上位からたどるので、見つかる行はどれも木につながっている。ディスクには触れない。
    /// パスの綴りは区切りの末尾だけをそろえる (ジャンクションは見ない)。割り当て済みの共有の UNC は、追従と同じ読み替え (<see cref="TreeSpellingOf"/>) で
    /// ドライブ文字の形にしてから探す (ツリーの行はドライブ文字の形。0.2.5 最終の直し W1)。
    /// </summary>
    private List<TreeNodeViewModel> SyncRowsOf(string folder)
    {
        var rows = new List<TreeNodeViewModel>();
        if (string.IsNullOrEmpty(folder) || !FileListViewModel.IsFileSystemPath(folder))
        {
            return rows;
        }
        var spelled = folder;
        folder = TreeSpellingOf(folder);
        if (DesktopFolder is { } desktop && (SamePath(desktop, folder) || SamePath(desktop, spelled)))
        {
            rows.Add(DesktopNode);
        }
        var stack = new Stack<TreeNodeViewModel>();
        foreach (var root in Roots)
        {
            stack.Push(root);
        }
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            switch (n.Kind)
            {
                case TreeNodeKind.Pc or TreeNodeKind.Desktop:
                    // 名前がパスでない最上位: 子 (ドライブ・デスクトップの中のフォルダー) を 1 段だけ見る
                    foreach (var c in n.AllChildren)
                    {
                        stack.Push(c);
                    }
                    continue;
                case TreeNodeKind.Drive or TreeNodeKind.Folder:
                    break;
                default:
                    continue;
            }
            var p = n.ParsingName;
            if (SamePath(p, folder))
            {
                rows.Add(n);
                continue;
            }
            if (!folder.StartsWith(p.EndsWith('\\') ? p : p + "\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            foreach (var c in n.AllChildren)
            {
                stack.Push(c);
            }
        }
        return rows;

        static bool SamePath(string a, string b) =>
            string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// ツリーの行の綴りでのパス: 割り当て済みの共有の UNC なら、そのドライブ文字の形 (<see cref="PathNormalizer.Normalize"/>)。ほかは渡したまま。
    /// 追従 (<see cref="FollowAsync"/>) と一覧との突き合わせ (<see cref="SyncRowsOf"/>) が同じ決まりで行を探すための 1 か所。
    /// 対応表 (<see cref="MappedDrives"/>) はドライブの一覧から作るメモリの中の表で、ディスクにもネットワークにも触れない。UNC でなければ表も作らない。
    /// </summary>
    private string TreeSpellingOf(string path) =>
        PathNormalizer.Classify(path) == PathKind.Unc && MappedDrives() is { } map ? PathNormalizer.Normalize(path, map) : path;

    // ---- 新しいフォルダー (右クリックの「新しいフォルダー…」、0.2.4 設計 5.2、K02) ----

    /// <summary>その行のフォルダーの中に新しいフォルダーを作れるか (作る場所 <see cref="CreateTargetOf"/> が求まる)。</summary>
    public bool CanCreateFolderIn(TreeNodeViewModel node) => CreateTargetOf(node) is not null;

    /// <summary>
    /// その行の「新しいフォルダー…」で作る場所 (作れない行は null)。「デスクトップ」の行は、起動時に求めた実パス <see cref="DesktopFolder"/>
    /// (求まっていなければ null。0.2.5 設計 6.1、L05)。ほかは、移動できる行で、ファイルシステムのフォルダー (「PC」などの特別な場所は除く)、
    /// 根が切断中でない (切断中に見せている行も除く)、「お気に入り」の見出しとお気に入りの 1 件 (「更新」と同じく無効)・「…さらに」・仮の子でないとき、行の名前。
    /// </summary>
    internal string? CreateTargetOf(TreeNodeViewModel node)
    {
        if (node.Kind == TreeNodeKind.Desktop)
        {
            return DesktopFolder;
        }
        return node.Kind is not (TreeNodeKind.Favorites or TreeNodeKind.Favorite or TreeNodeKind.More or TreeNodeKind.Dummy)
            && node.IsNavigable && FileListViewModel.IsFileSystemPath(node.ParsingName) && !node.IsDown && !IsRootDown(node)
            ? node.ParsingName
            : null;
    }

    /// <summary>
    /// <paramref name="node"/> のフォルダーの中に <paramref name="name"/> のフォルダーを作る (一覧と同じ <see cref="ShellFileOps.CreateAsync"/>)。
    /// どの結果でも (失敗・中止でもシェルが途中まで作ったかもしれないので。アドレスの行の「＋」と同じ)、そのフォルダーを表示しているタブの一覧の読み直しを頼む。
    /// 作れた (<see cref="ShellOpOutcome.Done"/>) か、結果を確かめられなかった (<see cref="ShellOpOutcome.Unconfirmed"/>。できているかもしれない) ときは、
    /// 節が読み込み済みなら突き合わせで読み直し (ほかの展開は保つ)、節を開く (まだ読んでいなければ開くことで読む)。この読み直しは始めるだけで待たない
    /// (共有フォルダーの列挙は遅い。名前の欄は作成の結果で閉じる。最終レビューの F1)。作れた名前が隠し項目で、隠し項目を表示しない設定なら、
    /// 状態バーで 1 回知らせる (一覧の側と同じ文 <see cref="FileListViewModel.HiddenItemNotShownStatus"/>)。タブは移さない。ツリーの選択も変えない。
    /// 例外は作成の呼び出しのときだけ「新しいフォルダーを作れませんでした」でログに書いて <see cref="ShellOpOutcome.Failed"/>。作れたあとの読み直しの失敗は
    /// ログに書くだけで、結果は作成の結果のまま (フォルダーはもう在る。行は利用者の「更新」で出る)。
    /// </summary>
    internal async Task<ShellOpOutcome> CreateFolderAsync(TreeNodeViewModel node, string name)
    {
        var services = _services;
        // 作る場所は 1 回だけ求め、作成と一覧の読み直しの両方に同じパスを使う (「デスクトップ」の行は実パス。行の突き合わせはその行のまま)
        if (services?.FileOps is not { } ops || CreateTargetOf(node) is not { } target)
        {
            return ShellOpOutcome.Failed;
        }
        ShellOpResult? result = null;
        // 「元に戻す」の席 (0.3.0 Task 9): 最初の await の前に取る。作成の呼び出しが終わったら (例外でも) すぐ 1 回だけ埋めるか捨てる
        // (ここから先は投げない: 読み直しは始めるだけ、ShowCreatedAsync は投げない)
        var undo = services.UndoService;
        var slot = undo.Begin();
        UndoRecord? record = null;
        // シェルへ渡したか (呼び出しそのものが投げた = 渡す前。最後の直しの X1)
        var handed = false;
        try
        {
            // 帳簿で、関わりの在る前の操作を待つときだけ知らせる (R08)
            var creating = ops.CreateAsync(target, name, folder: true,
                onWaiting: () => _main.StatusBar.ShowTransient(FileListViewModel.CreateWaitingStatus, 5));
            handed = true;
            result = await creating.ConfigureAwait(true);
            record = UndoService.ForCreate(result, name, folder: true);
        }
        catch (Exception ex)
        {
            services.Log.Error(Module, "新しいフォルダーを作れませんでした", ex);
            // シェルへ渡したあとの想定外の例外 (取り消しを除く): できたかもしれないので印 (X1)
            record = handed && ex is not OperationCanceledException ? UndoService.ForUnexpected(name) : null;
        }
        finally
        {
            undo.End(slot, record);
        }
        var outcome = result?.Outcome ?? ShellOpOutcome.Failed;
        // 作れた (かもしれない) ときは、この行の読み直しは下の ShowCreatedAsync が持つ: 一覧の読み直しは頼むが、ツリーへの直接の突き合わせからは、この行のインスタンスだけを除く
        // (除かないと、作ったあとの同じ中身を 2 回列挙する。同じフォルダーを指すほかの行 (「デスクトップ」の行と実フォルダーの行など) には読み直しを頼む。修正 2)
        var treeOwnsRead = outcome is ShellOpOutcome.Done or ShellOpOutcome.Unconfirmed;
        RefreshListsAfterCreate(target, services, treeOwnsRead ? node : null);
        if (outcome is ShellOpOutcome.Done or ShellOpOutcome.Unconfirmed)
        {
            // フォルダーはもう在る (かもしれない): ここから先の失敗は結果を変えない (ShowCreatedAsync は投げない)。待たない
            if (outcome == ShellOpOutcome.Done && !ShowHidden && TndFinder.Core.Listing.ItemFade.IsHiddenItem(Path.GetFileName((result?.Path ?? name).TrimEnd('\\')), 0))
            {
                _main.StatusBar.ShowTransient(FileListViewModel.HiddenItemNotShownStatus, 5);
            }
            _ = ShowCreatedAsync(node, services);
        }
        return outcome;
    }

    /// <summary>作ったあと (<see cref="CreateFolderAsync"/>): 作った場所 <paramref name="folder"/> (<see cref="CreateTargetOf"/>) を表示しているタブの一覧を読み直す。投げない (ログだけ)。</summary>
    private void RefreshListsAfterCreate(string folder, AppServices services, TreeNodeViewModel? treeOwnedRow)
    {
        try
        {
            _main.RefreshFoldersAfterOperation(new[] { folder }, treeOwnedRow);
        }
        catch (Exception ex)
        {
            services.Log.Error(Module, "新しいフォルダーを作ったあと、一覧を読み直せませんでした", ex);
        }
    }

    /// <summary>
    /// 作ったあと (<see cref="CreateFolderAsync"/>。待たずに走らせる): 節の子を読み直して開く。どこで失敗しても投げない (ログだけ)。
    /// 作る前に始まっていた読み込み・突き合わせは、作ったフォルダーを見ていないかもしれないので、終わるのを待ってから新しく突き合わせる。
    /// </summary>
    private async Task ShowCreatedAsync(TreeNodeViewModel node, AppServices services)
    {
        try
        {
            if (_loads.TryGetValue(node, out var loading))
            {
                await loading.ConfigureAwait(true);
            }
            // 作る前に始まっていた突き合わせ (結果を当てたあと、終わりの受けの前の物も) は、終わって登録が外れるのを待つ (修正 4)。
            // そのあとの突き合わせ (下の ReconcileOutcomeAsync) は登録を見直す: 待つ間に始まった読み直し (作ったあとの列挙) があれば加わり、無ければ新しく始める
            if (_reads.TryGetValue(node, out var running))
            {
                await running.Released.Task.ConfigureAwait(true);
            }
        }
        catch (Exception)
        {
            // 前の読み込みの失敗は、その経路が扱う。ここでは新しく突き合わせる
        }
        // 作る間・待つ間に親の「更新」・ドライブの抜けで木から外れた行は、読まず、開かない (Task 6 修正 2)
        if (!IsInTree(node))
        {
            return;
        }
        try
        {
            if (node.IsLoaded)
            {
                var reconciled = await ReconcileOutcomeAsync(node).ConfigureAwait(true);
                if (reconciled != ReconcileOutcome.Applied)
                {
                    services.Log.Info(Module, $"新しいフォルダーを作ったあと、ツリーを読み直せませんでした ({reconciled})");
                }
            }
        }
        catch (Exception ex)
        {
            services.Log.Error(Module, "新しいフォルダーを作ったあと、ツリーを読み直せませんでした", ex);
        }
        if (!IsInTree(node))
        {
            return;
        }
        try
        {
            // まだ読んでいなければ、開くことで読む (作ったあとの列挙なので、新しいフォルダーも入る)
            node.IsExpanded = true;
        }
        catch (Exception ex)
        {
            services.Log.Error(Module, "新しいフォルダーを作ったあと、ツリーの行を開けませんでした", ex);
        }
    }

    private bool IsRootDown(TreeNodeViewModel node) => IsRootDownOf(node.RootPath);

    /// <summary>
    /// ファイルシステムのパス <paramref name="path"/> の根が切断中か (一覧との突き合わせ。「デスクトップ」の行は名前が特別な名前で根を持たないので、
    /// 行を探したパス = <see cref="DesktopFolder"/> の根で見る。G5)。監視役を読むだけ。
    /// </summary>
    private bool IsRootDownAt(string path) => IsRootDownOf(PathNormalizer.RootOf(path));

    private bool IsRootDownOf(string? root) =>
        root is not null
        && (RootDownForHarness?.Invoke(root) == true || _services?.Drives.StateOf(root) is DriveState.Disconnected or DriveState.Reconnecting);

    /// <summary>root が切断中か (ドロップ先の判定。監視役を読むだけ)。</summary>
    public bool IsDown(TreeNodeViewModel node) => IsRootDown(node);

    private bool IsNetworkRoot(string? root) =>
        root is not null && (root.StartsWith(@"\\", StringComparison.Ordinal) || (_drives.TryGetValue(root, out var d) && d.Type == DriveType.Network));

    private bool IsLocalFixed(string root) => _drives.TryGetValue(root, out var d) && d.Type == DriveType.Fixed;

    /// <summary>追従の判定に渡す根の状態: true = 接続、false = 切断 (調べ直し中も)、null = まだ分からない。監視役を読むだけ。</summary>
    private bool? RootStateOf(string root) => _services?.Drives.StateOf(root) switch
    {
        DriveState.Connected => true,
        DriveState.Disconnected or DriveState.Reconnecting => false,
        _ => null,
    };

    /// <summary>
    /// 確認用: 割り当て済みのネットワーク ドライブの対応表を差し替える (null = ドライブの一覧から作る)。ハーネスが、架空の共有の UNC を
    /// 作業フォルダーのドライブ文字へ読み替えさせるため (本物の共有には触れない)。製品のコードは設定しない。
    /// </summary>
    internal Func<DriveMap?>? MappedDrivesForHarness { get; set; }

    /// <summary>
    /// 割り当て済みのネットワーク ドライブの対応表 (ドライブの一覧の UNC から。UI スレッドで呼ぶ: ディスクには触れない)。
    /// 1 台も無ければ null。
    /// </summary>
    private DriveMap? MappedDrives()
    {
        if (MappedDrivesForHarness is { } harness)
        {
            return harness();
        }
        DriveMap? map = null;
        foreach (var d in _drives.Values)
        {
            if (d.IsNetwork && !string.IsNullOrEmpty(d.Unc) && d.Root.Length >= 2 && d.Root[1] == ':')
            {
                (map ??= new DriveMap()).Add(d.Root[0], d.Unc);
            }
        }
        return map;
    }

    private void OnDriveStateChanged(DriveRoot root)
    {
        var down = root.State is DriveState.Disconnected or DriveState.Reconnecting;
        _dispatcher.BeginInvoke(() =>
        {
            foreach (var n in LoadedNodes())
            {
                // その root の下の項目すべて (ドライブ・読み済みの子孫・PC の下のドライブ・お気に入り)
                if (n.RootPath is { } r && string.Equals(r, root.Root, StringComparison.OrdinalIgnoreCase))
                {
                    n.IsDown = down;
                }
            }
            if (root.State == DriveState.Connected && _followStoppedAt is { } stopped
                && string.Equals(stopped, root.Root, StringComparison.OrdinalIgnoreCase))
            {
                // 状態が分かる前の追従は読まずに止まっていた (起動直後など): 接続と分かったのでやり直す
                FollowNow();
            }
        });
    }

    /// <summary>
    /// 今ツリーにある項目 (仮の子は除く。親が子より先)。<paramref name="includeHidden"/> = true なら、設定で隠れている節とその下も
    /// (<see cref="TreeNodeViewModel.AllChildren"/> をたどる。切断の印・表示の切り替えは、隠れている節にも届ける)。false なら見える子だけをたどる。
    /// </summary>
    private IEnumerable<TreeNodeViewModel> LoadedNodes(bool includeHidden = true)
    {
        var stack = new Stack<TreeNodeViewModel>(Roots);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.Kind == TreeNodeKind.Dummy)
            {
                continue;
            }
            yield return n;
            foreach (var c in includeHidden ? n.AllChildren : n.Children)
            {
                stack.Push(c);
            }
        }
    }

    // ---- 操作 ----

    /// <summary>クリック: アクティブなタブをその場所へ移す。</summary>
    public void Open(TreeNodeViewModel node)
    {
        if (!node.IsNavigable || _main.ActivePane?.ActiveTab is not { } tab)
        {
            return;
        }
        _main.Guard(() => _main.Service.Navigate(tab.Model, node.ParsingName));
    }

    /// <summary>
    /// アクティブなペインの末尾に新しいタブで開く。<paramref name="activate"/>: メニューの「新しいタブで開く」は true (前面)、
    /// 中クリックは false (切り替えない。設計書 §6.15)。
    /// </summary>
    public void OpenInNewTab(TreeNodeViewModel node, bool activate)
    {
        if (!node.IsNavigable || _main.ActivePane is not { } pane)
        {
            return;
        }
        _main.Guard(() => _main.Service.OpenTab(pane.Model, node.ParsingName, activate));
    }

    /// <summary>「エクスプローラーで開く」。特別な名前の解決と起動はワーカー (共有の待ちで UI を止めない)。</summary>
    public void OpenInExplorer(TreeNodeViewModel node)
    {
        if (!node.IsNavigable)
        {
            return;
        }
        var path = node.ParsingName;
        var log = _main.Log;
        _ = Task.Run(() =>
        {
            try
            {
                var target = FileListViewModel.FolderParsingNameOf(path);
                if (!ShellLaunch.OpenInExplorer(target))
                {
                    log.Warn(Module, "エクスプローラーを起動できませんでした");
                }
            }
            catch (Exception ex)
            {
                log.Error(Module, "エクスプローラーを起動できませんでした", ex);
            }
        });
    }

    /// <summary>
    /// 利用者が選んだ (項目の <see cref="TreeNodeViewModel.IsSelected"/> が追従の外で立った: クリック・キー・閉じた節への選択の移動)。追従の最中は呼ばれても何もしない。
    /// 読まずに止まった追従のやり直しの記録は捨てる (あとの接続の知らせで、利用者が選んだ場所から選択を動かさない)。
    /// 追従自身が選んだ項目の知らせは無視する (同じ項目)。
    /// </summary>
    internal void OnUserSelected(TreeNodeViewModel? node)
    {
        if (!_syncing && node is not null && !ReferenceEquals(node, _selected))
        {
            _selected = node;
            _followStoppedAt = null;
        }
    }

    // ---- 選択の印と見えている行の列 (feedback-3 H09) ----

    /// <summary>
    /// 項目の選択の印が変わった (TreeNodeViewModel から)。印は 1 つだけ: 立ったら前の項目の印を倒す (WPF の TreeView の 1 つだけの選択と同じ)。
    /// 追従の外で立ったら利用者の選択 (<see cref="OnUserSelected"/>。前の TreeView の SelectedItemChanged と同じ扱い)。
    /// </summary>
    internal void OnNodeSelectionChanged(TreeNodeViewModel node, bool selected)
    {
        if (selected)
        {
            var previous = _marked;
            _marked = node;
            if (previous is not null && !ReferenceEquals(previous, node))
            {
                previous.IsSelected = false;
            }
            OnPropertyChanged(nameof(SelectedRow));
            OnUserSelected(node);
        }
        else if (ReferenceEquals(_marked, node))
        {
            _marked = null;
            OnPropertyChanged(nameof(SelectedRow));
        }
    }

    /// <summary>
    /// 項目を開いた・閉じた: 見えていれば、その下の行を入れる / 抜く。閉じた項目の子孫が選ばれていたら、閉じた項目を選ぶ
    /// (前の TreeView と同じ。利用者の選択として扱う)。
    /// </summary>
    internal void OnNodeExpandedChanged(TreeNodeViewModel node)
    {
        if (!node.IsExpanded && _marked is { } marked && IsStrictAncestor(node, marked))
        {
            node.IsSelected = true;
        }
        using var scope = UiScope.Enter(UiScopes.TreeRows);
        _rows.ExpandedChanged(node);
    }

    /// <summary>
    /// 項目の子が変わった (読み込み・更新・お気に入りの作り直し・追従で足した項目)。見えていて開いていれば行を直す。
    /// 抜けた子の下に選択があったら、その項目を選ぶ (前の TreeView と同じ。利用者の選択として扱う)。
    /// </summary>
    internal void OnNodeChildrenChanged(TreeNodeViewModel node, NotifyCollectionChangedEventArgs e)
    {
        using var scope = UiScope.Enter(UiScopes.TreeRows);
        _rows.ChildrenChanged(node, e);
        if (e.Action != NotifyCollectionChangedAction.Add && _marked is { } marked && IsStrictAncestor(node, marked) && !_rows.IsAttached(marked))
        {
            node.IsSelected = true;
        }
    }

    /// <summary>最上位の項目 (ドライブ) が入った・抜けた。抜けたドライブの下に選択があったら、最初の項目 (PC) を選ぶ (前の TreeView と同じ)。</summary>
    private void OnRootsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        using var scope = UiScope.Enter(UiScopes.TreeRows);
        _rows.RootsChanged(e);
        if (e.Action != NotifyCollectionChangedAction.Add && _marked is { } marked && !_rows.IsAttached(marked) && Roots.Count > 0)
        {
            Roots[0].IsSelected = true;
        }
    }

    /// <summary>木につながっているか (親の子の列・最上位の列にたどれる)。読み直し・ドライブの抜けで外れた項目は false。</summary>
    internal bool IsAttached(TreeNodeViewModel node) => _rows.IsAttached(node);

    private static bool IsStrictAncestor(TreeNodeViewModel ancestor, TreeNodeViewModel node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent)
        {
            if (ReferenceEquals(p, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// テンキーの * (前の TreeView の ExpandSubtree と同じ): 項目と、今ある子孫を上から順にすべて開く (まだ読んでいない項目は読み込みを始める。
    /// 読み終えて入る孫は開かない)。仮の子と「さらに」は開くものが無いので飛ばす。
    /// 開く印を全部付けてから、行の列は 1 回だけ直す (節ごとに直さない。Task 4 のレビュー R3)。
    /// </summary>
    internal void ExpandSubtree(TreeNodeViewModel node)
    {
        using var scope = UiScope.Enter(UiScopes.TreeRows);
        using var batch = _rows.Batch(node);
        var stack = new Stack<TreeNodeViewModel>();
        stack.Push(node);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.Kind is TreeNodeKind.Dummy or TreeNodeKind.More)
            {
                continue;
            }
            n.IsExpanded = true;
            // 見える子だけ (隠れている節は開かない。表示へ切り替えたときは閉じたまま出る)
            for (var i = n.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(n.Children[i]);
            }
        }
    }

    // ---- 追従 ----

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.ActivePane))
        {
            return;
        }
        var path = _main.ActivePane?.ActiveTab?.IntendedPath;
        if (string.Equals(path, _lastFollowed, StringComparison.Ordinal))
        {
            return;
        }
        _lastFollowed = path;
        if (FollowActiveTab && _isShown && _services is not null && path is not null)
        {
            _ = FollowAsync(path);
        }
    }

    /// <summary>設定 <c>list.showHidden</c> (隠しファイルと隠しフォルダーを表示する)。</summary>
    private bool ShowHidden => _main.Settings.List.ShowHidden;

    /// <summary>
    /// 隠し項目の表示 (<c>list.showHidden</c>) を反映する (<see cref="MainViewModel.ApplyShowHidden"/> から。UI スレッド。0.2.4 設計 4.3)。
    /// 読み込み済みの節の全部 (隠れている節とその下も) の見える子を合わせ直し、追従し直す。フォルダーは読み直さず、展開の状態も変えない。
    /// 子孫から先に合わせる (表示へ切り替えて出てくる節の下は、出る前に新しい設定で並んでいる)。
    /// </summary>
    internal void ApplyShowHidden()
    {
        var show = ShowHidden;
        var nodes = LoadedNodes().ToList();
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            nodes[i].ApplyVisibility(show);
        }
        FollowNow();
    }

    /// <summary>
    /// 追従が道筋として出した隠しフォルダー (<see cref="TreeNodeViewModel.ForcedVisible"/>)。途中でやめた追従が出したものも入る。
    /// 追従が終わるとき、その道筋に無いものを戻す (<see cref="ReleaseForced"/>)。
    /// </summary>
    private readonly HashSet<TreeNodeViewModel> _forced = new(ReferenceEqualityComparer.Instance);

    /// <summary>確認用: 道筋として出している隠しフォルダー (<see cref="_forced"/>) の今の中身。</summary>
    internal IReadOnlyCollection<TreeNodeViewModel> ForcedForHarness => _forced;

    /// <summary>
    /// 追従が終わった (最新の追従だけ): 前に道筋として出した隠しフォルダーのうち、今の道筋 <paramref name="path"/> に無いものの印を倒し、親の見える子から外す
    /// (選んだあとで外す: 外す行の下に選択は無い)。
    /// </summary>
    private void ReleaseForced(HashSet<TreeNodeViewModel> path)
    {
        if (_forced.Count == 0)
        {
            return;
        }
        var show = ShowHidden;
        foreach (var n in _forced.Where(n => !path.Contains(n)).ToList())
        {
            _forced.Remove(n);
            n.ForcedVisible = false;
            n.Parent?.ApplyVisibility(show);
        }
    }

    /// <summary>今のアクティブなタブへ追従し直す (表示した・追従を入れた・ドライブが出た)。</summary>
    public void FollowNow()
    {
        FollowNowCount++;
        var path = _main.ActivePane?.ActiveTab?.IntendedPath;
        _lastFollowed = path;
        if (FollowActiveTab && _isShown && _services is not null && path is not null)
        {
            _ = FollowAsync(path);
        }
    }

    /// <summary>
    /// パスの祖先をたどって選ぶ。<see cref="TreeFollowPolicy.MayLoad"/> が true なら (ローカルの固定ドライブ、接続中のネットワーク ドライブ)、
    /// まだ読んでいない祖先もワーカーで読みながら進む。それ以外 (切断中・状態不明・設定オフ・特別な場所) は読み済みの祖先だけをたどる。
    /// 途中でパスが変わったら (<c>_followVersion</c>) やめ、古い読み込みの結果では選ばない。
    /// 読み済みの親に次の区切りが無ければ、<see cref="TreeFollowPolicy.MayReload"/> のときだけ親を 1 回突き合わせで読み直して (<see cref="ReconcileAsync"/>) 探し直す。
    /// 読み直しても無ければ、その組 (親・名前) を 30 秒覚えて (<see cref="FollowMissMemo"/>) 親で止まる (0.2.4 設計 5.1、J15)。
    /// まだ読んでいない親の読み込みに失敗したときも、同じ組 (失敗した親・次の区切り) を覚え、覚えが新しい間はその親を読まずに止まる (0.2.5 設計 6.2)。
    /// </summary>
    internal async Task FollowAsync(string path)
    {
        // 同期の部分だけ印を張る (await の前で外し、戻ったら張り直す。await の間は UI スレッドを放している。feedback-3 H09)。
        // 外すのは同じメソッドの finally (別の async メソッドで包むと、中が終わってから外の finally が走るまでの間に印が残りうる)
        var scope = UiScope.Enter(UiScopes.TreeFollow);
        // この追従がたどった節 (道筋)。終わるとき、ここに無い「道筋として出した隠しフォルダー」を戻す (finally の ReleaseForced)
        var trail = new HashSet<TreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        var version = ++_followVersion;
        try
        {
            _followStarted = Stopwatch.GetTimestamp();
            _followLoads = 0;
            // 前の追従の「見える位置へ動かし終えたら書く」の印は捨てる (前の項目の終わりを、この追従の始まりと読み込み数で書かない)
            _followPending = null;
            _followStoppedAt = null;
            var target = PathNormalizer.Normalize(path, null);

            if (string.Equals(target, WorkspaceService.PcPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, KnownPaths.ComputerClsid, StringComparison.OrdinalIgnoreCase))
            {
                Select(PcNode);
                return;
            }
            if (string.Equals(target, DesktopNode.ParsingName, StringComparison.Ordinal))
            {
                Select(DesktopNode);
                return;
            }

            // 割り当て済みの共有の UNC: ドライブ文字の側の節をたどる (ツリーの節はドライブ文字の形。一覧との突き合わせと同じ決まり)
            target = TreeSpellingOf(target);
            var kind = PathNormalizer.Classify(target);
            var root = PathNormalizer.RootOf(target);
            var drive = root is null ? null
                : Roots.FirstOrDefault(n => n.Kind == TreeNodeKind.Drive && string.Equals(n.ParsingName, root, StringComparison.OrdinalIgnoreCase));
            if (kind != PathKind.Absolute || drive is null || root is null)
            {
                // UNC・特別な場所・ドライブがまだ無い: 読み済みの項目から、いちばん深い祖先 (か同じ場所) を選ぶ
                if (DeepestLoadedAncestor(target) is { } hit)
                {
                    // 選んだ項目が見えるように、祖先 (どれも読み済み = 開いても読み込みは起きない) を開く
                    for (var a = hit.Parent; a is not null; a = a.Parent)
                    {
                        a.IsExpanded = true;
                    }
                    Select(hit);
                }
                return;
            }

            var mayLoad = TreeFollowPolicy.MayLoad(IsLocalFixed(root), RootStateOf(root), _main.Settings.Tree.FollowLoadsNetwork);
            var segments = target[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var current = drive;
            var expected = root;
            foreach (var seg in segments)
            {
                // この段で親を列挙したか (読んだばかりの親は、見つからなくても読み直さない: 同じ列挙を 2 回しない)
                var listedNow = false;
                if (!current.IsLoaded)
                {
                    if (!mayLoad)
                    {
                        // 読まずに止めた: 接続と分かれば読める場合 (状態不明・切断が理由) だけ、接続の知らせでやり直す (OnDriveStateChanged)。
                        // 設定オフが理由なら、接続になっても読まないので記録しない
                        _followStoppedAt = TreeFollowPolicy.MayLoad(IsLocalFixed(root), true, _main.Settings.Tree.FollowLoadsNetwork) ? root : null;
                        break;
                    }
                    if (_followMisses.IsRecent(current.ParsingName, seg, Now()))
                    {
                        // 少し前 (30 秒の内) に、追従がこの親を読み込めなかった (アクセスを拒まれたフォルダーなど。0.2.5 設計 6.2): 読まずに親で止まる。
                        // 行の「更新」(Refresh が覚えを消す) と、利用者が自分で行を開く操作 (OnExpanding。覚えを見ない) は今までどおり読む
                        break;
                    }
                    _followLoads++;
                    bool ok;
                    var wasVisible = _rows.IsVisible(current);
                    // 待つ間に行の「更新」があったかを見分ける (読み込みの世代が変わる。その読み込みの false は失敗ではない)
                    var loadGeneration = current.LoadGeneration;
                    scope.Dispose();
                    try
                    {
                        ok = await LoadAsync(current);
                    }
                    finally
                    {
                        scope = UiScope.Enter(UiScopes.TreeFollow);
                    }
                    if (version != _followVersion)
                    {
                        return;
                    }
                    if (!_rows.IsAttached(current))
                    {
                        // 待っている間に、たどっていた項目が木から外れた (親の「更新」・ドライブの抜け。Task 4 のレビュー C2):
                        // 外れた項目の続きを選ばず、今の木でたどり直す
                        _ = FollowAsync(path);
                        return;
                    }
                    if (wasVisible && !_rows.IsVisible(current))
                    {
                        // 待っている間に、利用者が祖先を閉じた (R5): 開き直さず、ここで追従をやめる (見えない項目を選ばない)
                        return;
                    }
                    if (!ok)
                    {
                        // 読み込みに失敗した親は、「見つからなかった」と同じ覚えに (親, 次の区切り) の組で書く (30 秒の間、表示のたびに読み直さない)。
                        // 覚えるのは列挙そのものが失敗したときだけ: 待つ間に「更新」された (世代が変わった)・読みに行かなかった (仮の子が無い)・
                        // 根が切断中 (接続の知らせでやり直す。_followStoppedAt と同じ考え) の false は覚えない。新しい追従に替わった場合は上で戻っている
                        if (current.LoadGeneration == loadGeneration && current.HasDummyChild && !current.IsDown && !IsRootDown(current))
                        {
                            _followMisses.Note(current.ParsingName, seg, Now());
                        }
                        break;
                    }
                    listedNow = true;
                }
                expected = Path.Combine(expected, seg);
                // 読んだ子の全部から探す (設定で隠れている隠しフォルダーも。見つけたら下で道筋として出す)
                var next = FindChild(current, expected) ?? FromPathPastLimit(current, seg, expected);
                if (next is null && !listedNow)
                {
                    // 読み済みの親に無い: 親を読んだあとに作られたフォルダーかもしれない (J15)。読んでいない親を読むときと同じ条件で、
                    // 「さらに」の無い親を 1 回だけ突き合わせで読み直す (ほかの子の展開は保つ)。同じ組で少し前に見つからなかったなら読み直さない。
                    // 読んでよいかは始める直前に判断し直す (この追従の前の待ちの間に、根が切れた・設定が切られたかもしれない。修正 1 回目 F5。
                    // まだ読んでいない親の読み込み (上) は、この計画の前から追従の始めに 1 回決めた mayLoad を使う。そちらは変えていない)
                    var parent = current;
                    var wanted = expected;
                    var driveRoot = root;
                    bool MayReloadNow()
                    {
                        var mayLoadNow = TreeFollowPolicy.MayLoad(IsLocalFixed(driveRoot), RootStateOf(driveRoot), _main.Settings.Tree.FollowLoadsNetwork);
                        var hasMore = parent.AllChildren.Count > 0 && parent.AllChildren[^1] is { Kind: TreeNodeKind.More };
                        return TreeFollowPolicy.MayReload(mayLoadNow, hasMore, _followMisses.IsRecent(parent.ParsingName, seg, Now()));
                    }
                    if (MayReloadNow())
                    {
                        _followLoads++;
                        var wasVisible = _rows.IsVisible(current);
                        ReconcileOutcome outcome;
                        scope.Dispose();
                        try
                        {
                            // 「更新」の前に始まった読み直しがこの親に残っていると、その終わりまで待ってから読む (長いことがある)。待ったあと、読む前に、
                            // 待つ前に確かめたことを確かめ直す (修正 5): この追従がまだ最新で、待つ前に見えていた親がまだ見えていて (祖先を畳んでいない。最終の直し W3)、
                            // 親が木につながって読み込み済みで、区切りがまだ無く、今も読んでよい。
                            // 崩れていたら読まない (「始めなかった」が返り、下の確かめが今までどおり後始末をする)
                            outcome = await ReconcileOutcomeAsync(current, stillWanted: () =>
                                version == _followVersion && (!wasVisible || _rows.IsVisible(parent)) && _rows.IsAttached(parent) && parent.IsLoaded
                                && FindChild(parent, wanted) is null && MayReloadNow());
                        }
                        finally
                        {
                            scope = UiScope.Enter(UiScopes.TreeFollow);
                        }
                        // 覚えるかは読み直しの結果で決める (この追従が新しい追従に替わっていても。修正 1 回目 F1): 列挙が最後まで走って (または失敗して)、
                        // 区切りが無かったら覚える。上限で切られた列の外に居るだけ (末尾が「…さらに」) なら覚えない (下でパスから節を作る)
                        if (outcome is ReconcileOutcome.Applied or ReconcileOutcome.Failed && current.IsLoaded
                            && FindChild(current, expected) is null && !EndsWithMore(current))
                        {
                            _followMisses.Note(current.ParsingName, seg, Now());
                        }
                        // 待ちのあとは、まだ読んでいない親を読んだあとと同じ確かめ (選択には触れない)
                        if (version != _followVersion)
                        {
                            return;
                        }
                        if (!_rows.IsAttached(current) || !current.IsLoaded)
                        {
                            // 待っている間に、たどっていた項目が木から外れた・「更新」で読み直しになった: 今の木でたどり直す
                            _ = FollowAsync(path);
                            return;
                        }
                        if (wasVisible && !_rows.IsVisible(current))
                        {
                            // 待っている間に、利用者が祖先を閉じた: 開き直さず、ここで追従をやめる
                            return;
                        }
                        // 探し直す。読み直しで上限を超えた (末尾に「…さらに」が付いた) なら、上限の外の区切りはパスから節を作って進む (F2)
                        next = FindChild(current, expected) ?? FromPathPastLimit(current, seg, expected);
                    }
                }
                if (next is null)
                {
                    if (listedNow)
                    {
                        // この段で初めて読んだ親に無い (無いフォルダー・届かないフォルダー): 30 秒の間、この組で読み直さない
                        // (突き合わせで読み直した場合は、上で結果から覚えた)
                        _followMisses.Note(current.ParsingName, seg, Now());
                    }
                    break;
                }
                trail.Add(next);
                if (next.IsHiddenItem)
                {
                    // タブの道筋の隠しフォルダー: 設定が非表示でも出す (今見えていても印を立てる: あとで非表示へ切り替えても消さない。Review Focus 5)
                    next.ForcedVisible = true;
                    _forced.Add(next);
                    current.ApplyVisibility(ShowHidden);
                }
                // 読み済みの祖先を開く (読み込みは起きない)
                current.IsExpanded = true;
                current = next;
            }
            if (version == _followVersion)
            {
                Select(current);
            }
        }
        finally
        {
            if (version == _followVersion)
            {
                // 最新の追従が終わった (選んだあと・途中でやめたときも): 前の追従が出した隠しフォルダーで、この道筋に無いものを戻す。
                // 新しい追従に替わったなら何もしない (その追従が終わるときに戻す)
                ReleaseForced(trail);
            }
            scope.Dispose();
        }
    }

    /// <summary>読んだ子の全部から、パスが <paramref name="path"/> のフォルダーの節を探す (大小を区別しない)。</summary>
    private static TreeNodeViewModel? FindChild(TreeNodeViewModel parent, string path) =>
        parent.AllChildren.FirstOrDefault(c => c.Kind == TreeNodeKind.Folder && string.Equals(c.ParsingName, path, StringComparison.OrdinalIgnoreCase));

    private static bool EndsWithMore(TreeNodeViewModel node) =>
        node.AllChildren.Count > 0 && node.AllChildren[^1] is { Kind: TreeNodeKind.More };

    /// <summary>
    /// 親の子が上限で切られている (末尾が「…さらに」) なら、区切りは切られた残りの中にある: タブのパスから節を 1 つ「…さらに」の前に足して返す (ディスクには触れない)。
    /// 列挙を通らないので属性は分からない (Attributes = null): 沈めず、隠さない。親を読み直したときに列挙の結果の節に置き換わる。切られていなければ null。
    /// </summary>
    private TreeNodeViewModel? FromPathPastLimit(TreeNodeViewModel parent, string name, string path)
    {
        if (!EndsWithMore(parent))
        {
            return null;
        }
        var node = new TreeNodeViewModel(this, TreeNodeKind.Folder, name, path, expandable: true, parent)
        {
            IsNetwork = parent.IsNetwork,
            Icon = _services?.Icons.StockFolderIcon,
        };
        parent.InsertChild(parent.AllChildren.Count - 1, node, ShowHidden);
        return node;
    }

    private TreeNodeViewModel? DeepestLoadedAncestor(string target)
    {
        TreeNodeViewModel? best = null;
        // 見える節だけ (選んで開く節。隠れている節は選べない。ここは UNC・特別な場所の追従で、道筋の隠しフォルダーを出す処理は通らない)
        foreach (var n in LoadedNodes(includeHidden: false))
        {
            if (n.Kind is TreeNodeKind.Favorite or TreeNodeKind.Favorites or TreeNodeKind.More || n.ParsingName.Length == 0)
            {
                continue;
            }
            var p = n.ParsingName;
            var same = string.Equals(p, target, StringComparison.OrdinalIgnoreCase);
            var ancestor = !same && target.StartsWith(p.EndsWith('\\') ? p : p + "\\", StringComparison.OrdinalIgnoreCase);
            if ((same || ancestor) && (best is null || p.Length > best.ParsingName.Length))
            {
                best = n;
            }
        }
        return best;
    }

    private void Select(TreeNodeViewModel node)
    {
        using var scope = UiScope.Enter(UiScopes.TreeSelect);
        _syncing = true;
        try
        {
            if (_selected is not null && !ReferenceEquals(_selected, node))
            {
                _selected.IsSelected = false;
            }
            node.IsSelected = true;
            _selected = node;
        }
        finally
        {
            _syncing = false;
        }
        // tree.follow の終わりは、View が見える位置へ動かし終えた (かやめた) とき (NoteFollowScrolled)
        _followPending = _services is { Perf.Enabled: true } ? node : null;
        NodeSynced?.Invoke(this, node);
    }

    // tree.follow の計測 (UI スレッドだけが触る): 追従に入った時刻・読み込んだ段の数・終わりを待っている項目
    private long _followStarted;
    private int _followLoads;
    private TreeNodeViewModel? _followPending;

    /// <summary>
    /// View (FolderTree) が、追従で選んだ項目を見える位置へ動かし終えた (<paramref name="steps"/> = 縦の位置を動かした回数。平らな一覧では 0 か 1。
    /// feedback-3 H09 の前は入れ子の TreeView の器を作らせた手数) か、やめた (-1)。
    /// その項目の追従の終わりを待っていれば、<c>--perf</c> のとき op <c>tree.follow</c> を 1 行書く
    /// (ms = FollowAsync に入った時から。key = 手数:項目の深さ:読み込んだ段の数。パスは書かない)。新しい追従に替わった古い項目の知らせは捨てる。
    /// </summary>
    internal void NoteFollowScrolled(TreeNodeViewModel node, int steps)
    {
        if (!ReferenceEquals(_followPending, node) || _services is not { Perf.Enabled: true } services)
        {
            return;
        }
        _followPending = null;
        services.Perf.Record(PerfOps.TreeFollow, PerfKeys.TreeFollow(steps, node.Depth, _followLoads), Stopwatch.GetElapsedTime(_followStarted).TotalMilliseconds);
    }

    /// <summary>今の選択 (追従・利用者のどちらでも)。</summary>
    public TreeNodeViewModel? Selected => _selected;
}
