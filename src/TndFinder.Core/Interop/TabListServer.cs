using System.IO.Pipes;
using TndFinder.Core.Logging;

namespace TndFinder.Core.Interop;

/// <summary>
/// 開いているタブの一覧を、同じ PC の同じ利用者のアプリ (TND Dock など) へ渡す、読むだけの口。
/// 単一起動のパイプ (パスを受け取って開く) とは別の名前にする: 互いの電文を取り違えず、こちらが詰まっても 2 つ目の起動の受け渡しを待たせない。
/// 頼まれたときだけ <c>collect</c> を呼ぶ (つながるまでは接続を待つだけで、何も数えない)。1 つずつ相手をし、1 回ごとに時間を区切る。
/// 渡せないとき (起動の途中・閉じている途中・画面が受けられない) は、何も返さずに閉じる。
/// パイプを作るのは呼ぶ側 (開ける相手の制限は Windows の物なので App が付ける)。
/// </summary>
public sealed class TabListServer : IDisposable
{
    private const string Module = "tablist";

    /// <summary>頼みを読む・返事を書く・相手が閉じるのを待つ、を合わせた 1 回の上限 (読まない相手に口をふさがせない)。</summary>
    public static readonly TimeSpan DefaultExchangeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>単一起動のパイプの名前から、この口の名前を決める (<c>--data-dir</c> の起動では、置き場所ごとの名前になる)。</summary>
    public static string PipeNameFor(string singleInstancePipe) => singleInstancePipe + ".Tabs";

    private readonly Func<NamedPipeServerStream> _create;
    private readonly Func<IReadOnlyCollection<TabListRow>?> _collect;
    private readonly AppLog _log;
    private readonly TimeSpan _exchangeTimeout;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    // 続けて失敗するあいだ、WARN は最初の 1 回だけ書く (相手は検索を開くたびに頼んでくる)
    private readonly OncePerEpisode<bool> _failureLog = new();
    private int _stopped;
    private bool _disposed;

    private TabListServer(Func<NamedPipeServerStream> create, Func<IReadOnlyCollection<TabListRow>?> collect, AppLog log, TimeSpan exchangeTimeout)
    {
        _create = create;
        _collect = collect;
        _log = log;
        _exchangeTimeout = exchangeTimeout;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <param name="create">非同期で双方向のパイプを 1 つ作る (接続のたびに呼ぶ)。</param>
    /// <param name="collect">今のタブを集める。受け口のスレッドから呼ぶので、画面のスレッドを待つなら呼ばれた側で時間を区切る。渡せなければ null。</param>
    public static TabListServer Start(Func<NamedPipeServerStream> create, Func<IReadOnlyCollection<TabListRow>?> collect, AppLog log,
        TimeSpan? exchangeTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(collect);
        ArgumentNullException.ThrowIfNull(log);
        return new TabListServer(create, collect, log, exchangeTimeout ?? DefaultExchangeTimeout);
    }

    /// <summary>閉じる合図だけを出して待たない (窓を閉じ始めたときに画面のスレッドを止めない)。</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 0)
        {
            _cts.Cancel();
        }
    }

    /// <summary>止めて、ループが終わるのを最大 1 秒待ってから片付ける。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        Stop();
        // LoopAsync は例外を外へ出さない
        _loop.Wait(TimeSpan.FromSeconds(1));
        _cts.Dispose();
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = _create();
            }
            catch (Exception ex)
            {
                // 同じ名前のパイプをほかのプロセスが持っているなど。この口が無くても TND Finder は動くので、あきらめる
                _log.Warn(Module, $"タブの一覧を渡す口を作れませんでした ({ex.GetType().Name})。ほかのアプリはタブの一覧を読めません");
                return;
            }
            await using (pipe.ConfigureAwait(false))
            {
                try
                {
                    await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                    await ExchangeAsync(pipe, ct).ConfigureAwait(false);
                    _failureLog.Reset(true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // 1 回の失敗 (途中で切れた・時間切れ) で口を閉じない
                    if (_failureLog.TryAnnounce(true))
                    {
                        _log.Warn(Module, $"タブの一覧を渡せませんでした ({ex.GetType().Name})");
                    }
                    try
                    {
                        await Task.Delay(200, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }
    }

    private async Task ExchangeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_exchangeTimeout);
        var one = new byte[1];
        if (await pipe.ReadAsync(one, timeout.Token).ConfigureAwait(false) == 0 || one[0] != TabListMessage.Request)
        {
            return;
        }
        if (_collect() is not { } rows)
        {
            return;
        }
        await pipe.WriteAsync(TabListMessage.Encode(rows), timeout.Token).ConfigureAwait(false);
        await pipe.FlushAsync(timeout.Token).ConfigureAwait(false);
        // 相手が読み終えて閉じるまで待つ (先に閉じると、読み残しが消えることがある)。WaitForPipeDrain は時間を区切れないので使わない
        _ = await pipe.ReadAsync(one, timeout.Token).ConfigureAwait(false);
    }
}
