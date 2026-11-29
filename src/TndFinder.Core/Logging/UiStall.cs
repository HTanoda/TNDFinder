using System.Diagnostics;
using System.Globalization;

namespace TndFinder.Core.Logging;

/// <summary>
/// メモリの様子 (feedback-3 H09)。<see cref="Take"/> で今の値を取る (どのスレッドからでもよい。UI の物には触れない)。
/// <list type="bullet">
/// <item><see cref="PrivateMb"/>: プロセスのプライベート バイト (MB = 1,048,576 バイト。取れなければ -1)。</item>
/// <item><see cref="HeapMb"/>: マネージドのヒープ (GC.GetTotalMemory(false)、MB)。</item>
/// <item><see cref="Gen2"/>: 起動からの gen2 の GC の回数。</item>
/// <item><see cref="LoadPercent"/>: 物理メモリの使用率 (Windows の値。呼び出し側が渡す。取れなければ null)。</item>
/// </list>
/// <see cref="Take"/> の中の <c>Process.PrivateMemorySize64</c> は重い呼び出しなので、UI スレッドからは呼ばない。
/// </summary>
public readonly record struct MemorySample(long PrivateMb, long HeapMb, int Gen2, int? LoadPercent)
{
    /// <param name="loadPercent">物理メモリの使用率 (App が Shell の <c>SystemMemory.LoadPercent</c> で取る。取れなければ null)。</param>
    public static MemorySample Take(int? loadPercent)
    {
        long priv;
        try
        {
            using var p = Process.GetCurrentProcess();
            priv = p.PrivateMemorySize64;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            priv = -1;
        }
        return new MemorySample(priv < 0 ? -1 : priv / (1024 * 1024), GC.GetTotalMemory(false) / (1024 * 1024), GC.CollectionCount(2), loadPercent);
    }

    /// <summary>計測ログの op <c>mem</c> の key: <c>priv=&lt;MB&gt;|heap=&lt;MB&gt;|g2=&lt;回数&gt;|load=&lt;%&gt;</c> (分からない値は <c>?</c>)。</summary>
    public string PerfKey => string.Create(CultureInfo.InvariantCulture,
        $"priv={UiStall.Num(PrivateMb)}|heap={UiStall.Num(HeapMb)}|g2={Gen2}|load={UiStall.Num(LoadPercent)}");
}

/// <summary>ある時点の GC の合計 (起動からの停止時間の合計 ms と gen2 の回数)。</summary>
public readonly record struct GcTotals(double PauseMs, int Gen2);

/// <summary>止まっていた回をどのログに書くか。</summary>
[Flags]
public enum StallTargets
{
    None = 0,

    /// <summary>アプリのログ (app-*.log、WARN)。</summary>
    AppLog = 1,

    /// <summary>計測ログ (perf-*.csv、op <c>ui.stall</c>。<c>--perf</c> のときだけ)。</summary>
    PerfLog = 2,
}

/// <summary>
/// 止まっている回 1 つ (終わった回、またはまだ止まっている途中) の数 (<see cref="StallTracker"/> が作る)。どの区間の値かは名前で分かる:
/// <list type="bullet">
/// <item>回の全体 (回の始まり = 最初の遅い往復を投げた時 から、最後の遅い往復が UI スレッドで走った時 (途中の行なら今) まで): <see cref="DurMs"/>・<see cref="GcPauseMs"/>・<see cref="Gen2"/>。</item>
/// <item>遅い往復: 回数 <see cref="Count"/>、合計 <see cref="SumMs"/>、最長 <see cref="MaxMs"/> (途中の行は、戻っていない往復のここまでを含む)。</item>
/// </list>
/// </summary>
public readonly record struct StallReport(long MaxMs, long DurMs, int Count, long SumMs, double GcPauseMs, int Gen2, bool Still, StallTargets Targets);

/// <summary>往復 1 つの結果: その往復が遅かったか (回に数えたか) と、この往復で終わった回 (無ければ null)。</summary>
public readonly record struct StallProbeOutcome(bool Slow, StallReport? Ended);

/// <summary>書く 1 行の中身: 回の数と、その間にいちばん長く見えていた印 (<see cref="Scope"/>) と処理 (<see cref="Op"/>)、書くときのメモリの様子。</summary>
public readonly record struct StallInfo(StallReport Report, string Scope, string Op, MemorySample Memory);

/// <summary>
/// 「止まっている回」を往復の結果から組み立てる (feedback-3 H09。純粋な状態機械。時刻は単調な ms で呼び出し側が渡す。見張りのスレッドだけが使う)。
/// <para>
/// 決まり: 往復 (投げた時から、UI スレッドで空の処理が走った時まで) が <see cref="SlowFromMs"/> (200 ms。設定オン / Debug なら 51 ms) 以上なら「遅い往復」で、
/// 回を始める・続ける。回は、遅くない往復が <see cref="FastToEnd"/> (2) 回続けてあったときに終わる (1 回だけの速い往復では切らない: 優先度 Input の往復は
/// 処理と処理の間に割り込めるので、長い処理が並ぶ間にも速い往復がときどき通る)。
/// 戻らない往復を待っている間 (<see cref="OnWaiting"/>) も、待ちが <see cref="SlowFromMs"/> を超えたら、その往復を投げた時を始まりとして回を始める。
/// </para>
/// <para>
/// 書く先 (<see cref="UiStall.Targets"/>): アプリのログは最長が 1000 ms 以上 か 遅い往復の合計が 1000 ms 以上 (設定オンなら最長が 50 ms 超)、
/// 計測ログは <c>--perf</c> で最長が 200 ms 以上。「まだ止まっている」の行は、回の始まりから 2・10・30・60 秒、その後 60 秒ごと (回ごとに上限 10 行) に、
/// 両方の先 (計測ログは <c>--perf</c> のとき) へ。
/// </para>
/// </summary>
public sealed class StallTracker
{
    /// <summary>回が終わる、続けての速い往復の回数。</summary>
    public const int FastToEnd = 2;

    private readonly bool _verbose;
    private readonly bool _perf;

    private bool _in;
    private long _start;
    private long _lastSlowRan;
    private int _count;
    private long _sum;
    private long _max;
    private int _fast;
    private int _still;
    private GcTotals _gcStart;
    private GcTotals _gcLastSlow;

    public StallTracker(bool verbose, bool perfEnabled)
    {
        _verbose = verbose;
        _perf = perfEnabled;
        SlowFromMs = verbose ? UiStall.VerboseThresholdMs + 1 : UiStall.PerfThresholdMs;
    }

    /// <summary>遅い往復とみなす下限 (この値以上)。</summary>
    public long SlowFromMs { get; }

    /// <summary>回の途中か。</summary>
    public bool InEpisode => _in;

    /// <summary>往復が戻った (UI スレッドで <paramref name="ranMs"/> に走った)。<paramref name="atPost"/> は投げた時、<paramref name="atRan"/> は戻った時の GC の合計。</summary>
    public StallProbeOutcome OnProbe(long postedMs, long ranMs, GcTotals atPost, GcTotals atRan)
    {
        var rt = Math.Max(0, ranMs - postedMs);
        if (rt >= SlowFromMs)
        {
            Begin(postedMs, atPost);
            _count++;
            _sum += rt;
            _max = Math.Max(_max, rt);
            _lastSlowRan = ranMs;
            _gcLastSlow = atRan;
            _fast = 0;
            return new StallProbeOutcome(true, null);
        }
        if (!_in || ++_fast < FastToEnd)
        {
            return new StallProbeOutcome(false, null);
        }
        var ended = Report(_max, _lastSlowRan - _start, _count, _sum, _gcLastSlow, still: false);
        _in = false;
        return new StallProbeOutcome(false, ended);
    }

    /// <summary>
    /// 投げた往復がまだ戻らない (今 <paramref name="nowMs"/>)。待ちが下限を超えたら回を始め、回の始まりから数えて「まだ止まっている」の行の時刻に来ていれば、その行を返す。
    /// </summary>
    public StallReport? OnWaiting(long postedMs, long nowMs, GcTotals atPost, GcTotals now)
    {
        var waited = Math.Max(0, nowMs - postedMs);
        if (waited < SlowFromMs)
        {
            return null;
        }
        Begin(postedMs, atPost);
        var dur = nowMs - _start;
        if (UiStall.StillBlockedAt(_still) is not { } due || dur < due.TotalMilliseconds)
        {
            return null;
        }
        _still++;
        return Report(Math.Max(_max, waited), dur, _count + 1, _sum + waited, now, still: true);
    }

    /// <summary>
    /// 進行中の回を捨てる (行は書かない。feedback-3 H09 K6: 往復の途中でスリープしたと分かったとき。回の途中の値にスリープの時間が混ざるため)。
    /// 次の遅い往復から新しい回が始まる (「まだ止まっている」の行の予定も初めから)。
    /// </summary>
    public void Discard()
    {
        _in = false;
        _fast = 0;
        _still = 0;
    }

    private void Begin(long postedMs, GcTotals atPost)
    {
        if (_in)
        {
            return;
        }
        _in = true;
        _start = postedMs;
        _lastSlowRan = postedMs;
        _count = 0;
        _sum = 0;
        _max = 0;
        _fast = 0;
        _still = 0;
        _gcStart = atPost;
        _gcLastSlow = atPost;
    }

    private StallReport Report(long max, long dur, int count, long sum, GcTotals end, bool still)
    {
        var targets = still
            ? StallTargets.AppLog | (_perf ? StallTargets.PerfLog : StallTargets.None)
            : UiStall.Targets(max, sum, _verbose, _perf);
        return new StallReport(max, dur, count, sum, Math.Max(0, end.PauseMs - _gcStart.PauseMs), Math.Max(0, end.Gen2 - _gcStart.Gen2), still, targets);
    }
}

/// <summary>
/// UI スレッドの見張りが書く行の中身と、書く先の判定 (feedback-3 H09。純粋な関数。見張りそのものは App の <c>UiThreadWatchdog</c>)。
/// 行にはパス・フォルダー名・タブ名を入れない (印は固定の名前、呼び先は型名.メソッド名、ほかは数だけ)。MB は 1,048,576 バイト。
/// </summary>
public static class UiStall
{
    public const long AppThresholdMs = 1000;
    public const long PerfThresholdMs = 200;
    public const long VerboseThresholdMs = 50;

    /// <summary>「まだ止まっている」の行の上限 (1 回につき)。</summary>
    public const int StillBlockedLimit = 10;

    /// <summary>
    /// 終わった回をどのログに書くか: アプリのログは <paramref name="maxMs"/> か <paramref name="sumMs"/> が 1000 ms 以上 (設定オンなら最長が 50 ms 超でも)、
    /// 計測ログは <c>--perf</c> で最長が 200 ms 以上。
    /// </summary>
    public static StallTargets Targets(long maxMs, long sumMs, bool verbose, bool perfEnabled)
    {
        var t = StallTargets.None;
        if (maxMs >= AppThresholdMs || sumMs >= AppThresholdMs || (verbose && maxMs > VerboseThresholdMs))
        {
            t |= StallTargets.AppLog;
        }
        if (perfEnabled && maxMs >= PerfThresholdMs)
        {
            t |= StallTargets.PerfLog;
        }
        return t;
    }

    /// <summary>
    /// <paramref name="index"/> 番目 (0 始まり) の「まだ止まっている」の行を書く、回の始まりからの時間。2・10・30・60 秒、その後は 60 秒ごと。
    /// 上限 (<see cref="StillBlockedLimit"/> 行) を超えたら null。
    /// </summary>
    public static TimeSpan? StillBlockedAt(int index)
    {
        if (index < 0 || index >= StillBlockedLimit)
        {
            return null;
        }
        return index switch
        {
            0 => TimeSpan.FromSeconds(2),
            1 => TimeSpan.FromSeconds(10),
            2 => TimeSpan.FromSeconds(30),
            _ => TimeSpan.FromSeconds(60 * (index - 2)),
        };
    }

    /// <summary>
    /// 計測ログ (op <c>ui.stall</c>) の key: <c>scope=…|op=…|dur=…|n=…|sum=…|max=…|gc=…|g2=…|load=…|priv=…|heap=…</c>。
    /// まだ止まっている途中の行は末尾に <c>|still</c>。ms の欄は <see cref="PerfMs"/>。
    /// </summary>
    public static string PerfKey(in StallInfo s)
    {
        var r = s.Report;
        return string.Create(CultureInfo.InvariantCulture,
            $"scope={s.Scope}|op={s.Op}|dur={r.DurMs}|n={r.Count}|sum={r.SumMs}|max={r.MaxMs}|gc={r.GcPauseMs:0}|g2={r.Gen2}|load={Num(s.Memory.LoadPercent)}|priv={Num(s.Memory.PrivateMb)}|heap={Num(s.Memory.HeapMb)}{(r.Still ? "|still" : "")}");
    }

    /// <summary>計測ログの ms の欄: 終わった回は最長の往復、まだ止まっている途中の行は回の始まりからの時間。</summary>
    public static double PerfMs(in StallInfo s) => s.Report.Still ? s.Report.DurMs : s.Report.MaxMs;

    /// <summary>
    /// アプリのログ (WARN、module <c>UiThread</c>) の本文。終わった回: <c>blocked &lt;最長&gt; ms (dur=… ms n=… sum=… ms scope=… op=… gc=… ms g2=… load=…% priv=… MB heap=… MB)</c>。
    /// まだ止まっている途中: <c>blocked &lt;回の始まりから&gt; ms so far (still blocked) (max=… ms n=… sum=… ms …)</c>。
    /// </summary>
    public static string AppMessage(in StallInfo s)
    {
        var r = s.Report;
        var tail = string.Create(CultureInfo.InvariantCulture,
            $"n={r.Count} sum={r.SumMs} ms scope={s.Scope} op={s.Op} gc={r.GcPauseMs:0} ms g2={r.Gen2} load={Num(s.Memory.LoadPercent)}% priv={Num(s.Memory.PrivateMb)} MB heap={Num(s.Memory.HeapMb)} MB)");
        return r.Still
            ? string.Create(CultureInfo.InvariantCulture, $"blocked {r.DurMs} ms so far (still blocked) (max={r.MaxMs} ms {tail}")
            : string.Create(CultureInfo.InvariantCulture, $"blocked {r.MaxMs} ms (dur={r.DurMs} ms {tail}");
    }

    /// <summary>
    /// 上位の鍵を長かった順に <c>a&gt;b&gt;c</c> と並べる (まだほかにあれば末尾に <c>&gt;...</c>、何も無ければ <c>-</c>)。
    /// <paramref name="otherCount"/> (<see cref="SampleTally{TKey}.OtherCount"/>: 持てる鍵の数を超えて「ほか」にまとめた数) が 1 以上なら <c>&gt;...(+N)</c>。
    /// 上位は、先に見えた <see cref="SampleTally{TKey}.DefaultCapacity"/> (16) 種類の中の順 (あとから来た処理がどれだけ長くても上位には出ず、N に入る: K7)。
    /// </summary>
    public static string Ranked(IReadOnlyList<string> keys, bool more, long otherCount = 0)
    {
        if (keys.Count == 0)
        {
            return otherCount > 0 ? string.Create(CultureInfo.InvariantCulture, $"...(+{otherCount})") : "-";
        }
        var s = string.Join(">", keys);
        if (otherCount > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{s}>...(+{otherCount})");
        }
        return more ? s + ">..." : s;
    }

    /// <summary>
    /// 進むだけの時計 (Stopwatch) の 2 つの値の差を ms にする。差を取ってから換算する (値に 1000 を掛けてから割ると、長く動かした PC であふれて時間が逆に飛びうる)。
    /// 負の差は 0。
    /// </summary>
    public static long ElapsedMs(long fromTicks, long toTicks, long frequency)
    {
        var d = toTicks - fromTicks;
        return d <= 0 || frequency <= 0 ? 0 : (long)(d * (1000.0 / frequency));
    }

    /// <summary>スリープとみなす、2 つの時計の経過の差 (この値以上)。</summary>
    public const long SleepGapMs = 2000;

    /// <summary>
    /// 往復の途中で PC がスリープ・休止したか (feedback-3 H09 K6): Stopwatch の経過 <paramref name="stopwatchMs"/> と、スリープ中は進まない時計
    /// (<c>QueryUnbiasedInterruptTime</c>) の経過 <paramref name="unbiasedMs"/> の差が <see cref="SleepGapMs"/> 以上なら true (その往復は捨てる)。
    /// Windows の Stopwatch (QueryPerformanceCounter) も壁の時計もスリープ中に進むので、その 2 つを比べても見分けられない。
    /// 壁の時計とは比べない (時計の合わせ直しで本物の停止を捨てないため)。進まない時計が取れなければ (null) 見分けられないので false。
    /// </summary>
    public static bool SleptDuring(long stopwatchMs, long? unbiasedMs) =>
        unbiasedMs is { } u && stopwatchMs - u >= SleepGapMs;

    /// <summary>
    /// スリープ中は進まない時計 (100 ns 単位) の 2 つの値の差を ms にする。どちらかが取れなかった (null)、または戻った値なら null (分からない)。
    /// </summary>
    public static long? UnbiasedElapsedMs(ulong? from100ns, ulong? to100ns)
    {
        if (from100ns is not { } from || to100ns is not { } to || to < from)
        {
            return null;
        }
        return (long)((to - from) / 10_000);
    }

    internal static string Num(long v) => v < 0 ? "?" : v.ToString(CultureInfo.InvariantCulture);

    internal static string Num(int? v) => v is { } n ? n.ToString(CultureInfo.InvariantCulture) : "?";
}

/// <summary>
/// 止まっている間に読んだ値の数え上げ (feedback-3 H09)。鍵は小さな値 (印の名前、処理の名前の元になる鍵。処理の実体は持たない)。
/// 持つ鍵は <see cref="DefaultCapacity"/> (16) 個まで。それを超えた新しい鍵は「ほか」(<see cref="OtherCount"/>) に数えだけを足す
/// (300〜900 ms の別々の処理が 1 日続いても、持つ数と探す時間は増えない)。<see cref="TopKeys"/> は多く見た順 (= 長く見えていた順。同じ数なら先に見た順)。
/// 並べるのは持っている鍵 (先に見えた 16 種類) の中だけ: あとから来た鍵がどれだけ多くても上位には出ない (その数は <see cref="OtherCount"/>。行では <c>&gt;...(+N)</c>: K7)。
/// 見張りのスレッドだけが使う (スレッドセーフではない)。
/// </summary>
public sealed class SampleTally<TKey> where TKey : notnull
{
    public const int DefaultCapacity = 16;

    private readonly int _capacity;
    private readonly List<(TKey Key, long Count)> _items;

    public SampleTally(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
        _items = new List<(TKey, long)>(_capacity);
    }

    public bool HasAny => _items.Count > 0 || OtherCount > 0;

    /// <summary>持っている鍵の数 (上限まで)。</summary>
    public int Count => _items.Count;

    /// <summary>上限を超えて「ほか」にまとめた数。</summary>
    public long OtherCount { get; private set; }

    /// <summary>足した数の合計 (「ほか」を含む)。</summary>
    public long Total { get; private set; }

    /// <summary>多く見た順の上位 <paramref name="n"/> 個の鍵。</summary>
    public IReadOnlyList<TKey> TopKeys(int n)
    {
        var order = new List<(TKey Key, long Count, int Index)>(_items.Count);
        for (var i = 0; i < _items.Count; i++)
        {
            order.Add((_items[i].Key, _items[i].Count, i));
        }
        order.Sort((a, b) => a.Count != b.Count ? b.Count.CompareTo(a.Count) : a.Index.CompareTo(b.Index));
        return order.Take(Math.Max(0, n)).Select(o => o.Key).ToList();
    }

    /// <summary>上位 <paramref name="n"/> 個のほかにも値があるか (持っている鍵か「ほか」)。</summary>
    public bool HasMoreThan(int n) => _items.Count > n || OtherCount > 0;

    public void Add(TKey key, long count = 1)
    {
        Total += count;
        for (var i = 0; i < _items.Count; i++)
        {
            if (EqualityComparer<TKey>.Default.Equals(_items[i].Key, key))
            {
                _items[i] = (key, _items[i].Count + count);
                return;
            }
        }
        if (_items.Count < _capacity)
        {
            _items.Add((key, count));
        }
        else
        {
            OtherCount += count;
        }
    }

    public void AddAll(SampleTally<TKey> other)
    {
        foreach (var (key, count) in other._items)
        {
            Add(key, count);
        }
        OtherCount += other.OtherCount;
        Total += other.OtherCount;
    }

    public void Clear()
    {
        _items.Clear();
        OtherCount = 0;
        Total = 0;
    }
}

/// <summary>UI スレッドで空の処理が走った時に控えた値: 時刻 (Stopwatch の値) と GC の合計。1 つの物で渡す (時刻と値がちぎれない)。</summary>
public sealed record ProbeStamp(long Ticks, GcTotals Gc);

/// <summary>
/// 往復 1 つの「走った印」の置き場 (feedback-3 H09 K2・K3)。UI スレッドの空の処理が <see cref="Mark"/> し、見張りのスレッドが <see cref="Read"/> する
/// (参照 1 つを Volatile で入れ替えるだけ)。<see cref="Reset"/> は往復を投げる前に見張りが呼ぶ。
/// </summary>
public sealed class ProbeSlot
{
    private ProbeStamp? _stamp;

    public void Mark(long ticks, GcTotals gc) => Volatile.Write(ref _stamp, new ProbeStamp(ticks, gc));

    /// <summary>走った印 (まだ走っていなければ null)。</summary>
    public ProbeStamp? Read() => Volatile.Read(ref _stamp);

    public void Reset() => Volatile.Write(ref _stamp, null);
}
