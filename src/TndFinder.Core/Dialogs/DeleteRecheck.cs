namespace TndFinder.Core.Dialogs;

/// <summary>
/// Delete を押した時点で、一覧の行が見せていた姿 (種類・大きさ・更新日時 = 親フォルダーの索引の値。Task 5 F1)。
/// フォルダーは <see cref="OpenedModified"/> に、押した時点でフォルダーを開いて読んだ更新日時も持つ (修正 T1b: 見直しでは索引の値は行の値と、
/// 開いた値は押した時点の開いた値と比べる。2 つの読み方どうしは比べない)。
/// </summary>
public readonly record struct DeleteSeen(bool IsDirectory, long Size, DateTimeOffset Modified, DateTimeOffset? OpenedModified = null);

/// <summary>確認のあとに見直した結果の種類。</summary>
public enum DeleteNowKind
{
    /// <summary>在った (種類・大きさ・更新日時を読めた)。</summary>
    Present,

    /// <summary>「無い」と言われた (見に行けて、無かった)。</summary>
    Missing,

    /// <summary>見に行けなかった (切断・権限)。無いとは限らない。</summary>
    Unreachable,

    /// <summary>見直し全体の時間の上限までに読めなかった (数が多い・遅い。T1 (c))。無いとは限らない。</summary>
    TimedOut,
}

/// <summary>
/// 確認のあとに見直した 1 項目の今の姿。<see cref="Modified"/> は一覧と同じ読み方 (親フォルダーの索引) の値。
/// <see cref="OpenedModified"/> はフォルダーだけ、フォルダーそのものを開いて読んだ値 (中に物が足された直後は、索引の値より先に新しくなる。T1 (b))。
/// </summary>
public readonly record struct DeleteNow(DeleteNowKind Kind, bool IsDirectory, long Size, DateTimeOffset Modified, DateTimeOffset? OpenedModified = null)
{
    public static DeleteNow Missing => new(DeleteNowKind.Missing, false, 0, default);

    public static DeleteNow Unreachable => new(DeleteNowKind.Unreachable, false, 0, default);

    public static DeleteNow TimedOut => new(DeleteNowKind.TimedOut, false, 0, default);

    public static DeleteNow Present(bool isDirectory, long size, DateTimeOffset modified, DateTimeOffset? openedModified = null) =>
        new(DeleteNowKind.Present, isDirectory, size, modified, openedModified);
}

/// <summary>見直しの結論。</summary>
public enum DeleteRecheckOutcome
{
    /// <summary>削除を出す (<see cref="DeleteRecheckDecision.Keep"/> の項目だけ。無くなっていた項目は外してある)。</summary>
    Proceed,

    /// <summary>全部無くなっていた。何もしない。</summary>
    NothingLeft,

    /// <summary>1 つでも種類・大きさ・更新日時が控えと違う。削除を出さない。</summary>
    AbortChanged,

    /// <summary>1 つでも見に行けなかった。削除を出さない。</summary>
    AbortUnreachable,

    /// <summary>時間の上限までに読めなかった項目がある (見に行けなかった項目は無い)。削除を出さない。</summary>
    AbortTimedOut,
}

/// <summary>見直しの結論と、残す項目の位置 (元の並びの添字)・無くなっていた数・変わっていた数。</summary>
public sealed record DeleteRecheckDecision(DeleteRecheckOutcome Outcome, IReadOnlyList<int> Keep, int Gone, int Changed)
{
    /// <summary>
    /// 利用者に知らせる 1 文 (知らせることが無ければ null)。確かめた範囲だけを言う。控えは「押した時点の一覧の行」で、行そのものが古いことがあるので、
    /// 「確認のあとに変わった」とは言わない (T1 の 4)。
    /// </summary>
    public string? Notice => Outcome switch
    {
        DeleteRecheckOutcome.AbortChanged =>
            $"一覧に表示されていた内容から {Changed} 個の項目が変わっていたため、削除をやめました。一覧を読み直します。確かめて、もう一度やり直してください",
        DeleteRecheckOutcome.AbortUnreachable => "対象を確認できなかったため、削除をやめました",
        DeleteRecheckOutcome.AbortTimedOut => "対象を時間内に確認できなかったため、削除をやめました",
        _ when Gone > 0 => $"{Gone} 個はすでにありませんでした",
        _ => null,
    };
}

/// <summary>
/// 削除を出す直前の見直し (Task 5 F1、修正 T1)。確認ダイアログを開いている間・シェルの作業用スレッドの列で待つ間にほかの人が対象を入れ替えても、
/// 確認した物ではない物を消さない。見直しは作業用スレッドの上で、前の仕事が終わったあと・削除を出す直前に行う (<c>ShellFileOps.DeleteCheckedAsync</c>)。
/// 比べるのは種類・大きさ (ファイルだけ)・更新日時 (UTC の刻みで完全一致)。フォルダーは、親の索引の値を行の値と、フォルダーを開いて読んだ値を
/// 押した時点に開いて読んだ値と比べ (同じ読み方どうしだけ。修正 T1b)、どちらかが違えばやめる (中に物が足された・消されたフォルダーを消さない)。
/// 孫以下 (中のフォルダーの中) の変化は検出しない。
/// <para>
/// 順番: 見に行けなかった項目が 1 つでもあれば <see cref="DeleteRecheckOutcome.AbortUnreachable"/> (無いと決めつけない) →
/// 時間内に読めなかった項目があれば <see cref="DeleteRecheckOutcome.AbortTimedOut"/> →
/// 変わっていた項目が 1 つでもあれば <see cref="DeleteRecheckOutcome.AbortChanged"/> → 全部無ければ <see cref="DeleteRecheckOutcome.NothingLeft"/> →
/// それ以外は無くなっていた項目だけを外して <see cref="DeleteRecheckOutcome.Proceed"/>。
/// </para>
/// </summary>
public static class DeleteRecheck
{
    /// <summary>同時に見に行く数の上限 (共有に一度に問い合わせを出しすぎない)。</summary>
    public const int MaxParallel = 8;

    /// <summary>見直し全体の待ちの上限。過ぎたら残りの読み取りを止め、「時間内に確認できなかった」として削除をやめる (安全な側)。</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);

    public static DeleteRecheckDecision Decide(IReadOnlyList<DeleteSeen> seen, IReadOnlyList<DeleteNow> now)
    {
        ArgumentNullException.ThrowIfNull(seen);
        ArgumentNullException.ThrowIfNull(now);
        if (seen.Count != now.Count)
        {
            throw new ArgumentException("見直しの結果の数が対象の数と違います", nameof(now));
        }
        var keep = new List<int>(seen.Count);
        int gone = 0, changed = 0, unreachable = 0, timedOut = 0;
        for (var i = 0; i < seen.Count; i++)
        {
            var s = seen[i];
            var n = now[i];
            switch (n.Kind)
            {
                case DeleteNowKind.Missing:
                    gone++;
                    break;
                case DeleteNowKind.Present when IsSame(s, n):
                    keep.Add(i);
                    break;
                case DeleteNowKind.Present:
                    changed++;
                    break;
                case DeleteNowKind.TimedOut:
                    timedOut++;
                    break;
                default:
                    unreachable++;
                    break;
            }
        }
        if (unreachable > 0)
        {
            return new DeleteRecheckDecision(DeleteRecheckOutcome.AbortUnreachable, Array.Empty<int>(), gone, changed);
        }
        if (timedOut > 0)
        {
            return new DeleteRecheckDecision(DeleteRecheckOutcome.AbortTimedOut, Array.Empty<int>(), gone, changed);
        }
        if (changed > 0)
        {
            return new DeleteRecheckDecision(DeleteRecheckOutcome.AbortChanged, Array.Empty<int>(), gone, changed);
        }
        return keep.Count == 0
            ? new DeleteRecheckDecision(DeleteRecheckOutcome.NothingLeft, Array.Empty<int>(), gone, 0)
            : new DeleteRecheckDecision(DeleteRecheckOutcome.Proceed, keep, gone, 0);
    }

    private static bool IsSame(DeleteSeen seen, DeleteNow now) =>
        seen.IsDirectory == now.IsDirectory
        && (seen.IsDirectory || seen.Size == now.Size)
        && seen.Modified.UtcTicks == now.Modified.UtcTicks
        // フォルダー: 開いた値は、押した時点の開いた値とだけ比べる (修正 T1b。索引の値とは比べない: 共有ではずっと食い違うことがある)。
        // 両方そろっていなければ「変わった」(修正 T10: 押した時点に無かったフォルダーが戻ってきた場合など。比べられない物は消さない)
        && (!seen.IsDirectory || (seen.OpenedModified is { } before && now.OpenedModified is { } opened && opened.UtcTicks == before.UtcTicks));
}
