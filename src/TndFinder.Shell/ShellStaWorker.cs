using System.Collections.Concurrent;

namespace TndFinder.Shell;

/// <summary>
/// シェルの COM 操作 (<c>IFileOperation</c> など) を UI の外で順に実行する、1 本の STA スレッド。
/// <para>
/// ループは <see cref="BlockingCollection{T}"/> から取り出して実行するだけで、ウインドウメッセージは汲まない。
/// <c>IFileOperation.PerformOperations</c> は進捗・確認ダイアログを出すとき、その呼び出しの中で自分のモーダルループを回して
/// このスレッドのメッセージを汲むため、ダイアログの表示にはこれで足りる。待っている間 (取り出し待ち) にメッセージを汲む必要がある
/// 処理 (このスレッドで作ったウインドウを呼び出しの外で生かす、STA のオブジェクトを別アパートメントから呼ばせる) は載せないこと。
/// </para>
/// <para>
/// 1 本のスレッドに積んだ仕事は、積んだ順に 1 つずつ走る。どの操作を、どのスレッドに、いつ積むかは呼ぶ側が決める
/// (<see cref="ShellFileOps"/>: 削除・移動・「元に戻す」は共有の作業用スレッド、名前の変更・新規作成は、帳簿 <see cref="FileOpGate"/> の待ちが明けたあと、
/// その操作だけのスレッド。関わりの在る操作どうしの順は、帳簿が決める)。
/// </para>
/// </summary>
public sealed class ShellStaWorker : IDisposable
{
    private static readonly TimeSpan JoinTimeout = TimeSpan.FromSeconds(3);

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private int _disposed;
    private int _queued;

    public ShellStaWorker()
    {
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "TndFinder.ShellSta",
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>これまでに積まれた仕事の数 (テスト用: 引数の検査がシェルに触れる前に返ることを確かめる)。</summary>
    internal int QueuedCount => Volatile.Read(ref _queued);

    /// <summary><paramref name="action"/> を STA スレッドで実行する。例外はタスクに乗せて返す。</summary>
    public Task RunAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return RunAsync<object?>(() =>
        {
            action();
            return null;
        });
    }

    /// <summary><paramref name="func"/> を STA スレッドで実行し、戻り値を返す。例外はタスクに乗せて返す。</summary>
    public Task<T> RunAsync<T>(Func<T> func) => RunAsync(func, onStarted: null, onSkipped: null);

    /// <summary>
    /// <see cref="RunAsync{T}(Func{T})"/> に、走り始めたとき (<paramref name="onStarted"/>、STA スレッドで) と、終了時に始まる前に取り消したとき
    /// (<paramref name="onSkipped"/>、<see cref="Shutdown"/>。タスクは取り消し) の知らせを足したもの (操作の種類ごとの数え。Task 5 F7)。
    /// </summary>
    public Task<T> RunAsync<T>(Func<T> func, Action? onStarted, Action? onSkipped)
    {
        ArgumentNullException.ThrowIfNull(func);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // 継続を STA スレッドの上で走らせない (呼び出し元の await の後ろがこのスレッドを塞がないように)。
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _pending);
        try
        {
            _queue.Add(() =>
            {
                try
                {
                    RunTaken(tcs, func, onStarted, onSkipped);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            });
            Interlocked.Increment(ref _queued);
        }
        catch (InvalidOperationException)
        {
            // Dispose と競合して CompleteAdding 済みだった。
            Interlocked.Decrement(ref _pending);
            throw new ObjectDisposedException(nameof(ShellStaWorker));
        }

        return tcs.Task;
    }

    /// <summary>
    /// 積まれていて終わっていない仕事 (待っている・走っている) があるか (どのスレッドから読んでもよい)。削除の承認のあと「前の操作が終わってから削除します」を
    /// 出すかの判断に使う (最終レビュー B の FB2)。読んだ直後に変わりうる (知らせのためだけに使う)。
    /// </summary>
    public bool Busy => Volatile.Read(ref _pending) > 0;

    private int _pending;

    private void RunTaken<T>(TaskCompletionSource<T> tcs, Func<T> func, Action? onStarted, Action? onSkipped)
    {
        AfterTakenForTest?.Invoke();
        // 待ち → 実行中 / 取り消し の切り替えは、終了 (Shutdown) が印を立てるのと同じ鍵の中で決める (修正 T11)。
        // 走り始めの数え (onStarted) も鍵の中: 終了がそのあとに数えを読んでも、この仕事はどちらかに必ず入っている。仕事の本体は鍵の外で走らせる
        bool cancelled;
        lock (_stateGate)
        {
            cancelled = _cancelQueued;
            if (!cancelled)
            {
                onStarted?.Invoke();
            }
        }
        if (cancelled)
        {
            // 終了時に、始まる前に取り消した (Shutdown)
            tcs.TrySetCanceled();
            onSkipped?.Invoke();
            return;
        }
        try
        {
            tcs.TrySetResult(func());
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    /// <summary>
    /// 終了時 (Task 5 F7): 新しい仕事を受け付けず、<paramref name="cancelQueued"/> ならまだ始まっていない仕事を取り消し (タスクは取り消し、
    /// 積んだときの <c>onSkipped</c> を呼ぶ)、走っている仕事の終わりを <paramref name="join"/> まで待つ。終わったら true。
    /// </summary>
    public bool Shutdown(TimeSpan join, bool cancelQueued)
    {
        if (cancelQueued)
        {
            CancelQueued();
        }
        return Stop(join);
    }

    /// <summary>
    /// 終了時の取り消しだけを行う (待たない。<see cref="Shutdown"/> の前に、ほかのスレッドの取り消しとそろえて先に呼ぶため。設計書 8.3):
    /// まだ始まっていない仕事を、この呼び出しの中で取り消し (タスクは取り消し、積んだときの <c>onSkipped</c> を呼ぶ)、以後に取り出す仕事も走らせない。
    /// 走っている仕事は止めない。新しい仕事は受け付けるが、取り出した時点で取り消す。何度呼んでもよい。
    /// </summary>
    public void CancelQueued()
    {
        // 以後に取り出す仕事は走らせずに取り消す (走っている仕事は止めない)。仕事の側の切り替えと同じ鍵の中で立てる (修正 T11)
        lock (_stateGate)
        {
            _cancelQueued = true;
        }
        // まだ列にある仕事は、走っている仕事が戻るのを待たずに、ここで取り出して取り消す (修正 T4: 走っている仕事が上限を過ぎても、
        // 取り消しと数えをこの呼び出しの中で確定させる)。取り出しは BlockingCollection の 1 つの操作なので、ループと同じ仕事を 2 回取ることは無い。
        // 取り出した仕事は印を見て、func を走らせずに取り消して onSkipped を呼ぶだけ
        while (_queue.TryTake(out var work))
        {
            work();
        }
    }

    /// <summary>
    /// <see cref="CancelQueued"/> か <see cref="Shutdown"/> (取り消しつき) で門が閉じたか (どのスレッドから読んでもよい)。閉じたあとに積んだ仕事は始まらない。
    /// 新しい仕事を積む前に、断るかを決めるのに使う (<c>ShellUndo.ExecuteAsync</c>。設計書 5.5)。
    /// </summary>
    public bool QueueClosed
    {
        get
        {
            lock (_stateGate)
            {
                return _cancelQueued;
            }
        }
    }

    /// <summary>
    /// テストだけが設定する: 作業用スレッドが仕事を取り出したあと・始める前に呼ぶ (その間に終了を差し込むため。修正 T11)。製品のコードは設定しない (既定 null)。
    /// </summary>
    internal Action? AfterTakenForTest { get; set; }

    public void Dispose() => Stop(JoinTimeout);

    /// <summary>新しい仕事を受け付けず、ループの終わりを <paramref name="join"/> まで待つ (2 回目以降はすでに終わったかだけを返す)。</summary>
    private bool Stop(TimeSpan join)
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _queue.CompleteAdding();
        }
        if (Thread.CurrentThread == _thread)
        {
            return false;
        }
        // 走っている操作 (ダイアログ表示中など) が戻らなければ諦める。背景スレッドなので終了は妨げない。
        return _thread.Join(join);
    }

    // _stateGate を握って読み書きする (仕事の 待ち → 実行中 の切り替えと、終了の取り消しの印。修正 T11)
    private readonly object _stateGate = new();
    private bool _cancelQueued;

    private void Loop()
    {
        foreach (var work in _queue.GetConsumingEnumerable())
        {
            // work は自分で例外をタスクに乗せる。ここで落ちることは無い。
            work();
        }

        // BlockingCollection は Dispose しない: Dispose と競合した RunAsync の Add が InvalidOperationException
        // (CompleteAdding 済み) ではなく ObjectDisposedException になるのを避けるため。持つのは待ち用のハンドルだけで、GC に任せる。
    }
}
