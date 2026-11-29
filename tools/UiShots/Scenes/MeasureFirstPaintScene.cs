using System.Diagnostics;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using TndFinder.Core.Model;

namespace UiShots.Scenes;

/// <summary>
/// measure-firstpaint (0.2.4 Task 7 Step 4、設計書 3.4 で書いた計測用の場面。0.2.5 Task 9 でハーネスに入れた。全場面の走りには入らず、
/// <c>--scene measure-firstpaint</c> と名前を指したときだけ走る: <see cref="SceneCatalog.OnDemand"/>): 項目 1500 個の一時フォルダーへ、アクティブなペインの 1 つ目のタブを移し、
/// 移す指示から「Items が 1500 個になって反映され (ItemsApplied)、その配置と描画が済んだ (Loaded の優先度)」までを Stopwatch で測る
/// (製品の tab.firstPaint と同じ終わりの印)。1 回ごとに根のフォルダーへ戻す。最初の 1 回は温め (数えない)。
/// 構成: none (グループ化なし) と modified (更新日時)。e818ce2 には SetGroupBy が無いので、反射で探して無ければ none だけを測る
/// (同じファイルを両方の木でそのままコンパイルできるように、e818ce2 に無い型・メンバーは使わない)。
/// 回数は環境変数 TND_MEASURE_REPEAT (既定 5)。none と modified は交互に測る。中央値は偶数個なら真ん中の 2 つの平均 (<see cref="Median"/>)。
/// 項目の数・表示形式・測る順は環境変数で選べる (0.2.5 Task 10。<see cref="Env"/> の説明)。何も指定しなければ上のとおり (1500 個・詳細・交互)。
/// 1 回ごとの値は <c>--out</c> のフォルダーの <c>measure-firstpaint-&lt;テーマ&gt;.csv</c> (config,run,ms) に書く。
/// </summary>
internal sealed class MeasureFirstPaintScene : IScene
{
    private const int DefaultCount = 1500;
    private const string Modified = "System.DateModified";
    /// <summary>1 回がこれ (ms) を超えたら、その組はそれ以上回数を増やさず 3 回で切り上げる (0.2.5 Task 10 の取り決め)。</summary>
    private const double SlowRunMs = 30_000;

    public string Name => "measure-firstpaint";

    /// <summary>
    /// 環境変数 (0.2.5 Task 10): TND_MEASURE_COUNT (項目の数。既定 1500)、TND_MEASURE_VIEW (details | icons | tiles。既定 details)、
    /// TND_MEASURE_ORDER (alternate = none と modified を交互 (既定。Task 9 と同じ) | blocks = none を全部、次に modified を全部。
    /// blocks のときだけ、構成ごとにハーネスのプロセスの private bytes の増え方を控える)。
    /// 何も指定しなければ Task 9 までと同じ動き (1500 個・詳細・交互)。
    /// </summary>
    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    /// <summary>GC を済ませて、このプロセスの private bytes を返す (製品ではなく、ハーネスのプロセスの値)。</summary>
    private static long PrivateBytes()
    {
        GC.Collect(2, GCCollectionMode.Forced, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, true);
        using var p = Process.GetCurrentProcess();
        return p.PrivateMemorySize64;
    }

    /// <summary>中央値 (並べた値。数が偶数なら真ん中の 2 つの平均)。空なら NaN。</summary>
    internal static double Median(IReadOnlyList<double> sorted) =>
        sorted.Count == 0 ? double.NaN
        : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2]
        : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var repeat = int.TryParse(Environment.GetEnvironmentVariable("TND_MEASURE_REPEAT"), out var r) && r > 0 ? r : 5;
        var Count = int.TryParse(Env("TND_MEASURE_COUNT", ""), out var cnt) && cnt > 0 ? cnt : DefaultCount;
        var viewName = Env("TND_MEASURE_VIEW", "details").ToLowerInvariant();
        var mode = viewName switch
        {
            "details" => ViewMode.Details,
            "icons" => ViewMode.Icons,
            "tiles" => ViewMode.Tiles,
            _ => throw new ArgumentException("TND_MEASURE_VIEW は details | icons | tiles です"),
        };
        var blocks = Env("TND_MEASURE_ORDER", "alternate") == "blocks";
        var isDefault = Count == DefaultCount && mode == ViewMode.Details && !blocks;
        var folder = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "measure-firstpaint-" + context.Theme);
        Directory.CreateDirectory(folder);
        var stamp = DateTime.Now.AddDays(-3);
        for (var i = 0; i < Count; i++)
        {
            var p = Path.Combine(folder, $"資料_{i:0000}.txt");
            File.WriteAllBytes(p, new byte[i % 7]);
            // 更新日時を散らす (更新日時のグループ化で見出しが幾つかできるように)
            File.SetLastWriteTime(p, stamp.AddDays(-(i % 400)));
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, Path.Combine(folder, "資料_0000.txt"), out var where), $"計測: 作った項目はハーネスの作業フォルダーの中 ({where})"))
        {
            return;
        }
        var setGroupBy = vm.GetType().GetMethod("SetGroupBy");
        var configs = setGroupBy is null ? new[] { "none" } : new[] { "none", "modified" };
        var results = configs.ToDictionary(c => c, _ => new List<double>());
        var memory = new Dictionary<string, (long Before, long After)>();
        var slow = false;
        var modeSeen = new HashSet<ViewMode>();
        try
        {
            double? Once(string config)
            {
                setGroupBy?.Invoke(vm, new object?[] { config == "modified" ? Modified : null });
                Ui.Pump();
                service.Navigate(tab.Model, home);
                Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(home) && vm.Items.Count < Count, 10_000);
                Ui.WaitFor(400);
                double? painted = null;
                var paintMode = vm.Mode;
                var sw = new Stopwatch();
                void OnApplied(object? s, ItemsAppliedEventArgs e)
                {
                    if (vm.Items.Count == Count && painted is null && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder))
                    {
                        Dispatcher.CurrentDispatcher.InvokeAsync(() =>
                        {
                            if (painted is null)
                            {
                                painted = sw.Elapsed.TotalMilliseconds;
                                paintMode = vm.Mode;   // 描いた時点の表示形式 (記憶の表示設定の反映が間に合っているか)
                            }
                        }, DispatcherPriority.Loaded);
                    }
                }
                vm.ItemsApplied += OnApplied;
                try
                {
                    sw.Start();
                    service.Navigate(tab.Model, folder);
                    Ui.WaitUntil(() => painted is not null, 180_000);
                    modeSeen.Add(paintMode);
                }
                finally
                {
                    vm.ItemsApplied -= OnApplied;
                }
                return painted;
            }

            // 1 回の測りを記録する。30 秒を超えたら、その組は 3 回で切り上げる
            void Record(string config, int i, double? ms)
            {
                Isolation.Check(ms is not null, $"計測 {config} {i + 1} 回目: 最初の描画まで {(ms is null ? "届かず" : ms.Value.ToString("0.0") + " ms")}");
                if (ms is not null)
                {
                    results[config].Add(ms.Value);
                    if (ms.Value > SlowRunMs)
                    {
                        slow = true;
                    }
                }
            }

            if (mode != ViewMode.Details)
            {
                // 表示形式はフォルダーごとの記憶で決まる (開くたびに記憶が反映される)。測るフォルダーを開いて、そこで表示形式を選び、記憶に書かせる
                setGroupBy?.Invoke(vm, new object?[] { null });
                service.Navigate(tab.Model, folder);
                Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder) && vm.Items.Count == Count, 180_000);
                Ui.WaitFor(400);
                vm.SetMode(mode);
                Ui.Pump();
                Ui.WaitFor(1000);
            }
            if (blocks)
            {
                foreach (var config in configs)
                {
                    var before = PrivateBytes();
                    Once(config);
                    for (var i = 0; i < repeat && !(slow && i >= 3); i++)
                    {
                        Record(config, i, Once(config));
                    }
                    memory[config] = (before, PrivateBytes());
                }
            }
            else
            {
                Once("none");
                for (var i = 0; i < repeat && !(slow && i >= 3); i++)
                {
                    foreach (var config in configs)
                    {
                        Record(config, i, Once(config));
                    }
                }
            }
            Console.WriteLine($"  info MEASURE 条件: 項目 {Count} 個、表示 {viewName}、{(blocks ? "構成ごとにまとめて" : "構成を交互に")}測る、回数 {repeat}{(slow ? " (1 回が 30 秒を超えたので 3 回で切り上げ)" : "")}、一覧の表示形式 {string.Join("/", modeSeen)}");
            Isolation.Check(modeSeen.Count == 1 && modeSeen.Contains(mode), $"計測: 描画のとき一覧の表示形式が指定どおり ({mode})");
            foreach (var config in configs)
            {
                var xs = results[config].OrderBy(x => x).ToList();
                Console.WriteLine($"  info MEASURE {config}: 中央値 {Median(xs):0.0} ms、最小 {xs.FirstOrDefault():0.0}、最大 {xs.LastOrDefault():0.0} (n={xs.Count}; {string.Join(" / ", results[config].Select(x => x.ToString("0.0")))})");
                if (memory.TryGetValue(config, out var m))
                {
                    Console.WriteLine($"  info MEASURE {config}: ハーネスのプロセスの private bytes {m.Before / 1048576.0:0.0} MB -> {m.After / 1048576.0:0.0} MB (増え {(m.After - m.Before) / 1048576.0:0.0} MB。製品ではなくハーネスのプロセスの値)");
                }
            }
            // 1 回ごとの値を --out のフォルダーに残す (中央値の元の数を後から確かめられるように。0.2.5 Task 9 修正 1)
            var csvName = isDefault ? $"measure-firstpaint-{context.Theme}" : $"measure-firstpaint-{viewName}-{Count}-{context.Theme}";
            var csv = Path.Combine(context.OutDir, $"{csvName}{(context.HighContrast ? "-hc" : "")}.csv");
            var lines = new List<string> { "config,run,ms" };
            foreach (var config in configs)
            {
                lines.AddRange(results[config].Select((ms, i) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{config},{i + 1},{ms:0.000}")));
            }
            File.WriteAllLines(csv, lines);
            Console.WriteLine($"  info MEASURE 1 回ごとの値: {csv}");
        }
        finally
        {
            setGroupBy?.Invoke(vm, new object?[] { null });
            vm.SetMode(ViewMode.Details);
            service.Navigate(tab.Model, home);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(home), 10_000);
            Ui.WaitFor(300);
            // 作った項目は、ハーネスの作業フォルダーの中だけ (上で確かめた) なので、終わりに消す
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                Console.WriteLine($"  info MEASURE 作った項目のフォルダーを消せませんでした: {folder}");
            }
        }
    }
}
