using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using TndFinder.Core.Logging;

namespace TndFinder.App.Services;

/// <summary>
/// UI スレッドの Dispatcher で今どの処理 (DispatcherOperation) が走っているかの印 (feedback-3 H09、A2)。
/// <see cref="Dispatcher.Hooks"/> の OperationStarted / OperationCompleted で、走っている処理の参照と始まりの時刻を
/// <see cref="OperationStack"/> (Core。入れ子・上限・順番どおりでない終わりの決まりは単体テストで固定) に控える。
/// <list type="bullet">
/// <item>UI スレッドの見張り (<see cref="UiThreadWatchdog"/>) が別スレッドから <see cref="Current"/> を読む (参照を 1 つ読むだけ。UI の物には触れない)。</item>
/// <item>1 つの処理が <see cref="UiStall.PerfThresholdMs"/> (200 ms) 以上かかったら、<c>--perf</c> のときだけ op <c>ui.longop</c> を 1 行
/// (key = <c>&lt;優先度&gt;:&lt;呼び先&gt;</c>、ms = かかった時間からモーダルのダイアログを開いていた分を引いた値。J12。引いた分は op <c>ui.modal</c> に別に書く)。名前の文字列を作るのは、この行を書くときと見張りが行を書くときだけ。</item>
/// <item>フックの中の自前のコードは時刻と参照を控えるだけで割り当てない。ただしフックを付けると、WPF が処理 1 つにつき引数のオブジェクト
/// (DispatcherHookEventArgs) を開始と終了で 2 つ割り当てる。負荷は Task 1 の計測で、フックと見張りのあり / なしの group.switch の中央値が
/// 52.9 / 54.0 ms (揺れの中) だった。</item>
/// <item>ハンドラーの中で例外が出ても UI スレッドへは出さない: 1 回だけアプリのログに残し、以後は何もしない (フックを付けたまま素通りする)。</item>
/// </list>
/// 呼び先の名前は公開の API では取れないので、DispatcherOperation の非公開のフィールド <c>_method</c> (Delegate)・<c>_args</c>・<c>_numArgs</c> を反射で読む
/// (.NET 10.0.2 の WindowsBase で名前と型を確かめた)。await の続き (SynchronizationContextAwaitTaskContinuation が引数の Action を呼ぶ) は、
/// 引数の Delegate の Target の型引数にある状態機械 (<c>&lt;FollowAsync&gt;d__55</c>) から元のメソッドを出す。
/// FieldInfo は最初に 1 回だけ用意し、反射の例外はすべて握って <c>?</c> にする。
/// <para>
/// 入力 (マウス・キー) の処理は窓のメッセージの中で走り DispatcherOperation ではないので、その間は <see cref="Current"/> が null (ログは <c>-</c>)。
/// そこは <see cref="UiScope"/> の印で見分ける。控えの外 (32 段より深い入れ子) で親が分からないときは <see cref="OperationStack.Unknown"/> (ログは <c>?:?</c>)。
/// </para>
/// </summary>
public sealed class DispatcherActivity : IDisposable
{
    private const string Module = "UiThread";

    private static readonly FieldInfo? MethodField = Field("_method");
    private static readonly FieldInfo? ArgsField = Field("_args");
    private static readonly FieldInfo? NumArgsField = Field("_numArgs");

    private readonly Dispatcher _dispatcher;
    private readonly PerfLog? _perf;
    private readonly AppLog? _log;
    private readonly OperationStack _stack = new();
    private readonly ModalClock? _modal;
    private bool _attached;
    private bool _broken;

    /// <param name="perf">op <c>ui.longop</c> の書き先 (<c>--perf</c> でなければ null か Enabled=false)。</param>
    /// <param name="log">ハンドラーの中の想定外の例外を 1 回だけ残す先。</param>
    /// <param name="modal">モーダルのダイアログを開いていた時間の時計 (J12)。あれば、処理の時間からその処理の中の分を引く。null なら引かない。</param>
    public DispatcherActivity(Dispatcher dispatcher, PerfLog? perf, AppLog? log = null, ModalClock? modal = null)
    {
        _dispatcher = dispatcher;
        _perf = perf is { Enabled: true } ? perf : null;
        _log = log;
        _modal = modal;
    }

    /// <summary>今走っている処理 (いちばん内側。無ければ null、分からなければ <see cref="OperationStack.Unknown"/>)。どのスレッドから読んでもよい。</summary>
    public object? Current => _stack.Current;

    /// <summary>フックをつなぐ (UI スレッドで呼ぶ)。</summary>
    public void Attach()
    {
        if (_attached)
        {
            return;
        }
        _attached = true;
        _dispatcher.Hooks.OperationStarted += OnStarted;
        _dispatcher.Hooks.OperationCompleted += OnCompleted;
    }

    /// <summary>フックを外し、控えを空にする (UI スレッドで呼ぶ)。</summary>
    public void Dispose()
    {
        if (!_attached)
        {
            return;
        }
        _attached = false;
        _dispatcher.Hooks.OperationStarted -= OnStarted;
        _dispatcher.Hooks.OperationCompleted -= OnCompleted;
        _stack.Clear();
    }

    private void OnStarted(object? sender, DispatcherHookEventArgs e)
    {
        if (_broken)
        {
            return;
        }
        try
        {
            _stack.Push(e.Operation, Stopwatch.GetTimestamp(), _modal?.TotalTicks ?? 0);
        }
        catch (Exception ex)
        {
            Break(ex);
        }
    }

    private void OnCompleted(object? sender, DispatcherHookEventArgs e)
    {
        if (_broken)
        {
            return;
        }
        try
        {
            var op = e.Operation;
            if (_stack.Pop(op) is not { } started || _perf is not { } perf)
            {
                return;
            }
            // しきい値との比べも ui.longop に書く値も、モーダルを開いていた分を引いた同じ数 (J12。ModalClock.LongOpMs の 1 か所)
            var ms = ModalClock.LongOpMs(started.Start, Stopwatch.GetTimestamp(), started.ModalAtStart, _modal?.TotalTicks ?? 0);
            if (ms >= UiStall.PerfThresholdMs)
            {
                perf.Record(PerfOps.UiLongOp, Describe(op), ms);
            }
        }
        catch (Exception ex)
        {
            Break(ex);
        }
    }

    /// <summary>想定外の例外: 以後は何もしない (控えを空にする)。記録は 1 回だけ、書くこと自体も握る。</summary>
    private void Break(Exception ex)
    {
        _broken = true;
        try
        {
            _stack.Clear();
            _log?.Warn(Module, "Dispatcher の処理の印を止めました (" + ex.GetType().Name + ")");
            _log?.Debug(Module, ex);
        }
        catch (Exception)
        {
            // 記録できなくても UI スレッドへは出さない
        }
    }

    /// <summary>
    /// 処理の <c>&lt;優先度&gt;:&lt;呼び先&gt;</c> (null なら <c>-</c>、<see cref="OperationStack.Unknown"/> なら <c>?:?</c>)。
    /// どのスレッドから呼んでもよい (処理のフィールドを読むだけ)。
    /// </summary>
    public static string Describe(object? op) => Describe(KeyOf(op));

    /// <summary>
    /// 処理の鍵 (<see cref="OpKey"/>: 優先度と、呼び先のメソッドか状態機械の型。どちらも型の情報で、処理の実体やそのクロージャ・利用者のデータは握らない)。
    /// 見張りが止まっている間に数えるのはこの鍵 (処理の実体を握り続けない。feedback-3 H09 K1)。どのスレッドから呼んでもよい (処理のフィールドを読むだけ)。
    /// </summary>
    public static OpKey KeyOf(object? op)
    {
        if (op is null)
        {
            return OpKey.None;
        }
        if (op is not DispatcherOperation d)
        {
            return OpKey.Unknown;
        }
        int priority;
        try
        {
            priority = (int)d.Priority;
        }
        catch (Exception)
        {
            priority = OpKey.UnknownPriority;
        }
        return new OpKey(priority, Target(d));
    }

    /// <summary>鍵の <c>&lt;優先度&gt;:&lt;呼び先&gt;</c> (<see cref="OpKey.None"/> なら <c>-</c>、<see cref="OpKey.Unknown"/> なら <c>?:?</c>)。名前の文字列はここで作る。</summary>
    public static string Describe(OpKey key)
    {
        if (key == OpKey.None)
        {
            return "-";
        }
        if (key == OpKey.Unknown)
        {
            return "?:?";
        }
        var priority = key.Priority == OpKey.UnknownPriority || !Enum.IsDefined(typeof(DispatcherPriority), key.Priority)
            ? "?" : ((DispatcherPriority)key.Priority).ToString();
        string target;
        try
        {
            target = key.Member switch
            {
                Type sm => DispatcherNames.Describe(OwnerName(sm.DeclaringType), sm.Name),
                MethodInfo m => DispatcherNames.Describe(OwnerName(m.DeclaringType), m.Name),
                _ => "?",
            };
        }
        catch (Exception)
        {
            target = "?";
        }
        return priority + ":" + target;
    }

    /// <summary>呼び先: async の続きなら状態機械の型、ほかはメソッド (反射。取れなければ null)。</summary>
    private static MemberInfo? Target(DispatcherOperation op)
    {
        try
        {
            if (MethodField?.GetValue(op) is not Delegate method)
            {
                return null;
            }
            // await の続きなど、引数 1 つの Delegate を呼ぶだけの処理は、その引数の方が呼び先
            if (NumArgsField?.GetValue(op) is 1 && ArgsField?.GetValue(op) is Delegate inner)
            {
                method = inner;
            }
            return (MemberInfo?)StateMachineOf(method.Target) ?? method.Method;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>async の続き (Target が AsyncStateMachineBox&lt;…, 状態機械&gt;) なら、その状態機械の型。</summary>
    private static Type? StateMachineOf(object? target)
    {
        var t = target?.GetType();
        if (t is not { IsGenericType: true })
        {
            return null;
        }
        foreach (var arg in t.GetGenericArguments())
        {
            if (typeof(IAsyncStateMachine).IsAssignableFrom(arg) && DispatcherNames.IsCompilerGenerated(arg.Name))
            {
                return arg;
            }
        }
        return null;
    }

    /// <summary>コンパイラーが作った入れ子の型 (<c>&lt;&gt;c</c>、<c>&lt;&gt;c__DisplayClass</c>) を外へたどった型の名前。</summary>
    private static string? OwnerName(Type? type)
    {
        var t = type;
        while (t is not null && DispatcherNames.IsCompilerGenerated(t.Name) && t.DeclaringType is not null)
        {
            t = t.DeclaringType;
        }
        return t?.Name;
    }

    /// <summary>
    /// 処理の鍵。<see cref="Priority"/> は DispatcherPriority の値、<see cref="Member"/> は呼び先のメソッド (MethodInfo) か状態機械の型 (Type)。
    /// 型の情報だけなので、処理が終わっても何も生かし続けない。
    /// </summary>
    public readonly record struct OpKey(int Priority, MemberInfo? Member)
    {
        public const int UnknownPriority = -1;

        /// <summary>処理の外 (窓のメッセージ・入力の処理)。</summary>
        public static readonly OpKey None = new(-2, null);

        /// <summary>控えの外の処理 (どの処理か分からない)。</summary>
        public static readonly OpKey Unknown = new(-3, null);
    }

    private static FieldInfo? Field(string name)
    {
        try
        {
            return typeof(DispatcherOperation).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
