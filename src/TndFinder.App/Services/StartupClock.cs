using System.Diagnostics;

namespace TndFinder.App.Services;

/// <summary>
/// 起動の計測 (startup.window / startup.firstListing / startup.visibleListings) の起点 = プロセスの開始時刻。
/// 最初に呼ばれたときに 1 回だけ取る (Process.StartTime は OS が記録した時刻で、Main より前のランタイムの読み込みも含む)。
/// </summary>
internal static class StartupClock
{
    private static readonly Lazy<DateTime> ProcessStart = new(() =>
    {
        using var p = Process.GetCurrentProcess();
        return p.StartTime;
    });

    /// <summary>プロセスの開始からの経過 (ms)。</summary>
    public static double ElapsedMs() => (DateTime.Now - ProcessStart.Value).TotalMilliseconds;
}
