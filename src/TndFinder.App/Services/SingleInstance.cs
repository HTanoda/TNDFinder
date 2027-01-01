using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Startup;

namespace TndFinder.App.Services;

/// <summary>
/// 単一起動。ミューテックス <see cref="MutexName"/> を最初の起動が持ち、名前付きパイプ <see cref="PipeName"/> で
/// 2 つ目以降の起動からパス (コマンドライン引数) を受け取る。2 つ目の起動は <see cref="TrySend"/> で送って終了する。
/// 分け方: 引数の絞り込みと電文の組み立て・読み取りは純粋な静的関数 (<see cref="PathArguments"/>・<see cref="Encode"/>・
/// <see cref="Decode"/>)、ミューテックスはこのクラス、パイプの受け口は <see cref="Server"/>。
/// 電文: パス 1 つにつき UTF-8 (BOM なし) の 1 行 (LF 区切り)。パスだけを送る (--perf などのフラグは送らない)。
/// 引数は <see cref="TndFinder.Core.Startup.StartupOptions.Paths"/> を渡す (生の起動引数を渡さない: <c>--data-dir</c> の値は完全修飾のパスなので、
/// <see cref="PathArguments"/> に通すと「開くパス」として最初の起動へ送られてしまう)。
/// <c>--data-dir</c> の起動は <see cref="NamesFor"/> で置き場所ごとの名前を使う。
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string Module = "instance";

    public const string MutexName = @"Local\TndFinder.SingleInstance." + AppIdentity.AppId;

    public const string PipeName = "TndFinder." + AppIdentity.AppId;

    /// <summary>
    /// この起動が使うミューテックスとパイプの名前。<paramref name="dataDir"/> が null (ふだんの起動) か、既定のデータフォルダー
    /// (<see cref="AppPaths.DefaultDataDir"/>) と同じ場所なら <see cref="MutexName"/> / <see cref="PipeName"/> (インストーラーの AppMutex と同じ)、
    /// そうでなければ置き場所ごとの名前。
    /// </summary>
    public static (string Mutex, string Pipe) NamesFor(string? dataDir) =>
        TndFinder.Core.Startup.SingleInstanceNames.For(MutexName, PipeName, dataDir, AppPaths.DefaultDataDir);

    /// <summary>1 回の電文の上限 (これを超えた分は読まない)。</summary>
    internal const int MaxMessageBytes = 256 * 1024;

    /// <summary>1 回の電文で受け付けるパスの上限 (誤って大量に渡されてもタブを開きすぎない)。</summary>
    internal const int MaxPaths = 64;

    private const int AsfwAny = -1;

    private readonly Mutex _mutex;
    private bool _disposed;

    private SingleInstance(Mutex mutex, bool isFirst)
    {
        _mutex = mutex;
        IsFirst = isFirst;
    }

    /// <summary>
    /// このプロセスがミューテックスを持っている (最初の起動) か。<see cref="Acquire"/> で作ったとき、または
    /// <see cref="WaitForOwnership"/> で取れたときに true。<see cref="Dispose"/> は true のときだけミューテックスを放す。
    /// </summary>
    public bool IsFirst { get; private set; }

    /// <summary>ミューテックスを取る。既にほかの起動が持っていれば <see cref="IsFirst"/> が false。取ったスレッドで <see cref="Dispose"/> する。</summary>
    public static SingleInstance Acquire(string mutexName = MutexName)
    {
        var mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        return new SingleInstance(mutex, createdNew);
    }

    /// <summary>
    /// ほかの起動が持っているミューテックスを、放されるまで最大 <paramref name="timeout"/> 待つ (UI スレッドで呼ぶ。取ったスレッドで放すため)。
    /// パイプにつながらなかったとき (前の起動が終わりかけで受け口を閉じた後) に使う: 前の起動は workspace.db を閉じてから放すので、
    /// 取れたら DB はもう閉じている。持ち主が放さずに終わった (AbandonedMutexException) ときも取れたものとして扱う。
    /// 取れたら <see cref="IsFirst"/> が true になって true を返す。時間切れなら false (持たないまま)。
    /// </summary>
    public bool WaitForOwnership(TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsFirst)
        {
            return true;
        }
        try
        {
            IsFirst = _mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            // 持ち主のスレッドが放さずに終わった: 所有はこちらに移っている
            IsFirst = true;
        }
        return IsFirst;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (IsFirst)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 取ったスレッドと違うスレッドから呼ばれた。ハンドルを閉じればプロセスの終了で放される。
            }
        }
        _mutex.Dispose();
    }

    // ---- 純粋な関数 ----

    /// <summary>
    /// コマンドライン引数のうち、開くパス (完全修飾のパス: <c>C:\…</c> / <c>\\server\share\…</c>) だけを正規化して返す。
    /// フラグ (<c>-</c> で始まるもの。<c>/perf</c> のような <c>/</c> 始まりは完全修飾でないので落ちる)・相対パス・改行や NUL を含むものは捨てる。
    /// 前後の空白と引用符は外す。多すぎる分 (<see cref="MaxPaths"/> 超) も捨てる。
    /// ファイルシステムには触れない (有るかどうかは一覧のサービスがワーカーで調べる)。
    /// </summary>
    public static IReadOnlyList<string> PathArguments(IEnumerable<string>? args)
    {
        var result = new List<string>();
        if (args is null)
        {
            return result;
        }
        foreach (var raw in args)
        {
            var s = PathNormalizer.TrimPath(PathNormalizer.TrimPath(raw).Trim('"'));
            if (s.Length == 0 || s[0] is '-' || s.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            {
                continue;
            }
            if (!Path.IsPathFullyQualified(s))
            {
                continue;
            }
            result.Add(PathNormalizer.Normalize(s, null));
            if (result.Count == MaxPaths)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>電文を組み立てる (パス 1 つにつき 1 行、UTF-8・BOM なし)。</summary>
    public static byte[] Encode(IEnumerable<string> paths)
    {
        var sb = new StringBuilder();
        foreach (var p in paths)
        {
            sb.Append(p).Append('\n');
        }
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(sb.ToString());
    }

    /// <summary>電文を読む。受け取った側でも <see cref="PathArguments"/> と同じ規則で絞り込む (送り手を信用しない)。</summary>
    public static IReadOnlyList<string> Decode(ReadOnlySpan<byte> message)
    {
        var text = new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(message);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }
        return PathArguments(text.Split('\n').Select(l => l.TrimEnd('\r')));
    }

    // ---- 送る側 (2 つ目の起動) ----

    /// <summary>電文の終わりの印 (パスには NUL が入らない: <see cref="PathArguments"/> が捨てる)。</summary>
    internal const byte EndOfMessage = 0x00;

    /// <summary>
    /// 最初の起動へパスを送り、受け取った側が<b>画面のスレッドで処理した</b>という返事を <paramref name="replyWait"/> まで待つ (Task 6 E1)。
    /// 送る前に AllowSetForegroundWindow(ASFW_ANY) を呼び、受け取った側が自分を前面に出せるようにする。
    /// <paramref name="connectTimeout"/> 以内につながらなければ <see cref="HandOffResult.NotConnected"/> (無い・閉じた・閉じている途中)。
    /// つながったあとの返事の読み方は <see cref="SingleInstanceGate.ResultOfReply"/> (N4): 「処理した」= Delivered、「閉じている」= Closing、
    /// 「画面が受けられない」= UiBusy、「起動の途中」= Starting、何も来ずに切れた = Dropped、つながったまま時間切れ = NoReply (受け口のスレッドまで止まっている)。
    /// </summary>
    /// <param name="startingLog">渡し直しの間で共有する印 (「起動の途中」の INFO を、続くあいだは 1 回だけ書く。最終レビュー A の FA6)。null なら毎回書く。</param>
    public static HandOffResult TrySend(IReadOnlyList<string> paths, TimeSpan connectTimeout, TimeSpan replyWait, AppLog? log, string pipeName = PipeName,
        OncePerEpisode<bool>? startingLog = null)
    {
        AllowSetForegroundWindow(AsfwAny);
        NamedPipeClientStream client;
        try
        {
            client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect((int)Math.Clamp(connectTimeout.TotalMilliseconds, 0, int.MaxValue));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            log?.Warn(Module, $"既に起動している TND Finder の受け口につながりませんでした ({ex.GetType().Name})");
            startingLog?.Reset(true);
            return HandOffResult.NotConnected;
        }
        using (client)
        {
            try
            {
                var message = Encode(paths);
                client.Write(message);
                client.WriteByte(EndOfMessage);
                client.Flush();
                using var cts = new CancellationTokenSource(replyWait);
                var reply = new byte[1];
                var n = client.ReadAsync(reply, cts.Token).AsTask().GetAwaiter().GetResult();
                var result = SingleInstanceGate.ResultOfReply(n, reply[0], timedOut: false);
                if (result != HandOffResult.Starting)
                {
                    // 「起動の途中」が途切れた: 次にまた来たら書く
                    startingLog?.Reset(true);
                }
                if (result == HandOffResult.Closing)
                {
                    log?.Info(Module, "既に起動している TND Finder から、閉じている途中だと返事が来ました");
                }
                else if (result == HandOffResult.UiBusy)
                {
                    log?.Warn(Module, "既に起動している TND Finder から、画面が時間内に受けられなかったと返事が来ました");
                }
                else if (result == HandOffResult.Starting)
                {
                    // 1 秒ごとに渡し直すので、続くあいだは最初の 1 回だけ書く (最終レビュー A の FA6)
                    if (startingLog?.TryAnnounce(true) ?? true)
                    {
                        log?.Info(Module, "既に起動している TND Finder から、まだ起動の処理を終えていないと返事が来ました (終えるまで待って渡し直します)");
                    }
                }
                else if (result == HandOffResult.Dropped)
                {
                    log?.Warn(Module, "既に起動している TND Finder から、返事が来ないまま切れました (閉じている途中など)");
                }
                return result;
            }
            catch (OperationCanceledException)
            {
                log?.Warn(Module, $"既に起動している TND Finder から、{replyWait.TotalSeconds:0} 秒以内に返事が来ませんでした (応答していない)");
                startingLog?.Reset(true);
                return SingleInstanceGate.ResultOfReply(0, 0, timedOut: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // つながったあとで切れた (閉じている途中など): 返事が来ずに切れたのと同じ (N4)
                log?.Warn(Module, $"既に起動している TND Finder へ渡す途中で切れました ({ex.GetType().Name})");
                startingLog?.Reset(true);
                return SingleInstanceGate.ResultOfReply(0, 0, timedOut: false);
            }
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    // ---- 受ける側 (最初の起動) ----

    /// <summary>
    /// パイプの受け口。バックグラウンド (スレッドプール) で接続を 1 つずつ待ち、電文を読むたびに
    /// <c>received</c> をそのスレッドで呼ぶ。<c>received</c> は返事を返す (<see cref="SingleInstanceGate.ReceiverReply"/>。呼ばれた側が Dispatcher で
    /// 時間を区切って待つ)。「処理した」なら <see cref="SingleInstanceGate.HandledByte"/>、「閉じている」なら <see cref="SingleInstanceGate.ClosingByte"/>、「画面が受けられない」なら <see cref="SingleInstanceGate.UiBusyByte"/> を送り返す
    /// (Task 6 E1・N4: 画面だけ固まっていた・閉じ始めていたら、送った側が「渡せなかった」と分かり、ミューテックスを長く待つ)。
    /// パイプは今のユーザーだけが開ける (ネットワーク経由は拒否)。<see cref="Dispose"/> で止める (窓を閉じ始めたら、すぐ止める: D8)。
    /// </summary>
    public sealed class Server : IDisposable
    {
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

        private readonly string _pipeName;
        private readonly Func<IReadOnlyList<string>, HandOffReply> _received;
        private readonly AppLog _log;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        // 「起動の途中」と返した INFO を、続くあいだは 1 回だけ書く (最終レビュー A の FA6)
        private readonly OncePerEpisode<bool> _startingLog = new();

        private Server(string pipeName, Func<IReadOnlyList<string>, HandOffReply> received, AppLog log)
        {
            _pipeName = pipeName;
            _received = received;
            _log = log;
            _loop = Task.Run(() => LoopAsync(_cts.Token));
        }

        public static Server Start(Func<IReadOnlyList<string>, HandOffReply> received, AppLog log, string pipeName = PipeName)
        {
            ArgumentNullException.ThrowIfNull(received);
            ArgumentNullException.ThrowIfNull(log);
            return new Server(pipeName, received, log);
        }

        private int _stopped;
        private bool _disposed;

        /// <summary>
        /// 閉じる合図だけを出して待たない (Task 6 N10: 窓を閉じ始めたときに UI スレッドを止めない)。受け口のループは合図を見て、
        /// 自分で接続の待ちを抜けて終わる (読んでいる最中の受け取りは、返事を送らずに切れる = 送った側は「切れた」として長く待つ)。
        /// </summary>
        public void Stop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) == 0)
            {
                _cts.Cancel();
            }
        }

        /// <summary>止めて (<see cref="Stop"/>)、ループが終わるのを最大 1 秒待ってから片付ける (終了の最後。OnExit)。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Stop();
            try
            {
                // 受け口のループは UI スレッドを待たない (received は Dispatcher へ投げるだけ) ので、ここで待っても固まらない
                _loop.Wait(TimeSpan.FromSeconds(1));
            }
            catch (AggregateException)
            {
                // ループ内の失敗は記録済み
            }
            _cts.Dispose();
        }

        private async Task LoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                NamedPipeServerStream pipe;
                try
                {
                    pipe = Create(_pipeName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 同じ名前のパイプをほかのプロセスが持っている (古いミューテックスで最初の起動を引き継いだ場合など)
                    _log.Warn(Module, $"単一起動の受け口を作れませんでした ({ex.GetType().Name})。2 つ目の起動からパスを受け取れません");
                    return;
                }
                await using (pipe.ConfigureAwait(false))
                {
                    try
                    {
                        await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                        var message = await ReadAsync(pipe, ct).ConfigureAwait(false);
                        var reply = _received(Decode(message));
                        if (reply == HandOffReply.Closing)
                        {
                            _log.Info(Module, "2 つ目の起動から受け取りましたが、閉じている途中のため処理しません。閉じていると返します");
                        }
                        else if (reply == HandOffReply.UiBusy)
                        {
                            _log.Warn(Module, "2 つ目の起動から受け取りましたが、画面が時間内に受けられませんでした。画面が受けられないと返します");
                        }
                        if (reply != HandOffReply.Starting)
                        {
                            _startingLog.Reset(true);
                        }
                        else if (_startingLog.TryAnnounce(true))
                        {
                            // 送った側は 1 秒ごとに渡し直すので、続くあいだは最初の 1 回だけ書く (最終レビュー A の FA6)
                            _log.Info(Module, "2 つ目の起動から受け取りましたが、まだ起動の処理を終えていないため受け取りません。起動の途中と返します");
                        }
                        // 返事を送る (送った側は「処理した」を待って「渡せた」とする。「閉じている」なら長く待ち、「画面が受けられない」なら 1 回だけ渡し直す)。
                        // 止める合図のあとは何も送らない (Task 6 Q4: 送った側は「切れた」= 長く待ち、先が終わったらふつうに起動する)。
                        // 書くのは取り消しを見る WriteAsync (前の同期の WriteByte は、合図のあとでも書けた)
                        if (SingleInstanceGate.ByteToSend(reply, ct.IsCancellationRequested) is not { } b)
                        {
                            _log.Info(Module, "受け口を止める合図のあとのため、2 つ目の起動へ返事を送りません");
                            return;
                        }
                        await pipe.WriteAsync(new[] { b }, ct).ConfigureAwait(false);
                        await pipe.FlushAsync(ct).ConfigureAwait(false);
                        pipe.WaitForPipeDrain();
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        // 1 回の失敗 (途中で切れた・読み取りが時間切れ) で受け口を止めない
                        _log.Warn(Module, $"2 つ目の起動からの受け取りに失敗しました ({ex.GetType().Name})");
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

        /// <summary>
        /// 終わりの印 (<see cref="EndOfMessage"/>) か、送り手が閉じるまで読む (上限 <see cref="MaxMessageBytes"/>、<see cref="ReadTimeout"/> で打ち切り)。
        /// 印は返さない。
        /// </summary>
        private static async Task<byte[]> ReadAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ReadTimeout);
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (buffer.Length < MaxMessageBytes)
            {
                var n = await pipe.ReadAsync(chunk, timeout.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    break;
                }
                var end = Array.IndexOf(chunk, EndOfMessage, 0, n);
                var take = end >= 0 ? end : n;
                buffer.Write(chunk, 0, (int)Math.Min(take, MaxMessageBytes - buffer.Length));
                if (end >= 0)
                {
                    break;
                }
            }
            return buffer.ToArray();
        }

        /// <summary>今のユーザーだけが開けるパイプを作る (ネットワーク経由は拒否)。タブの一覧を渡す口 (<see cref="TndFinder.Core.Interop.TabListServer"/>) も同じ制限で作る。</summary>
        internal static NamedPipeServerStream Create(string pipeName)
        {
            var security = new PipeSecurity();
            var user = WindowsIdentity.GetCurrent().User
                ?? throw new UnauthorizedAccessException("The current user has no SID.");
            security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            return NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, inBufferSize: 0, outBufferSize: 0, security);
        }
    }
}
