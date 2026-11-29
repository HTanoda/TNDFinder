using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.App.Services;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;

namespace TndFinder.App.ViewModels;

/// <summary>ステータスバーの接続状態の印 1 つ (ネットワークの root)。</summary>
public sealed partial class DriveChipViewModel : ObservableObject
{
    [ObservableProperty]
    private DriveState _state;

    [ObservableProperty]
    private string _toolTipText = "";

    public DriveChipViewModel(string root, string label)
    {
        Root = root;
        Label = label;
    }

    /// <summary>丸の種類 (未確認は丸なし。ドライブのボタンと同じ規則)。</summary>
    public DotKind Dot => DriveDot.Of(isNetwork: true, State);

    partial void OnStateChanged(DriveState value) => OnPropertyChanged(nameof(Dot));

    public string Root { get; }

    /// <summary>「K:」または「\\server\share」。</summary>
    public string Label { get; }
}

/// <summary>
/// ステータスバー。左 = アクティブなタブの一覧の件数と選択 (「N 個の項目  M 個を選択 (X KB)」)、中 = ネットワークの root ごとの接続の印
/// (<see cref="DriveHealthMonitor.Roots"/> のうちネットワークだけ。塗り緑 = 接続、塗り黄 = 再接続中、輪郭 = 切断、未確認は丸なし)。
/// 印を出すのは <see cref="ShowChips"/> (ドライブのバーを隠しているとき) だけ。ふだんはドライブのボタンの丸が受け持つ。
/// 右 = 一時的な知らせ (<see cref="ShowTransient"/>) と「タブ N」(全グループのタブの合計)。
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _transientTimer;
    private AppServices? _services;
    private bool _showChips = true;
    private TabViewModel? _tab;
    private FileListViewModel? _list;
    private ObservableCollection<FileItemViewModel>? _items;

    [ObservableProperty]
    private string _itemsText = "";

    /// <summary>「  M 個を選択 (X KB)」(<see cref="FormatSelection"/>)。選択が無いときは空 (項目数の右に text-1 で続く)。</summary>
    [ObservableProperty]
    private string _selectionText = "";

    [ObservableProperty]
    private string _tabsText = "";

    [ObservableProperty]
    private string? _transientText;

    public StatusBarViewModel(MainViewModel main)
    {
        _main = main;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _transientTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher);
        _transientTimer.Tick += (_, _) =>
        {
            _transientTimer.Stop();
            TransientText = null;
        };
    }

    public ObservableCollection<DriveChipViewModel> Chips { get; } = new();

    /// <summary>
    /// 接続の丸を出すか。ドライブのバー (<c>features.driveBar</c>) が出ているときは、状態はそのボタンに出るのでここには出さない (設計書 5.2)。
    /// MainWindow が <c>!Features.DriveBar</c> を入れる。
    /// </summary>
    public bool ShowChips
    {
        get => _showChips;
        set
        {
            if (_showChips == value)
            {
                return;
            }
            _showChips = value;
            OnPropertyChanged();
            RefreshChips();
        }
    }

    /// <summary>画面外の確認用ハーネスが印を固定する口 (非 null の間は監視役を読まず、<see cref="ShowChips"/> のときだけこれを出す)。</summary>
    internal IReadOnlyList<DriveChipViewModel>? HarnessChips { get; set; }

    internal void Attach(AppServices services)
    {
        _services = services;
        services.Drives.StateChanged += _ => _dispatcher.BeginInvoke(RefreshChips);
        services.DriveCatalog.Changed += (_, _) => RefreshChips();
        // 重複した共有の印 (F09) はドライブの一覧 (割り当てたドライブ) から決める。ドライブバーが無く左ペインがお気に入りのときは
        // ほかに一覧を読む画面が無いので、ここで読ませる (読み込みはワーカー。読めたら Changed で印を出し直す)
        services.DriveCatalog.EnsureLoaded();
        RefreshChips();
    }

    /// <summary>MainViewModel.Sync のたびに: タブの数と、見ている一覧 (アクティブなペインのアクティブなタブ) を合わせる。</summary>
    internal void Sync()
    {
        using var scope = UiScope.Enter(UiScopes.StatusBar);
        var tabs = _main.Groups.Sum(g => g.Panes.Sum(p => p.Tabs.Count));
        TabsText = string.Create(CultureInfo.InvariantCulture, $"タブ {tabs}");
        WatchTab(_main.ActivePane?.ActiveTab);
        RefreshChips();
    }

    /// <summary>一時的な知らせを右側に出す (<paramref name="seconds"/> 秒で消える。次の知らせが来たら置き換える)。</summary>
    public void ShowTransient(string text, double seconds)
    {
        TransientText = text;
        _transientTimer.Stop();
        _transientTimer.Interval = TimeSpan.FromSeconds(Math.Max(0.1, seconds));
        _transientTimer.Start();
    }

    // ---- 件数と選択 ----

    private void WatchTab(TabViewModel? tab)
    {
        if (!ReferenceEquals(_tab, tab))
        {
            if (_tab is not null)
            {
                _tab.PropertyChanged -= OnTabPropertyChanged;
            }
            _tab = tab;
            if (tab is not null)
            {
                tab.PropertyChanged += OnTabPropertyChanged;
            }
        }
        WatchList(tab?.List);
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabViewModel.List))
        {
            WatchList(_tab?.List);
        }
    }

    private void WatchList(FileListViewModel? list)
    {
        if (!ReferenceEquals(_list, list))
        {
            if (_list is not null)
            {
                _list.PropertyChanged -= OnListPropertyChanged;
            }
            _list = list;
            if (list is not null)
            {
                list.PropertyChanged += OnListPropertyChanged;
            }
        }
        WatchItems(list?.Items);
        UpdateItemsText();
    }

    private void WatchItems(ObservableCollection<FileItemViewModel>? items)
    {
        if (ReferenceEquals(_items, items))
        {
            return;
        }
        if (_items is not null)
        {
            _items.CollectionChanged -= OnItemsChanged;
        }
        _items = items;
        if (items is not null)
        {
            items.CollectionChanged += OnItemsChanged;
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateItemsText();

    private void OnListPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FileListViewModel.Items):
                WatchItems(_list?.Items);
                UpdateItemsText();
                break;
            case nameof(FileListViewModel.SelectedCount):
            case nameof(FileListViewModel.SelectedBytes):
                UpdateItemsText();
                break;
        }
    }

    private void UpdateItemsText()
    {
        if (_list is { } list)
        {
            ItemsText = FormatCount(list.Items.Count);
            SelectionText = FormatSelection(list.SelectedCount, list.SelectedBytes);
        }
        else
        {
            ItemsText = "";
            SelectionText = "";
        }
    }

    /// <summary>「N 個の項目」、選択があれば「N 個の項目  M 個を選択 (X KB)」(KB は一覧と同じく 1024 で割って切り上げ。0 バイトなら「(X KB)」を出さない)。</summary>
    public static string FormatItems(int count, int selected, long selectedBytes) => FormatCount(count) + FormatSelection(selected, selectedBytes);

    /// <summary>「N 個の項目」(画面では text-2)。</summary>
    public static string FormatCount(int count) => string.Create(CultureInfo.InvariantCulture, $"{count:N0} 個の項目");

    /// <summary>
    /// 選択があれば「  M 個を選択 (X KB)」、大きさが無ければ「  M 個を選択」(UI 仕様書「ステータスバー」。画面では text-1)、無ければ空。
    /// 先頭の 2 つの空白は項目数との間 (以前の「 (」とほぼ同じ幅)。
    /// </summary>
    public static string FormatSelection(int selected, long selectedBytes)
    {
        if (selected <= 0)
        {
            return "";
        }
        var sel = string.Create(CultureInfo.InvariantCulture, $"  {selected:N0} 個を選択");
        if (selectedBytes > 0)
        {
            var kb = (selectedBytes + 1023) / 1024;
            sel += string.Create(CultureInfo.InvariantCulture, $" ({kb:N0} KB)");
        }
        return sel;
    }

    // ---- 接続の印 ----

    /// <summary>監視役のネットワークの root に合わせる (登録順。同じ root の印は使い回す。割り当て済みドライブの UNC は除く)。</summary>
    internal void RefreshChips()
    {
        using var scope = UiScope.Enter(UiScopes.StatusBar);
        if (!_showChips)
        {
            CollectionSync.Apply(Chips, Array.Empty<DriveChipViewModel>());
            return;
        }
        if (HarnessChips is { } fixedChips)
        {
            CollectionSync.Apply(Chips, fixedChips);
            return;
        }
        if (_services is not { } services)
        {
            return;
        }
        var existing = Chips.ToDictionary(c => c.Root, StringComparer.OrdinalIgnoreCase);
        var desired = new List<DriveChipViewModel>();
        var networkRoots = services.Drives.Roots.Where(r => r.IsNetwork).ToList();
        // 割り当て済みドライブ (K:\) とその割り当て先の UNC は別の根。両方が出ていたら、ドライブ文字の印だけにする。
        var mapped = services.DriveCatalog.Drives
            .Where(d => d.IsNetwork)
            .Select(d => (d.Root, d.Unc))
            .ToList();
        var shown = new HashSet<string>(
            NetworkRootChips.Select(networkRoots.Select(r => r.Root).ToList(), mapped),
            StringComparer.OrdinalIgnoreCase);
        foreach (var r in networkRoots.Where(r => shown.Contains(r.Root)))
        {
            if (!existing.TryGetValue(r.Root, out var chip))
            {
                chip = new DriveChipViewModel(r.Root, LabelFor(r.Root));
            }
            chip.State = r.State;
            chip.ToolTipText = $"{chip.Label}: {StateText(r.State)}";
            desired.Add(chip);
        }
        CollectionSync.Apply(Chips, desired);
    }

    /// <summary>「K:\」→「K:」、UNC はそのまま (末尾の \ を除く)。</summary>
    public static string LabelFor(string root) => root.Length >= 2 && root[1] == ':' ? root[..2].ToUpperInvariant() : root.TrimEnd('\\');

    public static string StateText(DriveState state) => state switch
    {
        DriveState.Connected => "接続",
        DriveState.Disconnected => "切断中",
        DriveState.Reconnecting => "再接続中",
        _ => "未確認",
    };
}
