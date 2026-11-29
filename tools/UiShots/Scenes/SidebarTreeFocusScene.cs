using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-focus: 行の列を作り直したあと (51 行以上の出し入れ・祖先を閉じた・「詰める」の切り替え) のキーボードのフォーカス (Task 4 のレビュー R1)。
/// 作り直しで一覧の器が全部作り直されると、フォーカスのあった行の器が消える。ツリーの中にフォーカスがあったなら、選択中の行へフォーカスを戻す。
/// ツリーの外にあったなら取りにいかない。本物のフォーカスは使わない: 「フォーカスの持ち主」(要素。分類は製品のコード) は <c>FocusOwnerOverride</c>、「ボタンが押されているか」は <c>MouseButtonsPressedOverride</c> で答えさせ、
/// フォーカスを頼まれた行を <c>FocusRowOverride</c> で控えて主張する。
/// </summary>
internal sealed class SidebarTreeFocusScene : IScene
{
    public string Name => "sidebar-tree-focus";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var tree = TreeView(context);
        var vm = context.Main.Tree;
        var focused = new List<ListBoxItem>();
        var within = true;
        // フォーカスの持ち主の要素: ツリーの中 = 一覧そのもの (生きている)、ツリーの外 = アドレス欄 (生きている別の要素)
        var address = Probe.Descendants<TndFinder.App.Controls.BreadcrumbBar>(context.Window).First();
        IInputElement? Within() => within ? tree.Tree : address;
        var owner = (Func<IInputElement?>)Within;
        var pressed = false;
        var listFocused = 0;
        tree.FocusRowOverride = r => focused.Add(r);
        tree.FocusListOverride = () => listFocused++;
        tree.FocusOwnerOverride = () => owner();
        tree.MouseButtonsPressedOverride = () => pressed;
        tree.ModifiersOverride = () => ModifierKeys.None;
        var savedDensity = context.Main.Settings.List.Density;
        try
        {
            var root = FollowTo(context, TreeRoot(context));
            if (root is null)
            {
                return;
            }
            // 大きなフォルダーを読んでいない状態にする (前の場面が読んでいれば「更新」と同じ経路で読み直す)
            root.IsExpanded = true;
            Ui.WaitUntil(() => root.IsLoaded, 10_000);
            var big = root.Children.FirstOrDefault(c => c.Name == BigName);
            if (big is null || big.IsLoaded)
            {
                vm.Refresh(root);
                Ui.WaitUntil(() => root.IsLoaded, 10_000);
                big = root.Children.Single(c => c.Name == BigName);
            }
            Ui.Pump();
            ScrollTopTo(context, vm.Rows.IndexOf(root), 0);

            // ---- → で読んでいない大きなフォルダーを開く: 読み込みが終わると作り直し (仮の子 1 行 → 2001 行) ----
            tree.PressRowForHarness(Container(context, big), big, 1);
            focused.Clear();
            Press(tree, Key.Right);
            Ui.WaitUntil(() => big.IsLoaded, 10_000);
            Ui.Pump();
            Ui.WaitFor(150);
            Check(context, big, focused, 1, "→ で開いて読み込みが終わった (作り直し) あと");

            // ---- ← で閉じる (2001 行を抜く = 作り直し) ----
            focused.Clear();
            Press(tree, Key.Left);
            Ui.WaitFor(150);
            Check(context, big, focused, 1, "← で大きなフォルダーを閉じた (作り直し) あと");

            // ---- 深い行にフォーカスがあるまま、祖先を山形で閉じる: 選択とフォーカスは閉じたフォルダーへ ----
            Press(tree, Key.Right);
            Ui.WaitFor(150);
            var child = big.Children[3];
            tree.PressRowForHarness(Container(context, child), child, 1);
            focused.Clear();
            big.IsExpanded = false;
            Ui.Pump();
            Ui.WaitFor(150);
            Isolation.Check(big.IsSelected, $"祖先を閉じると選択は閉じたフォルダーへ ({vm.SelectedRow?.Name})");
            Check(context, big, focused, 1, "深い行にフォーカスがあるまま祖先を閉じたあと");

            // ---- 「詰める」の切り替え (一覧の作り直し) ----
            focused.Clear();
            context.Main.Settings.List.Density = "Compact";
            context.Window.ApplyListDensity();
            Ui.WaitFor(200);
            Check(context, big, focused, 1, "「詰める」に切り替えたあと");
            context.Main.Settings.List.Density = savedDensity;
            context.Window.ApplyListDensity();
            Ui.WaitFor(200);

            // ---- L4: 戻す処理が利用者の操作を邪魔しない ----
            // 選択 = 確認用のフォルダーの下の最初の行 (01_総務)。表示域は大きなフォルダーより下 (03_後ろ) を見ている。大きなフォルダーの開閉 (作り直し) は表示域の上で起きる
            var first = root.Children.Single(c => c.Name == DeepLevels[0]);
            var after = root.Children.Single(c => c.Name == AfterBigName);
            void Prepare()
            {
                within = true;
                pressed = false;
                ScrollTopTo(context, vm.Rows.IndexOf(root), 0);
                tree.PressRowForHarness(Container(context, first), first, 1);
                ScrollTopTo(context, vm.Rows.IndexOf(after), 0);
                focused.Clear();
                listFocused = 0;
            }
            double AfterY() => TreeView(context).ContainerFor(after) is { } r ? ViewportY(context, r) : double.NaN;

            // (1) スクロールバーをつかんでいる最中 (ボタンが押されている) に作り直し
            Prepare();
            pressed = true;
            var y0 = AfterY();
            big.IsExpanded = !big.IsExpanded;
            Ui.Pump();
            Ui.WaitFor(150);
            Isolation.Check(focused.Count == 0 && listFocused == 0 && Math.Abs(AfterY() - y0) < 0.01,
                $"L4 (1) ボタンを押している間の作り直し: フォーカスを戻さず、見ている位置も動かさない (頼まれた {focused.Count} / {listFocused} 回、位置 {y0:0.##} → {AfterY():0.##})");

            // (2) 予約が走る前に、フォーカスがほかの要素へ移った
            Prepare();
            y0 = AfterY();
            big.IsExpanded = !big.IsExpanded;
            owner = () => address;
            Ui.Pump();
            Ui.WaitFor(150);
            owner = Within;
            Isolation.Check(focused.Count == 0 && listFocused == 0 && Math.Abs(AfterY() - y0) < 0.01,
                $"L4 (2) フォーカスがほかの要素へ移っていた: 取り返さない (頼まれた {focused.Count} / {listFocused} 回、位置 {y0:0.##} → {AfterY():0.##})");

            // (3) 予約が走る前に、ツリーを隠した
            Prepare();
            big.IsExpanded = !big.IsExpanded;
            context.Window.SetSideMode("Favorites");
            Ui.Pump();
            Ui.WaitFor(150);
            var hiddenCalls = focused.Count + listFocused;
            context.Window.SetSideMode("Tree");
            Ui.Pump();
            Ui.WaitFor(150);
            Isolation.Check(hiddenCalls == 0, $"L4 (3) ツリーを隠した: フォーカスを戻さない (頼まれた {hiddenCalls} 回)");

            // (4) 選択中の行が表示域の外: スクロールしてまで戻さない (一覧そのものへ。次のキーはツリーが受ける)
            Prepare();
            y0 = AfterY();
            big.IsExpanded = !big.IsExpanded;
            Ui.Pump();
            Ui.WaitFor(150);
            Isolation.Check(focused.Count == 0 && listFocused == 1 && Math.Abs(AfterY() - y0) < 0.01,
                $"L4 (4) 選択中の行が表示域の外: 行へはスクロールせず、一覧そのものへフォーカス (行 {focused.Count} 回、一覧 {listFocused} 回、位置 {y0:0.##} → {AfterY():0.##})");

            // ---- P1 (3 回目のレビュー): 予約が走る時点でフォーカスの持ち主が「作り直しで外れた古い器」のまま ----
            // 選択 = 大きなフォルダー (表示域の中)。フォーカスの持ち主は、作り直しの前はその行の器 (ツリーの中)、作り直しのあとは外れた同じ器
            ListBoxItem PrepareP1()
            {
                within = true;
                pressed = false;
                owner = Within;
                ScrollTopTo(context, vm.Rows.IndexOf(root), 0);
                tree.PressRowForHarness(Container(context, big), big, 1);
                focused.Clear();
                listFocused = 0;
                var old = Container(context, big);
                owner = () => old;
                return old;
            }
            void CheckP1(ListBoxItem old, int rowCalls, string label)
            {
                var live = TreeView(context).ContainerFor(big);
                var detached = !ReferenceEquals(old, live) && !tree.Tree.IsAncestorOf(old);
                var target = rowCalls == 0 || (focused.Count > 0 && ReferenceEquals(focused[^1], live));
                Isolation.Check(detached && focused.Count == rowCalls && listFocused == 0 && target,
                    $"P1 {label}: 選択中の行へ {rowCalls} 回 (頼まれた 行 {focused.Count} 回 / 一覧 {listFocused} 回、今の器か {target}、古い器は外れたか {detached})");
            }

            // (a) 外れた古い器が持ち主のまま → 選択中の行 (今の器) へ 1 回
            var oldRow = PrepareP1();
            big.IsExpanded = !big.IsExpanded;
            Ui.Pump();
            Ui.WaitFor(150);
            CheckP1(oldRow, 1, "(a) 持ち主 = 外れた古い器");

            // (b) 予約が走る前に、生きている別の要素 (アドレス欄) へ移った → 0 回
            oldRow = PrepareP1();
            big.IsExpanded = !big.IsExpanded;
            owner = () => address;
            Ui.Pump();
            Ui.WaitFor(150);
            CheckP1(oldRow, 0, "(b) 持ち主 = 生きている別の要素");

            // (c) 窓の根 (どこにも無い) → 1 回
            oldRow = PrepareP1();
            big.IsExpanded = !big.IsExpanded;
            owner = () => context.Window;
            Ui.Pump();
            Ui.WaitFor(150);
            CheckP1(oldRow, 1, "(c) 持ち主 = 窓の根");

            // (d) マウスのボタンを押している → 0 回
            oldRow = PrepareP1();
            pressed = true;
            big.IsExpanded = !big.IsExpanded;
            Ui.Pump();
            Ui.WaitFor(150);
            CheckP1(oldRow, 0, "(d) 持ち主 = 外れた古い器、ボタンを押している");
            pressed = false;

            // (e) ツリーを隠した → 0 回
            oldRow = PrepareP1();
            big.IsExpanded = !big.IsExpanded;
            context.Window.SetSideMode("Favorites");
            Ui.Pump();
            Ui.WaitFor(150);
            var hiddenP1 = (focused.Count, listFocused);
            context.Window.SetSideMode("Tree");
            Ui.Pump();
            Ui.WaitFor(150);
            Isolation.Check(hiddenP1 == (0, 0), $"P1 (e) 持ち主 = 外れた古い器、ツリーを隠した: 0 回 (頼まれた 行 {hiddenP1.Item1} 回 / 一覧 {hiddenP1.Item2} 回)");
            owner = Within;

            // ---- フォーカスがツリーの外にあったときは取りにいかない ----
            within = false;
            focused.Clear();
            big.IsExpanded = true;
            Ui.WaitFor(150);
            big.IsExpanded = false;
            Ui.WaitFor(150);
            context.Main.Settings.List.Density = "Compact";
            context.Window.ApplyListDensity();
            Ui.WaitFor(200);
            Isolation.Check(focused.Count == 0, $"フォーカスがツリーの外のときは、作り直しのあとも取りにいかない (頼まれた回数 {focused.Count})");
            CheckRowsConsistent(context, "フォーカスの確認のあと");
        }
        finally
        {
            context.Main.Settings.List.Density = savedDensity;
            context.Window.ApplyListDensity();
            tree.FocusRowOverride = null;
            tree.FocusOwnerOverride = null;
            tree.FocusListOverride = null;
            tree.MouseButtonsPressedOverride = null;
            tree.ModifiersOverride = null;
            Restore(context);
        }
    }

    private static void Check(SceneContext context, TreeNodeViewModel expected, List<ListBoxItem> focused, int count, string label)
    {
        var live = TreeView(context).ContainerFor(expected);
        Isolation.Check(focused.Count == count && focused.All(r => ReferenceEquals(r.DataContext, expected)) && live is not null && ReferenceEquals(focused[^1], live),
            $"{label}: 選択中の行 ({expected.Name}) の今の器へフォーカスを {count} 回頼む (頼まれた {focused.Count} 回: {string.Join(" / ", focused.Select(r => ((TreeNodeViewModel)r.DataContext).Name))}、今の器か {(live is not null && focused.Count > 0 && ReferenceEquals(focused[^1], live))})");
    }

    private static void Press(TndFinder.App.Controls.FolderTree tree, Key key)
    {
        tree.PressKeyForHarness(key);
        Ui.Pump();
        Ui.WaitFor(30);
    }
}
