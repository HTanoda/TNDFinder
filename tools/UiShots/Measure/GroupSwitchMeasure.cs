using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TndFinder.App.Services;
using TndFinder.App.ViewModels;
using TndFinder.App.Views;
using TndFinder.Core.Layout;
using TndFinder.Core.Listing;
using TndFinder.Core.Logging;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;

namespace UiShots.Measure;

/// <summary>
/// 計測の走り <c>--measure group-switch</c> (feedback-2 H02): グループ (親タブ) の切り替えの時間を測る。場面 (PASS/FAIL) ではない。
/// <code>
/// dotnet run --project tools/UiShots -c Release -- --out &lt;フォルダー&gt; --measure group-switch [--tabs 20] [--files 300] [--panes 4] [--repeat 21]
///     [--side favorites|tree|hidden|per-group] [--groups 2] [--shape equal|user] [--order pingpong|cycle|recent] [--kept-groups 3]
/// </code>
/// 隔離の主張 (Program と Session と同じ) のあと、ハーネスの一時フォルダーにグループを作る (<c>--shape equal</c>: 同じ形のグループを <c>--groups</c> 個、
/// 各ペインにタブ <c>--tabs</c> 枚。<c>--shape user</c>: 利用者の形 = 8 グループ × 4 ペイン、グループ 1 はペインあたり 20 枚、ほかの 7 グループは
/// ペインあたり 10 か 11 枚で合計 370 枚 (<see cref="UserShapeTabs"/>)。タブごとに自分のフォルダー。アクティブなタブ (各ペインの最後のタブ) の
/// フォルダーにだけ架空のファイルを <c>--files</c> 個置く: 製品が読むのはアクティブなグループの各ペインのアクティブなタブだけ
/// (MainViewModel.ReconcileActivations) なので、ほかのタブのフォルダーは空のまま)。
/// 製品の計測ログ (<c>--perf</c> と同じ PerfLog) を有効にし、親タブを押したときと同じ経路 (<see cref="GroupViewModel.ActivateCommand"/>) で
/// <c>--repeat</c> 回切り替える (<c>--order pingpong</c>: グループ 1, 2, 1, 2…。<c>--order cycle</c>: 2, 3, …, n, 1, 2…。
/// <c>--order recent</c>: 最初の 3 つだけを 2, 3, 1, 2, 3, 1… (最近使った 3 つの親タブを行き来する使い方。メモリの「1 回ずつ表示した後」は 3 つを表示した後)。
/// クリック・フォーカス・合成入力は使わない)。切り替えの間は、見えているタブの一覧が実体 (Live) になり (ツリーのときは追従が終わり)、
/// ディスパッチャーが暇になるまで待つ。待ちはディスパッチャーを本物と同じように回す (Thread.Sleep で止めない。ワーカーからの反映を遅らせない)。
/// メモリの行 (<see cref="PrintMemory"/>) を 3 か所 (開始の後、全部のグループを 1 回ずつ表示した後、終わり) で出す。
/// 表を出し、<c>--out</c> に切り替えごとの CSV と、製品の計測ログの写し (タブ ID と ms だけ。パスは入らない) を書く。
/// <para>
/// feedback-3 H09 で足したもの: 製品と同じ停止の診断 (<see cref="UiDiagnostics"/>。<c>--diag off</c> で外す) を付け、切り替えごとに
/// <c>group.switch.idle</c>・<c>sync.passes</c>・<c>tree.follow</c>・<c>ui.stall</c>・<c>ui.longop</c>・<c>mem</c> を集計する。
/// <c>--side per-group</c> (R07): 左ペインをツリーにして、親タブごとの出し入れをオンにし、偶数番 (0 から) の親タブは出す・奇数番は隠す。
/// 追従を待つのは、切り替え先で左ペインが出ている回だけ。結果は「出す」「隠す」の回を別の行で出す。
/// <c>--tree-depth n --tree-width n</c> (<c>--side tree</c> と一緒に): 各親タブの各ペインのアクティブなタブを、別々の深い枝 (各段に兄弟 n 個) の先に置く。
/// 待ちの時間切れを過ぎても待ちのタイマーが回らない (UI スレッドが Render などで埋まる) ときは、Send の優先度の割り込みで待ちを抜け、
/// ツリーの ScrollViewer の様子を読み、左ペインを隠して (ハーネスの中だけ) 戻るかを見てから、切り替えをやめる (<see cref="ReportStuck"/>)。
/// </para>
/// </summary>
internal static class GroupSwitchMeasure
{
    public const string Name = "group-switch";

    public static int Run(MeasureOptions options, string work, Fixture fixture, AppLog log, string theme)
    {
        var config = options.Label;
        Console.WriteLine($"[計測 {Name}] {config}");
        var root = Path.Combine(work, "measure");
        var build = Stopwatch.StartNew();
        var groups = BuildFolders(root, options);
        var totalTabs = groups.Sum(g => g.Sum(p => p.Length));
        Console.WriteLine($"  info 確認用のフォルダーを作った (フォルダー {totalTabs} 個、ファイル {options.GroupCount * options.PaneCount * options.Files} 個、{build.ElapsedMilliseconds} ms)");

        using var session = Session.Open(fixture, log, theme, workspace: now => BuildWorkspace(groups, options, now), perfEnabled: true,
            configure: s =>
            {
                ConfigureSide(s, options.Side);
                s.Tabs.KeptGroups = options.KeptGroups;
            });
        if (session is null)
        {
            return 1;
        }
        s_perfForExit = session.Perf;
        // 製品と同じ停止の診断 (Dispatcher の処理の印 + UI スレッドの見張り)。--diag off なら付けない (負荷の比較用)
        using var diagnostics = options.Diagnostics
            ? UiDiagnostics.Start(Dispatcher.CurrentDispatcher, session.Log, session.Perf, verbose: false)
            : null;
        Console.WriteLine($"  info 停止の診断 (ui.longop / ui.stall): {(options.Diagnostics ? "あり" : "なし (--diag off)")}" +
                          (options.TreeDepth > 0 ? $"、深い木 (深さ {options.TreeDepth}、各段の兄弟 {options.TreeWidth})" : "、木は浅い (今まで)"));
        var main = session.Main;
        var window = session.Window;
        var side = (FrameworkElement)window.FindName("SidePane")!;
        var shapeText = string.Join(" / ", main.Groups.Select(g => string.Join("+", g.Panes.Select(p => p.Tabs.Count))));
        Console.WriteLine($"  info 左ペイン {(side.Visibility == Visibility.Visible ? "あり" : "なし")}、ツリー {(main.Tree.IsShown ? "追従する" : "出していない")}、" +
                          $"グループ {main.Groups.Count} 個 × ペイン {main.ActiveGroup?.Panes.Count}、タブ (グループごとのペインの枚数) {shapeText}、" +
                          $"タブの合計 {main.Groups.Sum(g => g.Panes.Sum(p => p.Tabs.Count))}、行の上限 {options.MaxRowsNote}、順序 {options.Order}、" +
                          $"表示を残す親タブの数 {options.KeptGroups}");
        if (!Isolation.Check(main.Groups.Count == options.GroupCount
                             && main.Groups.Select((g, gi) => g.Panes.Count == options.PaneCount
                                                              && g.Panes.Select((p, pi) => p.Tabs.Count == options.TabsOf(gi, pi)).All(b => b)).All(b => b),
                $"計測: 作業場の形が引数どおり (グループ {options.GroupCount}、ペインとタブの数)"))
        {
            return 1;
        }
        if (!WaitLive(() => Settled(main, options), 30_000))
        {
            Console.WriteLine("  WARN 開始時の一覧が 30 秒で実体にならなかった");
        }
        WaitIdle(300);
        PrintMemory("開始の後 (一覧が実体になって 300 ms)", window);

        var layouts = 0;
        long lastLayout = 0;
        EventHandler onLayout = (_, _) =>
        {
            layouts++;
            lastLayout = Stopwatch.GetTimestamp();
        };
        window.LayoutUpdated += onLayout;
        var rows = new List<SwitchRow>();
        // 表示したことのあるグループ (開始時のアクティブなグループ = グループ 1 は表示済み)
        var visited = new HashSet<GroupViewModel>();
        if (main.ActiveGroup is { } first)
        {
            visited.Add(first);
        }
        var allVisitedPrinted = false;
        // 行き来するグループの数 (pingpong 2、recent 3、cycle 全部)。グループ 1〜playCount を順に回る
        var playCount = options.PlayCount(main.Groups.Count);
        var stuckAt = 0;
        Stuck = false;
        try
        {
            for (var i = 0; i < options.Repeat; i++)
            {
                var targetIndex = (i + 1) % playCount;
                var target = main.Groups[targetIndex];
                var cold = visited.Add(target);
                layouts = 0;
                lastLayout = 0;
                long loadedAt = 0;
                var gcAtLoaded = new int[3];
                var gc0 = GcCounts();
                var wall = DateTime.Now;
                var t0 = Stopwatch.GetTimestamp();
                target.ActivateCommand.Execute(null);
                var t1 = Stopwatch.GetTimestamp();
                var layoutsAtLoaded = 0;
                long layoutBeforeLoaded = 0;
                // 製品の group.switch の記録 (同じ Loaded の優先度、Sync の中で先に積まれた) のすぐ後に走る
                Dispatcher.CurrentDispatcher.InvokeAsync(() =>
                {
                    loadedAt = Stopwatch.GetTimestamp();
                    layoutsAtLoaded = layouts;
                    layoutBeforeLoaded = lastLayout;
                    gcAtLoaded = GcCounts();
                }, DispatcherPriority.Loaded);
                WaitLive(() => loadedAt != 0, 10_000);
                long followAt = 0;
                var settled = WaitLive(() =>
                {
                    // per-group の隠す側は追従を待たない (followAt は 0 のまま = 待ち無し)
                    if (followAt == 0 && (options.Side != "per-group" || main.SidePaneShown) && TreeFollowed(main, options))
                    {
                        followAt = Stopwatch.GetTimestamp();
                    }
                    return Settled(main, options);
                }, 30_000);
                WaitIdle(options.SettleMs);
                var gcEnd = GcCounts();
                rows.Add(new SwitchRow(i + 1, targetIndex + 1, cold, wall,
                    Ms(t0, t1), Ms(t0, loadedAt), layoutBeforeLoaded == 0 ? double.NaN : Ms(t0, layoutBeforeLoaded), layoutsAtLoaded,
                    followAt == 0 ? double.NaN : Ms(t0, followAt), settled)
                {
                    GcToLoaded = Diff(gc0, gcAtLoaded),
                    GcToSettled = Diff(gc0, gcEnd),
                    // 表示したことのある親タブの数 (= ツリーで開いた枝の数。追従はアクティブなペインのタブの枝だけを開く)
                    Opened = visited.Count,
                    SideShown = main.SidePaneShown,
                });
                if (Stuck)
                {
                    Console.WriteLine(Inv($"  WARN 切り替え {i + 1} 回目 (G{targetIndex + 1}) のあと、UI スレッドが待ちのタイマー (Background) を回さなくなった (待ちの時間切れ + {GuardSlackMs} ms)。ここで切り替えをやめる"));
                    window.LayoutUpdated -= onLayout;
                    stuckAt = i + 1;
                    ReportStuck(window, side);
                    break;
                }
                if (!allVisitedPrinted && visited.Count == playCount)
                {
                    allVisitedPrinted = true;
                    window.LayoutUpdated -= onLayout;
                    PrintMemory(playCount == main.Groups.Count
                        ? $"全部のグループを 1 回ずつ表示した後 (切り替え {i + 1} 回目の後)"
                        : $"行き来する {playCount} 個のグループを 1 回ずつ表示した後 (切り替え {i + 1} 回目の後)", window);
                    window.LayoutUpdated += onLayout;
                }
            }
        }
        finally
        {
            window.LayoutUpdated -= onLayout;
        }
        if (!allVisitedPrinted)
        {
            Console.WriteLine($"  info 表示しなかったグループがある ({visited.Count} / {playCount})。「1 回ずつ表示した後」のメモリの行は無い");
        }
        PrintMemory("終わり", window);

        // 製品の計測ログを読む (書き手の列を流してから)
        if (!session.Perf.Flush(TimeSpan.FromSeconds(5)))
        {
            Console.WriteLine("  WARN 計測ログの書き出しが 5 秒で終わらなかった");
        }
        var perf = ReadPerf();
        Attach(rows, perf);
        Directory.CreateDirectory(options.OutDir);
        var stem = $"group-switch-{config}";
        WriteSwitchCsv(Path.Combine(options.OutDir, stem + ".csv"), rows);
        WritePerfCopy(Path.Combine(options.OutDir, stem + "-perf.csv"), perf);
        Print(rows, options, main.Groups.Count);
        if (stuckAt > 0)
        {
            Console.WriteLine($"  [止まった] 切り替え {stuckAt} 回目のあとで UI スレッドが戻らなくなり、{options.Repeat} 回のうち {rows.Count} 回で切り替えをやめた");
        }
        Console.WriteLine($"  info CSV を書いた: {stem}.csv / {stem}-perf.csv (--out の下)");
        Isolation.CheckOffScreen(window, "計測の後");
        return rows.All(r => r.Settled) && stuckAt == 0 ? 0 : 1;
    }

    /// <summary>
    /// 止まったあと: ツリーの ScrollViewer の様子を 3 秒読み、まだ止まっているかを 3 秒見て、左ペインを隠して (ハーネスの中だけ。製品の動きは変えない)
    /// 止まりが解けるかを見る。どれも Send の優先度の割り込みで読む (<see cref="SampleStuckTree"/>)。
    /// </summary>
    private static void ReportStuck(Window window, FrameworkElement side)
    {
        // 1 つの処理が終わらない (Send の割り込みも入らない) ときの最後の逃げ道: 2 分たっても戻らなければ、別スレッドから終了する
        // (隔離の終了時の確認と一時フォルダーの片付けは走らない。%TEMP% の TndFinder-UiShots-* が残る)
        var reported = new ManualResetEventSlim(false);
        _ = Task.Run(() =>
        {
            if (!reported.Wait(TimeSpan.FromMilliseconds(HardExitAfterMs)))
            {
                HardExit("止まったまま戻らない");
            }
        });
        try
        {
            ReportStuckCore(window, side);
        }
        finally
        {
            reported.Set();
        }
    }

    private static void ReportStuckCore(Window window, FrameworkElement side)
    {
        if (window.FindName("FolderTreeView") is TndFinder.App.Controls.FolderTree tree)
        {
            Console.WriteLine("  [止まっている間のツリー] (250 ms おき、Send の優先度で読む)");
            foreach (var s in SampleStuckTree(tree, 12, 250))
            {
                Console.WriteLine("    " + s);
            }
        }
        Stuck = false;
        WaitIdle(2000);
        Console.WriteLine($"  info 3 秒後: {(Stuck ? "まだ止まっている" : "戻った")}");
        Stuck = false;
        side.Visibility = Visibility.Collapsed;
        WaitIdle(2000);
        Console.WriteLine($"  info 左ペインを隠して (ハーネスの中だけ) 3 秒後: {(Stuck ? "まだ止まっている" : "戻った")}");
    }

    // ---- メモリ ----

    private static int[] GcCounts() => new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };

    private static int[] Diff(int[] from, int[] to) => new[] { to[0] - from[0], to[1] - from[1], to[2] - from[2] };

    /// <summary>
    /// メモリの行: 全部の GC (Collect → 終了処理 → Collect) のあとで、管理ヒープ (GetTotalMemory)・プライベート バイト・ワーキング セットと、
    /// 窓の下の見た目の木にある PaneView の数 (うち見えているもの) とタブのコンテナー (Content が TabViewModel の ContentPresenter) の数。
    /// 見た目の木をたどるだけで、製品に数えるための口は足さない。Popup の中 (別の木) は数えない。
    /// </summary>
    private static void PrintMemory(string label, Window window)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var managed = GC.GetTotalMemory(false);
        var committed = GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes;
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        int paneViews = 0, visiblePaneViews = 0, tabContainers = 0, visibleTabContainers = 0;
        var stack = new Stack<DependencyObject>();
        stack.Push(window);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is PaneView pv)
            {
                paneViews++;
                if (pv.IsVisible)
                {
                    visiblePaneViews++;
                }
            }
            else if (d is ContentPresenter { Content: TabViewModel } cp)
            {
                tabContainers++;
                if (cp.IsVisible)
                {
                    visibleTabContainers++;
                }
            }
            var n = VisualTreeHelper.GetChildrenCount(d);
            for (var i = 0; i < n; i++)
            {
                stack.Push(VisualTreeHelper.GetChild(d, i));
            }
        }
        Console.WriteLine(Inv($"  [メモリ] {label}: 管理ヒープ {Mb(managed)} MB (GC のコミット {Mb(committed)} MB)、プライベート {Mb(process.PrivateMemorySize64)} MB、ワーキング セット {Mb(process.WorkingSet64)} MB、") +
                          Inv($"PaneView {paneViews} (見えている {visiblePaneViews})、タブのコンテナー {tabContainers} (見えている {visibleTabContainers})"));
    }

    private static string Mb(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture);

    // ---- 確認用のフォルダーと作業場 ----

    private static readonly string[] FolderPatterns = { "20261106_【ABC】見積_{0:00}", "02_文書_{0:00}", "会議資料_第{0}回", "報告書_{0:000}" };

    private static readonly string[] FilePatterns = { "報告書_{0:0000}.xlsx", "見積書_{0:0000}.pdf", "議事録_{0:0000}.docx", "メモ_{0:0000}.txt", "図面_{0:0000}.png" };

    private static readonly string[] GroupNames = { "見積の作業", "報告書の作業", "会議の作業", "図面の作業", "契約の作業", "請求の作業", "議事録の作業", "案内の作業" };

    /// <summary>
    /// 利用者の形 (<c>--shape user</c>) のペインあたりのタブの枚数: グループ 1 は 20 枚 (4 ペインで 80)、グループ 2〜8 の 28 ペインは
    /// 通し番号 k (0〜27) が 3 の倍数の 10 ペインが 11 枚、残り 18 ペインが 10 枚 (290)。合計 370 枚。
    /// </summary>
    public static int UserShapeTabs(int group, int pane) => group == 0 ? 20 : ((group - 1) * 4 + pane) % 3 == 0 ? 11 : 10;

    /// <summary>グループ × ペイン × タブのフォルダー (グループ・ペインごとのパスの配列)。アクティブなタブ (最後) のフォルダーにだけファイルを置く。</summary>
    private static string[][][] BuildFolders(string root, MeasureOptions options)
    {
        var groups = new string[options.GroupCount][][];
        for (var g = 0; g < options.GroupCount; g++)
        {
            groups[g] = new string[options.PaneCount][];
            for (var p = 0; p < options.PaneCount; p++)
            {
                var paths = new string[options.TabsOf(g, p)];
                for (var t = 0; t < paths.Length; t++)
                {
                    var name = string.Format(CultureInfo.InvariantCulture, FolderPatterns[t % FolderPatterns.Length], t + 1);
                    paths[t] = Path.Combine(root, $"g{g + 1}", $"p{p + 1}", name);
                    Directory.CreateDirectory(paths[t]);
                }
                if (options.TreeDepth > 0)
                {
                    // アクティブなタブ (最後) だけ、親タブ・ペインごとに別の深い枝の先へ置く
                    paths[^1] = BuildBranch(Path.Combine(root, "tree", $"b{g + 1}{p + 1}"), g, p, options.TreeDepth, options.TreeWidth);
                }
                var active = paths[^1];
                for (var f = 0; f < options.Files; f++)
                {
                    File.Create(Path.Combine(active, string.Format(CultureInfo.InvariantCulture, FilePatterns[f % FilePatterns.Length], f + 1))).Dispose();
                }
                groups[g][p] = paths;
            }
        }
        return groups;
    }

    private static readonly string[] BranchPatterns = { "{0:00}_文書", "{0:00}_資料_共有", "{0:00}_【ABC】見積", "{0:00}_報告書_作成中" };

    /// <summary>
    /// 深くて広い枝 (<c>--tree-depth</c> / <c>--tree-width</c>): 各段に兄弟を <paramref name="width"/> 個 (空のフォルダー) 作り、そのうち 1 つ
    /// (段・親タブ・ペインで位置をずらす。後ろの方にも来るように) を次の段へ進める。全部の組み合わせは作らない (タブが指す枝とその各段の兄弟だけ)。
    /// 名前は架空のもの。いちばん深いフォルダーのパスを返す。
    /// </summary>
    private static string BuildBranch(string top, int group, int pane, int depth, int width)
    {
        var dir = top;
        Directory.CreateDirectory(dir);
        for (var level = 0; level < depth; level++)
        {
            var next = (group * 7 + pane * 13 + level * 11 + width - 1) % width;
            string? chosen = null;
            for (var i = 0; i < width; i++)
            {
                var name = string.Format(CultureInfo.InvariantCulture, BranchPatterns[(i + level) % BranchPatterns.Length], i + 1);
                var path = Path.Combine(dir, name);
                Directory.CreateDirectory(path);
                if (i == next)
                {
                    chosen = path;
                }
            }
            dir = chosen!;
        }
        return dir;
    }

    private static Workspace BuildWorkspace(string[][][] groups, MeasureOptions options, DateTimeOffset now)
    {
        var kind = options.PaneCount switch { 1 => SplitKind.Single, 2 => SplitKind.Cols2, _ => SplitKind.Grid2x2 };
        TabModel Tab(string path) => new()
        {
            Id = Guid.NewGuid(),
            IntendedPath = path,
            History = new List<string> { path },
            HistoryIndex = 0,
            LastActivated = now,
        };
        return new Workspace
        {
            Groups = groups.Select((panes, g) => new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = g < GroupNames.Length ? GroupNames[g] : $"作業_{g + 1:00}",
                Layout = PaneLayout.Default(kind),
                // per-group: 偶数番 (0 から) の親タブは左ペインを出す、奇数番は隠す。ほかの走りでは覚えさせない (null)
                SideVisible = options.Side == "per-group" ? g % 2 == 0 : null,
                Panes = panes.Select(paths => new PaneModel
                {
                    Id = Guid.NewGuid(),
                    Tabs = paths.Select(Tab).ToList(),
                    ActiveTabIndex = paths.Length - 1,
                }).ToList(),
            }).ToList(),
            Favorites = new List<Favorite>
            {
                new() { Name = "見積_01", Path = groups[0][0][0] },
                new() { Name = "報告書", Path = groups[1][0][0] },
            },
        };
    }

    private static void ConfigureSide(AppSettings settings, string side)
    {
        switch (side)
        {
            case "hidden":
                settings.Tree.Visible = false;
                break;
            case "tree" or "per-group":
                settings.Tree.PerGroupVisible = side == "per-group";
                settings.Tree.Visible = true;
                settings.Tree.SideMode = TreeSettings.SideModeTree;
                settings.Tree.FollowActiveTab = true;
                break;
            default:
                settings.Tree.Visible = true;
                settings.Tree.SideMode = TreeSettings.SideModeFavorites;
                break;
        }
    }

    // ---- 待ち ----

    /// <summary>アクティブなグループの各ペインのアクティブなタブが実体の一覧 (Live など。読み込み中・空・キャッシュではない) を出し、ツリーなら追従が終わった。</summary>
    private static bool Settled(MainViewModel main, MeasureOptions options)
    {
        if (main.ActiveGroup is not { } group)
        {
            return false;
        }
        foreach (var pane in group.Panes)
        {
            if (pane.ActiveTab is not { } tab || tab.Status is ListingStatus.Empty or ListingStatus.Loading or ListingStatus.Stale)
            {
                return false;
            }
        }
        return TreeFollowed(main, options);
    }

    private static bool TreeFollowed(MainViewModel main, MeasureOptions options) =>
        // per-group は、切り替え先で左ペインが出ているときだけ追従を待つ (隠す側では待たない)
        !(options.Side == "tree" || (options.Side == "per-group" && main.SidePaneShown))
        || (main.ActivePane?.ActiveTab is { } tab && main.Tree.Selected is { } s
            && string.Equals(s.ParsingName, tab.IntendedPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 条件が成り立つまで、ディスパッチャーを本物と同じように回す (メッセージを待つ。Thread.Sleep でスレッドを止めない)。
    /// 条件は 15 ms ごとの Background のタイマーで見る。成り立ったら true。
    /// </summary>
    private static bool WaitLive(Func<bool> cond, int timeoutMs)
    {
        if (cond())
        {
            return true;
        }
        var frame = new DispatcherFrame();
        var sw = Stopwatch.StartNew();
        var ok = false;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            if (cond())
            {
                ok = true;
                frame.Continue = false;
            }
            else if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                frame.Continue = false;
            }
        };
        timer.Start();
        // 逃げ道 (feedback-3 H09): 待ちのタイマー (Background) が回らないほど UI スレッドが上の優先度の処理 (Render の配置など) で埋まると、
        // 上の時間切れが来ない。別スレッドのタイマーから Send の優先度 (Render より上) で枠を閉じ、止まったことを Stuck に残す
        var dispatcher = Dispatcher.CurrentDispatcher;
        using (new Timer(_ => dispatcher.InvokeAsync(() =>
               {
                   if (frame.Continue)
                   {
                       Stuck = true;
                       frame.Continue = false;
                   }
               }, DispatcherPriority.Send), null, timeoutMs + GuardSlackMs, Timeout.Infinite))
        // 最後の逃げ道 (M5): 1 つの処理が終わらないと Send の割り込みも入らない。さらに 2 分たっても抜けなければ、UI スレッドに頼らずに打ち切る
        using (new Timer(_ => HardExit("待ちを抜けられない"), null, timeoutMs + GuardSlackMs + HardExitAfterMs, Timeout.Infinite))
        {
            Dispatcher.PushFrame(frame);
        }
        timer.Stop();
        return ok;
    }

    /// <summary>Send の割り込みのあと、さらにこれだけ待っても待ちを抜けなければ走りを打ち切る。</summary>
    private const int HardExitAfterMs = 120_000;

    /// <summary>打ち切る前に書き出す計測ログ (この走りの PerfLog。アプリのログは 1 行ごとに書き出してある)。</summary>
    private static PerfLog? s_perfForExit;

    /// <summary>
    /// UI スレッドに頼らずに走りを打ち切る (別スレッドから呼ぶ): 計測ログを最大 2 秒書き出してから、終了コード 3 で終わる
    /// (隔離の終了時の確認と一時フォルダーの片付けは走らない。%TEMP% の TndFinder-UiShots-* が残る)。
    /// </summary>
    private static void HardExit(string why)
    {
        Console.WriteLine($"  FAIL {why} (1 つの処理が 2 分以上終わらない)。走りを打ち切る (終了コード 3、%TEMP% の TndFinder-UiShots-* が残る)");
        try
        {
            s_perfForExit?.Flush(TimeSpan.FromSeconds(2));
        }
        finally
        {
            Environment.Exit(3);
        }
    }

    /// <summary>待ちの時間切れのあと、さらにこれだけ待っても待ちのタイマーが回らなければ「止まった」とみなす。</summary>
    private const int GuardSlackMs = 3000;

    /// <summary>待ちのタイマーが回らないまま時間切れを過ぎた (UI スレッドが上の優先度の処理で埋まっている)。一度立ったら走りの終わりまで残す。</summary>
    private static bool Stuck { get; set; }

    /// <summary>
    /// 止まっている間のツリーの ScrollViewer の様子を <paramref name="count"/> 回、<paramref name="intervalMs"/> おきに読む (読むのは UI スレッドで、
    /// 別スレッドのタイマーが Send の優先度で読みを投げる。配置が続いていても割り込める)。横のスクロールバーの出し入れ・中身の幅の揺れを見る。
    /// </summary>
    private static List<string> SampleStuckTree(TndFinder.App.Controls.FolderTree tree, int count, int intervalMs)
    {
        var samples = new List<string>();
        var frame = new DispatcherFrame();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var started = Stopwatch.StartNew();
        var taken = 0;
        using var timer = new Timer(_ => dispatcher.InvokeAsync(() =>
        {
            if (!frame.Continue)
            {
                return;
            }
            if (tree.Scroller is { } sv)
            {
                samples.Add(Inv($"{started.ElapsedMilliseconds,6} ms: 横のバー {sv.ComputedHorizontalScrollBarVisibility}、縦のバー {sv.ComputedVerticalScrollBarVisibility}、") +
                            Inv($"中身 {sv.ExtentWidth:0.0}×{sv.ExtentHeight:0.0}、表示域 {sv.ViewportWidth:0.0}×{sv.ViewportHeight:0.0}、位置 横 {sv.HorizontalOffset:0.0} 縦 {sv.VerticalOffset:0.0}"));
            }
            else
            {
                samples.Add("ScrollViewer が無い");
            }
            if (++taken >= count)
            {
                frame.Continue = false;
            }
        }, DispatcherPriority.Send), null, intervalMs, intervalMs);
        Dispatcher.PushFrame(frame);
        return samples;
    }

    private static void WaitIdle(int ms)
    {
        var sw = Stopwatch.StartNew();
        WaitLive(() => sw.ElapsedMilliseconds >= ms, ms + 1000);
        // Ui.Pump と同じ (ApplicationIdle まで回す) だが、止まっていたら逃げ道のある待ちで
        var idle = false;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => idle = true);
        WaitLive(() => idle, 1000);
    }

    private static double Ms(long from, long to) => Stopwatch.GetElapsedTime(from, to).TotalMilliseconds;

    // ---- 計測ログ ----

    private sealed record PerfRow(TimeSpan Time, string Op, string Key, double Ms);

    private static List<PerfRow> ReadPerf()
    {
        var list = new List<PerfRow>();
        foreach (var file in Directory.GetFiles(AppPaths.LogDir, "perf-*.csv").OrderBy(f => f, StringComparer.Ordinal))
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(s);
            r.ReadLine();
            while (r.ReadLine() is { } line)
            {
                var cols = line.Split(',');
                if (cols.Length == 4 && TimeSpan.TryParseExact(cols[0], @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out var time)
                    && double.TryParse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
                {
                    list.Add(new PerfRow(time, cols[1], cols[2], ms));
                }
            }
        }
        return list;
    }

    /// <summary>計測ログの行を、記録の時刻で切り替えごとに分ける (その切り替えの始まりから次の切り替えの始まりまで)。</summary>
    private static void Attach(List<SwitchRow> rows, List<PerfRow> perf)
    {
        // group.switch.idle は、待ち列が空くのが次の切り替えの後になることがある (key も同じ)。行の時刻から ms を引いた起点
        // (= その切り替えの Sync の始まり) が、どの切り替えの始まりに当たるかで決める (時刻の窓では決めない。M4)
        IdleMisplaced = 0;
        IdleUnmatched = 0;
        foreach (var p in perf.Where(p => p.Op == PerfOps.GroupSwitchIdle))
        {
            var origin = p.Time - TimeSpan.FromMilliseconds(p.Ms);
            var best = -1;
            for (var i = 0; i < rows.Count; i++)
            {
                // 切り替えの Wall は ActivateCommand の直前。Sync の始まりはその直後 (時刻の欄は ms の精度なので 50 ms の幅を見る)
                var start = rows[i].Wall.TimeOfDay;
                if (origin >= start - TimeSpan.FromMilliseconds(50) && (best < 0 || start > rows[best].Wall.TimeOfDay))
                {
                    best = i;
                }
            }
            if (best < 0 || origin - rows[best].Wall.TimeOfDay > TimeSpan.FromMilliseconds(200))
            {
                IdleUnmatched++;
                continue;
            }
            if (!double.IsNaN(rows[best].IdleMs))
            {
                IdleUnmatched++;
                continue;
            }
            rows[best].IdleMs = p.Ms;
            if (best + 1 < rows.Count && p.Time >= rows[best + 1].Wall.TimeOfDay)
            {
                // 時刻の窓で分けていたら、次の切り替えの値として取り違えていた行
                IdleMisplaced++;
            }
        }
        for (var i = 0; i < rows.Count; i++)
        {
            var from = rows[i].Wall.TimeOfDay - TimeSpan.FromMilliseconds(1);
            var to = i + 1 < rows.Count ? rows[i + 1].Wall.TimeOfDay - TimeSpan.FromMilliseconds(1) : TimeSpan.MaxValue;
            var mine = perf.Where(p => p.Time >= from && p.Time < to).ToList();
            var sw = mine.Where(p => p.Op == PerfOps.GroupSwitch).ToList();
            rows[i].GroupSwitchRows = sw.Count;
            rows[i].GroupSwitchMs = sw.Count > 0 ? sw[0].Ms : double.NaN;
            var swTime = sw.Count > 0 ? sw[0].Time : (TimeSpan?)null;
            rows[i].TabActivate = mine.Where(p => p.Op == PerfOps.TabActivate).Select(p => p.Ms).ToList();
            rows[i].TabFirstItems = mine.Where(p => p.Op == PerfOps.TabFirstItems).Select(p => p.Ms).ToList();
            var paints = mine.Where(p => p.Op == PerfOps.TabFirstPaint).ToList();
            rows[i].TabFirstPaint = paints.Select(p => p.Ms).ToList();
            rows[i].LastPaintAfterSwitchMs = swTime is { } st && paints.Count > 0 ? (paints.Max(p => p.Time) - st).TotalMilliseconds : double.NaN;
            rows[i].Enumerates = mine.Count(p => p.Op == PerfOps.Enumerate);
            var passes = mine.Where(p => p.Op == PerfOps.SyncPasses).ToList();
            rows[i].SyncPasses = passes.Count > 0 ? (int)passes.Max(p => p.Ms) : 0;
            var follows = mine.Where(p => p.Op == PerfOps.TreeFollow).ToList();
            rows[i].FollowRows = follows.Count;
            rows[i].FollowMs = follows.Count > 0 ? follows.Max(p => p.Ms) : double.NaN;
            // key = 手数:深さ:読み込んだ段の数。手数は最後の行 (やめた -1 があれば -1)
            if (follows.Count > 0)
            {
                var parts = follows[^1].Key.Split(':');
                rows[i].FollowSteps = follows.Any(f => f.Key.StartsWith("-1:", StringComparison.Ordinal)) ? -1 : int.Parse(parts[0], CultureInfo.InvariantCulture);
                rows[i].FollowDepth = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
                rows[i].FollowLoads = parts.Length > 2 ? int.Parse(parts[2], CultureInfo.InvariantCulture) : 0;
            }
            var stalls = mine.Where(p => p.Op == PerfOps.UiStall).ToList();
            rows[i].Stalls = stalls.Count;
            rows[i].StallMaxMs = stalls.Count > 0 ? stalls.Max(p => p.Ms) : double.NaN;
            rows[i].StallMaxKey = stalls.Count > 0 ? stalls.MaxBy(p => p.Ms)!.Key : "";
            var longops = mine.Where(p => p.Op == PerfOps.UiLongOp).ToList();
            rows[i].LongOps = longops.Count;
            rows[i].LongOpMaxMs = longops.Count > 0 ? longops.Max(p => p.Ms) : double.NaN;
            rows[i].LongOpMaxKey = longops.Count > 0 ? longops.MaxBy(p => p.Ms)!.Key : "";
            var mem = mine.Where(p => p.Op == PerfOps.Mem).ToList();
            rows[i].MemKey = mem.Count > 0 ? mem[^1].Key : "";
        }
    }

    /// <summary>group.switch.idle の行のうち、次の切り替えが始まった後に書かれた行の数 (時刻の窓で分けると隣に付いていた行)。</summary>
    private static int IdleMisplaced { get; set; }

    /// <summary>group.switch.idle の行のうち、どの切り替えにも当てられなかった行の数。</summary>
    private static int IdleUnmatched { get; set; }

    /// <summary><c>mem</c> の key (priv=…|heap=…|g2=…|load=…) から 1 つの値 (無ければ NaN)。</summary>
    private static double MemValue(string key, string name)
    {
        foreach (var part in key.Split('|'))
        {
            if (part.StartsWith(name + "=", StringComparison.Ordinal)
                && double.TryParse(part[(name.Length + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                return v;
            }
        }
        return double.NaN;
    }

    // ---- 出力 ----

    private static void WriteSwitchCsv(string path, List<SwitchRow> rows)
    {
        var sb = new StringBuilder();
        sb.Append("switch,to_group,cold,group_switch_ms,exec_ms,loaded_ms,last_layout_ms,layout_passes,tree_follow_ms,")
          .Append("tab_activate_n,tab_activate_max_ms,tab_first_items_n,tab_first_items_max_ms,tab_first_paint_n,tab_first_paint_max_ms,")
          .Append("last_paint_after_switch_ms,enumerate_n,settled,gc0_to_loaded,gc1_to_loaded,gc2_to_loaded,gc0_to_settled,gc1_to_settled,gc2_to_settled,")
          .Append("opened,group_switch_idle_ms,sync_passes,tree_follow_n,tree_follow_perf_ms,tree_follow_steps,tree_follow_depth,tree_follow_loads,")
          .Append("sideShown,stall_n,stall_max_ms,stall_max_key,longop_n,longop_max_ms,longop_max_key,mem_key\n");
        foreach (var r in rows)
        {
            sb.Append(Inv($"{r.Index},{r.ToGroup},{(r.Cold ? 1 : 0)},{F(r.GroupSwitchMs)},{F(r.ExecMs)},{F(r.LoadedMs)},{F(r.LastLayoutMs)},{r.LayoutPasses},{F(r.TreeFollowMs)},"))
              .Append(Inv($"{r.TabActivate.Count},{F(MaxOr(r.TabActivate))},{r.TabFirstItems.Count},{F(MaxOr(r.TabFirstItems))},{r.TabFirstPaint.Count},{F(MaxOr(r.TabFirstPaint))},"))
              .Append(Inv($"{F(r.LastPaintAfterSwitchMs)},{r.Enumerates},{(r.Settled ? 1 : 0)},"))
              .Append(Inv($"{r.GcToLoaded[0]},{r.GcToLoaded[1]},{r.GcToLoaded[2]},{r.GcToSettled[0]},{r.GcToSettled[1]},{r.GcToSettled[2]},"))
              .Append(Inv($"{r.Opened},{F(r.IdleMs)},{r.SyncPasses},{r.FollowRows},{F(r.FollowMs)},{r.FollowSteps},{r.FollowDepth},{r.FollowLoads},"))
              .Append(Inv($"{(r.SideShown ? 1 : 0)},{r.Stalls},{F(r.StallMaxMs)},{r.StallMaxKey},{r.LongOps},{F(r.LongOpMaxMs)},{r.LongOpMaxKey},{r.MemKey}\n"));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void WritePerfCopy(string path, List<PerfRow> perf)
    {
        var sb = new StringBuilder("time,op,key,ms\n");
        foreach (var p in perf)
        {
            sb.Append(Inv($"{p.Time:hh\\:mm\\:ss\\.fff},{p.Op},{p.Key},{F(p.Ms)}\n"));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void Print(List<SwitchRow> rows, MeasureOptions options, int groupCount)
    {
        Console.WriteLine("  #   先   初  開  group.switch  idle   回  実行   Loaded  配置の最後  配置回数  追従   tree.follow(ms 手数:深さ:読込)  tab.activate/firstItems/firstPaint (件, 最大 ms)  最後の描画は group.switch の後  列挙  GC0/1/2 (Loaded まで)  停止/長い処理 (件 最大 ms)");
        foreach (var r in rows)
        {
            Console.WriteLine(Inv($"  {r.Index,-3} G{r.ToGroup,-2} {(r.Cold ? "初" : "  ")} {r.Opened,2}  {F(r.GroupSwitchMs),10} {F(r.IdleMs),7} {r.SyncPasses,2}  {F(r.ExecMs),6} {F(r.LoadedMs),7} {F(r.LastLayoutMs),9} {r.LayoutPasses,8}  {F(r.TreeFollowMs),6}   ") +
                              Inv($"{(r.FollowRows == 0 ? "-" : $"{F(r.FollowMs)} {r.FollowSteps}:{r.FollowDepth}:{r.FollowLoads}"),-22} ") +
                              Inv($"{r.TabActivate.Count}/{r.TabFirstItems.Count}/{r.TabFirstPaint.Count} ({F(MaxOr(r.TabActivate))}/{F(MaxOr(r.TabFirstItems))}/{F(MaxOr(r.TabFirstPaint))})") +
                              Inv($"  {F(r.LastPaintAfterSwitchMs),8}  {r.Enumerates}  {r.GcToLoaded[0]}/{r.GcToLoaded[1]}/{r.GcToLoaded[2]}") +
                              Inv($"  {r.Stalls} {F(r.StallMaxMs)} / {r.LongOps} {F(r.LongOpMaxMs)}") +
                              Inv($"{(r.Settled ? "" : "  (待ちが切れた)")}{(r.GroupSwitchRows == 1 ? "" : $"  (group.switch の行 {r.GroupSwitchRows})")}"));
        }
        // 最初の訪問 (表示したことのないグループへの切り替え) と、温の切り替え。cycle / recent の「2 周目以降」は切り替え n+1 回目から
        // (n = 回るグループの数: cycle は全部、recent は 3。1 周目の最後 = グループ 1 へ戻る切り替えは温だが 1 周目に含める)。
        // pingpong の「温」は最初の訪問でない切り替え全部
        var rounds = options.Order is "cycle" or "recent";
        var playCount = options.PlayCount(groupCount);
        var coldRows = rows.Where(r => r.Cold).ToList();
        var later = rounds ? rows.Where(r => r.Index > playCount).ToList() : rows.Where(r => !r.Cold).ToList();
        var laterLabel = rounds ? $"2 周目以降 (切り替え {playCount + 1}〜)" : "温 (最初の訪問以外)";
        Console.WriteLine($"  [要約] {options.Label} (切り替え {rows.Count} 回。最初の訪問 {coldRows.Count} 回 / {laterLabel} {later.Count} 回、それぞれ 中央値 / p95 / 最大)");
        void Line(string label, Func<SwitchRow, double> f)
        {
            string Stats(List<SwitchRow> set)
            {
                var values = set.Select(f).Where(v => !double.IsNaN(v)).ToList();
                return Inv($"{F(Percentile(values, 50)),7} / {F(Percentile(values, 95)),7} / {F(values.Count > 0 ? values.Max() : double.NaN),7}");
            }
            Console.WriteLine($"    {label,-28} 最初の訪問 {Stats(coldRows)}   {(rounds ? "2 周目以降" : "温")} {Stats(later)}");
        }
        Line("group.switch", r => r.GroupSwitchMs);
        Line("実行 (Sync の同期部分)", r => r.ExecMs);
        Line("Loaded (ハーネスの印)", r => r.LoadedMs);
        Line("配置の最後 (LayoutUpdated)", r => r.LastLayoutMs);
        Line("配置の回数 (Loaded まで)", r => r.LayoutPasses);
        Line("tab.firstPaint の最大", r => MaxOr(r.TabFirstPaint));
        Line("最後の描画 - group.switch", r => r.LastPaintAfterSwitchMs);
        Line("GC gen0 (Loaded まで)", r => r.GcToLoaded[0]);
        Line("GC gen1 (Loaded まで)", r => r.GcToLoaded[1]);
        Line("GC gen2 (Loaded まで)", r => r.GcToLoaded[2]);
        if (options.Side is "tree" or "per-group")
        {
            Line("ツリーの追従 (15 ms 刻み)", r => r.TreeFollowMs);
        }
        double Mean(List<SwitchRow> set, Func<SwitchRow, int> f) => set.Count == 0 ? double.NaN : set.Average(f);
        Console.WriteLine(Inv($"    GC の回数の平均 / 切り替え (Loaded まで gen0/gen1/gen2): 最初の訪問 {F2(Mean(coldRows, r => r.GcToLoaded[0]))}/{F2(Mean(coldRows, r => r.GcToLoaded[1]))}/{F2(Mean(coldRows, r => r.GcToLoaded[2]))}、") +
                          Inv($"{(rounds ? "2 周目以降" : "温")} {F2(Mean(later, r => r.GcToLoaded[0]))}/{F2(Mean(later, r => r.GcToLoaded[1]))}/{F2(Mean(later, r => r.GcToLoaded[2]))}"));
        Console.WriteLine(Inv($"    group.switch の行がちょうど 1 つの切り替え {rows.Count(r => r.GroupSwitchRows == 1)} / {rows.Count}、") +
                          Inv($"tab.firstPaint が各ペイン 1 行の切り替え {rows.Count(r => r.TabFirstPaint.Count == options.PaneCount)} / {rows.Count}"));

        // ---- 停止の診断 (feedback-3 H09) ----
        Line("group.switch.idle", r => r.IdleMs);
        Console.WriteLine(Inv($"    group.switch.idle の行のある切り替え {rows.Count(r => !double.IsNaN(r.IdleMs))} / {rows.Count}。") +
                          Inv($"そのうち次の切り替えの後に書かれた行 (時刻の窓で分けると隣に付いた行) {IdleMisplaced}、どの切り替えにも当たらない行 {IdleUnmatched}"));
        Line("sync.passes", r => r.SyncPasses);
        if (options.Side == "per-group")
        {
            PrintPerGroup(rows);
        }
        if (options.Side is "tree" or "per-group")
        {
            Line("tree.follow (製品の計測)", r => r.FollowMs);
            Line("tree.follow の手数", r => r.FollowRows == 0 ? double.NaN : r.FollowSteps);
            Console.WriteLine(Inv($"    tree.follow の行のある切り替え {rows.Count(r => r.FollowRows > 0)} / {rows.Count}、手数が -1 (やめた。選択が移った・新しい追従が来た・行が列に無い。0.2.1 までは上限 40 に当たった場合も) {rows.Count(r => r.FollowRows > 0 && r.FollowSteps < 0)}、") +
                              Inv($"手数の最大 {(rows.Any(r => r.FollowRows > 0) ? rows.Where(r => r.FollowRows > 0).Max(r => r.FollowSteps) : 0)}、項目の深さの最大 {(rows.Count > 0 ? rows.Max(r => r.FollowDepth) : 0)}"));
        }
        var stalls = rows.Sum(r => r.Stalls);
        var longops = rows.Sum(r => r.LongOps);
        Console.WriteLine(Inv($"    ui.stall {stalls} 行 (500 ms 以上の切り替え {rows.Count(r => r.StallMaxMs >= 500)})、ui.longop {longops} 行"));
        foreach (var r in rows.Where(r => r.StallMaxMs >= 500).Take(10))
        {
            Console.WriteLine(Inv($"      停止 500 ms 以上: 切り替え {r.Index} (G{r.ToGroup}) {F(r.StallMaxMs)} ms  {r.StallMaxKey}"));
        }
        foreach (var r in rows.Where(r => r.LongOps > 0).OrderByDescending(r => r.LongOpMaxMs).Take(5))
        {
            Console.WriteLine(Inv($"      長い処理: 切り替え {r.Index} (G{r.ToGroup}) {F(r.LongOpMaxMs)} ms  {r.LongOpMaxKey}"));
        }
        var heaps = rows.Select(r => MemValue(r.MemKey, "heap")).Where(v => !double.IsNaN(v)).ToList();
        var privs = rows.Select(r => MemValue(r.MemKey, "priv")).Where(v => !double.IsNaN(v)).ToList();
        if (heaps.Count > 0)
        {
            Console.WriteLine(Inv($"    mem (group.switch のたび): ヒープ 最小 {heaps.Min():0} / 最大 {heaps.Max():0} MB、プライベート 最小 {privs.Min():0} / 最大 {privs.Max():0} MB、") +
                              Inv($"gen2 の回数 {MemValue(rows[0].MemKey, "g2"):0} → {MemValue(rows[^1].MemKey, "g2"):0}"));
        }

        // 開いた枝の数 (表示したことのある親タブの数) ごとの idle までの時間: 訪れた親タブが増えるにつれて伸びるか
        Console.WriteLine("    開いた枝の数ごとの group.switch.idle (中央値 / 最大、件数)" + (options.Side is "tree" or "per-group" ?"、tree.follow (中央値)" : ""));
        foreach (var bucket in rows.GroupBy(r => r.Opened).OrderBy(b => b.Key))
        {
            var idle = bucket.Select(r => r.IdleMs).Where(v => !double.IsNaN(v)).ToList();
            var follow = bucket.Select(r => r.FollowMs).Where(v => !double.IsNaN(v)).ToList();
            Console.WriteLine(Inv($"      {bucket.Key,2}: {F(Percentile(idle, 50)),7} / {F(idle.Count > 0 ? idle.Max() : double.NaN),7} ({idle.Count})") +
                              (options.Side is "tree" or "per-group" ? Inv($"   {F(Percentile(follow, 50)),7}") : ""));
        }
        // 2 周目以降を、切り替えの順番 (10 回ずつ) で: 走りの後ろほど伸びるか
        if (later.Count >= 20)
        {
            Console.WriteLine("    2 周目以降の group.switch.idle を 10 回ずつ (中央値)" + (rounds ? "" : " (温)"));
            foreach (var chunk in later.Chunk(10))
            {
                var idle = chunk.Select(r => r.IdleMs).Where(v => !double.IsNaN(v)).ToList();
                Console.WriteLine(Inv($"      切り替え {chunk[0].Index,3}〜{chunk[^1].Index,3}: {F(Percentile(idle, 50)),7}"));
            }
        }
    }

    /// <summary>per-group: 切り替え先で左ペインが出ている回 (出す) と隠れている回 (隠す) を別々に。追従の待ち (tree_follow_ms) は隠す側で無いはず。</summary>
    private static void PrintPerGroup(List<SwitchRow> rows)
    {
        foreach (var (label, shown) in new[] { ("切り替え先で左ペインを出す", true), ("切り替え先で左ペインを隠す", false) })
        {
            var set = rows.Where(r => r.SideShown == shown).ToList();
            string Stats(Func<SwitchRow, double> f)
            {
                var v = set.Select(f).Where(x => !double.IsNaN(x)).ToList();
                return Inv($"{F(Percentile(v, 50)),7} / {F(v.Count > 0 ? v.Max() : double.NaN),7}");
            }
            Console.WriteLine($"    [{label}] {set.Count} 回 (中央値 / 最大): group.switch {Stats(r => r.GroupSwitchMs)}、idle {Stats(r => r.IdleMs)}、" +
                              $"Loaded {Stats(r => r.LoadedMs)}、追従の待ち {Stats(r => r.TreeFollowMs)} (待った回 {set.Count(r => !double.IsNaN(r.TreeFollowMs))})");
        }
    }

    /// <summary>最近順位法の百分位 (値が無ければ NaN)。</summary>
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0)
        {
            return double.NaN;
        }
        var sorted = values.OrderBy(v => v).ToList();
        if (p == 50)
        {
            var mid = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        }
        var rank = (int)Math.Ceiling(p / 100 * sorted.Count);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
    }

    private static double MaxOr(List<double> values) => values.Count > 0 ? values.Max() : double.NaN;

    private static string F(double v) => double.IsNaN(v) ? "-" : v.ToString("0.0", CultureInfo.InvariantCulture);

    private static string F2(double v) => double.IsNaN(v) ? "-" : v.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private sealed class SwitchRow(int index, int toGroup, bool cold, DateTime wall, double execMs, double loadedMs, double lastLayoutMs, int layoutPasses,
        double treeFollowMs, bool settled)
    {
        public int Index { get; } = index;
        public int ToGroup { get; } = toGroup;

        /// <summary>表示したことのないグループへの切り替え (最初の訪問)。</summary>
        public bool Cold { get; } = cold;
        public DateTime Wall { get; } = wall;
        public double ExecMs { get; } = execMs;
        public double LoadedMs { get; } = loadedMs;
        public double LastLayoutMs { get; } = lastLayoutMs;
        public int LayoutPasses { get; } = layoutPasses;
        public double TreeFollowMs { get; } = treeFollowMs;
        public bool Settled { get; } = settled;
        public int[] GcToLoaded { get; init; } = new int[3];
        public int[] GcToSettled { get; init; } = new int[3];
        public int GroupSwitchRows { get; set; }
        public double GroupSwitchMs { get; set; } = double.NaN;
        public List<double> TabActivate { get; set; } = new();
        public List<double> TabFirstItems { get; set; } = new();
        public List<double> TabFirstPaint { get; set; } = new();
        public double LastPaintAfterSwitchMs { get; set; } = double.NaN;
        public int Enumerates { get; set; }

        /// <summary>この切り替えの後に表示したことのある親タブの数 (ツリーで開いた枝の数)。</summary>
        public int Opened { get; init; }

        /// <summary>切り替え先の親タブで左ペインが出ているか (<c>MainViewModel.SidePaneShown</c>)。</summary>
        public bool SideShown { get; init; }
        public double IdleMs { get; set; } = double.NaN;
        public int SyncPasses { get; set; }
        public int FollowRows { get; set; }
        public double FollowMs { get; set; } = double.NaN;
        public int FollowSteps { get; set; }
        public int FollowDepth { get; set; }
        public int FollowLoads { get; set; }
        public int Stalls { get; set; }
        public double StallMaxMs { get; set; } = double.NaN;
        public string StallMaxKey { get; set; } = "";
        public int LongOps { get; set; }
        public double LongOpMaxMs { get; set; } = double.NaN;
        public string LongOpMaxKey { get; set; } = "";
        public string MemKey { get; set; } = "";
    }
}

/// <summary><c>--measure</c> の引数。</summary>
internal sealed class MeasureOptions
{
    public string OutDir { get; init; } = "";
    public int Tabs { get; init; } = 20;
    public int Files { get; init; } = 300;
    public int Panes { get; init; } = 4;
    public int Repeat { get; init; } = 21;
    public string Side { get; init; } = "favorites";

    /// <summary><c>--groups</c>: グループの数 (<c>--shape equal</c> のとき。user は 8 に固定)。</summary>
    public int Groups { get; init; } = 2;

    /// <summary><c>--shape equal|user</c>。user は 8 グループ × 4 ペイン、タブは <see cref="GroupSwitchMeasure.UserShapeTabs"/> (<c>--tabs</c> / <c>--panes</c> / <c>--groups</c> は使わない)。</summary>
    public string Shape { get; init; } = "equal";

    /// <summary><c>--order pingpong|cycle|recent</c>。</summary>
    public string Order { get; init; } = "pingpong";

    /// <summary>回るグループの数 (グループ 1〜この数を順に): pingpong 2、recent 3 (最近の 3 つを行き来)、cycle 全部。グループの数を超えない。</summary>
    public int PlayCount(int groupCount) => Math.Min(groupCount, Order switch { "cycle" => groupCount, "recent" => 3, _ => 2 });

    /// <summary>切り替えのあと、一覧が実体になってから さらに待つ時間 (アイコンなどの後の仕事を流す)。</summary>
    public int SettleMs { get; init; } = 300;

    /// <summary><c>--kept-groups</c>: 窓を作る前に入れる <c>tabs.keptGroups</c> (表示を残す親タブの数。既定 3 = 製品の既定)。</summary>
    public int KeptGroups { get; init; } = 3;

    /// <summary><c>--tree-depth</c>: アクティブなタブを置く深い枝の段の数 (0 = 今までどおり浅い。1 以上は <c>--side tree</c> と一緒に)。</summary>
    public int TreeDepth { get; init; }

    /// <summary><c>--tree-width</c>: 深い枝の各段の兄弟の数 (既定 40)。</summary>
    public int TreeWidth { get; init; } = 40;

    /// <summary><c>--diag on|off</c>: 製品と同じ停止の診断 (Dispatcher のフックと UI スレッドの見張り) を付けるか (既定 on。負荷の比較に off)。</summary>
    public bool Diagnostics { get; init; } = true;

    public int GroupCount => Shape == "user" ? 8 : Groups;

    public int PaneCount => Shape == "user" ? 4 : Panes;

    public int TabsOf(int group, int pane) => Shape == "user" ? GroupSwitchMeasure.UserShapeTabs(group, pane) : Tabs;

    public string MaxRowsNote => $"{new AppSettings().Tabs.MaxRows} (既定)";

    public string Label => (Shape == "user"
        ? $"user-files{Files}-{Side}-{Order}"
        : $"tabs{Tabs}-files{Files}-panes{Panes}-{Side}{(Groups == 2 ? "" : $"-groups{Groups}")}{(Order == "pingpong" ? "" : $"-{Order}")}")
        + $"-kept{KeptGroups}"
        + (TreeDepth > 0 ? $"-tree{TreeDepth}x{TreeWidth}" : "")
        + (Diagnostics ? "" : "-diagoff");
}
