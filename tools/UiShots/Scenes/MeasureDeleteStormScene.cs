using System.Diagnostics;
using System.Globalization;
using System.Windows.Threading;
using TndFinder.App.ViewModels;
using static UiShots.Scenes.ListChecks;
using static UiShots.Scenes.PaneChecks;

namespace UiShots.Scenes;

/// <summary>
/// measure-delete-storm (大量削除の最中の UI スレッドの詰まりの計測。全場面の走りには入らず、<c>--scene measure-delete-storm</c> と名前を指したときだけ走る:
/// <see cref="SceneCatalog.OnDemand"/>)。表示中のフォルダーの中身を、裏のスレッドが <see cref="File.Delete"/> で順に消し続ける間、
/// 見張り (FolderChangeWatcher) → 読み直し → 一覧への反映が走り続けたときに、UI スレッドの応答がどれだけ遅れるかを測る。
/// シェルの削除 (ShellFileOps・IFileOperation・ごみ箱) は使わない。見張りと読み直しの側の負荷だけを見る。
/// 環境変数: TND_STORM_COUNT (消すファイルの数。既定 20000)、TND_STORM_SELECT (all = 消すファイルの行を全部選んでおく (既定) | none)、
/// TND_STORM_RATE (1 秒あたりの削除数。既定 1000。0 = 待たずに消す)。
/// 応答の遅れ: 別のスレッドが 50 ms ごとに、Input の優先度で UI スレッドへ時刻を打つ仕事を 1 つだけ積み (前のが済んでから次を積む)、積んでから走るまでの ms を控える。
/// 結果は標準出力と <c>--out</c> の CSV に出す。
/// </summary>
internal sealed class MeasureDeleteStormScene : IScene
{
    private const int DefaultCount = 20_000;
    private const int DefaultRate = 1_000;
    private const string Kept = "保管_A";

    public string Name => "measure-delete-storm";

    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static double Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? double.NaN : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];

    public void Run(SceneContext context)
    {
        var main = context.Main;
        var service = main.Service;
        var pane = main.ActiveGroup!.Panes[0];
        var tab = pane.ActiveTab!;
        var vm = tab.List!;
        var home = tab.Model.IntendedPath!;
        var count = int.TryParse(Env("TND_STORM_COUNT", ""), out var c) && c > 0 ? c : DefaultCount;
        var rate = int.TryParse(Env("TND_STORM_RATE", ""), out var r) && r >= 0 ? r : DefaultRate;
        var selectName = Env("TND_STORM_SELECT", "all").ToLowerInvariant();
        if (selectName is not ("all" or "none"))
        {
            throw new ArgumentException("TND_STORM_SELECT は all | none です");
        }

        var folder = Path.Combine(Path.GetDirectoryName(context.Fixture.Root)!, "measure-delete-storm-" + context.Theme);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, Kept));
        var files = new string[count];
        for (var i = 0; i < count; i++)
        {
            files[i] = Path.Combine(folder, $"資料_{i:00000}.txt");
            File.WriteAllBytes(files[i], Array.Empty<byte>());
        }
        if (!Isolation.Check(ConfirmChecks.IsInHarnessWorkFolder(context, files[0], out var where), $"削除の嵐: 作ったファイルはハーネスの作業フォルダーの中 ({where})"))
        {
            return;
        }

        Thread? deleter = null;
        Thread? prober = null;
        var stopProbe = false;
        try
        {
            service.Navigate(tab.Model, folder);
            if (!Ui.WaitUntil(() => vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder) && vm.Items.Count == count + 1, 300_000))
            {
                Isolation.Check(false, $"削除の嵐: 項目が {count + 1} 個そろわなかった ({vm.Items.Count})");
                return;
            }
            Ui.WaitFor(1000);

            var watcher = main.Services!.Watcher;
            var watching = watcher.IsWatching(folder);
            Console.WriteLine($"  info STORM 見張り: 本物の FolderChangeWatcher、このフォルダーを見張っている = {watching}、生きた見張り {watcher.WatcherCount} 本、まとめる時間 {watcher.CoalesceDelay.TotalMilliseconds:0} ms");

            if (selectName == "all")
            {
                var listView = FileListOf(ViewOf(context, pane)).ListControl;
                listView.SelectAll();
                Ui.Pump();
                var keptItem = vm.Items.FirstOrDefault(i => i.Name == Kept);
                if (keptItem is not null)
                {
                    listView.SelectedItems.Remove(keptItem);
                }
                Ui.Pump();
                Console.WriteLine($"  info STORM 選択: ListView {listView.SelectedItems.Count} 行、ViewModel {vm.SelectedItems.Count} 行 (期待 {count})");
            }

            // 応答の遅れ: 前の仕事が走り終わってから次を積む (積みっぱなしにして数を水増ししない)
            var dispatcher = Dispatcher.CurrentDispatcher;
            var latencies = new List<double>();
            var latencyLock = new object();
            prober = new Thread(() =>
            {
                var done = new ManualResetEventSlim();
                while (!Volatile.Read(ref stopProbe))
                {
                    done.Reset();
                    var t = Stopwatch.StartNew();
                    double ms = 0;
                    try
                    {
                        dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                        {
                            ms = t.Elapsed.TotalMilliseconds;
                            done.Set();
                        });
                    }
                    catch (Exception)
                    {
                        return;
                    }
                    while (!done.Wait(100))
                    {
                        if (Volatile.Read(ref stopProbe))
                        {
                            return;
                        }
                    }
                    lock (latencyLock)
                    {
                        latencies.Add(ms);
                    }
                    Thread.Sleep(50);
                }
            }) { IsBackground = true, Name = "storm-probe" };

            var applied = 0;
            void OnApplied(object? s, ItemsAppliedEventArgs e) => applied++;
            var raisedBefore = watcher.RaisedCount;
            var refreshBefore = vm.RefreshRequests;
            double deleteSeconds = double.NaN;
            var total = Stopwatch.StartNew();
            deleter = new Thread(() =>
            {
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < files.Length; i++)
                {
                    if (rate > 0)
                    {
                        // 1 秒に rate 個の割合を守る (i 個目は i / rate 秒より前には消さない)
                        while (sw.Elapsed.TotalSeconds < (double)i / rate)
                        {
                            if (Volatile.Read(ref stopProbe))
                            {
                                return;
                            }
                            Thread.Sleep(1);
                        }
                    }
                    if (Volatile.Read(ref stopProbe))
                    {
                        // 場面が終わった (時間切れを含む): 後始末がフォルダーを消す前に、消すのをやめる
                        return;
                    }
                    try
                    {
                        File.Delete(files[i]);
                    }
                    catch (IOException)
                    {
                        return;
                    }
                }
                deleteSeconds = sw.Elapsed.TotalSeconds;
            }) { IsBackground = true, Name = "storm-delete" };

            vm.ItemsApplied += OnApplied;
            double? listOneSeconds = null;
            try
            {
                prober.Start();
                deleter.Start();
                if (Ui.WaitUntil(() => vm.Items.Count == 1 && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(folder), 600_000))
                {
                    listOneSeconds = total.Elapsed.TotalSeconds;
                }
            }
            finally
            {
                vm.ItemsApplied -= OnApplied;
                Volatile.Write(ref stopProbe, true);
            }
            deleter.Join(60_000);
            prober.Join(5_000);

            double[] lat;
            lock (latencyLock)
            {
                lat = latencies.OrderBy(x => x).ToArray();
            }
            var slow200 = lat.Where(x => x >= 200).ToArray();
            var inv = CultureInfo.InvariantCulture;
            var summary = string.Create(inv,
                $"N={count} 選択={selectName} 速さ={rate}/秒 削除し終わるまで={deleteSeconds:0.0}秒 一覧が1個になるまで={(listOneSeconds is { } s1 ? s1.ToString("0.0", inv) + "秒" : "届かず")} " +
                $"ItemsApplied={applied} 見張りの通知={watcher.RaisedCount - raisedBefore} 読み直し要求={vm.RefreshRequests - refreshBefore} " +
                $"遅れ(ms) 標本数={lat.Length} 中央値={Percentile(lat, 0.5):0.0} 95%={Percentile(lat, 0.95):0.0} 最大={(lat.Length > 0 ? lat[^1] : double.NaN):0.0} " +
                $"200ms以上={slow200.Length}回 1000ms以上={lat.Count(x => x >= 1000)}回 200ms以上の合計={slow200.Sum() / 1000:0.0}秒");
            Console.WriteLine("  info STORM " + summary);
            Isolation.Check(listOneSeconds is not null, "削除の嵐: 一覧が 1 個 (保管_A だけ) になった");

            var csv = Path.Combine(context.OutDir, $"measure-delete-storm-{count}-{selectName}-{rate}-{context.Theme}.csv");
            File.WriteAllLines(csv, new[]
            {
                "count,select,rate,watcher_is_real_and_watching,delete_s,list_one_s,items_applied,watcher_raised,refresh_requests,latency_samples,median_ms,p95_ms,max_ms,ge200_count,ge1000_count,ge200_total_s",
                string.Create(inv, $"{count},{selectName},{rate},{watching},{deleteSeconds:0.0},{listOneSeconds:0.0},{applied},{watcher.RaisedCount - raisedBefore},{vm.RefreshRequests - refreshBefore},{lat.Length},{Percentile(lat, 0.5):0.0},{Percentile(lat, 0.95):0.0},{(lat.Length > 0 ? lat[^1] : double.NaN):0.0},{slow200.Length},{lat.Count(x => x >= 1000)},{slow200.Sum() / 1000:0.0}"),
            });
            File.WriteAllLines(Path.Combine(context.OutDir, $"measure-delete-storm-{count}-{selectName}-{rate}-{context.Theme}-latencies.txt"),
                lat.Select(x => x.ToString("0.0", inv)));
            Console.WriteLine($"  info STORM CSV: {csv}");
        }
        finally
        {
            Volatile.Write(ref stopProbe, true);
            deleter?.Join(60_000);
            prober?.Join(5_000);
            service.Navigate(tab.Model, home);
            Ui.WaitUntil(() => Session.VisibleTabsSettled(main) && vm.IsActive && FileListViewModel.KeyOf(vm.Path) == FileListViewModel.KeyOf(home), 30_000);
            Ui.WaitFor(300);
            // 作った物は、ハーネスの作業フォルダーの中だけ (上で確かめた)
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
                Console.WriteLine($"  info STORM 作ったフォルダーを消せませんでした: {folder}");
            }
        }
    }
}
