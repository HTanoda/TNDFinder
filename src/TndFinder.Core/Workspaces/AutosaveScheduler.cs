using TndFinder.Core.Time;

namespace TndFinder.Core.Workspaces;

/// <summary>
/// 自動保存の時期の判定だけ (保存そのものは App の AutosaveService)。UI スレッドだけが触る (スレッド安全ではない)。
/// <para>
/// 保存する: 未保存の変更があり、かつ (最後の変更から <c>debounce</c> (2 秒) たった、または最初の未保存の変更から <c>periodic</c> (5 分) たった)。
/// 前者で連続した変更 (タブのクリック、分割線のドラッグ) を 1 回の保存にまとめ、後者で変更が途切れなくても 5 分に 1 回は保存する。
/// 5 分を「最後の保存から」でなく「最初の未保存の変更から」数えるのは、しばらく変更が無かった後の最初の変更を、
/// まとめずにすぐ保存してしまわないため (続く変更でもう 1 回保存することになる)。
/// </para>
/// <para>
/// 復元ポイントを撮る: 保存するときのうち、最後に撮ってから <c>snapshotEvery</c> (1 時間) 以上たったときだけ。
/// 起動直後は作った時刻を「最後に撮った」とみなす (前回の終了時に撮っているので、最初の定期の復元ポイントは起動から 1 時間後)。
/// </para>
/// <para>
/// 失敗の取り戻し: 保存が失敗したら呼び出し側が <see cref="MarkFailed"/> を呼ぶ。未保存に戻り、10 秒後以降の判定で再び保存する。
/// </para>
/// </summary>
public sealed class AutosaveScheduler
{
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan DefaultPeriodic = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultSnapshotEvery = TimeSpan.FromHours(1);
    public static readonly TimeSpan DefaultRetryBackoff = TimeSpan.FromSeconds(10);

    private readonly Func<TimeSpan> _elapsed;
    private readonly TimeSpan _debounce;
    private readonly TimeSpan _periodic;
    private readonly TimeSpan _snapshotEvery;
    private readonly TimeSpan _retryBackoff = DefaultRetryBackoff;

    // どれも経過時間 (進むだけの時計) の上の時点。壁の時計が戻る・飛ぶと間隔が狂うので使わない (Task 6 B5)
    private TimeSpan _firstChange;
    private TimeSpan _lastChange;
    private TimeSpan _lastSnapshot;
    private TimeSpan _retryNotBefore = TimeSpan.MinValue;

    /// <param name="clock">壁の時計 (間隔には使わない。呼び出し側との互換のために受け取る)。</param>
    /// <param name="elapsed">進むだけの時計 (経過時間)。省略時は <see cref="System.Diagnostics.Stopwatch"/>。</param>
    public AutosaveScheduler(IClock clock, TimeSpan? debounce = null, TimeSpan? periodic = null, TimeSpan? snapshotEvery = null,
        Func<TimeSpan>? elapsed = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (elapsed is null)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            elapsed = () => System.Diagnostics.Stopwatch.GetElapsedTime(started);
        }
        _elapsed = elapsed;
        _debounce = debounce ?? DefaultDebounce;
        _periodic = periodic ?? DefaultPeriodic;
        _snapshotEvery = snapshotEvery ?? DefaultSnapshotEvery;
        _lastSnapshot = _elapsed();
    }

    /// <summary>まだ保存していない変更があるか。</summary>
    public bool IsDirty { get; private set; }

    /// <summary>作業場が変わった (<see cref="WorkspaceService.Changed"/> のたび)。</summary>
    public void MarkDirty()
    {
        var now = _elapsed();
        if (!IsDirty)
        {
            IsDirty = true;
            _firstChange = now;
        }
        _lastChange = now;
    }

    /// <summary>
    /// 保存 (書き込み・変換) が失敗した: 未保存に戻し、<see cref="DefaultRetryBackoff"/> (10 秒) は保存しない
    /// (失敗が続いても毎秒は書かない)。待ちが明けた次の判定で、まとめの 2 秒を満たしていれば保存する。UI スレッド。
    /// </summary>
    public void MarkFailed()
    {
        MarkDirty();
        _retryNotBefore = _elapsed() + _retryBackoff;
    }

    /// <summary>
    /// 今保存するか (1 秒ごとに呼ぶ)。true を返したら、呼び出し側が保存する前提で「保存済み」に戻す。
    /// <paramref name="takeSnapshot"/> は、あわせて定期の復元ポイントを撮るか (true なら撮った時刻として覚える)。
    /// </summary>
    public bool ShouldSave(out bool takeSnapshot)
    {
        takeSnapshot = false;
        if (!IsDirty)
        {
            return false;
        }
        var now = _elapsed();
        if (now < _retryNotBefore)
        {
            return false;
        }
        if (now - _lastChange < _debounce && now - _firstChange < _periodic)
        {
            return false;
        }
        IsDirty = false;
        if (now - _lastSnapshot >= _snapshotEvery)
        {
            takeSnapshot = true;
            _lastSnapshot = now;
        }
        return true;
    }
}
