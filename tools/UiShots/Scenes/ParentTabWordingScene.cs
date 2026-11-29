using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;

namespace UiShots.Scenes;

/// <summary>
/// parent-tab-wording (ヘルプ メニュー 0.3.4 Task 3b、設計書 2026-11-22 の 10 章): 画面の文字を「親タブ」にそろえた面のうち、ほかの場面が見ていない物。
/// 窓・メニュー・確認は開かない: 説明は <see cref="CommandDescriptions.For"/>、「+」はツールチップの値、タブの右クリックは <see cref="TabStrip.BuildTabMenu"/> の並び、
/// 設定は窓を出さない ViewModel、復元は定数、新しい親タブは自分の窓で足すコマンド (足した親タブは消す)、取り込みは架空の window1.xml の下見 (ViewModel の文とログ)。
/// 削除の確認の文は hidden-panes が見る。取り込みの終わりの知らせ・取り込みの件数のログ・はじめの親タブの名前 (App) は、作業場を置き換える・App を作るので見ない。
/// </summary>
internal sealed class ParentTabWordingScene : IScene
{
    public string Name => "parent-tab-wording";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;

        // ---- (1) 説明 (設定画面の「キー」の一覧に出る) ----
        var next = CommandDescriptions.For(CommandIds.GroupNext);
        var prev = CommandDescriptions.For(CommandIds.GroupPrev);
        Isolation.Check(next == "次の親タブ" && prev == "前の親タブ", $"(1) 説明: group.next「{next}」、group.prev「{prev}」(期待「次の親タブ」「前の親タブ」)");

        // ---- (2) 「+」のツールチップ ----
        var groupBar = (GroupBar)window.FindName("GroupBarView")!;
        var add = (FrameworkElement)groupBar.FindName("AddGroupButton")!;
        Isolation.Check(add.ToolTip is "親タブを追加", $"(2) 「+」のツールチップ「{add.ToolTip}」(期待「親タブを追加」)");

        // ---- (3) タブの右クリックの行 (開かずに並びを読む) ----
        var pane = main.ActiveGroup!.Panes[0];
        var headers = TabStrip.BuildTabMenu(pane, pane.Tabs[0]).Items.OfType<MenuItem>().Select(m => m.Header as string ?? "").ToList();
        Isolation.Check(headers.LastOrDefault() == "別の親タブへ移動(_G)", $"(3) タブの右クリックの最後の行「{headers.LastOrDefault()}」(期待「別の親タブへ移動(_G)」)");

        // ---- (4) 設定の切り替えの名前と説明 ----
        var vm = BackgroundChecks.SettingsViewModel(context, main, window);
        try
        {
            var toggle = vm.Category("外観").Items.OfType<ToggleItem>().FirstOrDefault(t => t.Label.Contains("タイトルバーに並べる", StringComparison.Ordinal));
            Isolation.Check(toggle is { Label: "親タブをタイトルバーに並べる" } && toggle.Note is { } note && note.Contains("親タブはその下の行に並びます", StringComparison.Ordinal) && !note.Contains("グループ", StringComparison.Ordinal),
                $"(4) 設定の切り替え「{toggle?.Label}」、説明「{toggle?.Note}」(期待「親タブをタイトルバーに並べる」、説明に「親タブはその下の行に並びます」)");
        }
        finally
        {
            vm.Detach();
        }

        // ---- (5) 復元の確認の文 ----
        Isolation.Check(RestorePointsViewModel.ConfirmText.Contains("(親タブ・タブ・お気に入り)", StringComparison.Ordinal),
            $"(5) 復元の確認の文「{RestorePointsViewModel.ConfirmText}」(期待「(親タブ・タブ・お気に入り)」を含む)");

        CheckNewGroupName(context);
        CheckImportPreview(context);
    }

    /// <summary>(6) 足すコマンドで作る親タブの、はじめの名前。自分の窓で足して、消す</summary>
    private static void CheckNewGroupName(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var before = main.Service.Workspace.Groups.ToList();
        main.AddGroupCommand.Execute(null);
        Ui.WaitFor(200);
        var added = main.Service.Workspace.Groups.Except(before).ToList();
        try
        {
            Isolation.Check(added.Count == 1 && added[0].Name == "新しい親タブ",
                $"(6) 足した親タブ {added.Count} 個 (期待 1)、名前「{string.Join("」「", added.Select(g => g.Name))}」(期待「新しい親タブ」)");
        }
        finally
        {
            foreach (var g in added)
            {
                main.Service.RemoveGroup(g);
            }
            Ui.WaitFor(200);
        }
    }

    /// <summary>(7) 取り込みの下見の文とログ。架空の window1.xml (ペイン 2 つ・親タブ 2 つ) をハーネスの作業フォルダーに置く</summary>
    private static void CheckImportPreview(SceneContext context)
    {
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "parent-tab-wording-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        const string xml =
            "<TablacusExplorer>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"1\" Group=\"1\"><Ctrl Type=\"1\" Path=\"C:\\確認_A\"/></Ctrl>" +
            "<Ctrl Type=\"196608\" Left=\"0\" Top=\"0\" Width=\"100%\" Height=\"100%\" SelectedIndex=\"0\" Visible=\"0\" Group=\"2\"><Ctrl Type=\"1\" Path=\"C:\\確認_B\"/></Ctrl>" +
            "<Group Index=\"1\"><Item Name=\"確認_1\" Color=\"\" Lock=\"0\"/></Group></TablacusExplorer>";
        File.WriteAllText(Path.Combine(dir, "config", "window1.xml"), xml, new UTF8Encoding(false));

        var import = new ImportService(context.Main, null!, null!, null!, () => Keymap.Default, SystemClock.Instance, context.Log, _ => { });
        var wizardVm = new ImportWizardViewModel(import, ImportWizardMode.Manage, Path.GetTempPath()) { TablacusDir = dir };
        const string logText = "Tablacus の取り込みの下見: 親タブ 2、";
        var logBefore = HiddenPanesChecks.LogLines(logText);
        var task = wizardVm.CheckTablacusCommand.ExecuteAsync(null);
        Ui.WaitUntil(() => task.IsCompleted, 10_000);
        Isolation.Check(task.IsCompletedSuccessfully && wizardVm.PreviewText.StartsWith("親タブ 2、ペイン 2、タブ 2、", StringComparison.Ordinal),
            $"(7) 取り込みの下見「{wizardVm.PreviewText}」(期待「親タブ 2、ペイン 2、タブ 2、」で始まる。エラー「{wizardVm.ErrorText}」)");
        Ui.WaitUntil(() => HiddenPanesChecks.LogLines(logText) > logBefore, 5_000);
        Isolation.Check(HiddenPanesChecks.LogLines(logText) == logBefore + 1, $"(7) 下見のログ「{logText}…」が 1 行増えた ({HiddenPanesChecks.LogLines(logText) - logBefore})");
    }
}
