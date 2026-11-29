using System.Windows.Threading;
using TndFinder.Core.Logging;

namespace TndFinder.App.Services;

/// <summary>
/// UI スレッドの停止の診断 (feedback-3 H09) をまとめて動かす: Dispatcher の処理の印 (<see cref="DispatcherActivity"/>、op <c>ui.longop</c>) と
/// UI スレッドの見張り (<see cref="UiThreadWatchdog"/>、op <c>ui.stall</c> と <c>[WARN] UiThread</c>)。App の起動と確認用ハーネスの計測の走りが同じ入口を使う。
/// <see cref="Start"/> と <see cref="Dispose"/> は UI スレッドで呼ぶ (フックの付け外し)。<see cref="StopWatchdog"/> はどのスレッドからでもよい。
/// </summary>
public sealed class UiDiagnostics : IDisposable
{
    private UiDiagnostics(DispatcherActivity activity, UiThreadWatchdog watchdog)
    {
        Activity = activity;
        Watchdog = watchdog;
    }

    public DispatcherActivity Activity { get; }

    public UiThreadWatchdog Watchdog { get; }

    /// <param name="perf">計測ログ (<c>--perf</c> でなければ Enabled=false。そのときは ui.longop / ui.stall を書かない)。</param>
    /// <param name="verbose">アプリのログに 50 ms 超の停止も書く (<see cref="UiThreadWatchdog.IsVerbose"/>)。</param>
    /// <param name="modal">モーダルのダイアログを開いていた時間の時計 (J12。<see cref="AppServices.Modal"/>)。null なら ui.longop から引かない。</param>
    public static UiDiagnostics Start(Dispatcher dispatcher, AppLog log, PerfLog? perf, bool verbose, ModalClock? modal = null)
    {
        var activity = new DispatcherActivity(dispatcher, perf, log, modal);
        activity.Attach();
        var watchdog = new UiThreadWatchdog(dispatcher, log, perf, activity, verbose);
        watchdog.Start();
        return new UiDiagnostics(activity, watchdog);
    }

    /// <summary>見張りだけを止める (終了時の保存の前)。</summary>
    public void StopWatchdog() => Watchdog.Stop();

    public void Dispose()
    {
        Watchdog.Dispose();
        Activity.Dispose();
    }
}
