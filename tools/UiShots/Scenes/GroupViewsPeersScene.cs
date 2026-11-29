using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using TndFinder.App.Controls;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-peers (feedback-3 Task 2 の修正 S5b): UI オートメーションのピアが作られたあとでも、外した表示 (PaneView) が回収されること。
/// 自分の窓 (親タブ 4 つ × 各 4 ペイン、残す数 3) で、窓のピアから子をたどってピアを作らせる (UI オートメーションのクライアントが窓を見たときと同じ控え。
/// フォーカスも入力も使わない)。そのあと製品と同じ経路で表示を外す: (a) 隠れている親タブを消す (SplitGrid の Release)、(b) 作業場の置き換え。
/// 全部の GC のあとで、外した PaneView と一覧の View の弱い参照が死んでいることを主張する。
/// 修正前のコードは、窓のピアの子の控えが外した PaneView のピアを持ち続けるので、外した表示が全部生き残る (S5 の対照の実験で 4 / 4)。
/// あわせて、どの要素がピアを持っているか (SplitGrid・その祖先・窓) を出し、作り直しにかかった時間を 1 つ出す。
/// </summary>
internal sealed class GroupViewsPeersScene : IScene
{
    public string Name => "group-views-peers";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var window = session.Window;
        var main = session.Main;
        var ok = SwitchTo(session, 1);
        var peers = WalkPeers(window);
        Console.WriteLine($"  info 窓のピアから {peers} 個のピアを作った。{Owners(window)}");

        // (a) 隠れている親タブ 1 を消す
        var hidden = WeakViewsOfGroup(session, 0);
        var refreshesBefore = Grid(window).PeerRefreshes;
        session.Main.Service.RemoveGroup(session.Main.Groups[0].Model);
        Ui.WaitFor(300);
        CollectAll();
        Isolation.Check(hidden.Panes.Count == 4 && Alive(hidden.Panes) == 0 && Alive(hidden.Lists) == 0,
            $"(a) ピアがあるとき、消した親タブの PaneView と一覧の View が GC のあとで死んでいる (生きている {Alive(hidden.Panes)} / {hidden.Panes.Count}、{Alive(hidden.Lists)} / {hidden.Lists.Count})" +
            (Alive(hidden.Panes) > 0 ? ": " + DescribeAlive(hidden.Panes, window) : ""));
        var grid = Grid(window);
        Isolation.Check(grid.PeerRefreshes == refreshesBefore + 1,
            $"(a) 外した 1 回の当てはめにつき、ピアの子の控えの作り直しは 1 回 ({grid.PeerRefreshes - refreshesBefore} 回、{grid.LastPeerRefreshOwner}、{grid.LastPeerRefreshDuration.TotalMilliseconds:0.###} ms)");

        // (b) 作業場の置き換え (復元ポイントと同じ経路): それまでの PaneView が全部外れる
        ok &= SwitchTo(session, 1);
        WalkPeers(window);
        var all = WeakAllViews(window);
        main.ReloadWorkspace(GroupViewsChecks.Workspace(context, DateTimeOffset.UtcNow));
        ok &= Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(300);
        CollectAll();
        Isolation.Check(Alive(all.Panes) == 0 && Alive(all.Lists) == 0,
            $"(b) ピアがあるとき、作業場の置き換えの前の PaneView が全部死んでいる (生きている {Alive(all.Panes)} / {all.Panes.Count}、{Alive(all.Lists)} / {all.Lists.Count})" +
            (Alive(all.Panes) > 0 ? ": " + DescribeAlive(all.Panes, window) : ""));
        Console.WriteLine($"  info 作り直しにかかった時間 (最後の 1 回、ピアあり): {Grid(window).LastPeerRefreshDuration.TotalMilliseconds:0.###} ms");
        Isolation.Check(ok, "どの切り替えでも、見えているタブの一覧が読み終わった");
        Isolation.CheckOffScreen(window, "group-views-peers の終わり");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SwitchTo(Session session, int index) => Switch(session, session.Main.Groups[index]);

    private static SplitGrid Grid(Window window) => (SplitGrid)window.FindName("PaneGrid")!;

    /// <summary>窓のピアから子をたどってピアを作る (作った数)。強い参照を残さない。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int WalkPeers(Window window)
    {
        var count = 0;
        void Walk(AutomationPeer peer, int depth)
        {
            count++;
            if (depth > 60)
            {
                return;
            }
            foreach (var child in peer.GetChildren() ?? new List<AutomationPeer>())
            {
                Walk(child, depth + 1);
            }
        }
        Walk(UIElementAutomationPeer.CreatePeerForElement(window), 0);
        return count;
    }

    /// <summary>SplitGrid から窓までの要素のうち、ピアを持っているもの。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Owners(Window window)
    {
        var names = new List<string>();
        for (DependencyObject? d = Grid(window); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is UIElement e && UIElementAutomationPeer.FromElement(e) is { } p)
            {
                names.Add($"{d.GetType().Name}{(d is FrameworkElement { Name.Length: > 0 } f ? "(" + f.Name + ")" : "")}:{p.GetType().Name}");
            }
        }
        return $"SplitGrid から窓までのピアを持つ要素 [{string.Join(", ", names)}]";
    }
}
