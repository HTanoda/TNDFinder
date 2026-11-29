using System.Runtime.CompilerServices;
using TndFinder.App.ViewModels;
using TndFinder.Core.Layout;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-panes (feedback-2 H02、設計書 3.2 の「ペインを閉じる・分割を減らす」の行): 表示を残す親タブの数 3 で、親タブの分割を減らすと
/// 消えたペインの表示が外れて回収され、残ったペインの表示はそのまま使われることを数で主張する。分割は親タブの右クリックの「分割」と同じ経路
/// (<see cref="GroupViewModel.LayoutChoices"/> の Command → <see cref="GroupViewModel.ChangeLayout"/> → WorkspaceService.ChangeLayout) で変える。
/// (a) 見えている親タブ 1 を 4 ペイン (2 × 2) → 2 ペイン (左右に 2 分割) → 4 ペインにする。
/// (b) 隠れている (残している) 親タブ 1 を同じく 4 → 2 → 4 にする (親タブのタブの右クリックのメニューは隠れた親タブにも出る: GroupBar.xaml の「分割(_S)」)。
/// 減らしたとき: 消えた 2 つのペインの PaneView が木から消え、その PaneView と一覧の View の弱い参照が全部の GC のあとで死んでいる。
/// 残った 2 つの PaneView は減らす前と同じ物で、同じペインの ViewModel を表示している。増やしたとき: PaneView 4 個、残った 2 つは同じ物のまま。
/// 弱い参照は NoInlining のメソッドで作り、View の比較も NoInlining のメソッドの中だけで行う (このメソッドのローカルに View を置かない)。
/// 修正前のコード (表示を 1 組だけ持ち位置ごとにつなぎ替える SplitGrid) で落ちるのは (b) の数の行だけ: 隠れた組を持たないので、
/// 親タブ 2 を表示している間の PaneView は 8 個ではなく 4 個 (減らしても 6 個にならない)。(a) と、(b) の戻った後の行は修正前でも通る
/// (位置ごとのつなぎ替えでも、末尾の 2 つを外し先頭の 2 つを使い回す)。これらは今の動きの見張り。変異の確認 (2026-11-12):
/// SplitGrid で計画の外す表示を外さないと、(b) の数の行と弱い参照の 2 行が落ちる。(a) の行は落ちない (見えている親タブの分割の変更では
/// SyncItems が続けて呼ばれ、次の呼び出しの Recover が、どの組にも無い表示を外す)。Recover の外すも止めると (a) の数の行と弱い参照の行も落ちる。
/// </summary>
internal sealed class GroupViewsPanesScene : IScene
{
    public string Name => "group-views-panes";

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

        // (a) 見えている親タブ 1 の分割を減らす
        var survivorsA = main.Groups[0].Panes.Take(2).ToList();
        var hiddenA = main.Groups[0].Panes.Skip(2).ToList();
        var a = WeakViewsOfGroup(session, 0);
        var c0 = Count(window);
        Isolation.Check(c0 == (4, 4) && a.Panes.Count == 4 && a.Lists.Count == 4 && Alive(a.Panes) == 4,
            $"(a) 減らす前: PaneView 4 個 (見えている 4 個)、親タブ 1 の PaneView と一覧の View を 4 個ずつ控えた ({c0.All} / {c0.Visible}、控え {a.Panes.Count} / {a.Lists.Count})");
        ok &= ChangeSplit(session, 0, SplitKind.Cols2, 2);
        var c1 = Count(window);
        Isolation.Check(c1 == (2, 2), $"(a) 4 → 2 ペイン: 消えた 2 つのペインの PaneView が木から消える (PaneView {c1.All} 個、見えている {c1.Visible} 個)");
        Isolation.Check(SameObjects(main.Groups[0].HiddenPanes.ToList(), hiddenA),
            $"(a) 4 → 2 ペイン: 隠れた 2 つのペインは、減らす前の 3・4 番目と同じ ViewModel のまま非表示のペインに残る ({main.Groups[0].HiddenPanes.Count} 個。0.2.3 J08)");
        Isolation.Check(SameSurvivors(session, 0, a.Panes, survivorsA),
            $"(a) 4 → 2 ペイン: 残った 2 つの PaneView は減らす前と同じ物で、同じペインの ViewModel を表示している ({DescribeSurvivors(session, 0, a.Panes, survivorsA)})");
        CollectAll();
        var deadA = Removed(a);
        Isolation.Check(Alive(deadA.Panes) == 0, $"(a) 消えた 2 つのペインの PaneView の弱い参照が GC のあとで死んでいる (生きている {Alive(deadA.Panes)} / 2){(Alive(deadA.Panes) > 0 ? ": " + DescribeAlive(deadA.Panes, window) : "")}");
        Isolation.Check(Alive(deadA.Lists) == 0, $"(a) 消えた 2 つのペインの一覧の View の弱い参照が GC のあとで死んでいる (生きている {Alive(deadA.Lists)} / 2)");
        ok &= ChangeSplit(session, 0, SplitKind.Grid2x2, 4);
        var c2 = Count(window);
        Isolation.Check(c2 == (4, 4), $"(a) 2 → 4 ペイン: PaneView 4 個、見えている 4 個 ({c2.All} / {c2.Visible})");
        Isolation.Check(SameSurvivors(session, 0, a.Panes, survivorsA),
            $"(a) 2 → 4 ペイン: 残った 2 つの PaneView は同じ物のまま ({DescribeSurvivors(session, 0, a.Panes, survivorsA)})");
        Isolation.Check(SameObjects(main.Groups[0].Panes.ToList(), survivorsA.Concat(hiddenA).ToList()) && main.Groups[0].HiddenPanes.Count == 0,
            "(a) 2 → 4 ペイン: 3・4 番目は隠れる前と同じペインの ViewModel が戻る (非表示のペインは 0。0.2.3 J08)");

        // (b) 親タブ 2 を表示して、隠れている (残している) 親タブ 1 の分割を減らす
        ok &= SwitchTo(session, 1);
        var survivorsB = main.Groups[0].Panes.Take(2).ToList();
        var hiddenB = main.Groups[0].Panes.Skip(2).ToList();
        var b = WeakViewsOfGroup(session, 0);
        var c3 = Count(window);
        Isolation.Check(c3 == (8, 4) && b.Panes.Count == 4 && b.Lists.Count == 4 && Alive(b.Panes) == 4,
            $"(b) 減らす前: PaneView 8 個 (見えている 4 個)、隠れている親タブ 1 の PaneView と一覧の View を 4 個ずつ控えた ({c3.All} / {c3.Visible}、控え {b.Panes.Count} / {b.Lists.Count})");
        ok &= ChangeSplit(session, 0, SplitKind.Cols2, 2);
        var c4 = Count(window);
        Isolation.Check(c4 == (6, 4), $"(b) 隠れている親タブ 1 を 4 → 2 ペイン: 消えた 2 つのペインの PaneView が木から消える (PaneView {c4.All} 個、見えている {c4.Visible} 個)");
        Isolation.Check(SameObjects(main.Groups[0].HiddenPanes.ToList(), hiddenB),
            $"(b) 隠れている親タブ 1 を 4 → 2 ペイン: 隠れた 2 つのペインは同じ ViewModel のまま非表示のペインに残る ({main.Groups[0].HiddenPanes.Count} 個。0.2.3 J08)");
        CollectAll();
        var deadB = Removed(b);
        Isolation.Check(Alive(deadB.Panes) == 0, $"(b) 消えた 2 つのペインの PaneView の弱い参照が GC のあとで死んでいる (生きている {Alive(deadB.Panes)} / 2){(Alive(deadB.Panes) > 0 ? ": " + DescribeAlive(deadB.Panes, window) : "")}");
        Isolation.Check(Alive(deadB.Lists) == 0, $"(b) 消えた 2 つのペインの一覧の View の弱い参照が GC のあとで死んでいる (生きている {Alive(deadB.Lists)} / 2)");
        ok &= SwitchTo(session, 0);
        var c5 = Count(window);
        Isolation.Check(c5 == (6, 2), $"(b) 親タブ 1 へ戻る: PaneView 6 個、見えている 2 個 ({c5.All} / {c5.Visible})");
        Isolation.Check(SameSurvivors(session, 0, b.Panes, survivorsB),
            $"(b) 親タブ 1 へ戻る: 残った 2 つの PaneView は隠す前と同じ物で、同じペインの ViewModel を表示している ({DescribeSurvivors(session, 0, b.Panes, survivorsB)})");

        // (b) 続き: もう一度隠して 2 → 4 ペインにしてから戻る
        ok &= SwitchTo(session, 1);
        ok &= ChangeSplit(session, 0, SplitKind.Grid2x2, 4);
        var c6 = Count(window);
        Isolation.Check(c6 == (6, 4), $"(b) 隠れている親タブ 1 を 2 → 4 ペイン: 表示はまだ作らない (PaneView {c6.All} 個、見えている {c6.Visible} 個)");
        ok &= SwitchTo(session, 0);
        var c7 = Count(window);
        Isolation.Check(c7 == (8, 4), $"(b) 親タブ 1 へ戻る: PaneView 8 個、見えている 4 個 ({c7.All} / {c7.Visible})");
        Isolation.Check(SameSurvivors(session, 0, b.Panes, survivorsB),
            $"(b) 2 → 4 ペインの後に戻る: 残った 2 つの PaneView は同じ物のまま ({DescribeSurvivors(session, 0, b.Panes, survivorsB)})");
        Isolation.Check(SameObjects(main.Groups[0].Panes.ToList(), survivorsB.Concat(hiddenB).ToList()),
            "(b) 2 → 4 ペインの後に戻る: 3・4 番目は隠れる前と同じペインの ViewModel (0.2.3 J08)");
        Isolation.Check(ok, "どの切り替え・分割の変更でも、見えているタブの一覧が読み終わった");
        context.Shoot(session.Window);
    }

    /// <summary>
    /// 親タブ <paramref name="index"/> の分割を、右クリックの「分割」の項目の Command で変え、ペインの数が <paramref name="panes"/> になって
    /// 見えているタブの一覧が読み終わるまで待つ。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool ChangeSplit(Session session, int index, SplitKind kind, int panes)
    {
        var group = session.Main.Groups[index];
        group.LayoutChoices.Single(c => c.Kind == kind).Command.Execute(null);
        var settled = Ui.WaitUntil(() => group.Panes.Count == panes && Session.VisibleTabsSettled(session.Main), 10_000);
        Ui.WaitFor(300);
        return settled;
    }

    /// <summary>
    /// 親タブ <paramref name="index"/> の先頭の 2 つのペインが、控えておいた ViewModel (<paramref name="survivors"/>) のままで、
    /// それを控えておいた PaneView (<paramref name="before"/> の先頭の 2 つ) が表示しているか。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SameSurvivors(Session session, int index, List<WeakReference> before, List<PaneViewModel> survivors)
    {
        var panes = session.Main.Groups[index].Panes;
        if (panes.Count < survivors.Count)
        {
            return false;
        }
        for (var i = 0; i < survivors.Count; i++)
        {
            if (!ReferenceEquals(panes[i], survivors[i]))
            {
                return false;
            }
            var view = ViewOf(session.Window, panes[i]);
            if (view is null || !ReferenceEquals(view, before[i].Target) || !ReferenceEquals(view.DataContext, survivors[i]))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>落ちたときの手がかり: 位置ごとに、ViewModel が同じか・控えた PaneView と同じ物か。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string DescribeSurvivors(Session session, int index, List<WeakReference> before, List<PaneViewModel> survivors)
    {
        var panes = session.Main.Groups[index].Panes;
        return string.Join("、", survivors.Select((vm, i) =>
        {
            var sameVm = i < panes.Count && ReferenceEquals(panes[i], vm);
            var view = i < panes.Count ? ViewOf(session.Window, panes[i]) : null;
            return $"位置 {i + 1}: ViewModel {(sameVm ? "同じ" : "違う")}、PaneView {(view is not null && ReferenceEquals(view, before[i].Target) ? "同じ物" : "違う")}";
        }));
    }

    /// <summary>控えた 4 つのうち、消えた 2 つのペイン (位置 3 と 4) の弱い参照。</summary>
    private static (List<WeakReference> Panes, List<WeakReference> Lists) Removed((List<WeakReference> Panes, List<WeakReference> Lists) all) =>
        (all.Panes.Skip(2).ToList(), all.Lists.Skip(2).ToList());

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SwitchTo(Session session, int index) => Switch(session, session.Main.Groups[index]);
}
