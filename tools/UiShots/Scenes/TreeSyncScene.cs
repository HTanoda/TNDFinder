using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Shell;
using static UiShots.Scenes.SidebarChecks;

namespace UiShots.Scenes;

/// <summary>
/// sidebar-tree-sync (0.2.5 Task 6、設計書 3.3・3.4、L04): タブの一覧が受け取った中身と、ツリーのその行 (読み込み済み) の子が食い違ったら、ツリーはその行を
/// 突き合わせで読み直す。食い違わなければ読まない。自分の操作の行き先がどのタブにも表示されていなければ、操作のあとにその行を直接突き合わせる。
/// <list type="bullet">
/// <item>(1) タブで「2026」を表示し、新しいフォルダー「納品」を作る → ツリーの「2026」の下に行が出る。「資料室」の展開・「見積」の行のインスタンス・ツリーの選択は変わらない。</item>
/// <item>(2) タブで「見積」を消す → 行が消える。(3) タブで「請求」を「請求-済」に変える → 古い行が消えて新しい行が出る。選んでいた「請求」が外れたので、選択は「2026」の行
/// (アクティブなタブは動かない)。</item>
/// <item>(4) ファイルだけを作って読み直す → ツリーの読み取りは 0 回。</item>
/// <item>(5) ツリーの読み取りだけが在るフォルダーを 1 つ返さない (差し込み口 <see cref="TreeViewModel.TreeReadSkipsForHarness"/>) → 一覧を 3 回読み直しても突き合わせは 1 回。
/// 行の「更新」のあと、次の読み直しでまた 1 回。</item>
/// <item>(6) ツリーを隠して (左をお気に入りの表示) フォルダーを作る → 読み取り 0 回、控え 1。ツリーを表示すると行が出て、控えは 0。</item>
/// <item>(7) 「2026」の行が読み込み済みでないとき・大きなフォルダーの行 (末尾が「…さらに」) では、読み取り 0 回。</item>
/// <item>(8) どのタブにも表示されていない「資料室」へ、<see cref="MainViewModel.RefreshFoldersAfterOperation"/> を通る作成 → 行が出る。</item>
/// <item>(9) 「デスクトップ」の実パス (架空のデスクトップ) を表示するタブで作る → 「デスクトップ」の行の下に出る。</item>
/// <item>(10) 新しく作ったフォルダーへすぐタブを移す → 追従がその行を選ぶ (「見つからなかった」の 30 秒の覚えで止まらない)。</item>
/// <item>(11) 根が切断中 (差し込み口 <see cref="TreeViewModel.RootDownForHarness"/>) のときは、一覧の側でもドロップの側でも何もしない。</item>
/// <item>(修正 4) 読み直しを、結果を当てたあと・終わりの受けの前で止め (<see cref="TreeViewModel.SettleGateForHarness"/>)、同じ行の明示の突き合わせを始める →
/// 走っている読み直しに加わる (行の登録 <see cref="TreeViewModel.RunningReadForHarness"/> は替わらない)。</item>
/// </list>
/// ツリーの読み取りは、最初の読み込み (<see cref="TreeViewModel.LoadGateForHarness"/> で控える) と突き合わせ (<see cref="TreeViewModel.ReconcileCount"/>) を足して数える
/// (sidebar-tree-follow-new と同じ数え方)。ファイル操作はシェルに渡さない (<c>ShellFileOps</c> の <c>…OverrideForHarness</c>): 差し替えの中で、この場面の枝と
/// 架空のデスクトップ (どちらもハーネスの今回の作業フォルダーの中) にだけ本当に作る・消す・名前を変える。削除の確認はハーネスの口 (<see cref="HarnessDialogs"/>)。
/// 待ちはどれも、上限つきの条件の待ち (<see cref="Ui.WaitUntil"/>) と、たまった仕事を回すだけの <see cref="Ui.Pump"/>。
/// </summary>
internal sealed class TreeSyncScene : IScene
{
    public string Name => "sidebar-tree-sync";

    public void Run(SceneContext context)
    {
        // 共通の確認用のフォルダー (EnsureTreeFixture / EnsureBigFixture) は、場所を主張したあとで作る (修正 2: 書く前に主張する)
        var main = context.Main;
        var vm = main.Tree;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null && main.Settings.List.ShowHidden && vm.LoadGateForHarness is null
                && vm.ReconcileGateForHarness is null && vm.TreeReadSkipsForHarness is null && vm.RootDownForHarness is null && vm.DesktopListingForHarness is null
                && vm.SettleGateForHarness is null && vm.ReconcileEnumeratedForHarness is null && vm.MappedDrivesForHarness is null,
                "ツリーへの反映: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)、共通の準備は「表示する」、差し込み口は空"))
        {
            return;
        }
        var suffix = context.Theme + (context.HighContrast ? "-hc" : "");
        var branch = PathOf(context, "09_同期_" + suffix);
        var year = Path.Combine(branch, "案件", "2026");
        var library = Path.Combine(branch, "資料室");
        var fakeDesktop = PathOf(context, "10_同期机上_" + suffix);

        // 場面の枝と (9) の架空のデスクトップは、消す・作る前に場所を主張する (修正 1 の G9): どちらもハーネスの作業フォルダーの中で、架空のデスクトップは
        // 本物のデスクトップ (利用者・共通・製品が求めた実パス) ではない。デスクトップの実パスが求まっていることも (finally でその値へ戻す。求まる前の null を控えない)。
        // 落ちたら何も消さず、何も作らずに終わる。比べるだけの既知フォルダーは、在るかを確かめない形 (DoNotVerify) で引く
        var treeRootInWork = ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(TreeRoot(context), "x"), out var rootWhere);
        var branchInWork = ConfirmChecks.IsInHarnessWorkFolder(context, branch, out var where);
        if (!Isolation.Check(treeRootInWork, $"ツリーへの反映: 共通の確認用のフォルダー (ツリーの置き場) はハーネスの今回の作業フォルダーの中 ({rootWhere})"))
        {
            return;
        }
        context.Window.SetSideMode("Tree");
        var resolved = Ui.WaitUntil(() => vm.DesktopFolder is not null, 10_000);
        var realDesktop = vm.DesktopFolder;
        var userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);
        var commonDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolderOption.DoNotVerify);
        var deskInWork = ConfirmChecks.IsInHarnessWorkFolder(context, fakeDesktop, out var deskWhere);
        if (!Isolation.Check(branchInWork, $"ツリーへの反映: 場面の枝はハーネスの今回の作業フォルダーの中 ({where})")
            || !Isolation.Check(resolved && realDesktop is not null && deskInWork
                && !SidebarTreeNewFolderScene.IsSameOrUnder(fakeDesktop, userDesktop) && !SidebarTreeNewFolderScene.IsSameOrUnder(fakeDesktop, commonDesktop)
                && !SidebarTreeNewFolderScene.IsSameOrUnder(fakeDesktop, realDesktop)
                && !SidebarTreeNewFolderScene.IsSameOrUnder(branch, userDesktop) && !SidebarTreeNewFolderScene.IsSameOrUnder(branch, realDesktop),
                $"ツリーへの反映: デスクトップの実パスは求まっている ({resolved})、架空のデスクトップはハーネスの今回の作業フォルダーの中 ({deskWhere})、本物のデスクトップではない"))
        {
            Restore(context);
            return;
        }
        EnsureTreeFixture(context);
        EnsureBigFixture(context);
        if (Directory.Exists(branch))
        {
            Directory.Delete(branch, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(year, "見積"));
        Directory.CreateDirectory(Path.Combine(year, "請求"));
        Directory.CreateDirectory(Path.Combine(library, "写し"));
        if (Directory.Exists(fakeDesktop))
        {
            Directory.Delete(fakeDesktop, recursive: true);
        }
        Directory.CreateDirectory(Path.Combine(fakeDesktop, "机上_既存"));

        bool InScene(string p) => ConfirmChecks.IsInHarnessWorkFolder(context, p, out _)
                                  && (SidebarTreeNewFolderScene.IsUnder(p, branch) || SidebarTreeNewFolderScene.IsUnder(p, fakeDesktop));
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            CreateOverrideForHarness = (dir, name, folder) =>
            {
                var path = Path.Combine(dir, name);
                if (!InScene(path))
                {
                    return new ShellOpResult(ShellOpOutcome.Failed, null);
                }
                if (folder)
                {
                    Directory.CreateDirectory(path);
                }
                else
                {
                    File.WriteAllText(path, "");
                }
                return new ShellOpResult(ShellOpOutcome.Done, path);
            },
            RenameOverrideForHarness = (path, newName) =>
            {
                var target = Path.Combine(Path.GetDirectoryName(path)!, newName);
                if (!InScene(path) || !InScene(target) || !Directory.Exists(path))
                {
                    return null;
                }
                Directory.Move(path, target);
                return target;
            },
            DeleteOverrideForHarness = (paths, _) =>
            {
                // 完全な削除 (ごみ箱に入れない)。場面の枝の中だけ
                foreach (var p in paths)
                {
                    if (InScene(p) && Directory.Exists(p))
                    {
                        Directory.Delete(p, recursive: true);
                    }
                }
            },
        };

        var loads = new List<string>();
        TreeNodeViewModel? holdNode = null;
        TaskCompletionSource? hold = null;
        var held = 0;
        var expanded = new List<TreeNodeViewModel>();
        var desktopTouched = false;
        var desktopWasLoaded = vm.DesktopNode.IsLoaded;
        // 一覧の本物のフォーカス (作った・名前を変えた項目の行の Focus()、名前の変更の欄) は利用者の入力を奪うので、差し込み口で控えるだけにする
        var fileList = ListChecks.FileListOf(PaneChecks.ViewOf(context, main.ActivePane!));
        var focusRequests = new List<string>();
        // 突き合わせを始めた行を全部控える (行ごとの読み取りの数。主張は外で)。場面の段ごとの差し込み (止める・失敗させる) は custom
        var gateLog = new List<TreeNodeViewModel>();
        Func<TreeNodeViewModel, Task?>? custom = null;
        // この場面の間は、見張りの通知を捨てる (予約もしない。修正 2)。読み直しは場面が頼んだ物だけ = 読み取りの数が時間で変わらない。finally で戻す (予約は残らない)
        Action<TreeNodeViewModel>? enumerated = null;
        try
        {
            services!.Watcher.SuppressNotificationsForHarness = true;
            vm.ReconcileEnumeratedForHarness = n => enumerated?.Invoke(n);
            fileList.FocusRequestOverride = (kind, _) => focusRequests.Add(kind);
            fileList.FocusRenameBoxOverride = _ => focusRequests.Add("rename-box");
            services!.UseFileOpsForHarness(ops);
            // 読み取りを数える (主張は外で。差し込み口の中では控えるだけ)
            vm.LoadGateForHarness = n =>
            {
                loads.Add(n.ParsingName);
                return null;
            };
            vm.ReconcileGateForHarness = n =>
            {
                gateLog.Add(n);
                if (custom?.Invoke(n) is { } t)
                {
                    return t;
                }
                if (hold is not null && ReferenceEquals(n, holdNode))
                {
                    held++;
                    return hold.Task;
                }
                return null;
            };
            Run(context, vm, branch, year, library, fakeDesktop, loads, expanded,
                (node, tcs) =>
                {
                    holdNode = node;
                    hold = tcs;
                    held = 0;
                },
                () => held,
                () => desktopTouched = true,
                gateLog,
                g => custom = g,
                e => enumerated = e);
        }
        finally
        {
            hold?.TrySetResult();
            hold = null;
            custom = null;
            enumerated = null;
            vm.ReconcileEnumeratedForHarness = null;
            vm.SettleGateForHarness = null;
            services!.Watcher.SuppressNotificationsForHarness = false;
            vm.PendingSyncCapacityForHarness = null;
            vm.LoadGateForHarness = null;
            vm.ReconcileGateForHarness = null;
            vm.TreeReadSkipsForHarness = null;
            vm.RootDownForHarness = null;
            vm.MappedDrivesForHarness = null;
            // 「アクティブなタブに追従」をオフにする段 (W2) が途中で投げても、共通の形 (オン) へ戻す (オンのままなら何もしない)
            vm.FollowActiveTab = true;
            HarnessDialogs.Instance.AnswerYesOnce = false;
            if (desktopTouched)
            {
                // 架空のデスクトップを外す。実パスは場面の始めに求まっていた値へ (null を控えていないことは最初に主張した)。
                // 「デスクトップ」の行は架空の子を持っているので、閉じて仮の子に戻す (場面の前も読み込んでいなかった: 下の info)
                vm.DesktopNode.IsExpanded = false;
                vm.DesktopListingForHarness = null;
                vm.SetDesktopFolderForHarness(realDesktop);
                vm.Refresh(vm.DesktopNode);
            }
            services!.UseFileOpsForHarness(null);
            fileList.FocusRequestOverride = null;
            fileList.FocusRenameBoxOverride = null;
            for (var i = expanded.Count - 1; i >= 0; i--)
            {
                expanded[i].IsExpanded = false;
            }
            Ui.Pump();
            Restore(context);
        }
        Console.WriteLine($"  info 場面の前の「デスクトップ」の行: 読み込み済み {desktopWasLoaded}。一覧のフォーカスの頼み (控えただけ) {focusRequests.Count} 回");
    }

    private static void Run(SceneContext context, TreeViewModel vm, string branch, string year, string library, string fakeDesktop, List<string> loads,
        List<TreeNodeViewModel> expanded, Action<TreeNodeViewModel?, TaskCompletionSource?> setHold, Func<int> held, Action desktopTouched,
        List<TreeNodeViewModel> gateLog, Action<Func<TreeNodeViewModel, Task?>?> setCustomGate, Action<Action<TreeNodeViewModel>?> setEnumerated)
    {
        var main = context.Main;
        var service = main.Service;
        bool Same(string? a, string? b) => a is not null && b is not null
                                           && string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
        int Reads() => loads.Count + vm.ReconcileCount;
        // 行ごとの突き合わせの数 (差し込み口が控えた行)
        int ReadsOf(TreeNodeViewModel n, int from) => gateLog.Skip(from).Count(x => ReferenceEquals(x, n));
        // 一覧の中身が届かなかった・突き合わせが終わらなかった・作れなかった、を控える (数を主張する所では、その段の間に 1 つも無いことも主張する。修正 2)
        var misses = new List<string>();
        bool Miss(bool ok, string what)
        {
            if (!ok)
            {
                misses.Add(what);
            }
            return ok;
        }
        string MissText(int from) => misses.Count == from ? "なし" : string.Join(" / ", misses.Skip(from));
        // 一覧との突き合わせ・ほかの突き合わせ・控えの流しが全部終わるまで (終わりに回した決め直しも、たまった仕事を回して確かめる)
        bool Settle()
        {
            var ok = Ui.WaitUntil(() =>
            {
                Ui.Pump();
                return vm.SyncBusyCountForHarness == 0;
            }, 15_000);
            Ui.Pump();
            return Miss(ok && vm.SyncBusyCountForHarness == 0, "突き合わせが終わらない");
        }
        TreeNodeViewModel? Child(TreeNodeViewModel parent, string name) =>
            parent.AllChildren.FirstOrDefault(c => c.Kind == TreeNodeKind.Folder && string.Equals(c.Name, name, StringComparison.Ordinal));
        bool Shown(TreeNodeViewModel? n) => n is not null && vm.Rows.Contains(n);
        bool Expand(TreeNodeViewModel n)
        {
            n.IsExpanded = true;
            expanded.Add(n);
            var ok = Ui.WaitUntil(() => n.IsLoaded, 10_000);
            Ui.Pump();
            return ok;
        }
        var tab = main.ActivePane!.ActiveTab!;
        FileListViewModel List() => tab.List!;
        // 一覧が、この時点より後の中身 (Live) を当て終え、条件が成り立つまで待つ
        bool WaitApplied(int applyBefore, Func<FileListViewModel, bool> cond) =>
            Ui.WaitUntil(() => tab.List is { } l && l.ApplyCount > applyBefore && l.Status == ListingStatus.Live && cond(l), 15_000);
        bool HasItem(FileListViewModel l, string name) => l.Items.Any(i => string.Equals(i.Name, name, StringComparison.Ordinal));
        // タブの一覧の「+」と同じ作成 (差し替えたファイル操作が場面の枝に作る)。作り終え、そのあとの一覧の中身を当て終えるまで待つ
        bool CreateInTab(string name, bool folder)
        {
            var list = List();
            var before = list.ApplyCount;
            var t = list.CreateItemAsync(name, folder);
            var done = Ui.WaitUntil(() => t.IsCompleted, 10_000);
            return Miss(done && t.IsCompletedSuccessfully && t.Result == ShellOpOutcome.Done && WaitApplied(before, l => HasItem(l, name)), $"「{name}」を作って一覧に届かない");
        }
        // F5 と同じ読み直しを 1 回頼み、当て終えるまで待つ
        bool Reread(Func<FileListViewModel, bool> cond)
        {
            var list = List();
            var before = list.ApplyCount;
            list.Refresh();
            return Miss(WaitApplied(before, cond), "読み直しの中身が届かない");
        }

        // ---- 準備: タブを「2026」へ (追従が「案件」までを開いて「2026」を選ぶ)。「2026」と別の枝「資料室」を開き、ツリーの選択を「請求」に置く ----
        var yearNode = FollowTo(context, year);
        if (yearNode is null || yearNode.Parent?.Parent is not { } branchNode)
        {
            Isolation.Check(false, $"準備: タブを「2026」へ ({yearNode?.Name})");
            return;
        }
        expanded.Add(branchNode);
        var libNode = Child(branchNode, "資料室");
        if (!Isolation.Check(libNode is not null && Expand(yearNode) && Expand(libNode), $"準備: 「2026」と「資料室」を読んだ ({string.Join(" / ", yearNode.AllChildren.Select(c => c.Name))})")
            || libNode is null)
        {
            return;
        }
        var estimate = Child(yearNode, "見積");
        var invoice = Child(yearNode, "請求");
        var copies = Child(libNode, "写し");
        if (!Isolation.Check(estimate is not null && invoice is not null && copies is not null, "準備: 「見積」「請求」「写し」の行が在る") || estimate is null || invoice is null)
        {
            return;
        }
        invoice.IsSelected = true;
        Ui.Pump();
        var settled = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year) && HasItem(l, "請求"), 10_000);
        Isolation.Check(settled && ReferenceEquals(vm.SelectedRow, invoice) && vm.IsShown && Same(tab.Model.IntendedPath, year),
            $"準備: タブは「2026」を表示 ({settled})、ツリーの選択は「請求」({vm.SelectedRow?.Name})、ツリーは見えている ({vm.IsShown})");
        CheckRowsConsistent(context, "準備");

        // ---- (1) タブで新しいフォルダー「納品」を作る ----
        var r1 = vm.ReconcileCount;
        var l1 = loads.Count;
        var made1 = CreateInTab("納品", folder: true);
        var shown1 = Ui.WaitUntil(() => Shown(Child(yearNode, "納品")), 10_000);
        Ui.Pump();
        var delivered = Child(yearNode, "納品");
        Isolation.Check(made1 && Directory.Exists(Path.Combine(year, "納品")) && shown1 && delivered is not null && ReferenceEquals(delivered.Parent, yearNode),
            $"(1) タブで「納品」を作る: 読み直しのあと、ツリーの「2026」の下に行が出る (作った {made1}、行 {shown1})");
        Isolation.Check(libNode.IsExpanded && Shown(copies) && ReferenceEquals(Child(yearNode, "見積"), estimate) && Shown(estimate)
                && ReferenceEquals(vm.SelectedRow, invoice) && invoice.IsSelected,
            $"(1) 「資料室」の展開 ({libNode.IsExpanded})、「見積」の行のインスタンス ({ReferenceEquals(Child(yearNode, "見積"), estimate)})、ツリーの選択 ({vm.SelectedRow?.Name}) は変わらない");
        Isolation.Check(vm.ReconcileCount - r1 == 1 && loads.Count == l1,
            $"(1) ツリーの読み取りは「2026」の突き合わせ 1 回 ({vm.ReconcileCount - r1} 回)、最初の読み込みは 0 回 ({loads.Count - l1} 回)");
        CheckRowsConsistent(context, "(1) のあと");
        ScrollTopTo(context, Math.Max(0, vm.Rows.IndexOf(yearNode) - 3), 0);
        context.Shoot("created");

        // ---- (2) タブで「見積」を消す (確認はハーネスの口で「はい」、削除は差し替え) ----
        var stub = HarnessDialogs.Instance;
        var confirms = stub.ConfirmCalls;
        var target = List().Items.FirstOrDefault(i => string.Equals(i.Name, "見積", StringComparison.Ordinal));
        var deleted = false;
        if (Isolation.Check(target is not null && List().CanModify, "(2) 一覧に「見積」が在り、変更できる") && target is not null)
        {
            stub.AnswerYesOnce = true;
            var before = List().ApplyCount;
            var dt = List().DeleteItemsAsync(new[] { target }, permanent: true);
            deleted = Ui.WaitUntil(() => dt.IsCompleted, 15_000) && dt.IsCompletedSuccessfully && WaitApplied(before, l => !HasItem(l, "見積"));
            stub.AnswerYesOnce = false;
        }
        var gone2 = Ui.WaitUntil(() => !yearNode.AllChildren.Contains(estimate), 10_000);
        Ui.Pump();
        Isolation.Check(deleted && stub.ConfirmCalls == confirms + 1 && !Directory.Exists(Path.Combine(year, "見積")) && gone2 && !vm.Rows.Contains(estimate)
                && ReferenceEquals(vm.SelectedRow, invoice),
            $"(2) タブで「見積」を消す: ツリーの行が消える (消した {deleted}、確認 {stub.ConfirmCalls - confirms} 回、行 {vm.Rows.Contains(estimate)})、選択は「請求」のまま ({vm.SelectedRow?.Name})");
        CheckRowsConsistent(context, "(2) のあと");

        // ---- (3) タブで「請求」を「請求-済」に変える → 選んでいた行が外れ、選択は残っているいちばん近い先祖「2026」へ。アクティブなタブは動かない ----
        var item3 = List().Items.FirstOrDefault(i => string.Equals(i.Name, "請求", StringComparison.Ordinal));
        var renamed = false;
        // タブの同一性と、移動が起きていないこと (履歴の長さと位置) を見る (タブは最初から「2026」に居るので、パスだけでは移動を見分けられない)
        var historyCount3 = tab.Model.History.Count;
        var historyIndex3 = tab.Model.HistoryIndex;
        var tabModel3 = tab.Model;
        if (Isolation.Check(item3 is not null, "(3) 一覧に「請求」が在る") && item3 is not null)
        {
            var before = List().ApplyCount;
            List().BeginRename(item3);
            item3.EditName = "請求-済";
            var rt = List().CommitRenameAsync(item3);
            renamed = Ui.WaitUntil(() => rt.IsCompleted, 10_000) && rt.IsCompletedSuccessfully && WaitApplied(before, l => HasItem(l, "請求-済"));
        }
        var swapped = Ui.WaitUntil(() => !yearNode.AllChildren.Contains(invoice) && Shown(Child(yearNode, "請求-済")), 10_000);
        Ui.Pump();
        Isolation.Check(renamed && swapped && !vm.Rows.Contains(invoice) && Child(yearNode, "請求") is null && Shown(Child(yearNode, "請求-済")),
            $"(3) タブで「請求」を「請求-済」に: 古い行が消え ({vm.Rows.Contains(invoice)})、新しい行が出る ({Shown(Child(yearNode, "請求-済"))})");
        Isolation.Check(ReferenceEquals(vm.SelectedRow, yearNode) && yearNode.IsSelected && !invoice.IsSelected
                && ReferenceEquals(main.ActivePane?.ActiveTab, tab) && ReferenceEquals(tab.Model, tabModel3) && Same(tab.Model.IntendedPath, year)
                && tab.Model.History.Count == historyCount3 && tab.Model.HistoryIndex == historyIndex3,
            $"(3) 選んでいた「請求」が外れたので、選択は「2026」の行 ({vm.SelectedRow?.Name})。アクティブなタブは同じタブで、移動していない " +
            $"(パス {Path.GetFileName(tab.Model.IntendedPath)}、履歴 {historyCount3} → {tab.Model.History.Count}、位置 {historyIndex3} → {tab.Model.HistoryIndex})");
        CheckRowsConsistent(context, "(3) のあと");
        // 画像に「2026」の下の行が入るように、「2026」を上から 4 行目へ
        ScrollTopTo(context, Math.Max(0, vm.Rows.IndexOf(yearNode) - 3), 0);
        context.Shoot("renamed");
        ShootSidebar(context);

        // ---- (4) ファイルだけを 1 つ作って読み直す → ツリーの読み取り 0 回 ----
        // 行は開いて読んだばかりの形にする (歯止めの印が無い: 印が同じ集まりを指していると、比べずに歯止めだけで止まってしまい、比べる所を確かめられない)
        vm.Refresh(yearNode);
        var fresh4 = Ui.WaitUntil(() => yearNode.IsLoaded, 10_000);
        Ui.Pump();
        var r4 = Reads();
        var unmarked4 = yearNode.Sync.Brake is null;
        var made4 = CreateInTab("メモ_01.txt", folder: false);
        Ui.Pump();
        Isolation.Check(fresh4 && unmarked4 && made4 && File.Exists(Path.Combine(year, "メモ_01.txt")) && Reads() == r4,
            $"(4) ファイルだけを作って読み直す (行は読み直したばかりで歯止めの印なし {unmarked4}): ツリーの読み取りは 0 回 ({Reads() - r4} 回。作った {made4})");

        // ---- (5) ツリーの読み取りだけが在るフォルダーを返さない → 一覧を 3 回読み直しても突き合わせは 1 回。「更新」のあと、次の読み直しでまた 1 回 ----
        const string phantom = "幻_01";
        vm.TreeReadSkipsForHarness = name => string.Equals(name, phantom, StringComparison.Ordinal);
        var r5 = vm.ReconcileCount;
        Directory.CreateDirectory(Path.Combine(year, phantom));
        var rereads5 = 0;
        for (var i = 0; i < 3; i++)
        {
            if (Reread(l => HasItem(l, phantom)))
            {
                rereads5++;
            }
        }
        Ui.Pump();
        var first5 = vm.ReconcileCount - r5;
        Isolation.Check(rereads5 == 3 && first5 == 1 && Child(yearNode, phantom) is null,
            $"(5) 一覧とツリーの読み方が食い違う「{phantom}」: 一覧を 3 回読み直して ({rereads5} 回)、突き合わせは 1 回 ({first5} 回)、行は出ない (ツリーの読み取りが返さない)");
        // 数えるのは「更新」の前から (見張りの読み直しが自分の読み直しより先に来ても、その 1 回を数える。来た方の 1 回だけになる)
        var r5b = vm.ReconcileCount;
        var g5b = gateLog.Count;
        vm.Refresh(yearNode);
        var reloaded5 = Ui.WaitUntil(() => yearNode.IsLoaded, 10_000);
        Ui.Pump();
        var again5 = Reread(l => HasItem(l, phantom));
        var settled5 = Settle();
        Isolation.Check(reloaded5 && again5 && settled5 && vm.ReconcileCount - r5b == 1 && yearNode.Sync.Brake is not null,
            $"(5) 行の「更新」のあと、次の読み直しでまた 1 回 ({vm.ReconcileCount - r5b} 回。読み直した {again5}、歯止め {(yearNode.Sync.Brake is null ? "なし" : "あり")}、" +
            $"一覧の集まり {(yearNode.Sync.Observed is null ? "なし" : "あり")}、失敗 {yearNode.Sync.FailCount}、読み取りの行 {string.Join(" / ", gateLog.Skip(g5b).Select(n => n.Name))})");
        vm.TreeReadSkipsForHarness = null;
        vm.Refresh(yearNode);
        Ui.WaitUntil(() => yearNode.IsLoaded && Child(yearNode, phantom) is not null, 10_000);
        Ui.Pump();
        CheckRowsConsistent(context, "(5) のあと");

        // ---- (6) ツリーを隠して (左をお気に入りの表示) フォルダーを作る → 読み取り 0 回、控え 1。表示すると行が出て、控えは 0 ----
        context.Window.SetSideMode("Favorites");
        Ui.Pump();
        var hidden6 = !vm.IsShown;
        var r6 = Reads();
        var made6 = CreateInTab("隠中_01", folder: true);
        Ui.Pump();
        var pending6 = vm.PendingSyncCountForHarness;
        Isolation.Check(hidden6 && made6 && Reads() == r6 && pending6 == 1 && Child(yearNode, "隠中_01") is null,
            $"(6) ツリーを隠して作る (隠れた {hidden6}、作った {made6}): 読み取りは 0 回 ({Reads() - r6} 回)、控えは 1 ({pending6})、行はまだ無い");
        context.Window.SetSideMode("Tree");
        var shown6 = Ui.WaitUntil(() => Shown(Child(yearNode, "隠中_01")), 10_000);
        Ui.Pump();
        Isolation.Check(vm.IsShown && shown6 && vm.PendingSyncCountForHarness == 0,
            $"(6) ツリーを表示すると行が出る ({shown6})、控えは 0 ({vm.PendingSyncCountForHarness})");
        CheckRowsConsistent(context, "(6) のあと");

        // ---- (7) 「2026」の行が読み込み済みでないとき → 読み取り 0 回 ----
        yearNode.IsExpanded = false;
        vm.Refresh(yearNode);
        Ui.Pump();
        var r7 = Reads();
        var made7 = CreateInTab("未読_01", folder: true);
        Ui.Pump();
        Isolation.Check(!yearNode.IsLoaded && made7 && Reads() == r7 && yearNode.Sync.Observed is null && !yearNode.Sync.Force,
            $"(7) 「2026」の行が読み込み済みでない ({yearNode.IsLoaded}) ときに作る: 読み取りは 0 回 ({Reads() - r7} 回)、行は一覧の集まりも頼みも持たない " +
            $"(集まり {(yearNode.Sync.Observed is null ? "なし" : "あり")}、頼み {yearNode.Sync.Force})");
        Expand(yearNode);

        // ---- (8) どのタブにも表示されていない「資料室」への作成 (ツリーへのドロップの代わり: 作ってから自分の操作の読み直しの口を呼ぶ) → 行が出る ----
        Directory.CreateDirectory(Path.Combine(library, "写し_02"));
        var r8 = vm.ReconcileCount;
        var l8 = loads.Count;
        var hit8 = main.RefreshFoldersAfterOperation(new[] { library });
        var shown8 = Ui.WaitUntil(() => Shown(Child(libNode, "写し_02")), 10_000);
        Ui.Pump();
        Isolation.Check(hit8.Count == 0 && shown8 && vm.ReconcileCount - r8 == 1 && loads.Count == l8 && ReferenceEquals(Child(libNode, "写し"), copies),
            $"(8) どのタブにも無い「資料室」へ作った: 読み直したタブ {hit8.Count} 個、ツリーの行が出る ({shown8})、突き合わせ {vm.ReconcileCount - r8} 回、「写し」は同じインスタンス");
        CheckRowsConsistent(context, "(8) のあと");

        // ---- (10) 「見つからなかった」と覚えた名前のフォルダーを作り、すぐタブを移す → 追従がその行を選ぶ ----
        const string later = "新規_10";
        var laterPath = Path.Combine(year, later);
        service.Navigate(tab.Model, laterPath);
        var noted = Ui.WaitUntil(() => vm.FollowMissesForHarness.IsRecent(yearNode.ParsingName, later, vm.NowForHarness)
                                       && vm.Selected is { } s0 && ReferenceEquals(s0, yearNode), 10_000);
        service.Navigate(tab.Model, year);
        var back = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year) && ReferenceEquals(vm.Selected, yearNode), 10_000);
        Ui.Pump();
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setHold(yearNode, hold);
        try
        {
            var made10 = CreateInTab(later, folder: true);
            // 一覧との食い違いで「2026」の突き合わせが始まり、差し込み口で止まっている
            var gated = Ui.WaitUntil(() => held() > 0, 10_000);
            var forgotten = !vm.FollowMissesForHarness.IsRecent(yearNode.ParsingName, later, vm.NowForHarness);
            service.Navigate(tab.Model, laterPath);
            // 追従を始めさせる (たまった仕事を回すだけ。突き合わせは止めたまま)
            Ui.Pump();
            var notYet = Child(yearNode, later) is null;
            hold.TrySetResult();
            setHold(null, null);
            var picked = Ui.WaitUntil(() => vm.Selected is { } s && Same(s.ParsingName, laterPath), 10_000);
            Ui.Pump();
            Isolation.Check(noted && back && made10 && gated && forgotten && notYet,
                $"(10) 準備: 「{later}」は見つからなかったと覚えた ({noted})、作ると一覧との食い違いで突き合わせが始まり ({gated})、覚えは消えた ({forgotten})、移した時点で行はまだ無い ({notYet})");
            Isolation.Check(picked && vm.Selected is { } chosen && ReferenceEquals(chosen.Parent, yearNode),
                $"(10) 作ってすぐタブを「{later}」へ移す: 追従がその行を選ぶ (選択 {vm.Selected?.Name}。30 秒の覚えで止まらない)");
        }
        finally
        {
            hold.TrySetResult();
            setHold(null, null);
        }
        service.Navigate(tab.Model, year);
        Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year) && ReferenceEquals(vm.Selected, yearNode), 10_000);
        Ui.Pump();
        CheckRowsConsistent(context, "(10) のあと");

        // ---- (11) 根が切断中 (差し替えた状態) → 一覧の側 (作成) でも、自分の操作の行き先 (資料室) でも何もしない ----
        var root = yearNode.RootPath;
        vm.RootDownForHarness = r => string.Equals(r, root, StringComparison.OrdinalIgnoreCase);
        try
        {
            var r11 = Reads();
            var made11 = CreateInTab("切断中_01", folder: true);
            Directory.CreateDirectory(Path.Combine(library, "切断中_02"));
            main.RefreshFoldersAfterOperation(new[] { library });
            Ui.Pump();
            Isolation.Check(root is not null && made11 && Reads() == r11 && vm.PendingSyncCountForHarness == 0
                    && Child(yearNode, "切断中_01") is null && Child(libNode, "切断中_02") is null,
                $"(11) 根が切断中: 一覧の側でもドロップの側でも、読み取り 0 回 ({Reads() - r11} 回)、控え {vm.PendingSyncCountForHarness}、行は足さない");
        }
        finally
        {
            vm.RootDownForHarness = null;
        }
        // (11) で足した「切断中_01」に追いつかせてから次へ (根が戻ったあとの一覧で 1 回)
        Reread(l => HasItem(l, "切断中_01"));
        Ui.WaitUntil(() => Shown(Child(yearNode, "切断中_01")), 10_000);
        Settle();

        // ---- (G1) 突き合わせの列挙の結果を受け取ったあと、当てる前に止める。止めている間にフォルダーを作り、その一覧が届く → 放すと、
        // 追加の一覧なしで行が出る。読み取りはちょうど 2 回 (1 回目は作る前の列挙)。同じ集まりの一覧なら 1 回 ----
        {
            Settle();
            var m = misses.Count;
            var g = gateLog.Count;
            var enumeratedYear = 0;
            setEnumerated(n =>
            {
                if (ReferenceEquals(n, yearNode))
                {
                    Interlocked.Increment(ref enumeratedYear);
                }
            });
            var holdG1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            setHold(yearNode, holdG1);
            try
            {
                CreateInTab("同時_01", folder: true);
                // 1 回目の列挙が結果を返した (当てる前で止まっている) のを待ってから作る: 1 回目の結果には「同時_02」が無い
                var captured = Ui.WaitUntil(() => held() > 0 && Volatile.Read(ref enumeratedYear) >= 1, 10_000);
                Directory.CreateDirectory(Path.Combine(year, "同時_02"));
                Reread(l => HasItem(l, "同時_02"));
                var appliesAtRelease = List().ApplyCount;
                holdG1.TrySetResult();
                setHold(null, null);
                var shown = Ui.WaitUntil(() => Shown(Child(yearNode, "同時_02")), 10_000);
                var appliesWhenShown = List().ApplyCount;
                Settle();
                Isolation.Check(captured && shown && appliesWhenShown == appliesAtRelease && Shown(Child(yearNode, "同時_01")) && ReadsOf(yearNode, g) == 2 && misses.Count == m,
                    $"(G1) 列挙のあと当てる前に止めている間に「同時_02」を作り、その一覧が届く: 放すと、追加の一覧なし (一覧の当て {appliesWhenShown - appliesAtRelease} 回) で行が出る ({shown})、" +
                    $"「2026」の読み取り {ReadsOf(yearNode, g)} 回 (期待 2)、届かなかった物 {MissText(m)}");
            }
            finally
            {
                holdG1.TrySetResult();
                setHold(null, null);
            }

            // 止めている間に届いた一覧が、止めた読み取りの結果と同じ集まり → 読み取りは 1 回だけ
            m = misses.Count;
            g = gateLog.Count;
            Volatile.Write(ref enumeratedYear, 0);
            var holdG1b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            setHold(yearNode, holdG1b);
            try
            {
                CreateInTab("同時_03", folder: true);
                var captured = Ui.WaitUntil(() => held() > 0 && Volatile.Read(ref enumeratedYear) >= 1, 10_000);
                Reread(l => HasItem(l, "同時_03"));
                holdG1b.TrySetResult();
                setHold(null, null);
                var shown = Ui.WaitUntil(() => Shown(Child(yearNode, "同時_03")), 10_000);
                Settle();
                Isolation.Check(captured && shown && ReadsOf(yearNode, g) == 1 && misses.Count == m,
                    $"(G1) 止めている間に同じ集まりの一覧が届く: 行が出て ({shown})、「2026」の読み取りは 1 回 ({ReadsOf(yearNode, g)} 回)、届かなかった物 {MissText(m)}");
            }
            finally
            {
                holdG1b.TrySetResult();
                setHold(null, null);
                setEnumerated(null);
            }
            CheckRowsConsistent(context, "(G1) のあと");
        }

        // ---- (修正 1 の G2) 読み取りが失敗する → 同じ一覧でもう 1 回だけ試し、2 回続けて失敗したら止まる。集まりが変わるか「更新」まで止まったまま ----
        {
            Settle();
            var mG2 = misses.Count;
            var g = gateLog.Count;
            setCustomGate(n => ReferenceEquals(n, yearNode) ? Task.FromException(new InvalidOperationException("harness: tree read failed")) : null);
            int after1, after2, after3;
            bool made;
            try
            {
                made = CreateInTab("失敗_02", folder: true);
                Settle();
                after1 = ReadsOf(yearNode, g);
                Reread(l => HasItem(l, "失敗_02"));
                Settle();
                after2 = ReadsOf(yearNode, g);
                Reread(l => HasItem(l, "失敗_02"));
                Settle();
                after3 = ReadsOf(yearNode, g);
            }
            finally
            {
                setCustomGate(null);
            }
            Reread(l => HasItem(l, "失敗_02"));
            Settle();
            var after4 = ReadsOf(yearNode, g);
            Isolation.Check(made && after1 == 1 && after2 == 2 && after3 == 2 && after4 == 2 && Child(yearNode, "失敗_02") is null && misses.Count == mG2,
                $"(G2) 読み取りが失敗する「2026」: 1 回目 {after1}、同じ一覧でもう 1 回 {after2}、3 回目の一覧 {after3}、失敗しなくなっても同じ一覧なら {after4} (期待 1 / 2 / 2 / 2)、" +
                $"届かなかった物 {MissText(mG2)}");
            vm.Refresh(yearNode);
            var back2 = Ui.WaitUntil(() => yearNode.IsLoaded && Shown(Child(yearNode, "失敗_02")), 10_000);
            Settle();
            Isolation.Check(back2 && yearNode.Sync.FailCount == 0 && yearNode.Sync.Brake is null,
                $"(G2) 行の「更新」で行が出て、失敗の数と歯止めは消える ({yearNode.Sync.FailCount})");

            // A → B (行と一致) → A: 2 回目の A でまた読む
            const string phantom2 = "幻_02";
            vm.TreeReadSkipsForHarness = name => string.Equals(name, phantom2, StringComparison.Ordinal);
            try
            {
                g = gateLog.Count;
                mG2 = misses.Count;
                Directory.CreateDirectory(Path.Combine(year, phantom2));
                Reread(l => HasItem(l, phantom2));
                Settle();
                var a1 = ReadsOf(yearNode, g);
                Reread(l => HasItem(l, phantom2));
                Settle();
                var a1again = ReadsOf(yearNode, g);
                Directory.Delete(Path.Combine(year, phantom2));
                Reread(l => !HasItem(l, phantom2));
                Settle();
                var b = ReadsOf(yearNode, g);
                Directory.CreateDirectory(Path.Combine(year, phantom2));
                Reread(l => HasItem(l, phantom2));
                Settle();
                var a2 = ReadsOf(yearNode, g);
                Isolation.Check(a1 == 1 && a1again == 1 && b == 1 && a2 == 2 && misses.Count == mG2,
                    $"(G2) 集まり A → A → B (行と一致) → A: 読み取りの累計 {a1} / {a1again} / {b} / {a2} (期待 1 / 1 / 1 / 2)、届かなかった物 {MissText(mG2)}");
            }
            finally
            {
                vm.TreeReadSkipsForHarness = null;
            }
            vm.Refresh(yearNode);
            Ui.WaitUntil(() => yearNode.IsLoaded && Child(yearNode, phantom2) is not null, 10_000);
            Settle();
            CheckRowsConsistent(context, "(G2) のあと");
        }

        // ---- (修正 3) 外の読み直し (明示の突き合わせ。追従・作成と同じ経路) を、結果を当てたあと・終わりの受けの前で止める。その間に食い違う一覧が届く →
        // 止めている間は読み直しを始めない。放すと一覧との突き合わせがちょうど 1 回走る。それを失敗させても、外の読み直しの成功で歯止めはかからない
        // (同じ一覧をもう 1 回届けると、もう 1 回読む) ----
        {
            Settle();
            var m3 = misses.Count;
            var settleHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var settleHeld = 0;
            vm.SettleGateForHarness = n =>
            {
                if (!ReferenceEquals(n, yearNode))
                {
                    return null;
                }
                settleHeld++;
                return settleHold.Task;
            };
            bool inWindow = false, explicitDone = false;
            int readsInWindow = -1, afterRelease = -1, afterAgain = -1, failsAfterRelease = -1;
            string? brakeAfterRelease = "未";
            var g = gateLog.Count;
            try
            {
                var explicitRead = vm.ReconcileAsync(yearNode);
                inWindow = Ui.WaitUntil(() => settleHeld > 0, 10_000);
                // 窓の中: フォルダーを作り、その一覧を届ける (行は最中: 何も決めない)
                Directory.CreateDirectory(Path.Combine(year, "窓_01"));
                Reread(l => HasItem(l, "窓_01"));
                Ui.Pump();
                readsInWindow = ReadsOf(yearNode, g);
                // 放したあとに走る一覧との突き合わせは失敗させる
                setCustomGate(n => ReferenceEquals(n, yearNode) ? Task.FromException(new InvalidOperationException("harness: tree read failed")) : null);
                settleHold.TrySetResult();
                // 明示の読み直しは、成功して「当てた」(true) で終わる (終わっただけでは足りない: 失敗や false でも次の数は同じになりうる。修正 4)
                explicitDone = Ui.WaitUntil(() => explicitRead.IsCompleted, 10_000) && explicitRead.IsCompletedSuccessfully && explicitRead.Result;
                Settle();
                afterRelease = ReadsOf(yearNode, g);
                brakeAfterRelease = yearNode.Sync.Brake;
                failsAfterRelease = yearNode.Sync.FailCount;
                Reread(l => HasItem(l, "窓_01"));
                Settle();
                afterAgain = ReadsOf(yearNode, g);
            }
            finally
            {
                vm.SettleGateForHarness = null;
                settleHold.TrySetResult();
                setCustomGate(null);
            }
            Isolation.Check(inWindow && explicitDone && readsInWindow == 1 && afterRelease == 2 && brakeAfterRelease is null && failsAfterRelease == 1 && afterAgain == 3
                    && misses.Count == m3,
                $"(修正 3) 外の読み直しを当てたあと・終わりの受けの前で止め、食い違う一覧を届ける: 外の読み直しは成功して true ({explicitDone})、" +
                $"止めている間の読み取り {readsInWindow} 回 (期待 1 = 外の読み直しだけ)、" +
                $"放したあと {afterRelease} 回 (期待 2)、失敗した突き合わせのあと 歯止め {(brakeAfterRelease is null ? "なし" : "あり")}・失敗 {failsAfterRelease} 回、" +
                $"同じ一覧をもう 1 回届けると {afterAgain} 回 (期待 3)、届かなかった物 {MissText(m3)}");
            vm.Refresh(yearNode);
            Ui.WaitUntil(() => yearNode.IsLoaded && Child(yearNode, "窓_01") is not null, 10_000);
            Settle();
            CheckRowsConsistent(context, "(修正 3) 外の読み直しのあと");
        }

        // ---- (修正 4) 一覧との突き合わせの読み直しを、結果を当てたあと・終わりの受けの前で止める。その窓の中で、同じ行の明示の突き合わせ (追従と同じ経路) を始める →
        // 走っている読み直しに加わる (行の登録は替わらず、新しい列挙も始まらない)。放すと、読み直しの終わりは 1 回だけ走り、行は最中でなくなり、
        // 歯止めは行の状態の決まりどおり (当てた → 歯止め → 決め直すと一覧と一致 → 全部消える)。窓の中でディスクから消した分は、一覧に届いたときに追いつく ----
        {
            Settle();
            var m4 = misses.Count;
            var g = gateLog.Count;
            var settleHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var settleCalls = 0;
            vm.SettleGateForHarness = n =>
            {
                if (!ReferenceEquals(n, yearNode))
                {
                    return null;
                }
                settleCalls++;
                return settleHold.Task;
            };
            bool made = false, inWindow = false, appliedInWindow = false, sameRegistration = false, joinerWaited = false, joinedOk = false, idleAfter = false, keptAfter = false,
                observedAfter = true;
            int readsInWindow = -1, readsAfter = -1, settleCallsAfter = -1;
            string? brakeAfter = "未";
            try
            {
                made = CreateInTab("重なり_01", folder: true);
                inWindow = Ui.WaitUntil(() => settleCalls > 0, 10_000);
                appliedInWindow = Child(yearNode, "重なり_01") is not null;
                var registeredBefore = vm.RunningReadForHarness(yearNode);
                // 窓の中: ディスクから消し (一覧には届けない)、同じ行の明示の突き合わせを始める
                Directory.Delete(Path.Combine(year, "重なり_01"));
                var joined = vm.ReconcileAsync(yearNode);
                Ui.Pump();
                sameRegistration = registeredBefore is not null && ReferenceEquals(registeredBefore, vm.RunningReadForHarness(yearNode));
                // 走っている読み直しを止めている間、加わった側はまだ終わっていない (すぐの「当てた」で返っていない。修正 5)
                joinerWaited = !joined.IsCompleted;
                readsInWindow = ReadsOf(yearNode, g);
                settleHold.TrySetResult();
                var done = Ui.WaitUntil(() => joined.IsCompleted, 10_000);
                Settle();
                joinedOk = done && joined.IsCompletedSuccessfully && joined.Result;
                readsAfter = ReadsOf(yearNode, g);
                settleCallsAfter = settleCalls;
                idleAfter = vm.RunningReadForHarness(yearNode) is null;
                brakeAfter = yearNode.Sync.Brake;
                observedAfter = yearNode.Sync.Observed is not null;
                keptAfter = Child(yearNode, "重なり_01") is not null;
            }
            finally
            {
                vm.SettleGateForHarness = null;
                settleHold.TrySetResult();
            }
            Isolation.Check(made && inWindow && appliedInWindow && sameRegistration && joinerWaited && readsInWindow == 1 && joinedOk && readsAfter == 1 && settleCallsAfter == 1 && idleAfter
                    && brakeAfter is null && !observedAfter && keptAfter && misses.Count == m4,
                $"(修正 4) 一覧との突き合わせを当てたあと・終わりの受けの前で止め ({inWindow}、当てた {appliedInWindow})、同じ行の明示の突き合わせを始める: " +
                $"行の登録は同じ呼び出しのまま ({sameRegistration})、止めている間、明示の突き合わせは終わっていない ({joinerWaited})、窓の中の読み取り {readsInWindow} 回 (期待 1)、" +
                $"放すと明示の突き合わせは走っていた読み直しの結果 true で終わる ({joinedOk})、" +
                $"読み取り {readsAfter} 回 (期待 1)、終わりの受け {settleCallsAfter} 回 (期待 1)、行は最中でない ({idleAfter})、" +
                $"歯止め {(brakeAfter is null ? "なし" : "あり")}・一覧の集まり {(observedAfter ? "あり" : "なし")} (期待 なし・なし: 当てた行は一覧と一致)、" +
                $"行は当てたまま ({keptAfter})、届かなかった物 {MissText(m4)}");
            // 消したことを一覧に届ける → 行が追いつく (読み取りはもう 1 回)。歯止めは残らない
            var rereadGone = Reread(l => !HasItem(l, "重なり_01"));
            var gone = Ui.WaitUntil(() => Child(yearNode, "重なり_01") is null, 10_000);
            Settle();
            Isolation.Check(rereadGone && gone && ReadsOf(yearNode, g) == 2 && yearNode.Sync.Brake is null && vm.RunningReadForHarness(yearNode) is null && misses.Count == m4,
                $"(修正 4) 窓の中で消した分は、一覧に届くと行から消える ({gone})、読み取りの累計 {ReadsOf(yearNode, g)} 回 (期待 2)、歯止め {(yearNode.Sync.Brake is null ? "なし" : "あり")}、" +
                $"届かなかった物 {MissText(m4)}");
            CheckRowsConsistent(context, "(修正 4) 重なった突き合わせのあと");
        }

        // ---- (修正 4) 行の「更新」の前に始まった読み直しが、まだ終わっていない (結果は捨てられる)。その間に同じ行の突き合わせを頼む →
        // 古い呼び出しの登録を替えず、新しい列挙も始めずに待つ。古い呼び出しが終わって自分の登録を外したあと、新しく 1 回読んで当てる ----
        {
            Settle();
            var mS = misses.Count;
            var g = gateLog.Count;
            var holdS = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            setHold(yearNode, holdS);
            bool staleHeld = false, reloaded = false, waited = false, staleDiscarded = false, secondOk = false, idleAfter = false;
            int readsWhileWaiting = -1, readsAfter = -1;
            try
            {
                var stale = vm.ReconcileAsync(yearNode);
                staleHeld = Ui.WaitUntil(() => held() > 0, 10_000);
                var registeredStale = vm.RunningReadForHarness(yearNode);
                vm.Refresh(yearNode);
                reloaded = Ui.WaitUntil(() => yearNode.IsLoaded, 10_000);
                Ui.Pump();
                var second = vm.ReconcileAsync(yearNode);
                Ui.Pump();
                waited = registeredStale is not null && ReferenceEquals(registeredStale, vm.RunningReadForHarness(yearNode)) && !second.IsCompleted;
                readsWhileWaiting = ReadsOf(yearNode, g);
                holdS.TrySetResult();
                setHold(null, null);
                var done = Ui.WaitUntil(() => stale.IsCompleted && second.IsCompleted, 10_000);
                Settle();
                staleDiscarded = done && stale.IsCompletedSuccessfully && !stale.Result;
                secondOk = done && second.IsCompletedSuccessfully && second.Result;
                readsAfter = ReadsOf(yearNode, g);
                idleAfter = vm.RunningReadForHarness(yearNode) is null;
            }
            finally
            {
                holdS.TrySetResult();
                setHold(null, null);
            }
            Isolation.Check(staleHeld && reloaded && waited && readsWhileWaiting == 1 && staleDiscarded && secondOk && readsAfter == 2 && idleAfter && misses.Count == mS,
                $"(修正 4) 「更新」の前に始まった読み直しを止めている間 ({staleHeld}、行は読み直し済み {reloaded}) に同じ行の突き合わせを頼む: 登録は古い呼び出しのままで、待つ ({waited})、" +
                $"待つ間の読み取り {readsWhileWaiting} 回 (期待 1)。放すと古い読み直しは捨てられ ({staleDiscarded})、頼んだ突き合わせは新しく読んで true ({secondOk})、" +
                $"読み取り {readsAfter} 回 (期待 2)、行は最中でない ({idleAfter})、届かなかった物 {MissText(mS)}");

            // (修正 5) 同じ形で、待つのが追従のとき: 古い読み直しの終わりを待っている間に追従が古くなったら、放したあと、その追従のための読み取りは始まらない
            // (待ったあと、読む前に確かめ直す)。古くする操作は 4 通り: タブがほかへ移る (修正 5)、「アクティブなタブに追従」をオフにする・ツリーを隠す
            // (最終の直し W2: どちらも追従の世代を進める。古い追従は行を選ばない)、祖先を畳む (W3: 待つ前に見えていた行が見えなくなった)
            var caseOf = yearNode.Parent!;
            CheckStaleFollow("タブをほかへ移す", "無い_追従_01",
                disturb: () =>
                {
                    service.Navigate(tab.Model, library);
                    return Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, library) && ReferenceEquals(vm.Selected, libNode), 10_000);
                },
                expectSelected: libNode,
                restore: () => true);
            CheckStaleFollow("「アクティブなタブに追従」をオフにする", "無い_追従_02",
                disturb: () =>
                {
                    vm.FollowActiveTab = false;
                    // 利用者が別の行を選んだ形 (古い追従が「2026」を選べば、ここから動く)
                    libNode.IsSelected = true;
                    Ui.Pump();
                    return !vm.FollowActiveTab && ReferenceEquals(vm.Selected, libNode);
                },
                expectSelected: libNode,
                restore: () =>
                {
                    // 追従を戻す前にタブを「2026」へ (戻したときの追従が、無いフォルダーへ向けて読まないように)
                    service.Navigate(tab.Model, year);
                    var at = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year), 10_000);
                    vm.FollowActiveTab = true;
                    return at && vm.FollowActiveTab;
                });
            CheckStaleFollow("ツリーを隠す", "無い_追従_03",
                disturb: () =>
                {
                    context.Window.SetSideMode("Favorites");
                    libNode.IsSelected = true;
                    Ui.Pump();
                    return !vm.IsShown && ReferenceEquals(vm.Selected, libNode);
                },
                expectSelected: libNode,
                restore: () =>
                {
                    service.Navigate(tab.Model, year);
                    var at = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year), 10_000);
                    context.Window.SetSideMode("Tree");
                    return at && Ui.WaitUntil(() => vm.IsShown, 10_000);
                });
            CheckStaleFollow("祖先「案件」を畳む", "無い_追従_04",
                disturb: () =>
                {
                    caseOf.IsExpanded = false;
                    Ui.Pump();
                    return !Shown(yearNode);
                },
                expectSelected: null,
                restore: () =>
                {
                    caseOf.IsExpanded = true;
                    Ui.Pump();
                    return Shown(yearNode);
                });
            CheckRowsConsistent(context, "(修正 4) 「更新」をまたいだ突き合わせのあと");
        }

        // 「更新」の前に始まった「2026」の読み直しを止め、行を読み直してから、タブを「2026」の下の無いフォルダー missingName へ移す: 追従は区切りを見つけられず
        // 突き合わせを頼み、古い読み直しの終わりを待つ。待っている間に disturb で追従を古くする (true = 古くできた)。放したあと、その追従のための読み取りは
        // 始まらない (読み取りは止めた 1 回だけ)、「見つからなかった」も覚えない、expectSelected が null でなければ選択はその行のまま。restore で後の段の形へ戻し、
        // 最後にタブを「2026」へ戻す
        void CheckStaleFollow(string what, string missingName, Func<bool> disturb, TreeNodeViewModel? expectSelected, Func<bool> restore)
        {
            Settle();
            var gF = gateLog.Count;
            var mF = misses.Count;
            var holdF = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            setHold(yearNode, holdF);
            bool staleHeldF = false, reloadedF = false, followWaiting = false, disturbed = false, stillWaiting = false, staleDoneF = false, noMemo = false, idleF = false;
            bool selectionKept = true, restored = false;
            string? selectedAfter = null;
            int readsWaitingF = -1, readsAfterF = -1;
            try
            {
                var staleF = vm.ReconcileAsync(yearNode);
                staleHeldF = Ui.WaitUntil(() => held() > 0, 10_000);
                vm.Refresh(yearNode);
                reloadedF = Ui.WaitUntil(() => yearNode.IsLoaded, 10_000);
                Ui.Pump();
                service.Navigate(tab.Model, Path.Combine(year, missingName));
                followWaiting = Ui.WaitUntil(() => vm.WaitingForReleaseForHarness == 1, 10_000);
                disturbed = disturb();
                Ui.Pump();
                stillWaiting = vm.WaitingForReleaseForHarness == 1;
                readsWaitingF = ReadsOf(yearNode, gF);
                holdF.TrySetResult();
                setHold(null, null);
                // 待ちが明けた (明けた続きで、読むなら読み取りが始まっている)
                staleDoneF = Ui.WaitUntil(() => staleF.IsCompleted && vm.WaitingForReleaseForHarness == 0, 10_000) && staleF.IsCompletedSuccessfully && !staleF.Result;
                Settle();
                readsAfterF = ReadsOf(yearNode, gF);
                noMemo = !vm.FollowMissesForHarness.IsRecent(yearNode.ParsingName, missingName, vm.NowForHarness);
                idleF = vm.RunningReadForHarness(yearNode) is null;
                selectedAfter = vm.Selected?.Name;
                selectionKept = expectSelected is null || ReferenceEquals(vm.Selected, expectSelected);
            }
            finally
            {
                holdF.TrySetResult();
                setHold(null, null);
                restored = restore();
            }
            // 後の段のために、タブを「2026」へ戻す
            service.Navigate(tab.Model, year);
            var backF = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, year) && ReferenceEquals(vm.Selected, yearNode), 10_000);
            Settle();
            Isolation.Check(staleHeldF && reloadedF && followWaiting && disturbed && stillWaiting && readsWaitingF == 1 && staleDoneF && readsAfterF == 1 && noMemo && idleF
                    && selectionKept && restored && backF && misses.Count == mF,
                $"(修正 5) 「更新」の前に始まった読み直しを止めている間 ({staleHeldF}、行は読み直し済み {reloadedF}) に、追従が同じ行の突き合わせを頼んで待つ ({followWaiting})。" +
                $"待っている間に{what} ({disturbed}、まだ待っている {stillWaiting}、読み取り {readsWaitingF} 回): 放すと古い読み直しは捨てられ ({staleDoneF})、" +
                $"古くなった追従のための読み取りは始まらない (読み取り {readsAfterF} 回、期待 1)、「見つからなかった」も覚えない ({noMemo})、行は最中でない ({idleF})、" +
                $"放したあとの選択 {selectedAfter} (期待 {expectSelected?.Name ?? "問わない"}: {selectionKept})、元に戻した ({restored})、タブを「2026」へ戻した ({backF})、届かなかった物 {MissText(mF)}");
        }

        // ---- (修正 1 の G6) ツリーの「新しいフォルダー…」の作成: 親の読み取りは 1 回 (どのタブにも無い行・タブが表示している行) ----
        {
            Settle();
            var mG6 = misses.Count;
            var g = gateLog.Count;
            var create1 = vm.CreateFolderAsync(libNode, "作成_01");
            var done1 = Ui.WaitUntil(() => create1.IsCompleted, 10_000);
            var shownG6 = Ui.WaitUntil(() => Shown(Child(libNode, "作成_01")), 10_000);
            Settle();
            Isolation.Check(done1 && create1.IsCompletedSuccessfully && create1.Result == ShellOpOutcome.Done && shownG6 && ReadsOf(libNode, g) == 1,
                $"(G6) どのタブにも無い「資料室」にツリーから作る: 行が出る ({shownG6})、「資料室」の読み取り {ReadsOf(libNode, g)} 回 (期待 1)");
            g = gateLog.Count;
            var before = List().ApplyCount;
            var create2 = vm.CreateFolderAsync(yearNode, "作成_02");
            var done2 = Ui.WaitUntil(() => create2.IsCompleted, 10_000);
            var listed2 = WaitApplied(before, l => HasItem(l, "作成_02"));
            var shown2 = Ui.WaitUntil(() => Shown(Child(yearNode, "作成_02")), 10_000);
            Settle();
            Isolation.Check(done2 && create2.IsCompletedSuccessfully && create2.Result == ShellOpOutcome.Done && listed2 && shown2 && ReadsOf(yearNode, g) == 1 && misses.Count == mG6,
                $"(G6) タブが表示している「2026」にツリーから作る: 一覧 ({listed2}) とツリー ({shown2}) に出る、「2026」の読み取り {ReadsOf(yearNode, g)} 回 (期待 1)、届かなかった物 {MissText(mG6)}");
        }

        // ---- (修正 1 の G7) 控えた行が 3 つ → ツリーを表示すると 1 行ずつ読む (同時に走る読み取りは 1 つまで) ----
        var caseNode = yearNode.Parent!;
        var caseDir = Path.GetDirectoryName(year)!;
        bool ShowFolder(string path)
        {
            service.Navigate(tab.Model, path);
            return Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, path), 10_000);
        }
        {
            Settle();
            var mG7 = misses.Count;
            context.Window.SetSideMode("Favorites");
            Ui.Pump();
            CreateInTab("順_01", folder: true);
            Miss(ShowFolder(library), "資料室を表示できない");
            CreateInTab("順_02", folder: true);
            Miss(ShowFolder(caseDir), "案件を表示できない");
            CreateInTab("順_03", folder: true);
            var pending = vm.PendingSyncCountForHarness;
            var rowsG7 = new[] { yearNode, libNode, caseNode };
            var heldG7 = new Queue<TaskCompletionSource>();
            var orderG7 = new List<TreeNodeViewModel>();
            var inflight = 0;
            var maxInflight = 0;
            setCustomGate(n =>
            {
                if (!rowsG7.Contains(n))
                {
                    return null;
                }
                orderG7.Add(n);
                inflight++;
                maxInflight = Math.Max(maxInflight, inflight);
                var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                heldG7.Enqueue(t);
                return t.Task;
            });
            var released = 0;
            bool firstHeld = false, stayedQueued = false, changedSeen = false, followUpHeld = false, secondKeyWaited = false;
            int pendingWhileHidden = -1, readsWhileHidden = -1, readsWhileFollowUpHeld = -1, pendingWhileFollowUpHeld = -1;
            var enumeratedG7 = 0;
            setEnumerated(n =>
            {
                if (ReferenceEquals(n, yearNode))
                {
                    Interlocked.Increment(ref enumeratedG7);
                }
            });
            try
            {
                context.Window.SetSideMode("Tree");
                // 1 行目 (「2026」) の読み取りが列挙を終え、当てる前で止まっている
                firstHeld = Ui.WaitUntil(() => heldG7.Count > 0 && Volatile.Read(ref enumeratedG7) >= 1, 10_000);
                Ui.Pump();
                // その間に「2026」の中身を変え、タブで「2026」を表示して、変わった一覧を届ける (行は最中: 持つだけ)
                Directory.CreateDirectory(Path.Combine(year, "順_04"));
                Miss(ShowFolder(year), "2026 を表示できない");
                changedSeen = Ui.WaitUntil(() => yearNode.Sync.Observed is { } seen && seen.Contains("順_04"), 10_000);
                // 1 行目を放す → その終わりの受けが、変わった一覧のための次の読み直しを始め、それも止まる (修正 4)
                if (firstHeld)
                {
                    heldG7.Dequeue().TrySetResult();
                    inflight--;
                    released++;
                }
                followUpHeld = Ui.WaitUntil(() => heldG7.Count > 0 && orderG7.Count >= 2, 10_000);
                // 2 つ目のパスの読み直しが始まるなら、ここで始まる (たまった仕事を回す)
                Ui.Pump();
                Ui.Pump();
                // 次の読み直しを止めている間、2 つ目のパス (「資料室」) は始まっていない: 流しは、1 行目の終わりの受けが始めた読み直しも待つ
                readsWhileFollowUpHeld = orderG7.Count;
                pendingWhileFollowUpHeld = vm.PendingSyncCountForHarness;
                secondKeyWaited = followUpHeld && readsWhileFollowUpHeld == 2 && ReferenceEquals(orderG7[1], yearNode) && pendingWhileFollowUpHeld == 2;
                // 次の読み直しを止めている間にツリーを隠す → 放したあと、残りの 2 行は控えたまま (読まれない)
                context.Window.SetSideMode("Favorites");
                Ui.Pump();
                if (followUpHeld)
                {
                    heldG7.Dequeue().TrySetResult();
                    inflight--;
                    released++;
                }
                Settle();
                readsWhileHidden = orderG7.Count;
                pendingWhileHidden = vm.PendingSyncCountForHarness;
                stayedQueued = readsWhileHidden == 2 && pendingWhileHidden == 2;
                // 表示し直すと、残りを古い順に 1 行ずつ
                context.Window.SetSideMode("Tree");
                for (var i = 0; i < 2; i++)
                {
                    if (!Ui.WaitUntil(() => heldG7.Count > 0, 10_000))
                    {
                        break;
                    }
                    // ほかの行の読み取りが同時に始まるなら、ここで始まる (たまった仕事を回す)
                    Ui.Pump();
                    var t = heldG7.Dequeue();
                    inflight--;
                    released++;
                    t.TrySetResult();
                }
            }
            finally
            {
                setCustomGate(null);
                setEnumerated(null);
                while (heldG7.Count > 0)
                {
                    heldG7.Dequeue().TrySetResult();
                }
            }
            var shown = Ui.WaitUntil(() => Shown(Child(yearNode, "順_01")) && Shown(Child(yearNode, "順_04")) && Shown(Child(libNode, "順_02")) && Shown(Child(caseNode, "順_03")), 10_000);
            Settle();
            var inOrder = orderG7.Count == 4 && ReferenceEquals(orderG7[0], yearNode) && ReferenceEquals(orderG7[1], yearNode) && ReferenceEquals(orderG7[2], libNode)
                          && ReferenceEquals(orderG7[3], caseNode);
            Isolation.Check(pending == 3 && firstHeld && changedSeen && secondKeyWaited && stayedQueued && released == 4 && maxInflight == 1 && inOrder && shown
                    && vm.PendingSyncCountForHarness == 0 && misses.Count == mG7,
                $"(G7) 控え {pending} 行: 1 行目の読み取りの最中に変わった一覧が届く ({changedSeen}) と、放したあと 1 行目の次の読み直しが始まり、それを止めている間、" +
                $"2 つ目のパスは始まらない (読み取り {readsWhileFollowUpHeld} 回、控え {pendingWhileFollowUpHeld}。期待 2・2)。その間に隠すと、残りは控えたまま " +
                $"(読み取り {readsWhileHidden} 回、控え {pendingWhileHidden})、表示し直すと続きを読む。" +
                $"同時に走った読み取りは最大 {maxInflight}、読んだ順 {string.Join(" → ", orderG7.Select(n => n.Name))} (期待 2026 → 2026 → 資料室 → 案件)、4 つの行とも出る ({shown})、" +
                $"控え {vm.PendingSyncCountForHarness}、届かなかった物 {MissText(mG7)}");
            CheckRowsConsistent(context, "(G7) のあと");
        }

        // ---- (修正 1 の G3 の 2) 控えの上限 (1 に差し替え) で押し出された行は、次の一覧でまた比べられる。流しで読んだ行は、同じ一覧でもう読まない ----
        {
            Miss(ShowFolder(year), "2026 を表示できない");
            Settle();
            var mG3 = misses.Count;
            vm.PendingSyncCapacityForHarness = 1;
            vm.TreeReadSkipsForHarness = name => string.Equals(name, "写し_隠", StringComparison.Ordinal);
            try
            {
                context.Window.SetSideMode("Favorites");
                Ui.Pump();
                var made = CreateInTab("退避_01", folder: true);
                made &= ShowFolder(library) && CreateInTab("写し_隠", folder: true);
                var pending = vm.PendingSyncCountForHarness;
                var g = gateLog.Count;
                context.Window.SetSideMode("Tree");
                Ui.WaitUntil(() => vm.PendingSyncCountForHarness == 0, 10_000);
                Settle();
                var libDrain = ReadsOf(libNode, g);
                var yearDrain = ReadsOf(yearNode, g);
                Reread(l => HasItem(l, "写し_隠"));
                Settle();
                var libAgain = ReadsOf(libNode, g);
                var backYear = ShowFolder(year);
                var shownEvicted = Ui.WaitUntil(() => Shown(Child(yearNode, "退避_01")), 10_000);
                Settle();
                Isolation.Check(made && pending == 1 && libDrain == 1 && yearDrain == 0 && libAgain == 1 && backYear && shownEvicted && ReadsOf(yearNode, g) == 1 && misses.Count == mG3,
                    $"(G3) 控えの上限 1: 控え {pending}、流しで「資料室」{libDrain} 回・「2026」{yearDrain} 回、「資料室」を同じ一覧で読み直しても {libAgain} 回 (期待 1)、" +
                    $"押し出された「2026」はタブで表示すると読まれて行が出る ({shownEvicted}、{ReadsOf(yearNode, g)} 回)");
            }
            finally
            {
                vm.PendingSyncCapacityForHarness = null;
                vm.TreeReadSkipsForHarness = null;
            }
            vm.Refresh(libNode);
            Ui.WaitUntil(() => libNode.IsLoaded, 10_000);
            Settle();
            CheckRowsConsistent(context, "(G3) のあと");
        }

        // ---- (修正 2) 設定で隠れている、読み込み済みの隠しフォルダーの行 (「隠しファイルを表示」がオフ) → 自分の操作の行き先として読み直される ----
        {
            Settle();
            var mH = misses.Count;
            var hiddenDir = Path.Combine(year, "隠_同期");
            Directory.CreateDirectory(Path.Combine(hiddenDir, "中_01")).Parent!.Attributes |= FileAttributes.Hidden;
            Reread(l => HasItem(l, "隠_同期"));
            Settle();
            var hiddenRow = Child(yearNode, "隠_同期");
            var readyH = hiddenRow is not null && hiddenRow.IsHiddenItem && Expand(hiddenRow) && Child(hiddenRow, "中_01") is not null;
            var settings = main.Settings;
            try
            {
                settings.List.ShowHidden = false;
                main.ApplyShowHidden();
                Ui.Pump();
                Settle();
                var filtered = hiddenRow is not null && !yearNode.Children.Contains(hiddenRow) && yearNode.AllChildren.Contains(hiddenRow);
                var g = gateLog.Count;
                Directory.CreateDirectory(Path.Combine(hiddenDir, "中_02"));
                var hit = main.RefreshFoldersAfterOperation(new[] { hiddenDir });
                var updated = hiddenRow is not null && Ui.WaitUntil(() => Child(hiddenRow, "中_02") is not null, 10_000);
                Settle();
                Isolation.Check(readyH && filtered && hit.Count == 0 && updated && hiddenRow is not null && ReadsOf(hiddenRow, g) == 1 && misses.Count == mH,
                    $"(修正 2) 「隠しファイルを表示」がオフで行が隠れている、読み込み済みの隠しフォルダー「隠_同期」(準備 {readyH}、隠れている {filtered}) に作る → " +
                    $"読み直されて子に「中_02」が入る ({updated}、読み取り {(hiddenRow is null ? -1 : ReadsOf(hiddenRow, g))} 回)、届かなかった物 {MissText(mH)}");
            }
            finally
            {
                settings.List.ShowHidden = true;
                main.ApplyShowHidden();
                Ui.Pump();
            }
            Settle();
        }

        // ---- (修正 2) 「2026」の読み取りを止めている間に、親「案件」を「更新」する (「2026」の行は新しいインスタンスに替わる) → 放す:
        // 古い読み取りは新しい行に触れず、外れた古い行にも書かない (帳簿も付けない) ----
        {
            Settle();
            var mR = misses.Count;
            var oldYear = yearNode;
            var enumeratedOld = 0;
            setEnumerated(n =>
            {
                if (ReferenceEquals(n, oldYear))
                {
                    Interlocked.Increment(ref enumeratedOld);
                }
            });
            var holdR = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            setHold(oldYear, holdR);
            TreeNodeViewModel? newYear = null;
            bool captured, oldUntouched, newUntouched, noBookkeeping;
            try
            {
                CreateInTab("差替_01", folder: true);
                captured = Ui.WaitUntil(() => held() > 0 && Volatile.Read(ref enumeratedOld) >= 1, 10_000);
                vm.Refresh(caseNode);
                Ui.WaitUntil(() => caseNode.IsLoaded, 10_000);
                Ui.Pump();
                newYear = Child(caseNode, "2026");
                var gAfter = gateLog.Count;
                holdR.TrySetResult();
                setHold(null, null);
                Settle();
                oldUntouched = Child(oldYear, "差替_01") is null;
                // 帳簿は付けず (歯止めなし)、外れた古い行で次の読み直しも始めない
                noBookkeeping = oldYear.Sync.Brake is null && ReadsOf(oldYear, gAfter) == 0;
                newUntouched = newYear is not null && !ReferenceEquals(newYear, oldYear) && !newYear.IsLoaded && Child(newYear, "差替_01") is null;
            }
            finally
            {
                holdR.TrySetResult();
                setHold(null, null);
                setEnumerated(null);
            }
            Isolation.Check(captured && oldUntouched && noBookkeeping && newUntouched && misses.Count == mR,
                $"(修正 2) 止めた読み取りの間に親を「更新」: 外れた古い「2026」の行には書かず ({oldUntouched})、帳簿も付けず、次の読み直しも始めない " +
                $"(歯止め {(oldYear.Sync.Brake is null ? "なし" : "あり")}、放したあとの古い行の読み取り {noBookkeeping})、" +
                $"新しい「2026」の行には触れない ({newUntouched})、届かなかった物 {MissText(mR)}");
            // 後の段のために、新しい「2026」の行を開いて読む
            if (newYear is null || !Expand(newYear))
            {
                Isolation.Check(false, "(修正 2) 新しい「2026」の行を読めない");
                return;
            }
            yearNode = newYear;
            Settle();
            CheckRowsConsistent(context, "(修正 2) 親の「更新」のあと");
        }

        // ---- (9) 「デスクトップ」の実パス (架空のデスクトップ) を表示するタブで作る → 「デスクトップ」の行の下に出る ----
        var desktop = vm.DesktopNode;
        desktopTouched();
        desktop.IsExpanded = false;
        vm.DesktopListingForHarness = fakeDesktop;
        vm.SetDesktopFolderForHarness(fakeDesktop);
        vm.Refresh(desktop);
        var deskLoaded = Expand(desktop);
        if (!Isolation.Check(deskLoaded && Child(desktop, "机上_既存") is not null && desktop.AllChildren.Count(c => c.Kind == TreeNodeKind.Folder) == 1,
                $"(9) 準備: 「デスクトップ」の行は架空のデスクトップから読んだ ({string.Join(" / ", desktop.AllChildren.Select(c => c.Name))})"))
        {
            return;
        }
        service.Navigate(tab.Model, fakeDesktop);
        var atDesk = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, fakeDesktop) && HasItem(l, "机上_既存"), 10_000);
        Ui.Pump();
        var r9 = vm.ReconcileCount;
        var made9 = CreateInTab("机上_新", folder: true);
        var shown9 = Ui.WaitUntil(() => Shown(Child(desktop, "机上_新")), 10_000);
        Ui.Pump();
        Settle();
        Isolation.Check(atDesk && made9 && shown9 && Child(desktop, "机上_新") is { } deskNode && ReferenceEquals(deskNode.Parent, desktop) && vm.ReconcileCount - r9 == 1,
            $"(9) 架空のデスクトップを表示するタブで作る: 「デスクトップ」の行の下に出る (表示 {atDesk}、作った {made9}、行 {shown9}、突き合わせ {vm.ReconcileCount - r9} 回、期待 1)");
        CheckRowsConsistent(context, "(9) のあと");

        // ---- (修正 1 の G3 の 1) ツリーを隠している間に「デスクトップ」の行の実パスで作る → 表示すると、その行が突き合わされる ----
        context.Window.SetSideMode("Favorites");
        Ui.Pump();
        var madeG3a = CreateInTab("机上_隠中", folder: true);
        Ui.Pump();
        var pendingG3a = vm.PendingSyncCountForHarness;
        var gG3a = gateLog.Count;
        context.Window.SetSideMode("Tree");
        var shownG3a = Ui.WaitUntil(() => Shown(Child(desktop, "机上_隠中")), 10_000);
        var settledG3a = Settle();
        Isolation.Check(madeG3a && pendingG3a == 1 && shownG3a && settledG3a && vm.PendingSyncCountForHarness == 0 && ReadsOf(desktop, gG3a) == 1,
            $"(G3) ツリーを隠して「デスクトップ」の実パスで作る: 控え {pendingG3a}、表示すると「デスクトップ」の行に出る ({shownG3a})、その行の突き合わせ {ReadsOf(desktop, gG3a)} 回 (期待 1)、控え {vm.PendingSyncCountForHarness}");

        // ---- (修正 1 の G5) 「デスクトップ」の行は読み込んでいない。デスクトップの実フォルダーの行 (ドライブの下) は読み込んである → 実フォルダーの行に出る ----
        desktop.IsExpanded = false;
        vm.Refresh(desktop);
        Ui.Pump();
        var phys = vm.Selected;
        if (!Isolation.Check(phys is not null && !ReferenceEquals(phys, desktop) && Same(phys.ParsingName, fakeDesktop) && !desktop.IsLoaded && Expand(phys),
                $"(G5) 準備: タブが表示しているデスクトップの実フォルダーの行 ({phys?.Name}) を読み、「デスクトップ」の行は読み込んでいない ({desktop.IsLoaded})")
            || phys is null)
        {
            return;
        }
        Settle();
        var gG5 = gateLog.Count;
        var madeG5 = CreateInTab("机上_物理", folder: true);
        var shownG5 = Ui.WaitUntil(() => Shown(Child(phys, "机上_物理")), 10_000);
        Settle();
        Isolation.Check(madeG5 && shownG5 && ReadsOf(phys, gG5) == 1 && ReadsOf(desktop, gG5) == 0 && !desktop.IsLoaded,
            $"(G5) 実フォルダーの行に「机上_物理」が出る ({shownG5})、その行の突き合わせ {ReadsOf(phys, gG5)} 回、「デスクトップ」の行 {ReadsOf(desktop, gG5)} 回");
        CheckRowsConsistent(context, "(G5) のあと");

        // ---- (修正 2) 同じフォルダーの 2 つの行 (「デスクトップ」の行と実フォルダーの行) をどちらも読み込んである ----
        // (1) タブで作る → どちらの行も 1 回ずつ読まれて出る。(2) タブが別の場所に居るとき、ツリーの「デスクトップ」の行から作る →
        // 作った行は作成の経路の 1 回、もう 1 つの行は自分の操作の行き先として 1 回 ----
        {
            Settle();
            var mB = misses.Count;
            var bothReady = Expand(desktop) && phys.IsLoaded;
            Settle();
            var g = gateLog.Count;
            CreateInTab("机上_両方", folder: true);
            var bothShown = Ui.WaitUntil(() => Shown(Child(desktop, "机上_両方")) && Shown(Child(phys, "机上_両方")), 10_000);
            Settle();
            Isolation.Check(bothReady && bothShown && ReadsOf(desktop, g) == 1 && ReadsOf(phys, g) == 1 && misses.Count == mB,
                $"(修正 2) 2 つの行をどちらも読み込んで、タブで作る: どちらにも出る ({bothShown})、「デスクトップ」の行 {ReadsOf(desktop, g)} 回・実フォルダーの行 {ReadsOf(phys, g)} 回 (期待 1 / 1)、" +
                $"届かなかった物 {MissText(mB)}");
            Miss(ShowFolder(year), "2026 を表示できない");
            Settle();
            g = gateLog.Count;
            var created = vm.CreateFolderAsync(desktop, "机上_ツリー");
            var done = Ui.WaitUntil(() => created.IsCompleted, 10_000);
            var shownTree = Ui.WaitUntil(() => Shown(Child(desktop, "机上_ツリー")) && Shown(Child(phys, "机上_ツリー")), 10_000);
            Settle();
            Isolation.Check(done && created.IsCompletedSuccessfully && created.Result == ShellOpOutcome.Done && shownTree && ReadsOf(desktop, g) == 1 && ReadsOf(phys, g) == 1
                    && misses.Count == mB,
                $"(修正 2) タブは別の場所、ツリーの「デスクトップ」の行から作る: どちらの行にも出る ({shownTree})、「デスクトップ」の行 {ReadsOf(desktop, g)} 回 (作成の経路)・" +
                $"実フォルダーの行 {ReadsOf(phys, g)} 回 (自分の操作の行き先) (期待 1 / 1)");
            CheckRowsConsistent(context, "(修正 2) 2 つの行のあと");
        }

        // ---- (最終の直し W1) 割り当てた共有の UNC の形の一覧: 一覧のフォルダーが UNC の綴り (架空の共有を、場面の枝のドライブ文字へ割り当てた対応表に
        // 差し替える。本物の共有には触れない) でも、ドライブ文字の「2026」の行に反映する (追従と同じ読み替え)。一覧の中身を受け取った口 (OnListingSeen) を直接呼ぶ ----
        {
            Settle();
            var mU = misses.Count;
            var g = gateLog.Count;
            const string uncRoot = @"\\192.0.2.30\共有_同期";
            const string uncName = "共有_作成";
            var driveForm = year.Length > 3 && char.IsAsciiLetter(year[0]) && year[1] == ':' && year[2] == '\\';
            var uncYear = uncRoot + year[2..];
            var uncMade = Path.Combine(year, uncName);
            bool madeU = false, shownU = false, settledU = false, idleU = false;
            int readsU = -1;
            try
            {
                var map = new DriveMap();
                map.Add(year[0], uncRoot);
                vm.MappedDrivesForHarness = () => map;
                if (driveForm && ConfirmChecks.IsInHarnessWorkFolder(context, uncMade, out _) && SidebarTreeNewFolderScene.IsUnder(uncMade, branch))
                {
                    Directory.CreateDirectory(uncMade);
                    madeU = Directory.Exists(uncMade);
                }
                var entries = Directory.GetDirectories(year)
                    .Select(d => new ListingEntry { Name = Path.GetFileName(d), IsDirectory = true, Attributes = (uint)File.GetAttributes(d) })
                    .ToList();
                vm.OnListingSeen(uncYear, entries);
                shownU = Ui.WaitUntil(() => Shown(Child(yearNode, uncName)), 10_000);
                settledU = Settle();
                readsU = ReadsOf(yearNode, g);
                idleU = vm.RunningReadForHarness(yearNode) is null;
            }
            finally
            {
                vm.MappedDrivesForHarness = null;
            }
            // タブの一覧にも同じ中身を (後の段で一覧とツリーが食い違わないように)
            var rereadU = ShowFolder(year) && Reread(l => HasItem(l, uncName));
            Settle();
            Isolation.Check(driveForm && madeU && shownU && settledU && readsU == 1 && idleU && rereadU && misses.Count == mU,
                $"(W1) 一覧のフォルダーを UNC の形 ({uncRoot}…) で渡す: ドライブ文字の「2026」の行に「{uncName}」が出る ({shownU}、作った {madeU})、" +
                $"「2026」の読み取り {readsU} 回 (期待 1)、行は最中でない ({idleU})、届かなかった物 {MissText(mU)}");
            CheckRowsConsistent(context, "(W1) UNC の形の一覧のあと");
        }

        // ---- (7 の続き) 大きなフォルダーの行 (読んだ子の末尾が「…さらに」。一覧には 2005 個のフォルダー) → 読み取り 0 回 ----
        var bigPath = PathOf(context, BigName);
        var bigNode = FollowTo(context, bigPath);
        if (bigNode is null || !Expand(bigNode))
        {
            Isolation.Check(false, "(7) 準備: 大きなフォルダーの行を読んだ");
            return;
        }
        var cut = bigNode.AllChildren.Count > 0 && bigNode.AllChildren[^1].Kind == TreeNodeKind.More;
        var bigSeen = Ui.WaitUntil(() => tab.List is { IsActive: true, Status: ListingStatus.Live } l && Same(l.FolderParsingName, bigPath) && l.Items.Count >= BigCount, 20_000);
        var r7b = Reads();
        var reread7 = Reread(l => l.Items.Count >= BigCount);
        Ui.Pump();
        Isolation.Check(cut && bigSeen && reread7 && Reads() == r7b,
            $"(7) 末尾が「…さらに」の行 ({cut}) のフォルダーを一覧で読み直す (一覧 {List().Items.Count} 個): 読み取りは 0 回 ({Reads() - r7b} 回)");
        CheckRowsConsistent(context, "(7) 大きなフォルダーのあと");
        Isolation.CheckOffScreen(context.Window, "sidebar-tree-sync の終わり");
    }
}
