using System.Runtime.CompilerServices;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-release (feedback-2 H02、設計書 3.2 と 6 章の 3): 表示を残す親タブの数 3 で、表示が外れて回収されることを数で主張する。
/// (a) 隠れている (残している) 親タブを消す → その 4 つの PaneView が見た目の木から消え、控えておいた弱い参照 (PaneView と一覧の View) が
///     全部の GC のあとで死んでいる。
/// (b) 見えている親タブを消す → 同じく死ぬ。前に残していた親タブ (いまアクティブになった) は自分の PaneView のまま。
/// (c) 作業場の置き換え (<see cref="TndFinder.App.ViewModels.MainViewModel.ReloadWorkspace"/>、復元ポイントと同じ経路) → それまでの PaneView が全部死に、
///     今の親タブの 4 つだけがある。
/// 消すのは親タブ・ペインのモデルだけで、ファイルは消さない。弱い参照は別のメソッドで作り、強い参照をこのメソッドのローカルに残さない
/// (親タブの ViewModel も、その都度 Groups の位置で引く。View の比較も NoInlining のメソッドの中だけで行う: このメソッドのローカルに
/// PaneView のリストを置くと、Clear しても (c) で 4 つが生き残った。ハーネス側の参照で、製品の漏れではないことを確かめた)。
/// 修正前のコードで落ちるのは、数の行 ((a)(c) の「8 個」) と、(b)(c) の弱い参照の行 (修正前は表示を外さず、同じ 4 つを次の親タブへつなぎ替えるので生き残る)。
/// 製品の外し方 (列の幅の見張りを外す) が効いていることは、変異の確認 (FileListView の RemoveValueChanged を消すと一覧の View の行が落ちる) で確かめる。
/// </summary>
internal sealed class GroupViewsReleaseScene : IScene
{
    public string Name => "group-views-release";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var ok = true;

        // (a) 親タブ 1 を隠して (2 を表示)、隠れている 1 を消す
        ok &= SwitchTo(session, 1);
        var hidden = WeakViewsOfGroup(session, 0);
        var before = Count(window);
        Isolation.Check(before == (8, 4) && hidden.Panes.Count == 4 && hidden.Lists.Count == 4 && Alive(hidden.Panes) == 4 && Alive(hidden.Lists) == 4,
            $"(a) 消す前: PaneView 8 個 (見えている 4 個)、親タブ 1 の PaneView 4 個と一覧の View 4 個を控えた ({before.All} / {before.Visible}、控え {Alive(hidden.Panes)} / {Alive(hidden.Lists)})");
        RemoveGroupAt(session, 0);
        Ui.WaitFor(300);
        var afterA = Count(window);
        Isolation.Check(afterA == (4, 4), $"(a) 隠れている親タブを消すと、その PaneView が木から消える (PaneView {afterA.All} 個、見えている {afterA.Visible} 個)");
        CollectAll();
        Isolation.Check(Alive(hidden.Panes) == 0, $"(a) 消した親タブの PaneView の弱い参照が GC のあとで死んでいる (生きている {Alive(hidden.Panes)} / 4)");
        Isolation.Check(Alive(hidden.Lists) == 0, $"(a) 消した親タブの一覧の View の弱い参照が GC のあとで死んでいる (生きている {Alive(hidden.Lists)} / 4)");

        // (b) 並びは [2, 3, 4]。3 を表示して (2 は隠れて残る)、見えている 3 を消す → アクティブは 2 (残っている組)
        ok &= SwitchTo(session, 1);
        var kept = WeakViewsOfGroup(session, 0);
        var shown = WeakViewsOfGroup(session, 1);
        Isolation.Check(shown.Panes.Count == 4 && shown.Lists.Count == 4 && Alive(shown.Panes) == 4 && kept.Panes.Count == 4 && kept.Lists.Count == 4 && Alive(kept.Panes) == 4,
            $"(b) 消す前: 見えている親タブの PaneView と一覧の View を 4 個ずつ、残している親タブの PaneView を 4 個控えた (控え {shown.Panes.Count} / {shown.Lists.Count}、{kept.Panes.Count} / {kept.Lists.Count})");
        RemoveGroupAt(session, 1);
        ok &= Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(300);
        var afterB = Count(window);
        Isolation.Check(afterB == (4, 4), $"(b) 見えている親タブを消すと PaneView 4 個、見えている 4 個 ({afterB.All} / {afterB.Visible})");
        Isolation.Check(StillShownBy(session, 0, kept.Panes), "(b) アクティブになった親タブ (残していた組) は自分の PaneView のまま");
        CollectAll();
        Isolation.Check(Alive(shown.Panes) == 0, $"(b) 消した親タブの PaneView の弱い参照が死んでいる (生きている {Alive(shown.Panes)} / 4)");
        Isolation.Check(Alive(shown.Lists) == 0, $"(b) 消した親タブの一覧の View の弱い参照が死んでいる (生きている {Alive(shown.Lists)} / 4)");

        // (c) 並びは [2, 4]。4 を表示して 2 組 (8 個) にしてから、作業場を置き換える
        ok &= SwitchTo(session, 1);
        var all = WeakAllViews(window);
        var beforeC = Count(window);
        Isolation.Check(beforeC == (8, 4) && all.Panes.Count == 8 && all.Lists.Count == 8,$"(c) 置き換える前: PaneView 8 個 (見えている 4 個) ({beforeC.All} / {beforeC.Visible}、控え {all.Panes.Count})");
        main.ReloadWorkspace(GroupViewsChecks.Workspace(context, DateTimeOffset.UtcNow));
        ok &= Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(300);
        var afterC = Count(window);
        var shownNow = ViewsOf(window, main.ActiveGroup!);
        Isolation.Check(afterC == (4, 4) && shownNow.All(v => v is not null && v.IsVisible),
            $"(c) 置き換えのあと、今の親タブの 4 つの PaneView だけがある (PaneView {afterC.All} 個、見えている {afterC.Visible} 個、今の親タブのペインを表示 {shownNow.Count(v => v is not null)} / 4)");
        shownNow.Clear();
        CollectAll();
        Isolation.Check(Alive(all.Panes) == 0, $"(c) 置き換える前の PaneView の弱い参照が全部死んでいる (生きている {Alive(all.Panes)} / 8){(Alive(all.Panes) > 0 ? ": " + DescribeAlive(all.Panes, window) : "")}");
        Isolation.Check(Alive(all.Lists) == 0, $"(c) 置き換える前の一覧の View の弱い参照が全部死んでいる (生きている {Alive(all.Lists)} / 8)");
        Isolation.Check(ok, "どの切り替えでも、見えているタブの一覧が読み終わった");
        // 修正 S5b の守り: ピアが無い窓では、表示を外しても控えの作り直しは何もしない (ピアを作らない)
        var grid = (TndFinder.App.Controls.SplitGrid)window.FindName("PaneGrid")!;
        Isolation.Check(System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(window) is null && grid.PeerRefreshes == 0,
            $"ピアの無い窓: 表示を外しても窓のピアは作られない ({(System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(window) is null ? "無い" : "ある")})、控えの作り直し {grid.PeerRefreshes} 回");
        context.Shoot(session.Window);
    }

    /// <summary>親タブ <paramref name="index"/> のペインを、控えておいた PaneView (弱い参照の先) が位置の順に表示しているか (強い参照をこのメソッドの外に残さない)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool StillShownBy(Session session, int index, List<WeakReference> before) =>
        SameObjects(before.Select(r => r.Target as TndFinder.App.Views.PaneView).ToList(), ViewsOf(session.Window, session.Main.Groups[index]));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SwitchTo(Session session, int index) => Switch(session, session.Main.Groups[index]);

    /// <summary>親タブを消す (モデルの操作だけ。確認の問い合わせもファイルの削除も無い)。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RemoveGroupAt(Session session, int index) => session.Main.Service.RemoveGroup(session.Main.Groups[index].Model);
}
