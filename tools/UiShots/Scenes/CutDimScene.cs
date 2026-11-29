using System.Windows.Controls;
using System.Windows.Media;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Clipboard;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using TndFinder.Core.Theme;
using TndFinder.Core.Undo;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// cut-dim (N01、設計書 2026-11-21、計画の Task 2): 切り取った項目を、一覧で、隠し項目と同じ薄さで描く。
/// クリップボードには触れない: 開かずに読む値は、場面が持つ変数 <c>stamp</c> を <see cref="CutMarkService.StampOverride"/> で返す。
/// Ctrl+X / Ctrl+C のシェルの verb は <see cref="FileListViewModel.ItemsVerbOverride"/> で差し替え、その中で <c>stamp</c> の番号を進めて
/// 「verb がクリップボードに置いた」を作る。失敗の知らせの更新番号も差し替える (<see cref="FileListViewModel.ClipboardSequenceOverride"/>)。
/// 最初に、ハーネスのプロセスの隔離 (値の口の既定が「読めない」) を主張し、落ちたら何もせずに終わる。
/// 状態は ViewModel と一覧の選択 (ListView.SelectedItems) で作る (本物のフォーカス・合成入力は使わない)。
/// <para>
/// 計画の Task 3 ((12)〜(18)): 右クリックのシェルの項目は、本物のメニューを出さずに <see cref="TndFinder.App.Controls.FileListView.ShellMenuOverride"/> の中で
/// <c>ChooseShellItemForHarness</c> を呼ぶ (シェルに実行させる処理は、場面の手順を呼ぶだけ)。貼り付けは <c>undo-paste</c> と同じ差し替え
/// (<see cref="FileListViewModel.PlanOverride"/>・<see cref="FileListViewModel.TransferOverride"/>・<see cref="FileListViewModel.ClearClipboardOverride"/>・
/// <see cref="FileListViewModel.FolderVerbOverride"/>)。クリップボードが変わった知らせは、場面が自分の窓へ WM_CLIPBOARDUPDATE を送る (聞き手は登録しない)。
/// 場面が履歴に足した記録と切り取りの覚えは、終わりに外す。
/// </para>
/// </summary>
internal sealed class CutDimScene : IScene
{
    public string Name => "cut-dim";

    private const string FileA = "メモ.txt";
    private const string FileB = "手順書.pdf";
    private const string FileC = "予定表.csv";
    private const string FileD = "見積書.xlsx";
    private const string HiddenFile = "隠し設定.ini";
    private const string DocA = "議事録_20261105.docx";
    private const string DocB = "報告書_第2版.docx";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null, "切り取りの印: サービスがつながっている"))
        {
            return;
        }
        var marks = services!.CutMarks;

        // ---- (0) 隔離: ハーネスのプロセスでは、差し替えが無ければ値は「読めない」で、印は付かない ----
        // 先に、隔離の印・差し替えなし・聞き手なしを確かめる (ここまで Before()・On() を呼ばない。落ちたら何も読まずに終わる)
        var listener = context.Window.ClipboardListenerRegistered;
        if (!Isolation.Check(CutMarkService.IsolateForHarness && marks.StampOverride is null && !listener,
                $"(0) 隔離: IsolateForHarness {CutMarkService.IsolateForHarness}、差し替えなし ({marks.StampOverride is null})、クリップボードの知らせの聞き手は登録していない ({!listener})"))
        {
            return;
        }
        // 前の番号に 0 でない値を渡す: 隔離が効いていなければ、本物の値で印が付きうる形。値は読む (回数が 1 増える) が「読めない」なので印は付かない
        var reads0 = marks.StampReads;
        marks.On(ClipboardEvent.CutSucceeded, 5, new[] { Path.Combine(context.Fixture.Root, FileA) });
        if (!Isolation.Check(marks.StampReads == reads0 + 1 && marks.Mark is null,
                $"(0) 隔離: 前の番号 5 で切り取りの成功を渡しても印なし ({marks.Mark is null})、値を読んだ {marks.StampReads - reads0} 回 (期待 1。読めない値)"))
        {
            return;
        }

        var service = main.Service;
        var pane0 = main.ActiveGroup!.Panes[0];
        var pane1 = main.ActiveGroup!.Panes[1];
        var tab0 = pane0.ActiveTab!;
        var tab1 = pane0.Tabs.First(t => !ReferenceEquals(t, tab0));
        var root = context.Fixture.Root;
        var docs = context.Fixture.Documents;
        var vm = tab0.List!;
        var docsFound = pane1.ActiveTab?.List;
        if (!Isolation.Check(FileListViewModel.KeyOf(tab0.Model.IntendedPath!) == FileListViewModel.KeyOf(root)
                             && FileListViewModel.KeyOf(tab1.Model.IntendedPath!) == FileListViewModel.KeyOf(docs)
                             && docsFound is not null && FileListViewModel.KeyOf(docsFound.Path) == FileListViewModel.KeyOf(docs),
                "切り取りの印: 1 つ目のペインの表示中のタブが確認用のフォルダーの根、もう 1 つのタブと 2 つ目のペインが「02_文書」"))
        {
            return;
        }
        var docsVm = docsFound!;
        Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && vm.Items.Any(i => i.Name == HiddenFile), 5_000);
        Ui.WaitUntil(() => docsVm.IsActive && docsVm.Status is ListingStatus.Live && docsVm.Items.Any(i => i.Name == DocA), 5_000);
        var fileList = FileListOf(ViewOf(context, pane0));
        var listView = fileList.ListControl;
        var undo = services.UndoService;
        var moves = services.PasteMoves;
        var historyTop = undo.History.Top;
        var docsView = FileListOf(ViewOf(context, pane1)).ListControl;
        var savedMode = vm.Mode;
        var docsHome = docsVm.Path;

        var stamp = new ClipboardStamp(100, 0x5150, true, true);
        void Advance() => stamp = stamp with { Sequence = stamp.Sequence + 1 };
        marks.StampOverride = () => stamp;
        vm.ClipboardSequenceOverride = () => stamp.Sequence;
        docsVm.ClipboardSequenceOverride = () => stamp.Sequence;
        var aborted = false;

        bool Wait(Task task, string label)
        {
            if (Ui.WaitUntil(() => task.IsCompleted, 10_000))
            {
                return true;
            }
            Isolation.Abort($"切り取りの印 ({label}): 10 秒で終わらなかった (状態 {task.Status})");
            aborted = true;
            return false;
        }

        // Ctrl+X / Ctrl+C を、差し替えた verb で走らせる (verb は場面の手順 act を呼んでから result を返す)
        bool Verb(FileListViewModel list, bool cut, bool result, Action? act, string label, out string[] passed)
        {
            string[] seen = Array.Empty<string>();
            list.ItemsVerbOverride = (names, _) =>
            {
                seen = names;
                act?.Invoke();
                return Task.FromResult(result);
            };
            var task = list.CopyToClipboardAsync(cut);
            var ok = Wait(task, label);
            list.ItemsVerbOverride = null;
            passed = seen;
            Ui.Pump();
            return ok;
        }

        string CutNames(FileListViewModel list) => string.Join(" / ", list.Items.Where(i => i.IsCut).Select(i => i.Name));

        bool CutExactly(FileListViewModel list, params string[] names) =>
            list.Items.Where(i => i.IsCut).Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal)
                .SequenceEqual(names.OrderBy(n => n, StringComparer.Ordinal))
            && list.Items.All(i => i.IsDimmed == (i.IsCut || i.IsFaded));

        // 右クリックのシェルの項目 (1 つ目のペインの根の一覧。本物のメニューは出さない): メニューの係に口をつないだ所で、項目が選ばれた時と同じ振り分けを通す。
        // シェルに実行させる処理は、回数を数えて場面の手順 act を呼ぶだけ (本物の verb は走らない)
        bool Menu(string? verb, Action? act, string label, out int shellRuns, params string[] names)
        {
            var chosen = false;
            var runs = 0;
            fileList.MenuCheckOverride = _ => Task.FromResult(true);
            fileList.ShellMenuOverride = (host, _) =>
            {
                host.ChooseShellItemForHarness(verb, () =>
                {
                    runs++;
                    act?.Invoke();
                });
                chosen = true;
            };
            Select(listView, names.Select(n => Item(vm, n)).ToArray());
            fileList.ShowMenu(new System.Windows.Point(0, 0), forItems: true);
            var ok = Ui.WaitUntil(() => chosen, 5_000);
            fileList.MenuCheckOverride = null;
            fileList.ShellMenuOverride = null;
            listView.SelectedItems.Clear();
            Ui.Pump();
            shellRuns = runs;
            if (!ok)
            {
                Isolation.Abort($"切り取りの印 ({label}): 右クリックのメニューの係に口をつなぐ所まで来なかった");
                aborted = true;
            }
            return ok;
        }

        // 貼り付け (1 つ目のペインの根の一覧へ。undo-paste と同じ差し替え。差し替えの中では値を控えるだけ)
        var clears = new List<uint>();
        var clearAnswer = true;
        var transfers = 0;
        Func<TndFinder.Shell.PastePlan> plan = () => new TndFinder.Shell.PastePlan(PasteRoute.Nothing, null, null, CutMemoryVerdict.NoMemory);
        Action? verbAct = null;
        TndFinder.Shell.TransferRequest Request(params string[] names) => new(true, names.Select(n => Path.Combine(docs, n)).ToArray(), vm.FolderParsingName!,
            names.Select((_, i) => new ItemId(1, (UInt128)(700 + i), DateTimeOffset.UnixEpoch)).ToArray(), new ItemId(1, 990, DateTimeOffset.UnixEpoch),
            stamp.Sequence, vm.FolderParsingName!, new[] { new ItemId(1, 991, DateTimeOffset.UnixEpoch) });
        TndFinder.Shell.PastePlan OwnMove(TndFinder.Shell.TransferRequest request) =>
            new(PasteRoute.OwnMove, new ClipboardFiles(request.Sources, true, MoveEffect, request.ClipboardSequence), request, CutMemoryVerdict.NoMemory);
        void UsePasteSeams()
        {
            vm.PlanOverride = (_, _) => Task.FromResult(plan());
            vm.TransferOverride = r =>
            {
                transfers++;
                return Task.FromResult(new TndFinder.Shell.TransferResult(TndFinder.Shell.TransferOutcome.Done,
                    r.Sources.Select(s => new UndoItem(s, Path.Combine(r.Destination, Path.GetFileName(s)), Stamp, Parent)).ToArray(), 0, true, null));
            };
            vm.ClearClipboardOverride = s =>
            {
                clears.Add(s);
                return Task.FromResult(clearAnswer);
            };
            vm.FolderVerbOverride = (_, _, _) =>
            {
                verbAct?.Invoke();
                return Task.FromResult(new TndFinder.Shell.ShellPasteResult(true, Array.Empty<string>()));
            };
            vm.MoveRefreshOverride = _ => { };
            vm.DelayOverride = (_, _) => { };
            vm.IsWatchingOverride = _ => false;
        }
        Task? Paste(string label)
        {
            var task = vm.PasteAsync(link: false);
            return Wait(task, label) ? task : null;
        }

        try
        {
            // ---- (1) Ctrl+X の成功: 選んだ 2 つだけが切り取りの印に入る ----
            Select(listView, Item(vm, FileA), Item(vm, FileB));
            var version = marks.Version;
            if (!Verb(vm, cut: true, result: true, Advance, "(1)", out _))
            {
                return;
            }
            Isolation.Check(CutExactly(vm, FileA, FileB) && Item(vm, FileA).IsDimmed && Item(vm, FileB).IsDimmed,
                $"(1) Ctrl+X の成功: 「{FileA}」「{FileB}」だけが IsCut・IsDimmed (IsCut: {CutNames(vm)})");
            Isolation.Check(marks.Version == version + 1 && marks.Mark is { Count: 2 } && marks.Mark.Sequence == stamp.Sequence,
                $"(1) 印の通し番号が 1 つ進む ({version} → {marks.Version})、印は 2 個で今の番号 ({marks.Mark?.Count} 個、番号 {marks.Mark?.Sequence} / {stamp.Sequence})");

            // ---- (2) 見た目: 5 つの表示形式 (4 つの型紙) で、切り取った行は隠し属性の行と同じ薄さ ----
            listView.SelectedItems.Clear();
            Ui.Pump();
            foreach (var (mode, part) in new[]
                     {
                         (ViewMode.Details, "details"), (ViewMode.List, "list"), (ViewMode.Icons, "icons"),
                         (ViewMode.SmallIcons, "small"), (ViewMode.Tiles, "tiles"),
                     })
            {
                vm.SetMode(mode);
                Ui.WaitFor(300);
                var cells = mode is ViewMode.Details or ViewMode.List;
                Image IconOf(FileItemViewModel item) => cells ? CellPart<Image>(Row(listView, item), "NameIcon") : Descendants<Image>(Row(listView, item)).First(i => i.Name == "TileIcon");
                TextBlock NameOf(FileItemViewModel item) => cells ? CellPart<TextBlock>(Row(listView, item), "NameText") : Descendants<TextBlock>(Row(listView, item)).First(t => t.Name == "TileName");
                var hiddenName = NameOf(Item(vm, HiddenFile)).Foreground;
                foreach (var name in new[] { FileA, FileB })
                {
                    var icon = IconOf(Item(vm, name));
                    var text = NameOf(Item(vm, name));
                    Isolation.Check(Math.Abs(icon.Opacity - DesignTokens.FadedIconOpacity) < 0.001 && SameColor(text.Foreground, hiddenName),
                        $"(2) {part}: 切り取った「{name}」のアイコン {icon.Opacity} (期待 {DesignTokens.FadedIconOpacity})、名前 {Describe(text.Foreground)} = 隠し属性の行の名前 {Describe(hiddenName)}");
                }
                var plainIcon = IconOf(Item(vm, FileC));
                var plainText = NameOf(Item(vm, FileC));
                Isolation.Check(Math.Abs(plainIcon.Opacity - 1) < 0.001 && Is(plainText.Foreground, "Tnd.Text1"),
                    $"(2) {part}: 切り取っていない「{FileC}」のアイコン {plainIcon.Opacity} (期待 1)、名前 {Describe(plainText.Foreground)} (期待 Text1)");
                context.Shoot(part);
            }

            // (2) の続き (詳細表示): ホバーと選択行でも、切り取った行は隠し属性の行と同じ。ホバーはハーネス用の ListRow.ShowHover (本物のマウスは使わない)
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);
            {
                var cutRow = Row(listView, Item(vm, FileA));
                var hiddenRow = Row(listView, Item(vm, HiddenFile));
                TndFinder.App.Controls.ListRow.SetShowHover(cutRow, true);
                TndFinder.App.Controls.ListRow.SetShowHover(hiddenRow, true);
                Ui.WaitFor(150);
                var hoverIcon = CellPart<Image>(cutRow, "NameIcon").Opacity;
                var hoverCut = CellPart<TextBlock>(cutRow, "NameText").Foreground;
                var hoverHidden = CellPart<TextBlock>(hiddenRow, "NameText").Foreground;
                Isolation.Check(Math.Abs(hoverIcon - DesignTokens.FadedIconOpacity) < 0.001 && SameColor(hoverCut, hoverHidden),
                    $"(2) details のホバー: 切り取った「{FileA}」のアイコン {hoverIcon} (期待 {DesignTokens.FadedIconOpacity})、名前 {Describe(hoverCut)} = ホバー中の隠し属性の行 {Describe(hoverHidden)}");
                context.Shoot("details-hover");
                TndFinder.App.Controls.ListRow.SetShowHover(cutRow, false);
                TndFinder.App.Controls.ListRow.SetShowHover(hiddenRow, false);
                Ui.WaitFor(150);

                Select(listView, Item(vm, HiddenFile));
                Ui.WaitFor(150);
                var selectedHidden = CellPart<TextBlock>(Row(listView, Item(vm, HiddenFile)), "NameText").Foreground;
                Select(listView, Item(vm, FileA));
                Ui.WaitFor(150);
                var selectedIcon = CellPart<Image>(Row(listView, Item(vm, FileA)), "NameIcon").Opacity;
                var selectedCut = CellPart<TextBlock>(Row(listView, Item(vm, FileA)), "NameText").Foreground;
                Isolation.Check(Math.Abs(selectedIcon - DesignTokens.FadedIconOpacity) < 0.001 && SameColor(selectedCut, selectedHidden),
                    $"(2) details の選択行: 切り取った「{FileA}」のアイコン {selectedIcon} (期待 {DesignTokens.FadedIconOpacity})、名前 {Describe(selectedCut)} = 選択した隠し属性の行 {Describe(selectedHidden)}");
                context.Shoot("details-selected");
                listView.SelectedItems.Clear();
                Ui.Pump();
            }
            vm.SetMode(savedMode);
            Ui.WaitFor(300);

            // ---- (3) Ctrl+C の成功: 印なし ----
            Select(listView, Item(vm, FileC));
            if (!Verb(vm, cut: false, result: true, Advance, "(3)", out _))
            {
                return;
            }
            Isolation.Check(marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(3) Ctrl+C の成功: 印なし ({marks.Mark is null})、IsCut の項目なし ({CutNames(vm)})");

            // ---- (4) 切り取り A → 切り取り B: B だけ ----
            Select(listView, Item(vm, FileA));
            if (!Verb(vm, cut: true, result: true, Advance, "(4) A", out _))
            {
                return;
            }
            Select(listView, Item(vm, FileB));
            if (!Verb(vm, cut: true, result: true, Advance, "(4) B", out _))
            {
                return;
            }
            Isolation.Check(CutExactly(vm, FileB), $"(4) 切り取り A → B: 「{FileB}」だけ (IsCut: {CutNames(vm)})");

            // ---- (5) Ctrl+X の失敗: 番号が進んでいなければ前の印が残る。番号だけ進めた失敗では印なし ----
            Select(listView, Item(vm, FileC));
            if (!Verb(vm, cut: true, result: false, null, "(5) 失敗", out _))
            {
                return;
            }
            Isolation.Check(CutExactly(vm, FileB), $"(5) Ctrl+X の失敗 (番号は進まない): 前の印「{FileB}」が残る (IsCut: {CutNames(vm)})");
            if (!Verb(vm, cut: true, result: false, Advance, "(5) 番号だけ進めた失敗", out _))
            {
                return;
            }
            Isolation.Check(marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(5) Ctrl+X の失敗 (番号だけ進めた): 印なし ({marks.Mark is null}、IsCut: {CutNames(vm)})");

            // ---- (6) Review Focus 3: verb を待っている間に選択が変わっても、印は verb に渡した項目に付く ----
            Select(listView, Item(vm, FileA));
            if (!Verb(vm, cut: true, result: true, () =>
                {
                    Select(listView, Item(vm, FileC));
                    Advance();
                }, "(6)", out var passed6))
            {
                return;
            }
            Isolation.Check(CutExactly(vm, FileA) && vm.SelectedItems.Count == 1 && vm.SelectedItems[0].Name == FileC && passed6.Length == 1,
                $"(6) 待っている間に選択を「{FileC}」へ: 印は verb に渡した「{FileA}」(IsCut: {CutNames(vm)}、今の選択 {string.Join(" / ", vm.SelectedItems.Select(i => i.Name))})");

            // ---- (9) 隠し属性の項目を切り取る: IsFaded・IsCut・IsDimmed。印を消すと IsDimmed は隠し属性で残る ----
            Select(listView, Item(vm, HiddenFile));
            if (!Verb(vm, cut: true, result: true, Advance, "(9)", out _))
            {
                return;
            }
            var hidden = Item(vm, HiddenFile);
            Isolation.Check(hidden is { IsFaded: true, IsCut: true, IsDimmed: true },
                $"(9) 隠し属性の項目を切り取った: IsFaded {hidden.IsFaded}、IsCut {hidden.IsCut}、IsDimmed {hidden.IsDimmed}");
            marks.On(ClipboardEvent.Emptied);
            Ui.Pump();
            Isolation.Check(hidden is { IsFaded: true, IsCut: false, IsDimmed: true } && marks.Mark is null,
                $"(9) 印を消した: IsCut {hidden.IsCut}、IsDimmed {hidden.IsDimmed} (隠し属性のまま true)");

            // ---- (10) 印が無いときの見直しは、値を読まない ----
            var reads = marks.StampReads;
            marks.On(ClipboardEvent.ClipboardUpdated);
            marks.On(ClipboardEvent.PasteFinished);
            Isolation.Check(marks.Mark is null && marks.StampReads == reads,
                $"(10) 印なしで「クリップボードが変わった」「貼り付けが終わった」: 値を読んでいない ({reads} → {marks.StampReads})");
            listView.SelectedItems.Clear();
            Ui.Pump();

            // ---- (7) 別のペインで切り取る → 同じフォルダーを見ている別のタブでも IsCut。フォルダーを移って戻っても IsCut ----
            Select(docsView, Item(docsVm, DocA), Item(docsVm, DocB));
            if (!Verb(docsVm, cut: true, result: true, Advance, "(7)", out _))
            {
                return;
            }
            Isolation.Check(CutExactly(docsVm, DocA, DocB), $"(7) 2 つ目のペインで切り取った (IsCut: {CutNames(docsVm)})");
            service.ActivateTab(tab1.Model);
            Ui.WaitUntil(() => tab1.List is { IsActive: true, Status: ListingStatus.Live } l && l.Items.Any(i => i.Name == DocA), 10_000);
            Ui.WaitFor(300);
            var tab1Vm = tab1.List!;
            Isolation.Check(CutExactly(tab1Vm, DocA, DocB),
                $"(7) 同じフォルダーを見ている 1 つ目のペインの別のタブでも IsCut (IsCut: {CutNames(tab1Vm)})");
            docsView.SelectedItems.Clear();
            Ui.Pump();
            service.Navigate(pane1.ActiveTab!.Model, root);
            Ui.WaitUntil(() => docsVm.IsActive && docsVm.Status is ListingStatus.Live && FileListViewModel.KeyOf(docsVm.Path) == FileListViewModel.KeyOf(root)
                               && docsVm.Items.Any(i => i.Name == HiddenFile), 10_000);
            Ui.WaitFor(300);
            service.Navigate(pane1.ActiveTab!.Model, docs);
            Ui.WaitUntil(() => docsVm.IsActive && docsVm.Status is ListingStatus.Live && FileListViewModel.KeyOf(docsVm.Path) == FileListViewModel.KeyOf(docs)
                               && docsVm.Items.Any(i => i.Name == DocA), 10_000);
            Ui.WaitFor(300);
            Isolation.Check(CutExactly(docsVm, DocA, DocB),
                $"(7) フォルダーを移って戻っても IsCut (IsCut: {CutNames(docsVm)})");

            // ---- (8) Review Focus 2: 一覧が見えていない間に印が変わる → 見えた時に今の印と同じに当て直す ----
            service.ActivateTab(tab0.Model);
            Ui.WaitUntil(() => vm.IsActive && vm.Status is ListingStatus.Live && vm.Items.Any(i => i.Name == FileD), 10_000);
            Ui.WaitFor(300);
            Select(listView, Item(vm, FileD));
            if (!Verb(vm, cut: true, result: true, Advance, "(8) 根で切り取る", out _))
            {
                return;
            }
            listView.SelectedItems.Clear();
            Ui.Pump();
            Isolation.Check(CutExactly(vm, FileD), $"(8) 根で「{FileD}」を切り取った (IsCut: {CutNames(vm)})");
            service.ActivateTab(tab1.Model);
            Ui.WaitUntil(() => !vm.IsActive && tab1Vm.IsActive, 10_000);
            Ui.WaitFor(300);
            marks.On(ClipboardEvent.Emptied);
            Ui.Pump();
            Select(docsView, Item(docsVm, DocA));
            if (!Verb(docsVm, cut: true, result: true, Advance, "(8) 隠している間に付け直す", out _))
            {
                return;
            }
            docsView.SelectedItems.Clear();
            Ui.Pump();
            if (!Item(vm, FileD).IsCut)
            {
                Isolation.Warn("(8) 根の一覧を隠している間に、すでに当て直されていた (見えた時の当て直しを確かめていない)");
            }
            // 表示した直後 (一覧の読み直しの反映を待たずに) 見る: Activate での当て直しを、読み直しの反映 (Apply) と分けて確かめる
            service.ActivateTab(tab0.Model);
            Isolation.Check(vm.IsActive && vm.Items.All(i => !i.IsCut) && vm.Items.All(i => i.IsDimmed == i.IsFaded),
                $"(8) 根の一覧を表示した直後 (反映の前): 今の印 (「{DocA}」) と同じく、根の項目は IsCut でない (表示中 {vm.IsActive}、IsCut: {CutNames(vm)})");
            Ui.WaitUntil(() => vm.Status is ListingStatus.Live, 10_000);
            Ui.WaitFor(300);
            Isolation.Check(vm.Items.All(i => !i.IsCut) && CutExactly(docsVm, DocA),
                $"(8) 読み直しの反映のあとも同じ (根: {CutNames(vm)}、2 つ目のペイン: {CutNames(docsVm)})");

            // ---- (12) 右クリックの「切り取り」(シェルの実行が番号を進める) → メニューを出した項目が IsCut ----
            if (!Menu("cut", Advance, "(12)", out var runs12, FileC))
            {
                return;
            }
            Isolation.Check(runs12 == 1 && CutExactly(vm, FileC) && marks.Mark is { Count: 1 } m12 && m12.Sequence == stamp.Sequence && docsVm.Items.All(i => !i.IsCut),
                $"(12) 右クリックの cut: シェルの実行 {runs12} 回、「{FileC}」だけが IsCut (根: {CutNames(vm)}、2 つ目のペイン: {CutNames(docsVm)})、印の番号 {marks.Mark?.Sequence} / {stamp.Sequence}");

            // ---- (12) の続き: アプリの側へ回す項目 (名前の変更) では、シェルに実行させないので、印は見直さない (値を読まない・前の印が残る) ----
            var reads12 = marks.StampReads;
            var focusWas = fileList.FocusRequestOverride;
            var renameFocusWas = fileList.FocusRenameBoxOverride;
            fileList.FocusRequestOverride = (_, _) => { };
            fileList.FocusRenameBoxOverride = _ => { };
            var menuRename = Menu("rename", null, "(12) 名前の変更", out var runs12r, FileA);
            var editing12 = Item(vm, FileA).IsEditing;
            vm.CancelRename(Item(vm, FileA));
            Ui.Pump();
            fileList.FocusRequestOverride = focusWas;
            fileList.FocusRenameBoxOverride = renameFocusWas;
            if (!menuRename)
            {
                return;
            }
            Isolation.Check(runs12r == 0 && editing12 && CutExactly(vm, FileC) && marks.StampReads == reads12,
                $"(12) 右クリックの「名前の変更」(アプリの側へ回す): シェルの実行 {runs12r} 回、名前の編集に入った ({editing12})、印「{FileC}」が残る (IsCut: {CutNames(vm)})、値を読んだ {marks.StampReads - reads12} 回 (期待 0)");

            // ---- (13) Review Focus 1: 右クリックの「切り取り」で、シェルの実行が何もしない (番号が進まない) → 新しい項目は薄くならず、前の印も消える
            // (シェルがあとから置く作りだった場合に、もう切り取っていない前の項目が薄いまま残らないように。設計書 4.2 の表の下の理由) ----
            var reads13 = marks.StampReads;
            if (!Menu("cut", null, "(13)", out var runs13, FileA))
            {
                return;
            }
            Isolation.Check(runs13 == 1 && marks.Mark is null && vm.Items.All(i => !i.IsCut) && !Item(vm, FileA).IsDimmed && marks.StampReads == reads13 + 1,
                $"(13) 右クリックの cut (番号が進まない): 「{FileA}」は薄くならず、前の印「{FileC}」も消える (印なし {marks.Mark is null}、IsCut: {CutNames(vm)})、値を読んだ {marks.StampReads - reads13} 回 (期待 1)");

            // ---- (14) 右クリックの「コピー」→ 番号を進めても、進めなくても印なし。値は読まない ----
            Select(listView, Item(vm, FileC));
            if (!Verb(vm, cut: true, result: true, Advance, "(14) 先に切り取る", out _))
            {
                return;
            }
            if (!Menu("copy", Advance, "(14) 番号を進める", out var runs14, FileB))
            {
                return;
            }
            Isolation.Check(runs14 == 1 && marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(14) 右クリックの copy (番号を進める): 印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");
            Select(listView, Item(vm, FileC));
            if (!Verb(vm, cut: true, result: true, Advance, "(14) もう一度切り取る", out _))
            {
                return;
            }
            var reads14 = marks.StampReads;
            if (!Menu("copy", null, "(14) 番号を進めない", out var runs14b, FileB))
            {
                return;
            }
            Isolation.Check(runs14b == 1 && marks.Mark is null && vm.Items.All(i => !i.IsCut) && marks.StampReads == reads14,
                $"(14) 右クリックの copy (番号を進めない): 印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}、値を読んだ {marks.StampReads - reads14} 回 (期待 0)");

            // ---- (15) 右クリックの、名前の無い項目 (verb null): 番号を進めたら印なし。進めなければ印が残る ----
            Select(listView, Item(vm, FileA));
            if (!Verb(vm, cut: true, result: true, Advance, "(15) 先に切り取る", out _))
            {
                return;
            }
            if (!Menu(null, Advance, "(15) 番号を進める", out var runs15a, FileB))
            {
                return;
            }
            Isolation.Check(runs15a == 1 && marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(15) 名前の無い項目 (番号を進める): 印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");
            Select(listView, Item(vm, FileA));
            if (!Verb(vm, cut: true, result: true, Advance, "(15) もう一度切り取る", out _))
            {
                return;
            }
            var reads15 = marks.StampReads;
            if (!Menu(null, null, "(15) 番号を進めない", out var runs15b, FileB))
            {
                return;
            }
            Isolation.Check(runs15b == 1 && CutExactly(vm, FileA) && marks.StampReads == reads15 + 1,
                $"(15) 名前の無い項目 (番号を進めない): 印「{FileA}」が残る (IsCut: {CutNames(vm)})、値を読んだ {marks.StampReads - reads15} 回 (期待 1)");

            // ---- (16) クリップボードが変わった知らせ (場面が自分の窓へ WM_CLIPBOARDUPDATE を送る): 持ち主が同じなら残る (番号は今の番号へ)、持ち主が変われば消える ----
            Advance();
            Probe.Send(context.Window, WmClipboardUpdate, IntPtr.Zero, IntPtr.Zero);
            Ui.Pump();
            Isolation.Check(CutExactly(vm, FileA) && marks.Mark is { } m16 && m16.Sequence == stamp.Sequence,
                $"(16) 知らせ (番号が進み、持ち主は同じ): 印が残り、印の番号が今の番号 ({marks.Mark?.Sequence} / {stamp.Sequence})、IsCut: {CutNames(vm)}");
            stamp = stamp with { Sequence = stamp.Sequence + 1, Owner = 0x6160 };
            Probe.Send(context.Window, WmClipboardUpdate, IntPtr.Zero, IntPtr.Zero);
            Ui.Pump();
            Isolation.Check(marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(16) 知らせ (持ち主が変わった): 印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");
            stamp = stamp with { Owner = 0x5150 };

            // ---- (17) 貼り付けの終わり: 自前の移動が全部移って「空にした」→ 印なし。何もしない道・シェルの道 (番号が進み、持ち主は同じ) → 印が残り、番号は今の番号 ----
            UsePasteSeams();
            Select(listView, Item(vm, FileD));
            if (!Verb(vm, cut: true, result: true, Advance, "(17) 切り取る", out _))
            {
                return;
            }
            listView.SelectedItems.Clear();
            Ui.Pump();
            var request17 = Request(DocA);
            plan = () => OwnMove(request17);
            clearAnswer = true;
            var clears17 = clears.Count;
            var transfers17 = transfers;
            if (Paste("(17) 自前の移動") is null)
            {
                return;
            }
            Ui.Pump();
            Isolation.Check(transfers == transfers17 + 1 && clears.Count == clears17 + 1 && undo.History.Top is { Kind: UndoKind.Move }
                            && marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(17) 自前の移動で全部移り、空にした: 転送 {transfers - transfers17} 回、空にする口 {clears.Count - clears17} 回、先頭 {undo.History.Top?.Kind}、印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");

            Select(listView, Item(vm, FileD));
            if (!Verb(vm, cut: true, result: true, Advance, "(17) 何もしない道の前に切り取る", out _))
            {
                return;
            }
            listView.SelectedItems.Clear();
            Ui.Pump();
            // 道を決める口が読んで番号が進んだ形 (持ち主は同じ)
            plan = () =>
            {
                Advance();
                return new TndFinder.Shell.PastePlan(PasteRoute.Nothing, null, null, CutMemoryVerdict.NoMemory);
            };
            if (Paste("(17) 何もしない道") is null)
            {
                return;
            }
            Ui.Pump();
            Isolation.Check(CutExactly(vm, FileD) && marks.Mark is { } m17n && m17n.Sequence == stamp.Sequence,
                $"(17) 何もしない道: 印が残り、印の番号が今の番号 ({marks.Mark?.Sequence} / {stamp.Sequence})、IsCut: {CutNames(vm)}");

            plan = () => new TndFinder.Shell.PastePlan(PasteRoute.Shell, null, null, CutMemoryVerdict.NoMemory);
            verbAct = Advance;
            var transfers17s = transfers;
            if (Paste("(17) シェルの道") is null)
            {
                return;
            }
            verbAct = null;
            Ui.Pump();
            Isolation.Check(transfers == transfers17s && undo.History.Top is { Kind: UndoKind.Marker, Marker: MarkerReason.ShellPaste }
                            && CutExactly(vm, FileD) && marks.Mark is { } m17s && m17s.Sequence == stamp.Sequence,
                $"(17) シェルの道: 先頭は印「貼り付け」({undo.History.Top?.Kind} {undo.History.Top?.Marker})、印が残り、印の番号が今の番号 ({marks.Mark?.Sequence} / {stamp.Sequence})、IsCut: {CutNames(vm)}");

            // ---- (18) Review Focus 4: 自前の移動の終わりに、値を読む口が例外を出す → 貼り付けの帳簿は今までどおり済み、印は消える。知らせの窓は増えない ----
            var request18 = Request(DocB);
            plan = () => OwnMove(request18);
            clearAnswer = false;
            var clears18 = clears.Count;
            var notices18 = HarnessDialogs.Instance.Notices.Count;
            marks.StampOverride = () => throw new InvalidOperationException("場面が作った、開かずに読む値の読みの失敗");
            var t18 = Paste("(18) 値の口が投げる");
            marks.StampOverride = () => stamp;
            if (t18 is null)
            {
                return;
            }
            Ui.Pump();
            Isolation.Check(t18.IsCompletedSuccessfully && undo.History.Top is { Kind: UndoKind.Move, FirstName: DocB } && !undo.History.InProgress,
                $"(18) 貼り付けは投げずに終わり ({t18.Status})、席は埋まった (先頭 {undo.History.Top?.Kind} 「{undo.History.Top?.FirstName}」、席 {undo.History.InProgress})");
            Isolation.Check(moves.Memory is { } mem18 && mem18.Sequence == request18.ClipboardSequence && clears.Count == clears18 + 1 && clears[^1] == request18.ClipboardSequence,
                $"(18) 切り取りの覚えが在り ({moves.Memory?.Sequence} / {request18.ClipboardSequence})、空にする口は今までどおり 1 回 ({clears.Count - clears18} 回)");
            Isolation.Check(marks.Mark is null && vm.Items.All(i => !i.IsCut) && HarnessDialogs.Instance.Notices.Count == notices18,
                $"(18) 印は消えた ({marks.Mark is null}、IsCut: {CutNames(vm)})、知らせの窓は増えない ({HarnessDialogs.Instance.Notices.Count - notices18} 件)");
            moves.Forget();

            // ---- (19)〜(23) 0.3.1 P04: 一覧の Esc で、切り取りを取りやめる ----
            // キーは、一覧の行へ PreviewKeyDown を流す (合成入力ではない。フォーカスも動かさない)。空にする口の差し替えは、呼ばれた番号を控え、clearRule の答えを返す
            System.Windows.Input.KeyEventArgs Esc(System.Windows.UIElement target) => EscWith(target, repeat: false)!;
            // repeat: キーの繰り返しの出来事にする (公開のコンストラクターでは立てられないので、WPF の内部の SetRepeat を呼ぶ。立てられなければ流さずに null)
            System.Windows.Input.KeyEventArgs? EscWith(System.Windows.UIElement target, bool repeat)
            {
                var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(context.Window)!, 0, System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
                };
                if (repeat)
                {
                    typeof(System.Windows.Input.KeyEventArgs).GetMethod("SetRepeat",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(args, new object[] { true });
                    if (!args.IsRepeat)
                    {
                        return null;
                    }
                }
                target.RaiseEvent(args);
                Ui.Pump();
                return args;
            }
            var escClears = new List<uint>();
            Func<uint, bool> clearRule = _ => false;
            vm.ClearClipboardOverride = s =>
            {
                escClears.Add(s);
                return Task.FromResult(clearRule(s));
            };
            bool CutFor(string name, string label)
            {
                Select(listView, Item(vm, name));
                var ok = Verb(vm, cut: true, result: true, Advance, label, out _);
                listView.SelectedItems.Clear();
                Ui.Pump();
                return ok;
            }

            // (19) 空にできた → 印が消え、薄い表示が戻る。空にする口は印の番号で 1 回
            if (!CutFor(FileA, "(19) 切り取る"))
            {
                return;
            }
            var mark19 = marks.Mark?.Sequence ?? 0;
            clearRule = s => s == mark19;
            var e19 = Esc(Row(listView, Item(vm, FileA)));
            Ui.WaitUntil(() => marks.Mark is null, 2_000);
            Isolation.Check(e19.Handled && escClears.SequenceEqual(new[] { mark19 }) && mark19 != 0 && marks.Mark is null && !Item(vm, FileA).IsCut,
                $"(19) Esc (空にできた): 処理済み {e19.Handled}、空にする口 {escClears.Count} 回 (番号 {string.Join(", ", escClears)} / 印 {mark19})、印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");

            // (20) 空にできなかった、値は「番号も持ち主も前のまま」→ 印は残る (薄いまま)
            if (!CutFor(FileA, "(20) 切り取る"))
            {
                return;
            }
            clearRule = _ => false;
            var c20 = escClears.Count;
            var e20 = Esc(Row(listView, Item(vm, FileA)));
            Isolation.Check(e20.Handled && escClears.Count == c20 + 1 && CutExactly(vm, FileA) && marks.Mark is not null,
                $"(20) Esc (空にできない、前のまま): 処理済み {e20.Handled}、空にする口 {escClears.Count - c20} 回 (期待 1)、印が残る (IsCut: {CutNames(vm)})");

            // (21) 値は「持ち主が変わった (番号も進んだ)」→ 空にする口は呼ばない (0.3.3。Codex 6 の指摘 4。0.3.2 までは呼んでいた)。印は見直しで消える
            stamp = stamp with { Sequence = stamp.Sequence + 1, Owner = 0x6160 };
            var c21 = escClears.Count;
            var e21 = Esc(Row(listView, Item(vm, FileA)));
            stamp = stamp with { Owner = 0x5150 };
            Isolation.Check(e21.Handled && escClears.Count == c21 && marks.Mark is null && vm.Items.All(i => !i.IsCut),
                $"(21) Esc (持ち主が変わった): 処理済み {e21.Handled}、空にする口 {escClears.Count - c21} 回 (期待 0)、印なし ({marks.Mark is null})、IsCut: {CutNames(vm)}");

            // (22) 見張り: 印が無いときの Esc は、空にする口を呼ばず、処理済みにしない (前の段の結果に頼らず、印を消してから)
            marks.On(ClipboardEvent.Emptied);
            Ui.Pump();
            var c22 = escClears.Count;
            var e22 = Esc(Row(listView, Item(vm, FileC)));
            Isolation.Check(!e22.Handled && escClears.Count == c22 && marks.Mark is null,
                $"(22) 見張り: 印なしの Esc: 処理済み {e22.Handled} (期待 False)、空にする口 {escClears.Count - c22} 回 (期待 0)");

            // (22) の続き 見張り: 名前の編集中の Esc は、編集を取りやめるだけ (印は残り、空にする口は呼ばない)
            if (!CutFor(FileB, "(22) 切り取る"))
            {
                return;
            }
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);
            var focusWas22 = fileList.FocusRequestOverride;
            var renameFocusWas22 = fileList.FocusRenameBoxOverride;
            fileList.FocusRequestOverride = (_, _) => { };
            fileList.FocusRenameBoxOverride = _ => { };
            var editItem = Item(vm, FileA);
            vm.BeginRename(editItem);
            Ui.WaitFor(400);
            var box22 = Descendants<TextBox>(Row(listView, editItem)).FirstOrDefault(t => t.Name == "RenameBox");
            var editing22 = editItem.IsEditing && box22 is not null;
            var c22r = escClears.Count;
            var e22r = box22 is not null ? Esc(box22) : null;
            var cancelled22 = !editItem.IsEditing;
            if (editItem.IsEditing)
            {
                vm.CancelRename(editItem);
                Ui.Pump();
            }
            fileList.FocusRequestOverride = focusWas22;
            fileList.FocusRenameBoxOverride = renameFocusWas22;
            vm.SetMode(savedMode);
            Ui.WaitFor(300);
            Isolation.Check(editing22 && e22r is { Handled: true } && cancelled22 && escClears.Count == c22r && CutExactly(vm, FileB),
                $"(22) 見張り: 名前の編集中の Esc: 編集に入った ({editing22})、処理済み {e22r?.Handled}、編集を取りやめた ({cancelled22})、空にする口 {escClears.Count - c22r} 回 (期待 0)、印が残る (IsCut: {CutNames(vm)})");

            // (23) 空にする口の差し替えも、ほかの貼り付けの差し替えも無い (隔離だけ): 本物の空にする口へ進まない (空にしなかった扱い → 見直し)。
            // 念のため、印の番号は本物の更新番号になりえない大きな値にする (守りが壊れていても、本物の口は番号が違うので空にしない)
            vm.PlanOverride = null;
            vm.TransferOverride = null;
            vm.ClearClipboardOverride = null;
            vm.FolderVerbOverride = null;
            stamp = stamp with { Sequence = 0x7FFF_F000 };
            if (!CutFor(FileC, "(23) 切り取る"))
            {
                return;
            }
            var seams23 = vm.PasteSeams;
            var isolated23 = vm.CancelCutIsolated;
            var e23 = Esc(Row(listView, Item(vm, FileC)));
            Isolation.Check(!seams23 && e23.Handled && CutExactly(vm, FileC) && marks.Mark is { Sequence: 0x7FFF_F001 }
                    && vm.CancelCutIsolated == isolated23 + 1,
                $"(23) 差し替えなしの Esc: 貼り付けの差し替えなし ({!seams23})、処理済み {e23.Handled}、本物の口へ進まずに見直し、印が残る (IsCut: {CutNames(vm)}、印の番号 {marks.Mark?.Sequence})、" +
                $"隔離の守りで止めた {vm.CancelCutIsolated - isolated23} 回 (期待 1。本物の空にする口を呼んでいない)");

            // ---- (24)〜(27) 0.3.3: Esc の取りやめを狭める (Codex 6 の指摘 4・6・8)。空にする口の差し替えを付け直し、(23) の印を消してから ----
            vm.ClearClipboardOverride = s =>
            {
                escClears.Add(s);
                return Task.FromResult(clearRule(s));
            };
            void Unmark()
            {
                marks.On(ClipboardEvent.Emptied);
                Ui.Pump();
            }
            Unmark();
            clearRule = _ => true;

            // (24) RED (指摘 4): 印の持ち主が 0 (持ち主の無いプログラムがファイルの一覧を置いた形) → 空にする口を呼ばない。印は見直しの結果のまま (番号が同じなので残る)
            stamp = stamp with { Owner = 0 };
            if (!CutFor(FileA, "(24) 切り取る"))
            {
                return;
            }
            var owner24 = marks.Mark?.Owner;
            var c24 = escClears.Count;
            var e24 = Esc(Row(listView, Item(vm, FileA)));
            var kept24 = CutExactly(vm, FileA) && marks.Mark is not null;
            stamp = stamp with { Owner = 0x5150 };
            Unmark();
            Isolation.Check(owner24 == 0 && e24.Handled && escClears.Count == c24 && kept24,
                $"(24) 持ち主 0 の印で Esc: 印の持ち主 {owner24} (期待 0)、処理済み {e24.Handled}、空にする口 {escClears.Count - c24} 回 (期待 0)、印が残る ({kept24})");

            // (25) RED (指摘 4): 番号は同じ、今の持ち主が別 → 空にする口を呼ばない。印は見直しの結果のまま (番号が同じなので残る)
            if (!CutFor(FileA, "(25) 切り取る"))
            {
                return;
            }
            stamp = stamp with { Owner = 0x6160 };
            var c25 = escClears.Count;
            var e25 = Esc(Row(listView, Item(vm, FileA)));
            var kept25 = CutExactly(vm, FileA) && marks.Mark is not null;
            stamp = stamp with { Owner = 0x5150 };
            Unmark();
            Isolation.Check(e25.Handled && escClears.Count == c25 && kept25,
                $"(25) 番号は同じ・持ち主が別で Esc: 処理済み {e25.Handled}、空にする口 {escClears.Count - c25} 回 (期待 0)、印が残る ({kept25})");

            // (26) RED (指摘 6): 空にする口の返りを待つ間に、新しい切り取りの印 (FileB) が付く → 返りのあとも、新しい印は消えない
            if (!CutFor(FileA, "(26) 切り取る"))
            {
                return;
            }
            var pathB = Item(vm, FileB).ParsingName;
            clearRule = _ =>
            {
                // 口の中では値を動かすだけ (今ある入口で、新しい切り取りの印を付ける)
                var before26 = stamp.Sequence;
                Advance();
                marks.On(ClipboardEvent.CutSucceeded, before26, new[] { pathB });
                return true;
            };
            var c26 = escClears.Count;
            var e26 = Esc(Row(listView, Item(vm, FileA)));
            Ui.WaitFor(200);
            clearRule = _ => true;
            var kept26 = marks.Mark is { } mark26 && mark26.Contains(pathB) && CutExactly(vm, FileB);
            Unmark();
            Isolation.Check(e26.Handled && escClears.Count == c26 + 1 && kept26,
                $"(26) 空にする間に新しい切り取り: 処理済み {e26.Handled}、空にする口 {escClears.Count - c26} 回 (期待 1)、新しい印が残る ({kept26})");

            // (27) RED (指摘 8): キーの繰り返しの Esc → 取りやめない (空にする口を呼ばない・処理済みにしない)
            if (!CutFor(FileA, "(27) 切り取る"))
            {
                return;
            }
            var c27 = escClears.Count;
            var e27 = EscWith(Row(listView, Item(vm, FileA)), repeat: true);
            var kept27 = CutExactly(vm, FileA) && marks.Mark is not null;
            Unmark();
            if (e27 is null)
            {
                Isolation.Warn("(27) キーの繰り返しの出来事を作れなかった (KeyEventArgs.SetRepeat が無い)。条件はコードで見る");
            }
            else
            {
                Isolation.Check(!e27.Handled && escClears.Count == c27 && kept27,
                    $"(27) 繰り返しの Esc: 処理済み {e27.Handled} (期待 False)、空にする口 {escClears.Count - c27} 回 (期待 0)、印が残る ({kept27})");
            }
        }
        finally
        {
            if (!aborted)
            {
                vm.ItemsVerbOverride = null;
                docsVm.ItemsVerbOverride = null;
                // 貼り付けの差し替えは、打ち切ったときは残す (止まった貼り付けが進んでも、本物の verb・転送へ落ちないように)
                vm.PlanOverride = null;
                vm.TransferOverride = null;
                vm.ClearClipboardOverride = null;
                vm.FolderVerbOverride = null;
                vm.MoveRefreshOverride = null;
                vm.DelayOverride = null;
                vm.IsWatchingOverride = null;
            }
            fileList.MenuCheckOverride = null;
            fileList.ShellMenuOverride = null;
            // 場面が履歴に足した記録 (貼り付け、右クリックの項目の印) と切り取りの覚えを外す (ほかの場面と混ざらないように)
            moves.Forget();
            while (undo.History.Top is { } top && !ReferenceEquals(top, historyTop))
            {
                undo.History.Remove(top.Id);
            }
            vm.SetMode(savedMode);
            vm.ClipboardSequenceOverride = null;
            docsVm.ClipboardSequenceOverride = null;
            // ---- (11) 終わり: 差し替えを外し、印を消す ----
            marks.StampOverride = null;
            marks.On(ClipboardEvent.Emptied);
            Ui.Pump();
            Isolation.Check(marks.Mark is null && marks.StampOverride is null && vm.Items.All(i => !i.IsCut) && docsVm.Items.All(i => !i.IsCut),
                $"(11) 終わり: 印なし ({marks.Mark is null})、値の口は既定 (「読めない」) に戻した ({marks.StampOverride is null})、IsCut の項目なし");
            listView.SelectedItems.Clear();
            docsView.SelectedItems.Clear();
            if (!ReferenceEquals(pane0.ActiveTab, tab0))
            {
                service.ActivateTab(tab0.Model);
            }
            if (!string.Equals(pane1.ActiveTab?.Model.IntendedPath, docsHome, StringComparison.OrdinalIgnoreCase) && pane1.ActiveTab is { } t)
            {
                service.Navigate(t.Model, docsHome);
            }
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    private const int WmClipboardUpdate = 0x031D;
    private const uint MoveEffect = 2;

    // 移した物の記録の値 (作り物。戻す操作は走らせない)
    private static readonly UndoStamp Stamp = new(new ItemId(1, 1, DateTimeOffset.UnixEpoch), false, 16, DateTimeOffset.UnixEpoch, null, null);

    private static readonly ItemId Parent = new(1, 2, DateTimeOffset.UnixEpoch);

    private static bool SameColor(Brush? a, Brush? b) =>
        a is SolidColorBrush x && b is SolidColorBrush y && x.Color == y.Color;
}
