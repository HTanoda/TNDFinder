using System.Diagnostics;

namespace TndFinder.Core.Logging;

/// <summary>
/// モーダルのダイアログ (確認と知らせ・復元ポイントの窓・取り込みの窓) を開いていた時間の時計 (feedback J12)。
/// ShowDialog は UI スレッドの Dispatcher の処理の中で入れ子のメッセージ ループを回すので、ダイアログを開いていた時間が
/// その処理の時間 (op <c>ui.longop</c>) に丸ごと入ってしまう。ここで開いていた合計を数え、処理の終わりに差し引き
/// (<see cref="LongOpMs"/>)、別の op <c>ui.modal</c> (<see cref="PerfOps.UiModal"/>) として書く。
/// <para>
/// UI スレッドだけで使う (ShowDialog も <c>DispatcherActivity</c> のフックも UI スレッドで動くので、ロックは付けない。
/// 別スレッドから呼ぶ使い方は想定しない)。時刻は <see cref="Stopwatch.GetTimestamp"/> のティック (<see cref="TicksToMs"/> で ms にする)。
/// </para>
/// </summary>
public sealed class ModalClock
{
    /// <summary><c>Dialogs</c> を通る確認と知らせ。</summary>
    public const string KindConfirm = "confirm";

    /// <summary>復元ポイントの窓。</summary>
    public const string KindRestorePoints = "restore-points";

    /// <summary>取り込みの窓。</summary>
    public const string KindImport = "import";

    private int _depth;

    /// <summary>ここまでにモーダルを開いていた時間の合計 (外側の 1 回分だけ。入れ子の内側は足さない)。</summary>
    public long TotalTicks { get; private set; }

    /// <summary>
    /// <paramref name="showModal"/> を呼び、その前後の差を <see cref="TotalTicks"/> に足して <paramref name="record"/> (種類, ms) を呼ぶ。
    /// 入れ子の呼び出し (モーダルの中のモーダル) は外側の 1 回分だけを足し、書くのも外側だけにする (<c>ui.modal</c> の合計が実際の時間と合う)。
    /// <paramref name="showModal"/> が例外を投げても、足して書いてから投げ直す。
    /// </summary>
    public T Run<T>(string kind, Func<T> showModal, Func<long> now, Action<string, double>? record)
    {
        ArgumentNullException.ThrowIfNull(showModal);
        ArgumentNullException.ThrowIfNull(now);
        var outermost = _depth == 0;
        _depth++;
        // 時刻を読むのは外側だけ (内側は数えない)
        var start = outermost ? now() : 0;
        try
        {
            return showModal();
        }
        finally
        {
            _depth--;
            if (outermost)
            {
                var ticks = Math.Max(0, now() - start);
                TotalTicks += ticks;
                record?.Invoke(kind, TicksToMs(ticks));
            }
        }
    }

    /// <summary>Stopwatch のティックを ms にする (<c>DispatcherActivity</c> の時刻と同じ単位)。</summary>
    public static double TicksToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>
    /// <c>ui.longop</c> に書く値としきい値と比べる値 (同じ数): 処理の経過から、その処理の始まりから終わりの間に過ぎたモーダルの時間を引く。
    /// 負にはしない。
    /// </summary>
    public static double LongOpMs(long startTicks, long nowTicks, long modalAtStart, long modalNow) =>
        TicksToMs(Math.Max(0, nowTicks - startTicks - (modalNow - modalAtStart)));
}
