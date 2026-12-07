using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using static UiShots.Scenes.GroupViewsChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// help-menu (ヘルプ メニュー 0.3.4 Task 3、設計書 2026-11-22 の 5.1・5.2・7 章): ツールバーの右端の「?」▾、そのメニュー 2 行、app.help (F1)、「バージョン情報…」。
/// (1) 右端の並び (help → app.settings、設定の右端 = 行の右端 − 8、「?」は幅 32・ツールチップ「ヘルプ」・有効) は共有の窓で読む。
/// (2)〜(4) は自分の窓 (<see cref="SceneContext.OpenSession"/>。登録簿への登録が、ほかの場面に残らない) で: メニューは開かず <see cref="ToolbarViewModel.BuildHelpMenu"/> の並びを読み、
/// 行は Invoke で選ぶ。app.help には数えるだけの口 (<see cref="TndFinder.App.App.RegisterHelpCommand"/>)、OpenAbout にも数えるだけの口を入れる (本物の窓は開かない)。
/// キーは <see cref="KeyBindingService.HandleKey"/> を、フォーカスの持ち主の要素を渡して直接呼ぶ (本物のフォーカス・合成入力は使わない。一覧のフォーカスの依頼は差し込み口で控える)。
/// (5) 説明と、設定画面のキーの一覧の行。(6) 「バージョン情報…」の口の中身 (App と同じ 1 行) を、窓を出さない設定画面の VM に当てる。
/// </summary>
internal sealed class HelpMenuScene : IScene
{
    public string Name => "help-menu";

    public void Run(SceneContext context)
    {
        CheckEnd(context);
        CheckMenuAndKeys(context);
        CheckDescriptions();
        CheckAbout(context);
    }

    /// <summary>(1)</summary>
    private static void CheckEnd(SceneContext context)
    {
        var window = context.Window;
        var root = (FrameworkElement)window.Content;
        var end = (ToolBarView)window.FindName("ToolBarEnd")!;
        var buttons = Descendants<Button>(end).Where(b => b.DataContext is ToolbarItemViewModel).OrderBy(b => Offset(b, root).X).ToList();
        var keys = buttons.Select(b => ((ToolbarItemViewModel)b.DataContext).Key).ToList();
        // 0.4.1 で「?」の左に検索のボタン (palette.tabs) が入った
        if (!Isolation.Check(keys.SequenceEqual(new[] { CommandIds.PaletteTabs, ToolbarViewModel.HelpKey, CommandIds.AppSettings }),
                $"(1) 右端の並びは 3 個で、左から palette.tabs、help、app.settings ({keys.Count} 個: {string.Join(", ", keys)})"))
        {
            return;
        }
        var help = buttons[1];
        var settings = buttons[2];
        var settingsRight = Offset(settings, root).X + settings.ActualWidth;
        Isolation.Check(Math.Abs(settingsRight - (root.ActualWidth - 8)) < 0.01,
            $"(1) 設定のボタンの右端は行の右端から 8 (右端 {settingsRight:0.##} / 行の内側の右端 {root.ActualWidth - 8:0.##})");
        var item = (ToolbarItemViewModel)help.DataContext;
        Isolation.Check(help.ActualWidth is > 31.99 and < 32.01 && help.ToolTip is "ヘルプ" && help.IsEnabled && item.IsEnabled
                && item.Kind == ToolbarItemKind.Menu && !item.HasLabel && item.Glyph == char.ConvertFromUtf32(0xE897),
            $"(1) 「?」のボタン: 幅 32 ({help.ActualWidth:0.##})、ツールチップ「{help.ToolTip}」、有効 ({help.IsEnabled})、メニュー ({item.Kind})、文字なし ({!item.HasLabel})、アイコン U+{char.ConvertToUtf32(item.Glyph, 0):X4}");
        Isolation.Check(Offset(help, root).X + help.ActualWidth <= Offset(settings, root).X,
            $"(1) 「?」は設定の左で、重ならない (「?」の右端 {Offset(help, root).X + help.ActualWidth:0.##}、設定の左端 {Offset(settings, root).X:0.##})");
    }

    /// <summary>(2) (3) (4)</summary>
    private static void CheckMenuAndKeys(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var listRequests = new List<string>();
        foreach (var v in PaneViews(window))
        {
            ListOf(v).FocusRequestOverride = (kind, _) => listRequests.Add(kind);
        }

        // 数えるだけの口 (本物の「使い方」の窓・設定画面は開かない。主張は口の外で)
        var helpRuns = 0;
        var aboutRuns = 0;
        TndFinder.App.App.RegisterHelpCommand(main.Commands, () => helpRuns++);
        var toolbar = main.Toolbar;

        // ---- (2) OpenAbout が null の間は 1 行、口を入れると 2 行 ----
        toolbar.OpenAbout = null;
        var one = toolbar.BuildHelpMenu().Select(i => i.Text).ToList();
        Isolation.Check(one.SequenceEqual(new[] { "使い方…" }), $"(2) OpenAbout が null の間: 「{string.Join("」「", one)}」(期待「使い方…」の 1 行)");
        toolbar.OpenAbout = () => aboutRuns++;
        var menu = toolbar.BuildHelpMenu();
        var two = menu.Select(i => i.Text).ToList();
        Isolation.Check(two.SequenceEqual(new[] { "使い方…", "バージョン情報…" }), $"(2) 口を入れたあと: 「{string.Join("」「", two)}」(期待「使い方…」「バージョン情報…」)");
        var viaBuild = toolbar.BuildMenu(toolbar.Items.FirstOrDefault(i => i.Key == ToolbarViewModel.HelpKey)
            ?? new ToolbarItemViewModel("missing", "", "", ToolbarItemKind.Menu)).Select(i => i.Text).ToList();
        Isolation.Check(viaBuild.Count == 2 && viaBuild.SequenceEqual(two),$"(2) BuildMenu の help の枝も同じ並び (「{string.Join("」「", viaBuild)}」)");

        // ---- (3) 行を選ぶ ----
        menu.FirstOrDefault(i => i.Text == "使い方…")?.Invoke();
        Isolation.Check(helpRuns == 1 && aboutRuns == 0, $"(3) 「使い方…」の行: app.help の口 {helpRuns} 回 (期待 1)、バージョン情報の口 {aboutRuns} 回 (期待 0)");
        menu.FirstOrDefault(i => i.Text == "バージョン情報…")?.Invoke();
        Isolation.Check(helpRuns == 1 && aboutRuns == 1, $"(3) 「バージョン情報…」の行: バージョン情報の口 {aboutRuns} 回 (期待 1)、app.help の口 {helpRuns} 回 (1 のまま)");

        // ---- (4) キーの道: 一覧なら F1 で実行、入力欄なら通さない ----
        var keys = new KeyBindingService(Keymap.Default, main.Commands);
        keys.Attach(window, main);
        var pane = main.ActiveGroup!.Panes[0];
        var listElement = ListOf(ViewOf(window, pane)!).ListControl;
        var onList = keys.HandleKey(Key.F1, ModifierKeys.None, listElement, false);
        Isolation.Check(onList && helpRuns == 2, $"(4) 一覧で F1: 処理済み ({onList})、app.help の口 {helpRuns} 回 (期待 2)");
        // 入力欄は、窓の上の行の絞り込みの欄を名指しで使う (R09。最初に見つかった欄を黙って使わない)
        TextBox? box = AddressRows.TopFilter(window).Box;
        var inBox = box is not null && keys.HandleKey(Key.F1, ModifierKeys.None, box, false);
        Isolation.Check(box is not null && !inBox && helpRuns == 2,
            $"(4) 入力欄 ({box?.Name ?? "無い"}) で F1: 処理済みにしない ({!inBox})、app.help の口 {helpRuns} 回 (2 のまま)");
    }

    /// <summary>(5)</summary>
    private static void CheckDescriptions()
    {
        var text = CommandDescriptions.For(CommandIds.AppHelp);
        Isolation.Check(text == "使い方", $"(5) CommandDescriptions.For(app.help) = 「{text}」(期待「使い方」)");
        var row = KeysItem.BuildRows(Keymap.Default).FirstOrDefault(r => r.CommandId == CommandIds.AppHelp);
        Isolation.Check(row is { GestureText: "F1", Description: "使い方" },
            $"(5) 設定画面のキーの一覧の app.help の行: {(row is null ? "無い" : $"「{row.Description}」/「{row.GestureText}」")} (期待「使い方」/「F1」)");
    }

    /// <summary>(6) App が OpenAbout に入れる口の中身の 1 行 (設定画面の頁を「情報」にする)。窓は出さない</summary>
    private static void CheckAbout(SceneContext context)
    {
        var vm = BackgroundChecks.SettingsViewModel(context, context.Main, context.Window);
        try
        {
            vm.SelectedCategory = vm.Category("情報");
            var first = vm.SelectedCategory?.Items.FirstOrDefault() as InfoItem;
            Isolation.Check(vm.SelectedCategory?.Name == "情報" && first is not null && first.Text.StartsWith("Ver. ", StringComparison.Ordinal),
                $"(6) 選ばれた頁「{vm.SelectedCategory?.Name}」(期待「情報」)、最初の行「{first?.Text}」(「Ver. 」で始まる)");
        }
        finally
        {
            vm.Detach();
        }
    }
}
