using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;

namespace UiShots.Scenes;

/// <summary>
/// favorites-from-tab (0.2.3 Task 1、J03・J07): タブの右クリックメニューの「お気に入りに追加(_B)」と、「PC」をお気に入りにできること。
/// メニューは木につなげずに作るだけで開かず、項目の Click は <see cref="UIElement.RaiseEvent"/> で起こす。ドロップの可否は製品の判定の関数を直接呼ぶ
/// (本物のドラッグ・クリップボードは使わない)。フォルダーは今回の作業フォルダーの下に作った架空のもの。
/// </summary>
internal sealed class FavoritesFromTabScene : IScene
{
    public string Name => "favorites-from-tab";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        var favorites = main.Favorites;
        var workspaceFavorites = main.Service.Workspace.Favorites;
        if (!Isolation.Check(services is not null, "お気に入りの追加: 窓にサービスがつながっている"))
        {
            return;
        }
        var pane = main.ActiveGroup!.Panes[0];
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "favorites-from-tab-" + context.Theme + (context.HighContrast ? "-hc" : ""), "02_文書");
        Directory.CreateDirectory(dir);
        var baseCount = workspaceFavorites.Count;
        TabModel? dirModel = null;
        TabModel? pcModel = null;
        try
        {
            main.Service.ActivatePane(pane.Model);
            dirModel = main.Service.OpenTab(pane.Model, dir, activate: true);
            pcModel = main.Service.OpenTab(pane.Model, WorkspaceService.PcPath, activate: false);
            Ui.WaitUntil(() => pane.Tabs.Any(t => ReferenceEquals(t.Model, dirModel)) && pane.Tabs.Any(t => ReferenceEquals(t.Model, pcModel)), 5_000);
            var dirTab = pane.Tabs.FirstOrDefault(t => ReferenceEquals(t.Model, dirModel));
            var pcTab = pane.Tabs.FirstOrDefault(t => ReferenceEquals(t.Model, pcModel));
            if (!Isolation.Check(dirTab is not null && pcTab is not null && dirTab.IntendedPath.EndsWith("02_文書", StringComparison.Ordinal) && pcTab.IntendedPath == "PC",
                    $"お気に入りの追加: 架空のフォルダーのタブと「PC」のタブを開いた ({dirTab?.IntendedPath} / {pcTab?.IntendedPath})"))
            {
                return;
            }

            // (a) メニューの並び: 複製、お気に入りに追加、エクスプローラーで開く が隣り合う
            var menu = TabStrip.BuildTabMenu(pane, dirTab!);
            var headers = menu.Items.Cast<object>().Select(i => i is MenuItem m ? m.Header as string ?? "" : "-").ToList();
            var at = headers.IndexOf("複製(_D)");
            Isolation.Check(at >= 0 && headers.Count > at + 2 && headers[at + 1] == "お気に入りに追加(_B)" && headers[at + 2] == "エクスプローラーで開く(_E)",
                $"(a) メニューは「複製」「お気に入りに追加」「エクスプローラーで開く」の順で隣り合う ({string.Join(" | ", headers)})");
            var item = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Header as string == "お気に入りに追加(_B)");
            if (item is null)
            {
                return;
            }

            // (b) 追加: お気に入りが 1 つ増え、文は「お気に入りに追加しました: 」で始まる
            main.StatusBar.ShowTransient("", 0);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var text = main.StatusBar.TransientText ?? "";
            Isolation.Check(workspaceFavorites.Count == baseCount + 1 && text.StartsWith("お気に入りに追加しました: ", StringComparison.Ordinal),
                $"(b) お気に入りが 1 つ増えた ({workspaceFavorites.Count - baseCount})、文「{text}」");

            // (c) もう一度: 数は変わらず、文は「既にお気に入りにあります」
            main.StatusBar.ShowTransient("", 0);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            text = main.StatusBar.TransientText ?? "";
            Isolation.Check(workspaceFavorites.Count == baseCount + 1 && text == "既にお気に入りにあります",
                $"(c) 同じ操作をもう一度: 数は変わらない ({workspaceFavorites.Count - baseCount})、文「{text}」");

            // (d) 「PC」のタブ: Path == "PC" の項目が 1 つ増え、アイコンは PC のアイコンと同じインスタンス
            var pcItem = pcTab!;
            var pcMenu = TabStrip.BuildTabMenu(pane, pcItem);
            var pcAdd = pcMenu.Items.OfType<MenuItem>().First(m => m.Header as string == "お気に入りに追加(_B)");
            main.StatusBar.ShowTransient("", 0);
            pcAdd.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Ui.WaitUntil(() => favorites.Items.Any(i => i.Path == "PC"), 5_000);
            var pcFavorites = workspaceFavorites.Where(f => f.Path == "PC").ToList();
            var pcFav = favorites.Items.FirstOrDefault(i => i.Path == "PC");
            var pcIcon = services!.Icons.TabIcon(WorkspaceService.PcPath);
            Isolation.Check(workspaceFavorites.Count == baseCount + 2 && pcFavorites.Count == 1,
                $"(d) 「PC」のお気に入りが 1 つ増えた (増えた数 {workspaceFavorites.Count - baseCount - 1}、Path が PC の数 {pcFavorites.Count})");
            Isolation.Check(pcFav is not null && ReferenceEquals(pcFav.Icon, pcIcon),
                $"(d) 「PC」のお気に入りのアイコンは IconProvider の PC のアイコンと同じインスタンス ({pcFav?.Icon is not null})");

            // (e) パスが空白のタブ: 増えず、文は「この場所はお気に入りに追加できません」
            var saved = dirTab!.IntendedPath;
            var before = workspaceFavorites.Count;
            main.StatusBar.ShowTransient("", 0);
            bool added;
            try
            {
                dirTab.IntendedPath = "  ";
                added = favorites.AddCurrentFolder(dirTab);
            }
            finally
            {
                dirTab.IntendedPath = saved;
            }
            text = main.StatusBar.TransientText ?? "";
            Isolation.Check(!added && workspaceFavorites.Count == before && text == "この場所はお気に入りに追加できません",
                $"(e) 空白のパスは追加されない (戻り値 {added}、増えた数 {workspaceFavorites.Count - before})、文「{text}」");

            // (f) 「PC」のお気に入りを開く: アクティブなタブの IntendedPath が "PC"
            main.Service.ActivateTab(dirModel);
            Ui.WaitUntil(() => ReferenceEquals(main.ActivePane?.ActiveTab, dirTab), 5_000);
            if (pcFav is not null)
            {
                favorites.Open(pcFav);
            }
            Ui.WaitUntil(() => dirTab.IntendedPath == "PC", 5_000);
            Isolation.Check(ReferenceEquals(main.ActivePane?.ActiveTab, dirTab) && dirTab.IntendedPath == "PC",
                $"(f) 「PC」のお気に入りを開くと、アクティブなタブが「PC」になる ({main.ActivePane?.ActiveTab?.IntendedPath})");

            // (g) 「PC」のお気に入りは切断中として出さない (監視役もドライブの一覧も見ない形で false)
            Isolation.Check(pcFav is not null && !pcFav.IsDown && !FavoritesViewModel.IsDown(services, "PC"),
                $"(g) 「PC」のお気に入りは切断中ではない (IsDown {pcFav?.IsDown})");

            // (h) 「PC」のお気に入りへは落とせない (製品の判定の関数を直接呼ぶ。本物のドラッグはしない)
            var treeNode = main.Tree.FavoritesNode.Children.FirstOrDefault(n => n.ParsingName == "PC");
            var dropFromRule = DropTargetRules.FolderFor("PC", ListingStatus.Live, isRootDown: false, dragSourceFolder: null);
            var dropFromTree = treeNode is null ? "(項目が無い)" : context.Window.TreeDropFolder(treeNode);
            Isolation.Check(dropFromRule is null && dropFromTree is null,
                $"(h) 「PC」のお気に入りは落とせない (規則 {dropFromRule ?? "null"}、ツリーの項目 {dropFromTree ?? "null"})");

            // (i) ツリーのお気に入りの節の中の「PC」: 同じパスで、アイコンも同じインスタンス
            Isolation.Check(treeNode is not null && treeNode.ParsingName == "PC" && pcFav is not null && ReferenceEquals(treeNode.Icon, pcFav.Icon) && ReferenceEquals(treeNode.Icon, pcIcon),
                $"(i) ツリーのお気に入りの節の「PC」はパスもアイコンも同じ ({treeNode?.ParsingName})");
        }
        finally
        {
            foreach (var f in workspaceFavorites.Skip(baseCount).ToList())
            {
                main.Service.RemoveFavorite(f);
            }
            if (dirModel is not null && pane.Model.Tabs.Contains(dirModel))
            {
                main.Service.CloseTab(dirModel);
            }
            if (pcModel is not null && pane.Model.Tabs.Contains(pcModel))
            {
                main.Service.CloseTab(pcModel);
            }
            Ui.WaitFor(200);
            Isolation.Check(workspaceFavorites.Count == baseCount, $"お気に入りは場面の前の数へ戻した ({workspaceFavorites.Count} / {baseCount})");
        }
    }
}
