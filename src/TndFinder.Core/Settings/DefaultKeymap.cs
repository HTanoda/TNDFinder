namespace TndFinder.Core.Settings;

/// <summary>
/// 既定のキー割当 (設計書 6.15)。ジェスチャは WPF KeyGesture 表記 (Ctrl/Shift/Alt + Key 名) と
/// マウス (XButton1 / XButton2 / Middle) の文字列。Ctrl+T は検索の窓 (タブ。palette.tabs)、Ctrl+Shift+P は検索の窓 (コマンド。palette.commands) に割り当てた。
/// </summary>
internal static class DefaultKeymap
{
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Create()
    {
        var map = CreateBound();
        // 既定のキーをわざと付けないコマンドも空の並びで載せる (キーの設定の画面に「(なし)」の行が出る。0.2.4 K05)
        foreach (var id in CommandIds.NoDefaultKey)
        {
            map.TryAdd(id, Array.Empty<string>());
        }
        return map;
    }

    private static Dictionary<string, IReadOnlyList<string>> CreateBound() =>
        new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.NavEditAddress] = new[] { "Alt+D" },
            [CommandIds.ListFilter] = new[] { "Ctrl+E" },
            [CommandIds.NavUp] = new[] { "Back", "Alt+Up" },
            [CommandIds.NavBack] = new[] { "Alt+Left", "XButton1" },
            [CommandIds.NavForward] = new[] { "Alt+Right", "XButton2" },
            [CommandIds.NavRefresh] = new[] { "F5" },
            [CommandIds.TabReopenClosed] = new[] { "Ctrl+Shift+T" },
            [CommandIds.TabNew] = new[] { "Ctrl+N" },
            [CommandIds.TabClose] = new[] { "Ctrl+W" },
            [CommandIds.TabNext] = new[] { "Ctrl+Tab" },
            [CommandIds.TabPrev] = new[] { "Ctrl+Shift+Tab" },
            [CommandIds.TabPin] = new[] { "Ctrl+Alt+P" },
            [CommandIds.TabLock] = new[] { "Ctrl+Alt+L" },
            [CommandIds.Pane1] = new[] { "Ctrl+D1" },
            [CommandIds.Pane2] = new[] { "Ctrl+D2" },
            [CommandIds.Pane3] = new[] { "Ctrl+D3" },
            [CommandIds.Pane4] = new[] { "Ctrl+D4" },
            [CommandIds.Pane5] = new[] { "Ctrl+D5" },
            [CommandIds.Pane6] = new[] { "Ctrl+D6" },
            [CommandIds.PaneCycle] = new[] { "F6" },
            [CommandIds.GroupNext] = new[] { "Ctrl+PageDown" },
            [CommandIds.GroupPrev] = new[] { "Ctrl+PageUp" },
            [CommandIds.ListRename] = new[] { "F2" },
            [CommandIds.ListNewFolder] = new[] { "Ctrl+Shift+N" },
            [CommandIds.ListNewDatedFolder] = new[] { "Ctrl+Shift+D" },
            [CommandIds.ListCopyPath] = new[] { "Ctrl+Shift+C" },
            [CommandIds.ListCopy] = new[] { "Ctrl+C" },
            [CommandIds.ListCut] = new[] { "Ctrl+X" },
            [CommandIds.ListPaste] = new[] { "Ctrl+V" },
            [CommandIds.ListDelete] = new[] { "Delete" },
            [CommandIds.ListProperties] = new[] { "Alt+Enter" },
            [CommandIds.EditUndo] = new[] { "Ctrl+Z" },
            [CommandIds.ViewToggleTree] = new[] { "Ctrl+B" },
            [CommandIds.ViewSpotlight] = new[] { "Ctrl+Shift+Enter" },
            [CommandIds.AppSettings] = new[] { "Ctrl+OemComma" },
            [CommandIds.ImportExplorerWindows] = new[] { "Ctrl+Alt+I" },
            [CommandIds.AppHelp] = new[] { "F1" },
            [CommandIds.PaletteTabs] = new[] { "Ctrl+T" },
            [CommandIds.PaletteCommands] = new[] { "Ctrl+Shift+P" },
        };
}
