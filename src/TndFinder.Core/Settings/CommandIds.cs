namespace TndFinder.Core.Settings;

/// <summary>キー割当・コマンドパレットなどが参照するコマンド ID。</summary>
public static class CommandIds
{
    public const string NavBack = "nav.back";
    public const string NavForward = "nav.forward";
    public const string NavUp = "nav.up";
    public const string NavRefresh = "nav.refresh";
    public const string NavEditAddress = "nav.editAddress";

    public const string TabNew = "tab.new";
    public const string TabClose = "tab.close";
    public const string TabReopenClosed = "tab.reopenClosed";
    public const string TabNext = "tab.next";
    public const string TabPrev = "tab.prev";
    public const string TabPin = "tab.pin";
    public const string TabLock = "tab.lock";

    public const string Pane1 = "pane.1";
    public const string Pane2 = "pane.2";
    public const string Pane3 = "pane.3";
    public const string Pane4 = "pane.4";
    public const string Pane5 = "pane.5";
    public const string Pane6 = "pane.6";
    public const string PaneCycle = "pane.cycle";
    public const string PaneSwapNext = "pane.swapNext";
    public const string PaneSwapPrev = "pane.swapPrev";

    public const string GroupNext = "group.next";
    public const string GroupPrev = "group.prev";

    public const string ListFilter = "list.filter";
    public const string ListRename = "list.rename";
    public const string ListNewFolder = "list.newFolder";
    public const string ListNewDatedFolder = "list.newDatedFolder";
    public const string ListCopyPath = "list.copyPath";
    public const string ListCopy = "list.copy";
    public const string ListCut = "list.cut";
    public const string ListPaste = "list.paste";
    public const string ListDelete = "list.delete";
    public const string ListProperties = "list.properties";

    /// <summary>元に戻す (0.3.0、設計書 2026-11-18 の 9.1)。既定のキーは Ctrl+Z。一覧かツリーにフォーカスがあるときだけ実行する。</summary>
    public const string EditUndo = "edit.undo";

    /// <summary>一覧のグループ化 (0.2.4 K03)。値ごとに 1 つ。既定のキーは付けない (<see cref="NoDefaultKey"/>)。</summary>
    public const string ListGroupByNone = "list.groupBy.none";
    public const string ListGroupByName = "list.groupBy.name";
    public const string ListGroupByModified = "list.groupBy.modified";
    public const string ListGroupByType = "list.groupBy.type";
    public const string ListGroupBySize = "list.groupBy.size";

    /// <summary>見出しの折りたたみ (0.2.5 設計書 4.3): すべて折りたたむ / すべて展開。既定のキーは付けない (<see cref="NoDefaultKey"/>)。</summary>
    public const string ListGroupsCollapseAll = "list.groups.collapseAll";
    public const string ListGroupsExpandAll = "list.groups.expandAll";

    public const string ViewToggleTree = "view.toggleTree";

    /// <summary>隠しファイルの表示の切り替え (0.2.4 K05)。既定のキーは付けない (<see cref="NoDefaultKey"/>)。</summary>
    public const string ViewToggleHidden = "view.toggleHidden";

    /// <summary>スポットライトの切り替え (0.5.0)。既定のキーは Ctrl+Shift+Enter。</summary>
    public const string ViewSpotlight = "view.spotlight";

    public const string AppSettings = "app.settings";

    /// <summary>使い方の窓を開く (0.3.4)。既定のキーは F1。</summary>
    public const string AppHelp = "app.help";

    /// <summary>検索の窓をタブの探索で開く (0.4.0)。既定のキーは Ctrl+T。</summary>
    public const string PaletteTabs = "palette.tabs";

    /// <summary>検索の窓をコマンドの探索で開く (0.4.0)。既定のキーは Ctrl+Shift+P。</summary>
    public const string PaletteCommands = "palette.commands";
    public const string ImportExplorerWindows = "import.explorerWindows";

    /// <summary>pane.1..pane.6 (index 0..5)。</summary>
    public static string Pane(int number) =>
        number is >= 1 and <= 6 ? "pane." + number : throw new ArgumentOutOfRangeException(nameof(number));

    /// <summary>全コマンド ID (宣言順)。</summary>
    public static IReadOnlyList<string> All { get; } = typeof(CommandIds)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .OrderBy(f => f.MetadataToken)
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToArray();

    /// <summary>
    /// 既定のキーをわざと付けないコマンド (<see cref="DefaultKeymap"/> は空の並びで載せる。キーの設定の画面には行が出て、keymap.json で割り当てられる)。
    /// <c>const</c> ではないので <see cref="All"/> には入らない。
    /// </summary>
    public static IReadOnlySet<string> NoDefaultKey { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        ListGroupByNone, ListGroupByName, ListGroupByModified, ListGroupByType, ListGroupBySize, ListGroupsCollapseAll, ListGroupsExpandAll, ViewToggleHidden,
    };
}
