using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-one (feedback-2 H02、設計書 2 章のゴール 5 と 6 章の 5): 表示を残す親タブの数 1 で、親タブ 1 → 2 → 1 と切り替える。
/// PaneView はずっと 4 個 (親タブの表示を 1 組だけ使い回す。0.2.0 の動きそのものではない: 設計書 3.1 の最後の段落) で、どの親タブも同じ 4 つの PaneView の物がペインの順につなぎ替えられて表示する。
/// </summary>
internal sealed class GroupViewsOneScene : IScene
{
    public string Name => "group-views-one";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 1);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];

        var first = ViewsOf(window, g1);
        var c0 = Count(window);
        Isolation.Check(c0 == (4, 4) && first.All(v => v is not null), $"開いた直後: PaneView 4 個 (見えている 4 個) ({c0.All} / {c0.Visible})");

        var ok = Switch(session, g2);
        var second = ViewsOf(window, g2);
        var c1 = Count(window);
        Isolation.Check(c1 == (4, 4), $"親タブ 2 へ: PaneView は 4 個のまま ({c1.All} 個、見えている {c1.Visible} 個)");
        Isolation.Check(SameObjects(first, second), $"親タブ 2 は、親タブ 1 を表示していた 4 つの PaneView がペインの順につなぎ替えられて表示する (同じ物 {first.Zip(second).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");

        ok &= Switch(session, g1);
        var third = ViewsOf(window, g1);
        var c2 = Count(window);
        Isolation.Check(c2 == (4, 4), $"親タブ 1 へ戻る: PaneView は 4 個のまま ({c2.All} 個、見えている {c2.Visible} 個)");
        Isolation.Check(SameObjects(first, third), $"親タブ 1 も同じ 4 つの PaneView (同じ物 {first.Zip(third).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
        Isolation.Check(ok, "どの切り替えでも、見えているタブの一覧が読み終わった");
        context.Shoot(session.Window);
    }
}
