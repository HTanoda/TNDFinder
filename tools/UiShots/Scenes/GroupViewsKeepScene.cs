using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-keep (feedback-2 H02、設計書 6 章の 1): 表示を残す親タブの数 3 で、親タブ 1 → 2 → 1 と切り替える。数で主張する:
/// 親タブ 1 の 4 つの <see cref="TndFinder.App.Views.PaneView"/> と一覧の View が切り替える前と同じ物、PaneView が 8 個 (見えているのは 4 個)、
/// 親タブ 1 のペイン 1 の一覧のスクロールの位置と選択が、離れる前に入れた値のまま (ディスパッチャーが暇になってから読む)。
/// 選択は ListView の SelectedItems に入れ (製品の SelectionChanged が一覧の ViewModel へ渡す)、スクロールは一覧の ScrollViewer の
/// ScrollToVerticalOffset (製品が位置を戻すのと同じ口) で動かす。フォーカスは使わない。
/// 修正前のコードで落ちるのは「親タブ 2 を見せている間も、親タブ 1 の PaneView が自分のペインを表示したまま隠れている」の行と数の行。
/// 戻ったあとの「同じ物」・スクロールの位置・選択の行は、修正前でも通る (使い回しと戻しの処理で同じになる) ので、修正後の動きを固定する見張り。
/// </summary>
internal sealed class GroupViewsKeepScene : IScene
{
    public string Name => "group-views-keep";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 3);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g1 = main.Groups[0];
        var g2 = main.Groups[1];

        var views = ViewsOf(window, g1);
        var lists = views.Select(v => v is null ? null : ListOf(v)).ToList();
        if (!Isolation.Check(views.All(v => v is not null) && Count(window) == (4, 4), $"開いた直後: 親タブ 1 の 4 ペインに PaneView がある (PaneView {Count(window)})"))
        {
            return;
        }
        var list = lists[0]!;
        var lv = list.ListControl;
        lv.SelectedItems.Clear();
        lv.SelectedItems.Add(lv.Items[10]);
        lv.SelectedItems.Add(lv.Items[12]);
        var scroller = ScrollerOf(list)!;
        scroller.ScrollToVerticalOffset(200);
        Ui.WaitFor(300);
        var offset = scroller.VerticalOffset;
        var selected = lv.SelectedItems.Cast<object>().ToList();
        var vmSelected = list.ViewModel!.SelectedItems.Cast<object>().ToList();
        Isolation.Check(offset > 100 && selected.Count == 2 && vmSelected.Count == 2,
            $"離れる前: 一覧をスクロールして 2 行を選んだ (位置 {offset:0.##}、ListView の選択 {selected.Count}、ViewModel の選択 {vmSelected.Count})");

        var ok = Switch(session, g2);
        // 親タブ 2 を見せている間: 親タブ 1 の 4 つの PaneView の物は木に残り、自分のペイン (親タブ 1) を表示したまま隠れている。
        // 親タブ 2 は別の 4 つの物が表示する (修正前のコードでは、同じ 4 つが親タブ 2 へつなぎ替えられるので 0 / 4 で落ちる)
        var inTree = PaneViews(window);
        var keptWhileHidden = views.Zip(g1.Panes).Count(x => x.First is { } v && inTree.Contains(v) && ReferenceEquals(v.DataContext, x.Second) && !v.IsVisible);
        var g2Views = ViewsOf(window, g2);
        var g2Others = g2Views.Count(v => v is not null && v.IsVisible && !views.Contains(v));
        Isolation.Check(keptWhileHidden == 4 && g2Others == 4,
            $"親タブ 2 を見せている間も、親タブ 1 の 4 つの PaneView は木にあり、自分のペインを表示したまま隠れている (そのままの物 {keptWhileHidden} / 4)、" +
            $"親タブ 2 は別の 4 つの物が表示する ({g2Others} / 4)");
        ok &= Switch(session, g1);
        Isolation.Check(ok, "1 → 2 → 1 の切り替えで、見えているタブの一覧が読み終わった");

        var after = ViewsOf(window, g1);
        var listsAfter = after.Select(v => v is null ? null : ListOf(v)).ToList();
        Isolation.Check(SameObjects(views, after),
            $"親タブ 1 の 4 つの PaneView は切り替える前と同じ物 (同じ物 {views.Zip(after).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
        Isolation.Check(SameObjects(lists, listsAfter),
            $"親タブ 1 の 4 つの一覧の View は切り替える前と同じ物 (同じ物 {lists.Zip(listsAfter).Count(x => ReferenceEquals(x.First, x.Second))} / 4)");
        var count = Count(window);
        Isolation.Check(count == (8, 4), $"PaneView は 8 個、見えているのは 4 個 ({count.All} 個、見えている {count.Visible} 個)");

        if (listsAfter[0] is { } back && ScrollerOf(back) is { } backScroller)
        {
            var backSelected = back.ListControl.SelectedItems.Cast<object>().ToList();
            var backVm = back.ViewModel!.SelectedItems.Cast<object>().ToList();
            Isolation.Check(Math.Abs(backScroller.VerticalOffset - offset) < 0.01,
                $"戻ったときのスクロールの位置は離れる前と同じ ({offset:0.##} → {backScroller.VerticalOffset:0.##})");
            Isolation.Check(SameObjects(selected, backSelected) && SameObjects(vmSelected, backVm),
                $"戻ったときの選択は離れる前と同じ行 (ListView {backSelected.Count} 行、ViewModel {backVm.Count} 行、同じ物 {selected.Zip(backSelected).Count(x => ReferenceEquals(x.First, x.Second))} / {selected.Count})");
        }
        else
        {
            Isolation.Check(false, "戻ったとき親タブ 1 のペイン 1 の一覧が見つからない");
        }
        context.Shoot(session.Window);
    }
}
