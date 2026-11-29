using System.Runtime.InteropServices;
using System.Windows.Threading;
using TndFinder.Core.Logging;

namespace TndFinder.Shell;

/// <summary>
/// メニューを出さないシェルの verb (copy / cut / paste / pastelink) を実行する、プロセスの間ずっと生きる 1 本の STA スレッド。
/// <para>
/// スレッドは <c>OleInitialize</c> を 1 回だけ行い、WPF の <see cref="Dispatcher"/> でメッセージを汲み続ける。シェルは貼り付けの仕事を
/// 自分のスレッドへ渡し、このアパートメントのクリップボードのデータオブジェクトを verb が戻ったあとも呼ぶことがある
/// (大きなファイル・ネットワーク先・エクスプローラーでコピーしたデータ)。スレッドが生きてメッセージを汲んでいれば、その呼び出しは届く。
/// </para>
/// <para>
/// 仕事は自前の FIFO キュー (<c>_gate</c> で守る) に積み、Dispatcher には「キューを空にする」呼び出し (<see cref="Drain"/>) だけを送る。
/// 仕事が <c>InvokeCommand</c> の中のモーダルループ (進捗・競合のダイアログ) でメッセージを汲むと、その <see cref="Drain"/> が入れ子で届くが、
/// 走っている仕事があれば何もせずに戻る (<c>_running</c>)。走っていた仕事が戻ると、外側の <see cref="Drain"/> が次の仕事を取り出す。
/// こうして仕事は投入順に 1 つずつ走り、入れ子のループの中で次の verb が割り込むことも、Dispatcher の処理を止めることも無い
/// (<c>Dispatcher.DisableProcessing</c> の中でメッセージが届くと WPF が例外を投げるため、使わない)。
/// </para>
/// <para>
/// <c>OleInitialize</c> に失敗した・スレッドが起動しなかったときは、仕事を受け付けず、どの仕事もその例外で失敗する。
/// </para>
/// <para>
/// 終了 (<see cref="Dispose"/>): 「止める」の印を立て、まだ走っていない仕事を取り消しで終える。スレッドは、走っている仕事が無ければすぐ、
/// あれば (モーダルループの中) その仕事が戻ってから止まる (次の仕事は始めない)。止まる直前に、このスレッドがクリップボードの持ち主なら
/// <c>OleFlushClipboard</c>、そのあと <c>OleUninitialize</c>。待つのは最大 <see cref="JoinTimeout"/> で、超えたら背景スレッドのまま見捨てる
/// (終了を塞がない)。<see cref="Dispose"/> の後に頼まれた仕事は、取り消しで終わる。
/// </para>
/// </summary>
public sealed class ShellVerbThread : IDisposable
{
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);

    private const string LogModule = "ShellMenu";

    private readonly AppLog? _log;
    private readonly Thread _thread;
    private readonly Dispatcher? _dispatcher;
    private readonly Exception? _startError;
    private readonly object _gate = new();
    private readonly Queue<Job> _queue = new();
    private bool _stopping;

    // スレッドの上だけで読み書きする
    private bool _running;

    public ShellVerbThread(AppLog? log = null)
    {
        _log = log;
        Dispatcher? dispatcher = null;
        Exception? startError = null;
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            var oleOk = false;
            try
            {
                var hr = NativeMethods.OleInitialize(IntPtr.Zero);
                oleOk = hr >= 0;
                if (oleOk)
                {
                    dispatcher = Dispatcher.CurrentDispatcher;
                }
                else
                {
                    startError = new COMException("verb のスレッドで OLE を初期化できませんでした。", hr);
                }
            }
#pragma warning disable CA1031 // 起動の失敗は待っている呼び出し側へ渡す (このスレッドの外へ投げない)。
            catch (Exception ex)
            {
                startError = ex;
            }
#pragma warning restore CA1031
            finally
            {
                ready.Set();
            }

            if (dispatcher is null)
            {
                if (oleOk)
                {
                    NativeMethods.OleUninitialize();
                }

                return;
            }

            try
            {
                Dispatcher.Run();
            }
            finally
            {
                try
                {
                    FlushAtExit();
                }
#pragma warning disable CA1031 // 書き出しの失敗で OleUninitialize を飛ばさない (スレッドの終了を完了させる)。
                catch (Exception ex)
                {
                    _log?.Warn(LogModule, $"終了時にクリップボードを書き出せませんでした ({ex.GetType().Name})");
                }
#pragma warning restore CA1031

                NativeMethods.OleUninitialize();
            }
        })
        {
            IsBackground = true,
            Name = "TndFinder.ShellVerb",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        // ready は Dispose しない (時間切れのあとでスレッドが Set しても壊れないように)。
        if (!ready.Wait(StartTimeout))
        {
            _startError = new TimeoutException("verb のスレッドが起動しませんでした。");
            return;
        }

        _dispatcher = dispatcher;
        _startError = startError;
    }

    private abstract class Job
    {
        public abstract void Run();

        public abstract void Cancel();
    }

    private sealed class Job<T> : Job
    {
        private readonly Func<T> _work;

        public Job(Func<T> work)
        {
            _work = work;
        }

        // 継続をこのスレッドの上で走らせない (呼び出し元の await の後ろがこのスレッドを塞がないように)。
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Run()
        {
            try
            {
                Completion.TrySetResult(_work());
            }
#pragma warning disable CA1031 // 仕事の失敗はタスクに乗せる (次の仕事を止めない)。
            catch (Exception ex)
            {
                Completion.TrySetException(ex);
            }
#pragma warning restore CA1031
        }

        public override void Cancel() => Completion.TrySetCanceled();
    }

    /// <summary>このスレッドの ID (確認用ハーネス)。</summary>
    internal int ManagedThreadId => _thread.ManagedThreadId;

    /// <summary>スレッドの上: 止まる直前の書き出し (持ち主のときだけ。開けないときは <see cref="ClipboardFlush"/> が最大 450 ms やり直す)。</summary>
    private void FlushAtExit()
    {
        if (!OwnsClipboard())
        {
            return;
        }

        var (hr, _) = ClipboardFlush.Run(NativeMethods.OleFlushClipboard, ClipboardFlush.PumpingWait);
        if (hr < 0)
        {
            _log?.Warn(LogModule, $"終了時にクリップボードを書き出せませんでした (HRESULT 0x{(uint)hr:X8})");
        }
    }

    /// <summary>今のスレッドがクリップボードの持ち主か (OLE のクリップボードのウインドウがこのスレッドのものか)。</summary>
    internal static bool OwnsClipboard()
    {
        var owner = NativeMethods.GetClipboardOwner();
        return owner != IntPtr.Zero && NativeMethods.GetWindowThreadProcessId(owner, out _) == NativeMethods.GetCurrentThreadId();
    }

    /// <summary>
    /// <paramref name="work"/> をこのスレッドで実行する (投入順に 1 つずつ)。例外はタスクに乗せる。継続はこのスレッドの上で走らせない。
    /// 起動に失敗したスレッドではその例外で、<see cref="Dispose"/> の後は取り消しで終わるタスクを返す (投げない)。
    /// </summary>
    public Task<T> RunAsync<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var job = new Job<T>(work);
        lock (_gate)
        {
            if (_stopping)
            {
                return Task.FromCanceled<T>(new CancellationToken(canceled: true));
            }

            if (_startError is { } error || _dispatcher is null)
            {
                return Task.FromException<T>(_startError ?? new InvalidOperationException("verb のスレッドがありません。"));
            }

            _queue.Enqueue(job);
        }

        // 起こすだけ (入れ子のモーダルループで届いても Drain は何もせずに戻る)。
        _dispatcher.BeginInvoke(new Action(Drain), DispatcherPriority.Normal);
        return job.Completion.Task;
    }

    /// <summary>スレッドの上: キューの仕事を投入順に 1 つずつ実行する。走っている仕事の中 (モーダルループ) から呼ばれたら何もしない。</summary>
    private void Drain()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        try
        {
            while (true)
            {
                Job? job;
                lock (_gate)
                {
                    if (_stopping || !_queue.TryDequeue(out job))
                    {
                        break;
                    }
                }

                job.Run();
            }
        }
        finally
        {
            _running = false;
        }

        StopIfRequested();
    }

    /// <summary>スレッドの上: 止める印があり、走っている仕事が無ければ Dispatcher を止める (走っていれば、その仕事の Drain が戻ったときに止める)。</summary>
    private void StopIfRequested()
    {
        if (_running)
        {
            return;
        }

        bool stop;
        lock (_gate)
        {
            stop = _stopping;
        }

        if (stop)
        {
            // 走っている仕事が無いので、ここで入れ子のループには居ない。
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        }
    }

    public void Dispose()
    {
        List<Job> pending;
        lock (_gate)
        {
            if (_stopping)
            {
                return;
            }

            _stopping = true;
            pending = new List<Job>(_queue);
            _queue.Clear();
        }

        foreach (var job in pending)
        {
            job.Cancel();
        }

        if (_dispatcher is null)
        {
            return;
        }

        // 起こすだけ。走っている仕事があれば (モーダルループの中で届いても) 何もせず、その仕事が戻ってから止まる。
        _dispatcher.BeginInvoke(new Action(StopIfRequested), DispatcherPriority.Normal);
        if (Thread.CurrentThread != _thread)
        {
            _thread.Join(JoinTimeout);
        }
    }
}
