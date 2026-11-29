using TndFinder.Core.Paths;

namespace TndFinder.Core.Listing;

/// <summary>接続を確かめたときに、止まったネットワーク先の見張りを付け直すか (<see cref="RemoteWatchRetry.Confirmed"/>)。</summary>
public enum ReattachDecision
{
    /// <summary>付け直してよい。</summary>
    Attach,

    /// <summary>続けて失敗しているので、今回は付け直さない。</summary>
    Hold,

    /// <summary>今回から付け直さなくなった (ログを 1 行残すため。扱いは <see cref="Hold"/> と同じ)。</summary>
    HoldStarted,
}

/// <summary>
/// 止まったネットワーク先の見張りを、いつ付け直すかの判定 (Task 5 / F17、純粋な状態。スレッドセーフではない: 見張りのワーカーだけが触る)。
/// <para>
/// 規則: ネットワーク先の見張りが止まったら (エラーで止まった・始められなかった)、その停止は「保留」として控え、次にその根の接続を確かめたとき
/// (<see cref="Confirmed"/>) に 1 回だけ付け直す。保留の停止は、それまでに根が切断になったら (<see cref="RootWentDown"/>) 切断が原因として数えない。
/// 接続を確かめたときに残っていた保留の停止のうち、始められなかったもの・始めてから <see cref="QuickStopWindow"/> (60 秒) 未満で止まったものだけを
/// 「続けての失敗」として数え、数えは <see cref="StrikeLifetime"/> (10 分) で消える。生きている数えが <see cref="StrikeLimit"/> (2) 以上のフォルダーは、
/// 数えが消えるまで接続の確認では付け直さない。タブが見なくなった・設定を切り替えたら (<see cref="Forget"/> / <see cref="Clear"/>) 数えを消す。
/// </para>
/// <para>
/// 付け直しを試すのは接続の確認 1 回につき 1 回 (確認は接続中なら <c>connectedPollSec</c> ごと、見張りのエラーのあとは監視役への依頼ですぐ)。
/// </para>
/// </summary>
public sealed class RemoteWatchRetry
{
    /// <summary>この時間未満で止まった見張りは「続けての失敗」に数える (それより長く働いたあとの停止は数えない)。</summary>
    public static readonly TimeSpan QuickStopWindow = TimeSpan.FromSeconds(60);

    /// <summary>数えが消えるまでの時間。</summary>
    public static readonly TimeSpan StrikeLifetime = TimeSpan.FromMinutes(10);

    /// <summary>生きている数えがこの数以上なら付け直さない。</summary>
    public const int StrikeLimit = 2;

    private readonly Dictionary<string, State> _states = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 見張りが止まった。<paramref name="ranFor"/> は始めてから止まるまでの時間 (始められなかったら null)。
    /// ここでは数えず、次の <see cref="Confirmed"/> で決める (それまでに根が切れたら数えない)。
    /// </summary>
    public void Stopped(string key, TimeSpan? ranFor, DateTimeOffset now)
    {
        var s = StateOf(key);
        var quick = ranFor is not { } d || d < QuickStopWindow;
        s.PendingQuick = s.PendingQuick == true || quick;
    }

    /// <summary>根が切断になった。その根の下の保留の停止は切断が原因として数えない。</summary>
    public void RootWentDown(string root)
    {
        foreach (var (key, s) in _states)
        {
            if (string.Equals(PathNormalizer.RootOf(key), PathNormalizer.RootOf(root), StringComparison.OrdinalIgnoreCase))
            {
                s.PendingQuick = null;
            }
        }
    }

    /// <summary>
    /// 根の接続を確かめた。保留の停止を数えに入れ (すぐ止まったものだけ)、古い数えを捨て、このフォルダーを付け直すかを返す。
    /// </summary>
    public ReattachDecision Confirmed(string key, DateTimeOffset now)
    {
        if (!_states.TryGetValue(key, out var s))
        {
            return ReattachDecision.Attach;
        }
        var wasHeld = Live(s, now) >= StrikeLimit;
        if (s.PendingQuick == true)
        {
            s.Strikes.Add(now);
        }
        s.PendingQuick = null;
        var live = Live(s, now);
        if (live == 0)
        {
            _states.Remove(key);
        }
        if (live < StrikeLimit)
        {
            return ReattachDecision.Attach;
        }
        return wasHeld ? ReattachDecision.Hold : ReattachDecision.HoldStarted;
    }

    /// <summary>このフォルダーの停止と数えを消す (タブが見なくなった)。</summary>
    public void Forget(string key) => _states.Remove(key);

    /// <summary>すべて消す (設定を切り替えた)。</summary>
    public void Clear() => _states.Clear();

    private State StateOf(string key)
    {
        if (!_states.TryGetValue(key, out var s))
        {
            s = new State();
            _states[key] = s;
        }
        return s;
    }

    private static int Live(State s, DateTimeOffset now)
    {
        s.Strikes.RemoveAll(t => now - t >= StrikeLifetime);
        return s.Strikes.Count;
    }

    private sealed class State
    {
        /// <summary>保留の停止 (null = 無い、true = すぐ止まった、false = 長く働いたあと)。</summary>
        public bool? PendingQuick { get; set; }

        public List<DateTimeOffset> Strikes { get; } = new();
    }
}
