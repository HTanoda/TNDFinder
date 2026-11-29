using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using TndFinder.Core.Time;

namespace TndFinder.Core.Logging;

/// <summary>
/// 計測ログ (perf-yyyyMMdd.csv、列 time,op,key,ms)。enabled=false なら何もしない (起動引数 <c>--perf</c> で有効)。
/// key にはパスを入れない (タブ ID・ドライブ文字・件数のみ。パスからは <see cref="PerfKeys.ForPath"/> で K: / unc / other)。
/// <para>op (名前は <see cref="PerfOps"/>。受け入れチェックリストの §10 の表と対応):</para>
/// <list type="bullet">
/// <item><c>startup.window</c>: プロセスの開始 → メインウィンドウの ContentRendered。</item>
/// <item><c>startup.firstListing</c>: プロセスの開始 → 見えているタブの最初の Live / Stale (key = 見えているタブの数)。</item>
/// <item><c>startup.visibleListings</c>: プロセスの開始 → 見えているタブがすべて読み込み中を抜ける (key = タブの数)。</item>
/// <item><c>tab.activate</c>: タブのクリック (Activate) → 最初の Updated の反映 (key = タブ ID)。
/// <c>tab.firstItems</c> / <c>tab.firstPaint</c> は同じ起点で、行のある一覧の反映 / その描画まで (key = タブ ID:件数)。</item>
/// <item><c>enumerate</c> / <c>tree.enumerate</c>: 列挙 (key = K: / unc / other)。</item>
/// <item><c>group.switch</c>: グループの切り替え → 新しいグループの配置と描画 (key = ペインの数:タブの合計。例 4:200)。</item>
/// <item><c>drive.reconnect</c>: 切断していたドライブの Connected の通知 → そのドライブのタブの最初の Live (key = K: / unc)。</item>
/// <item>UI スレッドの停止の診断 (feedback-3 H09): <c>ui.longop</c>・<c>ui.stall</c>・<c>group.switch.idle</c>・<c>sync.passes</c>・<c>tree.follow</c>・<c>mem</c> (<see cref="PerfOps"/>)。</item>
/// </list>
/// <para>
/// 書き込み: <see cref="Record"/> は行を列 (無制限のチャネル) に積むだけで、呼んだスレッド (UI スレッドを含む) ではファイルに触れない
/// (計測している区間にファイル I/O・ウイルス対策の検査の待ちを入れない)。書き手はスレッドプールの 1 つのタスクで、
/// 日ごとのファイルを開いたまま追記し (FileMode.Append、長さ 0 のときだけ見出し行)、日が変わったら開き直す。列が空になるたびに
/// フラッシュする。<see cref="Dispose"/> は列を閉じて最大 1 秒待つ (終了時の最後の行も書く)。書けない行は捨てる (業務処理を止めない)。
/// </para>
/// </summary>
public sealed class PerfLog : IDisposable
{
    private const string Header = "time,op,key,ms\n";
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly IDisposable NoOp = new NoOpDisposable();
    private static readonly TimeSpan DisposeWait = TimeSpan.FromSeconds(1);

    private readonly string _logDir;
    private readonly IClock _clock;
    private readonly bool _enabled;
    private readonly Channel<Item>? _queue;
    private readonly Task? _writer;
    private readonly ManualResetEventSlim? _writerGate;
    private int _disposed;

    public PerfLog(string logDir, IClock clock, bool enabled)
        : this(logDir, clock, enabled, writerGate: null)
    {
    }

    /// <summary>テスト用: <paramref name="writerGate"/> が開くまで書き手は 1 行も書かない。</summary>
    internal PerfLog(string logDir, IClock clock, bool enabled, ManualResetEventSlim? writerGate)
    {
        _logDir = logDir;
        _clock = clock;
        _enabled = enabled;
        _writerGate = writerGate;
        if (enabled)
        {
            _queue = Channel.CreateUnbounded<Item>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
            _writer = Task.Run(WriteLoopAsync);
        }
    }

    /// <summary>書く設定か (計測のための準備を省くときに見る)。</summary>
    public bool Enabled => _enabled;

    public IDisposable Measure(string op, string? key = null)
    {
        if (!_enabled) return NoOp;
        return new Scope(this, op, key);
    }

    /// <summary>行を書き手の列に積む (ファイルには触れない)。Dispose の後は捨てる。</summary>
    public void Record(string op, string? key, double ms)
    {
        if (_queue is null) return;

        var now = _clock.UtcNow.ToLocalTime();
        var row = string.Create(CultureInfo.InvariantCulture,
            $"{now:HH:mm:ss.fff},{Escape(op)},{Escape(key ?? "")},{ms.ToString("F1", CultureInfo.InvariantCulture)}\n");
        _queue.Writer.TryWrite(new Item(now.ToString("yyyyMMdd", CultureInfo.InvariantCulture), row, null));    }

    /// <summary>
    /// ここまでに積んだ行が書かれてフラッシュされるまで待つ (最大 <paramref name="timeout"/>)。書けたら true。
    /// 計測の CSV を読む確認用 (アプリは終了時の <see cref="Dispose"/> だけで足りる)。UI スレッドからは呼ばない。
    /// </summary>
    public bool Flush(TimeSpan timeout)
    {
        if (_queue is null) return true;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.Writer.TryWrite(new Item(null, null, done))) return _writer!.IsCompleted;
        return done.Task.Wait(timeout);
    }

    /// <summary>列を閉じ、残りの行を書き終えるのを最大 1 秒待つ。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0 || _queue is null) return;
        _queue.Writer.TryComplete();
        try
        {
            _writer!.Wait(DisposeWait);
        }
        catch (AggregateException e)
        {
            Debug.WriteLine("PerfLog writer failed: " + e.InnerException?.GetType().Name);
        }
    }

    private async Task WriteLoopAsync()
    {
        var reader = _queue!.Reader;
        FileStream? stream = null;
        string? day = null;
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out var item))
                {
                    _writerGate?.Wait();
                    if (item.Done is { } done)
                    {
                        FlushQuietly(stream);
                        done.TrySetResult();
                        continue;
                    }
                    try
                    {
                        if (stream is null || day != item.Day)
                        {
                            stream?.Dispose();
                            stream = null;
                            day = item.Day;
                            Directory.CreateDirectory(_logDir);
                            stream = new FileStream(Path.Combine(_logDir, $"perf-{item.Day}.csv"), FileMode.Append, FileAccess.Write,
                                FileShare.ReadWrite | FileShare.Delete);
                            if (stream.Length == 0)
                            {
                                stream.Write(Utf8NoBom.GetBytes(Header));
                            }
                        }
                        stream.Write(Utf8NoBom.GetBytes(item.Row!));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                    {
                        // 計測失敗で業務処理を止めない。行は捨て、次の行で開き直す。
                        Debug.WriteLine("PerfLog write failed: " + e.GetType().Name);
                        stream?.Dispose();
                        stream = null;
                        day = null;
                    }
                }
                // 列が空になった: 外から読めるようにフラッシュする
                FlushQuietly(stream);
            }
        }
        finally
        {
            FlushQuietly(stream);
            stream?.Dispose();
            // 閉じた後に残った Flush の待ちを放す
            while (reader.TryRead(out var rest))
            {
                rest.Done?.TrySetResult();
            }
        }
    }

    private static void FlushQuietly(FileStream? stream)
    {
        try
        {
            stream?.Flush();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            Debug.WriteLine("PerfLog flush failed: " + e.GetType().Name);
        }
    }

    private static string Escape(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";

    /// <summary>書く行 (Day + Row) か、フラッシュの待ち (Done)。</summary>
    private sealed record Item(string? Day, string? Row, TaskCompletionSource? Done);

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class Scope : IDisposable
    {
        private readonly PerfLog _owner;
        private readonly string _op;
        private readonly string? _key;
        private readonly long _start = Stopwatch.GetTimestamp();
        private bool _done;

        public Scope(PerfLog owner, string op, string? key)
        {
            _owner = owner;
            _op = op;
            _key = key;
        }

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            _owner.Record(_op, _key, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
        }
    }
}
