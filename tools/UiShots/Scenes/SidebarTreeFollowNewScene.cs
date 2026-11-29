using System.Collections.Specialized;
using System.ComponentModel;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;
using TndFinder.Core.Time;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-follow-new (0.2.4 Task 9、設計書 5.1・5.3、J15): ツリーの追従は、親を読み込んだあとに作られたフォルダーへも降りる。
/// 読み済みの親に次の区切りが無ければ、その親を 1 回だけ「突き合わせ」で読み直す (<c>TreeViewModel.ReconcileAsync</c>: 同じパスの節は同じインスタンスのまま残す)。
/// <list type="bullet">
/// <item>(a) 親を読んだあとに作ったフォルダー「あとから_01」へタブを移す → ツリーがそれを選ぶ (修正前は親を選ぶ)。突き合わせは 1 回。</item>
/// <item>(b) 同じ親の別の子を 2 段開いておく → 読み直しのあとも、同じインスタンスで開いたまま。</item>
/// <item>(c) Review Focus 5 の後半: 無いフォルダー「無い_01」のタブを、ほかのタブと行き来して 3 回表示 → 突き合わせは 1 回。30 秒を過ぎたら (場面の時計を進める) 1 回。
/// 親の行を「更新」したら、覚えが消えて 1 回。</item>
/// <item>(c2) 0.2.5 設計 6.2: 読み込みに失敗する親 (節ができてから消したフォルダー) の下のタブを 3 回表示 → その親の読み込みは 1 回 (修正前は 3 回)。
/// 行の「更新」のあとはまた読む。利用者がその行を開く操作は、覚えが新しくても読む。</item>
/// <item>(c3) 読み込みを差し込み口で待たせている間に、その行を「更新」した (読み込みの false は失敗ではない) → 覚えず、次の表示で読む。</item>
/// <item>(競合) 突き合わせが差し込み口で待っている間にタブが移った → 古い追従は何もしない (選ばない)。待っている間に親を「更新」した突き合わせの結果は捨てる。</item>
/// <item>(d) 設定は非表示、タブは隠しフォルダーの中: その親に突き合わせ → 道筋の行は消えず、選択も (同じインスタンスのまま) 動かない。</item>
/// <item>(e) 親の末尾が「…さらに」の節 (大きなフォルダー) では、読み直さずに今までどおり節を作って進む。</item>
/// </list>
/// 場面の枝 (<c>05_追従_&lt;テーマ&gt;</c>) は、ツリーの確認用のフォルダーの下にこの場面が作る (名前は架空)。最初の読み込みの数は
/// <see cref="TreeViewModel.LoadGateForHarness"/>、突き合わせは <see cref="TreeViewModel.ReconcileCount"/> と <see cref="TreeViewModel.ReconcileGateForHarness"/> で数える。
/// 30 秒の覚えの時刻は場面の時計 (<see cref="TreeViewModel.ClockForHarness"/>) で進める (30 秒待たない)。
/// </summary>
internal sealed class SidebarTreeFollowNewScene : IScene
{
    private const string Created = "あとから_01";
    private const string CreatedLater = "あとから_02";
    private const string Missing = "無い_01";

    public string Name => "sidebar-tree-follow-new";

    private sealed class SceneClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }

    /// <summary>読んだ子の全部の最後が「…さらに」。</summary>
    private static bool EndsMore(TreeNodeViewModel node) => node.AllChildren.Count > 0 && node.AllChildren[^1].Kind == TreeNodeKind.More;

    public void Run(SceneContext context)
    {
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        var main = context.Main;
        var vm = main.Tree;
        var service = main.Service;
        var settings = main.Settings;
        var branch = PathOf(context, "05_追従_" + context.Theme + (context.HighContrast ? "-hc" : ""));
        if (Directory.Exists(branch))
        {
            Directory.Delete(branch, recursive: true);
        }
        var keptPath = Path.Combine(branch, "既存_01");
        Directory.CreateDirectory(Path.Combine(keptPath, "段_1", "段_2"));
        Directory.CreateDirectory(Path.Combine(branch, "既存_02"));
        var createdPath = Path.Combine(branch, Created);
        var laterPath = Path.Combine(branch, CreatedLater);
        var missingPath = Path.Combine(branch, Missing);

        if (!Isolation.Check(settings.List.ShowHidden && vm.LoadGateForHarness is null && vm.ReconcileGateForHarness is null && vm.ClockForHarness is null,
                $"追従の読み直し: 共通の準備は「表示する」({settings.List.ShowHidden})、差し込み口は空"))
        {
            return;
        }
        // 最初の読み込み (仮の子だけの節を読む) と突き合わせを、始めるたびに控える (主張は外で)
        var loads = new List<string>();
        // (c3) だけが使う: この節の最初の読み込みを止める (null = 止めない)
        TreeNodeViewModel? loadHeldNode = null;
        TaskCompletionSource? loadHold = null;
        vm.LoadGateForHarness = n =>
        {
            loads.Add(n.ParsingName);
            return ReferenceEquals(n, loadHeldNode) ? loadHold?.Task : null;
        };
        var reconciled = new List<string>();
        TaskCompletionSource? hold = null;
        vm.ReconcileGateForHarness = n =>
        {
            reconciled.Add(n.ParsingName);
            return hold?.Task;
        };
        var clock = new SceneClock { UtcNow = new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero) };
        vm.ClockForHarness = clock;
        var expanded = new List<TreeNodeViewModel>();
        TabModel? extra = null;
        TabModel? failTab = null;
        var baseTab = main.ActivePane!.ActiveTab!.Model;
        bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        bool WaitSelected(string path)
        {
            var ok = Ui.WaitUntil(() => vm.Selected is { } s && Same(s.ParsingName, path), 10_000);
            Ui.WaitFor(300);
            return ok;
        }
        void Expand(TreeNodeViewModel n)
        {
            n.IsExpanded = true;
            expanded.Add(n);
            Ui.WaitUntil(() => n.IsLoaded, 10_000);
            Ui.Pump();
        }
        int LoadsOf(int from, string path) => loads.Skip(from).Count(p => Same(p, path));

        try
        {
            // ---- 準備: 場面の枝へ追従して開き、別の子 (既存_01 → 段_1) を 2 段開く ----
            var branchNode = FollowTo(context, branch);
            if (branchNode is null)
            {
                return;
            }
            Expand(branchNode);
            var kept = branchNode.AllChildren.SingleOrDefault(c => c.Name == "既存_01");
            var other = branchNode.AllChildren.SingleOrDefault(c => c.Name == "既存_02");
            if (!Isolation.Check(kept is not null && other is not null, $"準備: 場面の枝を読んだ ({string.Join(" / ", branchNode.AllChildren.Select(c => c.Name))})")
                || kept is null || other is null)
            {
                return;
            }
            Expand(kept);
            var step1 = kept.AllChildren.Single(c => c.Name == "段_1");
            Expand(step1);
            var step2 = step1.AllChildren.Single(c => c.Name == "段_2");
            CheckRowsConsistent(context, "準備");

            // ---- (a) 親を読んだあとでフォルダーを作り、タブをそこへ移す ----
            Directory.CreateDirectory(createdPath);
            var r0 = vm.ReconcileCount;
            var l0 = loads.Count;
            service.Navigate(baseTab, createdPath);
            var hit = WaitSelected(createdPath);
            var chosen = vm.Selected;
            Isolation.Check(hit && chosen is not null && Same(chosen.ParsingName, createdPath) && ReferenceEquals(chosen.Parent, branchNode),
                $"(a) 親を読んだあとに作った「{Created}」へタブを移す: ツリーはそのフォルダーを選ぶ (選択 {chosen?.Name})");
            Isolation.Check(vm.ReconcileCount - r0 == 1 && reconciled.Count > 0 && Same(reconciled[^1], branch) && loads.Count == l0,
                $"(a) 突き合わせの読み直しは親の 1 回 ({vm.ReconcileCount - r0} 回)、ほかの読み込みは 0 回 ({loads.Count - l0} 回)");

            // ---- (b) 別の子の 2 段の展開は、同じインスタンスのまま保たれる ----
            Isolation.Check(branchNode.AllChildren.Contains(kept) && branchNode.AllChildren.Contains(other) && kept.IsExpanded && kept.IsLoaded
                    && kept.AllChildren.Contains(step1) && step1.IsExpanded && step1.IsLoaded && step1.AllChildren.Contains(step2) && vm.Rows.Contains(step2),
                $"(b) 読み直しのあとも「既存_01」「段_1」は同じインスタンス (在る {branchNode.AllChildren.Contains(kept)} / {kept.AllChildren.Contains(step1)})、" +
                $"開いたまま ({kept.IsExpanded} / {step1.IsExpanded})、「段_2」の行が在る ({vm.Rows.Contains(step2)})");
            CheckRowsConsistent(context, "(b) 読み直しのあと");
            context.Shoot();

            // ---- (c) 無いフォルダーのタブを、ほかのタブと行き来して 3 回表示 → 突き合わせは 1 回 ----
            var pane = main.ActivePane!;
            extra = service.OpenTab(pane.Model, missingPath, activate: false);
            Ui.WaitUntil(() => pane.Tabs.Any(t => ReferenceEquals(t.Model, extra)), 5_000);
            var rc = vm.ReconcileCount;
            var lc = loads.Count;
            var stops = new List<string>();
            for (var i = 0; i < 3; i++)
            {
                service.ActivateTab(extra);
                WaitSelected(branch);
                stops.Add(vm.Selected?.Name ?? "(なし)");
                clock.UtcNow += TimeSpan.FromSeconds(5);
                service.ActivateTab(baseTab);
                WaitSelected(createdPath);
            }
            Isolation.Check(vm.ReconcileCount - rc == 1 && LoadsOf(lc, branch) == 0 && stops.All(s => s == branchNode.Name),
                $"(c) 無い「{Missing}」のタブを 3 回表示: 突き合わせは 1 回 ({vm.ReconcileCount - rc} 回)、親の最初の読み込みは 0 回 ({LoadsOf(lc, branch)} 回)、" +
                $"どれも親で止まる ({string.Join(" / ", stops)})");
            // 30 秒を過ぎた (場面の時計を進める) → もう 1 回だけ読み直す
            clock.UtcNow += TimeSpan.FromSeconds(31);
            var rx = vm.ReconcileCount;
            service.ActivateTab(extra);
            WaitSelected(branch);
            service.ActivateTab(baseTab);
            WaitSelected(createdPath);
            service.ActivateTab(extra);
            WaitSelected(branch);
            Isolation.Check(vm.ReconcileCount - rx == 1, $"(c) 30 秒を過ぎてから 2 回表示: 突き合わせは 1 回 ({vm.ReconcileCount - rx} 回)");
            // 親の行を「更新」(右クリックの「更新」と同じ入口) → 覚えが消え、次の表示で 1 回読み直す (時計は進めない = まだ 30 秒の内)
            service.ActivateTab(baseTab);
            WaitSelected(createdPath);
            vm.Refresh(branchNode);
            Ui.WaitUntil(() => branchNode.IsLoaded, 10_000);
            Ui.Pump();
            var rf = vm.ReconcileCount;
            service.ActivateTab(extra);
            WaitSelected(branch);
            Isolation.Check(vm.ReconcileCount - rf == 1, $"(c) 親の行を「更新」したあと 1 回表示: 突き合わせは 1 回 ({vm.ReconcileCount - rf} 回)");
            service.ActivateTab(baseTab);
            WaitSelected(createdPath);
            CheckRowsConsistent(context, "(c) のあと");

            // ---- (c2) 0.2.5 設計 6.2: 読み込みに失敗する親「失敗_01」の下のタブを、ほかのタブと行き来して 3 回表示 → その親の読み込みは 1 回 ----
            // 親は、枝を読み直して節ができてから (まだ読んでいない) フォルダーを消す。読むと列挙が失敗する (製品の本物の失敗の経路。差し替えではない)
            var failPath = Path.Combine(branch, "失敗_01");
            const string failSeg = "中_01";
            Directory.CreateDirectory(Path.Combine(failPath, failSeg));
            var prep = vm.ReconcileAsync(branchNode);
            Ui.WaitUntil(() => prep.IsCompleted, 10_000);
            Ui.Pump();
            var failNode = branchNode.AllChildren.SingleOrDefault(c => c.Name == "失敗_01");
            if (!Isolation.Check(failNode is { IsLoaded: false, IsLoading: false }, $"(c2) 準備: 枝の読み直しで「失敗_01」の節ができ、まだ読んでいない ({failNode?.IsLoaded})")
                || failNode is null)
            {
                return;
            }
            Directory.Delete(failPath, recursive: true);
            failTab = service.OpenTab(pane.Model, Path.Combine(failPath, failSeg), activate: false);
            Ui.WaitUntil(() => pane.Tabs.Any(t => ReferenceEquals(t.Model, failTab)), 5_000);
            void ShowFailTab()
            {
                service.ActivateTab(failTab!);
                WaitSelected(failPath);
            }
            void ShowBaseTab()
            {
                service.ActivateTab(baseTab);
                WaitSelected(createdPath);
            }
            var lf = loads.Count;
            var failStops = new List<string>();
            var failedAfterFirst = false;
            for (var i = 0; i < 3; i++)
            {
                ShowFailTab();
                Ui.WaitUntil(() => !failNode.IsLoading, 10_000);
                failStops.Add(vm.Selected?.Name ?? "(なし)");
                if (i == 0)
                {
                    // 1 回目の読み込みは本当に失敗した (読み込み済みにならない)
                    failedAfterFirst = !failNode.IsLoaded && failNode.HasDummyChild;
                }
                clock.UtcNow += TimeSpan.FromSeconds(5);
                ShowBaseTab();
            }
            Isolation.Check(failedAfterFirst && LoadsOf(lf, failPath) == 1 && failStops.All(s => s == failNode.Name)
                    && vm.FollowMissesForHarness.IsRecent(failNode.ParsingName, failSeg, vm.NowForHarness),
                $"(c2) 読み込みに失敗する「失敗_01」の下のタブを 3 回表示: その親の読み込みは 1 回 ({LoadsOf(lf, failPath)} 回。1 回目は失敗 {failedAfterFirst})、" +
                $"どれも親で止まる ({string.Join(" / ", failStops)})、覚えは (親, 「{failSeg}」) の組");
            // 行の「更新」のあとは、覚えが消えて、次の表示でまた読む (時計は進めない = まだ 30 秒の内)
            vm.Refresh(failNode);
            Ui.Pump();
            var lr = loads.Count;
            ShowFailTab();
            Ui.WaitUntil(() => !failNode.IsLoading, 10_000);
            Isolation.Check(LoadsOf(lr, failPath) == 1, $"(c2) 「失敗_01」の行を「更新」したあと 1 回表示: また読む ({LoadsOf(lr, failPath)} 回)");
            ShowBaseTab();
            // 利用者がその行を開く操作は、覚えが新しくても読む
            var recentBeforeOpen = vm.FollowMissesForHarness.IsRecent(failNode.ParsingName, failSeg, vm.NowForHarness);
            var lo = loads.Count;
            failNode.IsExpanded = true;
            Ui.WaitUntil(() => LoadsOf(lo, failPath) > 0 && !failNode.IsLoading, 10_000);
            Ui.Pump();
            Isolation.Check(recentBeforeOpen && LoadsOf(lo, failPath) == 1 && !failNode.IsLoaded && !failNode.IsExpanded,
                $"(c2) 覚えが新しい ({recentBeforeOpen}) 「失敗_01」の行を利用者が開く: 読む ({LoadsOf(lo, failPath)} 回)、失敗して閉じたまま ({failNode.IsExpanded})");

            // ---- (c3) 待っている間に親の行を「更新」された読み込み (失敗ではない) は覚えない: 次の表示でまた読む ----
            vm.Refresh(failNode);
            loadHeldNode = failNode;
            loadHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lh = loads.Count;
            service.ActivateTab(failTab);
            var held = Ui.WaitUntil(() => LoadsOf(lh, failPath) == 1, 10_000);
            vm.Refresh(failNode);
            loadHold.TrySetResult();
            loadHold = null;
            loadHeldNode = null;
            WaitSelected(failPath);
            Ui.WaitFor(300);
            Ui.Pump();
            var notedAfterRefresh = vm.FollowMissesForHarness.IsRecent(failNode.ParsingName, failSeg, vm.NowForHarness);
            ShowBaseTab();
            var ls = loads.Count;
            ShowFailTab();
            Ui.WaitUntil(() => !failNode.IsLoading, 10_000);
            Isolation.Check(held && !notedAfterRefresh && LoadsOf(ls, failPath) == 1,
                $"(c3) 読み込みを待たせている間に「失敗_01」の行を「更新」した: 覚えない (覚え {notedAfterRefresh}。待った {held})、次の表示で読む ({LoadsOf(ls, failPath)} 回)");
            ShowBaseTab();
            if (main.ActivePane is { } fp && fp.Tabs.Any(t => ReferenceEquals(t.Model, failTab)))
            {
                service.CloseTab(failTab);
            }
            failTab = null;
            CheckRowsConsistent(context, "(c3) のあと");

            // ---- (競合) 突き合わせが待っている間にタブが移る → 古い追従は選ばない ----
            Directory.CreateDirectory(laterPath);
            hold = new TaskCompletionSource();
            var gated = reconciled.Count;
            service.Navigate(baseTab, laterPath);
            var waiting = Ui.WaitUntil(() => reconciled.Count > gated, 10_000);
            var elsewhere = PathOf(context, DeepLevels[0]);
            service.Navigate(baseTab, elsewhere);
            WaitSelected(elsewhere);
            var synced = new List<string>();
            void OnSynced(object? sender, TreeNodeViewModel n) => synced.Add(n.Name);
            vm.NodeSynced += OnSynced;
            try
            {
                hold.TrySetResult();
                hold = null;
                Ui.WaitUntil(() => branchNode.AllChildren.Any(c => c.Name == CreatedLater), 10_000);
                Ui.WaitFor(500);
            }
            finally
            {
                vm.NodeSynced -= OnSynced;
            }
            Isolation.Check(waiting && vm.Selected is { } s1 && Same(s1.ParsingName, elsewhere) && synced.Count == 0 && branchNode.AllChildren.Any(c => c.Name == CreatedLater),
                $"(競合) 突き合わせが待っている間にタブが移った: 古い追従は何もしない (待った {waiting}、選択 {vm.Selected?.Name}、そのあとの追従の選択 {synced.Count} 回)、" +
                $"突き合わせ自体は子を足した ({branchNode.AllChildren.Any(c => c.Name == CreatedLater)})");
            // 待っている間に親を「更新」した突き合わせの結果は捨てる (読み込みの世代)
            hold = new TaskCompletionSource();
            gated = reconciled.Count;
            var stale = vm.ReconcileAsync(branchNode);
            var waiting2 = Ui.WaitUntil(() => reconciled.Count > gated, 10_000);
            vm.Refresh(branchNode);
            hold.TrySetResult();
            hold = null;
            Ui.WaitUntil(() => stale.IsCompleted && branchNode.IsLoaded, 10_000);
            Ui.Pump();
            Isolation.Check(waiting2 && stale.IsCompleted && !stale.Result && branchNode.IsLoaded && branchNode.AllChildren.Any(c => c.Name == CreatedLater),
                $"(競合) 待っている間に親を「更新」した突き合わせは捨てる (待った {waiting2}、結果 {(stale.IsCompleted ? stale.Result.ToString() : "未完")})、子は「更新」の読み込みのもの");
            CheckRowsConsistent(context, "(競合) のあと");

            // ---- (競合2) 修正 1 回目 F1: 無いフォルダーの突き合わせが待っている間にタブが移った → 読み直しの結果で覚える。
            // 30 秒の内にもう一度そのタブを表示しても、読み直さない (覚えるかは、追従が今も最新かではなく、読み直しの結果で決まる) ----
            var missing2 = Path.Combine(branch, "無い_02");
            hold = new TaskCompletionSource();
            gated = reconciled.Count;
            var rs = vm.ReconcileCount;
            service.Navigate(baseTab, missing2);
            var waiting3 = Ui.WaitUntil(() => reconciled.Count > gated, 10_000);
            service.Navigate(baseTab, elsewhere);
            WaitSelected(elsewhere);
            hold.TrySetResult();
            hold = null;
            Ui.WaitFor(500);
            Ui.Pump();
            service.Navigate(baseTab, missing2);
            WaitSelected(branch);
            Isolation.Check(waiting3 && vm.ReconcileCount - rs == 1 && vm.Selected is { } s3 && Same(s3.ParsingName, branch),
                $"(競合2) 無い「無い_02」の突き合わせの待ちの間にタブが移った: 30 秒の内にもう一度表示しても読み直さない (待った {waiting3}、突き合わせ {vm.ReconcileCount - rs} 回、選択 {vm.Selected?.Name})");
            service.Navigate(baseTab, createdPath);
            WaitSelected(createdPath);

            // ---- (d) 非表示で、タブが隠しフォルダーの中: その親に突き合わせ → 道筋の行は消えず、選択も動かない ----
            settings.List.ShowHidden = false;
            main.ApplyShowHidden();
            Ui.Pump();
            Ui.WaitFor(200);
            var hiddenPath = PathOf(context, DeepLevels[0], HiddenName);
            var hidden = FollowTo(context, hiddenPath);
            if (hidden is null)
            {
                return;
            }
            var hiddenParent = hidden.Parent!;
            var rows = vm.Rows;
            var selectedBefore = vm.SelectedRow;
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
                if (e.PropertyName == nameof(TreeViewModel.SelectedRow) && !ReferenceEquals(vm.SelectedRow, selectedBefore))
                {
                    moved.Add(vm.SelectedRow?.Name ?? "(なし)");
                }
            }
            var rd = vm.ReconcileCount;
            rows.CollectionChanged += OnRows;
            vm.PropertyChanged += OnTree;
            Task<bool> reconcile;
            try
            {
                reconcile = vm.ReconcileAsync(hiddenParent);
                Ui.WaitUntil(() => reconcile.IsCompleted, 10_000);
                Ui.Pump();
                Ui.WaitFor(200);
            }
            finally
            {
                rows.CollectionChanged -= OnRows;
                vm.PropertyChanged -= OnTree;
            }
            Isolation.Check(reconcile.IsCompleted && reconcile.Result && vm.ReconcileCount - rd == 1,
                $"(d) 隠しフォルダーの親に突き合わせ: 読み直した ({(reconcile.IsCompleted ? reconcile.Result.ToString() : "未完")}、{vm.ReconcileCount - rd} 回)");
            Isolation.Check(missing == 0 && rows.Contains(hidden) && hiddenParent.AllChildren.Contains(hidden) && hidden.ForcedVisible && vm.ForcedForHarness.Contains(hidden),
                $"(d) 道筋の隠しフォルダーの行は一度も消えない (消えた知らせ {missing} 回、行 {rows.Contains(hidden)})、同じ節のまま印が立っている ({hidden.ForcedVisible})");
            Isolation.Check(moved.Count == 0 && ReferenceEquals(selectedBefore, hidden) && ReferenceEquals(vm.SelectedRow, hidden) && ReferenceEquals(vm.Selected, hidden),
                $"(d) 選択は動かない (同じインスタンス {ReferenceEquals(vm.SelectedRow, hidden)}、動いた先 {(moved.Count == 0 ? "なし" : string.Join(" / ", moved))})");
            CheckRowsConsistent(context, "(d) のあと");

            // 突き合わせを 1 回、見張りつきで: 行の列の知らせのたびに見張る行が在るかを控え、選択の知らせを控える (主張は外で)
            (bool Ok, int Missing, List<string> Moved, TreeNodeViewModel? Before) Tracked(TreeNodeViewModel parentNode, TreeNodeViewModel watched)
            {
                var before = vm.SelectedRow;
                var gone = 0;
                var jumps = new List<string>();
                void OnRowsTracked(object? sender, NotifyCollectionChangedEventArgs e)
                {
                    if (!rows.Contains(watched))
                    {
                        gone++;
                    }
                }
                void OnTreeTracked(object? sender, PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(TreeViewModel.SelectedRow) && !ReferenceEquals(vm.SelectedRow, before))
                    {
                        jumps.Add(vm.SelectedRow?.Name ?? "(なし)");
                    }
                }
                rows.CollectionChanged += OnRowsTracked;
                vm.PropertyChanged += OnTreeTracked;
                try
                {
                    var t = vm.ReconcileAsync(parentNode);
                    Ui.WaitUntil(() => t.IsCompleted, 20_000);
                    Ui.Pump();
                    Ui.WaitFor(200);
                    return (t.IsCompletedSuccessfully && t.Result, gone, jumps, before);
                }
                finally
                {
                    rows.CollectionChanged -= OnRowsTracked;
                    vm.PropertyChanged -= OnTreeTracked;
                }
            }

            // ---- (d1)(d3) 修正 1 回目 F6: タブが場面の枝の隠しフォルダー「隠し_道」の中。兄弟を 2 つ足し、開いて中を読んだ兄弟を 1 つ消して突き合わせ ----
            var pathDir = Path.Combine(branch, "隠し_道");
            Directory.CreateDirectory(pathDir).Attributes |= FileAttributes.Hidden;
            var goneDir = Path.Combine(branch, "消す_01");
            Directory.CreateDirectory(Path.Combine(goneDir, "中_01"));
            // 準備は「更新」で読み直す (準備が突き合わせに頼らない: 突き合わせを壊す変異確認で、(d1) の主張まで届くように)
            vm.Refresh(branchNode);
            Ui.WaitUntil(() => branchNode.IsLoaded, 10_000);
            Ui.Pump();
            var pathNode = FollowTo(context, pathDir);
            if (pathNode is null || !ReferenceEquals(pathNode.Parent, branchNode))
            {
                Isolation.Check(false, $"(d1) 準備: タブを「隠し_道」へ ({pathNode?.Name})");
                return;
            }
            var goneNode = branchNode.AllChildren.Single(c => c.Name == "消す_01");
            Expand(goneNode);
            var goneInner = goneNode.AllChildren.Single(c => c.Name == "中_01");
            pathNode.IsSelected = true;
            Ui.Pump();
            Directory.CreateDirectory(Path.Combine(branch, "足す_01"));
            Directory.CreateDirectory(Path.Combine(branch, "足す_02"));
            Directory.Delete(goneDir, recursive: true);
            var d1 = Tracked(branchNode, pathNode);
            Isolation.Check(d1.Ok && d1.Missing == 0 && d1.Moved.Count == 0 && ReferenceEquals(d1.Before, pathNode) && ReferenceEquals(vm.SelectedRow, pathNode)
                    && rows.Contains(pathNode) && branchNode.AllChildren.Contains(pathNode) && pathNode.ForcedVisible,
                $"(d1) 兄弟を 2 つ足し 1 つ消した突き合わせ: 道筋の行は消えず (消えた知らせ {d1.Missing} 回、行 {rows.Contains(pathNode)})、選択は同じインスタンス " +
                $"({ReferenceEquals(vm.SelectedRow, pathNode)}、動いた先 {(d1.Moved.Count == 0 ? "なし" : string.Join(" / ", d1.Moved))})");
            Isolation.Check(branchNode.Children.Count(c => c.Name.StartsWith("足す_", StringComparison.Ordinal)) == 2
                    && rows.Count(r => ReferenceEquals(r.Parent, branchNode) && r.Name.StartsWith("足す_", StringComparison.Ordinal)) == 2
                    && !branchNode.AllChildren.Contains(goneNode) && !rows.Contains(goneNode),
                $"(d1) 足した 2 つの行が在り、消した「消す_01」は節も行も無い (節 {branchNode.AllChildren.Contains(goneNode)}、行 {rows.Contains(goneNode)})");
            Isolation.Check(!rows.Contains(goneInner) && !goneInner.IsSelected && !goneNode.IsSelected,
                $"(d3) 開いて中を読んでいた「消す_01」の下の行は消え ({rows.Contains(goneInner)})、その中に選択は残らない ({goneInner.IsSelected} / {goneNode.IsSelected})");
            CheckRowsConsistent(context, "(d1) のあと");

            // ---- (d2) 同じく兄弟を 51 個足して突き合わせ (1 件ずつではなく入れ替えの知らせになる枝) ----
            for (var i = 1; i <= 51; i++)
            {
                Directory.CreateDirectory(Path.Combine(branch, $"多_{i:000}"));
            }
            var d2 = Tracked(branchNode, pathNode);
            var many = branchNode.Children.Count(c => c.Name.StartsWith("多_", StringComparison.Ordinal));
            Console.WriteLine($"  info (d2) 入れ替えの間に道筋の行が列に無かった知らせ {d2.Missing} 回");
            Isolation.Check(d2.Ok && d2.Moved.Count == 0 && ReferenceEquals(vm.SelectedRow, pathNode) && ReferenceEquals(vm.Selected, pathNode)
                    && rows.Contains(pathNode) && branchNode.AllChildren.Contains(pathNode) && pathNode.ForcedVisible && many == 51
                    && rows.Count(r => ReferenceEquals(r.Parent, branchNode) && r.Name.StartsWith("多_", StringComparison.Ordinal)) == 51,
                $"(d2) 兄弟を 51 個足した突き合わせ: 選択は同じインスタンス ({ReferenceEquals(vm.SelectedRow, pathNode)}、動いた先 {(d2.Moved.Count == 0 ? "なし" : string.Join(" / ", d2.Moved))})、" +
                $"道筋の行が在る ({rows.Contains(pathNode)})、足した行 {many} 個");
            CheckRowsConsistent(context, "(d2) のあと");

            // ---- (f) 修正 1 回目 F3: 選択中の節・その祖先が、読み直しで隠しフォルダーになった (設定は非表示) → 行は消えず、選択も動かない ----
            var plainA = Path.Combine(branch, "普通_A");
            var innerA = Path.Combine(plainA, "中_A");
            Directory.CreateDirectory(innerA);
            var plainB = Path.Combine(branch, "普通_B");
            Directory.CreateDirectory(plainB);
            var selA = FollowTo(context, innerA);
            var nodeA = selA?.Parent;
            if (selA is null || nodeA is null || !ReferenceEquals(nodeA.Parent, branchNode) || nodeA.IsHiddenItem)
            {
                Isolation.Check(false, $"(f) 準備: タブを「普通_A\\中_A」へ ({selA?.Name})");
                return;
            }
            new DirectoryInfo(plainA).Attributes |= FileAttributes.Hidden;
            var fa = Tracked(branchNode, nodeA);
            Isolation.Check(fa.Ok && fa.Missing == 0 && fa.Moved.Count == 0 && ReferenceEquals(vm.SelectedRow, selA) && rows.Contains(nodeA) && rows.Contains(selA)
                    && nodeA.IsHiddenItem && nodeA.ForcedVisible && vm.ForcedForHarness.Contains(nodeA),
                $"(f) 祖先「普通_A」が隠しフォルダーになった突き合わせ: 行は消えず (消えた知らせ {fa.Missing} 回、行 {rows.Contains(nodeA)})、選択は動かない " +
                $"({ReferenceEquals(vm.SelectedRow, selA)}、動いた先 {(fa.Moved.Count == 0 ? "なし" : string.Join(" / ", fa.Moved))})、道筋の印 ({nodeA.ForcedVisible})");
            CheckRowsConsistent(context, "(f) 祖先のあと");
            var nodeB = FollowTo(context, plainB);
            Isolation.Check(nodeB is not null && !rows.Contains(nodeA) && !nodeA.ForcedVisible,
                $"(f) タブがほかへ移ると「普通_A」の行は消え、印は倒れる (行 {rows.Contains(nodeA)}、印 {nodeA.ForcedVisible})");
            if (nodeB is null)
            {
                return;
            }
            new DirectoryInfo(plainB).Attributes |= FileAttributes.Hidden;
            var fb = Tracked(branchNode, nodeB);
            Isolation.Check(fb.Ok && fb.Missing == 0 && fb.Moved.Count == 0 && ReferenceEquals(vm.SelectedRow, nodeB) && rows.Contains(nodeB) && nodeB.ForcedVisible,
                $"(f) 選択中の「普通_B」自身が隠しフォルダーになった突き合わせ: 行は消えず (消えた知らせ {fb.Missing} 回)、選択は動かない (動いた先 {(fb.Moved.Count == 0 ? "なし" : string.Join(" / ", fb.Moved))})");
            CheckRowsConsistent(context, "(f) 自身のあと");

            // ---- (h) 修正 1 回目 F4: 子を 1 件ずつ変えている最中の知らせの中で、同じ節の見える子を変える頼みが来ても、外側が終わってから行う ----
            var nested = 0;
            void OnBranchChildren(object? sender, NotifyCollectionChangedEventArgs e)
            {
                if (nested++ == 0)
                {
                    // 見える子が変わる頼み (隠しフォルダーを出す)。外側の 1 件ずつの変更の途中
                    branchNode.ApplyVisibility(true);
                }
            }
            Directory.CreateDirectory(Path.Combine(branch, "足す_03"));
            var deferredBefore = branchNode.DeferredChangesForHarness;
            ((INotifyCollectionChanged)branchNode.Children).CollectionChanged += OnBranchChildren;
            Task<bool> nestedTask;
            try
            {
                nestedTask = vm.ReconcileAsync(branchNode);
                Ui.WaitUntil(() => nestedTask.IsCompleted, 20_000);
                Ui.Pump();
            }
            finally
            {
                ((INotifyCollectionChanged)branchNode.Children).CollectionChanged -= OnBranchChildren;
            }
            var visibleNow = branchNode.AllChildren.Where(c => TndFinder.Core.Tree.TreeChildVisibility.IsVisible(true, c.IsHiddenItem, c.ForcedVisible)).ToList();
            Isolation.Check(nestedTask.IsCompletedSuccessfully && nestedTask.Result && branchNode.DeferredChangesForHarness > deferredBefore
                    && branchNode.Children.SequenceEqual(visibleNow) && branchNode.Children.Any(c => c.Name == "足す_03"),
                $"(h) 変更の知らせの中の入れ子の頼みはあとへ回り (回した {branchNode.DeferredChangesForHarness - deferredBefore} 件、例外 {(nestedTask.IsFaulted ? nestedTask.Exception!.InnerException!.GetType().Name : "なし")})、" +
                $"終わったときの見える子は読んだ子の全部と今の条件に一致 ({branchNode.Children.SequenceEqual(visibleNow)})");
            CheckRowsConsistent(context, "(h) のあと");
            branchNode.ApplyVisibility(false);
            Ui.Pump();
            CheckRowsConsistent(context, "(h) 非表示に戻したあと");

            settings.List.ShowHidden = true;
            main.ApplyShowHidden();
            Ui.Pump();

            // ---- (e) 親の末尾が「…さらに」: 読み直さずに、今までどおりパスから節を作って進む ----
            var re = vm.ReconcileCount;
            var beyond = FollowTo(context, PathOf(context, BigName, BigChild(2004)));
            Isolation.Check(beyond is not null && beyond.Attributes is null && beyond.Parent!.AllChildren[^1].Kind == TreeNodeKind.More && vm.ReconcileCount == re,
                $"(e) 「…さらに」の親: 突き合わせずに節を作って進む (選択 {beyond?.Name}、属性 {(beyond?.Attributes is null ? "なし" : "あり")}、突き合わせ {vm.ReconcileCount - re} 回)");

            // ---- (g) 修正 1 回目 F2: 上限 (2000) より少なかった親が、読み直しの前に上限を超えた ----
            // 1999 個の子 (件_0101〜件_2099) を読み、最後の 件_2099 を開いて中を選ぶ。そのあと前に 2 つ (件_0001・件_0002) と、列の外に 件_3000 を作る (計 2002 個)。
            // 列挙は先頭 2000 個 (〜件_2098) で切られるので、件_2099 と 件_3000 は切られた列の外。消えたのではない
            var limitRoot = PathOf(context, "06_上限_" + context.Theme + (context.HighContrast ? "-hc" : ""));
            if (Directory.Exists(limitRoot))
            {
                Directory.Delete(limitRoot, recursive: true);
            }
            var made = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 101; i <= 2099; i++)
            {
                Directory.CreateDirectory(Path.Combine(limitRoot, $"件_{i:0000}"));
            }
            Directory.CreateDirectory(Path.Combine(limitRoot, "件_2099", "内_01"));
            Console.WriteLine($"  info (g) 1999 個のフォルダーを作るのに {made.ElapsedMilliseconds} ms");
            var zInner = FollowTo(context, Path.Combine(limitRoot, "件_2099", "内_01"));
            var z = zInner?.Parent;
            var limitNode = z?.Parent;
            if (zInner is null || z is null || limitNode is null || EndsMore(limitNode) || limitNode.AllChildren.Count != 1999)
            {
                Isolation.Check(false, $"(g) 準備: 1999 個の親を読み、件_2099 の中を選んだ (子 {limitNode?.AllChildren.Count}、さらに {(limitNode is null ? "-" : EndsMore(limitNode).ToString())})");
                return;
            }
            expanded.Add(limitNode);
            expanded.Add(z);
            Directory.CreateDirectory(Path.Combine(limitRoot, "件_0001"));
            Directory.CreateDirectory(Path.Combine(limitRoot, "件_0002"));
            var outside = Path.Combine(limitRoot, "件_3000");
            Directory.CreateDirectory(outside);
            var rg = vm.ReconcileCount;
            service.Navigate(baseTab, outside);
            var reached = WaitSelected(outside);
            var picked = vm.Selected;
            Isolation.Check(reached && picked is not null && ReferenceEquals(picked.Parent, limitNode) && picked.Attributes is null && vm.ReconcileCount - rg == 1,
                $"(g) 上限を超えた親の、切られた列の外の「件_3000」へタブを移す: 1 回読み直し ({vm.ReconcileCount - rg} 回)、パスから節を作って選ぶ (選択 {picked?.Name}、属性 {(picked?.Attributes is null ? "なし" : "あり")})");
            Isolation.Check(limitNode.AllChildren.Contains(z) && z.IsExpanded && z.AllChildren.Contains(zInner) && rows.Contains(zInner)
                    && EndsMore(limitNode) && limitNode.Children[^1].Kind == TreeNodeKind.More && limitNode.AllChildren.Count == 2003,
                $"(g) 列の外の「件_2099」は同じ節のまま開いて中を持ち (節 {limitNode.AllChildren.Contains(z)}、開いている {z.IsExpanded}、中の行 {rows.Contains(zInner)})、" +
                $"「…さらに」は両方の列の最後 ({EndsMore(limitNode)} / {limitNode.Children[^1].Kind})、節の数 {limitNode.AllChildren.Count} (1999 + 足した 2 + パスから 1 + さらに 1 = 2003)");
            Isolation.Check(!vm.FollowMissesForHarness.IsRecent(limitRoot, "件_3000", vm.NowForHarness),
                "(g) 切られた列の外に居ただけの「件_3000」は「見つからなかった」と覚えない");
            CheckRowsConsistent(context, "(g) 列の外へ追従したあと");
            // 列の外の節の中を選んだまま、もう一度突き合わせ → 何も外れず、選択は動かない
            zInner.IsSelected = true;
            Ui.Pump();
            var g2 = Tracked(limitNode, zInner);
            Isolation.Check(g2.Ok && g2.Moved.Count == 0 && ReferenceEquals(vm.SelectedRow, zInner) && limitNode.AllChildren.Contains(z) && limitNode.AllChildren.Count == 2003 && EndsMore(limitNode),
                $"(g) 列の外の「件_2099」の中を選んで突き合わせ: 選択は動かず (動いた先 {(g2.Moved.Count == 0 ? "なし" : string.Join(" / ", g2.Moved))})、節の数は増えない ({limitNode.AllChildren.Count})");
            CheckRowsConsistent(context, "(g) 突き合わせのあと");
        }
        finally
        {
            hold?.TrySetResult();
            loadHold?.TrySetResult();
            vm.LoadGateForHarness = null;
            vm.ReconcileGateForHarness = null;
            vm.ClockForHarness = null;
            if (!settings.List.ShowHidden)
            {
                // 後の場面は「表示する」を前提にしている
                settings.List.ShowHidden = true;
                main.ApplyShowHidden();
            }
            if (extra is not null)
            {
                service.ActivateTab(baseTab);
                if (main.ActivePane is { } p && p.Tabs.Any(t => ReferenceEquals(t.Model, extra)))
                {
                    service.CloseTab(extra);
                }
            }
            if (failTab is not null)
            {
                service.ActivateTab(baseTab);
                if (main.ActivePane is { } p && p.Tabs.Any(t => ReferenceEquals(t.Model, failTab)))
                {
                    service.CloseTab(failTab);
                }
            }
            for (var i = expanded.Count - 1; i >= 0; i--)
            {
                expanded[i].IsExpanded = false;
            }
            Ui.Pump();
            Restore(context);
        }
    }
}
