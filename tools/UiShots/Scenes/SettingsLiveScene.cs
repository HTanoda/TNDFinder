using TndFinder.App.ViewModels;
using TndFinder.Core.Settings;

namespace UiShots.Scenes;

/// <summary>
/// settings-live (0.2.5 Task 1、L06・設定画面のトグル): 設定画面 (窓は出さず ViewModel だけ) について 2 つを確かめる。
/// (1) 「情報」の最初の行 (名前は「TND Finder」) の値は「Ver. 」で始まり、版の数字が続く。
/// (2) 設定画面を開いたまま、設定画面の外の入口 (<see cref="MainViewModel.ToggleShowHidden"/>、ツリーの追従) で値を変えると、
/// 項目の値がその場で新しい値になる。閉じたあと (<see cref="SettingsViewModel.Detach"/>) は購読していない。
/// 設定は finally で元に戻す。
/// </summary>
internal sealed class SettingsLiveScene : IScene
{
    private const string HiddenLabel = "隠しファイルと隠しフォルダーを表示する";
    private const string FollowLabel = "アクティブなタブに追従する";

    public string Name => "settings-live";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var window = context.Window;
        var settings = main.Settings;
        var hiddenBefore = settings.List.ShowHidden;
        var followBefore = settings.Tree.FollowActiveTab;
        var sideBefore = settings.Tree.SideMode;
        var vm = BackgroundChecks.SettingsViewModel(context, main, window);
        try
        {
            // ---- (1) 版の行 ----
            var info = vm.Category("情報").Items.OfType<InfoItem>().First();
            Isolation.Check(info.Label == "TND Finder" && info.Text.StartsWith("Ver. ", StringComparison.Ordinal),
                $"情報の最初の行の値は「Ver. 」で始まる: 「{info.Text}」");
            Isolation.Check(info.Text == "Ver. " + SettingsViewModel.VersionText(), $"版の数字は VersionText のまま: 「{info.Text}」");

            // ---- (1b) 0.7.1: 頁「一覧」は「外観」の次で、一覧の動きの 4 行だけを持ち (0.8.5 で「クリック方法」を足した)、「外観」には残らない ----
            var pages = vm.Categories.Select(c => c.Name).ToList();
            var listLabels = new[] { HiddenLabel, "日付付きの新しいフォルダーの、日付の書式", "一覧の何も無い所のダブルクリックで、上のフォルダーへ移る", "クリック方法" };
            var appearanceLabels = vm.Category("外観").Items.Select(i => i.Label).ToList();
            Isolation.Check(pages.IndexOf("一覧") == pages.IndexOf("外観") + 1
                            && vm.Category("一覧").Items.Select(i => i.Label).SequenceEqual(listLabels)
                            && !appearanceLabels.Intersect(listLabels).Any(),
                $"頁「一覧」は「外観」の次で 4 行 (頁 {string.Join("/", pages)}、「外観」に残った一覧の行 {appearanceLabels.Intersect(listLabels).Count()} 行)");

            // ---- (2) 隠し項目: 設定画面を開いたまま、メニュー・コマンドの道で切り替える ----
            var hidden = vm.Category("一覧").Items.OfType<ToggleItem>().Single(t => t.Label == HiddenLabel);
            Isolation.Check(hidden.Value == settings.List.ShowHidden, $"隠し項目のトグルは、はじめ設定の値 ({settings.List.ShowHidden}) を見せる");
            var expected = !settings.List.ShowHidden;
            main.ToggleShowHidden();
            Ui.WaitFor(200);
            Isolation.Check(settings.List.ShowHidden == expected && hidden.Value == expected,
                $"ToggleShowHidden のあと、設定 ({settings.List.ShowHidden}) とトグル ({hidden.Value}) が新しい値 ({expected}) になる");
            main.ToggleShowHidden();
            Ui.WaitFor(200);
            Isolation.Check(settings.List.ShowHidden == !expected && hidden.Value == !expected,
                $"もう一度切り替えると戻る: 設定 ({settings.List.ShowHidden})、トグル ({hidden.Value})");

            // ---- (3) ツリーの追従: 同じ形の穴 (設定画面の外から変わる) ----
            var follow = vm.Category("ツリー").Items.OfType<ToggleItem>().Single(t => t.Label == FollowLabel);
            var followExpected = !settings.Tree.FollowActiveTab;
            main.Tree.FollowActiveTab = followExpected;
            Isolation.Check(settings.Tree.FollowActiveTab == followExpected && follow.Value == followExpected,
                $"ツリーの追従を外から変えたあと、設定 ({settings.Tree.FollowActiveTab}) とトグル ({follow.Value}) が新しい値 ({followExpected}) になる");

            // ---- (3b) 左ペインの切り替え (MainWindow の入口。保存の頼みを MainViewModel 経由にした) ----
            var side = vm.Category("ツリー").Items.OfType<ChoiceItem>().Single(c => c.Label == "左ペインに出すもの");
            var sideExpected = settings.Tree.SideMode == TreeSettings.SideModeTree ? TreeSettings.SideModeFavorites : TreeSettings.SideModeTree;
            window.SetSideMode(sideExpected);
            Isolation.Check(settings.Tree.SideMode == sideExpected && side.Selected?.Value == sideExpected,
                $"左ペインの切り替えのあと、設定 ({settings.Tree.SideMode}) と選択 ({side.Selected?.Value}) が新しい値 ({sideExpected}) になる");

            // ---- (4) 閉じたあと (Detach) は購読しない ----
            vm.Detach();
            var afterClose = !settings.List.ShowHidden;
            main.ToggleShowHidden();
            Ui.WaitFor(200);
            Isolation.Check(hidden.Value != settings.List.ShowHidden && settings.List.ShowHidden == afterClose,
                $"Detach のあとは、外からの変更でトグルを書き換えない (設定 {settings.List.ShowHidden}、トグル {hidden.Value})");
        }
        finally
        {
            vm.Detach();
            if (settings.List.ShowHidden != hiddenBefore)
            {
                main.ToggleShowHidden();
                Ui.WaitFor(200);
            }
            main.Tree.FollowActiveTab = followBefore;
            if (settings.Tree.SideMode != sideBefore)
            {
                window.SetSideMode(sideBefore);
            }
            Isolation.Check(settings.List.ShowHidden == hiddenBefore && settings.Tree.FollowActiveTab == followBefore
                    && settings.Tree.SideMode == sideBefore,
                "場面の終わり: 隠し項目の表示・ツリーの追従・左ペインの切り替えを元に戻した");
        }
    }
}
