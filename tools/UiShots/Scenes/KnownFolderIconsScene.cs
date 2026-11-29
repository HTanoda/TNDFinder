using System.Windows.Media;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// known-folder-icons (0.2.3 Task 6、J06、設計書 4.3・4.4): 既知フォルダーのアイコンを、タブ・お気に入り・ツリー・一覧の 4 か所で同じ絵にする。
/// 既知フォルダーの表は <see cref="IconProvider.SetKnownFolders"/> で差し込む。場所は今回の作業フォルダーの下に作った架空の <c>Docs</c>・<c>Pics</c>
/// (利用者の本物のドキュメントなどは調べず、開かない)。絵は <c>GetKnownFolderAsync</c> (登録と imageres だけを見る) から取る。
/// 表を差し込む前に 4 か所の行を作って、ふつうのフォルダーの絵であることを確かめ、差し込んだあとに替わることを確かめる (h)。
/// 表示していない親タブのタブも替わる。タブのドラッグ・マウスの取り込み・メニュー・ツールチップ・フォーカスは使わない。出力にパスは書かない。
/// </summary>
internal sealed class KnownFolderIconsScene : IScene
{
    public string Name => "known-folder-icons";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null, "既知フォルダーのアイコン: 窓にサービスがつながっている"))
        {
            return;
        }
        var icons = services!.Icons;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var pane = group1.Panes[0];
        var work = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "known-folder-icons-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        var docs = Path.Combine(work, "Docs");
        var pics = Path.Combine(work, "Pics");
        var other = Path.Combine(work, "Other");
        foreach (var d in new[] { docs, pics, other })
        {
            Directory.CreateDirectory(d);
        }
        var workspaceFavorites = service.Workspace.Favorites;
        var baseFavorites = workspaceFavorites.Count;
        var savedShowIcons = main.Settings.Tabs.ShowIcons;
        var savedFavoritesBar = main.Settings.Features.FavoritesBar;
        // ツリーのお気に入りの節は、この場面が開く。終わりに元の開閉へ戻す (後の場面の行の並びを変えない)
        var savedFavoritesExpanded = main.Tree.FavoritesNode.IsExpanded;
        var opened = new List<(PaneModel Pane, TabModel Tab)>();
        var changed = 0;
        void OnChanged() => changed++;
        icons.KnownFoldersChanged += OnChanged;
        try
        {
            // 始めの状態: 表は空 (ハーネスは利用者の既知フォルダーを読まない)
            if (!Isolation.Check(icons.KnownFolders.Find(docs) is null && icons.KnownFolderIcon(docs) is null,
                    "始め: 既知フォルダーの表は空 (利用者の既知フォルダーを読んでいない)"))
            {
                return;
            }
            main.Settings.Tabs.ShowIcons = false;

            // ---- 差し込む前に 4 か所の行を作る ----
            service.ActivatePane(pane.Model);
            TabModel Open(PaneViewModel p, string path)
            {
                var m = service.OpenTab(p.Model, path, activate: false);
                opened.Add((p.Model, m));
                return m;
            }
            var docsModel = Open(pane, docs);
            var otherModel = Open(pane, other);
            var hiddenModel = Open(group2.Panes[0], docs);
            service.AddFavorite("", docs);
            service.AddFavorite("", other);
            Ui.WaitUntil(() => pane.Tabs.Any(t => ReferenceEquals(t.Model, otherModel)) && group2.Panes[0].Tabs.Any(t => ReferenceEquals(t.Model, hiddenModel))
                               && main.Favorites.Items.Any(i => i.Path == other), 5_000);
            var docsTab = pane.Tabs.First(t => ReferenceEquals(t.Model, docsModel));
            var otherTab = pane.Tabs.First(t => ReferenceEquals(t.Model, otherModel));
            var hiddenTab = group2.Panes[0].Tabs.First(t => ReferenceEquals(t.Model, hiddenModel));
            foreach (var t in main.LivePanes.SelectMany(p => p.Tabs))
            {
                t.RefreshShowIcon();
            }
            var favDocs = main.Favorites.Items.First(i => i.Path == docs);
            var favOther = main.Favorites.Items.First(i => i.Path == other);

            // ツリーと一覧: アクティブなタブを作業フォルダーへ (追従でツリーの行ができ、一覧に Docs・Pics・Other が並ぶ)
            var workNode = FollowTo(context, work);
            if (workNode is null)
            {
                return;
            }
            workNode.IsExpanded = true;
            Ui.WaitUntil(() => workNode.IsLoaded && workNode.Children.Any(c => c.Name == "Other"), 10_000);
            main.Tree.FavoritesNode.IsExpanded = true;
            var list = pane.ActiveTab!.List!;
            Ui.WaitUntil(() => list.Items.Any(i => i.Name == "Other") && Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            TreeNodeViewModel TreeRow(string name) => workNode.Children.First(c => c.Name == name);
            TreeNodeViewModel TreeFavorite(string path) => main.Tree.FavoritesNode.Children.First(c => string.Equals(c.ParsingName, path, StringComparison.OrdinalIgnoreCase));

            var stock = icons.StockFolderIcon;
            var plain = icons.FolderIcon;
            bool IsPlain(ImageSource? i) => ReferenceEquals(i, stock) || ReferenceEquals(i, plain);
            Isolation.Check(IsPlain(docsTab.Icon) && IsPlain(hiddenTab.Icon) && IsPlain(favDocs.Icon) && IsPlain(TreeFavorite(docs).Icon)
                    && IsPlain(TreeRow("Docs").Icon) && IsPlain(Item(list, "Docs").Icon) && IsPlain(Item(list, "Pics").Icon),
                "(h) 差し込む前: Docs のタブ (表示中・別の親タブ)・お気に入り (バー・ツリー)・ツリーの行・一覧の行 (Docs・Pics) はふつうのフォルダーの絵");
            Isolation.Check(!docsTab.ShowIcon && !otherTab.ShowIcon,
                $"(h) 差し込む前: Tabs.ShowIcons がオフなので、Docs・Other のタブはアイコンを出さない ({docsTab.ShowIcon} / {otherTab.ShowIcon})");

            // ---- 表を差し込む (絵は登録と imageres から。フォルダーには触れない) ----
            var docsTask = icons.Cache.GetKnownFolderAsync(KnownFolderKind.Documents, CancellationToken.None);
            var picsTask = icons.Cache.GetKnownFolderAsync(KnownFolderKind.Pictures, CancellationToken.None);
            Ui.WaitUntil(() => docsTask.IsCompleted && picsTask.IsCompleted, 10_000);
            var docsPic = docsTask.IsCompletedSuccessfully ? docsTask.Result : null;
            var picsPic = picsTask.IsCompletedSuccessfully ? picsTask.Result : null;
            if (!Isolation.Check(docsPic is not null && picsPic is not null && !IsPlain(docsPic) && !IsPlain(picsPic),
                    "ドキュメント・ピクチャの絵が取れた (ふつうのフォルダーの絵ではない)"))
            {
                return;
            }
            icons.SetKnownFolders(new KnownFolderTable(new[] { (KnownFolderKind.Documents, docs), (KnownFolderKind.Pictures, pics) }));
            Ui.WaitUntil(() => changed > 0, 10_000);
            Ui.WaitFor(300);
            Isolation.Check(changed == 1, $"SetKnownFolders のあと KnownFoldersChanged が 1 回 ({changed})");

            // (a)〜(d): 4 か所が同じインスタンス (h: 差し込む前からあった行)
            var places = new (string Label, ImageSource? Icon)[]
            {
                ("(a) タブ", docsTab.Icon),
                ("(b) お気に入り", favDocs.Icon),
                ("(b) ツリーのお気に入り", TreeFavorite(docs).Icon),
                ("(c) ツリーの行", TreeRow("Docs").Icon),
                ("(d) 一覧の行", Item(list, "Docs").Icon),
            };
            foreach (var (label, icon) in places)
            {
                Isolation.Check(ReferenceEquals(icon, docsPic), $"{label}: Docs はドキュメントの絵 (同じインスタンス。ふつうのフォルダーの絵なら {IsPlain(icon)})");
            }
            // (e) Pics は Docs と違う絵
            Isolation.Check(ReferenceEquals(Item(list, "Pics").Icon, picsPic) && ReferenceEquals(TreeRow("Pics").Icon, picsPic) && !ReferenceEquals(picsPic, docsPic),
                "(e) Pics (一覧・ツリー) はピクチャの絵で、Docs と違う");
            // (f) 表に無い隣のフォルダーはふつうのフォルダーの絵のまま
            Isolation.Check(IsPlain(otherTab.Icon) && IsPlain(favOther.Icon) && IsPlain(TreeFavorite(other).Icon) && IsPlain(TreeRow("Other").Icon) && IsPlain(Item(list, "Other").Icon),
                "(f) 表に無い Other は、タブ・お気に入り・ツリーの行・一覧の行ともふつうのフォルダーの絵");
            // (g) ShowIcons がオフでも、既知フォルダーのタブはアイコンを出す
            Isolation.Check(docsTab.ShowIcon && !otherTab.ShowIcon,
                $"(g) Tabs.ShowIcons がオフでも Docs のタブはアイコンを出す (Docs {docsTab.ShowIcon}、Other {otherTab.ShowIcon})");

            // 差し込んだあとに作る行も同じ絵 (作るときの経路)
            var picsModel = Open(pane, pics);
            Ui.WaitUntil(() => pane.Tabs.Any(t => ReferenceEquals(t.Model, picsModel)), 5_000);
            var picsTab = pane.Tabs.First(t => ReferenceEquals(t.Model, picsModel));
            Isolation.Check(ReferenceEquals(picsTab.Icon, picsPic), "差し込んだあとに開いた Pics のタブは、すぐにピクチャの絵");

            // 画像: お気に入りバーを出し、ツリーは作業フォルダーの行と子 (Docs・Other・Pics) が見える位置へ
            main.Settings.Features.FavoritesBar = true;
            context.Window.ApplyBarSettings();
            ScrollTopTo(context, Math.Max(0, main.Tree.Rows.IndexOf(workNode) - 6), 0);
            Ui.Pump();
            Ui.WaitFor(300);
            context.Shoot();
            context.Window.SetSideMode("Favorites");
            Ui.Pump();
            Ui.WaitFor(200);
            context.Shoot("favorites");

            // 表示していない親タブのタブ: 切り替えたあとも、差し込んだときに替えた絵
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => ReferenceEquals(main.ActiveGroup, group2), 5_000);
            Ui.WaitFor(300);
            Isolation.Check(ReferenceEquals(hiddenTab.Icon, docsPic),
                "表示していなかった親タブの Docs のタブも、差し込んだあとはドキュメントの絵 (切り替えたあとに確かめた)");
        }
        finally
        {
            icons.KnownFoldersChanged -= OnChanged;
            if (!ReferenceEquals(main.ActiveGroup, group1))
            {
                service.ActivateGroup(group1.Model);
                Ui.WaitUntil(() => ReferenceEquals(main.ActiveGroup, group1), 5_000);
            }
            icons.SetKnownFolders(KnownFolderTable.Empty);
            foreach (var f in workspaceFavorites.Skip(baseFavorites).ToList())
            {
                service.RemoveFavorite(f);
            }
            foreach (var (p, t) in opened)
            {
                if (p.Tabs.Contains(t))
                {
                    service.CloseTab(t);
                }
            }
            main.Settings.Tabs.ShowIcons = savedShowIcons;
            main.Settings.Features.FavoritesBar = savedFavoritesBar;
            main.Tree.FavoritesNode.IsExpanded = savedFavoritesExpanded;
            context.Window.ApplyBarSettings();
            foreach (var t in main.LivePanes.SelectMany(p => p.Tabs))
            {
                t.RefreshShowIcon();
            }
            Restore(context);
            Isolation.Check(workspaceFavorites.Count == baseFavorites && icons.KnownFolders.Find(docs) is null,
                $"終わり: お気に入りを戻し ({workspaceFavorites.Count} / {baseFavorites})、既知フォルダーの表を空に戻した");
        }
    }
}
