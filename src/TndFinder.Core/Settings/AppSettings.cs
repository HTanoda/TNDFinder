namespace TndFinder.Core.Settings;

/// <summary>
/// settings.json の内容。各セクションは既定値付き。説明は docs/settings.md。
/// 知らないキーは読み飛ばし、保存し直すと消える (ui-refresh Task 5 で外した <c>panes.dimInactive</c> / <c>panes.inactiveOpacity</c> と <c>features.inactivePaneDim</c> など。<c>panes</c> の節は 0.5.0 で <c>spotlight</c> だけになった)。
/// </summary>
public sealed class AppSettings
{
    /// <summary>今の設定の版の印 (<see cref="Schema"/>)。</summary>
    public const int CurrentSchema = 1;

    /// <summary>
    /// 設定の版の印 (settings.json の最上位の <c>schema</c>)。無い (0.1.x の settings.json) = 0。
    /// <see cref="Normalize"/> が 1 回だけの読み替えをしてから <see cref="CurrentSchema"/> にする。
    /// </summary>
    public int Schema { get; set; }

    public AppearanceSettings Appearance { get; set; } = new();
    public TabSettings Tabs { get; set; } = new();
    public ListSettings List { get; set; } = new();
    public TreeSettings Tree { get; set; } = new();
    public NetworkSettings Network { get; set; } = new();
    public FeatureSettings Features { get; set; } = new();
    public PortabilitySettings Portability { get; set; } = new();
    public ImportSettings Import { get; set; } = new();
    public WindowSettings Window { get; set; } = new();
    public DiagnosticsSettings Diagnostics { get; set; } = new();
    public PaneSettings Panes { get; set; } = new();

    /// <summary>
    /// 手で編集された settings.json の <c>"import": null</c> のような null の節・文字列を既定値に置き換える
    /// (読み込み直後に 1 回呼ぶ。呼び出し側が節を null 確認しなくてよいように)。版の印が古ければ読み替える (<see cref="MigrateSchema"/>)。自身を返す。
    /// </summary>
    public AppSettings Normalize()
    {
        Appearance ??= new();
        Tabs ??= new();
        List ??= new();
        Tree ??= new();
        Network ??= new();
        Features ??= new();
        Portability ??= new();
        Import ??= new();
        Window ??= new();
        Diagnostics ??= new();
        Panes ??= new();

        Appearance.Theme ??= new AppearanceSettings().Theme;
        Appearance.Background ??= new AppearanceSettings().Background;
        var tabs = new TabSettings();
        Tabs.WheelOnTabBar ??= tabs.WheelOnTabBar;
        Tabs.NewTabPath ??= tabs.NewTabPath;
        Tabs.MaxRows = Math.Clamp(Tabs.MaxRows, 0, TabSettings.MaxRowsLimit);
        Tabs.KeptGroups = Math.Clamp(Tabs.KeptGroups, 1, TabSettings.KeptGroupsLimit);
        List.Density ??= new ListSettings().Density;
        List.DatedFolderPrefix ??= Paths.DatedFolderName.DefaultFormat;
        Tree.SideMode ??= new TreeSettings().SideMode;
        MigrateSchema();
        return this;
    }

    /// <summary>
    /// 版の印が <see cref="CurrentSchema"/> より古いときの 1 回だけの読み替え。版 1 (ui-refresh): 左ペインの幅の既定が 200 → 256 になった。
    /// 0.1.x の settings.json は全項目を書くので、保存値がちょうど 200 なら古い既定とみなして 256 にする (それ以外の値はそのまま)。
    /// </summary>
    private void MigrateSchema()
    {
        if (Schema < 1)
        {
            if (Tree.Width == TreeSettings.OldDefaultWidth)
            {
                Tree.Width = TreeSettings.DefaultWidth;
            }
            Schema = 1;
        }
    }
}

/// <summary>ペインの表示 (0.5.0)。</summary>
public sealed class PaneSettings
{
    /// <summary>スポットライト (アクティブなペイン 1 つを全面に出す) が入っている。JSON のキーは <c>panes.spotlight</c>。既定 false。</summary>
    public bool Spotlight { get; set; }
}

/// <summary>取り込み (Task 23)。</summary>
public sealed class ImportSettings
{
    /// <summary>
    /// 「エクスプローラーのウィンドウを取り込む」で、タブに開いたエクスプローラーのウィンドウを閉じる。
    /// 既定 true: Tablacus の importexplorer アドオンは取り込んだウィンドウを常に閉じる (根拠は docs/settings.md)。
    /// </summary>
    public bool CloseExplorerAfterImport { get; set; } = true;
}

/// <summary>調査用の機能 (既定はどれも無効)。</summary>
public sealed class DiagnosticsSettings
{
    /// <summary>UI スレッドの応答を 100 ms ごとに測り、50 ms を超えて止まったらログに WARN を残す (Debug ビルドでは常に有効)。</summary>
    public bool UiWatchdog { get; set; }
}

public sealed class AppearanceSettings
{
    public string Theme { get; set; } = "System";

    /// <summary>
    /// 親タブをタイトルバーの行に入れる自前のタイトルバー (ui-refresh Task 3、既定 true)。false なら OS 標準のタイトルバーのまま、
    /// 親タブはその下の行 (Base) に並ぶ。窓の動きに問題が出たときの逃げ道。窓を作るときに読むので、変更は次の起動から反映される。
    /// </summary>
    public bool CustomTitleBar { get; set; } = true;

    /// <summary>
    /// 背景の色 (UI 仕様書「テーマカラー（背景の色）」、Task U-C、既定 "default")。"default" / "blue" / "seafoam" / "green" / "iris" / "rose" / "gold"。
    /// <see cref="Theme"/> (ライト / ダーク) とは独立。知らない値は書き換えずに持ち、画面では既定として扱う (<see cref="TndFinder.Core.Theme.BackgroundThemes.Parse"/>)。
    /// 変わるのはタイトルバーの行 (chrome)・帯 (base)・面 (surface) の 3 色だけ。設定画面で選ぶとその場で反映。ハイコントラストでは使わない (値は覚えておく)。
    /// </summary>
    public string Background { get; set; } = TndFinder.Core.Theme.BackgroundThemes.DefaultName;
}

public sealed class TabSettings
{
    public string WheelOnTabBar { get; set; } = "Scroll";
    public string NewTabPath { get; set; } = "SameAsCurrent";

    /// <summary>
    /// 普通のフォルダーのタブにも汎用のフォルダーアイコンを出す (Task 20d、既定 false)。false でも、情報を持つアイコン
    /// (ドライブのルート・特別な場所・検索) は出す。
    /// </summary>
    public bool ShowIcons { get; set; }

    /// <summary>行の数の上限 (<see cref="MaxRows"/>)。</summary>
    public const int MaxRowsLimit = 10;

    /// <summary>
    /// ペインのタブの列の最大の行数 (ui-refresh Task 13、設計書 8 章、既定 3)。入りきらないタブは最後の行の末尾の「他 N ▾」にまとめる。
    /// 0 は制限なし (全部を折り返し、最大 5 行が見えて 6 行目から縦のスクロールバー)。<see cref="AppSettings.Normalize"/> が 0〜10 に丸める (負は 0)。
    /// </summary>
    public int MaxRows { get; set; } = 3;

    /// <summary>
    /// ペインのタブの間に区切り線を出す (UI 仕様書「ペインのタブ」、Task U-B、既定 true)。true ならタブどうしの横の間隔 9 の中央に幅 1・高さ 14 の線
    /// (選択中・ホバー中のタブの左右、各行の先頭と末尾、「他 N ▾」の手前には出さない)。false なら線を出さず、間隔を 2 に戻す。設定画面で変えるとその場で反映。
    /// </summary>
    public bool Separators { get; set; } = true;

    /// <summary>残す親タブの数の上限 (<see cref="KeptGroups"/>)。</summary>
    public const int KeptGroupsLimit = 12;

    /// <summary>
    /// ペインの表示を残しておく親タブの数 (feedback-2 H02、設計書 2026-11-12-group-view-cache-design.md 4 章、既定 3)。最近使った順に残し、
    /// その間の切り替えは表示を作り直さない。1 にすると、親タブの表示を 1 組だけ使い回す (切り替えの速さとメモリは、開発機の計測で
    /// 残す数を増やす前と同じ程度)。列の使い回し・隠れたときの後始末・消えたペインの表示の作り直しは、1 にしても変わらない (0.2.0 の動きそのものではない)。
    /// <see cref="AppSettings.Normalize"/> が 1〜12 に丸める。
    /// 起動時に 1 回読む (変更は次の起動から反映)。
    /// </summary>
    public int KeptGroups { get; set; } = 3;
}

public sealed class ListSettings
{
    /// <summary>行の高さ (標準)。一覧・フォルダーツリー・左ペインのお気に入りのリストで共通 (ui-refresh 設計 6 章)。</summary>
    public const double NormalRowHeight = 28;

    /// <summary>行の高さ (<see cref="Density"/> = "Compact"、「詰める」)。一覧・ツリー・お気に入りのリストで共通。</summary>
    public const double CompactRowHeight = 24;

    public string Density { get; set; } = "Normal";

    /// <summary>隠し属性の項目と、名前が <c>~$</c> で始まる項目を、一覧とツリーに出す (既定は出さない。JSON のキーは <c>list.showHidden</c>)。</summary>
    public bool ShowHidden { get; set; }

    /// <summary>
    /// 日付付きの新しいフォルダー (<c>list.newDatedFolder</c>) の名前の頭の書式 (.NET の日付書式。既定 <see cref="Paths.DatedFolderName.DefaultFormat"/>。
    /// JSON のキーは <c>list.datedFolderPrefix</c>)。使えない書式は <see cref="Paths.DatedFolderName.Prefix"/> が既定に戻す。
    /// </summary>
    public string DatedFolderPrefix { get; set; } = Paths.DatedFolderName.DefaultFormat;

    /// <summary>
    /// 一覧の何も無い所 (矩形選択が始まる所と同じ決まり。右クリックのメニューの決まりとは、文字の空のセルの扱いが違う) のダブルクリックで、上のフォルダーへ移る
    /// (既定はオフ = 何もしない・行の上なら項目を開く。JSON のキーは <c>list.doubleClickBlankGoesUp</c>)。押す時に読むので反映は要らない。
    /// </summary>
    public bool DoubleClickBlankGoesUp { get; set; }

    /// <summary>
    /// 一覧のクリック方法: ポイントして選択し、シングルクリックで開く (エクスプローラーのフォルダー オプションと同じ。既定はオフ = シングルクリックで選択し、
    /// ダブルクリックで開く。JSON のキーは <c>list.singleClickOpens</c>)。押す時・動かす時に読むので反映は要らない。
    /// </summary>
    public bool SingleClickOpens { get; set; }

    /// <summary>密度の値から行の高さ: "Compact" (前後の空白と大小を無視) なら <see cref="CompactRowHeight"/>、それ以外は <see cref="NormalRowHeight"/>。</summary>
    public static double RowHeightFor(string? density) =>
        string.Equals(density?.Trim(), "Compact", StringComparison.OrdinalIgnoreCase) ? CompactRowHeight : NormalRowHeight;
}

public sealed class TreeSettings
{
    /// <summary>左ペインにフォルダーツリーを出す (<see cref="SideMode"/> の値)。</summary>
    public const string SideModeTree = "Tree";

    /// <summary>左ペインにお気に入りの縦リストを出す (<see cref="SideMode"/> の値、既定)。</summary>
    public const string SideModeFavorites = "Favorites";

    /// <summary>左ペインの幅の既定 (ui-refresh 設計 5.3)。</summary>
    public const int DefaultWidth = 256;

    /// <summary>0.1.x の幅の既定 (版の印が無い settings.json のこの値は <see cref="DefaultWidth"/> に読み替える)。</summary>
    internal const int OldDefaultWidth = 200;

    public bool Visible { get; set; } = true;
    public int Width { get; set; } = DefaultWidth;
    public bool FollowActiveTab { get; set; } = true;

    /// <summary>左ペインの表示 / 非表示を親タブごとに覚える (R07、既定 false)。</summary>
    public bool PerGroupVisible { get; set; }

    /// <summary>
    /// 追従で、ネットワーク ドライブのまだ読んでいないフォルダーも読みながら経路をたどる (Task 6 / F21、既定 true)。
    /// 読むのは根が「接続」と分かっている間だけ。false なら読み済みの範囲だけをたどる (それまでの動き)。
    /// </summary>
    public bool FollowLoadsNetwork { get; set; } = true;

    /// <summary>
    /// 左ペインの中身: "Tree" | "Favorites" (Task 20d、既定 "Favorites" = Tablacus の左ペインのリスト表示と同じ)。
    /// 幅と表示 / 非表示 (Ctrl+B) は両方で共通。"Tree" 以外の値はお気に入りとして扱う (<see cref="ShowsFavorites"/>)。
    /// </summary>
    public string SideMode { get; set; } = SideModeFavorites;

    /// <summary>左ペインがお気に入りのリストか ("Tree" (大小・前後の空白は無視) だけがツリー)。</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ShowsFavorites => !string.Equals(SideMode?.Trim(), SideModeTree, StringComparison.OrdinalIgnoreCase);
}

public sealed class NetworkSettings
{
    public int ProbeTimeoutMs { get; set; } = 2000;
    public int DisconnectedPollSec { get; set; } = 10;
    public int ConnectedPollSec { get; set; } = 60;

    /// <summary>
    /// ネットワーク上のフォルダー (割り当て済みドライブ・UNC) の変更も見張る (Task 5 / F17、既定 true)。見張るのは表示中のタブのフォルダーで、
    /// その根が「接続」と分かっている間だけ。false ならローカルの固定ドライブだけ (それまでの動き)。
    /// </summary>
    public bool WatchRemoteFolders { get; set; } = true;
}

public sealed class FeatureSettings
{
    public bool Tree { get; set; } = true;
    public bool DriveBar { get; set; } = true;
    /// <summary>上部のお気に入りバー。既定 false (お気に入りは左ペインのリストとツールバーの ★ で出す。Task 20d)。</summary>
    public bool FavoritesBar { get; set; }
    public bool StatusBar { get; set; } = true;
    public bool FilterBar { get; set; } = true;
    public bool UndoCloseTab { get; set; } = true;
    /// <summary>ペインごとのアドレス欄も出す (R09。JSON の鍵は paneAddressRows)。既定はオフ (上の行だけを出す)。</summary>
    public bool PaneAddressRows { get; set; }
}

public sealed class PortabilitySettings
{
    public string? SyncFolder { get; set; }
}

public sealed class WindowSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
}
