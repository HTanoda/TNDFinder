using System.Windows;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Settings;
using TndFinder.Core.Undo;
using TndFinder.Shell;
using static UiShots.Scenes.GroupViewsChecks;

namespace UiShots.Scenes;

/// <summary>
/// undo-paste (0.3.0 Task 13b): 切り取りの貼り付けの道を決めてから、自前の移動 (転送用のスレッド) か、シェルの verb か、何もしないかへ進む流れ。
/// 自分の窓 (<see cref="SceneContext.OpenSession"/>。履歴・切り取りの覚えは窓ごとのサービスに 1 つなので、ほかの場面と混ざらない) を開く。
/// <para>
/// 本物のクリップボード・シェルの verb・<c>IFileOperation</c> には触れない: 道を決める口は <see cref="FileListViewModel.PlanOverride"/>、転送は
/// <see cref="FileListViewModel.TransferOverride"/>、クリップボードを空にする口は <see cref="FileListViewModel.ClearClipboardOverride"/>、verb は
/// <see cref="FileListViewModel.FolderVerbOverride"/>、右クリックの「貼り付け」の前の更新番号は <see cref="PasteMoveService.SequenceOverride"/>。
/// 戻す操作は <see cref="UndoService.ExecuteOverride"/>、名前の変更は <see cref="ShellFileOps"/> の差し替え (何も変えない)。
/// 切り取りの覚えの場面だけ、ハーネスの今回の作業フォルダーの中に本物のファイルを作り、物の番号を本物の読み (<see cref="UndoStat.Read"/>、
/// <see cref="ShellContextMenuHost.CheckCutMemory"/>。クリップボードは開かない) で見る。転送の差し替えは <see cref="File.Move(string, string)"/> で動かす。
/// </para>
/// 主張は差し替えの外で行う (差し替えの中では値を控えるだけ)。
/// </summary>
internal sealed class UndoPasteScene : IScene
{
    private const int Wait = 5_000;
    private const uint MoveEffect = 2;

    public string Name => "undo-paste";

    public void Run(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var services = main.Services;
        if (!Isolation.Check(services is { FileOps: null, Undo: null, Transfer: null } && services.OwnerHwnd == IntPtr.Zero,
                "貼り付け (移動): 窓につないだ FileOps・ShellUndo・ShellTransfer は無く、持ち主の窓のハンドルも無い (本物の verb・転送へ届く口が無い)"))
        {
            return;
        }
        var undo = services!.UndoService;
        var moves = services.PasteMoves;
        if (!Isolation.Check(undo.History.Top is null && !undo.History.InProgress && moves.Memory is null && moves.InFlight == 0,
                "貼り付け (移動): 窓を開いた時点で履歴は空、席も切り取りの覚えも走っている移動も無い"))
        {
            return;
        }
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "undo-paste-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        var src = Path.Combine(dir, "元");
        var dst = Path.Combine(dir, "先");
        // 消す・作る前に、対象がハーネスの今回の作業フォルダーの中であることを確かめる (レビュー B5)
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(src, "x.txt"), out var where)
                && ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(dst, "x.txt"), out _),
                $"貼り付け (移動): 対象はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        foreach (var n in new[] { "メモ.txt", "メモ2.txt" })
        {
            File.WriteAllBytes(Path.Combine(dst, n), new byte[16]);
        }

        var window = session.Window;
        foreach (var v in PaneViews(window))
        {
            ListOf(v).FocusRequestOverride = (_, _) => { };
            ListOf(v).FocusRenameBoxOverride = _ => { };
        }

        // 名前の変更の差し替え: ディスクの名前は変えない。記録の値は作り物
        using var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, newName) => Path.Combine(Path.GetDirectoryName(path)!, newName),
            // 最後の直しの Y2: この場面は作成・削除を使わない。行を足したときに本物の IFileOperation へ落ちないよう、呼ばれたら投げる
            CreateOverrideForHarness = (_, _, _) => throw new InvalidOperationException("場面 undo-paste は新規作成を使わない (本物のシェルへ落とさない守り)"),
            DeleteOverrideForHarness = (_, _) => throw new InvalidOperationException("場面 undo-paste は削除を使わない (本物のシェルへ落とさない守り)"),
        };
        ops.UndoForHarness = (what, paths) => Task.FromResult<IReadOnlyList<UndoItem>>(
            what == "rename" ? paths.Select(p => new UndoItem(p + ".前", p, Stamp, Parent)).ToArray() : Array.Empty<UndoItem>());
        services.UseFileOpsForHarness(ops);

        // 戻す操作の差し替え: 呼ばれた記録を控え、1 つ戻した結果を返す
        var calls = new List<UndoRecord>();
        undo.ExecuteOverride = (record, _) =>
        {
            calls.Add(record);
            return Task.FromResult(Proceeded());
        };

        // 製品と同じ一覧のコマンドの登録 (Ctrl+V = PasteAsync、Ctrl+Z = edit.undo)。押すのは Ctrl+V と Ctrl+Z だけ
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterListCommands(registry);
        var keys = new KeyBindingService(Keymap.Default, registry);
        keys.Attach(window, main);

        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        var fileList = ListOf(ViewOf(window, pane)!);
        var listElement = fileList.ListControl;
        var stub = HarnessDialogs.Instance;
        var statusBarWas = main.Settings.Features.StatusBar;

        // ---- 貼り付けの差し替え (値を控えるだけ。主張は外で) ----
        uint seq = 100;
        var plans = new List<(string Folder, CutMemory? Memory)>();
        Func<string, CutMemory?, Task<PastePlan>> plan = (_, _) => Task.FromResult(new PastePlan(PasteRoute.Nothing, null, null, CutMemoryVerdict.NoMemory));
        var transfers = new List<TransferRequest>();
        Func<TransferRequest, Task<TransferResult>> transfer = r => Task.FromResult(Moved(r, dst));
        var clears = new List<uint>();
        var clearAnswer = true;
        var verbs = new List<(string Verb, MarkerReason? Top, bool InProgress, CutMemory? Memory)>();        Func<Task<ShellPasteResult>> verbResult = () => Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
        var delays = new List<TimeSpan>();
        var shellRuns = new List<string?>();
        try
        {
            list.PlanOverride = (folder, memory) =>
            {
                plans.Add((folder, memory));
                return plan(folder, memory);
            };
            list.TransferOverride = r =>
            {
                transfers.Add(r);
                return transfer(r);
            };
            list.ClearClipboardOverride = s =>
            {
                clears.Add(s);
                return Task.FromResult(clearAnswer);
            };
            list.FolderVerbOverride = (_, verb, memory) =>
            {
                verbs.Add((verb, undo.History.Top?.Marker, undo.History.InProgress, memory));
                return verbResult();
            };
            list.DelayOverride = (d, _) => delays.Add(d);
            list.IsWatchingOverride = _ => false;
            moves.SequenceOverride = () => seq;

            main.Service.Navigate(tab.Model, dst);
            var settled = Ui.WaitUntil(() => list.IsActive && FileListViewModel.KeyOf(list.Path) == FileListViewModel.KeyOf(dst)
                                              && list.Status == TndFinder.Core.Listing.ListingStatus.Live && list.Items.Count >= 2, 10_000);
            Ui.WaitFor(400);
            if (!Isolation.Check(settled && list.CanModify && list.PasteSeams, "貼り付け (移動): 一覧が貼り付け先を表示し、変更でき、貼り付けの差し替えが付いている"))
            {
                return;
            }
            var folder = list.FolderParsingName!;

            string Status() => main.StatusBar.TransientText ?? "";
            void Mark() => main.StatusBar.ShowTransient("(場面の印)", 60);
            bool Press(Key key = Key.Z, bool repeat = false) => keys.HandleKey(key, ModifierKeys.Control, listElement, repeat);
            string[] NewNotices(int from) => stub.Notices.Skip(from).ToArray();
            void Finish(Task t, string what)
            {
                if (!Ui.WaitUntil(() => t.IsCompleted, 10_000))
                {
                    Isolation.Check(false, $"{what}: 10 秒で終わらなかった (状態 {t.Status})");
                }
                Ui.WaitFor(100);
            }
            UndoRecord Push(UndoRecord r)
            {
                undo.End(undo.Begin(), r);
                return r;
            }
            var renameNo = 0;
            UndoRecord Renamed() => Push(new UndoRecord(Guid.NewGuid(), UndoKind.Rename,
                new[] { new UndoItem(Path.Combine(dst, "下書き.txt"), Path.Combine(dst, $"清書{++renameNo}.txt"), Stamp, Parent) }, 0, $"清書{renameNo}.txt", null));
            ClipboardFiles Cut(IReadOnlyList<string> paths) => new(paths, true, MoveEffect, seq);
            // 元の番号は、求めごとに別の値 (同じ番号だと、走っている移動と「番号で関わりが在る」と見られる。0.3.2 の再レビュー M1)
            var sourceIdNo = 0;
            TransferRequest Request(params string[] names) => RequestFor(names.Select(n => Path.Combine(src, n)).ToArray(),
                names.Select(_ => new ItemId(1, (UInt128)(500 + ++sourceIdNo), DateTimeOffset.UnixEpoch)).ToArray());
            TransferRequest RequestFor(IReadOnlyList<string> sources, IReadOnlyList<ItemId> ids) =>
                new(true, sources, folder, ids, new ItemId(1, 900, DateTimeOffset.UnixEpoch), seq, folder, new[] { new ItemId(1, 901, DateTimeOffset.UnixEpoch) });
            // 道を決める口の差し替え: 本物の口と同じ順 (切り取りの覚えの確かめ → Stop なら Nothing で返す → 道)。覚えの確かめは本物の静的な関数 (ファイルを読むだけ)
            void UsePlan(PasteRoute route, TransferRequest? request, IReadOnlyList<string>? paths = null)
            {
                plan = (_, memory) =>
                {
                    var verdict = memory is null ? CutMemoryVerdict.NoMemory
                        : ShellContextMenuHost.CheckCutMemory(memory, seq, ShellContextMenuHost.CutMemoryMenuReadLimit);
                    var clip = Cut(request?.Sources ?? paths ?? new[] { Path.Combine(src, "報告書.txt") });
                    return Task.FromResult(verdict == CutMemoryVerdict.Stop
                        ? new PastePlan(PasteRoute.Nothing, clip, null, verdict)
                        : new PastePlan(route, clip, request, verdict));
                };
            }
            void Paste(string what) => Finish(list.PasteAsync(link: false), what);
            // 履歴の新しい順の n 件を読む (先頭から外して控え、古い順に入れ直して元の並びに戻す)
            List<UndoRecord> Newest(int n)
            {
                var taken = new List<UndoRecord>();
                while (taken.Count < n && undo.History.Top is { } top)
                {
                    undo.History.Remove(top.Id);
                    taken.Add(top);
                }
                for (var i = taken.Count - 1; i >= 0; i--)
                {
                    undo.End(undo.Begin(), taken[i]);
                }
                return taken;
            }

            // ==== (1) 自前の移動: 記録「貼り付け (移動)」、クリップボードを空にする口が 1 回、verb は呼ばない、追加の読み直しは予約しない。Ctrl+Z で戻る ====
            var req1 = Request("報告書.txt");
            UsePlan(PasteRoute.OwnMove, req1);
            var refreshBefore = list.RefreshRequests;
            var pressed1 = Press(Key.V);
            Ui.WaitUntil(() => transfers.Count == 1 && !undo.History.InProgress && clears.Count == 1, Wait);
            Ui.WaitFor(200);
            var top1 = undo.History.Top;
            Isolation.Check(pressed1 && plans.Count == 1 && plans[0].Folder == folder && plans[0].Memory is null,
                $"(1) Ctrl+V で道を決める口を 1 回呼んだ ({plans.Count} 回、貼り付け先 {(plans.Count > 0 ? plans[0].Folder == folder : false)}、覚えなし {(plans.Count > 0 ? plans[0].Memory is null : false)})");
            Isolation.Check(transfers.Count == 1 && ReferenceEquals(transfers[0], req1) && verbs.Count == 0,
                $"(1) 自前の転送が 1 回 (求めはそのまま {(transfers.Count > 0 && ReferenceEquals(transfers[0], req1))})、シェルの verb は呼ばない ({verbs.Count} 回)");
            Isolation.Check(top1 is { Kind: UndoKind.Move, FirstName: "報告書.txt", Items.Count: 1, NotUndoable: 0 } && !undo.History.InProgress,
                $"(1) 先頭は「貼り付け (移動)」の記録 ({Describe(top1)})、席は残らない ({!undo.History.InProgress})");
            Isolation.Check(clears.SequenceEqual(new[] { seq }) && moves.Memory is null,
                $"(1) 全部移った: クリップボードを空にする口を、読んだ時の更新番号で 1 回 ({string.Join(", ", clears)})、切り取りの覚えは無い ({moves.Memory is null})");
            Isolation.Check(delays.Count == 0 && list.RefreshRequests - refreshBefore == 1,
                $"(1) 読み直しは 1 回だけ頼む (この一覧 {list.RefreshRequests - refreshBefore} 回)、verb の道だけの追加の読み直しは予約しない ({delays.Count} 件)");
            var menu1 = FileListView.BackgroundPrepend(list, canPaste: false);
            Isolation.Check(menu1.Count > 0 && menu1[0].Text == "元に戻す: 「報告書.txt」の貼り付け (移動)",
                $"(1) 何もない所のメニューの先頭「{(menu1.Count > 0 ? menu1[0].Text : "")}」");
            var c1 = calls.Count;
            Press();
            Ui.WaitUntil(() => calls.Count > c1 && !undo.Running, Wait);
            Ui.WaitFor(100);
            Isolation.Check(calls.Count == c1 + 1 && ReferenceEquals(calls[^1], top1) && Status() == "「報告書.txt」の貼り付け (移動) を元に戻しました",
                $"(1) Ctrl+Z がその記録を戻した ({calls.Count - c1} 回)、状態バー「{Status()}」");

            // ==== (2) 始める直前の確かめで変わっていた: 窓で知らせる、席を捨てる、クリップボードに触れない ====
            var r2 = Renamed();
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.ChangedWhileWaiting, Array.Empty<UndoItem>(), 0, false, null));
            UsePlan(PasteRoute.OwnMove, Request("見積.xlsx"));
            var n2 = stub.Notices.Count;
            var clears2 = clears.Count;
            Paste("(2) 待っている間に変わった");
            var notices2 = NewNotices(n2);
            Isolation.Check(notices2.SequenceEqual(new[] { "待っている間に対象が変わったため、貼り付けを取りやめました" }),
                $"(2) 知らせ「{string.Join("」「", notices2)}」(期待 1 回)");
            Isolation.Check(ReferenceEquals(undo.History.Top, r2) && !undo.History.InProgress && clears.Count == clears2 && moves.Memory is null && verbs.Count == 0,
                $"(2) 席は捨てた (先頭 {Describe(undo.History.Top)}、席 {undo.History.InProgress})、空にする口 {clears.Count - clears2} 回、覚え {moves.Memory is not null}、verb {verbs.Count} 回");

            // ==== (3) 別の名前でできた: 状態バー (隠していれば窓) ====
            transfer = r => Task.FromResult(Moved(r, dst, renamedTo: "見積 - コピー.xlsx"));
            UsePlan(PasteRoute.OwnMove, Request("見積.xlsx"));
            Mark();
            Paste("(3) 別の名前");
            Isolation.Check(Status() == "同じ名前の物ができていたため、「見積 - コピー.xlsx」の名前で貼り付けました"
                    && undo.History.Top is { Kind: UndoKind.Move, FirstName: "見積 - コピー.xlsx" },
                $"(3) 状態バー「{Status()}」、記録 {Describe(undo.History.Top)}");
            main.Settings.Features.StatusBar = false;
            var n3 = stub.Notices.Count;
            Mark();
            Paste("(3) 別の名前 (状態バーを隠す)");
            main.Settings.Features.StatusBar = true;
            var notices3 = NewNotices(n3);
            Isolation.Check(notices3.SequenceEqual(new[] { "同じ名前の物ができていたため、「見積 - コピー.xlsx」の名前で貼り付けました" }) && Status() == "(場面の印)",
                $"(3) 状態バーを隠す: 知らせ「{string.Join("」「", notices3)}」、状態バーは変わらない ({Status() == "(場面の印)"})");
            transfer = r => Task.FromResult(Moved(r, dst, renamedTo: "見積 - コピー.xlsx", renamedCount: 2));
            UsePlan(PasteRoute.OwnMove, Request("見積.xlsx", "見積2.xlsx"));
            Paste("(3) 別の名前が 2 個");
            Isolation.Check(Status() == "同じ名前の物ができていたため、「見積 - コピー.xlsx」ほか 1 個を、別の名前で貼り付けました",
                $"(3) 2 個のとき、状態バー「{Status()}」");

            // ==== (4) 転送を止めておく: 進行中、Ctrl+Z は断る、名前の変更はできる、2 つ目の自前の貼り付けは「前の貼り付けが終わってから始めます」 ====
            var hold1 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var hold2 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var holds = new Queue<TaskCompletionSource<TransferResult>>(new[] { hold1, hold2 });
            transfer = r => holds.Count > 0 ? holds.Dequeue().Task : Task.FromResult(Moved(r, dst));
            var req4a = Request("資料1.txt");
            var req4b = Request("資料2.txt");
            var before4 = Renamed();
            UsePlan(PasteRoute.OwnMove, req4a);
            var t4 = list.PasteAsync(link: false);
            var started4 = Ui.WaitUntil(() => transfers.Count > 0 && ReferenceEquals(transfers[^1], req4a), Wait);
            Ui.WaitFor(100);
            var running4 = undo.History.InProgress && !t4.IsCompleted && !list.IsPasteRunning && moves.InFlight == 1;
            Isolation.Check(started4 && running4,
                $"(4) 転送の間: 席は埋まっていない ({undo.History.InProgress})、貼り付けは終わっていない ({!t4.IsCompleted})、一覧の「走っている」は下ろした ({!list.IsPasteRunning})、走っている移動 {moves.InFlight}");
            var c4 = calls.Count;
            Press();
            Ui.WaitFor(300);
            Isolation.Check(calls.Count == c4 && Status() == UndoText.Busy, $"(4) 転送の間の Ctrl+Z: 戻す操作 {calls.Count - c4} 回 (期待 0)、状態バー「{Status()}」");
            var memo = list.Items.First(i => i.Name == "メモ.txt");
            memo.EditName = "メモ_改.txt";
            memo.IsEditing = true;
            var rename4 = list.CommitRenameAsync(memo);
            Finish(rename4, "(4) 転送の間の名前の変更");
            Isolation.Check(rename4.IsCompletedSuccessfully && undo.History.Top is { Kind: UndoKind.Rename, FirstName: "メモ_改.txt" },
                $"(4) 転送の間に名前の変更ができた (先頭 {Describe(undo.History.Top)})");
            // 2 つ目は別の切り取り (別の更新番号)。同じ更新番号の 2 つ目は、走っている間は始めない (最後の直しの U1。場面 (21))。
            // 1 つ目と関わりの在る物 (1 つ目の元の親フォルダー「元」) にする。関わりの無い物は、待たずにシェルの道へ進む (0.3.2 Q01。場面 (28))
            seq = 101;
            req4b = RequestFor(new[] { src }, new[] { new ItemId(1, 1510, DateTimeOffset.UnixEpoch) });
            UsePlan(PasteRoute.OwnMove, req4b);
            Mark();
            var t4b = list.PasteAsync(link: false);
            var queued4 = Ui.WaitUntil(() => transfers.Count > 0 && ReferenceEquals(transfers[^1], req4b), Wait);
            Ui.WaitFor(100);
            Isolation.Check(queued4 && Status() == "前の貼り付けが終わってから始めます" && moves.InFlight == 2,
                $"(4) 2 つ目の自前の貼り付けは転送へ渡した ({queued4})、状態バー「{Status()}」、走っている移動 {moves.InFlight}");
            // どちらも終わっていない間: 埋まっていない席が 2 つ在り、Ctrl+Z は断る (レビュー B3)
            var c4b = calls.Count;
            Mark();
            Press();
            Ui.WaitFor(300);
            var top4mid = undo.History.Top;
            Isolation.Check(calls.Count == c4b && Status() == UndoText.Busy && undo.History.InProgress && !t4.IsCompleted && !t4b.IsCompleted
                    && top4mid is { Kind: UndoKind.Rename, FirstName: "メモ_改.txt" },
                $"(4) 2 つとも転送の間の Ctrl+Z: 戻す操作 {calls.Count - c4b} 回 (期待 0)、状態バー「{Status()}」、席 {undo.History.InProgress}、先頭 {Describe(top4mid)}");
            hold1.SetResult(Moved(req4a, dst));
            hold2.SetResult(Moved(req4b, dst));
            Finish(t4, "(4) 1 つ目");
            Finish(t4b, "(4) 2 つ目");
            // 終わったあとの並び (新しい順): 2 つ目の貼り付け → 転送の間の名前の変更 → 1 つ目の貼り付け → 前に入れた名前の変更 (席を取った順)
            var order4 = Newest(4);
            Isolation.Check(order4.Count == 4 && order4[0] is { Kind: UndoKind.Move, FirstName: "元" } && order4[1] is { Kind: UndoKind.Rename, FirstName: "メモ_改.txt" }
                    && order4[2] is { Kind: UndoKind.Move, FirstName: "資料1.txt" } && ReferenceEquals(order4[3], before4)
                    && !undo.History.InProgress && moves.InFlight == 0,
                $"(4) 放したあとの並び (新しい順) {string.Join(" / ", order4.Select(Describe))}、席は残らない ({!undo.History.InProgress})、走っている移動 {moves.InFlight}");

            // ==== (4b) 道を決めている間の次の Ctrl+V は捨てる (同じ一覧で 1 つ) ====
            var planHold = new TaskCompletionSource<PastePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
            plan = (_, _) => planHold.Task;
            var p4 = plans.Count;
            var t4c = list.PasteAsync(link: false);
            Ui.WaitFor(100);
            var running4c = list.IsPasteRunning;
            var t4d = list.PasteAsync(link: false);
            Ui.WaitFor(100);
            Isolation.Check(running4c && t4d.IsCompleted && plans.Count == p4 + 1,
                $"(4b) 道を決めている間 ({running4c}) の 2 つ目は捨てた (終わった {t4d.IsCompleted}、道を決める口 {plans.Count - p4} 回)");
            planHold.SetResult(new PastePlan(PasteRoute.Nothing, null, null, CutMemoryVerdict.NoMemory));
            Finish(t4c, "(4b) 道を決める口を放す");

            // ==== (5) シェルの道で、クリップボードが変わった: 窓で知らせる、先に入れた印は残す、読み直しの予約をしない ====
            var r5 = Renamed();
            UsePlan(PasteRoute.Shell, null);
            verbResult = () => Task.FromResult(new ShellPasteResult(false, Array.Empty<string>()) { ClipboardChanged = true });
            var n5 = stub.Notices.Count;
            var v5 = verbs.Count;
            var d5 = delays.Count;
            Paste("(5) クリップボードが変わった");
            var notices5 = NewNotices(n5);
            Isolation.Check(notices5.SequenceEqual(new[] { "クリップボードが変わったため、貼り付けを取りやめました" }),
                $"(5) 知らせ「{string.Join("」「", notices5)}」(期待 1 回)");
            Isolation.Check(verbs.Count == v5 + 1 && verbs[^1].Top == MarkerReason.ShellPaste && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste }
                    && !undo.History.InProgress && delays.Count == d5,
                $"(5) verb を呼ぶ時には印が先頭 ({(verbs.Count > v5 ? verbs[^1].Top?.ToString() : "呼ばれていない")})、印は残る ({Describe(undo.History.Top)})、追加の読み直し {delays.Count - d5} 件");
            undo.History.Remove(undo.History.Top!.Id);
            undo.History.Remove(r5.Id);

            // ==== (6) シェルの道 (今までどおり): 印「貼り付け」を入れてから verb、読み直しの予約あり。Ctrl+Z は名前を戻さずに知らせる ====
            var r6 = Renamed();
            verbResult = () => Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
            var v6 = verbs.Count;
            var d6 = delays.Count;
            var t6 = transfers.Count;
            Paste("(6) シェルの道");
            var top6 = undo.History.Top;
            Isolation.Check(verbs.Count == v6 + 1 && verbs[^1].Verb == "paste" && verbs[^1].Top == MarkerReason.ShellPaste && !verbs[^1].InProgress
                    && delays.Count > d6 && transfers.Count == t6,
                $"(6) verb paste を印のあとに 1 回 ({verbs.Count - v6} 回)、追加の読み直しの予約 {delays.Count - d6} 件、転送 {transfers.Count - t6} 回");
            Blocked("6 シェルの道", top6, r6, MarkerReason.ShellPaste);

            // ==== (7) 全部は移らなかった: クリップボードを空にしない、切り取りの覚えを作る ====
            var req7 = Request("資料3.txt", "資料4.txt");
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(r.Sources[0], dst) }, 0, false, null));
            UsePlan(PasteRoute.OwnMove, req7);
            var clears7 = clears.Count;
            Paste("(7) 一部だけ移った");
            Isolation.Check(clears.Count == clears7 && moves.Memory is { } m7 && m7.Sequence == seq && m7.Sources.SequenceEqual(req7.Sources) && m7.SourceIds.SequenceEqual(req7.SourceIds)
                    && undo.History.Top is { Kind: UndoKind.Move, Items.Count: 1 },
                $"(7) 空にする口 {clears.Count - clears7} 回 (期待 0)、覚え {(moves.Memory is { } m ? $"番号 {m.Sequence}・{m.Sources.Count} 個" : "なし")}、記録 {Describe(undo.History.Top)}");
            moves.Forget();

            // ==== (8) 切り取りの覚え (本物のファイルと本物の読み) ====
            // (8a) 移り終わった場所に、番号の違う物ができた → Ctrl+V は取りやめて知らせる
            seq = 200;
            var a = MakeFile(src, "報告書A.txt");
            var b = MakeFile(src, "報告書B.txt");
            var req8 = RequestFor(new[] { a, b }, new[] { IdOf(a), IdOf(b) });
            transfer = r =>
            {
                File.Move(a, Path.Combine(dst, "報告書A.txt"));
                return Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(a, dst) }, 0, false, null));
            };
            UsePlan(PasteRoute.OwnMove, req8);
            Paste("(8a) 一部だけ移った");
            var remembered8 = moves.Memory is { Sequence: 200 } m8 && m8.Sources.SequenceEqual(new[] { a, b });
            MakeFile(src, "報告書A.txt");
            var top8 = undo.History.Top;
            var n8 = stub.Notices.Count;
            var t8 = transfers.Count;
            var v8 = verbs.Count;
            Paste("(8a) 同じ更新番号のまま、もう一度");
            var notices8 = NewNotices(n8);
            Isolation.Check(remembered8 && notices8.SequenceEqual(new[] { CutMemoryCheck.StopNotice }) && transfers.Count == t8 && verbs.Count == v8
                    && ReferenceEquals(undo.History.Top, top8) && !undo.History.InProgress,
                $"(8a) 覚えた ({remembered8})、知らせ「{string.Join("」「", notices8)}」、転送 {transfers.Count - t8} 回・verb {verbs.Count - v8} 回 (期待 0)、席は捨てた (先頭 {Describe(undo.History.Top)})");

            // (8d) 同じ状態で、一覧の項目の右クリックの「貼り付け」: シェルに実行させず、同じ知らせ。印は入れない
            void ChooseInMenu(string verb)
            {
                var chosen = false;
                fileList.MenuCheckOverride = _ => Task.FromResult(true);
                fileList.ShellMenuOverride = (host, _) =>
                {
                    host.ChooseShellItemForHarness(verb, () => shellRuns.Add(verb));
                    chosen = true;
                };
                ListChecks.Select(listElement, list.Items.First(i => !i.IsDirectory));
                fileList.ShowMenu(new Point(0, 0), forItems: true);
                Ui.WaitUntil(() => chosen, Wait);
                fileList.MenuCheckOverride = null;
                fileList.ShellMenuOverride = null;
                Isolation.Check(chosen, $"(8) メニューの係に口をつないだ所まで来た (verb {verb})");
            }
            var runs8 = shellRuns.Count;
            n8 = stub.Notices.Count;
            var top8d = undo.History.Top;
            ChooseInMenu("paste");
            Ui.WaitUntil(() => stub.Notices.Count > n8, Wait);
            var notices8d = NewNotices(n8);
            Isolation.Check(shellRuns.Count == runs8 && notices8d.SequenceEqual(new[] { CutMemoryCheck.StopNotice }) && ReferenceEquals(undo.History.Top, top8d),
                $"(8d) 右クリックの「貼り付け」: シェルの実行 {shellRuns.Count - runs8} 回 (期待 0)、知らせ「{string.Join("」「", notices8d)}」、印を入れない (先頭 {Describe(undo.History.Top)})");

            // (8b) 新しい切り取り (更新番号が変わった): 覚えは消えて進む。移ったあとに元の場所へ別の物が現れて、全部が移ったと言えなかった → もう一度は取りやめる
            seq = 201;
            var c = MakeFile(src, "見積C.xlsx");
            var req8b = RequestFor(new[] { c }, new[] { IdOf(c) });
            transfer = r =>
            {
                File.Move(c, Path.Combine(dst, "見積C.xlsx"));
                MakeFile(src, "見積C.xlsx");
                return Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(c, dst) }, 0, false, null));
            };
            UsePlan(PasteRoute.OwnMove, req8b);
            t8 = transfers.Count;
            Paste("(8b) 新しい切り取り");
            var passed8b = transfers.Count == t8 + 1 && moves.Memory is { Sequence: 201 } m8b && m8b.Sources.SequenceEqual(new[] { c });
            n8 = stub.Notices.Count;
            Paste("(8b) 同じ更新番号のまま、もう一度");
            var notices8b = NewNotices(n8);
            Isolation.Check(passed8b && notices8b.SequenceEqual(new[] { CutMemoryCheck.StopNotice }) && transfers.Count == t8 + 1,
                $"(8b) 番号の変わった切り取りは進み、覚えを置き換えた ({passed8b})、もう一度は取りやめ (知らせ「{string.Join("」「", notices8b)}」、転送 {transfers.Count - t8} 回)");

            // (8c) 番号が同じ物 (移らなかった物) と、無い物 (移り終わった物) だけ → 通す (Ctrl+V も右クリックも)
            seq = 202;
            var d = MakeFile(src, "メモD.txt");
            var e = MakeFile(src, "メモE.txt");
            var req8c = RequestFor(new[] { d, e }, new[] { IdOf(d), IdOf(e) });
            transfer = r =>
            {
                File.Move(d, Path.Combine(dst, "メモD.txt"));
                return Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(d, dst) }, 0, false, null));
            };
            UsePlan(PasteRoute.OwnMove, req8c);
            Paste("(8c) 一部だけ移った");
            UsePlan(PasteRoute.Shell, null, new[] { d, e });
            n8 = stub.Notices.Count;
            v8 = verbs.Count;
            Paste("(8c) もう一度 (シェルの道)");
            runs8 = shellRuns.Count;
            ChooseInMenu("paste");
            Ui.WaitFor(300);
            Isolation.Check(moves.Memory is { Sequence: 202 } && verbs.Count == v8 + 1 && shellRuns.Count == runs8 + 1 && NewNotices(n8).Length == 0
                    && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellMenu },
                $"(8c) 残りが同じ物だけなら通す: verb {verbs.Count - v8} 回、右クリックの実行 {shellRuns.Count - runs8} 回、知らせ {NewNotices(n8).Length} 件、先頭 {Describe(undo.History.Top)}");

            // (8e) 更新番号が変わったあとの右クリックの「貼り付け」: 覚えを消して通す
            seq = 203;
            runs8 = shellRuns.Count;
            ChooseInMenu("paste");
            Ui.WaitFor(300);
            Isolation.Check(moves.Memory is null && shellRuns.Count == runs8 + 1,
                $"(8e) 番号が変わった: 覚えを消した ({moves.Memory is null})、シェルの実行 {shellRuns.Count - runs8} 回");

            // (8f) 右クリックの確かめが投げた (更新番号の読みの差し替えが投げる): シェルに実行させない (覚えが在るので止める側)
            moves.Remember(new CutMemory(seq, new[] { d, e }, new[] { IdOf(e), IdOf(e) }), fromHarness: true);
            moves.SequenceOverride = () => throw new InvalidOperationException("場面が作った更新番号の読みの失敗");
            runs8 = shellRuns.Count;
            n8 = stub.Notices.Count;
            ChooseInMenu("paste");
            Ui.WaitUntil(() => stub.Notices.Count > n8, Wait);
            moves.SequenceOverride = () => seq;
            Isolation.Check(shellRuns.Count == runs8 && NewNotices(n8).SequenceEqual(new[] { CutMemoryCheck.StopNotice }),
                $"(8f) 確かめが投げた: シェルの実行 {shellRuns.Count - runs8} 回 (期待 0)、知らせ「{string.Join("」「", NewNotices(n8))}」");
            moves.Forget();

            // ==== (9) 記録に入る項目が無いが、何かは起きた (Items 空・NotRecorded 1): 印。Ctrl+Z は前の名前の変更を戻さない ====
            seq = 300;
            var r9 = Renamed();
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Done, Array.Empty<UndoItem>(), 1, false, null));
            UsePlan(PasteRoute.OwnMove, Request("資料5.txt"));
            Paste("(9) 記録なし");
            Blocked("9 記録なし", undo.History.Top, r9, MarkerReason.NothingRecorded);

            // ==== (10) 取りやめ (Cancelled) を「何も起きていない」と読まない ====
            var r10 = Renamed();
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Cancelled, new[] { ItemOf(r.Sources[0], dst) }, 1, false, null));
            UsePlan(PasteRoute.OwnMove, Request("資料6.txt", "資料7.txt"));
            var n10 = stub.Notices.Count;
            Paste("(10) 取りやめ (済んだ物あり)");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.Move, FirstName: "資料6.txt", Items.Count: 1, NotUndoable: 1 } && NewNotices(n10).Length == 0 && moves.Memory is not null,
                $"(10) 取りやめでも済んだ物は記録 ({Describe(undo.History.Top)})、知らせ {NewNotices(n10).Length} 件 (期待 0)、覚え {moves.Memory is not null}");
            undo.History.Remove(undo.History.Top!.Id);
            moves.Forget();
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Cancelled, Array.Empty<UndoItem>(), 1, false, null));
            Paste("(10) 取りやめ (起きたかもしれない物あり)");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.NothingRecorded } && NewNotices(n10).Length == 0,
                $"(10) 取りやめで記録なし・起きたかもしれない物あり: 印 ({Describe(undo.History.Top)})、知らせ {NewNotices(n10).Length} 件");
            undo.History.Remove(undo.History.Top!.Id);
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Cancelled, Array.Empty<UndoItem>(), 0, false, null));
            Paste("(10) 取りやめ (何も起きていない)");
            Isolation.Check(ReferenceEquals(undo.History.Top, r10) && !undo.History.InProgress && NewNotices(n10).Length == 0,
                $"(10) 取りやめで何も起きていない: 席を捨てた (先頭 {Describe(undo.History.Top)}、席 {undo.History.InProgress})、知らせ {NewNotices(n10).Length} 件");
            moves.Forget();

            // ==== (11) 転送が投げた: 印、失敗の知らせ、覚え ====
            transfer = _ => Task.FromException<TransferResult>(new InvalidOperationException("場面が作った転送の失敗"));
            UsePlan(PasteRoute.OwnMove, Request("資料8.txt"));
            var n11 = stub.Notices.Count;
            Paste("(11) 転送が投げた");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.NothingRecorded } && !undo.History.InProgress
                    && NewNotices(n11).SequenceEqual(new[] { FileListViewModel.PasteFailedNotice }) && moves.Memory is not null && moves.InFlight == 0,
                $"(11) 印 ({Describe(undo.History.Top)})、知らせ「{string.Join("」「", NewNotices(n11))}」、覚え {moves.Memory is not null}、走っている移動 {moves.InFlight}");
            undo.History.Remove(undo.History.Top!.Id);
            moves.Forget();

            // ==== (12) シェルの前の失敗: 失敗の知らせ、席を捨てる ====
            transfer = _ => Task.FromResult(new TransferResult(TransferOutcome.FailedBeforeShell, Array.Empty<UndoItem>(), 0, false, null));
            var n12 = stub.Notices.Count;
            Paste("(12) シェルの前の失敗");
            Isolation.Check(ReferenceEquals(undo.History.Top, r10) && !undo.History.InProgress && NewNotices(n12).SequenceEqual(new[] { FileListViewModel.PasteFailedNotice }),
                $"(12) 席を捨てた (先頭 {Describe(undo.History.Top)})、知らせ「{string.Join("」「", NewNotices(n12))}」");

            // ==== (13) 道が Nothing (同じフォルダーへの切り取り): 何もしない ====
            UsePlan(PasteRoute.Nothing, null);
            var n13 = stub.Notices.Count;
            var t13 = transfers.Count;
            var v13 = verbs.Count;
            Paste("(13) 何もしない");
            Isolation.Check(ReferenceEquals(undo.History.Top, r10) && !undo.History.InProgress && NewNotices(n13).Length == 0 && transfers.Count == t13 && verbs.Count == v13,
                $"(13) 何もしない: 先頭 {Describe(undo.History.Top)}、知らせ {NewNotices(n13).Length} 件、転送 {transfers.Count - t13} 回、verb {verbs.Count - v13} 回");

            // ==== (14) 転送が始まる前に取り消された (終了の途中): 席を捨てる、知らせない ====
            transfer = _ => Task.FromCanceled<TransferResult>(new CancellationToken(canceled: true));
            UsePlan(PasteRoute.OwnMove, Request("資料9.txt"));
            var n14 = stub.Notices.Count;
            Paste("(14) 取り消し");
            Isolation.Check(ReferenceEquals(undo.History.Top, r10) && !undo.History.InProgress && NewNotices(n14).Length == 0 && moves.InFlight == 0,
                $"(14) 取り消し: 席を捨てた (先頭 {Describe(undo.History.Top)})、知らせ {NewNotices(n14).Length} 件、走っている移動 {moves.InFlight}");

            // ==== (15) Ctrl+V のキーの繰り返しでは、貼り付けを始めない ====
            UsePlan(PasteRoute.Nothing, null);
            var p15 = plans.Count;
            var repeat15 = Press(Key.V, repeat: true);
            Ui.WaitFor(300);
            var afterRepeat = plans.Count;
            Press(Key.V);
            Ui.WaitUntil(() => plans.Count > afterRepeat, Wait);
            Isolation.Check(repeat15 && afterRepeat == p15 && plans.Count == p15 + 1,
                $"(15) 繰り返しの Ctrl+V は処理済み ({repeat15})、道を決める口 {afterRepeat - p15} 回 (期待 0)。対照: 繰り返しでない Ctrl+V で {plans.Count - afterRepeat} 回");

            // ==== (16) ショートカットの貼り付けは、道を決めない (今までどおり印を入れて verb) ====
            var p16 = plans.Count;
            var v16 = verbs.Count;
            Finish(list.PasteAsync(link: true), "(16) ショートカットの貼り付け");
            Isolation.Check(plans.Count == p16 && verbs.Count == v16 + 1 && verbs[^1].Verb == "pastelink" && verbs[^1].Top == MarkerReason.ShellPaste,
                $"(16) 道を決める口 {plans.Count - p16} 回 (期待 0)、verb {(verbs.Count > v16 ? verbs[^1].Verb : "なし")}、印 {(verbs.Count > v16 ? verbs[^1].Top?.ToString() : "なし")}");

            // ==== (17) シェルの道で、verb の直前に切り取りの覚えをもう一度確かめる (Codex 3a の Q1 の 3。レビュー A1) ====
            seq = 400;
            var memory17 = new CutMemory(seq, new[] { Path.Combine(src, "資料10.txt") }, new[] { new ItemId(1, 610, DateTimeOffset.UnixEpoch) });
            moves.Remember(memory17, fromHarness: true);
            UsePlan(PasteRoute.Shell, null, memory17.Sources);
            verbResult = () => Task.FromResult(new ShellPasteResult(false, Array.Empty<string>()) { CutMemoryStopped = true });
            var r17 = Renamed();
            var n17 = stub.Notices.Count;
            var v17 = verbs.Count;
            var d17 = delays.Count;
            var refresh17 = list.RefreshRequests;
            Paste("(17) verb の直前の確かめで止まった");
            var notices17 = NewNotices(n17);
            Isolation.Check(verbs.Count == v17 + 1 && ReferenceEquals(verbs[^1].Memory, memory17) && ReferenceEquals(moves.Memory, memory17),
                $"(17) verb の差し替えに、今の覚えそのものが渡った ({(verbs.Count > v17 && ReferenceEquals(verbs[^1].Memory, memory17))})");
            Isolation.Check(notices17.SequenceEqual(new[] { CutMemoryCheck.StopNotice }) && list.RefreshRequests == refresh17 && delays.Count == d17
                    && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste } && !undo.History.InProgress,
                $"(17) 知らせ「{string.Join("」「", notices17)}」(期待 StopNotice が 1 回、失敗の知らせなし)、読み直し {list.RefreshRequests - refresh17} 回・予約 {delays.Count - d17} 件 (期待 0)、先頭 {Describe(undo.History.Top)}");
            undo.History.Remove(undo.History.Top!.Id);
            // ショートカットの貼り付けには、覚えを渡さない
            verbResult = () => Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
            Finish(list.PasteAsync(link: true), "(17) ショートカットの貼り付け");
            Isolation.Check(verbs[^1].Verb == "pastelink" && verbs[^1].Memory is null, $"(17) pastelink に渡した覚え: {(verbs[^1].Memory is null ? "null" : "あり")} (期待 null)");
            undo.History.Remove(undo.History.Top!.Id);
            // 覚えが無いときは null
            moves.Forget();
            Paste("(17) 覚えなしのシェルの道");
            Isolation.Check(verbs[^1].Verb == "paste" && verbs[^1].Memory is null, $"(17) 覚えが無いときに渡した覚え: {(verbs[^1].Memory is null ? "null" : "あり")} (期待 null)");
            undo.History.Remove(undo.History.Top!.Id);
            undo.History.Remove(r17.Id);

            // ==== (18) 更新番号 0 (読めなかった) の求め: 覚えを作らず、空にする口も呼ばない (Codex 3a の Q11 の d。レビュー A2) ====
            seq = 0;
            var clears18 = clears.Count;
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(r.Sources[0], dst) }, 0, false, null));
            UsePlan(PasteRoute.OwnMove, Request("資料11.txt", "資料12.txt"));
            Paste("(18) 番号 0・一部だけ");
            var memory18 = moves.Memory;
            transfer = r => Task.FromResult(Moved(r, dst));
            UsePlan(PasteRoute.OwnMove, Request("資料13.txt"));
            Paste("(18) 番号 0・全部");
            Isolation.Check(memory18 is null && moves.Memory is null && clears.Count == clears18 && undo.History.Top is { Kind: UndoKind.Move, FirstName: "資料13.txt" },
                $"(18) 番号 0: 覚え {(memory18 is null ? "なし" : "あり")} (期待 なし)、空にする口 {clears.Count - clears18} 回 (期待 0)、記録 {Describe(undo.History.Top)}");

            // ==== (19) 読み直しが投げても、覚えは先に作ってある (レビュー B1) ====
            seq = 401;
            transfer = r => Task.FromResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(r.Sources[0], dst) }, 0, false, null));
            UsePlan(PasteRoute.OwnMove, Request("資料14.txt", "資料15.txt"));
            list.MoveRefreshOverride = _ => throw new InvalidOperationException("場面が作った読み直しの失敗");
            var t19 = list.PasteAsync(link: false);
            Finish(t19, "(19) 読み直しが投げる");
            list.MoveRefreshOverride = null;
            Isolation.Check(t19.IsFaulted && moves.Memory is { Sequence: 401 } && undo.History.Top is { Kind: UndoKind.Move, FirstName: "資料14.txt" } && !undo.History.InProgress,
                $"(19) 読み直しが投げた ({t19.Status}): 覚え {(moves.Memory is { } m19 ? "番号 " + m19.Sequence : "なし")} (期待 401)、記録 {Describe(undo.History.Top)}、席 {undo.History.InProgress}");
            moves.Forget();

            // ==== (20) 知らせの窓より先に、クリップボードを空にする口を呼ぶ (レビュー B2。状態バーを隠すと「別の名前で貼り付けました」が窓になる) ====
            seq = 402;
            transfer = r => Task.FromResult(Moved(r, dst, renamedTo: "資料16 - コピー.txt"));
            UsePlan(PasteRoute.OwnMove, Request("資料16.txt"));
            main.Settings.Features.StatusBar = false;
            var clears20 = clears.Count;
            var clearsAtNotice = -1;
            var n20 = stub.Notices.Count;
            stub.DuringNextNotify = _ => clearsAtNotice = clears.Count - clears20;
            Paste("(20) 別の名前・状態バーを隠す");
            stub.DuringNextNotify = null;
            main.Settings.Features.StatusBar = true;
            Isolation.Check(NewNotices(n20).Length == 1 && clearsAtNotice == 1 && clears.Count == clears20 + 1,
                $"(20) 知らせの窓を出した時点で、空にする口は {clearsAtNotice} 回 (期待 1)、全部で {clears.Count - clears20} 回");

            // ==== (21) 最後の直しの U1: 自前の移動が走っている間は、同じ更新番号の貼り付けを、どの入口でも始めない ====
            const string SameCutBusy = "同じ切り取りの貼り付けが、まだ終わっていません";
            seq = 500;
            var hold21 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold21.Task;
            var req21 = Request("資料21.txt");
            UsePlan(PasteRoute.OwnMove, req21);
            var r21 = Renamed();
            var t21 = list.PasteAsync(link: false);
            var started21 = Ui.WaitUntil(() => transfers.Count > 0 && ReferenceEquals(transfers[^1], req21), Wait);
            // 同じ更新番号の 2 つ目 (自前の道と、シェルの道): 道を決める口は呼ばれてよいが、転送も verb も呼ばない。席は 1 つ目の分だけ
            var tr21 = transfers.Count;
            var v21 = verbs.Count;
            transfer = r => Task.FromResult(Moved(r, dst));
            UsePlan(PasteRoute.OwnMove, Request("資料22.txt"));
            Mark();
            Paste("(21) 同じ切り取りの 2 つ目 (自前の道)");
            var status21a = Status();
            UsePlan(PasteRoute.Shell, null);
            Mark();
            Paste("(21) 同じ切り取りの 2 つ目 (シェルの道)");
            var status21b = Status();
            Isolation.Check(started21 && transfers.Count == tr21 && verbs.Count == v21 && status21a == SameCutBusy && status21b == SameCutBusy
                    && undo.History.InProgress && ReferenceEquals(undo.History.Top, r21) && moves.InFlight == 1,
                $"(21) 同じ更新番号の 2 つ目: 転送 {transfers.Count - tr21} 回・verb {verbs.Count - v21} 回 (期待 0)、状態バー「{status21a}」「{status21b}」、" +
                $"席は 1 つ目の分だけ (先頭 {Describe(undo.History.Top)})、走っている移動 {moves.InFlight}");
            // 右クリックの「貼り付け」も、同じ更新番号ならシェルに実行させない (印も入れない)
            var runs21 = shellRuns.Count;
            var count21 = undo.History.Count;
            Mark();
            ChooseInMenu("paste");
            Ui.WaitUntil(() => Status() == SameCutBusy, Wait);
            Isolation.Check(shellRuns.Count == runs21 && undo.History.Count == count21 && Status() == SameCutBusy,
                $"(21) 右クリックの「貼り付け」: シェルの実行 {shellRuns.Count - runs21} 回 (期待 0)、件数 {count21} → {undo.History.Count}、状態バー「{Status()}」");
            // 別の更新番号の貼り付けは断らない (1 つ目と関わりが無いので、待たずにシェルの道へ。0.3.2 Q01。場面 (28))
            seq = 501;
            var req21c = Request("資料23.txt");
            UsePlan(PasteRoute.OwnMove, req21c);
            Paste("(21) 別の切り取り");
            Isolation.Check(transfers.Count == tr21 && verbs.Count == v21 + 1,
                $"(21) 別の更新番号の貼り付けは断らずにシェルの道へ (転送 {transfers.Count - tr21} 回・verb {verbs.Count - v21} 回。期待 0・1)");
            hold21.SetResult(Moved(req21, dst));
            Finish(t21, "(21) 1 つ目を放す");
            // 終わったら外れる: 同じ更新番号の貼り付けが、また転送へ届く
            seq = 500;
            var req21d = Request("資料24.txt");
            UsePlan(PasteRoute.OwnMove, req21d);
            Paste("(21) 1 つ目のあと、同じ切り取り");
            Isolation.Check(moves.InFlight == 0 && ReferenceEquals(transfers[^1], req21d),
                $"(21) 1 つ目が終わったあと、同じ更新番号の貼り付けは転送へ届く ({ReferenceEquals(transfers[^1], req21d)})、走っている移動 {moves.InFlight}");
            // 転送が投げても外れる
            transfer = _ => Task.FromException<TransferResult>(new InvalidOperationException("場面が作った転送の失敗"));
            UsePlan(PasteRoute.OwnMove, Request("資料25.txt"));
            Paste("(21) 転送が投げる");
            transfer = r => Task.FromResult(Moved(r, dst));
            var req21e = Request("資料26.txt");
            UsePlan(PasteRoute.OwnMove, req21e);
            Paste("(21) 投げたあと、同じ切り取り");
            Isolation.Check(moves.InFlight == 0 && ReferenceEquals(transfers[^1], req21e),
                $"(21) 転送が投げたあとも、同じ更新番号の貼り付けは転送へ届く ({ReferenceEquals(transfers[^1], req21e)})");
            while (undo.History.Top is { } t21top && !ReferenceEquals(t21top, r21))
            {
                undo.History.Remove(t21top.Id);
            }
            undo.History.Remove(r21.Id);
            moves.Forget();

            // ==== (22) 最後の直しの U2: 全部移っても、クリップボードを空にできなければ覚えを残す。空にできたら消す ====
            seq = 510;
            transfer = r => Task.FromResult(Moved(r, dst));
            UsePlan(PasteRoute.OwnMove, Request("資料27.txt"));
            clearAnswer = false;
            Paste("(22) 空にできない");
            var kept22 = moves.Memory;
            clearAnswer = true;
            UsePlan(PasteRoute.OwnMove, Request("資料28.txt"));
            Paste("(22) 空にできる");
            Isolation.Check(kept22 is { Sequence: 510 } && moves.Memory is null,
                $"(22) 空にできなかった: 覚え {(kept22 is { } k22 ? "番号 " + k22.Sequence : "なし")} (期待 510)。空にできた: 覚え {(moves.Memory is null ? "なし" : "あり")} (期待 なし)");
            moves.Forget();

            // 履歴を、件数 n の時点まで戻す (この場面が足した記録・印を、新しい順に外す)
            void TrimTo(int n)
            {
                while (undo.History.Count > n && undo.History.Top is { } t)
                {
                    undo.History.Remove(t.Id);
                }
            }

            // ==== (23) Codex 5 Z1 (a): 道を決めている間に、同じ切り取りの 1 つ目の移動が終わって覚えができた → 2 つ目の決め方を捨てる ====
            // 自前の道にもシェルの道にも回さない。席を捨て、知らせ (状態バー)。覚えは 1 つ目の物のまま
            seq = 600;
            var count23 = undo.History.Count;
            var hold23 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold23.Task;
            var req23a = Request("資料31.txt", "資料32.txt");
            UsePlan(PasteRoute.OwnMove, req23a);
            var tr23 = transfers.Count;
            var v23 = verbs.Count;
            var t23a = list.PasteAsync(link: false);
            var started23 = Ui.WaitUntil(() => transfers.Count == tr23 + 1 && ReferenceEquals(transfers[^1], req23a), Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            var planHold23 = new TaskCompletionSource<PastePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
            plan = (_, _) => planHold23.Task;
            var p23 = plans.Count;
            var t23b = list.PasteAsync(link: false);
            var planning23 = Ui.WaitUntil(() => plans.Count == p23 + 1, Wait);
            // 1 つ目を終わらせる (一部だけ移った = 覚えができる)
            hold23.SetResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(req23a.Sources[0], dst) }, 0, false, null));
            Finish(t23a, "(23) 1 つ目を放す");
            var memory23 = moves.Memory;
            var req23b = Request("資料31.txt", "資料32.txt");
            Mark();
            planHold23.SetResult(new PastePlan(PasteRoute.OwnMove, Cut(req23b.Sources), req23b, CutMemoryVerdict.NoMemory));
            Finish(t23b, "(23) 2 つ目の道を放す");
            Isolation.Check(started23 && planning23 && transfers.Count == tr23 + 1 && verbs.Count == v23,
                $"(23) 2 つ目の道を決めている間に 1 つ目が終わった: 転送 {transfers.Count - tr23} 回 (期待 1 = 1 つ目だけ)、verb {verbs.Count - v23} 回 (期待 0)");
            Isolation.Check(memory23 is { Sequence: 600 } && ReferenceEquals(moves.Memory, memory23),
                $"(23) 覚えは 1 つ目の物のまま ({(moves.Memory is { } m23 ? "番号 " + m23.Sequence : "なし")}、同じ物 {ReferenceEquals(moves.Memory, memory23)})");
            Isolation.Check(Status() == PasteMoveService.PlanOverlappedNotice
                    && undo.History.Count == count23 + 1 && undo.History.Top is { Kind: UndoKind.Move, FirstName: "資料31.txt" } && !undo.History.InProgress,
                $"(23) 状態バー「{Status()}」、席は捨てた (件数 {count23} → {undo.History.Count}、先頭 {Describe(undo.History.Top)}、席 {undo.History.InProgress})");
            TrimTo(count23);
            moves.Forget();

            // ==== (24) Codex 5 Z1 (b): 道を決めている間に、別の切り取りの移動が終わって覚えが置き換わった → 進む。Expired で消すのは、道を決める時に見た覚えだけ ====
            var count24 = undo.History.Count;
            var m24old = new CutMemory(605, new[] { Path.Combine(src, "資料33.txt") }, new[] { new ItemId(1, 640, DateTimeOffset.UnixEpoch) });
            seq = 610;
            var hold24 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold24.Task;
            var req24a = Request("資料34.txt", "資料35.txt");
            UsePlan(PasteRoute.OwnMove, req24a);
            var tr24 = transfers.Count;
            var t24a = list.PasteAsync(link: false);
            var started24 = Ui.WaitUntil(() => transfers.Count == tr24 + 1 && ReferenceEquals(transfers[^1], req24a), Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            moves.Remember(m24old, fromHarness: true);
            seq = 615;
            var planHold24 = new TaskCompletionSource<PastePlan>(TaskCreationOptions.RunContinuationsAsynchronously);
            plan = (_, _) => planHold24.Task;
            var p24 = plans.Count;
            var t24b = list.PasteAsync(link: false);
            var planning24 = Ui.WaitUntil(() => plans.Count == p24 + 1, Wait);
            var seenAtPlan24 = plans.Count > p24 ? plans[^1].Memory : null;
            hold24.SetResult(new TransferResult(TransferOutcome.Done, new[] { ItemOf(req24a.Sources[0], dst) }, 0, false, null));
            Finish(t24a, "(24) 番号 610 の移動を放す");
            var m24new = moves.Memory;
            var v24 = verbs.Count;
            var n24 = stub.Notices.Count;
            planHold24.SetResult(new PastePlan(PasteRoute.Shell, Cut(new[] { Path.Combine(src, "資料36.txt") }), null, CutMemoryVerdict.Expired));
            Finish(t24b, "(24) 番号 615 の道を放す");
            Isolation.Check(started24 && planning24 && ReferenceEquals(seenAtPlan24, m24old) && m24new is { Sequence: 610 },
                $"(24) 前提: 道を決める口は古い覚え (番号 605) を受けた ({ReferenceEquals(seenAtPlan24, m24old)})、その間に番号 610 の覚えができた ({(m24new is { } a24 ? "番号 " + a24.Sequence : "なし")})");
            Isolation.Check(ReferenceEquals(moves.Memory, m24new) && verbs.Count == v24 + 1 && verbs[^1].Verb == "paste" && ReferenceEquals(verbs[^1].Memory, m24new)
                    && NewNotices(n24).Length == 0,
                $"(24) 番号 615 は書かれていないので進んだ: verb {verbs.Count - v24} 回 (期待 1)、覚えは新しい物のまま ({(moves.Memory is { } b24 ? "番号 " + b24.Sequence : "なし")}、期待 610)、" +
                $"verb に渡した覚え {(verbs.Count > v24 && verbs[^1].Memory is { } c24 ? "番号 " + c24.Sequence : "なし")}、知らせ {NewNotices(n24).Length} 件");
            TrimTo(count24);
            moves.Forget();

            // ==== (25) Codex 5 Z3: 覚えが在るときに、道を決める口が (取り消し以外の) 例外で終わった → シェルの verb へ回さずに止める ====
            seq = 620;
            var m25 = new CutMemory(620, new[] { Path.Combine(src, "資料37.txt") }, new[] { new ItemId(1, 650, DateTimeOffset.UnixEpoch) });
            moves.Remember(m25, fromHarness: true);
            plan = (_, _) => Task.FromException<PastePlan>(new InvalidOperationException("場面が作った、道を決める口の失敗"));
            var r25 = Renamed();
            var v25 = verbs.Count;
            var n25 = stub.Notices.Count;
            Paste("(25) 覚えが在って、道を決める口が投げた");
            var notices25 = NewNotices(n25);
            Isolation.Check(verbs.Count == v25 && notices25.SequenceEqual(new[] { CutMemoryCheck.StopNotice }) && ReferenceEquals(undo.History.Top, r25) && !undo.History.InProgress,
                $"(25) verb {verbs.Count - v25} 回 (期待 0)、知らせ「{string.Join("」「", notices25)}」、席は捨てた (先頭 {Describe(undo.History.Top)}、席 {undo.History.InProgress})");
            while (undo.History.Top is { } t25 && !ReferenceEquals(t25, r25))
            {
                undo.History.Remove(t25.Id);
            }
            // 見張り: 覚えが無いときは、今までどおりシェルの道 (印を入れて verb)
            moves.Forget();
            var n25b = stub.Notices.Count;
            var v25b = verbs.Count;
            Paste("(25) 覚えが無くて、道を決める口が投げた");
            Isolation.Check(verbs.Count == v25b + 1 && verbs[^1].Verb == "paste" && verbs[^1].Memory is null && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste }
                    && NewNotices(n25b).Length == 0,
                $"(25) 覚えが無い: verb {verbs.Count - v25b} 回 (期待 1)、先頭 {Describe(undo.History.Top)}、知らせ {NewNotices(n25b).Length} 件");
            while (undo.History.Top is { } t25b && !ReferenceEquals(t25b, r25))
            {
                undo.History.Remove(t25b.Id);
            }
            undo.History.Remove(r25.Id);

            // ==== (26) Codex 5 Z4: 右クリックの「貼り付け」で、覚えの確かめの間に更新番号が変わった → シェルに実行させない (印も入れない) ====
            // 覚えたパスの読みは「通す」になる作り ((8f) と同じ: 移り終わった d は無く、e は同じ番号)。番号の差し替えは、1 回目と 2 回目で違う番号を返す
            seq = 630;
            moves.Remember(new CutMemory(630, new[] { d, e }, new[] { IdOf(e), IdOf(e) }), fromHarness: true);
            var reads26 = 0;
            moves.SequenceOverride = () => ++reads26 == 1 ? 630u : 631u;
            var runs26 = shellRuns.Count;
            var n26 = stub.Notices.Count;
            var count26 = undo.History.Count;
            ChooseInMenu("paste");
            Ui.WaitUntil(() => stub.Notices.Count > n26, Wait);
            moves.SequenceOverride = () => seq;
            var notices26 = NewNotices(n26);
            Isolation.Check(shellRuns.Count == runs26 && notices26.SequenceEqual(new[] { FileListViewModel.PasteClipboardChangedNotice }) && undo.History.Count == count26 && reads26 == 2,
                $"(26) 確かめの間に番号が変わった: シェルの実行 {shellRuns.Count - runs26} 回 (期待 0)、知らせ「{string.Join("」「", notices26)}」、件数 {count26} → {undo.History.Count}、番号の読み {reads26} 回 (期待 2)");
            TrimTo(count26);
            moves.Forget();

            // ==== (27) 0.3.1 P03: 1 つ目の自前の移動が走っている間に、同じ項目を切り取り直した (更新番号が違う) 貼り付けも始めない ====
            // 切り取り直したクリップボードのパスは、1 つ目の元のパスの 1 つを、大文字と小文字を変え、末尾に「\」を付けた綴り
            seq = 700;
            var count27 = undo.History.Count;
            var hold27 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold27.Task;
            var req27 = Request("資料41.txt", "資料42.txt");
            UsePlan(PasteRoute.OwnMove, req27);
            var tr27 = transfers.Count;
            var t27 = list.PasteAsync(link: false);
            var started27 = Ui.WaitUntil(() => transfers.Count == tr27 + 1 && ReferenceEquals(transfers[^1], req27), Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            var recut27 = req27.Sources[0].ToUpperInvariant() + @"\";
            var other27 = Path.Combine(src, "資料43.txt");
            var ids27 = new[] { new ItemId(1, 720, DateTimeOffset.UnixEpoch), new ItemId(1, 721, DateTimeOffset.UnixEpoch) };
            seq = 701;
            var v27 = verbs.Count;
            UsePlan(PasteRoute.OwnMove, RequestFor(new[] { recut27, other27 }, ids27));
            Mark();
            Paste("(27) 切り取り直した 2 つ目 (自前の道)");
            var status27a = Status();
            UsePlan(PasteRoute.Shell, null, new[] { recut27 });
            Mark();
            Paste("(27) 切り取り直した 2 つ目 (シェルの道)");
            var status27b = Status();
            Isolation.Check(started27 && transfers.Count == tr27 + 1 && verbs.Count == v27 && status27a == SameCutBusy && status27b == SameCutBusy
                    && undo.History.InProgress && undo.History.Count == count27 && moves.InFlight == 1,
                $"(27) 切り取り直した (番号 701、綴り違いの同じパス) 2 つ目: 転送 {transfers.Count - tr27 - 1} 回・verb {verbs.Count - v27} 回 (期待 0)、状態バー「{status27a}」「{status27b}」、" +
                $"履歴の件数 {count27} → {undo.History.Count}、席 {undo.History.InProgress}、走っている移動 {moves.InFlight}");
            // 見張り (a): コピー (効果がコピー) の貼り付けは断らずにシェルの口へ
            seq = 702;
            plan = (_, _) => Task.FromResult(new PastePlan(PasteRoute.Shell, new ClipboardFiles(new[] { recut27 }, true, 1, seq), null, CutMemoryVerdict.NoMemory));
            var v27a = verbs.Count;
            Mark();
            Paste("(27) 同じパスのコピー");
            Isolation.Check(verbs.Count == v27a + 1 && verbs[^1].Verb == "paste" && Status() != SameCutBusy,
                $"(27) 見張り (a): 同じパスのコピーはシェルの口へ ({verbs.Count - v27a} 回)、状態バー「{Status()}」");
            // 見張り (b): 切り取りでも、パスが重ならなければ断らない (1 つ目と関わりも無いので、待たずにシェルの道へ。0.3.2 Q01)
            seq = 703;
            var req27b = Request("資料44.txt");
            UsePlan(PasteRoute.OwnMove, req27b);
            var tr27b = transfers.Count;
            var v27b = verbs.Count;
            Mark();
            Paste("(27) 重ならない切り取り");
            Isolation.Check(transfers.Count == tr27b && verbs.Count == v27b + 1 && Status() != SameCutBusy,
                $"(27) 見張り (b): パスの重ならない切り取りは断らずにシェルの道へ (転送 {transfers.Count - tr27b} 回・verb {verbs.Count - v27b} 回。期待 0・1)、状態バー「{Status()}」");
            // 見張り (d): 道を決める口がクリップボードを読めなかった (null) ときは、パスでは見ない (更新番号だけ。番号は 704 で 1 つ目と違う)
            seq = 704;
            list.ClipboardSequenceOverride = () => seq;
            plan = (_, _) => Task.FromResult(new PastePlan(PasteRoute.Shell, null, null, CutMemoryVerdict.NoMemory));
            var v27d = verbs.Count;
            Mark();
            Paste("(27) クリップボードを読めなかった");
            list.ClipboardSequenceOverride = null;
            Isolation.Check(verbs.Count == v27d + 1 && Status() != SameCutBusy,
                $"(27) 見張り (d): 読めなかったクリップボードはパスで断らない (verb {verbs.Count - v27d} 回)、状態バー「{Status()}」");
            hold27.SetResult(Moved(req27, dst));
            Finish(t27, "(27) 1 つ目を放す");
            // 見張り (c): 1 つ目が終わったあとは、同じパスの切り取りが進む (外し忘れが無い)。走っている移動が 0 だと判定そのものを通らないので、
            // パスの重ならない別の移動 (番号 705) を止めておいてから貼り付ける
            seq = 705;
            var hold27c = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold27c.Task;
            var req27other = Request("資料45.txt");
            UsePlan(PasteRoute.OwnMove, req27other);
            var t27other = list.PasteAsync(link: false);
            var started27c = Ui.WaitUntil(() => ReferenceEquals(transfers[^1], req27other) && moves.InFlight == 1, Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            seq = 706;
            var req27c = RequestFor(new[] { recut27, other27 }, ids27);
            UsePlan(PasteRoute.OwnMove, req27c);
            var tr27c = transfers.Count;
            var v27c = verbs.Count;
            Mark();
            Paste("(27) 1 つ目のあと、切り取り直した物");
            // 別の移動 (資料45) とは関わりが無いので、断られずにシェルの道へ進む (0.3.2 Q01)
            var reached27c = transfers.Count == tr27c && verbs.Count == v27c + 1 && Status() != SameCutBusy;
            hold27c.SetResult(Moved(req27other, dst));
            Finish(t27other, "(27) 別の移動を放す");
            Isolation.Check(started27c && reached27c && moves.InFlight == 0,
                $"(27) 見張り (c): 1 つ目が終わったあと、(別の移動が走っていても) 同じパスの切り取りは断らない (シェルの道へ {reached27c})、走っている移動 {moves.InFlight}");
            TrimTo(count27);
            moves.Forget();

            // ==== (28) 0.3.2 Q01: 1 つ目の自前の移動が走っている間の、関わりの無い別の切り取りの貼り付けは、待たせずにシェルの道へ (並べて走らせる) ====
            // 1 つ目は、ファイル「資料51.txt」とフォルダー「束52」(ディスクには作らない。転送は差し替え) を、元 → 先 へ移している
            seq = 800;
            var count28 = undo.History.Count;
            var hold28 = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold28.Task;
            var req28 = Request("資料51.txt", "束52");
            UsePlan(PasteRoute.OwnMove, req28);
            var tr28 = transfers.Count;
            var t28 = list.PasteAsync(link: false);
            var started28 = Ui.WaitUntil(() => transfers.Count == tr28 + 1 && ReferenceEquals(transfers[^1], req28) && moves.InFlight == 1, Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            var ids28 = new[] { new ItemId(1, 820, DateTimeOffset.UnixEpoch) };
            // RED: 別の更新番号の、関わりの無い切り取り (別のフォルダーの物を、1 つ目と同じ貼り付け先へ)。道を決める口は、自前の移動の結論と求めを返す
            seq = 801;
            var req28a = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28a);
            var tr28a = transfers.Count;
            var v28a = verbs.Count;
            var n28a = stub.Notices.Count;
            Mark();
            Paste("(28) 関わりの無い別の切り取り");
            var status28a = Status();
            Isolation.Check(started28 && transfers.Count == tr28a && verbs.Count == v28a + 1 && verbs[^1] is { Verb: "paste", Top: MarkerReason.ShellPaste }
                    && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste } && undo.History.InProgress
                    && NewNotices(n28a).Length == 0 && status28a != SameCutBusy && status28a != FileListViewModel.PasteWaitingStatus && moves.InFlight == 1,
                $"(28) 関わりの無い別の切り取り: 転送 {transfers.Count - tr28a} 回 (期待 0)、verb {verbs.Count - v28a} 回 (期待 1)、先頭 {Describe(undo.History.Top)}、" +
                $"1 つ目の席 {undo.History.InProgress}、知らせ {NewNotices(n28a).Length} 件、状態バー「{status28a}」、走っている移動 {moves.InFlight}");
            // 見張り (a): 貼り付ける元が、1 つ目の元のフォルダー「束52」の中の物 → 今までどおり転送の後ろで待つ
            seq = 802;
            var req28b = RequestFor(new[] { Path.Combine(src, "束52", "報告書.txt") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28b);
            var v28b = verbs.Count;
            Mark();
            Paste("(28) 1 つ目の元のフォルダーの中の物");
            var status28b = Status();
            Isolation.Check(ReferenceEquals(transfers[^1], req28b) && verbs.Count == v28b && status28b == FileListViewModel.PasteWaitingStatus,
                $"(28) 見張り (a): 元が 1 つ目の元のフォルダーの中 → 転送へ ({ReferenceEquals(transfers[^1], req28b)})、verb {verbs.Count - v28b} 回 (期待 0)、状態バー「{status28b}」");
            // 見張り (b): 貼り付け先が、1 つ目の元のフォルダー「束52」の中 → 同じ
            seq = 803;
            var req28c = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28) with { Destination = Path.Combine(src, "束52", "古い") };
            UsePlan(PasteRoute.OwnMove, req28c);
            var v28c = verbs.Count;
            Mark();
            Paste("(28) 貼り付け先が 1 つ目の元のフォルダーの中");
            var status28c = Status();
            Isolation.Check(ReferenceEquals(transfers[^1], req28c) && verbs.Count == v28c && status28c == FileListViewModel.PasteWaitingStatus,
                $"(28) 見張り (b): 貼り付け先が 1 つ目の元のフォルダーの中 → 転送へ ({ReferenceEquals(transfers[^1], req28c)})、verb {verbs.Count - v28c} 回 (期待 0)、状態バー「{status28c}」");
            // 見張り (f): 1 つ目と同じ貼り付け先へ、1 つ目の元と同じ名前の物 (別のフォルダーから) → 転送へ (再レビュー M3)
            seq = 807;
            var req28f = RequestFor(new[] { Path.Combine(dir, "別", "資料51.txt") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28f);
            var v28f = verbs.Count;
            Paste("(28) 同じ貼り付け先へ、同じ名前の物");
            Isolation.Check(ReferenceEquals(transfers[^1], req28f) && verbs.Count == v28f,
                $"(28) 見張り (f): 同じ貼り付け先へ同じ名前の物 → 転送へ ({ReferenceEquals(transfers[^1], req28f)})、verb {verbs.Count - v28f} 回 (期待 0)");
            // 見張り (g): 綴りは関わりが無いが、貼り付け先の先祖の番号が、1 つ目の元「束52」の番号と同じ (ジャンクション越し) → 転送へ (再レビュー M1)
            seq = 808;
            var req28g = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28)
                with { Destination = Path.Combine(dir, "近道", "深い"), DestinationAncestorIds = new[] { req28.SourceIds[1], new ItemId(1, 902, DateTimeOffset.UnixEpoch) } };
            UsePlan(PasteRoute.OwnMove, req28g);
            var v28g = verbs.Count;
            Paste("(28) 番号だけが当たる形");
            Isolation.Check(ReferenceEquals(transfers[^1], req28g) && verbs.Count == v28g,
                $"(28) 見張り (g): 貼り付け先の先祖の番号が 1 つ目の元と同じ → 転送へ ({ReferenceEquals(transfers[^1], req28g)})、verb {verbs.Count - v28g} 回 (期待 0)");
            // RED (i) (0.3.3。Codex 6 の指摘 3): 貼り付ける元が、保存した Web ページ「報告.html」(シェルの verb は、つながったフォルダーも動かす) → 並べずに転送へ
            seq = 830;
            var req28i = RequestFor(new[] { Path.Combine(dir, "別", "報告.html") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28i);
            var v28i = verbs.Count;
            Mark();
            Paste("(28) (i) つながった項目を持ちうる元");
            var status28i = Status();
            Isolation.Check(ReferenceEquals(transfers[^1], req28i) && verbs.Count == v28i && status28i == FileListViewModel.PasteWaitingStatus,
                $"(28) (i) 元が「報告.html」→ 転送へ ({ReferenceEquals(transfers[^1], req28i)})、verb {verbs.Count - v28i} 回 (期待 0)、状態バー「{status28i}」");
            // RED (j) (0.3.3。Codex 6 の指摘 1): 貼り付け先が、1 つ目の元と同じボリューム (1) の番号で、根の綴りが違う (別のドライブの文字。ディスクには触れない) → 転送へ
            seq = 831;
            var otherRoot28 = char.ToUpperInvariant(dir[0]) == 'Q' ? @"R:\" : @"Q:\";
            var req28j = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28)
                with { Destination = otherRoot28 + "受付箱", DestinationId = new ItemId(1, 903, DateTimeOffset.UnixEpoch) };
            UsePlan(PasteRoute.OwnMove, req28j);
            var v28j = verbs.Count;
            Mark();
            Paste("(28) (j) 同じボリュームの、別の根の貼り付け先");
            var status28j = Status();
            Isolation.Check(ReferenceEquals(transfers[^1], req28j) && verbs.Count == v28j && status28j == FileListViewModel.PasteWaitingStatus,
                $"(28) (j) 貼り付け先が同じボリュームの別の根 ({otherRoot28}) → 転送へ ({ReferenceEquals(transfers[^1], req28j)})、verb {verbs.Count - v28j} 回 (期待 0)、状態バー「{status28j}」");
            hold28.SetResult(Moved(req28, dst));
            Finish(t28, "(28) 1 つ目を放す");
            // 見張り (c): 自前の移動が 1 つも走っていない → 関わりの無い形でも、今までどおり転送へ
            seq = 804;
            var req28d = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28d);
            var v28d = verbs.Count;
            var idle28 = moves.InFlight == 0;
            Paste("(28) 走っている移動が無い");
            Isolation.Check(idle28 && ReferenceEquals(transfers[^1], req28d) && verbs.Count == v28d,
                $"(28) 見張り (c): 走っている移動が無い ({idle28}) → 転送へ ({ReferenceEquals(transfers[^1], req28d)})、verb {verbs.Count - v28d} 回 (期待 0)");
            // 見張り (c) の続き: 1 つ目の帳簿 (元と貼り付け先) が外れている。関わりの無い別の移動を止めておき、1 つ目とだけ関わる形 (束52 の中の物) を貼り付けると、シェルの道へ
            seq = 805;
            var hold28e = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold28e.Task;
            var req28other = Request("資料53.txt");
            UsePlan(PasteRoute.OwnMove, req28other);
            var t28other = list.PasteAsync(link: false);
            var started28e = Ui.WaitUntil(() => ReferenceEquals(transfers[^1], req28other) && moves.InFlight == 1, Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            seq = 806;
            var req28e = RequestFor(new[] { Path.Combine(src, "束52", "報告書.txt") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28e);
            var tr28e = transfers.Count;
            var v28e = verbs.Count;
            Paste("(28) 1 つ目のあと、1 つ目とだけ関わる形");
            var reached28e = transfers.Count == tr28e && verbs.Count == v28e + 1;
            hold28e.SetResult(Moved(req28other, dst));
            Finish(t28other, "(28) 別の移動を放す");
            Isolation.Check(started28e && reached28e && moves.InFlight == 0,
                $"(28) 見張り (c): 1 つ目の帳簿は外れた: 転送 {transfers.Count - tr28e} 回 (期待 0)、verb {verbs.Count - v28e} 回 (期待 1)、走っている移動 {moves.InFlight}");
            TrimTo(count28);

            // 見張り (e): 戻す操作が走っていて、その後ろに自前の移動が 1 つ積まれている → 関わりの無い切り取りも、今までどおり転送へ (再レビュー I1)
            var r28undo = Renamed();
            var holdUndo28 = new TaskCompletionSource<UndoExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
            var executeWas = undo.ExecuteOverride;
            undo.ExecuteOverride = (record, _) =>
            {
                calls.Add(record);
                return holdUndo28.Task;
            };
            var c28undo = calls.Count;
            Press();
            var undoing28 = Ui.WaitUntil(() => calls.Count == c28undo + 1 && undo.Running, Wait) && ReferenceEquals(calls[^1], r28undo);
            seq = 810;
            var hold28q = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold28q.Task;
            var req28q = Request("資料54.txt");
            UsePlan(PasteRoute.OwnMove, req28q);
            var t28q = list.PasteAsync(link: false);
            var queued28 = Ui.WaitUntil(() => ReferenceEquals(transfers[^1], req28q) && moves.InFlight == 1, Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            seq = 811;
            var req28u = RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28);
            UsePlan(PasteRoute.OwnMove, req28u);
            var v28u = verbs.Count;
            var running28u = undo.Running;
            Paste("(28) 戻す操作が走っている間の、関わりの無い切り取り");
            var reached28u = ReferenceEquals(transfers[^1], req28u) && verbs.Count == v28u;
            hold28q.SetResult(Moved(req28q, dst));
            Finish(t28q, "(28) 戻す操作の後ろの移動を放す");
            holdUndo28.SetResult(Proceeded());
            Ui.WaitUntil(() => !undo.Running, Wait);
            Ui.WaitFor(100);
            undo.ExecuteOverride = executeWas;
            Isolation.Check(undoing28 && queued28 && running28u && reached28u && moves.InFlight == 0 && !undo.Running,
                $"(28) 見張り (e): 戻す操作が走っている ({undoing28}・{running28u}) + 移動が 1 つ積まれている ({queued28}) → 転送へ ({ReferenceEquals(transfers[^1], req28u)})、" +
                $"verb {verbs.Count - v28u} 回 (期待 0)、走っている移動 {moves.InFlight}");
            TrimTo(count28);

            // 見張り (h): シェルへ回した貼り付けのあと、1 つ目を終わらせてからの Ctrl+Z の順: 1 回目は印「貼り付け」が外れて知らせ、2 回目は 1 つ目の移動の記録を戻す
            seq = 820;
            var hold28h = new TaskCompletionSource<TransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            transfer = _ => hold28h.Task;
            var req28h = Request("資料55.txt");
            UsePlan(PasteRoute.OwnMove, req28h);
            var t28h = list.PasteAsync(link: false);
            var started28h = Ui.WaitUntil(() => ReferenceEquals(transfers[^1], req28h) && moves.InFlight == 1, Wait);
            transfer = r => Task.FromResult(Moved(r, dst));
            seq = 821;
            UsePlan(PasteRoute.OwnMove, RequestFor(new[] { Path.Combine(dir, "別", "見積.xlsx") }, ids28));
            var v28h = verbs.Count;
            Paste("(28) (h) 関わりの無い切り取り");
            var shell28h = verbs.Count == v28h + 1;
            hold28h.SetResult(Moved(req28h, dst));
            Finish(t28h, "(28) (h) 1 つ目を放す");
            var marker28h = undo.History.Top;
            var n28h = stub.Notices.Count;
            var c28h = calls.Count;
            Press();
            Ui.WaitUntil(() => stub.Notices.Count > n28h || calls.Count > c28h, Wait);
            Ui.WaitFor(100);
            var notices28h = NewNotices(n28h);
            var calls28hFirst = calls.Count - c28h;
            var move28h = undo.History.Top;
            Press();
            Ui.WaitUntil(() => calls.Count > c28h && !undo.Running, Wait);
            Ui.WaitFor(100);
            Isolation.Check(started28h && shell28h && marker28h is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste }
                    && calls28hFirst == 0 && notices28h.SequenceEqual(new[] { "直前の操作 (貼り付け) は元に戻せません" })
                    && move28h is { Kind: UndoKind.Move, FirstName: "資料55.txt" } && calls.Count == c28h + 1 && ReferenceEquals(calls[^1], move28h),
                $"(28) 見張り (h): 先頭 {Describe(marker28h)}、1 回目の Ctrl+Z: 戻す操作 {calls28hFirst} 回 (期待 0)・知らせ「{string.Join("」「", notices28h)}」、" +
                $"そのあとの先頭 {Describe(move28h)}、2 回目: 戻す操作 {calls.Count - c28h} 回 (期待 1)、渡した記録 {(calls.Count > c28h ? Describe(calls[^1]) : "なし")}");
            TrimTo(count28);
            moves.Forget();

            Isolation.CheckOffScreen(window, "貼り付け (移動) の後");
            context.Shoot(window);

            // 名前の変更の記録を入れたあとの印を見る: 先頭が印 (expect) で、Ctrl+Z が名前を戻さず知らせを 1 回出し、名前の変更の記録が残る
            void Blocked(string label, UndoRecord? top, UndoRecord rec, MarkerReason expect)
            {
                var n0 = stub.Notices.Count;
                var c0 = calls.Count;
                Press();
                Ui.WaitUntil(() => stub.Notices.Count > n0 || calls.Count > c0, Wait);
                Ui.WaitFor(100);
                var n = NewNotices(n0);
                var want = top is { Kind: UndoKind.Marker } ? UndoText.MarkerNotice(top) : "(印ではない)";
                Isolation.Check(top is { Kind: UndoKind.Marker } && top.Marker == expect && calls.Count == c0 && n.Length == 1 && n[0] == want
                        && ReferenceEquals(undo.History.Top, rec) && !undo.History.InProgress,
                    $"({label}) 先頭は印 {expect} ({Describe(top)})、Ctrl+Z は名前を戻さない (戻す操作 {calls.Count - c0} 回)、知らせ「{string.Join("」「", n)}」、" +
                    $"名前の変更の記録が残る (先頭 {Describe(undo.History.Top)})");
                undo.History.Remove(rec.Id);
            }
        }
        finally
        {
            list.PlanOverride = null;
            list.TransferOverride = null;
            list.ClearClipboardOverride = null;
            list.MoveRefreshOverride = null;
            stub.DuringNextNotify = null;
            list.FolderVerbOverride = null;
            list.DelayOverride = null;
            list.IsWatchingOverride = null;
            list.ClipboardSequenceOverride = null;
            moves.SequenceOverride = null;
            moves.Forget();
            fileList.MenuCheckOverride = null;
            fileList.ShellMenuOverride = null;
            main.Settings.Features.StatusBar = statusBarWas;
            undo.ExecuteOverride = null;
            services.UseFileOpsForHarness(null);
            foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
            {
                list.CancelRename(item);
            }
            main.Service.Navigate(tab.Model, home);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        }
    }

    private static readonly UndoStamp Stamp = new(new ItemId(1, 1, DateTimeOffset.UnixEpoch), false, 16, DateTimeOffset.UnixEpoch, null, null);

    private static readonly ItemId Parent = new(1, 2, DateTimeOffset.UnixEpoch);

    /// <summary>移した物の記録の値 (控えは作り物。戻す操作は差し替えなので読まれない)。</summary>
    private static UndoItem ItemOf(string source, string destination, string? name = null) =>
        new(source, Path.Combine(destination, name ?? Path.GetFileName(source)), Stamp, Parent);

    /// <summary>全部が移った結果 (別の名前でできた物があれば、最初の 1 つをその名前にする)。</summary>
    private static TransferResult Moved(TransferRequest request, string destination, string? renamedTo = null, int renamedCount = 0) =>
        new(TransferOutcome.Done,
            request.Sources.Select((s, i) => ItemOf(s, destination, i == 0 ? renamedTo : null)).ToArray(),
            0, true, renamedTo)
        { RenamedCount = renamedTo is null ? 0 : Math.Max(1, renamedCount) };

    /// <summary>今回の作業フォルダーの中に 16 バイトのファイルを作る (在れば作り直す = 番号の違う物にする)。</summary>
    private static string MakeFile(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        File.WriteAllBytes(path, new byte[16]);
        return path;
    }

    /// <summary>本物の読み (再解析点をたどらない) で、物の番号を読む。</summary>
    private static ItemId IdOf(string path) =>
        UndoStat.Read(path).Id ?? throw new InvalidOperationException("場面のファイルの番号を読めませんでした");

    /// <summary>実行して 1 つ戻した、の結果 (行き先なし)。</summary>
    private static UndoExecution Proceeded() =>
        new(new UndoDecision(UndoOutcome.Proceed, new[] { 0 }, new[] { UndoVerdict.Go }),
            new UndoReport(1, null, 0, new Dictionary<UndoVerdict, int>(), 0, 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(), null, 0));

    private static string Describe(UndoRecord? r) => r is null ? "なし" : $"{r.Kind}{(r.Marker is { } m ? "/" + m : "")} 「{r.FirstName}」 {r.Items.Count} 項目";
}
