using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;

namespace TndFinder.App.ViewModels;

/// <summary>ドライブバーのボタン 1 つ (在庫のドライブアイコン + 文字)。</summary>
public sealed partial class DriveButtonViewModel : ObservableObject
{
    [ObservableProperty]
    private string _toolTipText = "";

    /// <summary>ネットワーク ドライブで、監視役が切断中 (Disconnected / Reconnecting) と見ている。灰色で出す。</summary>
    [ObservableProperty]
    private bool _isDown;

    /// <summary>切断中だけ (再接続中は含めない)。ボタンを薄くするのはこれ。再接続中は Caution の丸だけで示す (設計書 5.2)。</summary>
    [ObservableProperty]
    private bool _isDisconnected;

    [ObservableProperty]
    private ImageSource? _icon;

    /// <summary>ボタンの丸 (ローカルと未確認のネットワークは <see cref="DotKind.None"/>)。</summary>
    [ObservableProperty]
    private DotKind _dotKind;

    public DriveButtonViewModel(DriveEntry entry, bool isUncRoot = false)
    {
        Entry = entry;
        IsUncRoot = isUncRoot;
    }

    /// <summary>今のドライブの情報 (<see cref="DriveCatalog"/> の 1 行。UNC だけの根は共有名を Name にした 1 行)。</summary>
    public DriveEntry Entry { get; internal set; }

    /// <summary>ドライブ文字に割り当てていない UNC の根 (ドライブの並びの末尾に出る。アイコンなし、共有名 + 丸)。</summary>
    public bool IsUncRoot { get; }

    public string Root => Entry.Root;

    public string Letter => Entry.Letter;

    /// <summary>ボタンに出す文字: ドライブは「K:」、UNC だけの根は共有名。</summary>
    public string Label => IsUncRoot ? Entry.Name : Entry.Letter;

    public bool IsNetwork => Entry.IsNetwork;
}

/// <summary>
/// ドライブバー。<see cref="DriveCatalog"/> (ツリーと同じ一覧) に差分で合わせる。ツールチップは名前と、準備のできたローカル ドライブの
/// 空き / 全体 (ワーカーで計算済みの値)。ネットワーク ドライブは UNC だけで容量は出さない。切断中のネットワーク ドライブは灰色
/// (<see cref="DriveHealthMonitor.StateChanged"/> を購読)。左クリック = アクティブなタブを移す、中クリック = 背景の新しいタブ。
/// </summary>
public sealed partial class DriveBarViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Dispatcher _dispatcher;
    private AppServices? _services;
    private bool _isShown;

    public DriveBarViewModel(MainViewModel main)
    {
        _main = main;
        _dispatcher = Dispatcher.CurrentDispatcher;
    }

    public ObservableCollection<DriveButtonViewModel> Items { get; } = new();

    /// <summary>
    /// バーが画面に出ているか (MainWindow が <c>Features.DriveBar</c> から入れる)。出たときに一覧を読み始め、1 回合わせる
    /// (出していない間は <see cref="MainViewModel"/> の Sync のたびには合わせない。final F10)。
    /// </summary>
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
            OnPropertyChanged();
            if (value)
            {
                _services?.DriveCatalog.EnsureLoaded();
                Sync();
            }
        }
    }

    internal void Attach(AppServices services)
    {
        _services = services;
        services.DriveCatalog.Changed += (_, _) => Sync();
        services.Drives.StateChanged += root => _dispatcher.BeginInvoke(() => OnDriveStateChanged(root));
        if (services.DriveCatalog.IsLoaded)
        {
            Sync();
        }
        if (_isShown)
        {
            services.DriveCatalog.EnsureLoaded();
        }
    }

    /// <summary>一覧に差分で合わせる (同じ root のボタンは使い回す)。</summary>
    internal void Sync()
    {
        using var scope = UiScope.Enter(UiScopes.DriveBar);
        if (HarnessItems is { } fixedItems)
        {
            CollectionSync.Apply(Items, fixedItems);
            return;
        }
        if (_services is not { } services)
        {
            return;
        }
        var existing = Items.ToDictionary(i => i.Root, StringComparer.OrdinalIgnoreCase);
        var desired = new List<DriveButtonViewModel>();
        foreach (var d in services.DriveCatalog.Drives)
        {
            if (!existing.TryGetValue(d.Root, out var vm) || vm.Entry.Type != d.Type || vm.IsUncRoot)
            {
                vm = new DriveButtonViewModel(d) { Icon = services.Icons.DriveIcon(d.Type) };
            }
            vm.Entry = d;
            ApplyState(services, vm);
            desired.Add(vm);
        }

        // ドライブ文字に割り当てていない UNC の根は並びの末尾へ。ステータスバーと同じ選別 (NetworkRootChips) の結果のうち UNC だけ
        var networkRoots = services.Drives.Roots.Where(r => r.IsNetwork).Select(r => r.Root).ToList();
        var mapped = services.DriveCatalog.Drives.Where(d => d.IsNetwork).Select(d => (d.Root, d.Unc)).ToList();
        foreach (var root in NetworkRootChips.Select(networkRoots, mapped).Where(NetworkRootChips.IsUnc))
        {
            if (!existing.TryGetValue(root, out var vm) || !vm.IsUncRoot)
            {
                vm = new DriveButtonViewModel(new DriveEntry(root, DriveType.Network, ShareNameOf(root), root), isUncRoot: true);
            }
            ApplyState(services, vm);
            desired.Add(vm);
        }
        CollectionSync.Apply(Items, desired);
    }

    /// <summary>画面外の確認用ハーネスが並びを固定する口 (非 null の間は <see cref="Sync"/> が一覧を読まず、これを出す)。状態は項目に直接入れる。</summary>
    internal IReadOnlyList<DriveButtonViewModel>? HarnessItems { get; set; }

    /// <summary>「\\server\share」→「share」(共有名)。</summary>
    public static string ShareNameOf(string uncRoot)
    {
        var trimmed = uncRoot.TrimEnd('\\');
        var at = trimmed.LastIndexOf('\\');
        return at >= 0 && at < trimmed.Length - 1 ? trimmed[(at + 1)..] : trimmed;
    }

    private void OnDriveStateChanged(DriveRoot root)
    {
        if (_services is not { } services || HarnessItems is not null)
        {
            return;
        }
        foreach (var vm in Items)
        {
            if (string.Equals(vm.Root, root.Root, StringComparison.OrdinalIgnoreCase))
            {
                ApplyState(services, vm);
            }
        }
    }

    private static void ApplyState(AppServices s, DriveButtonViewModel vm)
    {
        var state = vm.IsNetwork ? s.Drives.StateOf(vm.Root) : DriveState.Connected;
        vm.IsDown = vm.IsNetwork && state is DriveState.Disconnected or DriveState.Reconnecting;
        vm.IsDisconnected = vm.IsNetwork && state is DriveState.Disconnected;
        vm.DotKind = DriveDot.Of(vm.IsNetwork, state);
        vm.ToolTipText = ToolTipFor(vm.Entry, state);
    }

    /// <summary>ツールチップ: ローカル = 名前 + 空き / 全体 (分かるときだけ)、ネットワーク = UNC (分からなければ名前) + 状態 (確かめた後だけ)。</summary>
    public static string ToolTipFor(DriveEntry d, DriveState state)
    {
        if (d.IsNetwork)
        {
            var text = d.Unc ?? d.Name;
            return state == DriveState.Unknown ? text : text + "\n" + StatusBarViewModel.StateText(state);
        }
        if (d.FreeBytes is { } free && d.TotalBytes is { } total)
        {
            return $"{d.Name}\n空き {DriveCatalog.FormatCapacity(free)} / {DriveCatalog.FormatCapacity(total)}";
        }
        return d.Name;
    }

    /// <summary>左クリック: アクティブなタブをそのドライブへ移す。</summary>
    public void Open(DriveButtonViewModel item)
    {
        if (_main.ActivePane?.ActiveTab is { } tab)
        {
            _main.Guard(() => _main.Service.Navigate(tab.Model, item.Root));
        }
    }

    /// <summary>中クリック: アクティブなペインの末尾に、切り替えずに開く。</summary>
    public void OpenInNewTab(DriveButtonViewModel item)
    {
        if (_main.ActivePane is { } pane)
        {
            _main.Guard(() => _main.Service.OpenTab(pane.Model, item.Root, activate: false));
        }
    }
}
