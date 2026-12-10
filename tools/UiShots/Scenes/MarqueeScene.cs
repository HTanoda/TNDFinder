using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TndFinder.App.Controls;
using TndFinder.App.ViewModels;
using TndFinder.Core.Input;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;
using static UiShots.Scenes.Probe;

namespace UiShots.Scenes;

/// <summary>
/// marquee: ファイル一覧の矩形選択 (ui-refresh Task 10、設計書 5.10)。マウスは動かさない: 矩形選択は <see cref="FileListView"/> の internal の口
/// (<see cref="FileListView.BeginMarqueeAt"/> / <see cref="FileListView.UpdateMarqueeTo"/> / <see cref="FileListView.EndMarquee"/>) を直接呼び、
/// マウスのキャプチャは <see cref="FileListView.MarqueeCaptureOverride"/> で控えるだけにする (本物のキャプチャはしない)。
/// 始まる場所は、点の当たり判定 (<see cref="UIElement.InputHitTest"/>) と <see cref="FileListView.StartsMarqueeAt"/> で主張する (押さない)。
/// グループ 2 の一覧を、行 40 個の確認用のフォルダー (<c>行01_資料.txt</c>〜<c>行40_資料.txt</c>) へ移して確かめ、最後に元へ戻す。
/// </summary>
internal sealed class MarqueeScene : IScene
{
    private const int RowCount = 40;

    public string Name => "marquee";

    private static string RowName(int index) => $"行{index + 1:00}_資料.txt";

    private const string ExtraName = "行41_追加.txt";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var folder = EnsureFolder(context);
        FileListView? fileList = null;
        ListView? list = null;
        PaneViewModel? pane = null;
        var captures = new List<bool>();
        var captureSucceeds = true;
        var dragged = new List<string[]>();
        try
        {
            service.ActivateGroup(group2.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
            pane = main.ActiveGroup!.Panes[0];
            fileList = FileListOf(ViewOf(context, pane));
            list = fileList.ListControl;
            fileList.MarqueeCaptureOverride = capture =>
            {
                captures.Add(capture);
                return !capture || captureSucceeds;
            };
            // 控えるだけ。終わり方は「取りやめた」(「元に戻す」の印を入れない)
            fileList.DragDropOverride = names =>
            {
                dragged.Add(names);
                return default;
            };
            var vm = pane.ActiveTab!.List!;
            Isolation.Check(vm.Mode == ViewMode.Details, $"詳細表示で始める ({vm.Mode})");

            // ---- 始まる場所 (確認用のフォルダーの根: 13 個。最後の行より下に空きがある) ----
            CheckStartPlaces(fileList, list, vm);
            CheckIconMode(fileList, list, vm);
            CheckListModeKeepsTextWidth(fileList, list, vm);

            // ---- 行 40 個のフォルダーへ ----
            service.Navigate(pane.ActiveTab!.Model, folder);
            var loaded = Ui.WaitUntil(() => pane.ActiveTab!.List is { } l && l.Items.Count == RowCount && Session.VisibleTabsSettled(main), 15_000);
            Ui.WaitFor(300);
            vm = pane.ActiveTab!.List!;
            if (!Isolation.Check(loaded && ReferenceEquals(fileList.ViewModel, vm), $"行 40 個のフォルダーを開いた ({vm.Items.Count} 個)"))
            {
                return;
            }
            Isolation.Check(Enumerable.Range(0, RowCount).All(i => ((FileItemViewModel)list.Items[i]!).Name == RowName(i)),
                "一覧の並びは 行01 〜 行40 (番号 i の行 = i + 1 行目)");
            var sv = ScrollerOf(list);

            // ---- 3 行目の右の空きから 9 行目まで: 7 個 ----
            list.SelectedItems.Clear();
            Ui.Pump();
            var start = GapPoint(fileList, list, 2);
            Isolation.Check(fileList.StartsMarqueeAt(list.InputHitTest(start.InList) as DependencyObject, start.InList), "始点 (3 行目の、最後の列より右の空き) は矩形選択の場所");
            var pushes = fileList.SelectionPushes;
            captures.Clear();
            Isolation.Check(fileList.BeginMarqueeAt(start.Content, ModifierKeys.None), "矩形選択を始めた");
            var end = NamePoint(fileList, list, 8);
            fileList.UpdateMarqueeTo(end.Content);
            Ui.Pump();
            CheckSelection(list, vm, Enumerable.Range(2, 7), "修飾キーなし: 3〜9 行目の 7 個");
            Isolation.Check(fileList.SelectionPushes - pushes == 1,
                $"ViewModel へ選択を渡したのは 1 回 (7 個を足しても項目ごとに渡さない。{fileList.SelectionPushes - pushes} 回)");
            Isolation.Check(captures.SequenceEqual(new[] { true }), $"始めるときにマウスを捕まえた (差し替え口に {string.Join(",", captures)})");
            CheckLayer(context, fileList, list, start, end);
            context.Shoot();
            var origin = Offset(list, Root(context));
            context.ShootRegion(new Rect(origin.X, origin.Y, 760, 28 * 12 + 30), 2, "rect");
            fileList.EndMarquee(commit: true);
            Isolation.Check(!fileList.IsMarqueeActive && captures.SequenceEqual(new[] { true, false }) && fileList.MarqueeLayerControl.Shown is null,
                "離したら確定: 矩形選択は終わり、キャプチャを放し、矩形は消えた");
            CheckSelection(list, vm, Enumerable.Range(2, 7), "確定のあとも 7 個");
            CheckTypingDuringMarquee(fileList, list, vm);

            // ---- Ctrl: 始めたときの選択 (2・5 行目) に対して反転 / 取りやめで元に戻る ----
            Select(list, vm.Items[1], vm.Items[4]);
            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.Control), "Ctrl で始めた");
            fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
            Ui.Pump();
            CheckSelection(list, vm, new[] { 1, 2, 3, 5, 6, 7, 8 }, "Ctrl: 2・5 行目に対して 3〜9 行目を反転 (5 行目は外れる)");
            fileList.EndMarquee(commit: false);
            CheckSelection(list, vm, new[] { 1, 4 }, "取りやめで始めたときの選択 (2・5 行目) に戻る");

            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.Shift), "Shift で始めた");
            fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
            Ui.Pump();
            CheckSelection(list, vm, new[] { 1, 2, 3, 4, 5, 6, 7, 8 }, "Shift: 2・5 行目に 3〜9 行目を足す");
            fileList.EndMarquee(commit: false);
            CheckSelection(list, vm, new[] { 1, 4 }, "取りやめで 2・5 行目に戻る");

            // ---- スクロールしてから伸ばす: 画面に無い行も入る (3 行目から 35 行目まで → 33 個) ----
            list.SelectedItems.Clear();
            sv.ScrollToVerticalOffset(0);
            Ui.Pump();
            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "3 行目から始めた (スクロールの位置 0)");
            sv.ScrollToVerticalOffset(sv.ScrollableHeight);
            Ui.Pump();
            var far = NamePoint(fileList, list, 34);
            fileList.UpdateMarqueeTo(far.Content);
            Ui.Pump();
            CheckSelection(list, vm, Enumerable.Range(2, 33), "スクロールしてから 35 行目まで: 3〜35 行目の 33 個");
            var viewport = ViewportOf(sv);
            var row3 = list.ItemContainerGenerator.ContainerFromIndex(2) as FrameworkElement;
            var row3Bottom = row3 is null ? double.NegativeInfinity : row3.TranslatePoint(new Point(0, row3.ActualHeight), viewport).Y;
            Isolation.Check(sv.VerticalOffset > 0 && row3Bottom <= 0,
                $"3 行目は画面に無い (スクロールの位置 {sv.VerticalOffset:0.##}、3 行目の{(row3 is null ? "器は作られていない" : $"下端は表示域の {row3Bottom:0.##}")})");
            var shown = fileList.MarqueeLayerControl.Shown;
            var clip = fileList.MarqueeLayerControl.ShownClip;
            Isolation.Check(shown is { } s && s.Top < clip.Top,
                $"矩形の上端は表示域より上 (中身に固定された始点。矩形 {shown}、表示域 {clip})");
            context.Shoot("scrolled");
            fileList.EndMarquee(commit: true);
            CheckSelection(list, vm, Enumerable.Range(2, 33), "確定のあとも 33 個");

            // ---- 自動スクロール: 終点が表示域の下の端を越えていると、時間とともに下へ動く。終えると止まる ----
            list.SelectedItems.Clear();
            sv.ScrollToVerticalOffset(0);
            Ui.Pump();
            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "自動スクロールの確認を始めた");
            var below = new Point(120, viewport.ActualHeight + 60);
            fileList.UpdateMarqueeTo(below);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Ui.WaitFor(300);
            var moved = sv.VerticalOffset;
            var elapsed = sw.ElapsedMilliseconds;
            Isolation.Check(moved > 0 && vm.SelectedItems.Count > 7,
                $"表示域の下を 60 越えた終点で自動スクロール ({elapsed} ms で {moved:0.##} DIP = {moved / fileList.RowHeight:0.#} 行、選択 {vm.SelectedItems.Count} 個)");
            fileList.EndMarquee(commit: false);
            var stopped = sv.VerticalOffset;
            Ui.WaitFor(200);
            Isolation.Check(Math.Abs(sv.VerticalOffset - stopped) < 0.01 && vm.SelectedItems.Count == 0,
                $"取りやめると自動スクロールは止まり、選択は始めたとき (なし) に戻る (位置 {stopped:0.##} → {sv.VerticalOffset:0.##}、選択 {vm.SelectedItems.Count})");

            sv.ScrollToVerticalOffset(0);
            Ui.Pump();

            // ---- 押す・動かすの経路 (マウスのハンドラーの中身 PressLeft / MoveLeft / ReleaseLeft を、当たり判定の要素と点で呼ぶ) ----
            CheckPressPaths(fileList, list, vm, captures, dragged, ok => captureSucceeds = ok);

            // ---- 矩形選択の間のキー: 選択を動かすキーは処理済みにして一覧へ渡さない。Esc は取りやめ ----
            CheckKeys(fileList, list, vm);

            // ---- 窓から外れた (Unloaded): 途中の矩形選択を取りやめる ----
            Select(list);
            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "Unloaded の確認を始めた");
            fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
            Ui.Pump();
            fileList.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, fileList));
            Ui.Pump();
            Isolation.Check(!fileList.IsMarqueeActive && fileList.MarqueeLayerControl.Shown is null && list.SelectedItems.Count == 0,
                $"Unloaded で矩形選択は取りやめ、矩形は消え、選択は始めたとき (なし) に戻る (途中 {fileList.IsMarqueeActive}、選択 {list.SelectedItems.Count})");

            // ---- 途中で一覧が差し替わる: 取りやめ、始めたときの選択 (1 行目) に戻り、例外が出ない ----
            sv.ScrollToVerticalOffset(0);
            Ui.Pump();
            Select(list, vm.Items[0]);
            var capturesBefore = captures.Count;
            Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "差し替えの確認を始めた");
            fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
            Ui.Pump();
            CheckSelection(list, vm, Enumerable.Range(2, 7), "差し替えの前: 3〜9 行目");
            File.WriteAllBytes(Path.Combine(folder, ExtraName), new byte[16]);
            vm.Refresh();
            var replaced = Ui.WaitUntil(() => vm.Items.Count == RowCount + 1, 10_000);
            Ui.WaitFor(200);
            var first = vm.Items.First(i => i.Name == RowName(0));
            Isolation.Check(replaced && !fileList.IsMarqueeActive && fileList.MarqueeLayerControl.Shown is null && captures.Count == capturesBefore + 2 && !captures[^1],
                $"一覧が差し替わると矩形選択は取りやめ (項目 {vm.Items.Count} 個、途中 {fileList.IsMarqueeActive}、キャプチャ {string.Join(",", captures.Skip(capturesBefore))})");
            Isolation.Check(list.SelectedItems.Count == 1 && ReferenceEquals(list.SelectedItems[0], first) && vm.SelectedItems.Count == 1,
                $"差し替えのあと、選択は始めたときの 1 行目 ({string.Join(" ", list.SelectedItems.Cast<FileItemViewModel>().Select(i => i.Name))})");
            // 例外は Program のディスパッチャーの UnhandledException が数える (あれば終了コード 1)

            // ---- 何も無い所のダブルクリック (設定 list.doubleClickBlankGoesUp)。場所が変わるので最後に行う (元の場所へは finally が戻す) ----
            CheckSingleClick(fileList, list, vm);
            CheckBlankDoubleClick(fileList, list, vm);
        }
        finally
        {
            if (fileList is not null)
            {
                fileList.EndMarquee(commit: false);
                fileList.MarqueeCaptureOverride = null;
                fileList.DragDropOverride = null;
            }
            list?.SelectedItems.Clear();
            try
            {
                File.Delete(Path.Combine(folder, ExtraName));
            }
            catch (IOException)
            {
                // 次のテーマで EnsureFolder が数を確かめる
            }
            if (pane?.ActiveTab is { } tab && !string.Equals(tab.IntendedPath, context.Fixture.Root, StringComparison.OrdinalIgnoreCase))
            {
                service.Navigate(tab.Model, context.Fixture.Root);
                Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            }
            if (fileList is not null && ScrollerOf(fileList.ListControl) is { } scroller)
            {
                scroller.ScrollToVerticalOffset(0);
            }
            service.ActivateGroup(group1.Model);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
            Ui.WaitFor(300);
        }
    }

    /// <summary>行 40 個の確認用のフォルダー (確認用のフォルダーの隣。名前は架空。何度呼んでもよい)。</summary>
    private static string EnsureFolder(SceneContext context)
    {
        var folder = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "marquee");
        Directory.CreateDirectory(folder);
        var stamp = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Local);
        for (var i = 0; i < RowCount; i++)
        {
            var path = Path.Combine(folder, RowName(i));
            File.WriteAllBytes(path, new byte[100 + i * 10]);
            File.SetLastWriteTime(path, stamp.AddHours(i));
        }
        // 前のテーマの差し替えの確認で足したファイル (消えていなければ。無ければ何もしない)
        File.Delete(Path.Combine(folder, ExtraName));
        return folder;
    }

    /// <summary>
    /// final F4: 矩形選択の間の文字の入力は、一覧の名前の頭出し (TextSearch) に届かない。行に PreviewTextInput を流し (作った出来事。合成入力・フォーカスは使わない)、
    /// 矩形選択の間は受け口が処理済みにすること (WPF は処理済みの TextInput を ItemsControl の頭出しに渡さない)、矩形選択の外では処理済みにしないことを見る。
    /// 続く TextInput は流さない (頭出しは行へ本物のフォーカスを動かすため)。選択は矩形選択のまま。
    /// </summary>
    private static void CheckTypingDuringMarquee(FileListView fileList, ListView list, FileListViewModel vm)
    {
        var row = RowAt(list, 4);
        TextCompositionEventArgs Typed(string text) =>
            new(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, row, text)) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };

        var outside = Typed("行3");
        row.RaiseEvent(outside);
        Isolation.Check(!outside.Handled, "矩形選択の外: 文字の入力はそのまま (頭出しへ届く。処理済みにしない)");

        Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "文字の入力の確認: 3 行目から始めた");
        fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
        Ui.Pump();
        var during = Typed("行3");
        row.RaiseEvent(during);
        Ui.Pump();
        Isolation.Check(during.Handled, "矩形選択の間: 文字の入力は処理済み (頭出しで選択が動かない)");
        CheckSelection(list, vm, Enumerable.Range(2, 7), "矩形選択の間に文字を打っても 3〜9 行目の 7 個のまま");
        fileList.EndMarquee(commit: true);
        CheckSelection(list, vm, Enumerable.Range(2, 7), "文字の入力の確認のあとも 7 個");
    }

    private readonly record struct ListPoint(Point InList, Point Content);

    /// <summary>番号 <paramref name="index"/> の行の縦の中央で、最後の列より右の空きの真ん中。</summary>
    private static ListPoint GapPoint(FileListView fileList, ListView list, int index)
    {
        var row = RowAt(list, index);
        var cells = (FrameworkElement)row.Template.FindName("Cells", row);
        var columns = ((GridView)list.View).Columns.Sum(c => c.ActualWidth);
        var left = cells.TranslatePoint(new Point(columns, 0), row).X;
        var p = row.TranslatePoint(new Point((left + row.ActualWidth) / 2, row.ActualHeight / 2), list);
        return new ListPoint(p, fileList.ContentPointFromList(p)!.Value);
    }

    /// <summary>番号 <paramref name="index"/> の行の縦の中央で、名前の文字の上。</summary>
    private static ListPoint NamePoint(FileListView fileList, ListView list, int index)
    {
        var row = RowAt(list, index);
        var text = CellPart<TextBlock>(row, "NameText");
        var p = text.TranslatePoint(new Point(4, text.ActualHeight / 2), list);
        p.Y = row.TranslatePoint(new Point(0, row.ActualHeight / 2), list).Y;
        return new ListPoint(p, fileList.ContentPointFromList(p)!.Value);
    }

    /// <summary>番号の行の器 (今の画面にあるもの。見えていなければ見える位置へ送らずに失敗させる)。</summary>
    private static ListViewItem RowAt(ListView list, int index) =>
        list.ItemContainerGenerator.ContainerFromIndex(index) as ListViewItem
        ?? throw new InvalidOperationException($"row {index} is not realized");

    private static ScrollContentPresenter ViewportOf(ScrollViewer sv) =>
        Descendants<ScrollContentPresenter>(sv).First(p => ReferenceEquals(p.TemplatedParent, sv));

    private static void CheckSelection(ListView list, FileListViewModel vm, IEnumerable<int> expected, string label)
    {
        var want = expected.OrderBy(i => i).ToArray();
        var got = list.SelectedItems.Cast<object>().Select(o => list.Items.IndexOf(o)).OrderBy(i => i).ToArray();
        var vmGot = vm.SelectedItems.Select(o => list.Items.IndexOf(o)).OrderBy(i => i).ToArray();
        Isolation.Check(got.SequenceEqual(want) && vmGot.SequenceEqual(want) && vm.SelectedCount == want.Length,
            $"{label} (一覧 {Rows(got)} / ViewModel {Rows(vmGot)}、ステータスバーの数 {vm.SelectedCount})");
    }

    private static string Rows(int[] indices) => indices.Length == 0 ? "なし" : string.Join(",", indices.Select(i => i + 1)) + " 行目";

    /// <summary>
    /// 押す・動かすの経路 (fix round 1)。OLE のドラッグは差し替え口 (<see cref="FileListView.DragDropOverride"/>) で控えるだけ、キャプチャも差し替え口。
    /// (1) 対照: 単独選択の 3 行目の名前の文字を押して動かす → ドラッグが 1 回始まる (差し替え口と <see cref="FileListView.DragStarts"/> で見える)。
    /// (2) キャプチャに失敗: 3 行目の最後の列より右を押して動かす → 矩形選択もドラッグも始まらない。
    /// (3) キャプチャに成功: 同じ所から 9 行目まで動かす → 矩形選択 (3〜9 行目)。
    /// </summary>
    private static void CheckPressPaths(FileListView fileList, ListView list, FileListViewModel vm, List<bool> captures, List<string[]> dragged, Action<bool> setCapture)
    {
        var dx = SystemParameters.MinimumHorizontalDragDistance + 10;
        var dy = SystemParameters.MinimumVerticalDragDistance + 10;
        DependencyObject? Hit(Point p) => list.InputHitTest(p) as DependencyObject;

        // (1) 対照: 名前の文字からはドラッグ & ドロップ
        Select(list, vm.Items[2]);
        var name = NamePoint(fileList, list, 2).InList;
        var drags = fileList.DragStarts;
        dragged.Clear();
        fileList.PressLeft(Hit(name), name, 1, ModifierKeys.None);
        fileList.MoveLeft(new Point(name.X + dx, name.Y + dy), leftPressed: true);
        fileList.ReleaseLeft(new Point(name.X + dx, name.Y + dy));
        Isolation.Check(fileList.DragStarts == drags + 1 && dragged.Count == 1 && dragged[0].Length == 1 && dragged[0][0] == vm.Items[2].ParsingName && !fileList.IsMarqueeActive,
            $"対照: 選んだ 3 行目の名前の文字を押して動かすとドラッグが始まる (始まった回数 {fileList.DragStarts - drags}、項目 {dragged.Sum(d => d.Length)} 個、矩形選択 {fileList.IsMarqueeActive})");

        // (2) キャプチャに失敗: 空いた所を押していたので、ドラッグ & ドロップにもしない
        Select(list, vm.Items[2]);
        var gap = GapPoint(fileList, list, 2).InList;
        drags = fileList.DragStarts;
        dragged.Clear();
        captures.Clear();
        setCapture(false);
        try
        {
            Isolation.Check(fileList.StartsMarqueeAt(Hit(gap), gap), "3 行目の最後の列より右は矩形選択の場所 (行の上)");
            fileList.PressLeft(Hit(gap), gap, 1, ModifierKeys.None);
            var began = fileList.MoveLeft(new Point(gap.X - dx, gap.Y + dy), leftPressed: true);
            fileList.MoveLeft(new Point(gap.X - 2 * dx, gap.Y + 2 * dy), leftPressed: true);
            fileList.ReleaseLeft(new Point(gap.X - 2 * dx, gap.Y + 2 * dy));
            Ui.Pump();
            Isolation.Check(!began && !fileList.IsMarqueeActive && captures.SequenceEqual(new[] { true }) && fileList.DragStarts == drags && dragged.Count == 0,
                $"キャプチャに失敗すると、矩形選択もドラッグも始まらない (キャプチャの要求 {string.Join(",", captures)}、矩形選択 {fileList.IsMarqueeActive}、ドラッグ {fileList.DragStarts - drags} 回)");
            CheckSelection(list, vm, new[] { 2 }, "キャプチャに失敗したあとも選択は 3 行目のまま");
        }
        finally
        {
            setCapture(true);
        }

        // (3) キャプチャに成功: 同じ経路で矩形選択
        Select(list, vm.Items[2]);
        drags = fileList.DragStarts;
        captures.Clear();
        var to = NamePoint(fileList, list, 8).InList;
        fileList.PressLeft(Hit(gap), gap, 1, ModifierKeys.None);
        var started = fileList.MoveLeft(to, leftPressed: true);
        Ui.Pump();
        Isolation.Check(started && fileList.IsMarqueeActive && fileList.DragStarts == drags, $"押して動かす経路で矩形選択が始まる (ドラッグ {fileList.DragStarts - drags} 回)");
        CheckSelection(list, vm, Enumerable.Range(2, 7), "押して動かす経路: 3〜9 行目");
        fileList.EndMarquee(commit: true);
        fileList.ReleaseLeft(to);
        Isolation.Check(captures.SequenceEqual(new[] { true, false }), $"キャプチャは捕まえて放した ({string.Join(",", captures)})");
    }

    /// <summary>
    /// クリック方法の設定 (list.singleClickOpens。ハンドラーの中身 PressLeft / ReleaseLeft / DoubleClickLeft / HoverAt / HoverSelect を呼ぶ。開く口は差し替えて控えるだけ)。
    /// オフ: 1 回のクリックでは開かない。オン: 名前の上の 1 回のクリックで開き、続くダブルクリックの知らせでは重ねて開かない。何も無い所のクリックでは開かない。
    /// ポイント: 名前の上で下線と手のカーソル。止まると、その項目だけを選ぶ。Shift で範囲、Ctrl で外す。オフなら選ばない。
    /// </summary>
    private static void CheckSingleClick(FileListView fileList, ListView list, FileListViewModel vm)
    {
        DependencyObject? Hit(Point p) => list.InputHitTest(p) as DependencyObject;
        var settings = vm.Main.Settings.List;
        var saved = settings.SingleClickOpens;
        var savedLaunch = vm.LaunchOverride;
        var launched = new List<string>();
        vm.LaunchOverride = launched.Add;
        try
        {
            Select(list);
            var gap = GapPoint(fileList, list, 2).InList;
            var name = NamePoint(fileList, list, 2).InList;
            var third = vm.Items[2].ParsingName;
            void Click(Point p)
            {
                fileList.PressLeft(Hit(p), p, 1, ModifierKeys.None);
                fileList.ReleaseLeft(p);
            }

            settings.SingleClickOpens = false;
            Click(name);
            fileList.HoverAt(Hit(name), name);
            fileList.HoverSelect(vm.Items[4], ModifierKeys.None);
            Ui.WaitFor(200);
            Isolation.Check(launched.Count == 0 && list.SelectedItems.Count == 0 && list.Cursor is null,
                $"クリック方法オフ: 1 回のクリックでは開かず、ポイントでは選ばない (開いた {launched.Count} 個、選択 {list.SelectedItems.Count} 個、カーソル {list.Cursor})");

            settings.SingleClickOpens = true;
            Click(gap);
            Ui.WaitFor(200);
            Isolation.Check(launched.Count == 0, $"クリック方法オン: 何も無い所 (最後の列より右) の 1 回のクリックでは開かない (開いた {launched.Count} 個)");

            Click(name);
            Ui.WaitUntil(() => launched.Count == 1, 5_000);
            fileList.PressLeft(Hit(name), name, 2, ModifierKeys.None);
            fileList.DoubleClickLeft(Hit(name));
            fileList.ReleaseLeft(name);
            Ui.WaitFor(200);
            Isolation.Check(launched.Count == 1 && launched[0] == third,
                $"クリック方法オン: 名前の上の 1 回のクリックで、その行 (3 行目) の項目を開き、2 回目のクリックでは重ねて開かない (開いた {launched.Count} 個、3 行目 {launched.FirstOrDefault() == third})");

            fileList.HoverAt(Hit(name), name);
            var text = CellPart<TextBlock>(RowAt(list, 2), "NameText");
            Isolation.Check(list.Cursor == Cursors.Hand && text.TextDecorations.Count > 0, $"クリック方法オン: 名前の上では手のカーソルと下線 (カーソル {list.Cursor}、下線 {text.TextDecorations.Count})");
            fileList.HoverAt(Hit(gap), gap);
            Isolation.Check(list.Cursor is null && text.TextDecorations.Count == 0, $"クリック方法オン: 何も無い所へ動くと、カーソルと下線が戻る (カーソル {list.Cursor}、下線 {text.TextDecorations.Count})");

            fileList.HoverSelect(vm.Items[4], ModifierKeys.None);
            CheckSelection(list, vm, new[] { 4 }, "ポイントで止まる: 5 行目だけ");
            fileList.HoverSelect(vm.Items[6], ModifierKeys.Shift);
            CheckSelection(list, vm, new[] { 4, 5, 6 }, "Shift を押してポイント: 5〜7 行目");
            fileList.HoverSelect(vm.Items[5], ModifierKeys.Control);
            CheckSelection(list, vm, new[] { 4, 6 }, "Ctrl を押してポイント: 6 行目を外す");
            Isolation.Check(launched.Count == 1, $"ポイントでの選択では開かない (開いた {launched.Count} 個)");
        }
        finally
        {
            settings.SingleClickOpens = saved;
            vm.LaunchOverride = savedLaunch;
            Select(list);
        }
    }

    /// <summary>
    /// 何も無い所 (3 行目の最後の列より右) のダブルクリック (ハンドラーの中身 PressLeft / DoubleClickLeft を呼ぶ。開く口は差し替えて控えるだけ)。
    /// 設定がオフ: 今までどおり行の項目を開き、場所は変わらない。オン: 名前の文字の上は項目を開く。何も無い所は何も開かずに上のフォルダーへ移る。
    /// </summary>
    private static void CheckBlankDoubleClick(FileListView fileList, ListView list, FileListViewModel vm)
    {
        DependencyObject? Hit(Point p) => list.InputHitTest(p) as DependencyObject;
        var settings = vm.Main.Settings.List;
        var savedSetting = settings.DoubleClickBlankGoesUp;
        var savedLaunch = vm.LaunchOverride;
        var launched = new List<string>();
        vm.LaunchOverride = launched.Add;
        try
        {
            Select(list);
            var gap = GapPoint(fileList, list, 2).InList;
            var name = NamePoint(fileList, list, 2).InList;
            var here = vm.FolderParsingName;
            var parent = Path.GetDirectoryName(here);
            var third = vm.Items[2].ParsingName;
            bool DoubleClick(Point p)
            {
                fileList.PressLeft(Hit(p), p, 2, ModifierKeys.None);
                var handled = fileList.DoubleClickLeft(Hit(p));
                fileList.ReleaseLeft(p);
                return handled;
            }

            settings.DoubleClickBlankGoesUp = false;
            var off = DoubleClick(gap);
            Ui.WaitUntil(() => launched.Count == 1, 5_000);
            Ui.WaitFor(200);
            Isolation.Check(off && launched.Count == 1 && launched[0] == third && vm.FolderParsingName == here,
                $"設定オフ: 最後の列より右のダブルクリックは今までどおり、その行 (3 行目) の項目を開く (処理済み {off}、開いた {launched.Count} 個、3 行目 {launched.FirstOrDefault() == third}、場所は変わらない {vm.FolderParsingName == here})");

            settings.DoubleClickBlankGoesUp = true;
            launched.Clear();
            var onName = DoubleClick(name);
            Ui.WaitUntil(() => launched.Count == 1, 5_000);
            Ui.WaitFor(200);
            Isolation.Check(onName && launched.Count == 1 && launched[0] == third && vm.FolderParsingName == here,
                $"設定オン: 名前の文字の上のダブルクリックは、その行 (3 行目) の項目を開く (処理済み {onName}、開いた {launched.Count} 個、3 行目 {launched.FirstOrDefault() == third}、場所は変わらない {vm.FolderParsingName == here})");

            launched.Clear();
            var onGap = DoubleClick(gap);
            var moved = Ui.WaitUntil(() => string.Equals(vm.FolderParsingName, parent, StringComparison.OrdinalIgnoreCase), 10_000);
            Isolation.Check(onGap && moved && launched.Count == 0,
                $"設定オン: 最後の列より右のダブルクリックは上のフォルダーへ移り、何も開かない (処理済み {onGap}、移った {moved}、開いた {launched.Count} 個)");
        }
        finally
        {
            settings.DoubleClickBlankGoesUp = savedSetting;
            vm.LaunchOverride = savedLaunch;
        }
    }

    /// <summary>
    /// 矩形選択の間のキー (fix round 1)。行の器に、自分で作った KeyEventArgs で PreviewKeyDown を流す (合成入力・フォーカスなし)。処理済みになったときだけ、
    /// 本物の入力と同じく同じ引数で KeyDown を流す (一覧の既定の処理は処理済みのキーを扱わない。処理済みにならなければ流さない: 一覧がフォーカスを動かさないように)。
    /// </summary>
    private static void CheckKeys(FileListView fileList, ListView list, FileListViewModel vm)
    {
        Select(list);
        Isolation.Check(fileList.BeginMarqueeAt(GapPoint(fileList, list, 2).Content, ModifierKeys.None), "キーの確認を始めた");
        fileList.UpdateMarqueeTo(NamePoint(fileList, list, 8).Content);
        Ui.Pump();
        var row = RowAt(list, 5);
        var source = PresentationSource.FromVisual(row)!;
        KeyEventArgs Raise(Key key, bool thenKeyDown)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            row.RaiseEvent(args);
            if (thenKeyDown && args.Handled)
            {
                args.RoutedEvent = Keyboard.KeyDownEvent;
                row.RaiseEvent(args);
            }
            return args;
        }
        var keys = new[] { Key.Down, Key.Up, Key.Left, Key.Right, Key.Home, Key.End, Key.PageDown, Key.PageUp, Key.Space };
        var unhandled = keys.Where(k => !Raise(k, thenKeyDown: true).Handled).ToList();
        Ui.Pump();
        Isolation.Check(unhandled.Count == 0 && fileList.IsMarqueeActive,
            $"矩形選択の間、矢印・Home / End・PageUp / PageDown・Space は処理済み (処理されなかったキー {(unhandled.Count == 0 ? "なし" : string.Join(",", unhandled))})");
        CheckSelection(list, vm, Enumerable.Range(2, 7), "キーのあとも選択は 3〜9 行目のまま");
        Isolation.Check(FileListView.IsSelectionKey(Key.A, ModifierKeys.Control) && !FileListView.IsSelectionKey(Key.A, ModifierKeys.None),
            "Ctrl+A も処理済みにするキー (A だけは対象外。実キーの Ctrl は流せないので判定の関数で主張)");
        var esc = Raise(Key.Escape, thenKeyDown: false);
        Ui.Pump();
        Isolation.Check(esc.Handled && !fileList.IsMarqueeActive, "Esc は取りやめ");
        CheckSelection(list, vm, Array.Empty<int>(), "Esc で始めたときの選択 (なし) に戻る");
        var after = Raise(Key.Down, thenKeyDown: false);
        Isolation.Check(!after.Handled, "矩形選択の外では、矢印を処理済みにしない (PreviewKeyDown だけ流して確認)");
    }

    /// <summary>始まる場所: 点の当たり判定で引いた要素と、その点から決める (押さない)。</summary>
    private static void CheckStartPlaces(FileListView fileList, ListView list, FileListViewModel vm)
    {
        bool StartsAt(Point p) => fileList.StartsMarqueeAt(list.InputHitTest(p) as DependencyObject, p);
        var item = Item(vm, "01_総務");
        var row = Row(list, item);
        var cells = (FrameworkElement)row.Template.FindName("Cells", row);
        var grid = (GridView)list.View;
        double ColumnLeft(string key)
        {
            var left = 0.0;
            foreach (var c in grid.Columns)
            {
                if (c.Header is GridViewColumnHeader { Tag: string k } && k == key)
                {
                    return left;
                }
                left += c.ActualWidth;
            }
            throw new InvalidOperationException(key);
        }
        double ColumnWidth(string key) => grid.Columns.First(c => c.Header is GridViewColumnHeader { Tag: string k } && k == key).ActualWidth;
        Point InCells(double x) => cells.TranslatePoint(new Point(x, row.ActualHeight / 2), list);
        var text = CellPart<TextBlock>(row, "NameText");
        var icon = CellPart<Image>(row, "NameIcon");
        var textWidth = FileListView.NameTextWidth(text);
        var onText = text.TranslatePoint(new Point(textWidth / 2, text.ActualHeight / 2), list);
        var onIcon = icon.TranslatePoint(new Point(8, 8), list);
        var nameLeft = ColumnLeft(ListingColumns.Name);
        var nameWidth = ColumnWidth(ListingColumns.Name);
        var textRight = text.TranslatePoint(new Point(textWidth, 0), cells).X;
        // V01: 名前の列の左から NameHitMinWidth (200) までは、名前が短くても名前の上。何も無い所はその右 (と、長い名前の文字より右)
        var hitRight = Math.Max(textRight, nameLeft + MarqueeMath.NameHitMinWidth);
        var nameGap = InCells((hitRight + nameLeft + nameWidth) / 2);
        var shortGap = InCells(textRight + 8);
        var modified = InCells(ColumnLeft(ListingColumns.Modified) + ColumnWidth(ListingColumns.Modified) - 3);
        var total = grid.Columns.Sum(c => c.ActualWidth);
        var right = InCells(total + 20);
        var last = Row(list, vm.Items[^1]);
        var below = last.TranslatePoint(new Point(120, last.ActualHeight + 20), list);
        var header = Descendants<GridViewColumnHeader>(list).First(h => h.Tag is string k && k == ListingColumns.Name);
        var onHeader = header.TranslatePoint(new Point(20, header.ActualHeight / 2), list);
        Isolation.Check(textRight + 8 < nameLeft + MarqueeMath.NameHitMinWidth - 8 && hitRight + 8 < nameLeft + nameWidth,
            $"確認の前提: 名前が短く (文字の右端 {textRight:0.##} が、列の左 {nameLeft:0.##} + 200 より左)、200 より右に空きがある (列の右端 {nameLeft + nameWidth:0.##})");
        Isolation.Check(StartsAt(nameGap), "名前の列の、列の左から 200 より右の空き → 矩形選択");
        Isolation.Check(!StartsAt(shortGap) && ReferenceEquals(fileList.RightClickItemAt(list.InputHitTest(shortGap) as DependencyObject, shortGap), item),
            "V01: 短い名前の文字の右でも、列の左から 200 までは名前の上 → ドラッグ & ドロップ、右クリックはその行の項目");
        Isolation.Check(StartsAt(right), "最後の列より右 → 矩形選択");
        Isolation.Check(StartsAt(below), "最後の行より下 → 矩形選択");
        Isolation.Check(!StartsAt(onText), "名前の文字の上 → ドラッグ & ドロップ");
        Isolation.Check(!StartsAt(onIcon), "アイコンの上 → ドラッグ & ドロップ");
        Isolation.Check(!StartsAt(modified), "更新日時の列 (文字の右の空きでも) → ドラッグ & ドロップ");
        Isolation.Check(!StartsAt(onHeader), "列見出し → 始めない");

        // 右クリックの項目 (K12): 矩形選択が始まる場所は「何もない所」(項目なし = フォルダーのメニュー)、それ以外の行の上はその行の項目
        FileItemViewModel? RightAt(Point p) => fileList.RightClickItemAt(list.InputHitTest(p) as DependencyObject, p);
        Isolation.Check(RightAt(nameGap) is null, $"右クリック: 名前の列の、列の左から 200 より右の空き → 項目なし ({RightAt(nameGap)?.Name ?? "なし"})");
        Isolation.Check(RightAt(right) is null, $"右クリック: 最後の列より右 → 項目なし ({RightAt(right)?.Name ?? "なし"})");
        Isolation.Check(RightAt(below) is null, "右クリック: 最後の行より下 → 項目なし");
        Isolation.Check(ReferenceEquals(RightAt(onText), item), "右クリック: 名前の文字の上 → その行の項目");
        Isolation.Check(ReferenceEquals(RightAt(onIcon), item), "右クリック: アイコンの上 → その行の項目");
        Isolation.Check(ReferenceEquals(RightAt(modified), item), "右クリック: 更新日時の列 → その行の項目");

        // 文字が空のセル (L07): フォルダーの行のサイズのセルは「何もない所」。左ボタンは変えない (矩形選択は始まらない)
        var fileItem = vm.Items.FirstOrDefault(i => !i.IsDirectory && i.SizeText.Length > 0);
        Isolation.Check(item.IsDirectory && item.SizeText.Length == 0 && item.ModifiedText.Length > 0 && fileItem is not null,
            $"確認の前提: {item.Name} はフォルダーでサイズの文字が空・更新日時に文字がある、サイズに文字のあるファイルの行がある (サイズ「{item.SizeText}」、更新日時「{item.ModifiedText}」、ファイル {fileItem?.Name ?? "なし"})");
        var sizeLeft = ColumnLeft(ListingColumns.Size);
        var sizeWidth = ColumnWidth(ListingColumns.Size);
        var folderSize = InCells(sizeLeft + sizeWidth / 2);
        var folderModified = InCells(ColumnLeft(ListingColumns.Modified) + ColumnWidth(ListingColumns.Modified) / 2);
        Isolation.Check(RightAt(folderSize) is null, $"右クリック: フォルダーの行のサイズのセル (文字が空) → 項目なし ({RightAt(folderSize)?.Name ?? "なし"})");
        Isolation.Check(!StartsAt(folderSize), "左ボタン: フォルダーの行のサイズのセルは今までどおり矩形選択を始めない (ドラッグ & ドロップ)");
        Isolation.Check(ReferenceEquals(RightAt(folderModified), item), "右クリック: フォルダーの行の更新日時のセル (文字がある) → その行の項目");
        if (fileItem is not null)
        {
            var fileRow = Row(list, fileItem);
            var fileCells = (FrameworkElement)fileRow.Template.FindName("Cells", fileRow);
            var fileSize = fileCells.TranslatePoint(new Point(sizeLeft + sizeWidth / 2, fileRow.ActualHeight / 2), list);
            Isolation.Check(ReferenceEquals(RightAt(fileSize), fileItem), $"右クリック: ファイルの行のサイズのセル (文字がある) → その行の項目 ({RightAt(fileSize)?.Name ?? "なし"})");
        }
    }

    /// <summary>
    /// 「一覧」表示 (V01 は「詳細」だけ。外部の点検 (V01〜V03) の 3): 短い名前の文字のすぐ右の、行の上の空きは、今までどおり矩形選択の場所。
    /// 「一覧」も詳細と同じ GridView を使うので、表示形式で分けていないと、ここが名前の上になる。最後に詳細表示へ戻す。
    /// </summary>
    private static void CheckListModeKeepsTextWidth(FileListView fileList, ListView list, FileListViewModel vm)
    {
        vm.SetMode(ViewMode.List);
        Ui.WaitFor(300);
        try
        {
            var item = Item(vm, "01_総務");
            var row = Row(list, item);
            var text = CellPart<TextBlock>(row, "NameText");
            var p = text.TranslatePoint(new Point(FileListView.NameTextWidth(text) + 8, text.ActualHeight / 2), list);
            var hit = list.InputHitTest(p) as DependencyObject;
            var onRow = ReferenceEquals(ItemsControl.ContainerFromElement(list, hit), row);
            Isolation.Check(onRow && fileList.StartsMarqueeAt(hit, p) && !fileList.IsOnNameText(hit, p),
                $"一覧表示: 短い名前の文字の 8 右 (行の上 {onRow}) は、今までどおり矩形選択の場所 ({fileList.StartsMarqueeAt(hit, p)})、名前の上でない ({!fileList.IsOnNameText(hit, p)})");
        }
        finally
        {
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);
        }
    }

    /// <summary>アイコン表示: 項目の上では始まらない、項目の無い所で始まる。矩形は器の矩形との交差で選ぶ。最後に詳細表示へ戻す。</summary>
    private static void CheckIconMode(FileListView fileList, ListView list, FileListViewModel vm)
    {
        bool StartsAt(Point p) => fileList.StartsMarqueeAt(list.InputHitTest(p) as DependencyObject, p);
        vm.SetMode(ViewMode.Icons);
        Ui.WaitFor(300);
        try
        {
            var a = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
            var b = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
            var lastItem = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1);
            var onItem = a.TranslatePoint(new Point(a.ActualWidth / 2, a.ActualHeight / 2), list);
            var belowAll = lastItem.TranslatePoint(new Point(lastItem.ActualWidth / 2, lastItem.ActualHeight + 30), list);
            Isolation.Check(!StartsAt(onItem), "アイコン表示: 項目の上 → ドラッグ & ドロップ");
            Isolation.Check(StartsAt(belowAll), "アイコン表示: 項目の無い所 → 矩形選択");
            Isolation.Check(ReferenceEquals(fileList.RightClickItemAt(list.InputHitTest(onItem) as DependencyObject, onItem), a.DataContext),
                "アイコン表示: 右クリック: 項目の上 → その項目");
            Isolation.Check(fileList.RightClickItemAt(list.InputHitTest(belowAll) as DependencyObject, belowAll) is null,
                "アイコン表示: 右クリック: 項目の無い所 → 項目なし");
            Isolation.Check(!fileList.EmptyCellAt(list.InputHitTest(onItem) as DependencyObject, onItem),
                "アイコン表示: 項目の上は文字が空のセルではない (列が無い)");
            var bTop = b.TranslatePoint(new Point(0, 0), list);
            Isolation.Check(Math.Abs(bTop.Y - a.TranslatePoint(new Point(0, 0), list).Y) < 0.5, "アイコン表示: 1 つ目と 2 つ目は同じ段");
            list.SelectedItems.Clear();
            Ui.Pump();
            var from = fileList.ContentPointFromList(onItem)!.Value;
            var to = fileList.ContentPointFromList(b.TranslatePoint(new Point(b.ActualWidth / 2, b.ActualHeight / 2), list))!.Value;
            fileList.BeginMarqueeAt(from, ModifierKeys.None);
            fileList.UpdateMarqueeTo(to);
            Ui.Pump();
            CheckSelection(list, vm, new[] { 0, 1 }, "アイコン表示: 1・2 つ目の器に触れる矩形で 2 個");
            fileList.EndMarquee(commit: true);
        }
        finally
        {
            list.SelectedItems.Clear();
            vm.SetMode(ViewMode.Details);
            Ui.WaitFor(300);
        }
    }

    /// <summary>部位の確認: 矩形の位置 (始点と終点の表示域の位置)・表示域で切る (列見出しの上に出ない)・枠の画素は Tnd.MarqueeBorder (ハイコントラストでは選択行の地と見分けられる)・中の画素は Accent を 0.2 で重ねた色。</summary>
    private static void CheckLayer(SceneContext context, FileListView fileList, ListView list, ListPoint start, ListPoint end)
    {
        var layer = fileList.MarqueeLayerControl;
        if (!Isolation.Check(layer.Shown is not null, "矩形を描いている"))
        {
            return;
        }
        var rect = layer.Shown!.Value;
        var a = list.TranslatePoint(start.InList, layer);
        var b = list.TranslatePoint(end.InList, layer);
        Isolation.Check(Math.Abs(rect.Left - Math.Round(Math.Min(a.X, b.X))) < 0.01 && Math.Abs(rect.Right - Math.Round(Math.Max(a.X, b.X))) < 0.01
                && Math.Abs(rect.Top - Math.Round(Math.Min(a.Y, b.Y))) < 0.01 && Math.Abs(rect.Bottom - Math.Round(Math.Max(a.Y, b.Y))) < 0.01,
            $"矩形は始点と終点を結ぶ ({rect}、始点 {a.X:0.##},{a.Y:0.##}、終点 {b.X:0.##},{b.Y:0.##})");
        var header = Descendants<GridViewColumnHeader>(list).First(h => h.Tag is string k && k == ListingColumns.Name);
        var headerBottom = header.TranslatePoint(new Point(0, header.ActualHeight), layer).Y;
        var clip = layer.ShownClip;
        Isolation.Check(clip.Top >= headerBottom - 0.01 && clip.Height > 0,
            $"矩形を描く範囲は列見出しの下から (表示域 {clip}、見出しの下端 {headerBottom:0.##})");
        Isolation.Check(!layer.IsHitTestVisible && !layer.AllowDrop && PaneChecks.Is(layer.Brush, "Tnd.Accent"),
            $"層は当たり判定なし・AllowDrop なし・色は Tnd.Accent ({Describe(layer.Brush)})");

        var root = Root(context);
        var scale = VisualTreeHelper.GetDpi(context.Window).DpiScaleX;
        var with = Ui.RenderWindowContent(context.Window, scale);
        layer.Visibility = Visibility.Hidden;
        Ui.Pump();
        var without = Ui.RenderWindowContent(context.Window, scale);
        layer.Visibility = Visibility.Visible;
        Ui.Pump();
        var accent = ColorOf("Tnd.Accent");
        // 中: 右の空きの中 (文字の無い所)、矩形の右端から 10 内側、縦は矩形の中央
        var inside = Local(layer, root, rect.Right - 10, rect.Top + rect.Height / 2);
        var ix = (int)Math.Round(inside.X);
        var iy = (int)Math.Round(inside.Y);
        var under = Ui.PixelAt(without, ix, iy);
        var expected = Blend(accent, under, MarqueeLayer.FillOpacity);
        var actual = Ui.PixelAt(with, ix, iy);
        Isolation.Check(Near(actual, expected, 3),
            $"矩形の中: ({ix},{iy}) = #{actual:X6}、下の色 #{under:X6} に Accent #{accent:X6} を 0.2 で重ねた #{expected:X6} (差 3 以内)");
        // 枠の色: Tnd.MarqueeBorder (ふだんは Accent と同じ色、ハイコントラストでは HighlightText)
        var border = ColorOf("Tnd.MarqueeBorder");
        Isolation.Check(PaneChecks.Is(layer.BorderBrush, "Tnd.MarqueeBorder")
                && (context.HighContrast ? border == Rgb(SystemColors.HighlightTextColor) : border == accent),
            $"枠は Tnd.MarqueeBorder #{border:X6} ({(context.HighContrast ? "ハイコントラスト: HighlightText" : "Accent と同じ色")})");
        // 枠 (1 DIP の線は縁の内側): 縁を横切る 3 画素のどれかが枠の色。縁は選択行 (3〜9 行目) の上を通る
        foreach (var (what, x, y, acrossX) in new[]
                 {
                     ("左の縁", rect.Left + 0.5, rect.Top + rect.Height / 2, true),
                     ("下の縁", rect.Left + rect.Width / 2, rect.Bottom - 0.5, false),
                 })
        {
            var at = Local(layer, root, x, y);
            var cx = (int)Math.Floor(at.X);
            var cy = (int)Math.Floor(at.Y);
            var run = Enumerable.Range(-1, 3)
                .Select(d => acrossX ? Ui.PixelAt(with, cx + d, cy) : Ui.PixelAt(with, cx, cy + d))
                .ToList();
            var bg = Ui.PixelAt(without, cx, cy);
            Isolation.Check(run.Any(p => Near(p, border, 6)),
                $"枠の{what}は #{border:X6} ({string.Join(" ", run.Select(p => $"#{p:X6}"))})");
            if (context.HighContrast)
            {
                // 選択行の地 (Highlight) の上でも見分けられる: 縁の画素の 1 つが、層を隠したときの同じ所の色 (行の地) と違う
                Isolation.Check(bg == ColorOf("Tnd.SelectedRow") && run.Any(p => !Near(p, bg, 40)),
                    $"ハイコントラスト: 枠の{what}は選択行の地 #{bg:X6} と見分けられる ({string.Join(" ", run.Select(p => $"#{p:X6}"))})");
            }
        }
    }

    private static uint Blend(uint top, uint bottom, double alpha)
    {
        uint Channel(int shift) => (uint)Math.Round(((top >> shift) & 0xFF) * alpha + ((bottom >> shift) & 0xFF) * (1 - alpha));
        return (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
    }
}
