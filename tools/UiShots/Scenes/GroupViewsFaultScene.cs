using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// group-views-fault (Task 5 F10): 組の当てはめの途中で例外が出たとき、作りかけの組を見せない。表示を残す親タブの数 1 で親タブ 1 → 2 と切り替えると、
/// 親タブ 1 の 4 つの表示が親タブ 2 のペインへつなぎ替えられる。その 1 つ目のつなぎ替えで例外を差し込む (<see cref="SplitGrid.FaultForHarness"/>。
/// 中の View の DataContextChanged が投げたのと同じ所)。主張: 例外は上へ出る (握りつぶさない)。見えている表示はちょうど親タブ 2 のペインの数で、
/// 見えている各表示の DataContext は親タブ 2 のペイン (前の親タブのペインを見せない)。前の組の表示は残らない。
/// 作り直しでも例外が出るとき (つなぎ替えも作るも投げる): 見えている表示は無い (空。誤ったフォルダーを見せない)。差し込みを外して切り替え直すと、ふつうに見える。
/// </summary>
internal sealed class GroupViewsFaultScene : IScene
{
    public string Name => "group-views-fault";

    public void Run(SceneContext context)
    {
        using var session = Open(context, keptGroups: 1);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var window = session.Window;
        var g = main.Groups.ToList();
        try
        {
            // (1) つなぎ替えの 1 つ目で投げる
            var before = ViewsOf(window, g[0]);
            var thrown = SwitchWithFault(g[1], (kind, _) => kind == "rebind");
            Ui.WaitFor(300);
            Check("1 つ目のつなぎ替えで投げた", thrown, window, g[1], g);
            var views = PaneViews(window);
            var reused = views.Count(v => before.Contains(v));
            Isolation.Check(views.Count == PanesPerGroup && reused == 0,
                $"1 つ目のつなぎ替えで投げた: 表示は新しく作り直した 1 組だけ ({views.Count} 個、前の組の物の使い回し {reused} 個)");
            // 最終レビュー B の FB3: 当てはめが投げても、見えているタブの Activate / Deactivate (ReconcileActivations) は走る
            var activeNow = g[1].Panes.Count(p => p.ActiveTab?.List is { IsActive: true });
            var activeOld = g[0].Panes.Count(p => p.ActiveTab?.List is { IsActive: true });
            Isolation.Check(activeNow == g[1].Panes.Count && activeOld == 0,
                $"1 つ目のつなぎ替えで投げた: 今の親タブの一覧は全部アクティブ ({activeNow} / {g[1].Panes.Count})、前の親タブの一覧でアクティブな物 {activeOld} 個 (期待 0)");

            // (2) 作り直しでも投げる: 空にする
            Switch(session, g[0]);
            var thrownTwice = SwitchWithFault(g[1], (_, _) => true);
            Ui.WaitFor(300);
            var visible = PaneViews(window).Where(v => v.IsVisible).ToList();
            Isolation.Check(thrownTwice && visible.Count == 0,
                $"作り直しでも投げた: 例外は上へ出た ({thrownTwice})、見えている表示は無い ({visible.Count} 個。誤ったフォルダーを見せない)");

            // (3) 差し込みを外して切り替え直すと、ふつうに見える
            Switch(session, g[0]);
            Switch(session, g[1]);
            Check("差し込みを外したあと", thrown: null, window, g[1], g);

            // (4) 修正 T7: 切り替え先が無い枝 (作業場の置き換えの途中・終了時。ItemsSource が null) で、組の整理 (Prune) が投げる → 組を空にしてから上へ出す。
            // 束縛は外さずに今の値だけ null にし (SetCurrentValue)、あとで束縛から読み直す
            var grid = Probe.Descendants<SplitGrid>(window).First(sg => sg.ItemsSource is not null);
            var pruneThrown = false;
            SplitGrid.FaultForHarness = (kind, _) =>
            {
                if (kind == "prune")
                {
                    throw new InvalidOperationException("組の整理の途中の例外 (確認用)");
                }
            };
            try
            {
                grid.SetCurrentValue(SplitGrid.ItemsSourceProperty, null);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("確認用", StringComparison.Ordinal))
            {
                pruneThrown = true;
            }
            finally
            {
                SplitGrid.FaultForHarness = null;
            }
            Ui.WaitFor(300);
            var left = PaneViews(window);
            Isolation.Check(pruneThrown && left.Count(v => v.IsVisible) == 0 && left.Count == 0,
                $"組の整理で投げた: 例外は上へ出た ({pruneThrown})、残してある表示は全部外した (残り {left.Count} 個、見えている {left.Count(v => v.IsVisible)} 個)");
            grid.GetBindingExpression(SplitGrid.ItemsSourceProperty)?.UpdateTarget();
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            Check("組の整理の例外のあと、束縛から読み直した", thrown: null, window, g[1], g);
        }
        finally
        {
            SplitGrid.FaultForHarness = null;
        }

        bool SwitchWithFault(GroupViewModel group, Func<string, object, bool> shouldThrow)
        {
            var thrown = false;
            SplitGrid.FaultForHarness = (kind, item) =>
            {
                if (shouldThrow(kind, item))
                {
                    throw new InvalidOperationException("当てはめの途中の例外 (確認用)");
                }
            };
            try
            {
                group.ActivateCommand.Execute(null);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("確認用", StringComparison.Ordinal))
            {
                thrown = true;
            }
            finally
            {
                SplitGrid.FaultForHarness = null;
            }
            return thrown;
        }
    }

    private static void Check(string label, bool? thrown, System.Windows.Window window, GroupViewModel current, IReadOnlyList<GroupViewModel> all)
    {
        var visible = PaneViews(window).Where(v => v.IsVisible).ToList();
        var wrong = visible.Count(v => !current.Panes.Contains(v.DataContext));
        var others = visible.Count(v => all.Where(x => !ReferenceEquals(x, current)).Any(x => x.Panes.Contains(v.DataContext)));
        var covered = current.Panes.All(p => visible.Any(v => ReferenceEquals(v.DataContext, p)));
        if (thrown is { } t)
        {
            Isolation.Check(t, $"{label}: 例外は上へ出た (握りつぶさない)");
        }
        Isolation.Check(visible.Count == current.Panes.Count && wrong == 0 && others == 0 && covered,
            $"{label}: 見えている表示 {visible.Count} 個 (期待 {current.Panes.Count})、今の親タブのペインでない物 {wrong} 個、ほかの親タブのペイン {others} 個、今のペインを全部見せている {covered}");
    }
}
