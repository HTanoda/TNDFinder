using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.ViewModels;
using TndFinder.Core.Tree;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-keys: ツリーのキーとマウスの押下 (feedback-3 H09。前の TreeView / TreeViewItem が自前で持っていた動きを、平らな一覧で同じに)。
/// キーは製品のキーの処理 (<c>FolderTree.PressKeyForHarness</c> = PreviewKeyDown と同じ処理) に渡し、本物のフォーカスは使わない
/// (<c>FocusRowOverride</c> で「フォーカスを頼まれた行」を控えて主張する)。修飾キーも差し替え (<c>ModifiersOverride</c>)。
/// 主張: → (閉じていれば開く / 開いていれば最初の子へ)、↓↑、← (閉じた子なら親へ / 開いていれば閉じる)、テンキーの + - *、Home / End、PageUp / PageDown
/// (<see cref="FlatTreeScroll.PageTarget"/>)、Ctrl + ↑ (選択を動かさずにスクロール)、端の行の ↑ (動かない)、キーの選択でアイコンと名前が見える所まで横に動く、
/// 行のダブルクリック (開閉) と 1 回の押下 (選ぶだけ)、右ボタンの押下 (選択を動かさない)、Enter (選んだ項目へ移動)。
/// </summary>
internal sealed class SidebarTreeKeysScene : IScene
{
    public string Name => "sidebar-tree-keys";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        var tree = TreeView(context);
        var vm = context.Main.Tree;
        var focused = new List<ListBoxItem>();
        tree.FocusRowOverride = r => focused.Add(r);
        var modifiers = ModifierKeys.None;
        tree.ModifiersOverride = () => modifiers;
        try
        {
            var top = FollowTo(context, PathOf(context, DeepLevels[0]));
            if (top is null)
            {
                return;
            }
            top.IsExpanded = false;
            Ui.Pump();

            // ---- → ----
            Press(tree, Key.Right);
            Ui.WaitUntil(() => top.IsLoaded, 10_000);
            Ui.Pump();
            Isolation.Check(top.IsExpanded && ReferenceEquals(vm.SelectedRow, top), $"→ (閉じている): 開く、選択はそのまま (開いた {top.IsExpanded}、選択 {vm.SelectedRow?.Name})");
            Press(tree, Key.Right);
            var first = top.Children[0];
            Isolation.Check(ReferenceEquals(vm.SelectedRow, first) && ReferenceEquals(vm.Selected, first) && focused.Count > 0 && ReferenceEquals(focused[^1].DataContext, first),
                $"→ (開いている): 最初の子へ移り、利用者の選択として記録し、その行にフォーカスを頼む (選択 {vm.SelectedRow?.Name}、記録 {vm.Selected?.Name}、頼まれた行 {(focused.Count > 0 ? ((TreeNodeViewModel)focused[^1].DataContext).Name : "なし")})");

            // ---- ↓ ↑ ----
            var at = vm.Rows.IndexOf(first);
            Press(tree, Key.Down);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, vm.Rows[at + 1]), $"↓: 次の行 ({vm.SelectedRow?.Name})");
            Press(tree, Key.Up);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, first), $"↑: 前の行 ({vm.SelectedRow?.Name})");

            // ---- ← ----
            Isolation.Check(!first.IsExpanded, "最初の子は閉じている");
            Press(tree, Key.Left);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, top), $"← (閉じた子): 親へ ({vm.SelectedRow?.Name})");
            Press(tree, Key.Left);
            Isolation.Check(!top.IsExpanded && ReferenceEquals(vm.SelectedRow, top), $"← (開いている): 閉じる、選択はそのまま (開いた {top.IsExpanded})");

            // ---- + - * ----
            Press(tree, Key.Add);
            Isolation.Check(top.IsExpanded, "テンキーの +: 開く");
            Press(tree, Key.Subtract);
            Isolation.Check(!top.IsExpanded, "テンキーの -: 閉じる");
            Press(tree, Key.Multiply);
            Ui.WaitUntil(() => top.Children.All(c => c.Kind != TreeNodeKind.Folder || c.IsLoaded), 10_000);
            Ui.Pump();
            Isolation.Check(top.IsExpanded && top.Children.Where(c => c.Kind == TreeNodeKind.Folder).All(c => c.IsExpanded),
                $"テンキーの *: 項目とその子をすべて開く ({string.Join(" / ", top.Children.Select(c => $"{c.Name}={c.IsExpanded}"))})");
            CheckRowsConsistent(context, "* のあと");
            // Ctrl + テンキーの * は開かない (前の TreeView と同じ。C7)
            top.IsExpanded = false;
            Ui.Pump();
            modifiers = ModifierKeys.Control;
            Press(tree, Key.Multiply);
            modifiers = ModifierKeys.None;
            Isolation.Check(!top.IsExpanded, $"Ctrl + テンキーの *: 開かない (開いた {top.IsExpanded})");
            top.IsExpanded = true;
            Ui.Pump();

            // ---- Home / End ----
            var sv = tree.Scroller!;
            Press(tree, Key.Home);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, vm.Rows[0]) && ReferenceEquals(focused[^1].DataContext, vm.Rows[0]), $"Home: 最初の行 ({vm.SelectedRow?.Name})");
            CheckRowInView(context, vm.Rows[0], "Home の行");
            Press(tree, Key.Up);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, vm.Rows[0]), "最初の行で ↑: 動かない");
            Press(tree, Key.End);
            var last = vm.Rows[^1];
            Isolation.Check(ReferenceEquals(vm.SelectedRow, last) && ReferenceEquals(focused[^1].DataContext, last), $"End: 最後の行 ({vm.SelectedRow?.Name}、行 {vm.Rows.Count})");
            CheckRowInView(context, last, "End の行");

            // ---- PageUp / PageDown ----
            foreach (var (key, down) in new[] { (Key.PageUp, false), (Key.PageUp, false), (Key.PageDown, true) })
            {
                var index = vm.Rows.IndexOf(vm.SelectedRow!);
                var expected = FlatTreeScroll.PageTarget(index, vm.Rows.Count, sv.VerticalOffset, tree.RowHeight, sv.ViewportHeight, down);
                Press(tree, key);
                Isolation.Check(vm.Rows.IndexOf(vm.SelectedRow!) == expected, $"{key}: 行 {index} → {vm.Rows.IndexOf(vm.SelectedRow!)} (式 {expected})");
                CheckRowInView(context, vm.SelectedRow!, $"{key} の行");
            }

            // ---- Ctrl + ↑: 選択を動かさずにスクロール ----
            var selected = vm.SelectedRow;
            var offset = sv.VerticalOffset;
            modifiers = ModifierKeys.Control;
            Press(tree, Key.Up);
            modifiers = ModifierKeys.None;
            Isolation.Check(ReferenceEquals(vm.SelectedRow, selected) && sv.VerticalOffset < offset - 0.5,
                $"Ctrl + ↑: 選択は動かず ({vm.SelectedRow?.Name})、上へスクロール ({offset:0.##} → {sv.VerticalOffset:0.##})");

            // ---- キーの選択の横の位置: アイコンと名前が見える所まで (前の TreeView と同じ) ----
            var longNode = FollowTo(context, PathOf(context, DeepLevels.Take(8).Append(LongName).ToArray()));
            if (longNode is not null)
            {
                sv.ScrollToHorizontalOffset(0);
                Ui.Pump();
                Press(tree, Key.Up);
                Press(tree, Key.Down);
                var row = Container(context, longNode);
                var content = Part<FrameworkElement>(row, "Content");
                var left = ViewportX(context, content);
                var right = left + content.ActualWidth;
                var fits = content.ActualWidth <= sv.ViewportWidth;
                Isolation.Check(ReferenceEquals(vm.SelectedRow, longNode) && (fits ? left >= -0.01 && right <= sv.ViewportWidth + 0.01 : Math.Abs(left) < 0.01) && sv.HorizontalOffset > 0,
                    $"キーで選んだ深い行: アイコンと名前が見える所まで横に動く (アイコンの左端 {left:0.##}、名前の右端 {right:0.##}、表示域 {sv.ViewportWidth:0.##}、横の位置 {sv.HorizontalOffset:0.##})");
            }

            // ---- マウスの押下 (行の器の処理。本物のフォーカスは差し替え) ----
            // 01_総務 の行を見える位置へ戻す (追従のやり直し。選んだ行は表示域の上端か下端に来るので、もう 1 行分の余白を取る)
            var parentNode = FollowTo(context, PathOf(context, DeepLevels[0])) ?? top;
            sv.ScrollToVerticalOffset(vm.Rows.IndexOf(parentNode) * tree.RowHeight - 3 * tree.RowHeight);
            Ui.Pump();
            var parentRow = Container(context, parentNode);
            var wasOpen = parentNode.IsExpanded;
            tree.PressRowForHarness(parentRow, parentNode, 1);
            Isolation.Check(ReferenceEquals(vm.SelectedRow, parentNode) && parentNode.IsExpanded == wasOpen && ReferenceEquals(focused[^1], parentRow),
                $"行の 1 回の押下: 選ぶ、開閉は変わらない、その行にフォーカスを頼む (選択 {vm.SelectedRow?.Name}、開いた {parentNode.IsExpanded})");
            tree.PressRowForHarness(parentRow, parentNode, 2);
            Isolation.Check(parentNode.IsExpanded != wasOpen, $"行のダブルクリック: 開閉する ({wasOpen} → {parentNode.IsExpanded})");
            tree.PressRowForHarness(parentRow, parentNode, 2);
            Ui.Pump();
            Isolation.Check(parentNode.IsExpanded == wasOpen, $"もう一度のダブルクリック: 元に戻る ({parentNode.IsExpanded})");

            // 右ボタンの押下は選択を動かさない (一覧の右クリックの選択を止める。ルーティング イベントで渡す。カーソルは動かさない)
            var other = vm.Rows[vm.Rows.IndexOf(parentNode) + 1];
            var otherRow = Container(context, other);
            var press = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = Mouse.PreviewMouseDownEvent, Source = otherRow };
            otherRow.RaiseEvent(press);
            Isolation.Check(press.Handled && ReferenceEquals(vm.SelectedRow, parentNode), $"右ボタンの押下: 受けて止め、選択は動かない (止めた {press.Handled}、選択 {vm.SelectedRow?.Name})");

            // ---- L7: Space と修飾つきの Enter はツリーが「処理済み」にしない (窓のほかの割り当てへ流れる)。一覧の選択も変えない ----
            var list = List(context);
            var source = System.Windows.PresentationSource.FromVisual(list);
            foreach (var (key, mods, label) in new[] { (Key.Space, ModifierKeys.None, "Space"), (Key.Space, ModifierKeys.Control, "Ctrl+Space"), (Key.Enter, ModifierKeys.Shift, "Shift+Enter") })
            {
                modifiers = mods;
                var before = list.SelectedItem;
                var target2 = Container(context, parentNode);
                var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target2.RaiseEvent(preview);
                var down = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
                if (!preview.Handled)
                {
                    target2.RaiseEvent(down);
                }
                Ui.Pump();
                Isolation.Check(!preview.Handled && !down.Handled && ReferenceEquals(list.SelectedItem, before),
                    $"L7 {label}: ツリーは処理済みにせず (プレビュー {preview.Handled}、キー {down.Handled})、一覧の選択も変えない ({(list.SelectedItem as TreeNodeViewModel)?.Name})");
            }
            modifiers = ModifierKeys.None;

            // ---- Enter: 選んだ項目へ移動 ----
            var target = top.Children.First(c => c.Kind == TreeNodeKind.Folder);
            target.IsSelected = true;
            Ui.Pump();
            Press(tree, Key.Enter);
            Ui.WaitUntil(() => string.Equals(context.Main.ActivePane?.ActiveTab?.IntendedPath, target.ParsingName, StringComparison.OrdinalIgnoreCase), 5_000);
            Isolation.Check(string.Equals(context.Main.ActivePane?.ActiveTab?.IntendedPath, target.ParsingName, StringComparison.OrdinalIgnoreCase),
                $"Enter: アクティブなタブが選んだ項目へ移る ({target.Name})");
            CheckRowsConsistent(context, "キーの確認のあと");
        }
        finally
        {
            tree.FocusRowOverride = null;
            tree.ModifiersOverride = null;
            Restore(context);
        }
    }

    private static void Press(TndFinder.App.Controls.FolderTree tree, Key key)
    {
        tree.PressKeyForHarness(key);
        Ui.Pump();
        Ui.WaitFor(30);
    }
}
