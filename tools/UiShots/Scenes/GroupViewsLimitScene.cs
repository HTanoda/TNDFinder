using TndFinder.App.Views;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-limit (feedback-2 H02、設計書 6 章の 2): 表示を残す親タブの数 3 で、親タブ 1 → 2 → 3 → 4 → 2 → 3 → 1 と切り替える。数で主張する:
/// PaneView は 3 組 (12 個) で止まる。親タブ 4 は、いちばん長く見せていない親タブ 1 の 4 つの PaneView で表示される (つなぎ替え)。
/// 2 と 3 へは、それぞれ自分の PaneView のまま戻る。最後の 1 は、その時点でいちばん長く見せていない組 = 親タブ 4 の組
/// (もとは親タブ 1 の PaneView) のつなぎ替えで表示される。どれも「どの PaneView の物がどのペインの ViewModel を表示しているか」で主張する。
/// 修正前のコード (全部の親タブが同じ 4 つの物を使い回す) で落ちるのは、数 (12 個) の行と「戻る前: 隠れたまま自分のペインを表示している」の行。
/// 「同じ物」の行は修正前でも通る (使い回しの結果も同じ物になる) ので、修正後の動きを固定する見張り。
/// </summary>
internal sealed class GroupViewsLimitScene : IScene
{
    public string Name => "group-views-limit";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g = main.Groups.ToList();

        // 親タブごとの、最初に表示したときの PaneView (ペインの順)
        var first = new List<PaneView?>[Groups];
        first[0] = ViewsOf(window, g[0]);
        var ok = true;
        for (var i = 1; i < 3; i++)
        {
            ok &= Switch(session, g[i]);
            first[i] = ViewsOf(window, g[i]);
            var c = Count(window);
            Isolation.Check(c == (4 * (i + 1), 4), $"親タブ {i + 1} を初めて表示: PaneView {4 * (i + 1)} 個、見えている 4 個 ({c.All} 個、見えている {c.Visible} 個)");
        }

        ok &= Switch(session, g[3]);
        first[3] = ViewsOf(window, g[3]);
        var c4 = Count(window);
        Isolation.Check(c4 == (12, 4), $"親タブ 4 (上限を超える 4 組目): PaneView は 12 個で止まる、見えている 4 個 ({c4.All} 個、見えている {c4.Visible} 個)");
        Isolation.Check(SameObjects(first[0], first[3]),
            $"親タブ 4 は、いちばん長く見せていない親タブ 1 の 4 つの PaneView で表示される (同じ物 {Same(first[0], first[3])} / 4)");

        foreach (var i in new[] { 1, 2 })
        {
            // 戻る前: 親タブ i+1 の PaneView の物は、隠れている間も自分のペインを表示したまま (修正前は全部の親タブが同じ 4 つの物を使い回すので落ちる)
            var held = first[i].Zip(g[i].Panes).Count(x => x.First is { } v && ReferenceEquals(v.DataContext, x.Second) && !v.IsVisible);
            Isolation.Check(held == 4, $"親タブ {i + 1} へ戻る前: その 4 つの PaneView は隠れたまま自分のペインを表示している (そのままの物 {held} / 4)");
            ok &= Switch(session, g[i]);
            var now = ViewsOf(window, g[i]);
            var c = Count(window);
            Isolation.Check(SameObjects(first[i], now), $"親タブ {i + 1} へ戻る: 自分の PaneView のまま (同じ物 {Same(first[i], now)} / 4)");
            Isolation.Check(c == (12, 4), $"親タブ {i + 1} へ戻ったあとも PaneView 12 個、見えている 4 個 ({c.All} 個、見えている {c.Visible} 個)");
        }

        // 見せた順は 3, 2, 4 (いちばん長く見せていないのは親タブ 4 の組 = もとは親タブ 1 の PaneView)
        ok &= Switch(session, g[0]);
        var last = ViewsOf(window, g[0]);
        var cLast = Count(window);
        Isolation.Check(SameObjects(first[3], last),
            $"最後の親タブ 1 は、いちばん長く見せていない組 (親タブ 4 を表示していた PaneView) のつなぎ替え (同じ物 {Same(first[3], last)} / 4)");
        Isolation.Check(SameObjects(first[0], last), $"その PaneView は、最初に親タブ 1 を表示していた物 (同じ物 {Same(first[0], last)} / 4)");
        Isolation.Check(g[3].Panes.Count == 4 && g[3].Panes.All(p => ViewOf(window, p) is null),
            $"親タブ 4 の 4 つのペインを表示している PaneView はもう無い (ペイン {g[3].Panes.Count} 個)");
        Isolation.Check(SameObjects(first[1], ViewsOf(window, g[1])) && SameObjects(first[2], ViewsOf(window, g[2])),
            "親タブ 2 と 3 の組はそのまま残っている (自分の PaneView)");
        Isolation.Check(cLast == (12, 4), $"PaneView 12 個、見えている 4 個のまま ({cLast.All} 個、見えている {cLast.Visible} 個)");
        Isolation.Check(ok, "どの切り替えでも、見えているタブの一覧が読み終わった");
        context.Shoot(session.Window);
    }

    private static int Same(IReadOnlyList<PaneView?> a, IReadOnlyList<PaneView?> b) => a.Zip(b).Count(x => x.First is not null && ReferenceEquals(x.First, x.Second));
}
