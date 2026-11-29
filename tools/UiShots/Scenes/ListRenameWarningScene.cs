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
        var ops = new ShellFileOps(IntPtr.Zero, context.Log, worker)
        {
            RenameOverrideForHarness = (path, newName) =>
            {
                // 控えるだけ (主張は外で)。ファイルには触れない
                renames.Add((path, newName));
                return Path.Combine(Path.GetDirectoryName(path)!, newName);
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
