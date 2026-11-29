using System.IO;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Tree;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-paths: ハーネスが通っていなかったツリーの経路 (Task 4 のレビュー R2・C3・R4・R6)。
/// <list type="bullet">
/// <item>R2: 表示域のいちばん上の行のあるフォルダーを「更新」しても、同じ場所の新しい行が同じ位置に残る (親の行が上端へ跳ばない)。</item>
/// <item>C3: 一覧の選択を外から変える (読み上げソフトと同じ経路: Selector の SelectedItem) と、項目の選択と利用者の選択の記録が移る。追従の選択は一覧の選択に合う。</item>
/// <item>R4: ツリーを隠している間に上の行が変わっても、出したときに選択中の行が見える位置にある。</item>
/// <item>ドライブが抜けると、その下の選択は最初の項目 (PC) へ移る (前の TreeView と同じ)。</item>
/// <item>開いたままのお気に入りの節を作り直す (「更新」と同じ経路) と、行の列が木と同じで、選んでいたお気に入りの選択は見出しへ移る。</item>
/// <item>追従が上限 2000 の外 (「さらに N 件」の残り) のフォルダーへ: 項目を 1 つ足して選び、見える位置へ。</item>
/// </list>
/// </summary>
internal sealed class SidebarTreePathsScene : IScene
{
    public string Name => "sidebar-tree-paths";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var vm = context.Main.Tree;
        var catalog = context.Main.Services!.DriveCatalog;
        var source = catalog.Source;
        try
        {
            // ---- 追従が「さらに」の残りへ ----
            var beyond = FollowTo(context, PathOf(context, BigName, BigChild(2003)));
            if (beyond is null)
            {
                return;
            }
            var big = beyond.Parent!;
            Isolation.Check(big.Children.IndexOf(beyond) == 2000 && big.Children[^1].Kind == TreeNodeKind.More && beyond.Attributes is null,
                $"上限の外のフォルダー: 「さらに」の前に 1 つ足して選んだ (位置 {big.Children.IndexOf(beyond)}、子 {big.Children.Count})");

            // ---- R2: 上端の行のあるフォルダーを「更新」----
            var inside = big.Children[100];
            ScrollTopTo(context, vm.Rows.IndexOf(inside), 7);
            var y0 = RowY(context, inside);
            vm.Refresh(big);
            Ui.WaitUntil(() => big.IsLoaded, 10_000);
            Ui.Pump();
            Ui.WaitFor(150);
            var same = big.Children.FirstOrDefault(c => c.Name == inside.Name);
            var y1 = same is null ? double.NaN : RowY(context, same);
            Isolation.Check(same is not null && !ReferenceEquals(same, inside) && Math.Abs(y0 + 7) < 0.01 && Math.Abs(y1 - y0) < 0.01,
                $"R2 上端の行のあるフォルダーを更新: 同じ場所の新しい行が同じ位置 ({y0:0.##} → {y1:0.##})");
            CheckRowsConsistent(context, "R2 のあと");

            // ---- L5: 列の終わり近くのフォルダーを「更新」(仮の子に戻って列が短くなり、位置が端で切り詰められる) ----
            // 列の最後はドライブ C: の最後の子フォルダーの下。それを開いて、列の終わりまでスクロールし、上端の行がその子のどれかである状態で「更新」する
            // (読むのは実在のフォルダーの名前だが、出力には名前を書かない)
            var drive = vm.Roots.Last();
            var lastFolder = drive.Children.LastOrDefault(c => c.Kind == TreeNodeKind.Folder);
            if (lastFolder is not null)
            {
                lastFolder.IsExpanded = true;
                Ui.WaitUntil(() => lastFolder.IsLoaded, 10_000);
                Ui.Pump();
                var svEnd = TreeView(context).Scroller!;
                svEnd.ScrollToBottom();
                Ui.Pump();
                Ui.WaitFor(100);
                var (topIndex, rem) = FlatTreeScroll.TopRow(svEnd.VerticalOffset, TreeView(context).RowHeight);
                var topRow = vm.Rows[topIndex];
                var usable = lastFolder.Children.Count >= 30 && ReferenceEquals(topRow.Parent, lastFolder);
                if (usable)
                {
                    var yTop0 = RowY(context, topRow);
                    // 読み込みを止めて、短くなった列の配置 (端での切り詰め) を先に済ませる (遅い読み込みと同じ順)
                    var hold = new TaskCompletionSource();
                    vm.LoadGateForHarness = n => ReferenceEquals(n, lastFolder) ? hold.Task : null;
                    vm.Refresh(lastFolder);
                    Ui.Pump();
                    Ui.WaitFor(300);
                    hold.TrySetResult();
                    vm.LoadGateForHarness = null;
                    Ui.WaitUntil(() => lastFolder.IsLoaded, 10_000);
                    Ui.Pump();
                    Ui.WaitFor(150);
                    var again = lastFolder.Children.FirstOrDefault(c => string.Equals(c.ParsingName, topRow.ParsingName, StringComparison.OrdinalIgnoreCase));
                    var yTop1 = again is null ? double.NaN : RowY(context, again);
                    Isolation.Check(again is not null && Math.Abs(yTop1 - yTop0) < 0.01,
                        $"L5 列の終わり近くのフォルダーを更新: 上端にあった行 (同じ場所の新しい行) が同じ位置 ({yTop0:0.##} → {yTop1:0.##})");
                }
                else
                {
                    Console.WriteLine($"  info L5: この PC の C: の最後のフォルダーは子が少ない ({lastFolder.Children.Count}) か上端が別の行で、確かめられない");
                }
                lastFolder.IsExpanded = false;
                Ui.Pump();
            }

            // ---- C3: 一覧の選択を外から変える ----
            var other = big.Children[102];
            Ui.Pump();
            List(context).SelectedItem = other;
            Ui.Pump();
            Isolation.Check(ReferenceEquals(vm.SelectedRow, other) && other.IsSelected && ReferenceEquals(vm.Selected, other),
                $"C3 一覧の選択を外から変えると、項目の選択と利用者の選択の記録が移る (選択 {vm.SelectedRow?.Name}、記録 {vm.Selected?.Name})");
            // L6: 一覧の側で選択を外す (読み上げソフトの「選択を外す」と同じ経路) → 一覧の選択はモデルの節へ戻る。利用者の選択としては数えない
            var recorded = vm.Selected;
            List(context).SelectedItem = null;
            Ui.Pump();
            Isolation.Check(ReferenceEquals(List(context).SelectedItem, other) && other.IsSelected && ReferenceEquals(vm.SelectedRow, other) && ReferenceEquals(vm.Selected, recorded),
                $"L6 一覧の選択を外すと、一覧の選択はモデルの節へ戻る (一覧 {(List(context).SelectedItem as TreeNodeViewModel)?.Name ?? "なし"}、モデル {vm.SelectedRow?.Name})");
            var followed = FollowTo(context, PathOf(context, DeepLevels[0]));
            Isolation.Check(followed is not null && ReferenceEquals(List(context).SelectedItem, followed),
                $"C3 追従の選択には一覧の選択が合う ({(List(context).SelectedItem as TreeNodeViewModel)?.Name})");

            // ---- R4: 隠している間に上の行が変わる ----
            vm.FollowActiveTab = false;
            var keep = big.Children[150];
            keep.IsSelected = true;
            var sv = TreeView(context).Scroller!;
            var keepIndex = vm.Rows.IndexOf(keep);
            sv.ScrollToVerticalOffset((keepIndex + 1) * TreeView(context).RowHeight - sv.ViewportHeight + 1);
            Ui.Pump();
            context.Window.SetSideMode("Favorites");
            Ui.Pump();
            var favorites = vm.FavoritesNode;
            for (var i = 0; i < 3; i++)
            {
                favorites.IsExpanded = !favorites.IsExpanded;
                Ui.Pump();
            }
            context.Window.SetSideMode("Tree");
            Ui.Pump();
            Ui.WaitFor(300);
            CheckRowInView(context, keep, "R4 隠している間に上の行が変わったあと、出したときの選択中の行");
            vm.FollowActiveTab = true;

            // ---- 開いたままのお気に入りの節の作り直し ----
            favorites.IsExpanded = true;
            Ui.Pump();
            if (favorites.Children.Count > 0)
            {
                favorites.Children[0].IsSelected = true;
                vm.Refresh(favorites);
                Ui.Pump();
                Isolation.Check(favorites.IsSelected, $"開いたままのお気に入りの節を作り直すと、選んでいたお気に入りの選択は見出しへ移る (選択 {vm.SelectedRow?.Name})");
            }
            CheckRowsConsistent(context, "お気に入りの作り直しのあと");

            // ---- ドライブが抜ける ----
            catalog.Source = () => new List<DriveEntry> { new(@"C:\", DriveType.Fixed, "ローカル ディスク"), new(@"Q:\", DriveType.Network, "共有") };
            catalog.Refresh();
            Ui.WaitUntil(() => vm.Roots.Any(r => r.ParsingName == @"Q:\"), 10_000);
            var q = vm.Roots.Single(r => r.ParsingName == @"Q:\");
            q.IsSelected = true;
            catalog.Source = source;
            catalog.Refresh();
            Ui.WaitUntil(() => vm.Roots.All(r => r.ParsingName != @"Q:\"), 10_000);
            Ui.Pump();
            Isolation.Check(vm.PcNode.IsSelected && ReferenceEquals(vm.Selected, vm.PcNode),
                $"ドライブが抜けると、その選択は最初の項目 (PC) へ移る (選択 {vm.SelectedRow?.Name}、記録 {vm.Selected?.Name})");
            CheckRowsConsistent(context, "ドライブが抜けたあと");
        }
        finally
        {
            catalog.Source = source;
            vm.FollowActiveTab = true;
            Restore(context);
        }
    }

    private static double RowY(SceneContext context, TreeNodeViewModel node) =>
        TreeView(context).ContainerFor(node) is { } item ? ViewportY(context, item) : double.NaN;
}
