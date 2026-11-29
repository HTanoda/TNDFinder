using System.Runtime.InteropServices;

namespace TndFinder.Shell;

/// <summary>
/// スリープ・休止の間は進まない時計 (feedback-3 H09 K6)。Windows の <c>QueryUnbiasedInterruptTime</c> (100 ns 単位)。
/// Stopwatch (QueryPerformanceCounter) と壁の時計はスリープ中も進むので、この時計の経過と Stopwatch の経過を比べて、往復の途中のスリープを見分ける
/// (比べるのは Core の <c>UiStall.SleptDuring</c>)。どのスレッドから呼んでもよい。
/// </summary>
public static class UnbiasedClock
{
    /// <summary>今の値 (100 ns 単位)。取れなければ null (見分けられない)。</summary>
    public static ulong? Now100ns()
    {
        try
        {
            return QueryUnbiasedInterruptTime(out var t) ? t : null;
        }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
}
