using System.Windows;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Logging;
using TndFinder.Core.Network;
using TndFinder.Core.Settings;

namespace TndFinder.App.Services;

/// <summary>設定のどの部分が変わったか (<see cref="SettingsApplier.Apply"/> がそこだけを反映する)。</summary>
[Flags]
public enum SettingsScope
{
    None = 0,

    /// <summary>Appearance.Theme (明暗。背景の色も一緒に当て直し、開いている一覧の行のスタイルも作り直す)。</summary>
    Theme = 1,

    /// <summary>Features.DriveBar / FavoritesBar / StatusBar。</summary>
    Bars = 2,

    /// <summary>Tree.Visible / Features.Tree / Tree.SideMode (左ペインの中身)。</summary>
    Tree = 4,

    /// <summary>
    /// Panes.Spotlight (スポットライト。0.5.0)。8 は、前は非アクティブなペインの減光と濃さだった (ui-refresh Task 5 で設定ごと外した。保存しない値なので使い回す)。
    /// </summary>
    Panes = 8,

    /// <summary>List.Density / Features.FilterBar / List.ShowHidden (開いている一覧の行の高さと絞り込み欄、隠し項目の表示)。</summary>
    List = 16,

    /// <summary>Network.* (節の差し替えに追従させる)。</summary>
    Network = 32,

    /// <summary>Features.UndoCloseTab など、ツールバーの有効・無効に効くもの。</summary>
    Commands = 64,

    /// <summary>Tabs.ShowIcons (開いているタブバーのアイコンを出し直す) / Tabs.MaxRows (タブの列の最大の行数) / Tabs.Separators (タブの区切り線と間隔)。</summary>
    Tabs = 128,

    /// <summary>
    /// Appearance.Background (背景の色) だけ: 3 つのブラシと暗黙のスタイルを張り替えるだけで、明暗も一覧の行のスタイルも変わらないので作り直さない
    /// (U-C の修正 X8。設定画面で見本を選ぶたびに走る)。
    /// </summary>
    Background = 256,

    All = Theme | Bars | Tree | Panes | List | Network | Commands | Tabs | Background,
}

/// <summary>
/// 動いている設定 (<see cref="AppSettings"/>、アプリで 1 つ) の変更を、動いているサービスと画面へ反映する唯一の道 (Task 24)。
/// 設定画面と取り込み (<see cref="ImportService"/>) の両方がこれを呼ぶ。保存はしない (<see cref="SettingsSaver"/>)。UI スレッドで呼ぶ。
/// <list type="bullet">
/// <item>テーマと背景の色 → <see cref="ThemeService.Apply(string, string?)"/> (開いている一覧の行のスタイルも作り直す: スタイルは適用時のテーマの既定を元にするため)。</item>
/// <item>バー → <see cref="MainWindow.ApplyBarSettings"/>。左ペイン (表示・ツリー / お気に入り) → <see cref="MainWindow.ApplyTreeSettings"/>。</item>
/// <item>タブのアイコン (Tabs.ShowIcons) → すべてのタブの <see cref="TabViewModel.ShowIcon"/> を出し直す。タブの最大の行数 (Tabs.MaxRows)・
/// 区切り線 (Tabs.Separators) → 窓の中の <see cref="TabStrip.ApplyTabSettings"/> (見た目の木をたどるので、表示を残して隠している親タブのタブバーにも届く)。</item>
/// <item>密度・絞り込み欄 → 開いている <see cref="FileListView"/> ごとに <see cref="FileListView.ApplyDisplaySettings"/>
/// (密度は左ペインのお気に入りのリストとフォルダーツリーの行の高さにも: <see cref="MainWindow.ApplyListDensity"/>)。
/// 閉じている一覧は作られるときに設定を読む。</item>
/// <item>ネットワーク → <see cref="DriveHealthMonitor.Reconfigure"/> (値はプローブのたびに読むので、同じ節の書き換えはそれだけで次のプローブから効く) と、
/// <see cref="FolderChangeWatcher.SetWatchRemoteFolders"/> (ネットワーク上のフォルダーの見張りを、その場で外す・付け直す)。</item>
/// <item>タブ (ホイール・新しいタブの場所)・取り込みの設定は、使う側が毎回同じ <see cref="AppSettings"/> を読むので何もしない。</item>
/// <item>自前のタイトルバー (<c>Appearance.CustomTitleBar</c>) は <see cref="MainWindow"/> が窓を作るときに 1 回だけ読む (WindowChrome の付け外しを
/// 動いている窓でしない)。ここでは何もせず、次の起動から反映される (設定画面にその旨を書く)。</item>
/// <item>表示を残しておく親タブの数 (<c>Tabs.KeptGroups</c>) も <see cref="MainWindow"/> が窓を作るときに 1 回だけ読む (ペインを並べるパネルの
/// <c>MaxSets</c>。動いている間に組の数を変えない)。ここでは何もせず、次の起動から反映される。</item>
/// </list>
/// </summary>
public sealed class SettingsApplier
{
    private readonly AppSettings _settings;
    private readonly MainViewModel _main;
    private readonly MainWindow _window;
    private readonly ThemeService? _theme;
    private readonly DriveHealthMonitor? _drives;
    private readonly Action<Keymap>? _reloadKeymap;

    /// <param name="reloadKeymap">キー割当を差し替える (App が <see cref="KeyBindingService.Reload"/> と自分の Keymap を入れ替える)。</param>
    public SettingsApplier(AppSettings settings, MainViewModel main, MainWindow window, ThemeService? theme,
        DriveHealthMonitor? drives, Action<Keymap>? reloadKeymap = null)
    {
        _settings = settings;
        _main = main;
        _window = window;
        _theme = theme;
        _drives = drives;
        _reloadKeymap = reloadKeymap;
    }

    /// <summary>反映した回数 (確認用)。</summary>
    public int ApplyCount { get; private set; }

    /// <summary>いま当たっているテーマが暗いか (設定画面の背景の色の見本が、いまの明暗の色を出すため。テーマの道が無ければライト)。</summary>
    public bool IsDark => _theme?.IsDark ?? false;

    /// <summary>テーマの道がトークンのブラシを張り直した (<see cref="ThemeService.SurfacesUpdated"/>。設定画面からの変更でも、OS の明暗の切り替えでも)。</summary>
    public event EventHandler? ThemeRefreshed
    {
        add
        {
            if (_theme is not null)
            {
                _theme.SurfacesUpdated += value;
            }
        }
        remove
        {
            if (_theme is not null)
            {
                _theme.SurfacesUpdated -= value;
            }
        }
    }

    /// <summary><paramref name="scope"/> の部分を反映する。</summary>
    public void Apply(SettingsScope scope)
    {
        using var uiScope = UiScope.Enter(UiScopes.SettingsApply);
        ApplyCount++;
        if ((scope & (SettingsScope.Theme | SettingsScope.Background)) != 0 && _theme is not null)
        {
            // 背景の色 (Appearance.Background) も同じ道: 3 つのブラシをアプリのリソースで張り替えるので、別の窓 (設定画面・確認) と、
            // 表示を残して隠している親タブの表示にも DynamicResource で届く
            _theme.Apply(_settings.Appearance.Theme, _settings.Appearance.Background);
        }
        if (scope.HasFlag(SettingsScope.Bars))
        {
            _window.ApplyBarSettings();
            // ペインごとのアドレスの行 (Features.PaneAddressRows): 表示を残して隠している親タブのペインにも
            foreach (var pane in Descendants<PaneView>(_window))
            {
                pane.ApplyDisplaySettings();
            }
        }
        if (scope.HasFlag(SettingsScope.Tree))
        {
            _window.ApplyTreeSettings();
        }
        if (scope.HasFlag(SettingsScope.Panes))
        {
            _main.ApplySpotlight();
        }
        if (scope.HasFlag(SettingsScope.Network))
        {
            _drives?.Reconfigure(_settings.Network);
            _main.Services?.Watcher.SetWatchRemoteFolders(_settings.Network.WatchRemoteFolders);
        }
        if ((scope & (SettingsScope.List | SettingsScope.Theme)) != 0)
        {
            foreach (var list in Descendants<FileListView>(_window))
            {
                list.ApplyDisplaySettings();
            }
            // 絞り込み欄はアドレス行にある (Features.FilterBar)
            foreach (var filter in Descendants<FilterField>(_window))
            {
                filter.ApplyDisplaySettings();
            }
            _window.ApplyListDensity();
            if (scope.HasFlag(SettingsScope.List))
            {
                // 隠し項目の表示 (List.ShowHidden): 値が変わったときだけ、開いている全部の一覧を組み立て直す
                // (読み直さない。表示していない一覧は次に表示したときに)。密度・絞り込み欄だけの変更では走らせない
                _main.ApplyShowHiddenIfChanged();
            }
        }
        if (scope.HasFlag(SettingsScope.Tabs))
        {
            // 表示していないグループのタブも、分割を減らして隠れたペインのタブも (次に表示したときに古い値が残らないように)
            foreach (var tab in _main.AllTabs())
            {
                tab.RefreshShowIcon();
            }
            // タブの列の最大の行数 (Tabs.MaxRows) と区切り線 (Tabs.Separators)。隠れている親タブのタブバーも見た目の木にあるので、ここで届く
            // (表示していないペインのタブバーは、ペインをつなぐときに読む)
            foreach (var strip in Descendants<TabStrip>(_window))
            {
                strip.ApplyTabSettings();
            }
        }
        _main.Toolbar.Refresh();
    }

    /// <summary>取り込み・持ち運びの読み込みのあと: 全部を反映する。</summary>
    public void ApplyAll() => Apply(SettingsScope.All);

    /// <summary>キー割当を差し替える (持ち運びの読み込みのあと。設定画面からは呼ばない)。</summary>
    public void ReloadKeymap(Keymap keymap)
    {
        ArgumentNullException.ThrowIfNull(keymap);
        _reloadKeymap?.Invoke(keymap);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t)
            {
                yield return t;
                continue;
            }
            foreach (var d in Descendants<T>(child))
            {
                yield return d;
            }
        }
    }
}
