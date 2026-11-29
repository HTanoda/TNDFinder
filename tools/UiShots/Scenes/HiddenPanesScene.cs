using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// hidden-panes と hidden-panes-menu が共有する道具 (0.2.3 Task 10、J08、設計書 3.5・3.6・3.9)。どちらの場面も自分の窓を画面外にもう 1 つ開く。
/// 作業場 (フォルダーは架空。今回の作業フォルダーの下の <c>hidden-panes</c>):
/// 親タブ 1「非表示の確認_1」= 2 × 2、ペイン A (タブ 3、アクティブは 2 つ目)・B (2)・C (3、先頭はピン留め、アクティブは 3 つ目)・D (2、アクティブは 2 つ目)。合計 10。
/// 親タブ 2「非表示の確認_2」= 2 × 2、ペイン E・F・G・H (各 2)。合計 8。
/// 親タブ 3「非表示の確認_3」= 上下に 2 分割で、読み込んだ時点で非表示のペインを 2 つ持つ (見える I・J、非表示の K (Docs のタブ)・L)。再起動のあとの形。
/// 分割は親タブの右クリックの「分割」と同じ経路 (<see cref="GroupViewModel.LayoutChoices"/> の Command) で変える。
/// タブのドラッグ・マウスの取り込み・メニューやダイアログやツールチップを開くこと・フォーカスは使わない。
/// </summary>
internal static class HiddenPanesChecks
{
    public const string Group1 = "非表示の確認_1";
    public const string Group2 = "非表示の確認_2";

    public static Session? Open(SceneContext context) =>
        Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now));

    public static string Root(SceneContext context) => Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "hidden-panes");

    /// <summary>親タブ 3 の非表示のペイン K のタブのフォルダー (既知フォルダーのドキュメントとして差し込む)。</summary>
    public static string DocsFolder(SceneContext context) => Path.Combine(Root(context), "Docs");

    private static Workspace Workspace(SceneContext context, DateTimeOffset now)
    {
        var root = Root(context);
        string Folder(string name)
        {
            var folder = Path.Combine(root, name);
            if (!Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
                for (var f = 0; f < 2; f++)
                {
                    File.WriteAllBytes(Path.Combine(folder, $"資料_{f + 1:00}.txt"), new byte[64]);
                }
            }
            return folder;
        }
        TabModel Tab(string name, bool pinned = false)
        {
            var path = name == "Docs" ? DocsFolder(context) : Folder(name);
            Directory.CreateDirectory(path);
            return new TabModel
            {
                Id = Guid.NewGuid(),
                IntendedPath = path,
                History = new List<string> { path },
                HistoryIndex = 0,
                LastActivated = now,
                Pinned = pinned,
            };
        }
        PaneModel Pane(int active, params TabModel[] tabs) => new() { Id = Guid.NewGuid(), Tabs = tabs.ToList(), ActiveTabIndex = active };
        var g1 = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Group1,
            Layout = PaneLayout.Default(SplitKind.Grid2x2),
            Panes = new List<PaneModel>
            {
                Pane(1, Tab("A1_見積"), Tab("A2_見積"), Tab("A3_見積")),
                Pane(0, Tab("B1_報告書"), Tab("B2_報告書")),
                Pane(2, Tab("C1_会議資料", pinned: true), Tab("C2_会議資料"), Tab("C3_会議資料")),
                Pane(1, Tab("D1_図面"), Tab("D2_図面")),
            },
        };
        var g2 = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = Group2,
            Layout = PaneLayout.Default(SplitKind.Grid2x2),
            Panes = new List<PaneModel>
            {
                Pane(0, Tab("E1"), Tab("E2")),
                Pane(0, Tab("F1"), Tab("F2")),
                Pane(0, Tab("G1"), Tab("G2")),
                Pane(0, Tab("H1"), Tab("H2")),
            },
        };
        var g3 = new GroupModel
        {
            Id = Guid.NewGuid(),
            Name = "非表示の確認_3",
            Layout = PaneLayout.Default(SplitKind.Rows2),
            Panes = new List<PaneModel> { Pane(0, Tab("I1")), Pane(0, Tab("J1")) },
            HiddenPanes = new List<PaneModel> { Pane(0, Tab("Docs")), Pane(0, Tab("L1")) },
        };
        return new Workspace { Groups = new List<GroupModel> { g1, g2, g3 }, Favorites = new List<Favorite>() };
    }

    /// <summary>
    /// 親タブ <paramref name="group"/> の分割を、右クリックの「分割」の項目の Command で変え、見えるペインの数が <paramref name="panes"/> になって
    /// 見えているタブの一覧が読み終わるまで待つ。
    /// </summary>
    public static bool ChangeSplit(Session session, GroupViewModel group, SplitKind kind, int panes)
    {
        group.LayoutChoices.Single(c => c.Kind == kind).Command.Execute(null);
        var settled = Ui.WaitUntil(() => group.Panes.Count == panes && Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
        return settled;
    }

    /// <summary>ペインの形: ViewModel・ペインの Id・タブの Id の並び・アクティブなタブの Id。</summary>
    public sealed record Shape(PaneViewModel Vm, Guid PaneId, Guid[] TabIds, Guid? ActiveId);

    public static List<Shape> Shapes(IEnumerable<PaneViewModel> panes) =>
        panes.Select(p => new Shape(p, p.Id, p.Tabs.Select(t => t.Id).ToArray(), p.ActiveTab?.Id)).ToList();

    /// <summary>ペインの Id・タブの Id の並び・アクティブなタブが同じか (<paramref name="sameVm"/> なら ViewModel も同じ物)。</summary>
    public static bool SameShapes(IReadOnlyList<Shape> a, IReadOnlyList<Shape> b, bool sameVm) =>
        a.Count == b.Count && a.Zip(b).All(x => x.First.PaneId == x.Second.PaneId && x.First.TabIds.SequenceEqual(x.Second.TabIds)
                                                 && x.First.ActiveId == x.Second.ActiveId && (!sameVm || ReferenceEquals(x.First.Vm, x.Second.Vm)));

    public static string Describe(IReadOnlyList<Shape> shapes) =>
        string.Join(" / ", shapes.Select(s => $"タブ {s.TabIds.Length} 個・アクティブ {Array.IndexOf(s.TabIds, s.ActiveId ?? Guid.Empty) + 1} 番目"));

    /// <summary>
    /// 親タブのタブ (親タブのバーのボタン) の右クリックのメニューの「分割(_S)」(メニューは開かない。ボタンに付いている本物)。
    /// 開いていないメニューは DataContext を受け継がないので、開いたときと同じく、ボタンの DataContext (その親タブ) を入れて束縛を効かせる。
    /// </summary>
    public static MenuItem? SplitMenuOf(Window window, GroupViewModel group)
    {
        var bar = (GroupBar)window.FindName("GroupBarView")!;
        var button = Probe.Descendants<Button>(bar).FirstOrDefault(b => ReferenceEquals(b.DataContext, group) && b.ContextMenu is not null);
        if (button?.ContextMenu is not { } menu)
        {
            return null;
        }
        if (menu.DataContext is null)
        {
            menu.DataContext = button.DataContext;
        }
        Ui.Pump();
        return menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Header, "分割(_S)"));
    }

    /// <summary>メニューの 1 行の説明 (区切り線は「―」、押せない行は「(押せない)」、印は「✓」、下の段は「▸ [..]」)。</summary>
    public static string Describe(CustomMenuItem i) =>
        i.IsSeparator ? "―"
        : i.Children is { } children ? $"{i.Text} ▸ [{string.Join(", ", children.Select(Describe))}]"
        : i.Text + (i.Checked ? " ✓" : "") + (i.Enabled ? "" : " (押せない)");

    /// <summary>WPF のメニューの 1 項目 (ItemsSource の項目) の説明。<see cref="LayoutChoice"/> は束縛の元の値。</summary>
    public static string DescribeWpf(object item) => item switch
    {
        Separator => "―",
        LayoutChoice c => c.Label + (c.IsChecked ? " ✓" : ""),
        MenuItem m => (m.Header as string ?? "").Replace("__", "_", StringComparison.Ordinal) + (m.IsChecked ? " ✓" : "") + (m.IsEnabled ? "" : " (押せない)"),
        _ => item.GetType().Name,
    };

    /// <summary>今回のログ (一時フォルダーの中) のうち、<paramref name="text"/> を含む行の数。</summary>
    public static int LogLines(string text) =>
        Directory.GetFiles(AppPaths.LogDir, "app-*.log")
            .SelectMany(f =>
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(s);
                return r.ReadToEnd().Split('\n');
            })
            .Count(l => l.Contains(text, StringComparison.Ordinal));
}

/// <summary>
/// hidden-panes (0.2.3 Task 10、J08、設計書 3.5・3.6・3.9): 分割を減らして隠れたペインを、ViewModel ごと残し、表示 (PaneView) だけを外すことを主張する。
/// (a) 親タブ 1 を 2 × 2 → 上下に 2 分割: 見えるペイン 2、非表示のペイン 2 (減らす前と同じ ViewModel)、外れた PaneView と一覧の View は GC のあとで死んでいる、
///     ステータスバーは「ペイン 2 つを非表示にしました (タブ 5 個)。分割を戻すと元の位置に出ます」(手で数えた値: C 3 + D 2)。
/// (b) 非表示のペインのタブは一覧を表示しておらず (一覧があるタブも IsActive が false)、見張りの頼み (RequestedFolders) に入っていない。
/// (c) 2 × 2 へ戻す: 4 つとも同じ ViewModel、タブの Id の並びとアクティブなタブが始めと同じ、一覧が読み終わる。
/// (g) 絞り込みを打って 400 ms の保存の前に分割を減らす: 保存は隠れたタブに効き、WARN「古い対象への操作を無視しました」が増えない。
/// (e) 上下に 2 分割にして集める → アクティブなペイン A のタブ 8 個 (3 + 5)、文「タブ 5 個を集めました。分割のメニューから元に戻せます」、
///     戻す → 文「タブ 5 個を元のペインへ戻しました」、2 × 2 へ戻すと形が始めと同じで、タブの ViewModel (と一覧) は集める前と同じ物。
/// (d) 表示していない親タブ 2 で 4 → 2 → 4 (文は「ペイン 2 つ…(タブ 4 個)…」、同じ ViewModel、同じ形)。
/// (f) 親タブを消す確認の文: 非表示なし (親タブ 2、タブ 8) は今の文のまま、非表示あり (親タブ 1 の上下 2、タブ 10 のうち 5) は「(非表示のペインの 5 個を含む)」。
///     確認は差し替え (いいえ) なので消えない。
/// (z) 集めたタブを全部閉じてから戻す: 戻る物が 0 個なら文を出さない (「タブ 0 個…」にしない)。控えは使い切られ、メニューの行が消える。
/// (k) 読み込んだ時点で非表示のペインにあったタブ (親タブ 3 の K) は、既知フォルダーの表が後から入ったときも絵を引き直す (分割を戻すとドキュメントの絵)。
/// </summary>
internal sealed class HiddenPanesScene : IScene
{
    public string Name => "hidden-panes";

    private const string StaleWarn = "古い対象への操作を無視しました";

    public void Run(SceneContext context)
    {
        using var session = HiddenPanesChecks.Open(context);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var status = main.StatusBar;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];
        var g3 = main.Groups[2];
        var ok = true;
        Isolation.Check(g1.Panes.Count == 4 && g1.HiddenPanes.Count == 0 && g3.Panes.Count == 2,
            $"始め: 親タブ 1 は見えるペイン 4・非表示 0、親タブ 3 は見えるペイン 2 ({g1.Panes.Count} / {g1.HiddenPanes.Count} / {g3.Panes.Count})");
        var start = HiddenPanesChecks.Shapes(g1.Panes);
        var startTabs = g1.Panes.Select(p => p.Tabs.ToList()).ToList();

        // (a) 2 × 2 → 上下に 2 分割
        var dead = WeakViewsOf(window, g1.Panes.Skip(2).ToList());
        Isolation.Check(dead.Panes.Count == 2 && Alive(dead.Panes) == 2, $"(a) 減らす前: 隠れる 2 つのペインの PaneView を控えた ({dead.Panes.Count})");
        ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Rows2, 2);
        Isolation.Check(g1.Panes.Count == 2 && g1.HiddenPanes.Count == 2,
            $"(a) 上下に 2 分割: 見えるペイン 2・非表示のペイン 2 ({g1.Panes.Count} / {g1.HiddenPanes.Count})");
        Isolation.Check(SameObjects(g1.HiddenPanes.ToList(), start.Skip(2).Select(s => s.Vm).ToList()) && SameObjects(g1.Panes.ToList(), start.Take(2).Select(s => s.Vm).ToList()),
            "(a) 非表示のペインの ViewModel は減らす前の 3・4 番目と同じ物、見えるペインは 1・2 番目と同じ物");
        Isolation.Check(g1.AllPanes.Count() == 4 && SameObjects(g1.AllPanes.ToList(), start.Select(s => s.Vm).ToList()), "(a) AllPanes は見えるペインのあとに非表示のペイン (4 つ、始めの順)");
        Isolation.Check(status.TransientText == "ペイン 2 つを非表示にしました (タブ 5 個)。分割を戻すと元の位置に出ます",
            $"(a) ステータスバーの知らせ ({status.TransientText})");
        // 「タブ N」は見えるペインのタブだけ (設計書 3.8)。手で数えた値: 親タブ 1 の A 3 + B 2、親タブ 2 の 8、親タブ 3 の I 1 + J 1 = 15
        // (非表示を含めると、親タブ 1 の C 3 + D 2 と親タブ 3 の K 1 + L 1 を足して 22)
        Isolation.Check(status.TabsText == "タブ 15" && status.TabsText != "タブ 22",
            $"(a) ステータスバーの「タブ N」は見えるタブだけ (タブ 15。非表示を含めた 22 ではない: {status.TabsText})");
        var c1 = Count(window);
        Isolation.Check(c1 == (2, 2), $"(a) 隠れた 2 つのペインの PaneView が木から外れる (PaneView {c1.All} 個、見えている {c1.Visible} 個)");
        CollectAll();
        Isolation.Check(Alive(dead.Panes) == 0 && Alive(dead.Lists) == 0,
            $"(a) 外れた PaneView と一覧の View の弱い参照が GC のあとで死んでいる (ViewModel は残っていても。生きている {Alive(dead.Panes)} / {Alive(dead.Lists)}){(Alive(dead.Panes) > 0 ? ": " + DescribeAlive(dead.Panes, window) : "")}");

        // (b) 非表示のペインのタブは読み込み・見張り・アイコンを始めない
        CheckHiddenIdle(main, g1, "(b)");

        // (c) 2 × 2 へ戻す
        ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Grid2x2, 4);
        var back = HiddenPanesChecks.Shapes(g1.Panes);
        Isolation.Check(g1.HiddenPanes.Count == 0 && HiddenPanesChecks.SameShapes(back, start, sameVm: true),
            $"(c) 2 × 2 へ戻す: 4 つとも同じ ViewModel、タブの Id の並びとアクティブなタブが始めと同じ ({HiddenPanesChecks.Describe(back)})");
        var c2 = Count(window);
        Isolation.Check(c2 == (4, 4), $"(c) PaneView 4 個、見えている 4 個 ({c2.All} / {c2.Visible})");

        // (g) 絞り込みの保存 (400 ms 待ち) の前に分割を減らす
        var dTab = g1.Panes[3].ActiveTab!;
        var dList = dTab.List;
        if (Isolation.Check(dList is not null, "(g) ペイン D のアクティブなタブに一覧がある (表示していた)"))
        {
            var warnsBefore = HiddenPanesChecks.LogLines(StaleWarn);
            dList!.FilterText = "資料";
            ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Rows2, 2);
            var saved = Ui.WaitUntil(() => dTab.Model.View?.Filter == "資料", 3_000);
            Isolation.Check(saved && g1.HiddenPanes.Any(p => p.Tabs.Contains(dTab)),
                $"(g) 隠れたタブの絞り込みが、隠れたあとに保存された ({dTab.Model.View?.Filter ?? "null"})");
            Isolation.Check(HiddenPanesChecks.LogLines(StaleWarn) == warnsBefore,
                $"(g) WARN「{StaleWarn}」が増えていない ({warnsBefore} → {HiddenPanesChecks.LogLines(StaleWarn)})");
            ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Grid2x2, 4);
            dList.FilterText = "";
            Ui.WaitUntil(() => string.IsNullOrEmpty(dTab.Model.View?.Filter), 3_000);
        }

        // (e) 集める → 戻す
        ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Rows2, 2);
        var cTabList = g1.HiddenPanes[0].ActiveTab?.List;
        GatherAndUndo(session, g1, start, startTabs, cTabList, ref ok);

        // (d) 表示していない親タブ 2 で 4 → 2 → 4
        var start2 = HiddenPanesChecks.Shapes(g2.Panes);
        var views = Count(window);
        ok &= HiddenPanesChecks.ChangeSplit(session, g2, SplitKind.Rows2, 2);
        Isolation.Check(g2.Panes.Count == 2 && SameObjects(g2.HiddenPanes.ToList(), start2.Skip(2).Select(s => s.Vm).ToList()),
            $"(d) 表示していない親タブ 2 を上下に 2 分割: 見えるペイン 2、非表示のペインは減らす前の 3・4 番目と同じ ViewModel ({g2.Panes.Count} / {g2.HiddenPanes.Count})");
        Isolation.Check(status.TransientText == "ペイン 2 つを非表示にしました (タブ 4 個)。分割を戻すと元の位置に出ます",
            $"(d) ステータスバーの知らせ ({status.TransientText})");
        CheckHiddenIdle(main, g2, "(d)");
        Isolation.Check(Count(window) == views, $"(d) 表示していない親タブなので PaneView の数は変わらない ({Count(window)} / {views})");
        ok &= HiddenPanesChecks.ChangeSplit(session, g2, SplitKind.Grid2x2, 4);
        var back2 = HiddenPanesChecks.Shapes(g2.Panes);
        Isolation.Check(g2.HiddenPanes.Count == 0 && HiddenPanesChecks.SameShapes(back2, start2, sameVm: true),
            $"(d) 2 × 2 へ戻す: 4 つとも同じ ViewModel、同じ形 ({HiddenPanesChecks.Describe(back2)})");

        // (f) 親タブを消す確認の文 (差し替えは「いいえ」)
        g2.RemoveCommand.Execute(null);
        Isolation.Check(HarnessDialogs.Instance.LastRequest?.Message == $"親タブ「{HiddenPanesChecks.Group2}」を削除しますか?\nタブ 8 個は「閉じたタブ」に入ります。",
            $"(f) 非表示なし: 今の文のまま ({HarnessDialogs.Instance.LastRequest?.Message})");
        ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Rows2, 2);
        g1.RemoveCommand.Execute(null);
        Isolation.Check(HarnessDialogs.Instance.LastRequest?.Message == $"親タブ「{HiddenPanesChecks.Group1}」を削除しますか?\nタブ 10 個 (非表示のペインの 5 個を含む) は「閉じたタブ」に入ります。",
            $"(f) 非表示あり: 数に非表示の分を含め、含むことを書く ({HarnessDialogs.Instance.LastRequest?.Message})");
        Isolation.Check(main.Groups.Count == 3, $"(f) 「いいえ」なので親タブは消えない ({main.Groups.Count})");

        // (k) 読み込んだ時点の非表示のタブも、既知フォルダーの表が入ったら絵を引き直す
        CheckKnownFolder(context, session, g3, ref ok);

        // (z) 戻る物が 0 個の「戻す」
        CheckUndoNothing(main, g1);

        Isolation.Check(ok, "どの分割の変更でも、見えているタブの一覧が読み終わった");
        context.Shoot(window);
    }

    /// <summary>非表示のペインのタブ: 一覧は表示しておらず (あっても IsActive が false)、見張りの頼みに入っていない。見えるペインのアクティブなタブは入っている (対照)。</summary>
    private static void CheckHiddenIdle(MainViewModel main, GroupViewModel group, string tag)
    {
        var requested = new HashSet<string>(main.Services!.Watcher.RequestedFolders, StringComparer.OrdinalIgnoreCase);
        var hiddenTabs = group.HiddenPanes.SelectMany(p => p.Tabs).ToList();
        var listed = hiddenTabs.Count(t => t.List is not null);
        Isolation.Check(hiddenTabs.Count > 0 && hiddenTabs.All(t => t.List is null || !t.List.IsActive),
            $"{tag} 非表示のペインのタブ {hiddenTabs.Count} 個は一覧を表示していない (一覧を持つ {listed} 個も止まっている)");
        Isolation.Check(hiddenTabs.All(t => !requested.Contains(PathNormalizer.Normalize(t.IntendedPath, null))),
            $"{tag} 非表示のペインのタブのフォルダーは見張りの頼みに入っていない (頼み {requested.Count} 件)");
        if (ReferenceEquals(main.ActiveGroup, group))
        {
            Isolation.Check(group.Panes.All(p => p.ActiveTab is { } t && requested.Contains(PathNormalizer.Normalize(t.IntendedPath, null))),
                $"{tag} 対照: 見えるペインのアクティブなタブのフォルダーは見張りの頼みに入っている");
        }
    }

    private static void GatherAndUndo(Session session, GroupViewModel g1, List<HiddenPanesChecks.Shape> start, List<List<TabViewModel>> startTabs,
        FileListViewModel? cList, ref bool ok)
    {
        var status = session.Main.StatusBar;
        var activeBefore = g1.Panes[0].ActiveTab;
        g1.GatherHiddenTabs();
        Ui.WaitUntil(() => g1.HiddenPanes.Count == 0, 3_000);
        Isolation.Check(g1.HiddenPanes.Count == 0 && g1.Panes[0].Tabs.Count == 8 && ReferenceEquals(g1.Panes[0].ActiveTab, activeBefore),
            $"(e) 集める: 非表示のペイン 0、アクティブなペイン A のタブ 8 個 (3 + 5)、A のアクティブなタブは同じ ({g1.HiddenPanes.Count} / {g1.Panes[0].Tabs.Count})");
        Isolation.Check(status.TransientText == "タブ 5 個を集めました。分割のメニューから元に戻せます", $"(e) 集めたときの知らせ ({status.TransientText})");
        g1.UndoGather();
        Ui.WaitUntil(() => g1.HiddenPanes.Count == 2, 3_000);
        Isolation.Check(g1.HiddenPanes.Count == 2 && g1.Panes[0].Tabs.Select(t => t.Id).SequenceEqual(start[0].TabIds),
            $"(e) 戻す: 非表示のペイン 2、A のタブは始めの 3 個に戻る ({g1.HiddenPanes.Count} / {g1.Panes[0].Tabs.Count})");
        Isolation.Check(status.TransientText == "タブ 5 個を元のペインへ戻しました", $"(e) 戻したときの知らせ ({status.TransientText})");
        ok &= HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Grid2x2, 4);
        var back = HiddenPanesChecks.Shapes(g1.Panes);
        Isolation.Check(HiddenPanesChecks.SameShapes(back, start, sameVm: false),
            $"(e) 集める → 戻す → 2 × 2: 4 つのペインの Id・タブの Id の並び・アクティブなタブが始めと同じ ({HiddenPanesChecks.Describe(back)})");
        var sameTabs = g1.Panes.Zip(startTabs).All(x => SameObjects(x.First.Tabs.ToList(), x.Second));
        Isolation.Check(sameTabs, "(e) どのペインのタブの ViewModel も、集める前と同じ物 (同じ順)");
        Isolation.Check(cList is not null && ReferenceEquals(g1.Panes[2].ActiveTab?.List, cList),
            "(e) 集める前に表示していたペイン C のアクティブなタブは、一覧 (読み込んだ中身) も同じ物");
    }

    private static void CheckKnownFolder(SceneContext context, Session session, GroupViewModel g3, ref bool ok)
    {
        var main = session.Main;
        var icons = main.Services!.Icons;
        var docs = HiddenPanesChecks.DocsFolder(context);
        var hiddenTab = g3.HiddenPanes.FirstOrDefault()?.Tabs.FirstOrDefault();
        if (!Isolation.Check(hiddenTab is not null && string.Equals(hiddenTab.IntendedPath, docs, StringComparison.OrdinalIgnoreCase),
                "(k) 親タブ 3 の非表示のペイン K に、読み込んだ時点から Docs のタブの ViewModel がある"))
        {
            return;
        }
        var changed = 0;
        void OnChanged() => changed++;
        icons.KnownFoldersChanged += OnChanged;
        try
        {
            var task = icons.Cache.GetKnownFolderAsync(KnownFolderKind.Documents, CancellationToken.None);
            Ui.WaitUntil(() => task.IsCompleted, 10_000);
            var docsPic = task.IsCompletedSuccessfully ? task.Result : null;
            if (!Isolation.Check(docsPic is not null, "(k) ドキュメントの絵が取れた"))
            {
                return;
            }
            icons.SetKnownFolders(new KnownFolderTable(new[] { (KnownFolderKind.Documents, docs) }));
            Ui.WaitUntil(() => changed > 0, 10_000);
            Ui.WaitFor(200);
            ok &= HiddenPanesChecks.ChangeSplit(session, g3, SplitKind.Grid2x2, 4);
            var restored = g3.Panes[2].Tabs.FirstOrDefault();
            Isolation.Check(ReferenceEquals(restored, hiddenTab) && ReferenceEquals(restored!.Icon, docsPic) && restored.ShowIcon,
                $"(k) 分割を戻した K のタブ (同じ ViewModel) はドキュメントの絵で、アイコンを出す (同じ物 {ReferenceEquals(restored, hiddenTab)}、絵 {ReferenceEquals(restored?.Icon, docsPic)})");
        }
        finally
        {
            icons.KnownFoldersChanged -= OnChanged;
            icons.SetKnownFolders(KnownFolderTable.Empty);
        }
    }

    /// <summary>(z) 集めたタブを全部閉じてから戻す。親タブ 1 は上下に 2 分割で、非表示のペイン 2 を持つ状態で呼ぶ。</summary>
    private static void CheckUndoNothing(MainViewModel main, GroupViewModel g1)
    {
        var gathered = g1.HiddenPanes.SelectMany(p => p.Tabs).Select(t => t.Model).ToList();
        g1.GatherHiddenTabs();
        Ui.WaitUntil(() => g1.HiddenPanes.Count == 0, 3_000);
        foreach (var tab in gathered)
        {
            main.Service.CloseTab(tab);
        }
        Ui.Pump();
        var before = main.StatusBar.TransientText;
        Isolation.Check(gathered.Count == 5 && main.Service.CanUndoGather(g1.Model) && g1.BuildHiddenPaneRows().Count == 2,
            $"(z) 集めた 5 個を閉じたあとも控えはあり、メニューに「戻す」の行がある ({gathered.Count}、行 {g1.BuildHiddenPaneRows().Count})");
        g1.UndoGather();
        Ui.Pump();
        var text = main.StatusBar.TransientText;
        Isolation.Check(text == before && text != "タブ 0 個を元のペインへ戻しました",
            $"(z) 戻る物が 0 個なら知らせを出さない (前 {before ?? "なし"}、後 {text ?? "なし"})");
        Isolation.Check(!main.Service.CanUndoGather(g1.Model) && g1.BuildHiddenPaneRows().Count == 0 && main.Toolbar.BuildSplitMenu().Count == 7
                && g1.SplitMenuItems.Count == 12,
            $"(z) 控えは使い切られ、メニューの末尾の行が消える (行 {g1.BuildHiddenPaneRows().Count}、ツールバー {main.Toolbar.BuildSplitMenu().Count}、右クリックの分割 {g1.SplitMenuItems.Count})");
    }
}

/// <summary>
/// hidden-panes-menu (0.2.3 Task 10、J08、設計書 3.6): 分割のメニュー 2 か所 (ツールバーの分割のボタン = <see cref="ToolbarViewModel.BuildSplitMenu"/>、
/// 親タブの右クリックの「分割(_S)」= GroupBar.xaml の束縛) を、非表示なし・あり・集めたあと、の 3 つの形で並べる。メニューは開かない。
/// 主張: 今ある項目 (ツールバーの 7 行、右クリックの 12 行) の見出し・並び・印・数は 0.2.2 と同じ (下の文字の並びは Task 10 の前の HEAD から写した)、
/// 末尾の行だけが増え、2 つのメニューの末尾の行の見出しが同じ、知らせの行は押せない。画像は、開かずに木につながないメニューに同じ行を写して描く。
/// </summary>
internal sealed class HiddenPanesMenuScene : IScene
{
    public string Name => "hidden-panes-menu";

    private static readonly string[] GroupLabels =
    {
        "1 ペイン", "左右に 2 分割", "上下に 2 分割", "2 × 2", "左右に 3 分割", "上下に 3 分割",
        "左 1 + 右 2", "左 2 + 右 1", "上 1 + 下 2", "上 2 + 下 1", "2 行 × 3 列", "3 行 × 2 列",
    };

    public void Run(SceneContext context)
    {
        using var session = HiddenPanesChecks.Open(context);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var g1 = main.Groups[0];
        Check(context, session, g1, "none", "2 × 2", Array.Empty<string>());
        HiddenPanesChecks.ChangeSplit(session, g1, SplitKind.Rows2, 2);
        Check(context, session, g1, "hidden", "上下に 2 分割", new[] { "―", "非表示のペイン: 2 (タブ 5 個) (押せない)", "非表示のタブを現在のペインへ集める" });
        // 本物の「分割(_S)」の「集める」の行 (コンバーターが作った MenuItem) の Click を起こす (メニューは開かない。押したときと同じ Click の処理)
        var gather = HiddenPanesChecks.SplitMenuOf(session.Window, g1)?.Items.OfType<MenuItem>()
            .FirstOrDefault(m => Equals(m.Header, "非表示のタブを現在のペインへ集める"));
        if (Isolation.Check(gather is { IsEnabled: true }, "[hidden] 右クリックの分割の「集める」の行がある (押せる)"))
        {
            gather!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, gather));
        }
        Isolation.Check(Ui.WaitUntil(() => g1.HiddenPanes.Count == 0, 3_000) && g1.Panes[0].Tabs.Count == 8,
            $"[hidden] 「集める」の行の Click で、非表示のタブ 5 個がアクティブなペインへ集まった (非表示 {g1.HiddenPanes.Count}、A のタブ {g1.Panes[0].Tabs.Count})");
        Check(context, session, g1, "gathered", "上下に 2 分割", new[] { "―", "集めたタブを元のペインへ戻す" });
    }

    /// <summary>Task 10 の前の HEAD (683743b) の <see cref="ToolbarViewModel.BuildSplitMenu"/> の 7 行 (<paramref name="current"/> に印)。</summary>
    private static string[] ToolbarHead(string current)
    {
        string C(string label) => label == current ? label + " ✓" : label;
        return new[]
        {
            C("1 ペイン"), C("左右に 2 分割"), C("上下に 2 分割"), C("2 × 2"), "―",
            $"3 分割 ▸ [{C("左右に 3 分割")}, {C("上下に 3 分割")}, {C("左 1 + 右 2")}, {C("左 2 + 右 1")}, {C("上 1 + 下 2")}, {C("上 2 + 下 1")}]",
            $"6 分割 ▸ [{C("2 行 × 3 列")}, {C("3 行 × 2 列")}]",
        };
    }

    private static void Check(SceneContext context, Session session, GroupViewModel group, string shape, string current, string[] tail)
    {
        var main = session.Main;
        // ---- ツールバー ----
        var toolbar = main.Toolbar.BuildSplitMenu();
        var toolbarText = toolbar.Select(HiddenPanesChecks.Describe).ToList();
        var head = ToolbarHead(current);
        Isolation.Check(toolbarText.Count == head.Length + tail.Length && toolbarText.Take(head.Length).SequenceEqual(head),
            $"[{shape}] ツールバーの分割: 今ある 7 行の見出し・並び・印が同じ ({string.Join(" | ", toolbarText.Take(head.Length))})");
        Isolation.Check(toolbarText.Skip(head.Length).SequenceEqual(tail),
            $"[{shape}] ツールバーの分割: 末尾に足す行 ({string.Join(" | ", toolbarText.Skip(head.Length))})");
        var toolbarWpf = toolbar.Skip(head.Length).Select(MenuBuilder.ToMenuItem).Select(HiddenPanesChecks.DescribeWpf).ToList();
        Isolation.Check(toolbarWpf.SequenceEqual(tail), $"[{shape}] ツールバーの分割の WPF のメニュー項目も同じ (押せない行は IsEnabled が false。{string.Join(" | ", toolbarWpf)})");

        // ---- 親タブの右クリック (木にある本物の「分割(_S)」。開かない) ----
        var split = HiddenPanesChecks.SplitMenuOf(session.Window, group);
        if (!Isolation.Check(split is not null && split.DataContext is not null && !split.IsSubmenuOpen,
                $"[{shape}] 親タブの右クリックのメニューの「分割(_S)」が見つかり、束縛が効いていて、開いていない"))
        {
            return;
        }
        var items = split!.Items.Cast<object>().ToList();
        var groupText = items.Select(HiddenPanesChecks.DescribeWpf).ToList();
        var groupHead = GroupLabels.Select(l => l == current ? l + " ✓" : l).ToList();
        Isolation.Check(items.Take(12).All(i => i is LayoutChoice) && groupText.Count == 12 + tail.Length && groupText.Take(12).SequenceEqual(groupHead),
            $"[{shape}] 右クリックの分割: 今ある 12 行の見出し・並び・印が同じ ({string.Join(" | ", groupText.Take(12))})");
        Isolation.Check(groupText.Skip(12).SequenceEqual(tail), $"[{shape}] 右クリックの分割: 末尾に足す行 ({string.Join(" | ", groupText.Skip(12))})");

        // ---- 製品のスタイルの選び分け (GroupBar.xaml の LayoutChoiceStyleSelector) を通した項目 ----
        // 本物の「分割(_S)」が持つセレクターの物そのものを使う (写しのロジックではない)。項目ごとに、木につながない MenuItem に
        // DataContext = 項目 を入れ、セレクターが返すスタイルを当てる (WPF が入れ物を作るときと同じ: 入れ物の DataContext は項目)。
        var selector = split.ItemContainerStyleSelector as LayoutChoiceStyleSelector;
        if (!Isolation.Check(selector is not null && split.ItemContainerStyle is null,
                $"[{shape}] 「分割(_S)」の入れ物のスタイルは製品の LayoutChoiceStyleSelector が選ぶ ({split.ItemContainerStyleSelector?.GetType().Name ?? "null"})"))
        {
            return;
        }
        var styled = new List<MenuItem>();
        var choices = items.Take(12).OfType<LayoutChoice>().ToList();
        foreach (var choice in choices)
        {
            var probe = new MenuItem { DataContext = choice };
            probe.Style = selector!.SelectStyle(choice, probe);
            styled.Add(Init(probe));
        }
        Ui.Pump();
        var styledText = styled.Select(m => (m.Header as string ?? $"<{m.Header?.GetType().Name ?? "null"}>") + (m.IsChecked ? " ✓" : "")).ToList();
        Isolation.Check(styled.All(m => m.Style is not null) && styledText.SequenceEqual(groupHead),
            $"[{shape}] スタイルを通した 12 行: 見出し (Header) と印 (IsChecked) が 0.2.2 の並びと同じ ({string.Join(" | ", styledText)})");
        Isolation.Check(styled.All(m => !m.IsCheckable),
            $"[{shape}] スタイルを通した 12 行: IsCheckable は false (押しても印を自分で切り替えない。0.2.2 のスタイルのまま)");
        Isolation.Check(styled.Zip(choices).All(x => x.First.Command is not null && ReferenceEquals(x.First.Command, x.Second.Command)),
            $"[{shape}] スタイルを通した 12 行: Command はその種類の LayoutChoice.Command (0.2.2 のスタイルが束縛した物) と同じ物");
        var tailItems = items.Skip(12).ToList();
        var tailStyles = tailItems.Select(i => selector!.SelectStyle(i, (DependencyObject)i)).ToList();
        Isolation.Check(tailStyles.All(s => s is null),
            $"[{shape}] 末尾の行 ({tailItems.Count} 個。区切り線・知らせ・操作) にはセレクターがスタイルを返さない (null。自分が入れ物なので、Separator の既定のスタイルと MenuItem の既定のスタイルのまま)");
        if (tailItems.OfType<MenuItem>().FirstOrDefault(m => (m.Header as string ?? "").StartsWith("非表示のペイン: ", StringComparison.Ordinal)) is { } notice)
        {
            Isolation.Check(!notice.IsEnabled, $"[{shape}] 知らせの行は押せない (IsEnabled {notice.IsEnabled})");
        }
        var rows = group.SplitMenuItems.Skip(12).OfType<CustomMenuItem>().Where(r => !r.IsSeparator && r.Enabled).ToList();
        var expectedHandlers = rows.Select(r => r.Text switch
        {
            "非表示のタブを現在のペインへ集める" => nameof(GroupViewModel.GatherHiddenTabs),
            "集めたタブを元のペインへ戻す" => nameof(GroupViewModel.UndoGather),
            _ => "?",
        }).ToList();
        Isolation.Check(rows.Zip(expectedHandlers).All(x => ReferenceEquals(x.First.Invoke.Target, group) && x.First.Invoke.Method.Name == x.Second),
            $"[{shape}] 操作の行の押したときの動きは、この親タブの {string.Join("・", expectedHandlers.DefaultIfEmpty("(行なし)"))} ({string.Join(", ", rows.Select(r => $"{r.Invoke.Method.Name}"))})");

        // 画像: スタイルを通した 12 行と、製品のコンバーターが作る末尾の行 (新しい物) を、木につながない開かないメニューに並べて描く
        var tailFresh = SplitMenuItemsConverter.Build(group.SplitMenuItems).Skip(12);
        context.WriteImage(Render(styled.Cast<object>().Concat(tailFresh)), $"{shape}-group");
        // ツールバーは製品と同じく開くたびに作る項目 (MenuBuilder.ToMenuItem の新しい物) をそのまま並べる
        context.WriteImage(Render(toolbar.Select(MenuBuilder.ToMenuItem)), $"{shape}-toolbar");
    }

    /// <summary>行を並べたメニュー (木につながない。開かない) を描く。</summary>
    private static BitmapSource Render(IEnumerable<object> items)
    {
        var menu = Init(new ContextMenu());
        foreach (var item in items)
        {
            menu.Items.Add(item);
        }
        menu.ApplyTemplate();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var bmp = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(menu.ActualWidth)), Math.Max(1, (int)Math.Ceiling(menu.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(menu);
        return bmp;
    }

    private static T Init<T>(T e) where T : FrameworkElement
    {
        e.BeginInit();
        e.EndInit();
        return e;
    }
}
