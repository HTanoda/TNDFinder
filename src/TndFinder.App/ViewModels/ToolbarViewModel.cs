using CommunityToolkit.Mvvm.ComponentModel;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;
using TndFinder.Shell;

namespace TndFinder.App.ViewModels;

public enum ToolbarItemKind
{
    /// <summary>押すとコマンドを実行する。</summary>
    Button,

    /// <summary>押すとコマンドを実行し、状態 (<see cref="ToolbarItemViewModel.IsChecked"/>) を見せる。</summary>
    Toggle,

    /// <summary>押すとメニューを出す (▾)。</summary>
    Menu,
}

/// <summary>ツールバーのボタン 1 つ (32×32、Segoe Fluent のグリフ、ツールチップ)。</summary>
public sealed partial class ToolbarItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>ツールチップ (検索のボタンは、今のキー割当を後ろに付けるので、<see cref="ToolbarViewModel.Refresh"/> で書き直す)。</summary>
    [ObservableProperty]
    private string _toolTip;

    public ToolbarItemViewModel(string key, string glyph, string toolTip, ToolbarItemKind kind, string? commandId = null,
        string? label = null, bool separatorAfter = false, bool showChevron = false)
    {
        Key = key;
        Glyph = glyph;
        _toolTip = toolTip;
        Kind = kind;
        CommandId = commandId;
        Label = label;
        SeparatorAfter = separatorAfter;
        ShowChevron = showChevron;
    }

    /// <summary>ボタンに添える文字 (null ならアイコンだけ)。ツールバーの機能名で、ツールチップと同じ言い方。</summary>
    public string? Label { get; }

    public bool HasLabel => Label is not null;

    /// <summary>このボタンの右に区切り (幅 1・高さ 20) を置く。</summary>
    public bool SeparatorAfter { get; }

    /// <summary>文字の右に ▾ を出す (分割)。</summary>
    public bool ShowChevron { get; }

    /// <summary>項目の識別子 (確認用・メニューの組み立て)。</summary>
    public string Key { get; }

    public string Glyph { get; }

    /// <summary>線で描く絵 (16×16 の座標。null ならフォントの字 <see cref="Glyph"/> を出す)。スポットライトのフォーカス枠と、検索の窓の「⌘」(設計書 2026-11-27 の 5.8)。</summary>
    public System.Windows.Media.Geometry? Shape { get; init; }

    public bool HasShape => Shape is not null;

    public ToolbarItemKind Kind { get; }

    /// <summary>実行するコマンド (<see cref="CommandIds"/>)。メニューの項目は null。</summary>
    public string? CommandId { get; }

    public bool IsMenu => Kind == ToolbarItemKind.Menu;
}

/// <summary>
/// ツールバー (<see cref="StartItems"/>): 新しいタブ (文字付き) / 分割 ▾ (文字付き) / スポットライト (線の絵。0.5.0) / ツリー / お気に入り ▾ (文字付き) / 表示形式 ▾ / エクスプローラーのウィンドウを取り込む。
/// 検索 (検索の窓。palette.tabs)、「?」▾ (使い方…・バージョン情報…)、設定 ▾ (<see cref="EndItems"/>。設定…・取り込みと持ち運び…・復元ポイントから戻す…) は行の右端に別に置く。区切りは <see cref="ToolbarItemViewModel.SeparatorAfter"/>。
/// 戻る / 進む / 上へは各ペインのパンくずのバーにあるので置かない (2026-11-09 の利用者の判断。キー・マウスの割当はそのまま)。
/// ボタンは <see cref="Services.CommandRegistry.Run"/> で実行し、有効・無効は <see cref="Services.CommandRegistry.CanRun"/>
/// (未登録の ID は無効)。状態は <see cref="MainViewModel.Sync"/> のたびと、実行のあとに <see cref="Refresh"/> で合わせる。
/// </summary>
public sealed class ToolbarViewModel
{
    public const string SplitKey = "split";
    public const string ViewKey = "viewMode";

    /// <summary>「★ ▾」お気に入りのメニュー (Task 20d。左ペインを隠していても使える)。</summary>
    public const string FavoritesKey = "favorites";

    /// <summary>「?」▾ ヘルプのメニュー (使い方… / バージョン情報…。設計書 2026-11-22 の 5.1)。</summary>
    public const string HelpKey = "help";

    private readonly MainViewModel _main;

    // Segoe Fluent Icons の印 (私用領域の文字はソースに直に書かない: 編集の道具が壊しうるので、コードポイントから組み立てる。最終レビュー D の 4)
    private static readonly string NewTabGlyph = char.ConvertFromUtf32(0xE710);
    private static readonly string SplitGlyph = char.ConvertFromUtf32(0xE8A9);
    private static readonly string SidePaneGlyph = char.ConvertFromUtf32(0xE8A0);
    private static readonly string FavoritesGlyph = char.ConvertFromUtf32(0xE734);
    private static readonly string ViewGlyph = char.ConvertFromUtf32(0xE8FD);
    private static readonly string ImportGlyph = char.ConvertFromUtf32(0xE8B5);
    private static readonly string SettingsGlyph = char.ConvertFromUtf32(0xE713);
    private static readonly string HelpGlyph = char.ConvertFromUtf32(0xE897);
    // 検索の窓は「⌘」(U+2318。0.5.0)。絵は線で描く (CommandSignShape)。字は項目の識別と確認用に持つ
    private static readonly string SearchGlyph = char.ConvertFromUtf32(0x2318);

    /// <summary>
    /// 検索の窓の「⌘」(16×16。中央の 5×5 の四角と、四隅の半径 2 の輪)。アイコン用の 2 つのフォントに、この字は無い。Segoe UI Symbol の字は、
    /// 隣の字より小さく (高さ約 9 と約 13)、線が太く見えたので、フォーカス枠と同じ線で描く (設計書 5.8 の「そろわなければ、線で描く」。2026-11-28 に絵で比べた)。
    /// </summary>
    private static readonly System.Windows.Media.Geometry CommandSignShape = Frozen(System.Windows.Media.Geometry.Parse(
        "M5.5,5.5 V3.5 A2,2 0 1 0 3.5,5.5 H12.5 A2,2 0 1 0 10.5,3.5 V12.5 A2,2 0 1 0 12.5,10.5 H3.5 A2,2 0 1 0 5.5,12.5 Z"));

    /// <summary>スポットライトの説明の文字 (設計書 2026-11-27 の 4.5)。キーは <see cref="Refresh"/> で添える。</summary>
    private const string SpotlightTip = "スポットライト (アクティブなペインを全面に表示)";

    /// <summary>
    /// スポットライトの「フォーカス枠」(16×16): 四隅のかぎ (角は丸い) と、中央に線だけの角丸の四角 (5.5,5.5 から 5×5、角の丸み 1.2)。
    /// アイコン用フォントにこの形の字が無い (Windows 10 の Segoe MDL2 Assets に無い) ので線で描く (設計書 5.8)。
    /// </summary>
    private static readonly System.Windows.Media.Geometry SpotlightShape = Frozen(System.Windows.Media.Geometry.Parse(
        "M1.5,5.5 V3 A1.5,1.5 0 0 1 3,1.5 H5.5 M10.5,1.5 H13 A1.5,1.5 0 0 1 14.5,3 V5.5 " +
        "M14.5,10.5 V13 A1.5,1.5 0 0 1 13,14.5 H10.5 M5.5,14.5 H3 A1.5,1.5 0 0 1 1.5,13 V10.5 " +
        "M6.7,5.5 H9.3 A1.2,1.2 0 0 1 10.5,6.7 V9.3 A1.2,1.2 0 0 1 9.3,10.5 H6.7 A1.2,1.2 0 0 1 5.5,9.3 V6.7 A1.2,1.2 0 0 1 6.7,5.5 Z"));

    private static System.Windows.Media.Geometry Frozen(System.Windows.Media.Geometry g)
    {
        g.Freeze();
        return g;
    }

    private static bool IsEnd(ToolbarItemViewModel i) => i.Key is CommandIds.PaletteTabs or HelpKey or CommandIds.AppSettings;

    public ToolbarViewModel(MainViewModel main)
    {
        _main = main;
        Items = new[]
        {
            new ToolbarItemViewModel(CommandIds.TabNew, NewTabGlyph, "新しいタブ", ToolbarItemKind.Button, CommandIds.TabNew, label: "新しいタブ", separatorAfter: true),
            new ToolbarItemViewModel(SplitKey, SplitGlyph, "分割", ToolbarItemKind.Menu, label: "分割", showChevron: true),
            // スポットライト (0.5.0)。説明の文字のキーは Refresh で付ける
            new ToolbarItemViewModel(CommandIds.ViewSpotlight, "", SpotlightTip, ToolbarItemKind.Toggle, CommandIds.ViewSpotlight) { Shape = SpotlightShape },
            new ToolbarItemViewModel(CommandIds.ViewToggleTree, SidePaneGlyph, "左ペイン (ツリー / お気に入り)", ToolbarItemKind.Toggle, CommandIds.ViewToggleTree, separatorAfter: true),
            new ToolbarItemViewModel(FavoritesKey, FavoritesGlyph, "お気に入り", ToolbarItemKind.Menu, label: "お気に入り"),
            new ToolbarItemViewModel(ViewKey, ViewGlyph, "表示形式", ToolbarItemKind.Menu),
            new ToolbarItemViewModel(CommandIds.ImportExplorerWindows, ImportGlyph,"エクスプローラーのウィンドウを取り込む", ToolbarItemKind.Button, CommandIds.ImportExplorerWindows),
            // 検索の窓 (Ctrl+T と同じ palette.tabs。0.4.1)。ツールチップのキーは Refresh で付ける
            new ToolbarItemViewModel(CommandIds.PaletteTabs, SearchGlyph, Services.CommandDescriptions.For(CommandIds.PaletteTabs), ToolbarItemKind.Button, CommandIds.PaletteTabs) { Shape = CommandSignShape },
            new ToolbarItemViewModel(HelpKey, HelpGlyph, "ヘルプ", ToolbarItemKind.Menu),
            new ToolbarItemViewModel(CommandIds.AppSettings, SettingsGlyph, "設定", ToolbarItemKind.Menu, CommandIds.AppSettings),
        };
        StartItems = Items.Where(i => !IsEnd(i)).ToList();
        EndItems = Items.Where(IsEnd).ToList();
        Refresh();
    }

    /// <summary>全ボタン (並び順。「?」、設定が最後)。</summary>
    public IReadOnlyList<ToolbarItemViewModel> Items { get; }

    /// <summary>行の左側に並べるボタン (「?」と設定以外)。</summary>
    public IReadOnlyList<ToolbarItemViewModel> StartItems { get; }

    /// <summary>行の右端に置くボタン (検索、「?」、設定)。</summary>
    public IReadOnlyList<ToolbarItemViewModel> EndItems { get; }

    public ToolbarItemViewModel Item(string key) => Items.First(i => i.Key == key);

    /// <summary>今のキー割当 (App が差し込む。設定で差し替わるので、<see cref="Refresh"/> のたびに引く。null の間は既定の割当)。</summary>
    public Func<Keymap>? Keymap { get; set; }

    /// <summary>ボタンを押した (メニューの項目は View が <see cref="BuildMenu"/> で出す)。</summary>
    public void Execute(ToolbarItemViewModel item)
    {
        if (item.CommandId is { } id)
        {
            _main.Commands.Run(id, _main.CreateContext());
        }
        Refresh();
    }

    /// <summary>有効・無効と、トグル (ツリー) の状態を合わせる。</summary>
    public void Refresh()
    {
        var ctx = _main.CreateContext();
        var tab = ctx.Tab;
        foreach (var item in Items)
        {
            item.IsEnabled = item.Key switch
            {
                SplitKey => _main.ActiveGroup is not null,
                ViewKey => tab?.List is not null,
                FavoritesKey or HelpKey => true,
                _ => item.CommandId is { } id && _main.Commands.CanRun(id, ctx),
            };
        }
        Item(CommandIds.ViewToggleTree).IsChecked = _main.Settings.Tree.Visible && _main.Settings.Features.Tree;
        Item(CommandIds.ViewSpotlight).IsChecked = _main.IsSpotlight;
        var keymap = Keymap?.Invoke() ?? TndFinder.Core.Settings.Keymap.Default;
        string WithKey(string id, string name) => keymap.FirstGesture(id) is { } g ? $"{name} ({Services.CommandDescriptions.GestureText(g)})" : name;
        Item(CommandIds.PaletteTabs).ToolTip = WithKey(CommandIds.PaletteTabs, Services.CommandDescriptions.For(CommandIds.PaletteTabs));
        Item(CommandIds.ViewSpotlight).ToolTip = WithKey(CommandIds.ViewSpotlight, SpotlightTip);
    }

    /// <summary>メニューの中身 (開くたびに作る。今の値に丸印)。</summary>
    public IReadOnlyList<CustomMenuItem> BuildMenu(ToolbarItemViewModel item) => item.Key switch
    {
        SplitKey => BuildSplitMenu(),
        ViewKey => BuildViewMenu(),
        FavoritesKey => BuildFavoritesMenu(),
        CommandIds.AppSettings => BuildSettingsMenu(),
        HelpKey => BuildHelpMenu(),
        _ => Array.Empty<CustomMenuItem>(),
    };

    /// <summary>
    /// ★ ▾: お気に入り (左ペインのリストと同じ順。押すとアクティブなタブで開く)、区切り、「現在のフォルダーを追加」
    /// (アクティブなタブの場所。PC も足せる。既にある場所と、パスが空の場所はステータスバーに理由を出すだけ)。
    /// </summary>
    public IReadOnlyList<CustomMenuItem> BuildFavoritesMenu()
    {
        var favorites = _main.Favorites;
        var items = favorites.Items.Select(f => new CustomMenuItem(f.Name, () => favorites.Open(f))).ToList();
        if (items.Count > 0)
        {
            items.Add(CustomMenuItem.Separator);
        }
        items.Add(new CustomMenuItem("現在のフォルダーを追加", () =>
        {
            if (_main.ActivePane?.ActiveTab is { } tab)
            {
                favorites.AddCurrentFolder(tab);
            }
        }));
        return items;
    }

    /// <summary>
    /// 「復元ポイントから戻す…」を押したときに開く画面 (App が差し込む。null の間は項目を出さない)。
    /// メニューバーが無いので、設計の「ファイル &gt; 復元ポイントから戻す」は設定ボタンの ▾ に置く (Task 22)。
    /// </summary>
    public Action? OpenRestorePoints { get; set; }

    /// <summary>「取り込みと持ち運び…」を押したときに開く画面 (App が差し込む。null の間は項目を出さない。Task 23)。</summary>
    public Action? OpenImportExport { get; set; }

    /// <summary>設定 ▾: 「設定…」(app.settings)、「取り込みと持ち運び…」、「復元ポイントから戻す…」。</summary>
    public IReadOnlyList<CustomMenuItem> BuildSettingsMenu()
    {
        var items = new List<CustomMenuItem>
        {
            new("設定…", () =>
            {
                _main.Commands.Run(CommandIds.AppSettings, _main.CreateContext());
                Refresh();
            }),
        };
        if (OpenImportExport is { } importExport)
        {
            items.Add(new CustomMenuItem("取り込みと持ち運び…", importExport));
        }
        if (OpenRestorePoints is { } open)
        {
            items.Add(new CustomMenuItem("復元ポイントから戻す…", open));
        }
        return items;
    }

    /// <summary>「バージョン情報…」を押したときに開く画面 (App が差し込む。設定画面の「情報」の頁。null の間は項目を出さない)。</summary>
    public Action? OpenAbout { get; set; }

    /// <summary>「?」▾: 「使い方…」(app.help)、「バージョン情報…」。</summary>
    public IReadOnlyList<CustomMenuItem> BuildHelpMenu()
    {
        var items = new List<CustomMenuItem>
        {
            new("使い方…", () => _main.Commands.Run(CommandIds.AppHelp, _main.CreateContext())),
        };
        if (OpenAbout is { } about)
        {
            items.Add(new CustomMenuItem("バージョン情報…", about));
        }
        return items;
    }

    /// <summary>
    /// 分割: 1x1 / 1x2 / 2x1 / 2x2、3 分割 ▸ (6 種)、6 分割 ▸ (2 種)。印はアクティブなグループの分割。
    /// 末尾に、非表示のペインの行 (<see cref="GroupViewModel.BuildHiddenPaneRows"/>。親タブの右クリックの「分割」と同じ行) を足す (0.2.3 J08)。
    /// </summary>
    public IReadOnlyList<CustomMenuItem> BuildSplitMenu()
    {
        if (_main.ActiveGroup is not { } group)
        {
            return Array.Empty<CustomMenuItem>();
        }
        var current = group.Model.Layout.Kind;
        CustomMenuItem Choice(SplitKind k) => new(GroupViewModel.LabelFor(k), () => group.ChangeLayout(k)) { Checked = current == k };
        var items = new List<CustomMenuItem>
        {
            Choice(SplitKind.Single),
            Choice(SplitKind.Cols2),
            Choice(SplitKind.Rows2),
            Choice(SplitKind.Grid2x2),
            CustomMenuItem.Separator,
            CustomMenuItem.Submenu("3 分割", new[]
            {
                Choice(SplitKind.Cols3),
                Choice(SplitKind.Rows3),
                Choice(SplitKind.Left1Right2),
                Choice(SplitKind.Left2Right1),
                Choice(SplitKind.Top1Bottom2),
                Choice(SplitKind.Top2Bottom1),
            }),
            CustomMenuItem.Submenu("6 分割", new[]
            {
                Choice(SplitKind.Grid2x3),
                Choice(SplitKind.Grid3x2),
            }),
        };
        items.AddRange(group.BuildHiddenPaneRows());
        return items;
    }

    /// <summary>
    /// 表示形式: アクティブなタブの一覧の「表示」のメニュー (<see cref="FileListViewModel.BuildViewMenu"/>。詳細 / 一覧 / アイコン / タイル、区切り、
    /// 「隠しファイルを表示」。一覧の何もない所の右クリックの「表示」と同じ中身)。
    /// </summary>
    public IReadOnlyList<CustomMenuItem> BuildViewMenu() =>
        _main.ActivePane?.ActiveTab?.List is { } list ? list.BuildViewMenu() : Array.Empty<CustomMenuItem>();
}
