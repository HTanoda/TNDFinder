using System.Windows;
using System.Windows.Controls;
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
/// undo (0.3.0 Task 9): 「元に戻す」の履歴のサービスと、記録を入れる入口 (一覧の名前の変更・Ctrl+Shift+N・「+」の小窓・ツリーの「新しいフォルダー…」・削除) と、Ctrl+Z。
/// 自分の窓 (<see cref="SceneContext.OpenSession"/>。履歴は窓ごとのサービスに 1 つなので、ほかの場面が残した印が混ざらない) を開き、製品と同じ
/// <see cref="KeyBindingService"/> をつなぐ (一覧のフォーカスの依頼は差し込み口で控える)。キーは <see cref="KeyBindingService.HandleKey"/> を、フォーカスの持ち主の要素を
/// 渡して直接呼ぶ (本物のフォーカス・合成入力は使わない)。
/// <para>
/// シェルに渡さない: 名前の変更・新規作成・削除は <see cref="ShellFileOps"/> の差し替え (何も変えない) と、結果に架空の記録の値を付ける <see cref="ShellFileOps.UndoForHarness"/>。
/// 戻す操作は <see cref="UndoService.ExecuteOverride"/> (呼ばれた回数と引数を控え、場面が決めた結果を返す)。貼り付け (Ctrl+V) は場面の登録簿の数えるだけの命令
/// (クリップボードに触れない)。対象のファイルはハーネスの今回の作業フォルダーの中に作る。
/// </para>
/// <para>
/// Task 10 ((14)〜(26)): 何もない所のメニューの先頭の行 (<see cref="FileListView.BackgroundPrepend"/> の並びを読む。メニューは開かない)、代わりのメニューへ渡す並び
/// (<see cref="FileListView.FallbackMenuOverride"/>)、知らせの出し方 (状態バーを隠す設定で、窓へ回る。窓は <see cref="HarnessDialogs"/> が数えるだけ)、
/// <see cref="UndoService"/> の直し 4 つ。
/// </para>
/// <para>
/// Task 11 ((27)〜(38)): 戻せない操作の印。どれも先に名前の変更の記録を入れてから操作し、Ctrl+Z が名前を戻さずに知らせを 1 回出す (または、印の入らない操作では名前を戻す) ことを見る。
/// シェルには渡さない: 貼り付けは <see cref="FileListViewModel.FolderVerbOverride"/>、プロパティは <see cref="FileListViewModel.ShowPropertiesOverride"/>、右クリックのメニューの項目は
/// <see cref="FileListView.ShellMenuOverride"/> の中で <c>ChooseShellItemForHarness</c> (シェルの実行は数えるだけ)、ドラッグは <see cref="FileListView.DragDropOverride"/>、
/// ドロップは <see cref="UndoService.ShellDropping"/> (窓につなぐ時にドロップ先の <c>Dropping</c> へ渡す物) を直接呼ぶ。
/// </para>
/// </summary>
internal sealed class UndoScene : IScene
{
    private const string Draft = "報告書_下書き.txt";
    private const string Report = "報告書.txt";
    private const string Estimate = "見積.xlsx";
    private const string Memo = "メモ.txt";
    private const int Wait = 5_000;

    public string Name => "undo";

    public void Run(SceneContext context)
    {
        using var session = context.OpenSession(customTitleBar: true);
        if (session is null)
        {
            return;
        }
        var main = session.Main;
        var services = main.Services;
        if (!Isolation.Check(services is { FileOps: null, Undo: null }, "元に戻す: 窓につないだ FileOps と ShellUndo は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var undo = services!.UndoService;
        if (!Isolation.Check(undo.History.Top is null && !undo.History.InProgress && undo.ExecuteOverride is null,
                "元に戻す: 窓を開いた時点で履歴は空、席も無い、戻す操作の差し替えはまだ無い"))
        {
            return;
        }
        var work = Path.GetDirectoryName(context.Fixture.Root)!;
        var dir = Path.Combine(work, "undo-" + context.Theme + (context.HighContrast ? "-hc" : ""));
        Directory.CreateDirectory(dir);
        foreach (var n in new[] { Draft, Estimate, "メモ_下書き.txt" })
        {
            var p = Path.Combine(dir, n);
            if (!File.Exists(p))
            {
                File.WriteAllBytes(p, new byte[16]);
            }
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(dir, Draft), out var where),
                $"元に戻す: 対象はハーネスの今回の作業フォルダーの中 ({where})"))
        {
            return;
        }

        var window = session.Window;
        var listRequests = new List<string>();
        foreach (var v in PaneViews(window))
        {
            ListOf(v).FocusRequestOverride = (kind, _) => listRequests.Add(kind);
            ListOf(v).FocusRenameBoxOverride = _ => listRequests.Add("rename-box");
        }

        // シェルの差し替え: 何も変えない。結果に付ける記録の値は、場面が決める (止めておけば、操作がまだ終わっていない)
        using var worker = new ShellStaWorker();
        var renameFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var deleted = new List<string>();
        Func<string, IReadOnlyList<string>, Task<IReadOnlyList<UndoItem>>>? attach = null;
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, newName) =>
            {
                var to = Path.Combine(Path.GetDirectoryName(path)!, newName);
                renameFrom[to] = path;
                return to;
            },
            CreateOverrideForHarness = (parent, name, _) => new ShellOpResult(ShellOpOutcome.Done, Path.Combine(parent, name)),
            DeleteOverrideForHarness = (paths, _) => deleted.AddRange(paths),
        };
        ops.UndoForHarness = (what, paths) => attach?.Invoke(what, paths) ?? Task.FromResult(ItemsFor(what, paths, renameFrom));
        services.UseFileOpsForHarness(ops);

        // 戻す操作の差し替え: 呼ばれた記録と「前回確かめられなかった」を控え、場面が決めた結果を返す (主張は外で)
        var calls = new List<(UndoRecord Record, bool LastTime)>();
        Func<UndoRecord, Task<UndoExecution>> execute = r => Task.FromResult(Proceeded());
        undo.ExecuteOverride = (record, lastTime) =>
        {
            calls.Add((record, lastTime));
            return execute(record);
        };

        // 製品と同じ「元に戻す」の登録。貼り付けは数えるだけ (クリップボードに触れない)
        var registry = new CommandRegistry();
        TndFinder.App.App.RegisterEditCommands(registry);
        var pasteRuns = 0;
        registry.Register(CommandIds.ListPaste, _ => pasteRuns++);
        var keys = new KeyBindingService(Keymap.Default, registry);
        keys.Attach(window, main);

        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var list = tab.List!;
        var home = tab.Model.IntendedPath!;
        var fileList = ListOf(ViewOf(window, pane)!);
        var listElement = fileList.ListControl;
        var selects = new List<string>();
        void OnApplied(object? sender, ItemsAppliedEventArgs e)
        {
            if (e.Select is { } s)
            {
                selects.Add(s.ParsingName);
            }
        }
        list.ItemsApplied += OnApplied;
        var stub = HarnessDialogs.Instance;
        var statusBarWas = main.Settings.Features.StatusBar;
        TndFinder.Core.Model.TabModel? bgModel = null;
        try
        {
            main.Service.Navigate(tab.Model, dir);
            var settled = Ui.WaitUntil(() => list.IsActive && FileListViewModel.KeyOf(list.Path) == FileListViewModel.KeyOf(dir)
                                              && list.Status == TndFinder.Core.Listing.ListingStatus.Live && list.Items.Count >= 3, 10_000);
            Ui.WaitFor(400);
            if (!Isolation.Check(settled && list.CanModify, "元に戻す: 一覧が作業フォルダーを表示し、変更できる"))
            {
                return;
            }
            string Status() => main.StatusBar.TransientText ?? "";

            bool Press(IInputElement? focused, Key key = Key.Z, bool repeat = false) =>
                keys.HandleKey(key, ModifierKeys.Control, focused, repeat);

            void Finish(Task t, string what)
            {
                if (!Ui.WaitUntil(() => t.IsCompleted, 10_000))
                {
                    Isolation.Check(false, $"{what}: 10 秒で終わらなかった (状態 {t.Status})");
                }
                Ui.WaitFor(100);
            }

            Task Rename(string from, string to)
            {
                var item = list.Items.First(i => i.Name == from);
                item.EditName = to;
                item.IsEditing = true;
                return list.CommitRenameAsync(item);
            }

            // ---- (1) 名前の変更 → 記録 → Ctrl+Z で戻す ----
            Finish(Rename(Draft, Report), "名前の変更");
            var renamed = undo.History.Top;
            Isolation.Check(renamed is { Kind: UndoKind.Rename, FirstName: Report, Items.Count: 1 } && !undo.History.InProgress,
                $"(1) 名前の変更のあと、履歴の先頭は名前の変更の記録 ({Describe(renamed)})、埋まっていない席は無い ({!undo.History.InProgress})");
            selects.Clear();
            var handled = Press(listElement);
            var ran = Ui.WaitUntil(() => calls.Count == 1 && !undo.Running, Wait);
            Ui.WaitUntil(() => selects.Count > 0, 3_000);
            Isolation.Check(handled && ran && ReferenceEquals(calls[0].Record, renamed) && !calls[0].LastTime && undo.History.Top is null,
                $"(1) 一覧で Ctrl+Z: 処理済み ({handled})、戻す操作が 1 回 ({calls.Count} 回、記録 {(calls.Count > 0 ? Describe(calls[0].Record) : "なし")})、記録は履歴から外れた (先頭 {Describe(undo.History.Top)})");
            Isolation.Check(Status() == "「報告書.txt」の名前の変更を元に戻しました",
                $"(1) 状態バー「{Status()}」(期待「「報告書.txt」の名前の変更を元に戻しました」)");
            Isolation.Check(selects.Count >= 1 && string.Equals(Path.GetFileName(selects[^1]), Draft, StringComparison.Ordinal),
                $"(1) 戻した項目 (元の名前「{Draft}」) が選ばれた (選ばれた行 {(selects.Count == 0 ? "なし" : string.Join(" / ", selects.Select(Path.GetFileName)))})");

            // ---- (2) 新しいフォルダー: Ctrl+Shift+N・「+」の小窓 (フォルダー / ファイル)・ツリー ----
            Finish(list.NewFolderAsync(), "Ctrl+Shift+N");
            var made = undo.History.Top;
            Isolation.Check(made is { Kind: UndoKind.NewFolder, FirstName: "新しいフォルダー", Items.Count: 1 },
                $"(2) Ctrl+Shift+N のあと、先頭は新しいフォルダーの記録 ({Describe(made)})");
            foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
            {
                list.CancelRename(item);
            }
            Finish(list.CreateItemAsync("見積フォルダー", folder: true), "「+」のフォルダー");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.NewFolder, FirstName: "見積フォルダー" },
                $"(2) 「+」の小窓でフォルダーを作ったあと、先頭は新しいフォルダーの記録 ({Describe(undo.History.Top)})");
            Finish(list.CreateItemAsync(Memo, folder: false), "「+」のファイル");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.NewFile, FirstName: Memo },
                $"(2) 「+」の小窓でファイルを作ったあと、先頭は印「新しいファイル」({Describe(undo.History.Top)})");
            // ツリーの「新しいフォルダー…」の入口 (CreateFolderAsync) を、作業フォルダーを指す行で呼ぶ。行は木に入れない
            // (この窓の左は「お気に入り」で、ツリーを開いて作業フォルダーまでたどらない。木の外の行には、作ったあとの読み直し・展開をしない)
            var tree = main.Tree;
            var node = new TreeNodeViewModel(tree, TreeNodeKind.Folder, Path.GetFileName(list.FolderParsingName!), list.FolderParsingName!, expandable: false);
            if (Isolation.Check(tree.CanCreateFolderIn(node), $"(2) ツリーの行 ({node.Name}) にフォルダーを作れる"))
            {
                Finish(tree.CreateFolderAsync(node, "ツリーで作ったフォルダー"), "ツリーの新しいフォルダー");
                Isolation.Check(undo.History.Top is { Kind: UndoKind.NewFolder, FirstName: "ツリーで作ったフォルダー" },
                    $"(2) ツリーの「新しいフォルダー…」のあと、先頭は新しいフォルダーの記録 ({Describe(undo.History.Top)})");
            }

            // ---- (3) 削除: ごみ箱へ送れた → 記録。アプリの確認で取りやめた → 何も入れない ----
            list.RecycleProbeOverride = _ => true;
            var countBefore = undo.History.Count;
            stub.AnswerYesOnce = false;
            Finish(list.DeleteItemsAsync(new[] { list.Items.First(i => i.Name == Estimate) }, permanent: false), "削除 (取りやめ)");
            Isolation.Check(undo.History.Count == countBefore && !undo.History.InProgress && deleted.Count == 0,
                $"(3) 削除の確認で取りやめたら、何も入れない (件数 {countBefore} → {undo.History.Count}、席 {undo.History.InProgress}、シェルへ渡した {deleted.Count} 個)");
            stub.AnswerYesOnce = true;
            Finish(list.DeleteItemsAsync(new[] { list.Items.First(i => i.Name == Estimate) }, permanent: false), "削除");
            stub.AnswerYesOnce = false;
            Isolation.Check(deleted.Count == 1 && undo.History.Top is { Kind: UndoKind.Recycle, FirstName: Estimate, Items.Count: 1 } && !undo.History.InProgress,
                $"(3) ごみ箱へ送れた削除のあと、先頭は削除の記録 ({Describe(undo.History.Top)}、シェルへ渡した {deleted.Count} 個)");

            // ---- (4) 印: 先頭が印なら戻さず、知らせの窓で出して外す ----
            Finish(list.CreateItemAsync("メモ2.txt", folder: false), "「+」のファイル (印)");
            var marker = undo.History.Top;
            var notices = stub.Notices.Count;
            var callsBefore = calls.Count;
            Press(listElement);
            Ui.WaitUntil(() => stub.Notices.Count > notices, Wait);
            var markerNotice = stub.Notices.Skip(notices).ToArray();
            Isolation.Check(calls.Count == callsBefore && marker is { Kind: UndoKind.Marker } && undo.History.Top is { Kind: UndoKind.Recycle }
                    && markerNotice.Length == 1 && markerNotice[0] == "直前の操作 (「メモ2.txt」の作成) は元に戻せません",
                $"(4) 先頭が印: 戻す操作は呼ばない ({calls.Count - callsBefore} 回)、印を外した (先頭 {Describe(undo.History.Top)})、知らせ「{string.Join("」「", markerNotice)}」");

            // ---- (5) すき間: 操作がまだ終わっていない間の Ctrl+Z は、前の記録を戻さない ----
            var hold = new TaskCompletionSource<IReadOnlyList<UndoItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            attach = (what, paths) => what == "rename" ? hold.Task : Task.FromResult(ItemsFor(what, paths, renameFrom));
            var top5 = undo.History.Top;
            var pending = Rename("メモ_下書き.txt", "メモ_清書.txt");
            Ui.WaitFor(300);
            var inProgress = undo.History.InProgress && !pending.IsCompleted;
            callsBefore = calls.Count;
            var handled5 = Press(listElement);
            Ui.WaitFor(300);
            Isolation.Check(inProgress && handled5 && calls.Count == callsBefore && ReferenceEquals(undo.History.Top, top5)
                    && Status() == UndoText.Busy,
                $"(5) 名前の変更が終わる前の Ctrl+Z: 席は埋まっていない ({inProgress})、戻す操作は呼ばない ({calls.Count - callsBefore} 回)、前の記録は残る (先頭 {Describe(undo.History.Top)})、状態バー「{Status()}」");
            attach = null;
            hold.SetResult(ItemsFor("rename", new[] { Path.Combine(list.FolderParsingName!, "メモ_清書.txt") }, renameFrom));
            Finish(pending, "止めておいた名前の変更");
            Isolation.Check(undo.History.Top is { Kind: UndoKind.Rename, FirstName: "メモ_清書.txt" } && !undo.History.InProgress,
                $"(5) 放したあと、名前の変更の記録が入った (先頭 {Describe(undo.History.Top)})");

            // ---- (6) 順番: A (止める) → B (すぐ終わる) → A を放す。先頭は B ----
            hold = new TaskCompletionSource<IReadOnlyList<UndoItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            attach = (what, paths) => what == "rename" ? hold.Task : Task.FromResult(ItemsFor(what, paths, renameFrom));
            // 差し替えはディスクの名前を変えないので、元の名前のファイルはそのまま在る
            var a = Rename("メモ_下書き.txt", "メモ_最終.txt");
            Ui.WaitFor(200);
            Finish(list.CreateItemAsync("順番の確かめ", folder: true), "B (新しいフォルダー)");
            var b = undo.History.Top;
            attach = null;
            hold.SetResult(ItemsFor("rename", new[] { Path.Combine(list.FolderParsingName!, "メモ_最終.txt") }, renameFrom));
            Finish(a, "A (名前の変更)");
            var topAfterA = undo.History.Top;
            var removedB = b is not null && undo.History.Remove(b.Id);
            var second = undo.History.Top;
            Isolation.Check(b is { Kind: UndoKind.NewFolder, FirstName: "順番の確かめ" } && ReferenceEquals(topAfterA, b) && removedB
                    && second is { Kind: UndoKind.Rename, FirstName: "メモ_最終.txt" },
                $"(6) 始めた順: A を放したあとも先頭は B ({Describe(topAfterA)})、その次が A ({Describe(second)})");

            // ---- (7) 持ち主: 戻す操作の間に終わった操作の記録は残る。走っている間の Ctrl+Z は受け付けない ----
            var x = undo.History.Top;
            var holdRun = new TaskCompletionSource<UndoExecution>(TaskCreationOptions.RunContinuationsAsynchronously);
            execute = _ => holdRun.Task;
            callsBefore = calls.Count;
            Press(listElement);
            var started = Ui.WaitUntil(() => calls.Count == callsBefore + 1, Wait) && undo.Running;
            Finish(Rename(Draft, "報告書_第2版.txt"), "戻す操作の間の名前の変更");
            var during = undo.History.Top;
            Press(listElement);
            Ui.WaitFor(200);
            var busyWhileRunning = calls.Count == callsBefore + 1 && Status() == UndoText.Busy;
            var countDuring = undo.History.Count;
            holdRun.SetResult(Proceeded());
            Ui.WaitUntil(() => !undo.Running, Wait);
            Ui.WaitFor(200);
            Isolation.Check(started && during is { FirstName: "報告書_第2版.txt" } && busyWhileRunning && ReferenceEquals(undo.History.Top, during)
                    && undo.History.Count == countDuring - 1 && calls.Count > callsBefore && ReferenceEquals(calls[callsBefore].Record, x),
                $"(7) 戻す操作 ({Describe(x)}) の間に名前の変更が終わった: 走っている間の Ctrl+Z は受け付けない ({busyWhileRunning})、" +
                $"終わったあと、戻した記録だけが外れ、新しい記録が先頭に残る (先頭 {Describe(undo.History.Top)}、件数 {countDuring} → {undo.History.Count})");

            // ---- (8) 確かめられない: 1 回目は残す。2 回目は「前回確かめられなかった」で呼ばれ、外れる ----
            var y = undo.History.Top;
            execute = r => Task.FromResult(new UndoExecution(new UndoDecision(UndoOutcome.KeepUnverifiable, Array.Empty<int>(), new[] { UndoVerdict.Unverifiable }), null));
            // P01: 状態バーが出ていても、戻せなかった知らせは知らせの窓 (差し替えの口) に 1 回届き、状態バーの一時の文には出ない
            const string keptExpect = "対象を確認できなかったため、元に戻していません。つながってから、もう一度押してください";
            const string droppedExpect = "対象を確認できないため、この操作 (「報告書_第2版.txt」の名前の変更) を履歴から外しました";
            var statusBarShown8 = main.Settings.Features.StatusBar;
            // 状態バーの主張は (21) と同じ形: 押す前の一時の文を控え、押したあとも変わっていない (別の文も出していない)
            var status8 = Status();
            callsBefore = calls.Count;
            notices = stub.Notices.Count;
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            Ui.WaitFor(100);
            var kept = ReferenceEquals(undo.History.Top, y) && calls.Count == callsBefore + 1 && !calls[^1].LastTime;
            var keptNotices = stub.Notices.Skip(notices).ToArray();
            var keptStatus = Status();
            execute = r => Task.FromResult(new UndoExecution(new UndoDecision(UndoOutcome.DropUnverifiable, Array.Empty<int>(), new[] { UndoVerdict.Unverifiable }), null));
            notices = stub.Notices.Count;
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 2 && !undo.Running, Wait);
            Ui.WaitFor(100);
            var droppedNotices = stub.Notices.Skip(notices).ToArray();
            Isolation.Check(statusBarShown8, "(8) 前提: 状態バーを出す設定");
            Isolation.Check(kept && keptNotices.SequenceEqual(new[] { keptExpect }) && keptStatus == status8,
                $"(8) 1 回目の「確かめられない」: 記録は残る ({kept})、知らせ「{string.Join("」「", keptNotices)}」(期待 1 回)、状態バー「{keptStatus}」(期待 押す前のまま「{status8}」)");
            Isolation.Check(calls.Count == callsBefore + 2 && calls[^1].LastTime && ReferenceEquals(calls[^1].Record, y) && !ReferenceEquals(undo.History.Top, y)
                    && droppedNotices.SequenceEqual(new[] { droppedExpect }) && Status() == status8,
                $"(8) 2 回目: 前回確かめられなかったで呼ばれた ({(calls.Count == callsBefore + 2 ? calls[^1].LastTime : false)})、記録は外れた (先頭 {Describe(undo.History.Top)})、知らせ「{string.Join("」「", droppedNotices)}」(期待 1 回)、状態バー「{Status()}」(期待 押す前のまま「{status8}」)");
            execute = _ => Task.FromResult(Proceeded());

            // ---- (9) 想定外の例外: 1 回知らせて、記録を外す ----
            var z = undo.History.Top;
            execute = _ => Task.FromException<UndoExecution>(new InvalidOperationException("場面が作った想定外の失敗"));
            notices = stub.Notices.Count;
            Press(listElement);
            Ui.WaitUntil(() => stub.Notices.Count > notices && !undo.Running, Wait);
            var failNotice = stub.Notices.Skip(notices).ToArray();
            Isolation.Check(z is not null && !ReferenceEquals(undo.History.Top, z) && failNotice.Length == 1
                    && failNotice[0] == "元に戻せませんでした。詳細はログ (logs/app-YYYYMMDD.log) を確認してください",
                $"(9) 戻す操作が投げた: 記録を外した (先頭 {Describe(undo.History.Top)})、知らせ「{string.Join("」「", failNotice)}」");
            execute = _ => Task.FromResult(Proceeded());

            // ---- (10) 入力欄 (名前の編集中) の Ctrl+Z は、入力欄へ通す (戻す操作を呼ばない) ----
            var editItem = list.Items.First(i => !i.IsDirectory);
            list.BeginRename(editItem);
            Ui.WaitFor(400);
            var box = ListChecks.CellPart<TextBox>(ListChecks.Row(listElement, editItem), "RenameBox");
            callsBefore = calls.Count;
            var top10 = undo.History.Top;
            var inBox = Press(box);
            Ui.WaitFor(300);
            Isolation.Check(!inBox && calls.Count == callsBefore && ReferenceEquals(undo.History.Top, top10),
                $"(10) 名前の編集の欄の Ctrl+Z: 処理済みにしない ({!inBox}、欄の文字の「元に戻す」へ)、戻す操作は呼ばない ({calls.Count - callsBefore} 回)");
            list.CancelRename(editItem);

            // ---- (11) キーの繰り返し: Ctrl+Z・Ctrl+V は処理済みにして、実行しない ----
            var top11 = undo.History.Top;
            callsBefore = calls.Count;
            var repeatZ = Press(listElement, repeat: true);
            var repeatV = Press(listElement, Key.V, repeat: true);
            Ui.WaitFor(300);
            Isolation.Check(repeatZ && repeatV && calls.Count == callsBefore && pasteRuns == 0 && ReferenceEquals(undo.History.Top, top11),
                $"(11) 繰り返しの Ctrl+Z ({repeatZ})・Ctrl+V ({repeatV}) は処理済み、戻す操作 {calls.Count - callsBefore} 回・貼り付け {pasteRuns} 回 (どちらも 0)");
            var onceV = Press(listElement, Key.V);
            Isolation.Check(onceV && pasteRuns == 1, $"(11) 対照: 繰り返しでない Ctrl+V は貼り付けを 1 回実行する ({pasteRuns} 回)");

            // ---- (12) フォーカスの決まり: 一覧・ツリーは実行、入力欄・ほか (タブバー) は実行しない ----
            var rules = new[]
            {
                (Kind: KeyFocusKind.List, Expect: true),
                (Kind: KeyFocusKind.Tree, Expect: true),
                (Kind: KeyFocusKind.TextBox, Expect: false),
                (Kind: KeyFocusKind.Other, Expect: false),
            };
            foreach (var (kind, expect) in rules)
            {
                var got = KeyBindingService.ShouldHandle(CommandIds.EditUndo, Key.Z, ModifierKeys.Control, kind);
                Isolation.Check(got == expect, $"(12) ShouldHandle(edit.undo, Ctrl+Z, {kind}) = {got} (期待 {expect})");
                // 削除の和音 (Ctrl+D) は一覧だけ (入力欄・ツリー・タブバーで押して、見ていない一覧の選択を削除しない)
                var del = KeyBindingService.ShouldHandle(CommandIds.ListDelete, Key.D, ModifierKeys.Control, kind);
                Isolation.Check(del == (kind == KeyFocusKind.List), $"(12) ShouldHandle(list.delete, Ctrl+D, {kind}) = {del} (期待 {kind == KeyFocusKind.List})");
            }
            var strip = PaneChecks.StripOf(ViewOf(window, pane)!);
            callsBefore = calls.Count;
            var onStrip = Press(strip);
            Ui.WaitFor(300);
            Isolation.Check(!onStrip && calls.Count == callsBefore, $"(12) タブバーの Ctrl+Z: 処理済みにしない ({!onStrip})、戻す操作 {calls.Count - callsBefore} 回");
            var folderTree = Probe.Descendants<FolderTree>(window).FirstOrDefault();
            var top12 = undo.History.Top;
            var onTree = Press(folderTree);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            Isolation.Check(folderTree is not null && onTree && calls.Count == callsBefore + 1 && top12 is not null && ReferenceEquals(calls[^1].Record, top12),
                $"(12) ツリーの Ctrl+Z: 実行した ({onTree}、戻す操作 {calls.Count - callsBefore} 回)");

            // ---- (13) 履歴が空 ----
            while (undo.History.Top is { } t)
            {
                undo.History.Remove(t.Id);
            }
            callsBefore = calls.Count;
            Press(listElement);
            Ui.WaitFor(300);
            Isolation.Check(calls.Count == callsBefore && Status() == UndoText.Empty, $"(13) 履歴が空の Ctrl+Z: 状態バー「{Status()}」");

            // ==== Task 10: 何もない所のメニューの行と、知らせの出し方 ====
            // メニューは画面に出さない: BackgroundPrepend が作る並び (行の文、有効・無効、区切り) を読み、行は Invoke で選ぶ
            Isolation.Check(main.Settings.Features.StatusBar, "(14) 前提: 状態バーを出す設定");
            UndoRecord Push(UndoRecord r)
            {
                undo.End(undo.Begin(), r);
                return r;
            }
            UndoRecord Deleted(string name) =>
                new(Guid.NewGuid(), UndoKind.Recycle, ItemsFor("delete", new[] { Path.Combine(dir, name) }, renameFrom), 0, name, null);
            List<CustomMenuItem> Menu() => FileListView.BackgroundPrepend(list, canPaste: false);
            static string Head(IReadOnlyList<CustomMenuItem>? m) => m is null ? "(受け取っていない)"
                : string.Join(" / ", m.Take(3).Select(i => i.IsSeparator ? "―" : i.Text + (i.Enabled ? "" : " (無効)")));
            static bool Shape(IReadOnlyList<CustomMenuItem>? m, string text, bool enabled) =>
                m is { Count: >= 3 } && !m[0].IsSeparator && m[0].Text == text && m[0].Enabled == enabled && m[1].IsSeparator && m[2].Text == "表示";
            static void Choose(IReadOnlyList<CustomMenuItem> m)
            {
                // 行が無い (修正前) ときに「表示」などを押さない
                if (m.Count > 0 && m[0].Text.StartsWith("元に戻す", StringComparison.Ordinal) && m[0].Enabled)
                {
                    m[0].Invoke();
                }
            }
            string[] NewNotices(int from) => stub.Notices.Skip(from).ToArray();

            // ---- (14) 履歴が空: 先頭の行は「元に戻す」で無効、2 つ目が区切り、3 つ目が「表示」 ----
            var m14 = Menu();
            Isolation.Check(Shape(m14, "元に戻す", false), $"(14) 履歴が空のメニュー: {Head(m14)} (期待 元に戻す (無効) / ― / 表示)");

            // ---- (15) 進行中 (埋まっていない席が在る): 記録が在っても無効 ----
            var r1 = Push(Deleted(Report));
            var open15 = undo.Begin();
            var m15 = Menu();
            undo.End(open15, null);
            Isolation.Check(Shape(m15, "元に戻す", false), $"(15) 埋まっていない席が在る間のメニュー: {Head(m15)} (期待 元に戻す (無効))");

            // ---- (16) 記録が在る: 「元に戻す: 「報告書.txt」の削除」で有効 ----
            var m16 = Menu();
            Isolation.Check(Shape(m16, "元に戻す: 「報告書.txt」の削除", true), $"(16) 記録が在るメニュー: {Head(m16)}");

            // ---- (17) メニューを作ったあとに別の記録が入った: 行を選んでも戻さず、「履歴が変わった」 ----
            var r2 = Push(Deleted(Estimate));
            callsBefore = calls.Count;
            Choose(m16);
            Ui.WaitFor(300);
            Isolation.Check(calls.Count == callsBefore && ReferenceEquals(undo.History.Top, r2) && undo.History.Count == 2 && Status() == UndoText.HistoryChanged,
                $"(17) 古いメニューの行: 戻す操作 {calls.Count - callsBefore} 回 (期待 0)、先頭 {Describe(undo.History.Top)}、件数 {undo.History.Count}、状態バー「{Status()}」");

            // ---- (18) 今のメニューの行を選ぶ: その記録を戻す ----
            var m18 = Menu();
            Choose(m18);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            Ui.WaitFor(100);
            Isolation.Check(Shape(m18, "元に戻す: 「見積.xlsx」の削除", true) && calls.Count == callsBefore + 1 && ReferenceEquals(calls[^1].Record, r2)
                    && ReferenceEquals(undo.History.Top, r1) && Status() == "「見積.xlsx」の削除を元に戻しました",
                $"(18) 行 {Head(m18)} を選んだ: 戻す操作 {calls.Count - callsBefore} 回、先頭 {Describe(undo.History.Top)}、状態バー「{Status()}」");

            // ---- (19) 印が先頭: 「(戻せません)」で有効。選ぶと知らせの窓が 1 回、印が外れる ----
            Push(UndoRecord.MarkerOf(MarkerReason.NewFile, "メモ3.txt"));
            var m19 = Menu();
            notices = stub.Notices.Count;
            callsBefore = calls.Count;
            Choose(m19);
            Ui.WaitUntil(() => stub.Notices.Count > notices, Wait);
            var n19 = NewNotices(notices);
            Isolation.Check(Shape(m19, "元に戻す: (戻せません) 「メモ3.txt」の作成", true) && n19.Length == 1 && n19[0] == "直前の操作 (「メモ3.txt」の作成) は元に戻せません"
                    && ReferenceEquals(undo.History.Top, r1) && calls.Count == callsBefore,
                $"(19) 印の行 {Head(m19)}: 知らせ「{string.Join("」「", n19)}」、先頭 {Describe(undo.History.Top)}、戻す操作 {calls.Count - callsBefore} 回");

            // ---- (20) 代わりのメニュー (シェルのメニューを作れないとき): 同じ行が在る ----
            List<CustomMenuItem>? fallback = null;
            fileList.MenuCheckOverride = _ => Task.FromResult(false);
            fileList.FallbackMenuOverride = items => fallback = items.ToList();
            fileList.ShowMenu(new Point(0, 0), forItems: false);
            Ui.WaitUntil(() => fallback is not null, Wait);
            fileList.MenuCheckOverride = null;
            fileList.FallbackMenuOverride = null;
            Isolation.Check(Shape(fallback, "元に戻す: 「報告書.txt」の削除", true), $"(20) 代わりのメニューに渡した並び: {Head(fallback)}");

            // ---- (21) 状態バーを隠す設定: 結果も「操作はありません」も知らせの窓で出す ----
            main.Settings.Features.StatusBar = false;
            var status21 = Status();
            notices = stub.Notices.Count;
            callsBefore = calls.Count;
            Choose(Menu());
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running && stub.Notices.Count > notices, Wait);
            Ui.WaitFor(100);
            var n21 = NewNotices(notices);
            Isolation.Check(n21.Length == 1 && n21[0] == "「報告書.txt」の削除を元に戻しました" && Status() == status21 && undo.History.Top is null,
                $"(21) 状態バーを隠して戻した: 知らせ「{string.Join("」「", n21)}」(期待 1 回)、状態バーは変わらない ({Status() == status21})");
            notices = stub.Notices.Count;
            Press(listElement);
            Ui.WaitUntil(() => stub.Notices.Count > notices, Wait);
            var n21b = NewNotices(notices);
            Isolation.Check(n21b.Length == 1 && n21b[0] == UndoText.Empty, $"(21) 状態バーを隠して、履歴が空の Ctrl+Z: 知らせ「{string.Join("」「", n21b)}」");

            // ---- (22) 一緒に直す物 1: 戻したあとの処理 (ここでは知らせ) が投げても、「元に戻せませんでした」とは言わない ----
            var r22 = Push(Deleted("報告書_第3版.txt"));
            notices = stub.Notices.Count;
            stub.DuringNextNotify = _ => throw new InvalidOperationException("場面が作った知らせの失敗");
            var t22 = undo.UndoAsync();
            Finish(t22, "(22) 知らせが投げる戻し");
            stub.DuringNextNotify = null;
            var n22 = NewNotices(notices);
            Isolation.Check(t22.IsCompletedSuccessfully && n22.Length == 1 && n22[0] == "「報告書_第3版.txt」の削除を元に戻しました" && !ReferenceEquals(undo.History.Top, r22),
                $"(22) 戻したあとの知らせが投げた: 知らせ「{string.Join("」「", n22)}」(期待 戻した結果の 1 回だけ)、記録は外れた (先頭 {Describe(undo.History.Top)})");
            main.Settings.Features.StatusBar = true;

            // ---- (23) 一緒に直す物 2: Proceed なのに報告が無い。文は UndoText の 1 か所 ----
            execute = _ => Task.FromResult(new UndoExecution(new UndoDecision(UndoOutcome.Proceed, new[] { 0 }, new[] { UndoVerdict.Go }), null));
            var r23 = Push(Deleted("メモ4.txt"));
            callsBefore = calls.Count;
            notices = stub.Notices.Count;
            var status23 = Status();
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            Ui.WaitFor(100);
            execute = _ => Task.FromResult(Proceeded());
            var n23 = NewNotices(notices);
            // P01: 戻せたかどうかを言えない知らせも、状態バーが出ていても知らせの窓
            Isolation.Check(n23.SequenceEqual(new[] { "元に戻す操作を行いましたが、結果を確認できませんでした" }) && Status() == status23
                    && !ReferenceEquals(undo.History.Top, r23),
                $"(23) 報告の無い Proceed: 知らせ「{string.Join("」「", n23)}」(期待 1 回)、状態バー「{Status()}」(期待 押す前のまま「{status23}」)、記録は外れた (先頭 {Describe(undo.History.Top)})");
            Isolation.Check(n23.Length == 1 && n23[0] == UndoText.NotConfirmed, $"(23) 文は UndoText.NotConfirmed (「{UndoText.NotConfirmed}」)");

            // ---- (23b) P01: 戻す先がふさがっていて 1 つも戻せない: 状態バーが出ていても知らせの窓に 1 回、記録は履歴から外れる ----
            const string blockedName = "報告書_ふさがり.txt";
            const string blockedExpect = "元に戻しませんでした: 「報告書_ふさがり.txt」は、元の場所に同じ名前の物があります";
            execute = _ => Task.FromResult(new UndoExecution(new UndoDecision(UndoOutcome.NothingToUndo, new[] { 0 }, new[] { UndoVerdict.Blocked }), null));
            var r23b = Push(Deleted(blockedName));
            callsBefore = calls.Count;
            notices = stub.Notices.Count;
            var status23b = Status();
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            Ui.WaitFor(100);
            execute = _ => Task.FromResult(Proceeded());
            var n23b = NewNotices(notices);
            Isolation.Check(main.Settings.Features.StatusBar && calls.Count == callsBefore + 1 && ReferenceEquals(calls[^1].Record, r23b)
                    && n23b.SequenceEqual(new[] { blockedExpect }) && Status() == status23b && !ReferenceEquals(undo.History.Top, r23b),
                $"(23b) 戻す先がふさがっている: 戻す操作 {calls.Count - callsBefore} 回、知らせ「{string.Join("」「", n23b)}」(期待 1 回)、状態バー「{Status()}」(期待 押す前のまま「{status23b}」)、記録は外れた (先頭 {Describe(undo.History.Top)})");

            // ---- (24) 一緒に直す物 3: 実行が投げた道でも、記録の項目の親を読み直す (裏のタブに読み直しの印が付く) ----
            bgModel = main.Service.OpenTab(pane.Model, dir, activate: false);
            TabViewModel? bg = null;
            Ui.WaitUntil(() => (bg = pane.Tabs.FirstOrDefault(t => ReferenceEquals(t.Model, bgModel))) is not null, Wait);
            if (Isolation.Check(bg is { IsActive: false } && ReferenceEquals(pane.ActiveTab, tab), $"(24) 前提: 作業フォルダーを指す裏のタブを開いた (表のタブは変わらない)"))
            {
                var r24 = Push(Deleted("見積_旧.xlsx"));
                bg!.NeedsRefresh = false;
                execute = _ => Task.FromException<UndoExecution>(new InvalidOperationException("場面が作った想定外の失敗"));
                notices = stub.Notices.Count;
                Press(listElement);
                Ui.WaitUntil(() => stub.Notices.Count > notices && !undo.Running, Wait);
                Ui.WaitFor(100);
                execute = _ => Task.FromResult(Proceeded());
                var n24 = NewNotices(notices);
                Isolation.Check(n24.Length == 1 && n24[0] == UndoService.FailedNotice && bg.NeedsRefresh && !ReferenceEquals(undo.History.Top, r24),
                    $"(24) 実行が投げた: 知らせ「{string.Join("」「", n24)}」、裏のタブに読み直しの印 ({bg.NeedsRefresh})、記録は外れた (先頭 {Describe(undo.History.Top)})");
            }

            // ---- (25) 一緒に直す物 4: 「確かめられない」の覚えは、同じ記録のときだけ効く (A を確かめられない → B を扱う → A は「前回」ではない) ----
            var keep = new UndoExecution(new UndoDecision(UndoOutcome.KeepUnverifiable, Array.Empty<int>(), new[] { UndoVerdict.Unverifiable }), null);
            var recA = Push(Deleted("報告書_A.txt"));
            execute = _ => Task.FromResult(keep);
            callsBefore = calls.Count;
            notices = stub.Notices.Count;
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 1 && !undo.Running, Wait);
            var recB = Push(Deleted("報告書_B.txt"));
            execute = _ => Task.FromResult(Proceeded());
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 2 && !undo.Running, Wait);
            execute = _ => Task.FromResult(keep);
            Press(listElement);
            Ui.WaitUntil(() => calls.Count == callsBefore + 3 && !undo.Running, Wait);
            Ui.WaitFor(100);
            execute = _ => Task.FromResult(Proceeded());
            // 見張り (製品の直しの前から通る)。「同じ記録のときだけ効く」が現れるのは 2 回目 (B を扱う呼び出し): 覚えが A なので、B は「前回」ではない
            var order25 = string.Join(" / ", calls.Skip(callsBefore).Select(c => Describe(c.Record) + (c.LastTime ? " (前回)" : "")));
            Isolation.Check(calls.Count >= callsBefore + 2 && ReferenceEquals(calls[callsBefore + 1].Record, recB) && !calls[callsBefore + 1].LastTime,
                $"(25) 見張り: A を確かめられなかった直後に B を扱う呼び出しは「前回」ではない (呼ばれた順 {order25})");
            Isolation.Check(calls.Count == callsBefore + 3 && ReferenceEquals(calls[callsBefore].Record, recA) && ReferenceEquals(calls[callsBefore + 1].Record, recB)
                    && ReferenceEquals(calls[callsBefore + 2].Record, recA) && !calls[callsBefore + 2].LastTime && ReferenceEquals(undo.History.Top, recA),
                $"(25) 見張り: A → B → A: 呼ばれた順 {order25}、A は「前回」ではない");
            // P01: 確かめられない 2 回 (A・A) は窓に 1 回ずつ。B は 1 つ戻した結果なので状態バー (窓には出ない)
            var n25 = NewNotices(notices);
            Isolation.Check(n25.SequenceEqual(new[] { keptExpect, keptExpect }),
                $"(25) 知らせの窓: {n25.Length} 回「{string.Join("」「", n25)}」(期待 確かめられないの文を 2 回)");
            undo.History.Remove(recA.Id);

            // ---- (26) 実行が始まる前の想定外の例外: 「元に戻せませんでした」を知らせの窓で 1 回出す (直しの 1 回目 M1) ----
            // 状態バーを隠して「操作はありません」を窓へ回し、その知らせ (実行の前の段) を、差し替えの窓に 1 回だけ投げさせる
            main.Settings.Features.StatusBar = false;
            notices = stub.Notices.Count;
            callsBefore = calls.Count;
            stub.DuringNextNotify = _ => throw new InvalidOperationException("場面が作った実行の前の失敗");
            var t26 = undo.UndoAsync();
            Finish(t26, "(26) 実行の前で投げる戻し");
            stub.DuringNextNotify = null;
            main.Settings.Features.StatusBar = true;
            var n26 = NewNotices(notices);
            Isolation.Check(t26.IsCompletedSuccessfully && calls.Count == callsBefore && n26.Length == 2 && n26[0] == UndoText.Empty && n26[1] == UndoService.FailedNotice,
                $"(26) 実行の前で投げた: 知らせ「{string.Join("」「", n26)}」(期待 投げた知らせのあとに「元に戻せませんでした…」を 1 回)、戻す操作 {calls.Count - callsBefore} 回");

            // ==== Task 11: 印 (戻せない操作) と、「新規作成 ▸ フォルダー」を自前へ回す ====
            // どれも、先に名前の変更の記録を 1 つ入れてから操作し、そのあとの Ctrl+Z (edit.undo) を見る。シェルには渡さない (差し替えだけ)
            UndoRecord Renamed(string name) =>
                new(Guid.NewGuid(), UndoKind.Rename, ItemsFor("rename", new[] { Path.Combine(dir, name) }, renameFrom), 0, name, null);
            var renameNo = 0;

            // 名前の変更の記録を入れ、操作し、先頭が印 (expect) になって、Ctrl+Z が名前を戻さずに知らせを 1 回出すことを見る。最後に名前の変更の記録を外す
            void Blocked(string label, Action op, MarkerReason expect)
            {
                var rec = Push(Renamed($"報告書_印{++renameNo}.txt"));
                op();
                var top = undo.History.Top;
                var progress = undo.History.InProgress;
                var n0 = stub.Notices.Count;
                var c0 = calls.Count;
                Press(listElement);
                Ui.WaitUntil(() => stub.Notices.Count > n0 || calls.Count > c0, Wait);
                Ui.WaitUntil(() => !undo.Running, Wait);
                Ui.WaitFor(100);
                var n = NewNotices(n0);
                var want = top is { Kind: UndoKind.Marker } ? UndoText.MarkerNotice(top) : "(印ではない)";
                Isolation.Check(top is { Kind: UndoKind.Marker } && top.Marker == expect && !progress && calls.Count == c0
                        && n.Length == 1 && n[0] == want && ReferenceEquals(undo.History.Top, rec),
                    $"({label}) 操作のあと先頭は印 {expect} ({Describe(top)}、席 {progress})、Ctrl+Z は名前を戻さない (戻す操作 {calls.Count - c0} 回)、" +
                    $"知らせ「{string.Join("」「", n)}」(期待 1 回)、名前の変更の記録が残る (先頭 {Describe(undo.History.Top)})");
                undo.History.Remove(rec.Id);
            }

            // 名前の変更の記録を入れ、操作し、先頭が名前の変更のまま (印が入らない)、Ctrl+Z がその名前を戻すことを見る
            void Allowed(string label, Action op)
            {
                var rec = Push(Renamed($"報告書_印{++renameNo}.txt"));
                op();
                var top = undo.History.Top;
                var progress = undo.History.InProgress;
                var c0 = calls.Count;
                Press(listElement);
                Ui.WaitUntil(() => calls.Count > c0 && !undo.Running, Wait);
                Ui.WaitFor(100);
                Isolation.Check(ReferenceEquals(top, rec) && !progress && calls.Count == c0 + 1 && ReferenceEquals(calls[^1].Record, rec),
                    $"({label}) 操作のあとも先頭は名前の変更 ({Describe(top)}、席 {progress})、Ctrl+Z がそれを戻した (戻す操作 {calls.Count - c0} 回)");
                undo.History.Remove(rec.Id);
            }

            // ---- (27) 見張り: 削除でごみ箱へ送れなかった (差し替えが記録の値を付けない) → 印「完全な削除」 ----
            Blocked("27 削除 (ごみ箱へ送れなかった)", () =>
            {
                attach = (what, paths) => what == "delete"
                    ? Task.FromResult<IReadOnlyList<UndoItem>>(Array.Empty<UndoItem>())
                    : Task.FromResult(ItemsFor(what, paths, renameFrom));
                stub.AnswerYesOnce = true;
                Finish(list.DeleteItemsAsync(new[] { list.Items.First(i => i.Name == Estimate) }, permanent: false), "(27) 削除");
                stub.AnswerYesOnce = false;
                attach = null;
            }, MarkerReason.PermanentDelete);

            // ---- (28) 見張り: 「+」の小窓の新しいファイル → 印「新しいファイル」 ----
            Blocked("28 「+」の新しいファイル", () => Finish(list.CreateItemAsync("メモ5.txt", folder: false), "(28) 「+」のファイル"), MarkerReason.NewFile);

            // ---- (29) verb の貼り付け・ショートカットの貼り付け: verb を呼ぶ時には、もう印「貼り付け」が先頭に在る ----
            var pasteAtCall = new List<(string Verb, MarkerReason? Top, bool InProgress)>();
            list.FolderVerbOverride = (_, verb, _) =>
            {
                pasteAtCall.Add((verb, undo.History.Top?.Marker, undo.History.InProgress));
                return Task.FromResult(new ShellPasteResult(true, Array.Empty<string>()));
            };
            list.DelayOverride = (_, _) => { };
            Blocked("29 貼り付け", () => Finish(list.PasteAsync(link: false), "(29) 貼り付け"), MarkerReason.ShellPaste);
            Blocked("29 ショートカットの貼り付け", () => Finish(list.PasteAsync(link: true), "(29) ショートカットの貼り付け"), MarkerReason.ShellPaste);
            Isolation.Check(pasteAtCall.Count == 2 && pasteAtCall.All(p => p.Top == MarkerReason.ShellPaste && !p.InProgress)
                    && pasteAtCall[0].Verb == "paste" && pasteAtCall[1].Verb == "pastelink",
                $"(29) シェルの verb を呼ぶ直前に印が入っている (呼ばれた {string.Join(" / ", pasteAtCall.Select(p => $"{p.Verb}: 先頭 {p.Top?.ToString() ?? "印なし"}、席 {p.InProgress}"))})");

            // ---- (30) Alt+Enter のプロパティ: シートを出す時には、もう印「プロパティ」が先頭に在る ----
            var propsAtCall = new List<MarkerReason?>();
            list.ShowPropertiesOverride = _ => propsAtCall.Add(undo.History.Top?.Marker);
            Blocked("30 プロパティ", () => Finish(list.PropertiesAsync(), "(30) プロパティ"), MarkerReason.Properties);
            Isolation.Check(propsAtCall.Count == 1 && propsAtCall[0] == MarkerReason.Properties,
                $"(30) プロパティのシートを出す直前に印が入っている (呼ばれた {propsAtCall.Count} 回、先頭 {string.Join(" / ", propsAtCall.Select(p => p?.ToString() ?? "印なし"))})");

            // ---- (31) プロパティを求めたが届かなかった: 待つ間は席が在り (進行中)、届かなかったら席を捨てる ----
            var reach = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            list.ReachabilityOverride = () => reach.Task;
            var top31 = undo.History.Top;
            var props31 = propsAtCall.Count;
            var t31 = list.PropertiesAsync();
            Ui.WaitFor(200);
            var waiting31 = undo.History.InProgress && !t31.IsCompleted;
            reach.SetResult(false);
            Finish(t31, "(31) 届かないプロパティ");
            list.ReachabilityOverride = null;
            Isolation.Check(waiting31 && !undo.History.InProgress && ReferenceEquals(undo.History.Top, top31) && propsAtCall.Count == props31,
                $"(31) 届くかを待つ間は進行中 ({waiting31})、届かなかったら席を捨てた (進行中 {undo.History.InProgress}、先頭 {Describe(undo.History.Top)})、シートは出さない ({propsAtCall.Count - props31} 回)");

            // 右クリックのメニュー: シェルのメニューは作らず、メニューの係に口をつないだところで、項目が選ばれた時と同じ振り分けを通す (シェルの実行は数えるだけ)
            var shellRuns = new List<(string? Verb, MarkerReason? Top)>();
            void ChooseInMenu(string? verb, bool forItems)
            {
                var chosen = false;
                fileList.MenuCheckOverride = _ => Task.FromResult(true);
                fileList.ShellMenuOverride = (host, _) =>
                {
                    host.ChooseShellItemForHarness(verb, () => shellRuns.Add((verb, undo.History.Top?.Marker)));
                    chosen = true;
                };
                if (forItems)
                {
                    ListChecks.Select(listElement, list.Items.First(i => i.Name == Draft));
                }
                else
                {
                    listElement.UnselectAll();
                    Ui.Pump();
                }
                fileList.ShowMenu(new Point(0, 0), forItems);
                Ui.WaitUntil(() => chosen, Wait);
                fileList.MenuCheckOverride = null;
                fileList.ShellMenuOverride = null;
                Isolation.Check(chosen, $"(32) メニューの係に口をつないだ所まで来た (verb {verb ?? "null"}、項目のメニュー {forItems})");
            }

            // ---- (32) 右クリックのメニューの項目 (verb paste / 空 / properties): シェルに実行させる時には、もう印「右クリックのメニューの項目」が先頭に在る ----
            Blocked("32 項目のメニューの paste", () => ChooseInMenu("paste", forItems: true), MarkerReason.ShellMenu);
            Blocked("32 何もない所のメニューの properties", () => ChooseInMenu("properties", forItems: false), MarkerReason.ShellMenu);
            Isolation.Check(shellRuns.Count == 2 && shellRuns.All(r => r.Top == MarkerReason.ShellMenu),
                $"(32) シェルの実行の直前に印が入っている ({string.Join(" / ", shellRuns.Select(r => $"{r.Verb}: 先頭 {r.Top?.ToString() ?? "印なし"}"))})");

            // ---- (33) verb open・copy: 印を入れない (Ctrl+Z が名前を戻す) ----
            Allowed("33 項目のメニューの open", () => ChooseInMenu("open", forItems: true));
            Allowed("33 項目のメニューの copy", () => ChooseInMenu("copy", forItems: true));

            // ---- (34) CommandInvoking が false を返したら、シェルに実行させない (Task 13 が使う口) ----
            var menus = services.Menus;
            var blockedRuns = 0;
            var askedVerbs = new List<string?>();
            menus.CommandInvoking = v =>
            {
                askedVerbs.Add(v);
                return false;
            };
            try
            {
                menus.ChooseShellItemForHarness("paste", () => blockedRuns++);
            }
            finally
            {
                menus.CommandInvoking = null;
            }
            Isolation.Check(askedVerbs.SequenceEqual(new string?[] { "paste" }) && blockedRuns == 0,
                $"(34) CommandInvoking が false: 聞かれた verb {string.Join(" / ", askedVerbs.Select(v => v ?? "null"))}、シェルの実行 {blockedRuns} 回 (期待 0)");

            // ---- (35) ドロップ: シェルのドロップ先へ渡す直前の知らせ (Dropping。窓につなぐ時に UndoService.ShellDropping を渡す) → 印「ドロップ」 ----
            // ハーネスでは窓のドロップ先 (AppServices.DropTarget) を作らない (窓を登録しない)。登録しない形のドロップ先を作り、AttachWindow と同じ
            // AppServices.ConnectDropTarget でつないで、その Dropping を呼ぶ (Drop の中で Forward の前に呼ばれる順は、Shell の単体テストが固定する)
            using (var dropHost = new ShellDropTargetHost(_ => null, context.Log, isLinkSink: null))
            {
                services.ConnectDropTarget(dropHost);
                Blocked("35 ドロップ", () =>
                {
                    if (dropHost.Dropping is { } dropping)
                    {
                        dropping(dir);
                    }
                }, MarkerReason.Drop);
            }

            // ---- (36) ドラッグ: 落とされた → 印「ドラッグ」、分からない → 印、取りやめた → 印なし。TND Finder の中へ落としても印は 1 つ ----
            Isolation.Check(list.Mode == TndFinder.Core.Model.ViewMode.Details, $"(36) 前提: 詳細表示 ({list.Mode})");
            var dx = SystemParameters.MinimumHorizontalDragDistance + 10;
            var dy = SystemParameters.MinimumVerticalDragDistance + 10;
            var dragProgress = new List<bool>();
            var dragEscaped = new List<string>();
            void Drag(Func<DragOutcome> end)
            {
                var item = list.Items.First(i => i.Name == Draft);
                ListChecks.Select(listElement, item);
                var row = ListChecks.Row(listElement, item);
                var text = ListChecks.CellPart<TextBlock>(row, "NameText");
                var p = text.TranslatePoint(new Point(4, text.ActualHeight / 2), listElement);
                var starts = fileList.DragStarts;
                fileList.DragDropOverride = _ =>
                {
                    dragProgress.Add(undo.History.InProgress);
                    return end();
                };
                try
                {
                    fileList.PressLeft(listElement.InputHitTest(p) as DependencyObject, p, 1, ModifierKeys.None);
                    fileList.MoveLeft(new Point(p.X + dx, p.Y + dy), leftPressed: true);
                    fileList.ReleaseLeft(new Point(p.X + dx, p.Y + dy));
                }
                catch (InvalidOperationException ex)
                {
                    // 差し替えが投げた形 (36b) で、製品が受けずに外へ出した: 控えて主張に回す
                    dragEscaped.Add(ex.Message);
                }
                finally
                {
                    fileList.DragDropOverride = null;
                }
                Isolation.Check(fileList.DragStarts == starts + 1, $"(36) ドラッグが始まった ({fileList.DragStarts - starts} 回)");
            }
            Blocked("36 ドラッグ (落とされた)", () => Drag(() => new DragOutcome(DragDropEffects.Move, Dropped: true, Unknown: false)), MarkerReason.Drag);
            Blocked("36 ドラッグ (分からない)", () => Drag(() => new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true)), MarkerReason.Drag);
            Allowed("36 ドラッグ (取りやめた)", () => Drag(() => new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: false)));
            var count36 = 0;
            Blocked("36 TND Finder の中へ落とした", () =>
            {
                var before = undo.History.Count;
                Drag(() =>
                {
                    // 落とした先は TND Finder のドロップ先 (同じドラッグの中で、シェルへ渡す直前の知らせが来る)
                    undo.ShellDropping(dir);
                    return new DragOutcome(DragDropEffects.Move, Dropped: true, Unknown: false);
                });
                count36 = undo.History.Count - before;
            }, MarkerReason.Drag);
            Isolation.Check(count36 == 1 && dragProgress.Count == 4 && dragProgress.All(p => p),
                $"(36) TND Finder の中へ落としたドラッグで増えた印 {count36} 個 (期待 1)、ドラッグの間は進行中 ({string.Join(" / ", dragProgress)})");

            // ---- (36b) ドラッグの途中で想定外の例外 (差し替えが投げた): 落とされたか分からないので印「ドラッグ」(席を捨てない)。例外は外へ出さない ----
            Blocked("36b ドラッグの途中で投げた", () => Drag(() => throw new InvalidOperationException("場面が作ったドラッグの途中の失敗")), MarkerReason.Drag);
            Isolation.Check(dragEscaped.Count == 0, $"(36b) ドラッグの例外は一覧の中で受けた (外へ出た {dragEscaped.Count} 回 {string.Join(" / ", dragEscaped)})");

            // ---- (37) 「新規作成 ▸ フォルダー」: シェルに実行させず、Ctrl+Shift+N と同じ記録が入る。名前の編集の待ちを二重に始めない ----
            var runs37 = shellRuns.Count;
            var count37 = undo.History.Count;
            ChooseInMenu(ShellContextMenuHost.NewFolderVerb, forItems: false);
            Ui.WaitUntil(() => undo.History.Top is { Kind: UndoKind.NewFolder } && !undo.History.InProgress, Wait);
            Isolation.Check(undo.History.Top is { Kind: UndoKind.NewFolder, FirstName: "新しいフォルダー", Items.Count: 1 } && shellRuns.Count == runs37 && !list.IsExpectingNewItem,
                $"(37) 「新規作成 ▸ フォルダー」: 先頭は新しいフォルダーの記録 ({Describe(undo.History.Top)})、シェルの実行 {shellRuns.Count - runs37} 回 (期待 0)、" +
                $"「増えた項目」の待ちは始めない ({!list.IsExpectingNewItem})");
            // 最後の直しの Y1: メニューの側が、余分な印を入れていない (増えたのは新しいフォルダーの記録の 1 件だけ)
            Isolation.Check(undo.History.Count == count37 + 1,
                $"(37) 履歴の件数 {count37} → {undo.History.Count} (期待 1 件だけ増える)");
            foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
            {
                list.CancelRename(item);
            }
            if (undo.History.Top is { Kind: UndoKind.NewFolder } nf)
            {
                undo.History.Remove(nf.Id);
            }

            // ---- (38) verb が空 (名前を取れない項目): 印を入れる ----
            Blocked("38 何もない所のメニューの verb 空", () => ChooseInMenu("", forItems: false), MarkerReason.ShellMenu);

            // ---- (39) 最後の直しの X1: シェルへ渡したあとに想定外の例外で終わった操作は、席を捨てずに印「確かめられない」を入れる ----
            // 差し替えの記録の値 (UndoForHarness) を例外で終わらせる = シェルの操作の呼び出しが、渡したあとに投げた形。どの入口も、そのあとの Ctrl+Z は前の名前の変更を戻さない
            Task<IReadOnlyList<UndoItem>> Throws(string what, IReadOnlyList<string> paths, string kind) => what == kind
                ? Task.FromException<IReadOnlyList<UndoItem>>(new InvalidOperationException("場面が作った、シェルへ渡したあとの想定外の失敗"))
                : Task.FromResult(ItemsFor(what, paths, renameFrom));
            Blocked("39 名前の変更が投げた", () =>
            {
                attach = (what, paths) => Throws(what, paths, "rename");
                Finish(Rename(Draft, "報告書_投げる.txt"), "(39) 名前の変更");
                attach = null;
            }, MarkerReason.Unconfirmed);
            Blocked("39 Ctrl+Shift+N が投げた", () =>
            {
                attach = (what, paths) => Throws(what, paths, "create");
                Finish(list.NewFolderAsync(), "(39) Ctrl+Shift+N");
                attach = null;
            }, MarkerReason.Unconfirmed);
            foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
            {
                list.CancelRename(item);
            }
            Blocked("39 「+」のフォルダーが投げた", () =>
            {
                attach = (what, paths) => Throws(what, paths, "create");
                Finish(list.CreateItemAsync("投げるフォルダー", folder: true), "(39) 「+」のフォルダー");
                attach = null;
            }, MarkerReason.Unconfirmed);
            var node39 = new TreeNodeViewModel(tree, TreeNodeKind.Folder, Path.GetFileName(list.FolderParsingName!), list.FolderParsingName!, expandable: false);
            Blocked("39 ツリーの新しいフォルダーが投げた", () =>
            {
                attach = (what, paths) => Throws(what, paths, "create");
                Finish(tree.CreateFolderAsync(node39, "ツリーで投げるフォルダー"), "(39) ツリーの新しいフォルダー");
                attach = null;
            }, MarkerReason.Unconfirmed);
            var deleted39 = deleted.Count;
            Blocked("39 削除が投げた", () =>
            {
                attach = (what, paths) => Throws(what, paths, "delete");
                stub.AnswerYesOnce = true;
                Finish(list.DeleteItemsAsync(new[] { list.Items.First(i => i.Name == Estimate) }, permanent: false), "(39) 削除");
                stub.AnswerYesOnce = false;
                attach = null;
            }, MarkerReason.Unconfirmed);
            Isolation.Check(deleted.Count == deleted39 + 1, $"(39) 削除はシェルへ渡した (差し替えが控えた {deleted.Count - deleted39} 回)");
            // シェルへ渡す前に終わった削除 (確認で取りやめ) は、今までどおり何も入れない (見張り。(3) と同じ形)
            var count39 = undo.History.Count;
            stub.AnswerYesOnce = false;
            Finish(list.DeleteItemsAsync(new[] { list.Items.First(i => i.Name == Estimate) }, permanent: false), "(39) 削除 (取りやめ)");
            Isolation.Check(undo.History.Count == count39 && !undo.History.InProgress,
                $"(39) シェルへ渡す前に取りやめた削除は何も入れない (件数 {count39} → {undo.History.Count}、席 {undo.History.InProgress})");

            // ---- (40) 最後の直しの X1: 削除は、シェルの操作が返った直後に席を埋める (そのあとの知らせ・読み直しより前) ----
            // 対象のうち 1 つが確認のあとに無くなっていた削除: 「無くなっていたので外しました」の知らせの窓を出す時点で、もう記録が先頭に在る
            UndoRecord? atGoneNotice = null;
            var progressAtNotice = true;
            var goneName = "メモ_消える.txt";
            var gonePath = Path.Combine(dir, goneName);
            File.WriteAllBytes(gonePath, new byte[16]);
            list.Refresh();
            Ui.WaitUntil(() => list.Items.Any(i => i.Name == goneName), Wait);
            var goneItem = list.Items.FirstOrDefault(i => i.Name == goneName);
            var keepItem = list.Items.First(i => i.Name == Estimate);
            if (Isolation.Check(goneItem is not null, "(40) 前提: 消える項目が一覧に出た"))
            {
                stub.DuringNextConfirm = _ => File.Delete(gonePath);
                stub.DuringNextNotify = _ =>
                {
                    atGoneNotice = undo.History.Top;
                    progressAtNotice = undo.History.InProgress;
                };
                stub.AnswerYesOnce = true;
                Finish(list.DeleteItemsAsync(new[] { goneItem!, keepItem }, permanent: false), "(40) 一部が無くなっていた削除");
                stub.AnswerYesOnce = false;
                stub.DuringNextNotify = null;
                Isolation.Check(atGoneNotice is { Kind: UndoKind.Recycle } && !progressAtNotice,
                    $"(40) 知らせの窓を出した時点の先頭 {Describe(atGoneNotice)} (期待 削除の記録)、席 {progressAtNotice} (期待 埋まっている)");
                if (undo.History.Top is { Kind: UndoKind.Recycle } r40)
                {
                    undo.History.Remove(r40.Id);
                }
            }

            // ---- (41) Codex 5 Z5: シェルの操作を始めたあとに想定内の失敗で終わった (Failed・控えなし・FaultedAfterStart) → 席を捨てずに印「確かめられない」 ----
            // 結果は差し替えが作る (名前の変更は RenameResultOverrideForHarness、新規作成は CreateOverrideForHarness)。そのあとの Ctrl+Z は前の名前の変更を戻さない
            var createAsBefore = ops.CreateOverrideForHarness;
            void RenameEndsWith(ShellRenameResult result, string to)
            {
                ops.RenameResultOverrideForHarness = (_, _) => result;
                try
                {
                    Finish(Rename(Draft, to), "(41) 名前の変更");
                }
                finally
                {
                    ops.RenameResultOverrideForHarness = null;
                }
            }
            void CreateEndsWith(ShellOpResult result, Func<Task> create, string what)
            {
                ops.CreateOverrideForHarness = (_, _, _) => result;
                try
                {
                    Finish(create(), what);
                }
                finally
                {
                    ops.CreateOverrideForHarness = createAsBefore;
                }
                foreach (var item in list.Items.Where(i => i.IsEditing).ToArray())
                {
                    list.CancelRename(item);
                }
            }
            var faultedRename = new ShellRenameResult(null, ShellFailure.None, ShellOpOutcome.Failed) { FaultedAfterStart = true };
            var faultedCreate = new ShellOpResult(ShellOpOutcome.Failed, null) { FaultedAfterStart = true };
            Blocked("41 名前の変更 (始めたあとに失敗)", () => RenameEndsWith(faultedRename, "報告書_始めたあと.txt"), MarkerReason.Unconfirmed);
            Blocked("41 Ctrl+Shift+N (始めたあとに失敗)", () => CreateEndsWith(faultedCreate, () => list.NewFolderAsync(), "(41) Ctrl+Shift+N"), MarkerReason.Unconfirmed);
            Blocked("41 「+」のフォルダー (始めたあとに失敗)", () => CreateEndsWith(faultedCreate, () => list.CreateItemAsync("始めたあとのフォルダー", folder: true), "(41) 「+」のフォルダー"),
                MarkerReason.Unconfirmed);
            Blocked("41 「+」のファイル (始めたあとに失敗)", () => CreateEndsWith(faultedCreate, () => list.CreateItemAsync("始めたあとのメモ.txt", folder: false), "(41) 「+」のファイル"),
                MarkerReason.Unconfirmed);
            var node41 = new TreeNodeViewModel(tree, TreeNodeKind.Folder, Path.GetFileName(list.FolderParsingName!), list.FolderParsingName!, expandable: false);
            Blocked("41 ツリーの新しいフォルダー (始めたあとに失敗)", () => CreateEndsWith(faultedCreate, () => tree.CreateFolderAsync(node41, "ツリーで始めたあとのフォルダー"), "(41) ツリー"),
                MarkerReason.Unconfirmed);
            // 見張り: FaultedAfterStart の立っていない失敗は、今までどおり席を捨てる (Ctrl+Z は前の名前の変更を戻す)
            Allowed("41 名前の変更 (失敗・始めたあとではない)", () => RenameEndsWith(faultedRename with { FaultedAfterStart = false }, "報告書_失敗.txt"));
            Allowed("41 Ctrl+Shift+N (失敗・始めたあとではない)", () => CreateEndsWith(faultedCreate with { FaultedAfterStart = false }, () => list.NewFolderAsync(), "(41) Ctrl+Shift+N (見張り)"));
            Allowed("41 「+」のファイル (失敗・始めたあとではない)",
                () => CreateEndsWith(faultedCreate with { FaultedAfterStart = false }, () => list.CreateItemAsync("失敗のメモ.txt", folder: false), "(41) 「+」のファイル (見張り)"));
            list.FolderVerbOverride = null;
            list.DelayOverride = null;
            list.ShowPropertiesOverride = null;

            Console.WriteLine($"  info 一覧のフォーカスの依頼 (差し込み口で控えた。本物のフォーカスは動かしていない) {listRequests.Count} 回");
            Isolation.CheckOffScreen(window, "元に戻すの後");
            context.Shoot(window);
        }
        finally
        {
            attach = null;
            list.ItemsApplied -= OnApplied;
            list.RecycleProbeOverride = null;
            stub.AnswerYesOnce = false;
            stub.DuringNextNotify = null;
            main.Settings.Features.StatusBar = statusBarWas;
            fileList.MenuCheckOverride = null;
            fileList.FallbackMenuOverride = null;
            fileList.ShellMenuOverride = null;
            fileList.DragDropOverride = null;
            list.FolderVerbOverride = null;
            list.DelayOverride = null;
            list.ShowPropertiesOverride = null;
            list.ReachabilityOverride = null;
            if (bgModel is not null)
            {
                main.Service.CloseTab(bgModel);
            }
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

    /// <summary>実行して 1 つ戻した、の結果 (行き先なし)。</summary>
    internal static UndoExecution Proceeded() =>
        new(new UndoDecision(UndoOutcome.Proceed, new[] { 0 }, new[] { UndoVerdict.Go }),
            new UndoReport(1, null, 0, new Dictionary<UndoVerdict, int>(), 0, 0, 0, 0, 0, Array.Empty<string>(), Array.Empty<string>(), null, 0));

    /// <summary>差し替えの結果に付ける架空の記録の値 (控えの番号・日時は作り物。戻す操作は差し替えなので読まれない)。</summary>
    internal static IReadOnlyList<UndoItem> ItemsFor(string what, IReadOnlyList<string> paths, IReadOnlyDictionary<string, string> renameFrom)
    {
        var stamp = new UndoStamp(new ItemId(1, 1, DateTimeOffset.UnixEpoch), false, 16, DateTimeOffset.UnixEpoch, null, null);
        var parent = new ItemId(1, 2, DateTimeOffset.UnixEpoch);
        return what switch
        {
            "rename" => paths.Select(p => new UndoItem(renameFrom.TryGetValue(p, out var from) ? from : p, p, stamp, parent)).ToArray(),
            "create" => paths.Select(p => new UndoItem(null, p, stamp with { IsDirectory = true, ChildNames = UndoStamp.EmptyChildNames }, null)).ToArray(),
            "delete" => paths.Select((p, i) => new UndoItem(p, $@"C:\$Recycle.Bin\S-1-5-21-0\$R{i:000000}{Path.GetExtension(p)}", stamp, parent)).ToArray(),
            _ => Array.Empty<UndoItem>(),
        };
    }

    internal static string Describe(UndoRecord? r) => r is null ? "なし" : $"{r.Kind}{(r.Marker is { } m ? "/" + m : "")} 「{r.FirstName}」 {r.Items.Count} 項目";
}
