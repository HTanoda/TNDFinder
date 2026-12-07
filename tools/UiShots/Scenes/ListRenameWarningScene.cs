using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Paths;
using TndFinder.Shell;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// list-rename-warning (0.2.5 の試用、2026-11-20): 名前の変更の欄で、ファイル名に使えない文字を止めて知らせる
/// (<c>FileListView.RenameWarning.cs</c>、<see cref="FileListViewModel.RenameProblem"/>、<see cref="FileListViewModel.CommitRenameAsync"/>)。
/// 打った文字 (PreviewTextInput)・貼り付け (DataObject.Pasting)・Enter (PreviewKeyDown) は、作った出来事を欄に <c>RaiseEvent</c> で上げる
/// (合成入力・クリップボードは使わない。貼り付けの中身は場面が作った <see cref="DataObject"/>)。
/// 名前の変更はシェルに渡さない (<see cref="ShellFileOps.RenameOverrideForHarness"/>: 渡された名前を控えて、変更後のパスを返すだけ。ファイルには触れない)。
/// 「:」「/」「\」を含む名前を受け取ったシェルは戻ってこず、進行状況の窓が利用者の画面に出るので、差し替えが入っていなければ確定を 1 回も呼ばない。
/// 欄へのフォーカスは <see cref="FileListView.FocusRenameBoxOverride"/> で控えるだけ (ListRenameScene と同じ)。
/// </summary>
internal sealed class ListRenameWarningScene : IScene
{
    private const double Zoom = 4;

    /// <summary>名前に使えない 9 つの文字。</summary>
    private static readonly string[] Forbidden = { "\\", "/", ":", "*", "?", "\"", "<", ">", "|" };

    public string Name => "list-rename-warning";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var services = main.Services;
        if (!Isolation.Check(services is not null && services.FileOps is null, "名前の警告: 窓につないだ FileOps は無い (ハーネスの差し替えだけを使う)"))
        {
            return;
        }
        var service = main.Service;
        var root = Root(context);
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var stub = HarnessDialogs.Instance;
        using var worker = new ShellStaWorker();
        var renames = new List<(string Path, string Name)>();
        // Tab の確かめ (CheckTab) の間だけ、今回の確認用のフォルダー (%TEMP% の下) の中のファイルを本当に改名する (一覧の行が作り直される道を通すため)
        var renameForReal = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, newName) =>
            {
                // 控える (主張は外で)。ファイルに触れるのは renameForReal の間だけ
                renames.Add((path, newName));
                var to = Path.Combine(Path.GetDirectoryName(path)!, newName);
                if (renameForReal.Value)
                {
                    File.Move(path, to);
                }
                return to;
            },
        };
        services!.UseFileOpsForHarness(ops);
        ListView? list = null;
        FileListViewModel? vm = null;
        FileListView? fileList = null;
        ScrollViewer? scroller = null;
        double? scrollBefore = null;
        try
        {
            // ---- 1. 準備: 差し替えが入っていて、呼ばれた名前を控えられる ----
            var probePath = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "確認用_無いファイル.txt");
            var installed = ReferenceEquals(services.FileOps, ops) && ops.RenameOverrideForHarness is not null;
            if (installed)
            {
                var probe = ops.RenameReportingAsync(probePath, "確認用_控え.txt");
                // R08 から、差し替えは帳簿の待ちのあと (UI スレッドへ戻ってから) 呼ばれる: ディスパッチャーを汲んで、終わりを待つ (上限つき)
                Ui.WaitUntil(() => probe.IsCompleted, 5_000);
                installed = probe.IsCompletedSuccessfully && renames.Count == 1 && renames[0].Name == "確認用_控え.txt";
            }
            if (!Isolation.Check(installed,
                    $"名前の警告 (準備): 名前の変更の差し替えが入っていて、呼ばれた名前を控えられる (控えた {renames.Count} 回、名前「{(renames.Count > 0 ? renames[0].Name : "")}」)"))
            {
                return;
            }
            renames.Clear();

            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            var pane = main.ActiveGroup!.Panes[0];
            fileList = FileListOf(ViewOf(context, pane));
            list = fileList.ListControl;
            vm = pane.ActiveTab!.List!;
            scroller = ScrollerOf(list);
            scrollBefore = scroller.VerticalOffset;
            var focused = new List<TextBox>();
            fileList.FocusRenameBoxOverride = focused.Add;
            var layer = fileList.RenameWarningLayer;
            var warning = fileList.RenameWarning;
            var warningText = fileList.RenameWarningText;

            var item = Item(vm, "見積書.xlsx");
            // 名前の変更は差し替えが控えるだけでファイルには触れないが、念のため対象が今回の確認用のフォルダー (%TEMP% の下) にあることを見る
            var fixtureRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.Fixture.Root)) + "\\";
            var temp = Path.GetFullPath(Path.GetTempPath());
            var inFixture = Path.GetFullPath(item.ParsingName).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase)
                            && fixtureRoot.StartsWith(temp, StringComparison.OrdinalIgnoreCase);
            if (!Isolation.Check(inFixture && vm.CanModify,
                    $"名前の警告 (準備): 対象は今回の確認用のフォルダー (%TEMP% の下) の中 ({inFixture})、一覧は変更できる ({vm.CanModify})"))
            {
                return;
            }
            Select(list, item);
            var box = Begin(context, vm, list, item, focused, "1 回目");
            var name = box.Text;

            // ---- 2. 打った文字 ----
            foreach (var c in Forbidden)
            {
                warning.Visibility = Visibility.Collapsed;
                var e = Type(box, c);
                Ui.Pump();
                Isolation.Check(e.Handled && box.Text == name && warning.IsVisible && warningText.Text == ItemNameRules.ForbiddenCharacterMessage,
                    $"打った文字「{c}」: 処理済み {e.Handled}、欄の文字「{box.Text}」(前「{name}」)、警告 {(warning.IsVisible ? "見える" : "見えない")}・文「{warningText.Text}」");
            }
            foreach (var c in new[] { "a", "：" })
            {
                warning.Visibility = Visibility.Collapsed;
                var e = Type(box, c);
                Ui.Pump();
                Isolation.Check(!e.Handled && !warning.IsVisible,
                    $"使える文字「{c}」: 処理済みにならない ({e.Handled})、警告は出ない ({(warning.IsVisible ? "見える" : "見えない")})");
            }

            // ---- 3. 警告の場所 ----
            warning.Visibility = Visibility.Collapsed;
            Type(box, ":");
            Ui.Pump();
            CheckBelow(fileList, box, "欄の下");

            // ---- 4. 文字が変わると消える ----
            box.Text += "a";
            Ui.Pump();
            Isolation.Check(!warning.IsVisible && item.EditName == box.Text,
                $"文字が変わると消える: 警告 {(warning.IsVisible ? "見える" : "見えない")}、EditName「{item.EditName}」= 欄「{box.Text}」");

            // ---- 5. 貼り付け ----
            {
                warning.Visibility = Visibility.Collapsed;
                const string pasted = "控え:第2版?";
                var expected = ItemNameRules.CleanPasted(pasted).Text;
                var data = new DataObject(DataFormats.UnicodeText, pasted);
                var e = Paste(box, data);
                var got = e.DataObject.GetData(DataFormats.UnicodeText) as string;
                Ui.Pump();
                Isolation.Check(!e.CommandCancelled && got == expected && warning.IsVisible && warningText.Text == ItemNameRules.ForbiddenCharacterMessage,
                    $"貼り付け「{pasted}」: 貼る文字「{got}」(期待「{expected}」)、取りやめ {e.CommandCancelled}、警告 {(warning.IsVisible ? "見える" : "見えない")}");
            }
            {
                warning.Visibility = Visibility.Collapsed;
                const string pasted = ":*?";
                var data = new DataObject(DataFormats.UnicodeText, pasted);
                var e = Paste(box, data);
                Ui.Pump();
                Isolation.Check(e.CommandCancelled && warning.IsVisible,
                    $"貼り付け「{pasted}」(使えない文字だけ): 取りやめ {e.CommandCancelled}、警告 {(warning.IsVisible ? "見える" : "見えない")}");
            }
            {
                warning.Visibility = Visibility.Collapsed;
                const string pasted = "控え_第2版";
                var data = new DataObject(DataFormats.UnicodeText, pasted);
                var e = Paste(box, data);
                Ui.Pump();
                Isolation.Check(!e.CommandCancelled && ReferenceEquals(e.DataObject, data) && !warning.IsVisible,
                    $"貼り付け「{pasted}」(使える文字だけ): 渡した物のまま {ReferenceEquals(e.DataObject, data)}、取りやめ {e.CommandCancelled}、警告 {(warning.IsVisible ? "見える" : "見えない")}");
            }

            // ---- 6. Enter (使えない名前) ----
            const string badName = "見積書_控え:2.xlsx";
            box.Text = badName;
            Ui.Pump();
            var noticesBefore = stub.Notices.Count;
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(context.Window)!, Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            box.RaiseEvent(key);
            Ui.WaitFor(200);
            Isolation.Check(key.Handled && item.IsEditing && renames.Count == 0 && stub.Notices.Count == noticesBefore
                    && warning.IsVisible && warningText.Text == ItemNameRules.ForbiddenCharacterMessage,
                $"Enter (使えない名前「{badName}」): 処理済み {key.Handled}、編集中 {item.IsEditing}、差し替えの呼ばれた回数 {renames.Count}、" +
                $"知らせ {stub.Notices.Count - noticesBefore} 回、警告 {(warning.IsVisible ? "見える" : "見えない")}・文「{warningText.Text}」");
            CheckBelow(fileList, box, "Enter のあと");
            Isolation.CheckOffScreen(context.Window, "Enter のあと");

            // ---- 11. 画像と色 ----
            Isolation.Check(Is(warningText.Foreground, "Tnd.ErrorBrush") && Is(warning.Background, "Tnd.Surface"),
                $"警告の色: 文字 Tnd.ErrorBrush ({Describe(warningText.Foreground)})、地 Tnd.Surface ({Describe(warning.Background)})");
            {
                var b = new Rect(Offset(box, root), box.RenderSize);
                var w = new Rect(Offset(warning, root), warning.RenderSize);
                var r = Rect.Union(b, w);
                r.Inflate(8, 8);
                r.Intersect(new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                context.ShootRegion(r, Zoom, "warning");
            }

            // ---- 7. 欄を離れたときの道 ----
            // 確認の窓 (Notify) は出さず、ステータスバーの一時の 1 行で知らせる (待ちは入らない: 呼んだ直後に成り立つ)
            noticesBefore = stub.Notices.Count;
            var statusBar = main.StatusBar;
            var transientBefore = statusBar.TransientText;
            var commit = vm.CommitRenameAsync(item);
            Ui.Pump();
            var notices = stub.Notices.Skip(noticesBefore).ToArray();
            var refused = FileListViewModel.RenameRefusedNotice(ItemNameRules.ForbiddenCharacterMessage);
            Isolation.Check(commit.IsCompletedSuccessfully && !item.IsEditing && renames.Count == 0 && notices.Length == 0
                    && statusBar.TransientText == refused && !warning.IsVisible,
                $"欄を離れた (使えない名前): 終わった {commit.Status}、編集中 {item.IsEditing}、差し替えの呼ばれた回数 {renames.Count}、" +
                $"Notify {notices.Length} 回{(notices.Length > 0 ? " 「" + string.Join("」「", notices) + "」" : "")}、" +
                $"ステータスバーの 1 行「{statusBar.TransientText}」(前「{transientBefore}」、期待「{refused}」)、警告 {(warning.IsVisible ? "見える" : "見えない")}");

            // ---- 8. 窓を閉じるときの道 (MainViewModel.CommitRenamesOnClose) ----
            box = Begin(context, vm, list, item, focused, "2 回目");
            box.Text = badName;
            Ui.Pump();
            noticesBefore = stub.Notices.Count;
            main.CommitRenamesOnClose();
            Ui.WaitFor(200);
            Isolation.Check(!item.IsEditing && renames.Count == 0 && stub.Notices.Count == noticesBefore,
                $"閉じ始め (使えない名前): 編集中 {item.IsEditing}、差し替えの呼ばれた回数 {renames.Count}、Notify {stub.Notices.Count - noticesBefore} 回");

            // ---- 9. 末尾の「.」と空白 ----
            box = Begin(context, vm, list, item, focused, "3 回目");
            const string trailing = "見積書_改. ";
            var trimmed = ItemNameRules.TrimTyped(trailing);
            box.Text = trailing;
            Ui.Pump();
            var valid = vm.CommitRenameAsync(item);
            Ui.WaitUntil(() => valid.IsCompleted, 10_000);
            Ui.WaitFor(400);
            Isolation.Check(valid.IsCompletedSuccessfully && renames.Count == 1 && renames[0].Name == trimmed && trimmed == "見積書_改"
                    && string.Equals(renames[0].Path, item.ParsingName, StringComparison.OrdinalIgnoreCase),
                $"末尾の「.」と空白: 差し替えが {renames.Count} 回呼ばれ、渡った名前「{(renames.Count > 0 ? renames[0].Name : "")}」(期待「{trimmed}」)");

            // ---- 12. Tab (V02): 確定して、表示の順で次の項目の名前の変更へ。使えない名前は欄を開いたまま。最後の項目は確定だけ ----
            CheckTab(context, fileList, vm, list, item, focused, renames, renameForReal, fixtureRoot);

            // ---- 10. 下に入らないとき ----
            CheckPlacementNumbers();
            CheckBottomRow(context, fileList, vm, list, scroller, focused);
        }
        finally
        {
            if (vm is not null)
            {
                foreach (var editing in vm.Items.Where(i => i.IsEditing).ToList())
                {
                    vm.CancelRename(editing);
                }
            }
            if (fileList is not null)
            {
                fileList.FocusRenameBoxOverride = null;
            }
            ops.RenameOverrideForHarness = null;
            services.UseFileOpsForHarness(null);
            list?.SelectedItems.Clear();
            if (scroller is not null && scrollBefore is { } offset)
            {
                scroller.ScrollToVerticalOffset(offset);
            }
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>製品の経路で編集に入る。欄へのフォーカスは差し替え口が控えるだけ。窓が画面外のままであることを確かめる。</summary>
    private static TextBox Begin(SceneContext context, FileListViewModel vm, ListView list, FileItemViewModel item, List<TextBox> focused, string label)
    {
        var before = focused.Count;
        vm.BeginRename(item);
        Ui.WaitFor(400);
        var box = CellPart<TextBox>(Row(list, item), "RenameBox");
        Isolation.Check(item.IsEditing && box.IsVisible && focused.Count == before + 1 && ReferenceEquals(focused[^1], box),
            $"名前の警告 (編集に入る、{label}): 欄が出て、フォーカスの差し替え口が欄を受けた (編集中 {item.IsEditing}、欄 {box.Visibility}、呼ばれた回数 {focused.Count - before})");
        Isolation.CheckOffScreen(context.Window, $"名前の警告: 編集に入った後 ({label})");
        return box;
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>キーの出来事 (PreviewKeyDown) を欄に上げる (合成入力ではない。修飾キーは本物のキーボードの状態のまま = 押していない)。</summary>
    private static KeyEventArgs Press(SceneContext context, TextBox box, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(context.Window)!, Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        };
        box.RaiseEvent(e);
        return e;
    }

    /// <summary>
    /// V02: 名前の変更の欄の Tab。(a) 使える名前で Tab → 差し替えに名前が渡り、表示の順で次の項目が名前の変更に入り、選ばれる。
    /// 確定した名前の変更が終わって一覧を読み直したあとも、次の項目の編集と選択はそのまま (改名した項目を選び直さない)。
    /// (b) 使えない名前で Tab → 確定せず、欄を開いたまま。(c) 前へ (Shift+Tab の中身。修飾キーは本物のキーボードを使わないので、ViewModel を直に呼ぶ)。
    /// (d) 最後の項目で Tab → 確定だけで、次は無い。
    /// </summary>
    private static void CheckTab(SceneContext context, FileListView fileList, FileListViewModel vm, ListView list, FileItemViewModel item, List<TextBox> focused, List<(string Path, string Name)> renames,
        System.Runtime.CompilerServices.StrongBox<bool> renameForReal, string fixtureRoot)
    {
        var rows = vm.Rows.OfType<FileItemViewModel>().ToList();
        var at = rows.IndexOf(item);
        if (!Isolation.Check(at >= 0 && at + 1 < rows.Count, $"Tab (準備): 「{item.Name}」の次の行が在る (位置 {at}、行 {rows.Count})"))
        {
            return;
        }
        var next = rows[at + 1];
        var nextName = next.Name;
        renames.Clear();

        // (b) 使えない名前
        var box = Begin(context, vm, list, item, focused, "Tab 1");
        box.Text = "見積書_控え:3.xlsx";
        Ui.Pump();
        var bad = Press(context, box, Key.Tab);
        Ui.WaitFor(200);
        Isolation.Check(bad.Handled && item.IsEditing && !next.IsEditing && renames.Count == 0,
            $"Tab (使えない名前): 処理済み {bad.Handled}、編集中のまま {item.IsEditing}、次は編集に入らない ({!next.IsEditing})、差し替え {renames.Count} 回");

        // (a) 使える名前。今回の確認用のフォルダーの中で本当に改名する: 読み直しで、改名した項目の行が新しく作られ、一覧の行が作り直される
        // (本物と同じ道)。直す前は、確定のあとの「改名した項目を選ぶ」が当たり、選択とフォーカスがその行へ移って、次の行の編集が終わった
        const string tabName = "見積書_tab.xlsx";
        var original = item.ParsingName;
        var renamedPath = Path.Combine(Path.GetDirectoryName(original)!, tabName);
        if (!Isolation.Check(Path.GetFullPath(original).StartsWith(fixtureRoot, StringComparison.OrdinalIgnoreCase) && !File.Exists(renamedPath),
                $"Tab (準備): 改名する「{item.Name}」は今回の確認用のフォルダーの中、改名後の名前は空いている"))
        {
            vm.CancelRename(item);
            return;
        }
        box.Text = tabName;
        Ui.Pump();
        renameForReal.Value = true;
        var before = focused.Count;
        var applied = 0;
        void OnApplied(object? s, ItemsAppliedEventArgs e) => applied++;
        vm.ItemsApplied += OnApplied;
        KeyEventArgs tab;
        try
        {
            tab = Press(context, box, Key.Tab);
            Ui.WaitUntil(() => renames.Count == 1, 5_000);
            // 確定のあとの読み直しが反映されるまで待つ (時間で待たない。改名した名前の行が出て、Tab のあとに反映が 1 回以上)。反映のあとに、選択と編集を見る
            Isolation.Check(Ui.WaitUntil(() => applied > 0 && vm.Items.Any(i => i.Name == tabName), 10_000),
                $"Tab のあと、確定のあとの読み直しが反映された (反映 {applied} 回、改名した名前の行 {vm.Items.Any(i => i.Name == tabName)})");
            Ui.WaitFor(300);
        }
        finally
        {
            vm.ItemsApplied -= OnApplied;
            renameForReal.Value = false;
        }
        var editing = vm.Items.Where(i => i.IsEditing).ToList();
        var selected = list.SelectedItem as FileItemViewModel;
        Isolation.Check(tab.Handled && File.Exists(renamedPath) && vm.Items.Any(i => i.Name == tabName) && renames.Count == 1 && renames[0].Name == tabName
                && editing.Count == 1 && editing[0].Name == nextName && selected?.Name == nextName && list.SelectedItems.Count == 1
                && focused.Count > before && focused[^1].DataContext is FileItemViewModel { Name: var focusedName } && focusedName == nextName,
            $"Tab (使える名前、本当に改名): 処理済み {tab.Handled}、改名した物が一覧に在る ({vm.Items.Any(i => i.Name == tabName)})、差し替え {renames.Count} 回、" +
            $"編集中の行 [{string.Join(", ", editing.Select(i => i.Name))}] (期待「{nextName}」。行の作り直しのあとも同じ物か {editing.Count == 1 && ReferenceEquals(editing[0], next)})、" +
            $"選択「{selected?.Name}」({list.SelectedItems.Count} 個)、欄へのフォーカスの頼み {focused.Count - before} 回 (最後は「{(focused.Count > 0 && focused[^1].DataContext is FileItemViewModel f ? f.Name : "")}」の欄)");
        Isolation.CheckOffScreen(context.Window, "Tab のあと");

        // 元の名前へ戻す (あとの確かめが元の名前を使う)
        foreach (var e in vm.Items.Where(i => i.IsEditing).ToList())
        {
            vm.CancelRename(e);
        }
        File.Move(renamedPath, original);
        Isolation.Check(Ui.WaitUntil(() => vm.Items.Any(i => SamePath(i.ParsingName, original)), 10_000), "Tab のあと、元の名前に戻した物が一覧に出た");

        // (c) 前へ
        var prev = vm.Items.First(i => SamePath(i.ParsingName, original));
        var nextNow = vm.Items.First(i => i.Name == nextName);
        vm.BeginRename(nextNow);
        Ui.WaitFor(300);
        var back = vm.CommitRenameAndMove(nextNow, backward: true);
        Ui.WaitFor(400);
        Isolation.Check(ReferenceEquals(back, prev) && prev.IsEditing && !nextNow.IsEditing,
            $"前へ (Shift+Tab の中身): 前の行「{prev.Name}」が編集中 ({prev.IsEditing})、「{nextNow.Name}」の編集は終わり ({!nextNow.IsEditing})");
        vm.CancelRename(prev);

        // (d) 最後の項目 (Enter と同じく、行へフォーカスを戻す頼みが出る。差し込み口で控える)。名前を変えて、確定が走ることも見る
        var last = vm.Rows.OfType<FileItemViewModel>().Last();
        var lastBox = Begin(context, vm, list, last, focused, "Tab 最後");
        renames.Clear();
        lastBox.Text = "最後_tab" + Path.GetExtension(last.Name);
        Ui.Pump();
        var asked = new List<string>();
        var focusWas = fileList.FocusRequestOverride;
        fileList.FocusRequestOverride = (kind, _) => asked.Add(kind);
        try
        {
            var end = Press(context, lastBox, Key.Tab);
            Ui.WaitUntil(() => renames.Count == 1, 5_000);
            Ui.WaitFor(400);
            Isolation.Check(end.Handled && !last.IsEditing && !vm.Items.Any(i => i.IsEditing) && renames.Count == 1 && renames[0].Name.StartsWith("最後_tab", StringComparison.Ordinal)
                    && asked.Count >= 1,
                $"Tab (最後の行): 処理済み {end.Handled}、編集は終わり ({!last.IsEditing})、ほかの行も編集に入らない、確定が走った (差し替え {renames.Count} 回)、" +
                $"行へフォーカスを戻す頼み {asked.Count} 回 ({string.Join(", ", asked)})");
        }
        finally
        {
            fileList.FocusRequestOverride = focusWas;
        }
    }

    /// <summary>打った文字の出来事 (PreviewTextInput) を欄に上げる (合成入力ではない)。</summary>
    private static TextCompositionEventArgs Type(TextBox box, string text)
    {
        var e = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, box, text))
        {
            RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
        };
        box.RaiseEvent(e);
        return e;
    }

    /// <summary>貼り付けの出来事を、場面が作った <see cref="DataObject"/> で欄に上げる (クリップボードは使わない)。</summary>
    private static DataObjectPastingEventArgs Paste(TextBox box, DataObject data)
    {
        var e = new DataObjectPastingEventArgs(data, isDragDrop: false, DataFormats.UnicodeText) { RoutedEvent = DataObject.PastingEvent };
        box.RaiseEvent(e);
        return e;
    }

    /// <summary>警告が欄の下 (左端をそろえ、間は RenameWarningGap)、一覧の中に収まり、当たり判定が無い。</summary>
    private static void CheckBelow(FileListView fileList, TextBox box, string label)
    {
        var layer = fileList.RenameWarningLayer;
        var warning = fileList.RenameWarning;
        layer.UpdateLayout();
        var b = box.TranslatePoint(new Point(0, 0), layer);
        var w = warning.TranslatePoint(new Point(0, 0), layer);
        var expectedTop = b.Y + box.ActualHeight + FileListView.RenameWarningGap;
        Isolation.Check(warning.IsVisible && Math.Abs(w.X - b.X) <= 0.5 && Math.Abs(w.Y - expectedTop) <= 0.5,
            $"警告の場所 ({label}): 左端 {w.X:0.##} (欄 {b.X:0.##})、上端 {w.Y:0.##} (欄の下端 + {FileListView.RenameWarningGap} = {expectedTop:0.##})");
        Isolation.Check(w.X >= 0 && w.Y >= 0 && w.X + warning.ActualWidth <= layer.ActualWidth + 0.01 && w.Y + warning.ActualHeight <= layer.ActualHeight + 0.01,
            $"警告の場所 ({label}): 一覧の中に収まる (警告 {w.X:0.##},{w.Y:0.##} {warning.ActualWidth:0.##}x{warning.ActualHeight:0.##}、一覧 {layer.ActualWidth:0.##}x{layer.ActualHeight:0.##})");
        Isolation.Check(warning.IsDescendantOf(layer) && !layer.IsHitTestVisible && !warning.IsHitTestVisible && !warning.Focusable,
            $"警告の当たり判定 ({label}): 層の中 {warning.IsDescendantOf(layer)}、層の IsHitTestVisible {layer.IsHitTestVisible}、警告 {warning.IsHitTestVisible}、Focusable {warning.Focusable}");
    }

    /// <summary><see cref="FileListView.PlaceRenameWarning"/> の分かれ道を数値で直接見る。</summary>
    private static void CheckPlacementNumbers()
    {
        var gap = FileListView.RenameWarningGap;
        var cases = new (string Label, Rect Box, Size Warning, Size Layer, Point Expected)[]
        {
            ("下に入る", new Rect(10, 20, 200, 24), new Size(150, 30), new Size(400, 140), new Point(10, 44 + gap)),
            ("下に入らない → 上", new Rect(10, 100, 200, 24), new Size(150, 30), new Size(400, 140), new Point(10, 100 - gap - 30)),
            ("右にはみ出す → 一覧の右端にそろえる", new Rect(350, 20, 40, 24), new Size(150, 30), new Size(400, 140), new Point(250, 44 + gap)),
            ("一覧より広い → 左端から", new Rect(10, 20, 200, 24), new Size(500, 30), new Size(400, 140), new Point(0, 44 + gap)),
        };
        foreach (var (label, box, warning, layer, expected) in cases)
        {
            var p = FileListView.PlaceRenameWarning(box, warning, layer);
            Isolation.Check(Math.Abs(p.X - expected.X) < 0.001 && Math.Abs(p.Y - expected.Y) < 0.001,
                $"警告の置き方 (数値、{label}): ({p.X:0.##}, {p.Y:0.##}) (期待 ({expected.X:0.##}, {expected.Y:0.##}))");
        }
        // 上にも下にも入らない (欄が一覧の高さのほとんどを占める): 一覧の中に収める (上端 0 以上・下端は一覧の高さ以内)
        {
            var box = new Rect(10, 10, 200, 100);
            var warning = new Size(150, 30);
            var layer = new Size(400, 115);
            var p = FileListView.PlaceRenameWarning(box, warning, layer);
            Isolation.Check(p.Y >= 0 && p.Y + warning.Height <= layer.Height + 0.001 && Math.Abs(p.X - 10) < 0.001,
                $"警告の置き方 (数値、上にも下にも入らない → 一覧の中に収める): ({p.X:0.##}, {p.Y:0.##})、下端 {p.Y + warning.Height:0.##} (一覧の高さ {layer.Height:0.##})");
        }
    }

    /// <summary>
    /// 一覧のいちばん下の見えている行で警告を出す。下に入らなければ欄の上に出ることを見る。場面のデータで下に入ってしまうときは info を書く
    /// (分かれ道は <see cref="CheckPlacementNumbers"/> が数値で見ている)。
    /// </summary>
    private static void CheckBottomRow(SceneContext context, FileListView fileList, FileListViewModel vm, ListView list, ScrollViewer scroller, List<TextBox> focused)
    {
        scroller.ScrollToEnd();
        list.UpdateLayout();
        Ui.WaitFor(200);
        FileItemViewModel? bottom = null;
        var bottomY = double.MinValue;
        foreach (var candidate in vm.Items)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(candidate) is not ListViewItem row || !row.IsVisible)
            {
                continue;
            }
            var y = row.TranslatePoint(new Point(0, 0), scroller).Y;
            if (y >= 0 && y + row.ActualHeight <= scroller.ViewportHeight + 0.5 && y > bottomY)
            {
                bottomY = y;
                bottom = candidate;
            }
        }
        if (bottom is null || !bottom.IsFileSystem)
        {
            Console.WriteLine("  info 下の行: いちばん下の見えている行が見つからない (数値の確かめだけ)");
            return;
        }
        var box = Begin(context, vm, list, bottom, focused, "いちばん下の行");
        var layer = fileList.RenameWarningLayer;
        var warning = fileList.RenameWarning;
        warning.Visibility = Visibility.Collapsed;
        var e = Type(box, "|");
        Ui.Pump();
        layer.UpdateLayout();
        var b = box.TranslatePoint(new Point(0, 0), layer);
        var w = warning.TranslatePoint(new Point(0, 0), layer);
        var belowFits = b.Y + box.ActualHeight + FileListView.RenameWarningGap + warning.ActualHeight <= layer.ActualHeight;
        if (belowFits)
        {
            Console.WriteLine($"  info 下の行「{bottom.Name}」: 欄の下に入る (欄の下端 {b.Y + box.ActualHeight:0.##}、警告の高さ {warning.ActualHeight:0.##}、一覧の高さ {layer.ActualHeight:0.##})。上に出る道は数値でだけ見た");
            Isolation.Check(e.Handled && warning.IsVisible && Math.Abs(w.Y - (b.Y + box.ActualHeight + FileListView.RenameWarningGap)) <= 0.5,
                $"警告の場所 (下の行、下に入る): 上端 {w.Y:0.##}");
        }
        else
        {
            var expectedTop = b.Y - FileListView.RenameWarningGap - warning.ActualHeight;
            Isolation.Check(e.Handled && warning.IsVisible && Math.Abs(w.X - b.X) <= 0.5 && Math.Abs(w.Y - expectedTop) <= 0.5 && w.Y >= 0,
                $"警告の場所 (いちばん下の行「{bottom.Name}」、下に入らない → 欄の上): 左端 {w.X:0.##} (欄 {b.X:0.##})、上端 {w.Y:0.##} (欄の上端 - {FileListView.RenameWarningGap} - 高さ {warning.ActualHeight:0.##} = {expectedTop:0.##})");
        }
        vm.CancelRename(bottom);
        Ui.Pump();
        Isolation.Check(!warning.IsVisible, $"取りやめると警告は消える ({(warning.IsVisible ? "見える" : "見えない")})");
    }
}
