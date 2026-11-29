using TndFinder.App.ViewModels;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-race: 追従の途中の割り込み (Task 4 のレビュー C2・R5・C4)。
/// <list type="bullet">
/// <item>C2: 追従が子フォルダーの読み込みを待っている間に、親が「更新」で入れ替わる → 追従は木につながった項目を選ぶ (外れた古い項目を選ばない)。</item>
/// <item>R5: 同じく待っている間に、利用者が祖先を閉じる → 追従はそこでやめる (見えない項目を選ばない)。</item>
/// <item>C4: 追従が縦の位置を頼んだあと、配置の前に、表示域の上端と選ぶ行の間へ 20 行入る → 選んだ行は表示域の中。</item>
/// </list>
/// 読み込みを待たせるのは製品の確認用の口 (<c>TreeViewModel.LoadGateForHarness</c>)、配置の前の割り込みは <c>FolderTree.AfterFollowScrollRequestedForHarness</c>。
/// </summary>
internal sealed class SidebarTreeRaceScene : IScene
{
    public string Name => "sidebar-tree-race";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var vm = context.Main.Tree;
        var tree = TreeView(context);
        var leafPath = PathOf(context, BigLevels);
        try
        {
            // ---- C2: 読み込みを待つ間に親を「更新」----
            var root = Unload(context);
            if (root is null)
            {
                return;
            }
            Race(context, leafPath, () => vm.Refresh(root), () => root.IsLoaded);
            var selected = vm.Selected;
            Isolation.Check(selected is not null && vm.IsAttached(selected) && string.Equals(selected.ParsingName, leafPath, StringComparison.OrdinalIgnoreCase),
                $"C2 追従の待ちの間に親を更新: 選ぶのは木につながった項目 (選択 {selected?.Name}、つながっている {(selected is not null && vm.IsAttached(selected))})");
            CheckRowsConsistent(context, "C2 のあと");

            // ---- R5: 読み込みを待つ間に祖先を閉じる ----
            root = Unload(context);
            if (root is null)
            {
                return;
            }
            Race(context, leafPath, () => root.IsExpanded = false, () => true);
            var selected2 = vm.SelectedRow;
            Isolation.Check(!root.IsExpanded && selected2 is not null && vm.Rows.Contains(selected2) && !string.Equals(selected2.ParsingName, leafPath, StringComparison.OrdinalIgnoreCase),
                $"R5 追従の待ちの間に祖先を閉じた: 追従はやめ、閉じた祖先を開き直さない・見えない項目を選ばない (閉じたまま {!root.IsExpanded}、選択 {selected2?.Name}、行にある {(selected2 is not null && vm.Rows.Contains(selected2))})");
            CheckRowsConsistent(context, "R5 のあと");

            // ---- C4: 位置を頼んだあと、配置の前に 20 行入る ----
            var top = FollowTo(context, TreeRoot(context));
            var sibling = FollowTo(context, PathOf(context, BigName, BigChild(1499)));
            if (top is null || sibling is null)
            {
                return;
            }
            sibling.IsExpanded = true;
            Ui.WaitUntil(() => sibling.IsLoaded, 10_000);
            sibling.IsExpanded = false;
            FollowTo(context, TreeRoot(context));
            var armed = true;
            tree.AfterFollowScrollRequestedForHarness = () =>
            {
                if (armed && vm.Selected is { } s && string.Equals(s.ParsingName, leafPath, StringComparison.OrdinalIgnoreCase))
                {
                    armed = false;
                    sibling.IsExpanded = true;
                }
            };
            // 割り込みのあとは位置を計算し直すので手数は 2 (頼む → 当たったか確かめて頼み直す)
            var leaf = FollowTo(context, leafPath, maxSteps: 2);
            Isolation.Check(tree.LastScrollSteps == 2, $"C4 割り込みのあと、位置を計算し直して頼み直した (手数 {tree.LastScrollSteps})");
            Isolation.Check(!armed && sibling.IsExpanded && sibling.Children.Count == 20,
                $"C4 追従の位置を頼んだ直後に、上端と選ぶ行の間へ 20 行入れた (入れた {!armed}、子 {sibling.Children.Count})");
            if (leaf is not null)
            {
                CheckRowInView(context, leaf, "C4 割り込みのあとで追従した行");
            }

            // ---- L8: 頼むたびに行が入り続ける (上限で打ち切る) → 「やめた」(手数 -1) と記録し、成功としない ----
            FollowTo(context, TreeRoot(context));
            var serial = 0;
            tree.AfterFollowScrollRequestedForHarness = () =>
            {
                if (vm.Selected is { } s && string.Equals(s.ParsingName, leafPath, StringComparison.OrdinalIgnoreCase))
                {
                    for (var i = 0; i < 25; i++)
                    {
                        var name = $"追加_{serial++:000}";
                        // 子は節の口で足す (読んだ子の全部と見える子を食い違わせない。0.2.4 Task 8)
                        sibling.InsertChild(sibling.AllChildren.Count, new TreeNodeViewModel(vm, TreeNodeKind.Folder, name, Path.Combine(sibling.ParsingName, name), expandable: false, sibling), showHidden: true);
                    }
                }
            };
            context.Main.Service.Navigate(context.Main.ActivePane!.ActiveTab!.Model, leafPath);
            Ui.WaitUntil(() => tree.LastScrollSteps != -2 && vm.Selected is { } s2 && string.Equals(s2.ParsingName, leafPath, StringComparison.OrdinalIgnoreCase), 15_000);
            Ui.WaitFor(500);
            tree.AfterFollowScrollRequestedForHarness = null;
            Isolation.Check(serial >= 100 && tree.LastScrollSteps == -1,
                $"L8 行が入り続けて上限で打ち切った追従は「やめた」と記録する (入れた行 {serial}、手数 {tree.LastScrollSteps})");
            vm.Refresh(sibling);
            Ui.Pump();
        }
        finally
        {
            vm.LoadGateForHarness = null;
            tree.AfterFollowScrollRequestedForHarness = null;
            Restore(context);
        }
    }

    /// <summary>確認用のフォルダーの下を読み直し、大きなフォルダーを読んでいない状態にする。確認用のフォルダーの項目を返す。</summary>
    private static TreeNodeViewModel? Unload(SceneContext context)
    {
        var vm = context.Main.Tree;
        var root = FollowTo(context, TreeRoot(context));
        if (root is null)
        {
            return null;
        }
        root.IsExpanded = true;
        Ui.WaitUntil(() => root.IsLoaded, 10_000);
        vm.Refresh(root);
        Ui.WaitUntil(() => root.IsLoaded, 10_000);
        Ui.Pump();
        return root;
    }

    /// <summary>
    /// アクティブなタブを <paramref name="path"/> へ移して追従させ、大きなフォルダーの読み込みを止めている間に <paramref name="during"/> を行い、
    /// <paramref name="settled"/> まで待ってから読み込みを放す。そのあと追従が落ち着くまで待つ。
    /// </summary>
    private static void Race(SceneContext context, string path, Action during, Func<bool> settled)
    {
        var vm = context.Main.Tree;
        var hold = new TaskCompletionSource();
        var held = false;
        vm.LoadGateForHarness = n =>
        {
            if (!held && n.Name == BigName)
            {
                held = true;
                return hold.Task;
            }
            return null;
        };
        try
        {
            var tab = context.Main.ActivePane!.ActiveTab!;
            context.Main.Service.Navigate(tab.Model, path);
            var hit = Ui.WaitUntil(() => held, 10_000);
            Isolation.Check(hit, $"追従が大きなフォルダーの読み込みを待っている ({hit})");
            during();
            Ui.WaitUntil(settled, 10_000);
            Ui.Pump();
        }
        finally
        {
            hold.TrySetResult();
            vm.LoadGateForHarness = null;
        }
        Ui.WaitFor(1500);
        Ui.Pump();
    }
}
