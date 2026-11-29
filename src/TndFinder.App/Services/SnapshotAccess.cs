using TndFinder.Core.Time;
using TndFinder.Storage;

namespace TndFinder.App.Services;

/// <summary>
/// snapshots.db を初めて要るときに開く入れ物。snapshots.db は 100 世代で数十 MB になり、開くときの
/// <c>PRAGMA quick_check</c> が全ページを読むので、起動時はウィンドウを描いた後にワーカーで開く (App の ContentRendered)。
/// workspace.db を作り直した・壊れていたとき (ウィンドウの前に復元ポイントから戻す) だけ、UI スレッドで先に開く。
/// <para>
/// <see cref="Get"/> はどのスレッドからでも呼べる (1 回だけ開く。並んだ呼び出しは開き終わるのを待つ)。UI スレッドから呼ぶのは
/// 上の復元の経路だけ。自動保存・終了時・復元ポイントの画面・取り込みの before-* はワーカー (<see cref="AppServices.Post"/>) から呼ぶ。
/// </para>
/// </summary>
public sealed class SnapshotAccess : IDisposable
{
    private readonly Func<WorkspaceDb?> _open;
    private readonly IClock _clock;
    private readonly object _gate = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WorkspaceDb? _db;
    private SnapshotRepository? _repo;
    private bool _opened;
    private bool _disposed;

    /// <param name="open">snapshots.db を開く。開けなければ (記録してから) null。</param>
    public SnapshotAccess(Func<WorkspaceDb?> open, IClock clock)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>開き終わった (true = 使える、false = 開けなかった・閉じた)。</summary>
    public Task<bool> Ready => _ready.Task;

    /// <summary>開こうとして開けなかった (まだ開いていないときは false)。</summary>
    public bool Failed => _ready.Task.IsCompletedSuccessfully && !_ready.Task.Result;

    /// <summary>復元ポイントのリポジトリ。まだ開いていなければここで開く。開けなかった・閉じた後は null。</summary>
    public SnapshotRepository? Get()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }
            if (!_opened)
            {
                _opened = true;
                _db = _open();
                _repo = _db is null ? null : new SnapshotRepository(_db, _clock);
                _ready.TrySetResult(_repo is not null);
            }
            return _repo;
        }
    }

    /// <summary>
    /// 終了時 (ワーカーを止めた後)。開いていれば、接続の鍵を最大 <paramref name="wait"/> 待って取れたら閉じて true
    /// (開いていない・開けなかったときも true)。取れなければ閉じずに false (Task 6 N2)。以後の <see cref="Get"/> は null。
    /// </summary>
    public bool TryDispose(TimeSpan wait)
    {
        lock (_gate)
        {
            _disposed = true;
            _repo = null;
            _ready.TrySetResult(false);
            if (_db is null)
            {
                return true;
            }
            if (!_db.TryDispose(wait))
            {
                return false;
            }
            _db = null;
            return true;
        }
    }

    /// <summary>終了時 (ワーカーを止めた後)。開いていれば閉じる。以後の <see cref="Get"/> は null。</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _repo = null;
            _db?.Dispose();
            _db = null;
            _ready.TrySetResult(false);
        }
    }
}
