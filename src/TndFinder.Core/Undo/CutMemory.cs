namespace TndFinder.Core.Undo;

/// <summary>
/// 一部だけ移った切り取りの覚え (設計書 8.2「一部だけ移った切り取りを、もう一度貼り付けるとき」)。自前の移動が終わって、全部が移ったと言えなかったときに、
/// その時のクリップボードの更新番号 <paramref name="Sequence"/>、元のパスの並び <paramref name="Sources"/>、その 1 つずつの、始める前に読んだ物の番号
/// <paramref name="SourceIds"/> (同じ順・同じ数) を覚える。アプリに 1 つ (クリップボードは 1 つ)。
/// </summary>
public sealed record CutMemory(uint Sequence, IReadOnlyList<string> Sources, IReadOnlyList<ItemId> SourceIds);

/// <summary>切り取りの覚えの確かめの結論。</summary>
public enum CutMemoryVerdict
{
    /// <summary>覚えが無い。今までどおり進める。</summary>
    NoMemory,

    /// <summary>今の更新番号が覚えた番号と違う (覚えは、もう当たらない)。持ち主は覚えを消して、今までどおり進める。</summary>
    Expired,

    /// <summary>覚えに当たったが、切り取った場所に別の物は無い (無い物と、番号が同じ物だけ)。今までどおり進める。</summary>
    Pass,

    /// <summary>
    /// 切り取った場所のどれかに、番号の違う物が在る、または読めなかった物が在る。貼り付けを取りやめて知らせる
    /// (自前の道にも、シェルの verb にも回さない)。
    /// </summary>
    Stop,
}

/// <summary>切り取りの覚えの確かめ (純粋な関数。ファイルにもクリップボードにも触れない)。</summary>
public static class CutMemoryCheck
{
    /// <summary>止めたときの知らせ (窓で出す。どの入口でも同じ文)。</summary>
    public const string StopNotice = "前の貼り付けのあと、切り取った場所に別の物ができています。切り取りをやり直してください";

    /// <summary>
    /// <paramref name="memory"/> が無い → <see cref="CutMemoryVerdict.NoMemory"/>。<paramref name="currentSequence"/> が null (今の更新番号を読めなかった) → Stop。
    /// 番号が違う → Expired。同じとき、<paramref name="now"/> (覚えた元のパスを今読んだ物。同じ順・同じ数) を 1 つずつ見る:
    /// <c>Missing</c> (移り終わった物) と、<c>Present</c> で番号が覚えた番号と同じ物 (移らなかった物) は通す。
    /// <c>Present</c> で番号が違う・番号なし → Stop。<c>PathMissing</c>・<c>Unreachable</c>・<c>TimedOut</c> (見に行けない・時間切れ。途中のフォルダーが無いも、
    /// 共有が切れたときと見分けられないので、読めなかった側) → Stop。<paramref name="now"/> が null・数が違う → Stop。
    /// 覚えの並びの数が食い違う (<see cref="CutMemory.Sources"/> と <see cref="CutMemory.SourceIds"/>) → Stop。
    /// </summary>
    public static CutMemoryVerdict Decide(CutMemory? memory, uint? currentSequence, IReadOnlyList<UndoRead>? now)
    {
        if (memory is null)
            return CutMemoryVerdict.NoMemory;
        // 更新番号の 0 は「読めなかった」(null と同じ。どの呼び方でも Stop。Codex 4 U3)
        if (currentSequence is not { } sequence || sequence == 0)
            return CutMemoryVerdict.Stop;
        if (sequence != memory.Sequence)
            return CutMemoryVerdict.Expired;
        // 元のパスが 0 個の覚えは、何も見ずに通さない (Codex 3a Q12)
        if (memory.Sources is null || memory.SourceIds is null || memory.Sources.Count == 0 || memory.Sources.Count != memory.SourceIds.Count)
            return CutMemoryVerdict.Stop;
        if (now is null || now.Count != memory.Sources.Count)
            return CutMemoryVerdict.Stop;
        for (var i = 0; i < now.Count; i++)
        {
            var read = now[i];
            switch (read.Kind)
            {
                case UndoReadKind.Missing:
                    continue;
                case UndoReadKind.Present when read.Id is { } id && id == memory.SourceIds[i]:
                    continue;
                default:
                    return CutMemoryVerdict.Stop;
            }
        }
        return CutMemoryVerdict.Pass;
    }
}
