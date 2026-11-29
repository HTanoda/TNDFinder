using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Model;

namespace UiShots.Scenes;

/// <summary>
/// group-views-* の場面 (feedback-2 H02、設計書 2026-11-12-group-view-cache-design.md 6 章) が共有する道具。
/// どの場面も自分の窓を画面外にもう 1 つ開く (親タブ 4 つ × 各 4 ペイン、<c>tabs.keptGroups</c> は場面が決める)。
/// 親タブは <see cref="GroupViewModel.ActivateCommand"/> (親タブを押したときと同じ経路) で切り替える。クリック・フォーカス・合成入力は使わない。
/// 主張は「どの <see cref="PaneView"/> の物がどのペインの ViewModel を表示しているか」と、見た目の木で数えた数で行う (SplitGrid の中は覗かない)。
/// </summary>
internal static class GroupViewsChecks
{
    public const int Groups = 4;
    public const int PanesPerGroup = 4;

    /// <summary>親タブ 1 のペイン 1 のフォルダーの架空のファイルの数 (一覧をスクロールできるだけの行)。</summary>
    public const int ScrollFiles = 60;

    /// <summary>
    /// 確認用のフォルダー (場面専用。ハーネスの一時フォルダーの下) を作り、親タブ 4 つ × 各 4 ペインの作業場で窓を開く。
    /// フォルダーの名前は架空 (<c>親タブ1_ペイン1_見積</c> など)。親タブ 1 のペイン 1 だけファイル <see cref="ScrollFiles"/> 個、ほかは 3 個。
    /// </summary>
    public static Session? Open(SceneContext context, int keptGroups, int groups = Groups) =>
        Session.Open(context.Fixture, context.Log, context.Theme, workspace: now => Workspace(context, now, groups),
            configure: s => s.Tabs.KeptGroups = keptGroups);

    /// <summary>同じフォルダーの作業場を新しい Id で作る (<see cref="MainViewModel.ReloadWorkspace"/> に渡す、復元ポイントの代わり)。親タブは <paramref name="groups"/> 個。</summary>
    public static Workspace Workspace(SceneContext context, DateTimeOffset now, int groups = Groups)
    {
        var groupCount = groups;
        var root = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "group-views");
        string[] kinds = { "見積", "報告書", "会議資料", "図面" };
        TabModel Tab(string path) => new()
        {
            Id = Guid.NewGuid(),
            IntendedPath = path,
            History = new List<string> { path },
            HistoryIndex = 0,
            LastActivated = now,
        };
        var models = new List<GroupModel>();
        for (var g = 0; g < groupCount; g++)
        {
            var panes = new List<PaneModel>();
            for (var p = 0; p < PanesPerGroup; p++)
            {
                var folder = Path.Combine(root, $"親タブ{g + 1}_ペイン{p + 1}_{kinds[p]}");
                if (!Directory.Exists(folder))
                {
                    Directory.CreateDirectory(folder);
                    var files = g == 0 && p == 0 ? ScrollFiles : 3;
                    for (var f = 0; f < files; f++)
                    {
                        File.WriteAllBytes(Path.Combine(folder, $"{kinds[p]}_{f + 1:00}.txt"), new byte[64]);
                    }
                }
                panes.Add(new PaneModel { Id = Guid.NewGuid(), Tabs = new List<TabModel> { Tab(folder) } });
            }
            models.Add(new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = $"確認の作業_{g + 1}",
                Layout = PaneLayout.Default(SplitKind.Grid2x2),
                Panes = panes,
            });
        }
        return new Workspace { Groups = models, Favorites = new List<Favorite>() };
    }

    /// <summary>窓の見た目の木にある <see cref="PaneView"/> を全部 (隠れているものも。Popup の中は数えない)。</summary>
    public static List<PaneView> PaneViews(Window window)
    {
        var result = new List<PaneView>();
        var stack = new Stack<DependencyObject>();
        stack.Push(window);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is PaneView pv)
            {
                result.Add(pv);
            }
            var n = VisualTreeHelper.GetChildrenCount(d);
            for (var i = 0; i < n; i++)
            {
                stack.Push(VisualTreeHelper.GetChild(d, i));
            }
        }
        return result;
    }

    /// <summary>ペインの ViewModel を表示している <see cref="PaneView"/> (無ければ null。2 つあれば最初のもの)。</summary>
    public static PaneView? ViewOf(Window window, PaneViewModel pane) => PaneViews(window).FirstOrDefault(v => ReferenceEquals(v.DataContext, pane));

    public static FileListView ListOf(PaneView view) => (FileListView)view.FindName("FileList")!;

    /// <summary>親タブのペインの順に、表示している PaneView (無い位置は null)。</summary>
    public static List<PaneView?> ViewsOf(Window window, GroupViewModel group) => group.Panes.Select(p => ViewOf(window, p)).ToList();

    /// <summary>2 つの並びが位置ごとに同じ物 (参照) か。どちらかに null があれば false。</summary>
    public static bool SameObjects<T>(IReadOnlyList<T?> a, IReadOnlyList<T?> b) where T : class =>
        a.Count == b.Count && a.Zip(b).All(x => x.First is not null && ReferenceEquals(x.First, x.Second));

    /// <summary>PaneView の数 (全部 / 見えているもの)。</summary>
    public static (int All, int Visible) Count(Window window)
    {
        var views = PaneViews(window);
        return (views.Count, views.Count(v => v.IsVisible));
    }

    /// <summary>親タブを押したときと同じ経路で切り替え、見えているタブの一覧が読み終わってディスパッチャーが暇になるまで待つ。</summary>
    public static bool Switch(Session session, GroupViewModel group)
    {
        group.ActivateCommand.Execute(null);
        var settled = Ui.WaitUntil(() => ReferenceEquals(session.Main.ActiveGroup, group) && Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
        return settled;
    }

    /// <summary>ディスパッチャーが暇になるまで待ってから、全部の GC (Collect → 終了処理 → Collect) をする。</summary>
    public static void CollectAll()
    {
        Ui.WaitFor(300);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Ui.Pump();
    }

    /// <summary>
    /// 親タブのペインを表示している PaneView と、その中の一覧の View への弱い参照 (強い参照を呼び出し側のローカルに残さないよう、別のメソッドで作る)。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (List<WeakReference> Panes, List<WeakReference> Lists) WeakViewsOf(Window window, IEnumerable<PaneViewModel> panes)
    {
        var views = panes.Select(p => ViewOf(window, p)).Where(v => v is not null).Select(v => v!).ToList();
        return (views.Select(v => new WeakReference(v)).ToList(), views.Select(v => new WeakReference(ListOf(v))).ToList());
    }

    /// <summary>窓にある PaneView 全部 (隠れているものも) と、その中の一覧の View への弱い参照 (<see cref="WeakViewsOf"/> と同じく別のメソッドで作る)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (List<WeakReference> Panes, List<WeakReference> Lists) WeakAllViews(Window window)
    {
        var views = PaneViews(window);
        return (views.Select(v => new WeakReference(v)).ToList(), views.Select(v => new WeakReference(ListOf(v))).ToList());
    }

    /// <summary>親タブ <paramref name="index"/> (今の並びの位置) のペインの PaneView への弱い参照 (親タブの ViewModel もローカルに残さない)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static (List<WeakReference> Panes, List<WeakReference> Lists) WeakViewsOfGroup(Session session, int index) =>
        WeakViewsOf(session.Window, session.Main.Groups[index].Panes);

    /// <summary>生きている弱い参照の先の説明 (落ちたときの手がかり: 木にあるか、見えているか、DataContext と親)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string DescribeAlive(IEnumerable<WeakReference> refs, Window window)
    {
        var tree = PaneViews(window);
        return string.Join("; ", refs.Select(r => r.Target).OfType<FrameworkElement>().Select(e =>
            $"{e.GetType().Name} 木に{(e is PaneView pv ? (tree.Contains(pv) ? "ある" : "無い") : "-")} 見える {e.IsVisible} DataContext {e.DataContext?.GetType().Name ?? "null"} 親 {VisualTreeHelper.GetParent(e)?.GetType().Name ?? "null"}"));
    }

    /// <summary>弱い参照のうち、まだ生きているものの数。</summary>
    public static int Alive(IEnumerable<WeakReference> refs) => refs.Count(r => r.IsAlive);

    /// <summary>一覧の View のスクロールの器 (ListView の中の ScrollViewer)。</summary>
    public static ScrollViewer? ScrollerOf(FileListView list) => Probe.Descendants<ScrollViewer>(list.ListControl).FirstOrDefault();
}
