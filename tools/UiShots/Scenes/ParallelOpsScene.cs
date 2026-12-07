using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Undo;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// parallel-ops (R08。設計書 2026-12-03 の 5.1・5.5、7 章): 削除が終わっていない間に、
/// (1) 別のフォルダー (帳簿の読みでは、アドレスで割り当てた共有の上の形に見せる。U01) の新しいフォルダー・名前の変更、(2) 削除の対象と同じ階の新しいフォルダーは、知らせを出さずに、削除を放す前に終わる。
/// (3) 削除の対象の中の名前の変更は、知らせを出して、削除のあとに走る。(4) その間の「元に戻す」は受け付けない。
/// (5) 履歴の順は、押した順。(6) 同じ一覧で出した 2 つの新規作成が逆の順に終わっても、選ばれるのは、あとから出した物。
/// (7) 自前の移動の途中の、移す物の中の名前の変更は待ち、関わりの無い新しいフォルダーは待たない。(8) 「元に戻す」の途中の、同じ物の削除は待つ。
/// (9) 転送がタスクを返す前に投げても、帳簿に外れない操作が残らない (設計書 5.6。移動は道を決める口・転送・空にする口の差し替えで出す)。
/// <para>
/// 自分の窓 (<see cref="SceneContext.OpenSession"/>。履歴が、ほかの場面と混ざらない)。シェルには渡さない: 削除・名前の変更・新規作成は
/// <see cref="ShellFileOps"/> の差し替え (削除と名前の変更は何も変えない。新規作成は (6) だけ、一時の作業フォルダーに空のフォルダーを作る)。
/// 記録の値は <see cref="ShellFileOps.UndoForHarness"/>、戻す操作は <see cref="UndoService.ExecuteOverride"/>。削除は、差し替えの中で、場面が放すまで止める
/// (作業用スレッドの上)。一覧のフォーカスの依頼は差し込み口で控える (本物のフォーカスを使わない)。
/// </para>
/// </summary>
internal sealed class ParallelOpsScene : IScene
{
    private const string OldDocs = "古い資料";
    private const string Minutes = "議事録.txt";
    private const string Other = "別";
    private const string Roster = "名簿.txt";
    private const string DatedPrefix = "20261203_";

    public string Name => "parallel-ops";

    public void Run(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var services = main.Services;
        if (!Isolation.Check(services is { FileOps: null, Undo: null } && main.ActiveGroup!.Panes.Count >= 3,
                "並べて走らせる: 窓につないだ FileOps と ShellUndo は無い (ハーネスの差し替えだけを使う)、ペインが 3 つ以上"))
        {
            return;
        }
        var undo = services!.UndoService;
        if (!Isolation.Check(undo.History.Top is null && !undo.History.InProgress && undo.ExecuteOverride is null,
                "並べて走らせる: 窓を開いた時点で履歴は空、席も無い、戻す操作の差し替えはまだ無い"))
        {
            return;
        }
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "parallel-ops-" + context.Theme + (context.HighContrast ? "-hc" : "") + "-" + DateTime.Now.ToString("HHmmssfff"));
        var oldDocs = Path.Combine(dir, OldDocs);
        var other = Path.Combine(dir, Other);
        Directory.CreateDirectory(oldDocs);
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(oldDocs, Minutes), new byte[16]);
        File.WriteAllBytes(Path.Combine(other, Roster), new byte[16]);
        // 「古い資料」の更新日時を決めた値に置き、親の索引の値がそれに追いつくのを待つ (中に物を足した直後は、索引の値が遅れて新しくなり、
        // 削除の見直しが「変わっていた」と決めることがある。DeleteRecheck の T1 (b))。場面の下ごしらえで、主張ではない
        var fixedTime = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(oldDocs, fixedTime);
        Ui.WaitUntil(() => new DirectoryInfo(dir).EnumerateDirectories(OldDocs).FirstOrDefault()?.LastWriteTimeUtc == fixedTime, 5_000);
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(oldDocs, Minutes), out var where),
                $"並べて走らせる: 対象はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }

        var window = session.Window;
        foreach (var v in PaneViews(window))
        {
            ListOf(v).FocusRequestOverride = (_, _) => { };
            ListOf(v).FocusRenameBoxOverride = _ => { };
        }

        // シェルの差し替え: 呼ばれた引数を控える (主張は外で)
        using var worker = new ShellStaWorker();
        using var holdDelete = new ManualResetEventSlim();
        using var deleteEntered = new ManualResetEventSlim();
        var renameFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var renamed = new List<string>();
        var created = new List<string>();
        var deleted = new List<string>();
        var makeReal = false;
        var gate = new object();
        Func<string, IReadOnlyList<string>, Task<IReadOnlyList<UndoItem>>?>? hold = null;
        // U01 (0.8.0 の試用): 帳簿の読みでは、「別」を、サーバーをアドレスで書いて割り当てた共有の上の形に見せる (種類はネットワーク、本当のパスは
        // \\198.51.100.7\共有\… の架空の形。ネットワークには触れない)。この PC の口のアドレスは、本物を聞かずに、架空の 192.0.2.20 だけと答える。
        // だから (1) は「ローカルの削除の途中の、アドレスで割り当てた共有の上の操作」(0.8.0 では待った形)
        var real = FileOpGate.Probe.Default;
        bool OnShare(string p) => p.Equals(other, StringComparison.OrdinalIgnoreCase) || p.StartsWith(other + @"\", StringComparison.OrdinalIgnoreCase);
        var probe = real with
        {
            FinalPath = p => OnShare(p) ? @"\\?\UNC\198.51.100.7\共有\" + p[3..] : real.FinalPath(p),
            DriveKindOf = p => OnShare(p) ? DriveKind.Network : real.DriveKindOf(p),
            SelfAddresses = () => [System.Net.IPAddress.Parse("192.0.2.20")],
        };
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker, new FileOpGate(probe))
        {
            RenameOverrideForHarness = (path, newName) =>
            {
                var to = Path.Combine(Path.GetDirectoryName(path)!, newName);
                lock (gate)
                {
                    renameFrom[to] = path;
                    renamed.Add(newName);
                }
                return to;
            },
            CreateOverrideForHarness = (parent, name, _) =>
            {
                var path = Path.Combine(parent, name);
                if (makeReal)
                {
                    // (6) だけ: 一時の作業フォルダーの中に、空のフォルダーを作る (一覧に出て、選べるように)
                    Directory.CreateDirectory(path);
                }
                lock (gate)
                {
                    created.Add(path);
                }
                return new ShellOpResult(ShellOpOutcome.Done, path);
            },
            DeleteOverrideForHarness = (paths, _) =>
            {
                // 作業用スレッドの上: 場面が放すまで止める (上限つき)
                deleteEntered.Set();
                holdDelete.Wait(TimeSpan.FromSeconds(15));
                lock (gate)
                {
                    deleted.AddRange(paths);
                }
            },
        };
        ops.UndoForHarness = (what, paths) =>
        {
            Dictionary<string, string> from;
            lock (gate)
            {
                from = new Dictionary<string, string>(renameFrom, StringComparer.OrdinalIgnoreCase);
            }
            return hold?.Invoke(what, paths) ?? Task.FromResult(UndoScene.ItemsFor(what, paths, from));
        };
        services.UseFileOpsForHarness(ops);
        var executeCalls = 0;
        undo.ExecuteOverride = (_, _) =>
        {
            executeCalls++;
            return Task.FromResult(UndoScene.Proceeded());
        };

        var panes = main.ActiveGroup!.Panes;
        var tabs = new[] { panes[0].ActiveTab!, panes[1].ActiveTab!, panes[2].ActiveTab! };
        var homes = tabs.Select(t => t.Model.IntendedPath!).ToArray();
        var lists = tabs.Select(t => t.List!).ToArray();
        var top = lists[0];
        var otherList = lists[1];
        var oldList = lists[2];
        var selects = new List<string>();
        void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                selects.Add(s.ParsingName);
            }
        }
        otherList.ItemsApplied += OnApplied;
        var stub = HarnessDialogs.Instance;
        var aborted = false;
        Task? deleting = null;
        var hold6 = new TaskCompletionSource<IReadOnlyList<UndoItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold7 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hold8 = new TaskCompletionSource<UndoExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string Status() => main.StatusBar.TransientText ?? "";

            bool Done(Task task, string label, int ms = 10_000)
            {
                if (Ui.WaitUntil(() => task.IsCompleted, ms))
                {
                    return true;
                }
                Isolation.Abort($"並べて走らせる ({label}): {ms} ms で終わらなかった (状態 {task.Status})");
                aborted = true;
                return false;
            }

            bool Show(FileListViewModel list, string path, string name) =>
                Ui.WaitUntil(() => list.IsActive && FileListViewModel.KeyOf(list.Path) == FileListViewModel.KeyOf(path)
                                   && list.Status == ListingStatus.Live && list.Items.Any(i => i.Name == name), 10_000);

            Task Rename(FileListViewModel list, string from, string to)
            {
                var item = list.Items.First(i => i.Name == from);
                item.EditName = to;
                item.IsEditing = true;
                return list.CommitRenameAsync(item);
            }

            main.Service.Navigate(tabs[0].Model, dir);
            main.Service.Navigate(tabs[1].Model, other);
            main.Service.Navigate(tabs[2].Model, oldDocs);
            var shown = Show(top, dir, OldDocs) && Show(otherList, other, Roster) && Show(oldList, oldDocs, Minutes);
            Ui.WaitFor(300);
            if (!Isolation.Check(shown && lists.All(l => l.CanModify), "並べて走らせる: 3 つの一覧が、作業フォルダー・「別」・「古い資料」を表示し、変更できる"))
            {
                return;
            }
            top.RecycleProbeOverride = _ => true;

            // ---- 削除を出して、差し替えの中で止める ----
            var noticesBefore = stub.Notices.Count;
            stub.AnswerYesOnce = true;
            deleting = top.DeleteItemsAsync(new[] { top.Items.First(i => i.Name == OldDocs) }, permanent: false);
            var confirmsBefore = stub.ConfirmCalls;
            if (!Isolation.Check(Ui.WaitUntil(() => deleteEntered.IsSet, 10_000),
                    $"並べて走らせる: 「古い資料」の削除が、差し替えの中で止まった (削除のタスク {deleting.Status}、確認 {stub.ConfirmCalls - confirmsBefore} 回、状態バー「{Status()}」、知らせ [{string.Join(" / ", stub.Notices.Skip(noticesBefore))}])"))
            {
                return;
            }

            // ---- (1) 別のフォルダーの新しいフォルダーと名前の変更 ----
            main.StatusBar.ShowTransient("", 0);
            var create1 = otherList.NewFolderAsync();
            var rename1 = Rename(otherList, Roster, "名簿_改.txt");
            var both1 = Ui.WaitUntil(() => create1.IsCompleted && rename1.IsCompleted, 2_000);
            Ui.WaitFor(100);
            var status1 = Status();
            Isolation.Check(both1 && !deleting.IsCompleted && created.Contains(Path.Combine(other, "新しいフォルダー")) && renamed.Contains("名簿_改.txt")
                    && status1 == "",
                $"(1) 削除の途中の、別のフォルダーの新しいフォルダーと名前の変更: 削除を放す前に終わった ({both1})、差し替えに名前が渡った (作成 {created.Count} 個・名前の変更 [{string.Join(", ", renamed)}])、知らせ「{status1}」(期待 なし)");

            // ---- (2) 削除の対象と同じ階の新しいフォルダー ----
            main.StatusBar.ShowTransient("", 0);
            var create2 = top.NewFolderAsync();
            var done2 = Ui.WaitUntil(() => create2.IsCompleted, 2_000);
            Ui.WaitFor(100);
            var status2 = Status();
            Isolation.Check(done2 && !deleting.IsCompleted && created.Contains(Path.Combine(dir, "新しいフォルダー")) && status2 == "",
                $"(2) 削除の途中の、同じ階の新しいフォルダー: 削除を放す前に終わった ({done2})、知らせ「{status2}」(期待 なし)");

            // ---- (3) 削除の対象の中の名前の変更: 待って、知らせる ----
            main.StatusBar.ShowTransient("", 0);
            var rename3 = Rename(oldList, Minutes, "議事録_改.txt");
            Ui.WaitFor(500);
            var calledEarly = renamed.Contains("議事録_改.txt");
            var status3 = Status();
            Isolation.Check(!calledEarly && !rename3.IsCompleted && status3 == FileListViewModel.RenameWaitingStatus,
                $"(3) 削除の対象の中の名前の変更: 500 ms たっても差し替えは呼ばれていない ({!calledEarly})、知らせ「{status3}」(期待「{FileListViewModel.RenameWaitingStatus}」)");

            // ---- (4) その間の「元に戻す」は受け付けない ----
            main.StatusBar.ShowTransient("", 0);
            var topBefore = undo.History.Top;
            var countBefore = undo.History.Count;
            var undoing = undo.UndoAsync();
            if (!Done(undoing, "元に戻す"))
            {
                return;
            }
            var status4 = Status();
            Isolation.Check(status4 == UndoText.Busy && executeCalls == 0 && ReferenceEquals(undo.History.Top, topBefore) && undo.History.Count == countBefore,
                $"(4) 削除の途中の「元に戻す」: 知らせ「{status4}」(期待「{UndoText.Busy}」)、戻す操作 {executeCalls} 回、履歴は変わらない (件数 {countBefore} → {undo.History.Count})");

            // 削除を放す: 待っていた名前の変更が走る
            holdDelete.Set();
            if (!Done(deleting, "削除") || !Done(rename3, "削除の対象の中の名前の変更"))
            {
                return;
            }
            Ui.WaitFor(200);
            Isolation.Check(renamed.Contains("議事録_改.txt") && deleted.Count == 1,
                $"(3) 削除を放したあと、名前の変更の差し替えが呼ばれた ({renamed.Contains("議事録_改.txt")})、削除の差し替えに {deleted.Count} 個渡った");

            // ---- (5) 履歴の順は、押した順 (新しい順) ----
            var order = new List<string>();
            while (undo.History.Top is { } r)
            {
                order.Add(Signature(r));
                undo.History.Remove(r.Id);
            }
            var expected = new[]
            {
                $"{UndoKind.Rename} {Path.Combine(oldDocs, Minutes)}",
                $"{UndoKind.NewFolder} {Path.Combine(dir, "新しいフォルダー")}",
                $"{UndoKind.Rename} {Path.Combine(other, Roster)}",
                $"{UndoKind.NewFolder} {Path.Combine(other, "新しいフォルダー")}",
                $"{UndoKind.Recycle} {oldDocs}",
            };
            Isolation.Check(order.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase),
                $"(5) 履歴 (新しい順): [{string.Join(" / ", order.Select(o => o.Replace(dir, "…")))}] (期待 [{string.Join(" / ", expected.Select(o => o.Replace(dir, "…")))}])");

            // ---- (6) 同じ一覧の 2 つの新規作成が逆の順に終わる: 選ばれるのは、あとから出した物 ----
            makeReal = true;
            hold = (what, paths) => what == "create" && Path.GetFileName(paths[0]) == DatedPrefix ? hold6.Task : null;
            selects.Clear();
            var first6 = otherList.NewFolderAsync(DatedPrefix);
            Ui.WaitFor(200);
            var second6 = otherList.NewFolderAsync();
            var laterPath = Path.Combine(other, "新しいフォルダー");
            if (!Done(second6, "あとから出した新しいフォルダー"))
            {
                return;
            }
            Ui.WaitUntil(() => selects.Any(s => string.Equals(s, laterPath, StringComparison.OrdinalIgnoreCase)), 5_000);
            var firstStillHeld = !first6.IsCompleted;
            hold6.SetResult(UndoScene.ItemsFor("create", new[] { Path.Combine(other, DatedPrefix) }, new Dictionary<string, string>()));
            if (!Done(first6, "先に出した新しいフォルダー"))
            {
                return;
            }
            Ui.WaitUntil(() => otherList.Items.Any(i => i.Name == DatedPrefix) && otherList.Status == ListingStatus.Live, 5_000);
            Ui.WaitFor(800);
            var lastSelect = selects.Count > 0 ? Path.GetFileName(selects[^1]) : "なし";
            var editing = otherList.Items.Where(i => i.IsEditing).Select(i => i.Name).ToArray();
            Isolation.Check(firstStillHeld && lastSelect == "新しいフォルダー" && editing.All(n => n == "新しいフォルダー"),
                $"(6) 先に出した「{DatedPrefix}」があとから終わった ({firstStillHeld}): 最後に選ばれたのは「{lastSelect}」(期待「新しいフォルダー」)、名前の変更に入っているのは [{string.Join(", ", editing)}]");
            foreach (var item in otherList.Items.Where(i => i.IsEditing).ToArray())
            {
                otherList.CancelRename(item);
            }
            makeReal = false;
            hold = null;
            while (undo.History.Top is { } r6)
            {
                undo.History.Remove(r6.Id);
            }

            // ---- (7) 自前の移動 (「古い資料」を「別」へ) を転送の差し替えの中で止める: 中の名前の変更は待つ、関わりの無い新しいフォルダーは待たない ----
            // 道を決める口・転送・クリップボードを空にする口は差し替え (本物のクリップボードと転送に触れない)
            const uint seq = 300;
            var transferEntered = false;
            Func<TransferRequest, Task<TransferResult>> transfer = _ => hold7.Task;
            var moveRequest = new TransferRequest(true, new[] { oldDocs }, other, new[] { new ItemId(1, 700, DateTimeOffset.UnixEpoch) },
                new ItemId(1, 900, DateTimeOffset.UnixEpoch), seq, other, new[] { new ItemId(1, 901, DateTimeOffset.UnixEpoch) });
            otherList.PlanOverride = (_, _) => Task.FromResult(new PastePlan(PasteRoute.OwnMove,
                new ClipboardFiles(new[] { oldDocs }, true, 2, seq), moveRequest, CutMemoryVerdict.NoMemory));
            otherList.TransferOverride = r =>
            {
                transferEntered = true;
                return transfer(r);
            };
            otherList.ClearClipboardOverride = _ => Task.FromResult(true);
            // (3) の名前の変更は差し替え (ディスクは変わらない) なので、行の名前は「議事録」で始まる物を探す
            string? MinutesRow() => oldList.Items.FirstOrDefault(i => i.Name.StartsWith("議事録", StringComparison.Ordinal))?.Name;
            if (!Isolation.Check(Ui.WaitUntil(() => MinutesRow() is not null && oldList.Status == ListingStatus.Live, 5_000),
                    "(7) 「古い資料」の一覧に「議事録」の行が在る"))
            {
                return;
            }
            main.StatusBar.ShowTransient("", 0);
            var pasting = otherList.PasteAsync(link: false);
            if (!Isolation.Check(Ui.WaitUntil(() => transferEntered, 10_000),
                    $"(7) 自前の移動が、転送の差し替えの中で止まった (貼り付けのタスク {pasting.Status})"))
            {
                return;
            }
            main.StatusBar.ShowTransient("", 0);
            // 新しいフォルダーを先に出す: 名前の変更は、先の移動が自分の通る道 (「古い資料」) を触るので「分からない」になり (設計書 5.2 の 2)、
            // そのあとに出した操作は、関わりが無くても全部それを待つ
            var create7 = top.NewFolderAsync();
            var create7Done = Ui.WaitUntil(() => create7.IsCompleted, 2_000);
            main.StatusBar.ShowTransient("", 0);
            var rename7 = Rename(oldList, MinutesRow()!, "議事録_7.txt");
            Ui.WaitFor(500);
            var calledEarly7 = renamed.Contains("議事録_7.txt");
            var status7 = Status();
            Isolation.Check(!calledEarly7 && !rename7.IsCompleted && status7 == FileListViewModel.RenameWaitingStatus,
                $"(7) 自前の移動の途中の、移す物の中の名前の変更: 500 ms たっても差し替えは呼ばれていない ({!calledEarly7})、知らせ「{status7}」(期待「{FileListViewModel.RenameWaitingStatus}」)");
            Isolation.Check(create7Done && !pasting.IsCompleted,
                $"(7) 自前の移動の途中の、関わりの無い新しいフォルダー: 移動を放す前に終わった ({create7Done}、移動は走っている {!pasting.IsCompleted})");
            hold7.SetResult(new TransferResult(TransferOutcome.Done,
                UndoScene.ItemsFor("rename", new[] { Path.Combine(other, OldDocs) }, new Dictionary<string, string> { [Path.Combine(other, OldDocs)] = oldDocs }), 0, true, null));
            if (!Done(pasting, "自前の移動") || !Done(rename7, "移す物の中の名前の変更"))
            {
                return;
            }
            Isolation.Check(renamed.Contains("議事録_7.txt"), $"(7) 移動を放したあと、名前の変更の差し替えが呼ばれた ({renamed.Contains("議事録_7.txt")})");
            foreach (var list in lists)
            {
                foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
                {
                    list.CancelRename(item);
                }
            }
            while (undo.History.Top is { } r7)
            {
                undo.History.Remove(r7.Id);
            }

            // ---- (8) 「元に戻す」(記録は「別\名簿.txt」への名前の変更) を実行の差し替えの中で止める: 同じ物の削除は待つ ----
            var rosterPath = Path.Combine(other, Roster);
            undo.End(undo.Begin(), new UndoRecord(Guid.NewGuid(), UndoKind.Rename,
                UndoScene.ItemsFor("rename", new[] { rosterPath }, new Dictionary<string, string> { [rosterPath] = Path.Combine(other, "名簿_前.txt") }), 0, Roster, null));
            var executeEntered = false;
            undo.ExecuteOverride = (_, _) =>
            {
                executeEntered = true;
                return hold8.Task;
            };
            var undoing8 = undo.UndoAsync();
            if (!Isolation.Check(Ui.WaitUntil(() => executeEntered, 10_000), $"(8) 「元に戻す」が、実行の差し替えの中で止まった ({undoing8.Status})")
                || !Isolation.Check(Show(otherList, other, Roster), "(8) 「別」の一覧に「名簿.txt」が出ている"))
            {
                return;
            }
            main.StatusBar.ShowTransient("", 0);
            otherList.RecycleProbeOverride = _ => true;
            stub.AnswerYesOnce = true;
            var deleting8 = otherList.DeleteItemsAsync(new[] { otherList.Items.First(i => i.Name == Roster) }, permanent: false);
            Ui.WaitFor(500);
            bool DeletedRoster()
            {
                lock (gate)
                {
                    return deleted.Contains(rosterPath, StringComparer.OrdinalIgnoreCase);
                }
            }
            var deletedEarly8 = DeletedRoster();
            var status8 = Status();
            Isolation.Check(!deletedEarly8 && !deleting8.IsCompleted && status8 == FileListViewModel.DeleteWaitingStatus,
                $"(8) 「元に戻す」の途中の、同じ物の削除: 500 ms たっても差し替えは呼ばれていない ({!deletedEarly8})、知らせ「{status8}」(期待「{FileListViewModel.DeleteWaitingStatus}」)");
            hold8.SetResult(UndoScene.Proceeded());
            if (!Done(undoing8, "元に戻す") || !Done(deleting8, "「元に戻す」と同じ物の削除"))
            {
                return;
            }
            Isolation.Check(DeletedRoster(), $"(8) 「元に戻す」を放したあと、削除の差し替えに「{Roster}」が渡った ({DeletedRoster()})");
            stub.AnswerYesOnce = false;
            otherList.RecycleProbeOverride = null;

            // ---- (9) 転送の差し替えが、タスクを返さずに投げる: そのあとの同じ物の名前の変更は、待たずに走る (帳簿に外れない操作が残らない) ----
            transfer = _ => throw new InvalidOperationException("場面が作った、タスクを返す前の転送の失敗");
            transferEntered = false;
            var noticesBefore9 = stub.Notices.Count;
            var pasting9 = otherList.PasteAsync(link: false);
            if (!Done(pasting9, "投げる自前の移動") || !Isolation.Check(transferEntered, "(9) 転送の差し替えが呼ばれた"))
            {
                return;
            }
            var minutes9 = MinutesRow();
            if (!Isolation.Check(minutes9 is not null, "(9) 「古い資料」の一覧に「議事録」の行が在る"))
            {
                return;
            }
            var rename9 = Rename(oldList, minutes9!, "議事録_9.txt");
            var ran9 = Ui.WaitUntil(() => renamed.Contains("議事録_9.txt"), 2_000);
            Isolation.Check(ran9 && stub.Notices.Skip(noticesBefore9).Contains(FileListViewModel.PasteFailedNotice),
                $"(9) 投げた自前の移動のあとの、同じ物の名前の変更: 2 秒以内に差し替えが呼ばれた ({ran9})、失敗の知らせ [{string.Join(" / ", stub.Notices.Skip(noticesBefore9))}]");
            Done(rename9, "投げた移動のあとの名前の変更");
        }
        finally
        {
            holdDelete.Set();
            hold6.TrySetResult(Array.Empty<UndoItem>());
            hold7.TrySetException(new InvalidOperationException("場面の終わり"));
            hold8.TrySetResult(UndoScene.Proceeded());
            stub.AnswerYesOnce = false;
            if (!aborted)
            {
                otherList.ItemsApplied -= OnApplied;
                foreach (var list in lists)
                {
                    foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
                    {
                        list.CancelRename(item);
                    }
                }
                top.RecycleProbeOverride = null;
                otherList.RecycleProbeOverride = null;
                otherList.PlanOverride = null;
                otherList.TransferOverride = null;
                otherList.ClearClipboardOverride = null;
                services.PasteMoves.Forget();
                undo.ExecuteOverride = null;
                ops.UndoForHarness = null;
                services.UseFileOpsForHarness(null);
                while (undo.History.Top is { } t)
                {
                    undo.History.Remove(t.Id);
                }
                for (var k = 0; k < tabs.Length; k++)
                {
                    main.Service.Navigate(tabs[k].Model, homes[k]);
                }
                main.StatusBar.ShowTransient("", 0);
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            }
        }
    }

    /// <summary>記録の見分け: 種類と、前のパス (新規作成は、できたパス)。</summary>
    private static string Signature(UndoRecord r) =>
        r.Items.Count == 0 ? $"{r.Kind} -" : $"{r.Kind} {r.Items[0].Before ?? r.Items[0].After}";
}
