using System.Collections.Specialized;
using System.ComponentModel;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-hidden (0.2.4 Task 8、設計書 4.3・4.5、K05): 設定 <c>list.showHidden</c> が false のとき、ツリーは隠しフォルダーの行を出さない。
/// 節は読んだ子を全部持ち (<see cref="TreeNodeViewModel.AllChildren"/>)、平らな一覧には見える子 (<see cref="TreeNodeViewModel.Children"/>) だけを見せる。
/// 切り替えはフォルダーを読み直さず (<c>tree.enumerate</c> の回数を <see cref="TreeViewModel.LoadGateForHarness"/> で数える)、ほかの展開を保つ。
/// アクティブなタブが隠しフォルダーの中に居る間は、その行を (薄く) 出して選び、切り替えても消さない (Review Focus 5 の前半)。タブが離れたら消す。
/// (f) その間に親・祖父を「更新」しても、ふつうのフォルダーの道筋と同じ結果 (対照を同じ場面で測って比べる)。更新で無くなった隠しフォルダーの印は残らない。
/// 確認用のフォルダーは <see cref="SidebarChecks.EnsureTreeFixture"/> (<c>01_総務\隠し_設定</c> が隠しフォルダー) と、この場面が隠しフォルダーの中に作る 2 つ
/// (<c>内側_01</c> = 普通、<c>内側_隠し</c> = 隠し)。名前はすべて架空。ハーネスの共通の準備は「表示する」なので、この場面が false にして、finally で true に戻す。
/// </summary>
internal sealed class SidebarTreeHiddenScene : IScene
{
    private const string InnerPlain = "内側_01";
    private const string InnerHidden = "内側_隠し";

    public string Name => "sidebar-tree-hidden";

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        var hiddenPath = PathOf(context, DeepLevels[0], HiddenName);
        Directory.CreateDirectory(Path.Combine(hiddenPath, InnerPlain));
        var innerHiddenDir = Directory.CreateDirectory(Path.Combine(hiddenPath, InnerHidden));
        innerHiddenDir.Attributes |= FileAttributes.Hidden;

        var main = context.Main;
        var settings = main.Settings;
        var vm = main.Tree;
        if (!Isolation.Check(settings.List.ShowHidden && vm.LoadGateForHarness is null,
                $"ツリーの隠しフォルダー: ハーネスの共通の準備は「表示する」({settings.List.ShowHidden})、読み込みの差し込み口は空"))
        {
            return;
        }
        // 読み込み (tree.enumerate) の回数: 読み込みを始めるたびに呼ばれる口で数えるだけ (待たせない)
        var loads = 0;
        vm.LoadGateForHarness = _ =>
        {
            loads++;
            return null;
        };
        var expanded = new List<TreeNodeViewModel>();
        string? renameFrom = null;
        string? renameTo = null;
        void Toggle(bool show)
        {
            settings.List.ShowHidden = show;
            main.ApplyShowHidden();
            Ui.Pump();
            Ui.WaitFor(200);
        }
        void Expand(TreeNodeViewModel n)
        {
            n.IsExpanded = true;
            expanded.Add(n);
            Ui.WaitUntil(() => n.IsLoaded, 10_000);
            Ui.Pump();
        }

        try
        {
            // ---- 準備 (表示する): 2026年度 へ追従。別の枝 (2026年度 → 第1四半期) を 2 段開き、隠しフォルダーも開いておく ----
            var year = FollowTo(context, PathOf(context, DeepLevels[0], DeepLevels[1]));
            if (year is null)
            {
                return;
            }
            var parent = year.Parent!;
            var hidden = parent.AllChildren.SingleOrDefault(c => c.Name == HiddenName);
            if (!Isolation.Check(hidden is not null && parent.Children.Contains(hidden) && hidden.IsFaded,
                    $"準備: 表示するとき、隠しフォルダーは親の見える子 (薄い {hidden?.IsFaded})") || hidden is null)
            {
                return;
            }
            Expand(year);
            var quarter = year.Children.Single(c => c.Name == DeepLevels[2]);
            Expand(quarter);
            var meeting = quarter.Children.Single(c => c.Name == DeepLevels[3]);
            Expand(hidden);
            var innerHidden = hidden.AllChildren.SingleOrDefault(c => c.Name == InnerHidden);
            var innerPlain = hidden.AllChildren.SingleOrDefault(c => c.Name == InnerPlain);
            if (!Isolation.Check(innerHidden is not null && innerPlain is not null && hidden.Children.Contains(innerHidden),
                    $"準備: 隠しフォルダーの中の 2 つを読んだ ({string.Join(" / ", hidden.AllChildren.Select(c => c.Name))})")
                || innerHidden is null || innerPlain is null)
            {
                return;
            }
            year.IsSelected = true;
            Ui.Pump();
            CheckRowsConsistent(context, "準備");
            var rows = vm.Rows;
            var before = loads;

            // ---- (a) 非表示へ: 隠しフォルダーは親の見える子に無く、読んだ子の全部には在る ----
            Toggle(false);
            Isolation.Check(!parent.Children.Contains(hidden) && parent.AllChildren.Contains(hidden) && !rows.Contains(hidden),
                $"(a) 非表示: 「{HiddenName}」は見える子に無く ({parent.Children.Contains(hidden)})、読んだ子の全部に在り ({parent.AllChildren.Contains(hidden)})、行も無い ({rows.Contains(hidden)})");
            CheckRowsConsistent(context, "(a) 非表示へ切り替えたあと");
            Isolation.Check(!hidden.Children.Contains(innerHidden) && hidden.AllChildren.Contains(innerHidden) && hidden.Children.Contains(innerPlain),
                $"(a) 隠れた節 (読み込み済み) の子にも反映する: 「{InnerHidden}」は見える子に無い ({hidden.Children.Contains(innerHidden)})、「{InnerPlain}」は在る ({hidden.Children.Contains(innerPlain)})");

            // ---- (b) 展開は保たれ、読み直していない ----
            Isolation.Check(year.IsExpanded && quarter.IsExpanded && rows.Contains(quarter) && rows.Contains(meeting) && ReferenceEquals(vm.SelectedRow, year),
                $"(b) 別の枝は開いたまま (2026年度 {year.IsExpanded}、第1四半期 {quarter.IsExpanded}、04_会議 の行 {rows.Contains(meeting)})、選択は 2026年度 のまま ({vm.SelectedRow?.Name})");
            Isolation.Check(loads == before, $"(b) 切り替えの間の tree.enumerate は 0 回 ({loads - before} 回)");
            context.Shoot("off");

            // ---- (c) 表示へ戻す: 行が出て薄く描かれる。隠れていた節の子も新しい設定で並ぶ ----
            Toggle(true);
            Isolation.Check(parent.Children.Contains(hidden) && rows.Contains(hidden) && hidden.IsFaded && hidden.Children.Contains(innerHidden) && rows.Contains(innerHidden),
                $"(c) 表示へ戻す: 「{HiddenName}」の行が出て (行 {rows.Contains(hidden)})、薄い ({hidden.IsFaded})。中の「{InnerHidden}」も出る ({rows.Contains(innerHidden)})");
            CheckRowsConsistent(context, "(c) 表示へ戻したあと");
            ScrollTopTo(context, Math.Max(0, rows.IndexOf(hidden) - 2), 0);
            if (TreeView(context).ContainerFor(hidden) is { } hiddenItem)
            {
                CheckLabel(hiddenItem, "Tnd.Text3", "(c) 表示へ戻した隠しフォルダー");
            }
            else
            {
                Isolation.Check(false, "(c) 表示へ戻した隠しフォルダーの行の器がある");
            }
            Isolation.Check(loads == before && year.IsExpanded && quarter.IsExpanded,
                $"(c) 読み直していない ({loads - before} 回)、別の枝は開いたまま ({year.IsExpanded} / {quarter.IsExpanded})");
            context.Shoot("on");

            // ---- (d) 非表示のまま、タブを隠しフォルダーの中へ: その行が出て (薄い) 選ばれる ----
            Toggle(false);
            Isolation.Check(!rows.Contains(hidden), $"(d) 非表示: 行は無い ({rows.Contains(hidden)})");
            var followed = FollowTo(context, hiddenPath);
            Isolation.Check(ReferenceEquals(followed, hidden) && hidden.IsSelected && rows.Contains(hidden) && parent.Children.Contains(hidden) && hidden.IsFaded && hidden.ForcedVisible,
                $"(d) タブが隠しフォルダーの中: 行が出て ({rows.Contains(hidden)})、選ばれ ({hidden.IsSelected}、追従の選択 {followed?.Name})、薄い ({hidden.IsFaded})、道筋として出した ({hidden.ForcedVisible})");
            Isolation.Check(rows.Contains(innerPlain) && !rows.Contains(innerHidden),
                $"(d) 出した隠しフォルダーの中は設定どおり: 「{InnerPlain}」は出て ({rows.Contains(innerPlain)})、「{InnerHidden}」は出ない ({rows.Contains(innerHidden)})");
            context.Shoot("forced");

            // ---- (e) Review Focus 5 の前半: タブが隠しフォルダーの中に居る間に、切り替えを 2 回 → 行は消えず、選択も動かない ----
            var missing = 0;
            var moved = new List<string>();
            void OnRows(object? sender, NotifyCollectionChangedEventArgs e)
            {
                if (!rows.Contains(hidden))
                {
                    missing++;
                }
            }
            void OnTree(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(TreeViewModel.SelectedRow) && !ReferenceEquals(vm.SelectedRow, hidden))
                {
                    moved.Add(vm.SelectedRow?.Name ?? "(なし)");
                }
            }
            rows.CollectionChanged += OnRows;
            vm.PropertyChanged += OnTree;
            try
            {
                Toggle(true);
                Toggle(false);
            }
            finally
            {
                rows.CollectionChanged -= OnRows;
                vm.PropertyChanged -= OnTree;
            }
            Isolation.Check(missing == 0 && moved.Count == 0 && rows.Contains(hidden) && ReferenceEquals(vm.SelectedRow, hidden) && ReferenceEquals(vm.Selected, hidden),
                $"(e) 切り替え 2 回の間: 行は一度も消えず (消えた知らせ {missing} 回)、選択は動かない (動いた先 {(moved.Count == 0 ? "なし" : string.Join(" / ", moved))}、今 {vm.SelectedRow?.Name})");
            CheckRowsConsistent(context, "(e) 切り替え 2 回のあと");

            // ---- (d) の続き: タブがほかへ移ると、その行は消える ----
            var plain = FollowTo(context, PathOf(context, DeepLevels[0], PlainName));
            Isolation.Check(plain is not null && !rows.Contains(hidden) && !parent.Children.Contains(hidden) && !hidden.ForcedVisible,
                $"(d) タブがほかへ移ったあと: 「{HiddenName}」の行は消える (行 {rows.Contains(hidden)}、見える子 {parent.Children.Contains(hidden)}、道筋として出した印 {hidden.ForcedVisible})");
            CheckRowsConsistent(context, "(d) タブがほかへ移ったあと");

            // ---- (e2) 表示する設定でタブが隠しフォルダーの中に居るとき、非表示へ切り替えても行は消えず、選択も動かない ----
            Toggle(true);
            FollowTo(context, hiddenPath);
            missing = 0;
            moved.Clear();
            rows.CollectionChanged += OnRows;
            vm.PropertyChanged += OnTree;
            try
            {
                Toggle(false);
            }
            finally
            {
                rows.CollectionChanged -= OnRows;
                vm.PropertyChanged -= OnTree;
            }
            Isolation.Check(missing == 0 && moved.Count == 0 && rows.Contains(hidden) && ReferenceEquals(vm.SelectedRow, hidden),
                $"(e2) 表示する設定で中に居てから非表示へ: 行は消えず (消えた知らせ {missing} 回)、選択は動かない (動いた先 {(moved.Count == 0 ? "なし" : string.Join(" / ", moved))})");
            CheckRowsConsistent(context, "(e2) 非表示へ切り替えたあと");
            FollowTo(context, PathOf(context, DeepLevels[0], PlainName));
            Isolation.Check(!rows.Contains(hidden), $"(e2) タブがほかへ移ると行は消える ({rows.Contains(hidden)})");
            Isolation.Check(loads == before, $"この場面の切り替えと追従の間の tree.enumerate は 0 回 ({loads - before} 回)");

            // ---- (f) Review Focus 5: 非表示で、タブが隠しフォルダーの中に居る間に、祖先を「更新」(右クリックの「更新」と同じ TreeViewModel.Refresh) ----
            // 隠しフォルダーの道筋は、ふつうのフォルダーの道筋と同じ結果になる (行が在る・選択・展開・追従が走ったか)。ふつうのフォルダーを対照として同じ場面で測って比べる
            var parentPath = PathOf(context, DeepLevels[0]);
            var rootPath = TreeRoot(context);
            var plainPath = PathOf(context, DeepLevels[0], PlainName);
            // 木につながっているか (隠れている子も含めて、親の読んだ子の全部と最上位の列にたどれる)
            bool InTree(TreeNodeViewModel n)
            {
                for (; n.Parent is { } p; n = p)
                {
                    if (!p.AllChildren.Contains(n))
                    {
                        return false;
                    }
                }
                return vm.Roots.Contains(n);
            }
            TreeNodeViewModel? NodeAt(string p)
            {
                var stack = new Stack<TreeNodeViewModel>(vm.Roots);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    if (n.Kind == TreeNodeKind.Folder && string.Equals(n.ParsingName, p, StringComparison.OrdinalIgnoreCase))
                    {
                        return n;
                    }
                    foreach (var c in n.AllChildren)
                    {
                        stack.Push(c);
                    }
                }
                return null;
            }
            string Where(TreeNodeViewModel? n, string tabPath, string refreshed) =>
                n is null ? "なし"
                : string.Equals(n.ParsingName, tabPath, StringComparison.OrdinalIgnoreCase) ? "タブの場所"
                : string.Equals(n.ParsingName, refreshed, StringComparison.OrdinalIgnoreCase) ? "更新した節"
                : n.Name;
            (TreeNodeViewModel? Node, string Outcome) RefreshCase(string tabPath, string refreshPath, string? expandPath)
            {
                FollowTo(context, tabPath);
                var synced = 0;
                void OnSynced(object? sender, TreeNodeViewModel n) => synced++;
                vm.NodeSynced += OnSynced;
                try
                {
                    var target = NodeAt(refreshPath)!;
                    vm.Refresh(target);
                    Ui.WaitUntil(() => target.IsLoaded || !target.IsExpanded, 10_000);
                    Ui.Pump();
                    Ui.WaitFor(300);
                    var midExpanded = "";
                    if (expandPath is not null && NodeAt(expandPath) is { } mid)
                    {
                        // 祖先の「更新」は下の節を作り直す (閉じて、まだ読んでいない)。利用者が開き直したときの行を見る
                        midExpanded = $"、作り直した {mid.Name} は {(mid.IsExpanded ? "開いている" : "閉じている")}";
                        mid.IsExpanded = true;
                        Ui.WaitUntil(() => mid.IsLoaded, 10_000);
                        Ui.Pump();
                        Ui.WaitFor(300);
                    }
                    var node = NodeAt(tabPath);
                    var outcome = $"行 {(node is not null && rows.Contains(node) ? "在る" : "無い")}、選択 {Where(vm.SelectedRow, tabPath, refreshPath)}、" +
                                  $"展開 {(node is null ? "-" : node.IsExpanded ? "開いている" : "閉じている")}、追従 {synced} 回{midExpanded}";
                    return (node, outcome);
                }
                finally
                {
                    vm.NodeSynced -= OnSynced;
                }
            }
            foreach (var (label, refreshPath, expandPath) in new[] { ("親", parentPath, (string?)null), ("祖父", rootPath, (string?)parentPath) })
            {
                var control = RefreshCase(plainPath, refreshPath, expandPath);
                Console.WriteLine($"  info (f) 対照 (ふつうのフォルダー、{label}を更新): {control.Outcome}");
                var forced = RefreshCase(hiddenPath, refreshPath, expandPath);
                var same = control.Outcome.Replace(PlainName, HiddenName) == forced.Outcome;
                Isolation.Check(forced.Node is { } h && rows.Contains(h) && h.IsFaded && h.ForcedVisible && same,
                    $"(f) {label}を更新: 道筋の隠しフォルダーはふつうのフォルダーと同じ結果 (隠し: {forced.Outcome}、薄い {forced.Node?.IsFaded}、印 {forced.Node?.ForcedVisible} / 対照: {control.Outcome})");
                CheckRowsConsistent(context, $"(f) {label}を更新したあと");
                FollowTo(context, plainPath);
                Isolation.Check(forced.Node is { } h2 && !rows.Contains(h2) && !h2.ForcedVisible && vm.ForcedForHarness.Count == 0,
                    $"(f) {label}を更新したあと、タブがほかへ移ると行は消え、印は新しい節から倒れる (行 {forced.Node is { } h3 && rows.Contains(h3)}、印 {forced.Node?.ForcedVisible}、出している節 {vm.ForcedForHarness.Count} 個)");
            }

            // ---- (f) 更新のあとで道筋の隠しフォルダーが無くなっていた: 印は木から外れた節に残らない ----
            // タブの一覧が中を見ている間は名前を変えられないことがあるので、追従を止めてからタブを外へ移す (印は追従が走らないので残る)
            renameFrom = PathOf(context, DeepLevels[0], "隠し_改名前");
            renameTo = PathOf(context, DeepLevels[0], "隠し_改名後");
            if (Directory.Exists(renameTo))
            {
                Directory.Delete(renameTo);
            }
            Directory.CreateDirectory(renameFrom).Attributes |= FileAttributes.Hidden;
            var p0 = NodeAt(parentPath)!;
            vm.Refresh(p0);
            Ui.WaitUntil(() => p0.IsLoaded, 10_000);
            Ui.Pump();
            var gone = FollowTo(context, renameFrom);
            vm.FollowActiveTab = false;
            main.Service.Navigate(main.ActivePane!.ActiveTab!.Model, plainPath);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var markedBefore = gone is not null && gone.ForcedVisible && vm.ForcedForHarness.Contains(gone);
            Directory.Move(renameFrom, renameTo);
            vm.Refresh(p0);
            Ui.WaitUntil(() => p0.IsLoaded, 10_000);
            Ui.Pump();
            Ui.WaitFor(300);
            var renamed = p0.AllChildren.FirstOrDefault(c => c.Name == "隠し_改名後");
            Isolation.Check(markedBefore && vm.ForcedForHarness.All(InTree) && !vm.ForcedForHarness.Any(n => string.Equals(n.ParsingName, renameFrom, StringComparison.OrdinalIgnoreCase))
                    && renamed is not null && !rows.Contains(renamed),
                $"(f) 更新で道筋の隠しフォルダーが無くなった: 印は落ちる (前に印 {markedBefore}、出している節 {vm.ForcedForHarness.Count} 個、名前を変えた隠しフォルダーの行 {(renamed is not null && rows.Contains(renamed))})");
            CheckRowsConsistent(context, "(f) 道筋の隠しフォルダーが無くなったあと");
            vm.FollowActiveTab = true;
            Ui.WaitFor(300);
        }
        finally
        {
            vm.FollowActiveTab = true;
            if (renameTo is not null && Directory.Exists(renameTo))
            {
                try
                {
                    Directory.Delete(renameTo);
                }
                catch (IOException ex)
                {
                    Console.WriteLine($"  info 名前を変えた確認用のフォルダーを消せませんでした ({ex.GetType().Name})");
                }
            }
            if (renameFrom is not null && Directory.Exists(renameFrom))
            {
                Directory.Delete(renameFrom);
            }
            vm.LoadGateForHarness = null;
            // 後の場面は「表示する」を前提にしている
            settings.List.ShowHidden = true;
            main.ApplyShowHidden();
            for (var i = expanded.Count - 1; i >= 0; i--)
            {
                expanded[i].IsExpanded = false;
            }
            Ui.Pump();
            Restore(context);
        }
    }
}
