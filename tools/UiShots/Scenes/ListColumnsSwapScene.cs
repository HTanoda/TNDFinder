using System.Windows;
using System.Windows.Controls;
using TndFinder.App.Controls;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.Core.Listing;
using TndFinder.Core.Model;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// list-columns-swap: 一覧の列がタブ (一覧の ViewModel) の差し替えに付いていく (feedback-2 Task 2)。グループ 2 のペイン 1 つに架空のフォルダーのタブを 5 つ開き、
/// 同じ <see cref="FileListView"/> の DataContext を A → B → C → E → D → A と差し替えて、数で主張する:
/// (a) A → B (列が同じ、B は更新日時の降順): 列の <see cref="GridViewColumn"/> が差し替えの前と同じもの。B の並べ替えの列の見出しだけが三角と Text1、A の並べ替えの列だった見出しは三角なし。
/// (b) B → C (キーと順が同じ、幅が 2 つ違う): 列は同じもの、各列の幅が C の指定。保存の待ちが始まっていない。保存の遅れ (400 ms) より長く待っても A / B / C の Columns が最初のまま。
/// (c) C → E (列の数が違う)、E → D (列の順が違う): 列が新しい一覧の指定と順・幅とも同じ。
/// (d) D → A: A の指定に戻る。
/// (e) A の列を既定にしてから、一度も表示していないタブ (一覧の ViewModel がまだ無いので、一覧の View は ViewModel が空の状態を通る) へ:
/// 列は同じもの (作り直さない)。そのあと列の幅を変えると保存の待ちが始まり、新しいタブの Columns に保存される (列の幅の見張りが付き直している)。
/// フォルダーは場面専用 (フォルダーごとの表示の記憶をほかの場面のフォルダーに残さない)。最後にタブを閉じ、グループ 1 に戻す。
/// </summary>
internal sealed class ListColumnsSwapScene : IScene
{
    // FileListView の _saveColumnsTimer の間隔 (TimeSpan.FromMilliseconds(400)) より十分長く
    private const int PastSaveDelayMs = 1_000;

    private static readonly string[] Folders = { "列確認_01_見積", "列確認_02_報告", "列確認_03_会議", "列確認_04_図面", "列確認_05_写真" };

    // (e) 一度も表示しないタブのフォルダー (表示の記憶が無い = 列は既定)。テーマの走りごとに別のフォルダーにする
    // (同じ走りの前のテーマで表示して幅を変えると、フォルダーの表示の記憶に残り、もう「一度も表示していない」にならない)
    private const string FreshFolderStem = "列確認_06_新規";

    private static readonly (string Name, int Bytes)[] Files =
    {
        ("見積書_01.xlsx", 18_432),
        ("議事録_02.docx", 22_016),
        ("メモ_03.txt", 1_024),
    };

    private static readonly ColumnSpec[] SpecA =
    {
        new(ListingColumns.Name, 340), new(ListingColumns.Modified, 180), new(ListingColumns.Type, 150), new(ListingColumns.Size, 100),
    };

    // A と同じ列 (並べ替えだけ違う)
    private static readonly ColumnSpec[] SpecB = SpecA.ToArray();

    // キーと順は A と同じ、幅が 2 つ違う (名前・種類)
    private static readonly ColumnSpec[] SpecC =
    {
        new(ListingColumns.Name, 300), new(ListingColumns.Modified, 180), new(ListingColumns.Type, 120), new(ListingColumns.Size, 100),
    };

    // 順が違う (種類が 2 番目)
    private static readonly ColumnSpec[] SpecD =
    {
        new(ListingColumns.Name, 320), new(ListingColumns.Type, 140), new(ListingColumns.Modified, 170), new(ListingColumns.Size, 90),
    };

    // 数が違う (種類なしの 3 列)
    private static readonly ColumnSpec[] SpecE =
    {
        new(ListingColumns.Name, 360), new(ListingColumns.Modified, 200), new(ListingColumns.Size, 110),
    };

    public string Name => "list-columns-swap";

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var group1 = main.ActiveGroup!;
        var group2 = main.Groups[1];
        var opened = new List<TabModel>();
        TabModel? originalTab = null;
        try
        {
            var root = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "columns");
            var freshFolder = $"{FreshFolderStem}_{context.Theme}";
            foreach (var folder in Folders.Append(freshFolder))
            {
                foreach (var (name, bytes) in Files)
                {
                    var path = Path.Combine(root, folder, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, new byte[bytes]);
                }
            }

            service.ActivateGroup(group2.Model);
            Settle(main, 300);
            var pane = main.ActiveGroup!.Panes[0];
            originalTab = pane.ActiveTab!.Model;
            var fileList = FileListOf(ViewOf(context, pane));
            var grid = (GridView)fileList.ListControl.View;
            foreach (var folder in Folders)
            {
                opened.Add(service.OpenTab(pane.Model, Path.Combine(root, folder), activate: false));
            }

            // 準備: 各タブを一度表示して、列と並べ替えを決める (表示中に決めるので、ここでの作り直しは数えない)
            var specs = new[] { SpecA, SpecB, SpecC, SpecD, SpecE };
            var sorts = new[]
            {
                (ListingColumns.Name, false), (ListingColumns.Modified, true), (ListingColumns.Name, false),
                (ListingColumns.Type, false), (ListingColumns.Size, true),
            };
            var lists = new FileListViewModel[opened.Count];
            for (var i = 0; i < opened.Count; i++)
            {
                lists[i] = Show(main, pane, fileList, opened[i], $"準備 {Folders[i]}");
                lists[i].SetColumns(specs[i]);
                SetSort(lists[i], sorts[i].Item1, sorts[i].Item2);
                Ui.WaitFor(PastSaveDelayMs);
                Isolation.Check(lists[i].Columns.SequenceEqual(specs[i]) && lists[i].SortColumn == sorts[i].Item1 && lists[i].SortDescending == sorts[i].Item2,
                    $"準備 {Folders[i]}: 列 {Describe(lists[i].Columns)}、並べ替え {lists[i].SortColumn} {(lists[i].SortDescending ? "降順" : "昇順")}");
            }
            var (a, b, c, d, e) = (lists[0], lists[1], lists[2], lists[3], lists[4]);
            var tabA = opened[0];

            Show(main, pane, fileList, tabA, "A を表示");
            Isolation.Check(SpecsOf(grid).SequenceEqual(SpecA), $"A の列 {Describe(SpecsOf(grid))} = A の指定 {Describe(SpecA)}");
            var before = new[] { a.Columns.ToArray(), b.Columns.ToArray(), c.Columns.ToArray() };

            // (a) A → B: 列が同じ。列は同じもの、並べ替えの印は B に付いていく
            var columnsA = grid.Columns.ToList();
            Show(main, pane, fileList, opened[1], "(a) A → B");
            var sameA = SameColumns(columnsA, grid);
            Isolation.Check(sameA == columnsA.Count && grid.Columns.Count == columnsA.Count,
                $"(a) A → B: 列の GridViewColumn が差し替えの前と同じもの ({sameA} / {columnsA.Count} 本、今 {grid.Columns.Count} 本)");
            Isolation.Check(SpecsOf(grid).SequenceEqual(SpecB), $"(a) A → B: 列 {Describe(SpecsOf(grid))} = B の指定");
            CheckSortHeaders(grid, b, "(a) A → B");
            Isolation.Check(!fileList.ColumnSavePending, "(a) A → B: 列の保存の待ちが始まっていない");

            // (b) B → C: キーと順が同じで幅が 2 つ違う。列は同じもの、幅は C の指定。保存の遅れの後も Columns は最初のまま
            var columnsB = grid.Columns.ToList();
            Show(main, pane, fileList, opened[2], "(b) B → C");
            var sameB = SameColumns(columnsB, grid);
            Isolation.Check(sameB == columnsB.Count && grid.Columns.Count == columnsB.Count,
                $"(b) B → C: 列の GridViewColumn が差し替えの前と同じもの ({sameB} / {columnsB.Count} 本)");
            var widthsOk = grid.Columns.Count == SpecC.Length && grid.Columns.Select((col, i) => col.Width == SpecC[i].Width).All(x => x);
            Isolation.Check(widthsOk, $"(b) B → C: 各列の Width が C の指定 ({string.Join(" / ", grid.Columns.Select(col => col.Width.ToString("0.##")))}、指定 {Describe(SpecC)})");
            CheckSortHeaders(grid, c, "(b) B → C");
            Isolation.Check(!fileList.ColumnSavePending, "(b) B → C: 幅を置き換えても列の保存の待ちが始まっていない");
            Ui.WaitFor(PastSaveDelayMs);
            Isolation.Check(a.Columns.SequenceEqual(before[0]) && b.Columns.SequenceEqual(before[1]) && c.Columns.SequenceEqual(before[2]),
                $"(b) 保存の遅れ ({PastSaveDelayMs} ms) の後も Columns が最初のまま: A {Describe(a.Columns)} / B {Describe(b.Columns)} / C {Describe(c.Columns)}");

            // (c) C → E (数が違う)、E → D (順が違う): 列が新しい指定どおり
            Show(main, pane, fileList, opened[4], "(c) C → E");
            Isolation.Check(SpecsOf(grid).SequenceEqual(SpecE), $"(c) C → E (列の数が違う): 列 {Describe(SpecsOf(grid))} = E の指定 {Describe(SpecE)}");
            CheckSortHeaders(grid, e, "(c) C → E");
            Show(main, pane, fileList, opened[3], "(c) E → D");
            Isolation.Check(SpecsOf(grid).SequenceEqual(SpecD), $"(c) E → D (列の順が違う): 列 {Describe(SpecsOf(grid))} = D の指定 {Describe(SpecD)}");
            CheckSortHeaders(grid, d, "(c) E → D");

            // (d) D → A
            Show(main, pane, fileList, tabA, "(d) D → A");
            Isolation.Check(SpecsOf(grid).SequenceEqual(SpecA), $"(d) D → A: 列 {Describe(SpecsOf(grid))} = A の指定 {Describe(SpecA)}");
            CheckSortHeaders(grid, a, "(d) D → A");
            Ui.WaitFor(PastSaveDelayMs);
            Isolation.Check(a.Columns.SequenceEqual(SpecA) && b.Columns.SequenceEqual(SpecB) && c.Columns.SequenceEqual(SpecC)
                    && d.Columns.SequenceEqual(SpecD) && e.Columns.SequenceEqual(SpecE),
                "最後に、どのタブの Columns も準備のときの指定のまま");

            // (e) 一度も表示していないタブへ (一覧の ViewModel はまだ無い: 表示が空の DataContext を通る)。列が同じなら列は同じもの、
            // 差し替えのあとも列の幅の見張りが付いている (製品の経路で幅を変えると保存の待ちが始まり、新しいタブの Columns に保存される)
            a.SetColumns(ListingColumns.Defaults.ToArray());
            Ui.WaitFor(PastSaveDelayMs);
            Isolation.Check(SpecsOf(grid).SequenceEqual(ListingColumns.Defaults), $"(e) 準備: A の列を既定 {Describe(ListingColumns.Defaults)} にした ({Describe(SpecsOf(grid))})");
            var fresh = service.OpenTab(pane.Model, Path.Combine(root, freshFolder), activate: false);
            opened.Add(fresh);
            Settle(main, 300);
            var columnsFresh = grid.Columns.ToList();
            var freshList = Show(main, pane, fileList, fresh, "(e) A → 一度も表示していないタブ");
            var sameFresh = SameColumns(columnsFresh, grid);
            Isolation.Check(freshList.Columns.SequenceEqual(ListingColumns.Defaults) && sameFresh == columnsFresh.Count && grid.Columns.Count == columnsFresh.Count,
                $"(e) 一度も表示していないタブ (列は既定 {Describe(freshList.Columns)}): 列の GridViewColumn が差し替えの前と同じもの ({sameFresh} / {columnsFresh.Count} 本、今 {grid.Columns.Count} 本)");
            Isolation.Check(!fileList.ColumnSavePending, "(e) 差し替えでは列の保存の待ちが始まっていない");
            var widened = grid.Columns[0].Width + 24;
            grid.Columns[0].Width = widened;
            var pending = fileList.ColumnSavePending;
            Ui.WaitFor(PastSaveDelayMs);
            Isolation.Check(pending && freshList.Columns.Count > 0 && freshList.Columns[0].Width == (int)widened,
                $"(e) 差し替えのあと、列の幅を変えると保存の待ちが始まり ({pending})、新しいタブの Columns に保存される (名前の列 {(freshList.Columns.Count > 0 ? freshList.Columns[0].Width : -1)}、期待 {(int)widened})");
            context.Shoot();
        }
        finally
        {
            if (originalTab is not null)
            {
                service.ActivateTab(originalTab);
            }
            foreach (var t in opened)
            {
                service.CloseTab(t);
            }
            Settle(main, 200);
            service.ActivateGroup(group1.Model);
            Settle(main, 300);
        }
    }

    private static void Settle(MainViewModel main, int ms)
    {
        Ui.WaitUntil(() => Session.VisibleTabsSettled(main), 10_000);
        Ui.WaitFor(ms);
    }

    /// <summary>タブを表示し、同じ FileListView がそのタブの一覧につながったことを確かめて、その一覧を返す。</summary>
    private static FileListViewModel Show(MainViewModel main, PaneViewModel pane, FileListView fileList, TabModel tab, string label)
    {
        main.Service.ActivateTab(tab);
        Settle(main, 300);
        var vm = VmOf(pane, tab).List!;
        Isolation.Check(ReferenceEquals(fileList.DataContext, vm) && ReferenceEquals(fileList.ViewModel, vm), $"{label}: 同じ一覧の View がこのタブの一覧につながった");
        return vm;
    }

    private static void SetSort(FileListViewModel vm, string key, bool descending)
    {
        if (vm.SortColumn != key)
        {
            vm.SortBy(key);
        }
        if (vm.SortDescending != descending)
        {
            vm.SortBy(key);
        }
    }

    private static int SameColumns(List<GridViewColumn> before, GridView grid) =>
        before.Where((col, i) => i < grid.Columns.Count && ReferenceEquals(col, grid.Columns[i])).Count();

    private static string KeyOf(GridViewColumn c) => (string)((GridViewColumnHeader)c.Header).Tag;

    /// <summary>今の列 (キーと幅。幅は Width をそのまま整数にしたもの。NaN は -1)。</summary>
    private static List<ColumnSpec> SpecsOf(GridView grid) =>
        grid.Columns.Select(c => new ColumnSpec(KeyOf(c), double.IsNaN(c.Width) || c.Width != Math.Round(c.Width) ? -1 : (int)c.Width)).ToList();

    private static string Describe(IEnumerable<ColumnSpec> specs) => string.Join(" / ", specs.Select(s => $"{Short(s.PropertyKey)} {s.Width}"));

    private static string Short(string key) => key.StartsWith("System.", StringComparison.Ordinal) ? key["System.".Length..] : key;

    /// <summary>
    /// 並べ替えの印: 一覧の並べ替えの列の見出しだけが「名前 ▴ / ▾」(向きも一覧どおり) で、前景は Text1 の参照 (ローカルの値)。
    /// ほかの見出しは三角なしの文字だけで、前景はローカルの値なし (見出しのスタイルの Text3)。
    /// </summary>
    private static void CheckSortHeaders(GridView grid, FileListViewModel vm, string label)
    {
        var marked = 0;
        var problems = new List<string>();
        foreach (var col in grid.Columns)
        {
            var h = (GridViewColumnHeader)col.Header;
            var key = (string)h.Tag;
            var text = h.Content as string ?? "";
            var local = h.ReadLocalValue(Control.ForegroundProperty);
            var hasLocal = !ReferenceEquals(local, DependencyProperty.UnsetValue);
            if (key == vm.SortColumn)
            {
                var mark = vm.SortDescending ? " ▾" : " ▴";
                if (text.EndsWith(mark, StringComparison.Ordinal) && hasLocal && Is(h.Foreground, ThemeService.Text1Key))
                {
                    marked++;
                }
                else
                {
                    problems.Add($"{Short(key)} 「{text}」 ローカル {hasLocal} 前景 {PaneChecks.Describe(h.Foreground)}");
                }
            }
            else if (text.Contains('▴') || text.Contains('▾') || hasLocal || !Is(h.Foreground, ThemeService.Text3Key))
            {
                problems.Add($"{Short(key)} 「{text}」 ローカル {hasLocal} 前景 {PaneChecks.Describe(h.Foreground)}");
            }
        }
        Isolation.Check(marked == 1 && problems.Count == 0,
            $"{label}: 並べ替えの印は {Short(vm.SortColumn)} {(vm.SortDescending ? "降順" : "昇順")} の見出しだけ (印 {marked} 本" +
            $"{(problems.Count > 0 ? "、違う見出し: " + string.Join(" / ", problems) : "")}。見出し: {string.Join(" / ", grid.Columns.Select(c => (string)((GridViewColumnHeader)c.Header).Content))})");
    }
}
