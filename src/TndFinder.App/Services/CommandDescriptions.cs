using TndFinder.Core.Settings;

namespace TndFinder.App.Services;

/// <summary>コマンド ID の画面向けの説明と、ジェスチャ文字列の読みやすい表記 (設定画面のキーの一覧)。</summary>
public static class CommandDescriptions
{
    private static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal)
    {
        [CommandIds.NavBack] = "戻る",
        [CommandIds.NavForward] = "進む",
        [CommandIds.NavUp] = "上のフォルダーへ",
        [CommandIds.NavRefresh] = "最新の情報に更新",
        [CommandIds.NavEditAddress] = "アドレスを編集",
        [CommandIds.TabNew] = "新しいタブ",
        [CommandIds.TabClose] = "タブを閉じる",
        [CommandIds.TabReopenClosed] = "閉じたタブを戻す",
        [CommandIds.TabNext] = "次のタブ",
        [CommandIds.TabPrev] = "前のタブ",
        [CommandIds.TabPin] = "タブのピン留め",
        [CommandIds.TabLock] = "タブのロック",
        [CommandIds.Pane1] = "ペイン 1 へ",
        [CommandIds.Pane2] = "ペイン 2 へ",
        [CommandIds.Pane3] = "ペイン 3 へ",
        [CommandIds.Pane4] = "ペイン 4 へ",
        [CommandIds.Pane5] = "ペイン 5 へ",
        [CommandIds.Pane6] = "ペイン 6 へ",
        [CommandIds.PaneCycle] = "次のペインへ",
        [CommandIds.PaneSwapNext] = "ペインを次の位置と入れ替える",
        [CommandIds.PaneSwapPrev] = "ペインを前の位置と入れ替える",
        [CommandIds.GroupNext] = "次の親タブ",
        [CommandIds.GroupPrev] = "前の親タブ",
        [CommandIds.ListFilter] = "絞り込み",
        [CommandIds.ListRename] = "名前の変更",
        [CommandIds.ListNewFolder] = "新しいフォルダー",
        [CommandIds.ListNewDatedFolder] = "日付付きの新しいフォルダー",
        [CommandIds.ListCopyPath] = "パスのコピー",
        [CommandIds.ListCopy] = "コピー",
        [CommandIds.ListCut] = "切り取り",
        [CommandIds.ListPaste] = "貼り付け",
        [CommandIds.ListDelete] = "削除 (ごみ箱へ)",
        [CommandIds.ListProperties] = "プロパティ",
        [CommandIds.EditUndo] = "元に戻す",
        [CommandIds.ListGroupByNone] = "グループ化: なし",
        [CommandIds.ListGroupByName] = "グループ化: 名前",
        [CommandIds.ListGroupByModified] = "グループ化: 更新日時",
        [CommandIds.ListGroupByType] = "グループ化: 種類",
        [CommandIds.ListGroupBySize] = "グループ化: サイズ",
        [CommandIds.ListGroupsCollapseAll] = "グループをすべて折りたたむ",
        [CommandIds.ListGroupsExpandAll] = "グループをすべて展開",
        [CommandIds.ViewToggleTree] = "ツリーの表示の切り替え",
        [CommandIds.ViewToggleHidden] = "隠しファイルの表示の切り替え",
        [CommandIds.ViewSpotlight] = "スポットライトの切り替え",
        [CommandIds.AppSettings] = "設定",
        [CommandIds.AppHelp] = "使い方",
        [CommandIds.PaletteTabs] = "タブを探す",
        [CommandIds.PaletteCommands] = "コマンドを探す",
        [CommandIds.ImportExplorerWindows] = "エクスプローラーのウィンドウを取り込む",
    };

    /// <summary>説明 (知らない ID はそのまま)。</summary>
    public static string For(string commandId) => Texts.TryGetValue(commandId, out var t) ? t : commandId;

    /// <summary>"Ctrl+OemComma" → "Ctrl+,"、"Ctrl+D1" → "Ctrl+1"、"XButton1" → "マウスの戻るボタン" など。</summary>
    public static string GestureText(string gesture)
    {
        var parts = gesture.Split('+');
        var key = parts[^1];
        parts[^1] = key switch
        {
            "OemComma" => ",",
            "OemPeriod" => ".",
            "OemMinus" => "-",
            "Back" => "Backspace",
            "XButton1" => "マウスの戻るボタン",
            "XButton2" => "マウスの進むボタン",
            "Middle" => "中クリック",
            { Length: 2 } when key[0] == 'D' && char.IsDigit(key[1]) => key[1..],
            _ => key,
        };
        return string.Join("+", parts);
    }
}
