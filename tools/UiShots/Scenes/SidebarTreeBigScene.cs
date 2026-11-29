using TndFinder.App.ViewModels;
using TndFinder.Core.Tree;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-big: 2000 行が開いた木 (feedback-3 H09、設計書 2026-11-13 の 4 章)。確認用のフォルダーの下に子フォルダーが 2005 個の
/// 大きなフォルダー (<see cref="SidebarChecks.BigName"/>) を作り、その 1500 番目の下の深い枝の先へ追従させる。主張:
/// <list type="bullet">
/// <item>追従の縦の手数は 0 か 1 (1 回の配置で着く)、選んだ行は表示域の中、横の位置は <c>TreeFollowMath</c> の規則どおり。</item>
/// <item>大きなフォルダーを閉じる: 行の数が見えていた子孫の分だけ減り、表示域のいちばん上に見えていた行 (大きなフォルダーより下の行) が同じ位置のまま。
/// 開き直しても同じ。いちばん上の行が閉じた中にあったときは、閉じたフォルダーの行が表示域のいちばん上に来る。閉じた中の選択は閉じたフォルダーへ移る。</item>
/// <item>小さな出し入れ (50 行以下、1 行ずつの知らせ) でも、上に見えていた行が動かない。</item>
/// <item>開閉を繰り返したあとも、行の列が木と食い違っていない。</item>
/// </list>
/// 開発機の一時フォルダーの親は子フォルダーが多く、それも 2000 行開く (再現の条件の一部。避けない)。
/// </summary>
internal sealed class SidebarTreeBigScene : IScene
{
    public string Name => "sidebar-tree-big";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var vm = context.Main.Tree;
        try
        {
            // 前の場面がツリーの確認用のフォルダーをもう読んでいれば、大きなフォルダーを作る前の子のまま: 右クリックの「更新」と同じ経路で読み直す
            if (FollowTo(context, TreeRoot(context)) is { IsLoaded: true } root)
            {
                vm.Refresh(root);
                Ui.WaitUntil(() => root.IsLoaded || !root.IsExpanded, 10_000);
            }
            var leaf = FollowTo(context, PathOf(context, BigLevels));
            if (leaf is null)
            {
                return;
            }
            var big = Ancestor(leaf, BigName);
            var treeNode = big.Parent!;
            Isolation.Check(big.Children.Count == 2001 && big.Children[^1].Kind == TreeNodeKind.More,
                $"大きなフォルダーは 2000 行と「さらに」 ({big.Children.Count - 1} + {big.Children[^1].Name})");
            Console.WriteLine($"  info 行の列 {vm.Rows.Count} 行 (大きなフォルダーの見えている子孫 {FlatTree.VisibleDescendants(big).Count} 行)");
            Isolation.Check(vm.Rows.Count >= 2010, $"2000 行以上が開いている ({vm.Rows.Count})");
            CheckFollowHorizontal(context, leaf, "深い枝 (2000 行の中)", expectZero: false);
            context.Shoot();
            ShootSidebar(context);

            // ---- 「さらに」の行 (U-A 修正 V4): ふだんは Text3、選ぶと選択行の沈める項目と同じ SelectedRowText (text-1。2026-11-14 の利用者の方針 2。前は SelectedRowText2) ----
            var more = big.Children[^1];
            ScrollTopTo(context, vm.Rows.IndexOf(more), 5);
            Ui.WaitFor(100);
            var plainMore = Label(Container(context, more)).Foreground;
            more.IsSelected = true;
            Ui.Pump();
            Ui.WaitFor(100);
            var selectedMore = Label(Container(context, more)).Foreground;
            Isolation.Check(PaneChecks.Is(plainMore, "Tnd.Text3") && PaneChecks.Is(selectedMore, "Tnd.SelectedRowText"),
                $"「さらに」の行の文字: ふだん {PaneChecks.Describe(plainMore)} (Text3)、選ぶと {PaneChecks.Describe(selectedMore)} (SelectedRowText)");
            leaf.IsSelected = true;
            Ui.Pump();
            Ui.WaitFor(100);

            // ---- 大きなフォルダーを閉じる: 上に見えていた行 (大きなフォルダーより下) は動かない ----
            var after = treeNode.Children.Single(c => c.Name == AfterBigName);
            var afterIndex = vm.Rows.IndexOf(after);
            ScrollTopTo(context, afterIndex, 10);
            var y0 = RowY(context, after);
            var removed = FlatTree.VisibleDescendants(big).Count;
            var before = vm.Rows.Count;
            big.IsExpanded = false;
            Ui.Pump();
            Ui.WaitFor(100);
            var y1 = RowY(context, after);
            Isolation.Check(vm.Rows.Count == before - removed && Math.Abs(y1 - y0) < 0.01 && Math.Abs(y0 + 10) < 0.01,
                $"大きなフォルダーを閉じる: 行 {before} → {vm.Rows.Count} (見えていた子孫 {removed} 行の分)、上の行 ({AfterBigName}) の位置 {y0:0.##} → {y1:0.##}");
            Isolation.Check(big.IsSelected && ReferenceEquals(vm.Selected, big) && !leaf.IsSelected,
                $"閉じた中の選択は閉じたフォルダーへ移る (選択 {vm.Selected?.Name})");
            CheckRowsConsistent(context, "閉じたあと");

            big.IsExpanded = true;
            Ui.Pump();
            Ui.WaitFor(100);
            var y2 = RowY(context, after);
            Isolation.Check(vm.Rows.Count == before && Math.Abs(y2 - y0) < 0.01,
                $"開き直す: 行 {vm.Rows.Count} (前 {before})、上の行の位置 {y2:0.##} (前 {y0:0.##})");
            CheckRowsConsistent(context, "開き直したあと");

            // ---- いちばん上の行が閉じる中にある: 閉じたフォルダーの行が上に来る ----
            var inside = big.Children[100];
            ScrollTopTo(context, vm.Rows.IndexOf(inside), 7);
            big.IsExpanded = false;
            Ui.Pump();
            Ui.WaitFor(100);
            var bigY = RowY(context, big);
            Isolation.Check(Math.Abs(bigY) < 0.01 && Math.Abs(TreeView(context).Scroller!.VerticalOffset - vm.Rows.IndexOf(big) * TreeView(context).RowHeight) < 0.01,
                $"上の行が閉じた中にあった: 閉じたフォルダーの行が表示域のいちばん上 (位置 {bigY:0.##}、縦の位置 {TreeView(context).Scroller!.VerticalOffset:0.##})");
            CheckRowsConsistent(context, "中を見ていて閉じたあと");

            // ---- 小さな出し入れ (1 行ずつの知らせ): 上に見えていた行は動かない ----
            var small = treeNode.Children.Single(c => c.Name == DeepLevels[0]);
            small.IsExpanded = true;
            Ui.WaitUntil(() => small.IsLoaded, 10_000);
            Ui.Pump();
            var smallRows = FlatTree.VisibleDescendants(small).Count;
            ScrollTopTo(context, vm.Rows.IndexOf(after), 6);
            var s0 = RowY(context, after);
            small.IsExpanded = false;
            Ui.Pump();
            Ui.WaitFor(100);
            var s1 = RowY(context, after);
            small.IsExpanded = true;
            Ui.Pump();
            Ui.WaitFor(100);
            var s2 = RowY(context, after);
            Isolation.Check(smallRows is > 0 and <= FlatTree.ResetThreshold && Math.Abs(s1 - s0) < 0.01 && Math.Abs(s2 - s0) < 0.01,
                $"小さな出し入れ ({smallRows} 行): 上の行の位置 {s0:0.##} → 閉じて {s1:0.##} → 開いて {s2:0.##}");
            CheckRowsConsistent(context, "小さな出し入れのあと");

            // ---- 開閉の繰り返し ----
            var toggled = new[] { small, big, Ancestor(leaf, BigChild(1500)), leaf.Parent!, treeNode };
            for (var round = 0; round < 6; round++)
            {
                foreach (var n in toggled)
                {
                    n.IsExpanded = !n.IsExpanded;
                }
                Ui.Pump();
            }
            foreach (var n in toggled)
            {
                n.IsExpanded = true;
            }
            Ui.WaitFor(300);
            CheckRowsConsistent(context, "開閉を 6 回繰り返したあと");

            // ---- 「詰める」に切り替える (設定画面と同じ経路): どの行も 24 になり、作っていない行の高さも 24 で数える ----
            var savedDensity = context.Main.Settings.List.Density;
            try
            {
                context.Main.Settings.List.Density = "Compact";
                context.Window.ApplyListDensity();
                Ui.WaitFor(200);
                CheckRowsConsistent(context, "「詰める」に切り替えたあと");
                context.Main.Tree.FollowActiveTab = false;
                context.Main.Tree.FollowActiveTab = true;
                Ui.WaitUntil(() => TreeView(context).LastScrollSteps >= 0 && TreeView(context).LastFollowHorizontal is not null, 10_000);
                Ui.WaitFor(200);
                CheckRowInView(context, leaf, "「詰める」で追従した行");
                Isolation.Check(Math.Abs(Container(context, leaf).ActualHeight - 24) < 0.01, $"「詰める」の行の高さ 24 ({Container(context, leaf).ActualHeight:0.##})");
            }
            finally
            {
                context.Main.Settings.List.Density = savedDensity;
                context.Window.ApplyListDensity();
                Ui.WaitFor(200);
            }
            CheckRowsConsistent(context, "「標準」に戻したあと");

            // ---- もう一度深い枝へ追従 (開いた行の多いまま) ----
            context.Main.Tree.FollowActiveTab = false;
            context.Main.Tree.FollowActiveTab = true;
            Ui.WaitUntil(() => TreeView(context).LastScrollSteps >= 0 && TreeView(context).LastFollowHorizontal is not null, 10_000);
            Ui.WaitFor(200);
            Isolation.Check(TreeView(context).LastScrollSteps is 0 or 1 && leaf.IsSelected,
                $"開閉のあとの追従: 手数 {TreeView(context).LastScrollSteps}、選択 {vm.Selected?.Name}");
            CheckRowInView(context, leaf, "開閉のあとの追従で選んだ行");
        }
        finally
        {
            Restore(context);
        }
    }

    /// <summary>行の器の表示域の中の縦の位置 (器が無い = 表示域の近くに無いなら NaN。主張で落とす)。</summary>
    private static double RowY(SceneContext context, TreeNodeViewModel node) =>
        TreeView(context).ContainerFor(node) is { } item ? ViewportY(context, item) : double.NaN;

    private static TreeNodeViewModel Ancestor(TreeNodeViewModel node, string name)
    {
        for (var n = node; n is not null; n = n.Parent)
        {
            if (n.Name == name)
            {
                return n;
            }
        }
        throw new InvalidOperationException("ancestor not found");
    }
}
