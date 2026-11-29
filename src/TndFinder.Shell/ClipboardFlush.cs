namespace TndFinder.Shell;

/// <summary>
/// <c>OleFlushClipboard</c> のやり直し (J09)。別のプロセスがクリップボードを開いている間は CLIPBRD_E_CANT_OPEN で失敗するので、
/// そのときだけ短く待ってやり直す。呼ぶのは verb の STA スレッドで、UI スレッドからは呼ばない。
/// </summary>
internal static class ClipboardFlush
{
    /// <summary>CLIPBRD_E_CANT_OPEN: 他のプロセスがクリップボードを開いている。</summary>
    internal const int CantOpen = unchecked((int)0x800401D0);

    /// <summary>やり直す前の待ち (ミリ秒)。合計 450 ms。終了時の待ち (1 秒) の中に収める。</summary>
    internal static readonly int[] DelaysMs = { 30, 60, 120, 240 };

    /// <summary>
    /// <see cref="Run"/> に渡す待ち (verb の STA スレッドの上で使う。0.2.3 最終の直し F2)。<c>Thread.Sleep</c> は STA でメッセージを処理しない。
    /// クリップボードのデータはこのスレッドの物なので、待つ間に他のプロセスが遅れて描く形式を求めると (WM_RENDERFORMAT)、このスレッドが答えるまで相手はクリップボードを開いたままになり、
    /// やり直しがすべて失敗する。マネージドの Join は、STA では COM と送られたメッセージを処理しながら待つ。自分自身は終わらないので、Join は時間切れまで待って false を返す
    /// (.NET 10 で、STA のスレッドが自分を Join(600) すると約 600 ms 待って false を返し、その間に別のスレッドから送ったメッセージに答えることを確かめた。Sleep では答えなかった)。
    /// </summary>
    internal static void PumpingWait(int milliseconds) => Thread.CurrentThread.Join(milliseconds);

    internal static (int Hr, int Attempts) Run(Func<int> flush, Action<int> sleep)
    {
        var attempts = 1;
        var hr = flush();
        foreach (var delay in DelaysMs)
        {
            if (hr != CantOpen)
            {
                break;
            }

            sleep(delay);
            attempts++;
            hr = flush();
        }

        return (hr, attempts);
    }
}
