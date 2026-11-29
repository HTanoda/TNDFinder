using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;

namespace TndFinder.App.ViewModels;

/// <summary>お気に入りバーの 1 項目。<see cref="Model"/> (作業場の <see cref="Favorite"/>) を参照で持つ。</summary>
public sealed partial class FavoriteItemViewModel : ObservableObject
{
    [ObservableProperty]
    private string _name = "";

    [ObservableProperty]
    private string _path = "";

    [ObservableProperty]
    private ImageSource? _icon;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _editName = "";

    /// <summary>名前の変更を始めた画面 (お気に入りバーか左ペインのリスト)。その画面だけが入力欄を出す。名前の変更中でなければ null。</summary>
    [ObservableProperty]
    private object? _renameOwner;

    /// <summary>ネットワーク上の場所で、監視役が切断中 (Disconnected / Reconnecting) と見ている。灰色で出す (ドライブバーと同じ規則)。</summary>
    [ObservableProperty]
    private bool _isDown;

    public FavoriteItemViewModel(Favorite model)
    {
        Model = model;
    }

    public Favorite Model { get; }

    /// <summary>モデルの名前・パスに合わせる (名前が空なら場所の名前)。</summary>
    internal void Sync()
    {
        Path = Model.Path;
        Name = string.IsNullOrWhiteSpace(Model.Name) ? TabViewModel.TitleFor(Model.Path) : Model.Name;
    }
}

/// <summary>
/// お気に入りバー。項目は <see cref="Workspace.Favorites"/> で、<see cref="MainViewModel.Sync"/> のたびに参照で差分を取って合わせる。
/// 変更 (追加・削除・名前・並べ替え) はすべて <see cref="WorkspaceService"/> を通す。
/// 追加の入口は 3 つ: ファイル一覧の背景メニューとタブの右クリックの「お気に入りに追加」(どちらも <see cref="AddCurrentFolder"/>) と、
/// バーへのフォルダーのドロップ (<see cref="AddDroppedAsync"/>、ShellDropTargetHost のリンクの受け口から)。
/// </summary>
public sealed partial class FavoritesViewModel : ObservableObject
{
    private const string Module = "favorites";

    private readonly MainViewModel _main;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<Favorite, FavoriteItemViewModel> _vms = new(ReferenceEqualityComparer.Instance);
    private AppServices? _services;

    public FavoritesViewModel(MainViewModel main)
    {
        _main = main;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public ObservableCollection<FavoriteItemViewModel> Items { get; } = new();

    /// <summary>
    /// フォルダーかどうかの確認 (ドロップされたパス。ワーカーで呼ぶ)。true = フォルダー、false = フォルダーではない・無い、
    /// 例外 = 見に行けなかった (追加しない)。確認用ハーネスが差し替えられるように公開している。
    /// </summary>
    public Func<string, bool> IsDirectoryProbe { get; set; } = IsDirectory;

    /// <summary>最後のドロップの処理 (確認用)。</summary>
    public Task LastDrop { get; private set; } = Task.CompletedTask;

    internal void Attach(AppServices services)
    {
        _services = services;
        foreach (var vm in Items)
        {
            SetIcon(services.Icons, vm);
            vm.IsDown = IsDown(services, vm.Path);
        }
        services.Drives.StateChanged += root => _dispatcher.BeginInvoke(() => OnDriveStateChanged(root));
        services.DriveCatalog.Changed += (_, _) => RefreshDown();
    }

    /// <summary>
    /// 切断中の灰色 (ドライブバーと同じ規則): ネットワーク上の場所 (UNC か、ドライブの一覧でネットワークの種類のドライブ) で、
    /// 監視役がその root を Disconnected / Reconnecting と見ている。監視役とドライブの一覧を読むだけ (ディスク・ネットワークには触れない)。
    /// </summary>
    internal static bool IsDown(AppServices s, string path)
    {
        if (Core.Paths.PathNormalizer.RootOf(path) is not { } root)
        {
            return false;
        }
        var network = root.StartsWith(@"\\", StringComparison.Ordinal)
            || s.DriveCatalog.Drives.Any(d => d.IsNetwork && string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
        return network && s.Drives.StateOf(root) is Core.Network.DriveState.Disconnected or Core.Network.DriveState.Reconnecting;
    }

    private void OnDriveStateChanged(Core.Network.DriveRoot root)
    {
        if (_services is not { } services)
        {
            return;
        }
        foreach (var vm in Items)
        {
            if (string.Equals(Core.Paths.PathNormalizer.RootOf(vm.Path), root.Root, StringComparison.OrdinalIgnoreCase))
            {
                vm.IsDown = IsDown(services, vm.Path);
            }
        }
    }

    private void RefreshDown()
    {
        if (_services is not { } services)
        {
            return;
        }
        foreach (var vm in Items)
        {
            vm.IsDown = IsDown(services, vm.Path);
        }
    }

    /// <summary>作業場のお気に入りへ差分で合わせる (同じ <see cref="Favorite"/> のインスタンスは同じ項目のまま)。UI スレッド。</summary>
    internal void Sync()
    {
        var favorites = _main.Service.Workspace.Favorites;
        var desired = new List<FavoriteItemViewModel>(favorites.Count);
        var seen = new HashSet<Favorite>(ReferenceEqualityComparer.Instance);
        foreach (var f in favorites)
        {
            if (string.IsNullOrWhiteSpace(f.Path) || !seen.Add(f))
            {
                continue;
            }
            if (!_vms.TryGetValue(f, out var vm))
            {
                vm = new FavoriteItemViewModel(f);
                _vms[f] = vm;
            }
            var oldPath = vm.Path;
            vm.Sync();
            if ((vm.Icon is null || !string.Equals(oldPath, vm.Path, StringComparison.Ordinal)) && _services is { } services)
            {
                SetIcon(services.Icons, vm);
            }
            vm.IsDown = _services is { } s && IsDown(s, vm.Path);
            desired.Add(vm);
        }
        foreach (var gone in _vms.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _vms.Remove(gone);
        }
        CollectionSync.Apply(Items, desired);
    }

    /// <summary>
    /// 項目のアイコン (タブと同じ流れ、設計書 4.3): 即時の絵 → 既知フォルダーの絵 → 後からの絵 (特別な名前・既知フォルダー)。
    /// 後からの絵は、その項目のパスが同じままのときだけ入れる。UI スレッド。
    /// </summary>
    private static void SetIcon(IconProvider icons, FavoriteItemViewModel vm)
    {
        var path = vm.Path;
        vm.Icon = icons.Resolve(path, icons.TabIcon(path),
            () => string.Equals(vm.Path, path, StringComparison.Ordinal), image => vm.Icon = image);
    }

    /// <summary>既知フォルダーの表が入った (<see cref="IconProvider.KnownFoldersChanged"/>): 項目のアイコンを引き直す。UI スレッド。</summary>
    internal void RefreshKnownFolderIcons()
    {
        if (_services is not { } services)
        {
            return;
        }
        var icons = services.Icons;
        foreach (var vm in Items)
        {
            var path = vm.Path;
            vm.Icon = icons.Relookup(path, vm.Icon, () => icons.TabIcon(path));
        }
    }

    // ---- 操作 ----

    public void Open(FavoriteItemViewModel item)
    {
        if (_main.ActivePane?.ActiveTab is { } tab)
        {
            _main.Guard(() => _main.Service.Navigate(tab.Model, item.Path));
        }
    }

    /// <summary>
    /// アクティブなペインの末尾に新しいタブで開く。<paramref name="activate"/>: メニューの「新しいタブで開く」は true (前面)、
    /// 中クリックは false (切り替えない)。
    /// </summary>
    public void OpenInNewTab(FavoriteItemViewModel item, bool activate)
    {
        if (_main.ActivePane is { } pane)
        {
            _main.Guard(() => _main.Service.OpenTab(pane.Model, item.Path, activate));
        }
    }

    /// <summary>
    /// 名前の変更を始める。<paramref name="owner"/> は名前の変更を始めた画面 (お気に入りバーか左ペインのリスト)。同じ項目を
    /// 両方が出していても、入力欄を出してフォーカスを取り、フォーカスが外れたときに確定するのは持ち主の画面だけ
    /// (<see cref="FavoriteItemViewModel.RenameOwner"/>)。
    /// </summary>
    public void BeginRename(FavoriteItemViewModel item, object? owner = null)
    {
        foreach (var other in Items.Where(i => i.IsRenaming && !ReferenceEquals(i, item)))
        {
            EndRename(other);
        }
        item.EditName = item.Name;
        // 持ち主を先に入れる (IsRenaming が立った瞬間に、持ち主でない画面が入力欄を出さないように)
        item.RenameOwner = owner;
        item.IsRenaming = true;
    }

    public void CommitRename(FavoriteItemViewModel item)
    {
        if (!item.IsRenaming)
        {
            return;
        }
        EndRename(item);
        var name = item.EditName;
        _main.Guard(() => _main.Service.RenameFavorite(item.Model, name));
    }

    public void CancelRename(FavoriteItemViewModel item) => EndRename(item);

    private static void EndRename(FavoriteItemViewModel item)
    {
        item.IsRenaming = false;
        item.RenameOwner = null;
    }

    public void Remove(FavoriteItemViewModel item) => _main.Guard(() => _main.Service.RemoveFavorite(item.Model));

    /// <summary>
    /// 並べ替え。index は <see cref="Items"/> の移動前の並びでの挿入位置 (その項目の前。Items.Count なら末尾)。
    /// Items はパスが空のお気に入りを出さないので、作業場の並びの位置に直してから渡す。
    /// </summary>
    public void Move(FavoriteItemViewModel item, int index)
    {
        var favorites = _main.Service.Workspace.Favorites;
        var at = index >= 0 && index < Items.Count ? IndexOfModel(favorites, Items[index].Model) : favorites.Count;
        _main.Guard(() => _main.Service.MoveFavorite(item.Model, at < 0 ? favorites.Count : at));
    }

    private static int IndexOfModel(IList<Favorite> favorites, Favorite model)
    {
        for (var i = 0; i < favorites.Count; i++)
        {
            if (ReferenceEquals(favorites[i], model))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>
    /// ファイル一覧の背景メニュー「お気に入りに追加」とタブの右クリックの「お気に入りに追加(_B)」: そのタブの場所を足す
    /// (開いている場所なので確かめない)。PC も足せる (開くと PC のタブになる)。パスが空白なら足さずに知らせる。結果はステータスバーに出す。
    /// </summary>
    public bool AddCurrentFolder(TabViewModel tab)
    {
        var path = tab.IntendedPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            _main.StatusBar.ShowTransient("この場所はお気に入りに追加できません", 4);
            return false;
        }
        Favorite? added = null;
        _main.Guard(() => added = _main.Service.AddFavorite("", path));
        _main.StatusBar.ShowTransient(added is null ? "既にお気に入りにあります" : $"お気に入りに追加しました: {TabViewModel.TitleFor(path)}", 4);
        return added is not null;
    }

    /// <summary>
    /// バーへ落とされたパス (ShellDropTargetHost.FolderDropped、UI スレッド)。フォルダーかどうかはワーカーで確かめ、フォルダーだけを
    /// 落とした順に足す。見に行けなかったパス (切断・権限) はフォルダーと分からないので足さない。結果はステータスバーに出す。
    /// </summary>
    public Task AddDroppedAsync(IReadOnlyList<string> paths)
    {
        var probe = IsDirectoryProbe;
        var log = _services?.Log ?? _main.Log;
        var task = AddDroppedCoreAsync(paths.ToArray(), probe, log);
        LastDrop = task;
        return task;
    }

    private async Task AddDroppedCoreAsync(string[] paths, Func<string, bool> probe, Core.Logging.AppLog log)
    {
        var checkedPaths = await Task.Run(() => paths.Select(p =>
        {
            try
            {
                return (Path: p, IsDir: probe(p), Failed: false);
            }
            catch (Exception ex)
            {
                // 見に行けなかった: 「フォルダーではない」とは言わない
                log.Warn(Module, $"ドロップされた場所を確かめられませんでした ({ex.GetType().Name})");
                return (Path: p, IsDir: false, Failed: true);
            }
        }).ToArray()).ConfigureAwait(true);

        var added = 0;
        var duplicates = 0;
        foreach (var (path, isDir, _) in checkedPaths.Where(c => c.IsDir))
        {
            Favorite? f = null;
            _main.Guard(() => f = _main.Service.AddFavorite("", path));
            if (f is null)
            {
                duplicates++;
            }
            else
            {
                added++;
            }
        }
        var notFolder = checkedPaths.Count(c => !c.IsDir && !c.Failed);
        var failed = checkedPaths.Count(c => c.Failed);
        log.Info(Module, $"ドロップでお気に入りに追加: 追加 {added}、既存 {duplicates}、フォルダー以外 {notFolder}、確認できず {failed}");
        _main.StatusBar.ShowTransient(DropMessage(added, duplicates, notFolder, failed), 5);
    }

    /// <summary>ドロップの結果の 1 文 (数はそれぞれ利用者が落としたものの数)。</summary>
    public static string DropMessage(int added, int duplicates, int notFolder, int failed)
    {
        var parts = new List<string>();
        if (added > 0)
        {
            parts.Add($"お気に入りに {added} 件追加しました");
        }
        if (duplicates > 0)
        {
            parts.Add($"{duplicates} 件は既にお気に入りにあります");
        }
        if (notFolder > 0)
        {
            parts.Add($"{notFolder} 件はフォルダーではないため追加しませんでした");
        }
        if (failed > 0)
        {
            parts.Add($"{failed} 件は場所を確かめられなかったため追加しませんでした");
        }
        return parts.Count == 0 ? "お気に入りに追加できるフォルダーがありませんでした" : string.Join("。", parts);
    }

    /// <summary>
    /// フォルダーか (ワーカー)。<see cref="File.GetAttributes"/> は見に行けないときに例外を投げ分けるので、
    /// 「無い」(FileNotFound / DirectoryNotFound) だけを false にし、それ以外の失敗は上へ出す (rules: existence-check-false-is-not-absence)。
    /// </summary>
    public static bool IsDirectory(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.Directory) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }
}
