namespace TndFinder.Core.Tree;

/// <summary>決めたこと: 何もしない・読み直しを始める・控えに足す。</summary>
public enum TreeSyncAction
{
    None,
    StartRead,
    Queue,
}

/// <summary>読み直しの結果: 当てた・失敗した・捨てた。</summary>
public enum TreeSyncOutcome
{
    Applied,
    Failed,
    Discarded,
}

/// <summary>
/// 決めたことと、読み直しを始めるならその集まりの印 (操作の読み直しは null) と、決めた時点の一覧の集まりの代 (<see cref="TreeRowSync.Epoch"/>。
/// <see cref="TreeRowSync.Settled"/> に返す札)。
/// </summary>
public readonly record struct TreeSyncDecision(TreeSyncAction Action, string? Signature, long Epoch = 0)
{
    public static TreeSyncDecision Nothing => new(TreeSyncAction.None, null);
}

/// <summary>
/// ツリーの行 1 つの、タブの一覧との突き合わせの状態 (0.2.5 設計 3.3、Task 6 修正 2)。WPF も入出力も使わない。UI スレッドだけが触る。
/// <para>
/// どのきっかけ (一覧が届いた・操作の読み直しの頼み・読み直しが終わった・ツリーを表示した) も、同じ <see cref="Decide"/> を通り、
/// いつも「いちばん新しい一覧の側の集まり」と「今の行の子」から決める。古い集まりを控えて後から当て直すことはしない。
/// </para>
/// <para>
/// 歯止め (<see cref="Brake"/>) は、最後に読み直しを当てた (か 2 回続けて失敗した) 集まりの印を 1 つだけ覚える。
/// 読み直しの繰り返しは「同じ集まりが続けて届く」ことで起きるので、直前の 1 つを覚えれば止まる。集まりが変われば、変わった先は 1 回読む
/// (届く集まりが変わるのは実際の変化か、読み方の違いの入れ替わりで、集まりが変わった回数を超えては読まない)。
/// 歯止めと失敗の数は、今の集まりに付いた物だけが残る: 一覧の集まりが (集まりとして) 変わったときに消す (修正 5)。
/// 歯止めの意味は「いま持っている集まりの読み直しを済ませた」だけになる。
/// </para>
/// <para>
/// 読み直しの最中に一覧の集まりが変わったか (<see cref="Epoch"/>) は、集まりとして変わったときだけ数える。同じ集まりがもう 1 回届いただけなら、
/// 走っている読み直しの帳簿 (歯止め・失敗の数) はそのまま付く (修正 4: 同じ集まりが届き続けても、読み直しは 1 回 (失敗なら 2 回) で止まる)。
/// </para>
/// </summary>
public sealed class TreeRowSync
{
    /// <summary>いちばん新しい一覧の側の集まり (無ければ null)。届くたびに替わり、行の子と一致したら消す。</summary>
    public IReadOnlyCollection<string>? Observed { get; private set; }

    /// <summary>読み直しを当て終えた (か 2 回続けて失敗した) 集まりの印。同じ集まりでは読み直さない。</summary>
    public string? Brake { get; private set; }

    /// <summary>続けて失敗した集まりの印と、その回数。</summary>
    public string? FailSignature { get; private set; }

    /// <inheritdoc cref="FailSignature"/>
    public int FailCount { get; private set; }

    /// <summary>自分の操作のあと、比べずに読み直すことを頼まれている。</summary>
    public bool Force { get; private set; }

    /// <summary>決め直すと何かが起きうるか (頼まれた読み直しか、まだ一致していない一覧の集まりがある)。</summary>
    public bool HasWork => Force || Observed is not null;

    /// <summary>
    /// 一覧の集まりの代。<see cref="Observed"/> が<b>集まりとして変わったときだけ</b>進む (<see cref="TreeListingSync.SameNames"/> と同じ比べ方。
    /// 持っていない所へ届いたときも変わったと数える。持っている物と同じ集まりがもう 1 回届いても進まない)。<see cref="Reset"/> でも進む。
    /// 読み直しを始めるときの値を札 (<see cref="TreeSyncDecision.Epoch"/>) に入れ、終わったときに比べる: 進んでいれば、その読み直しの最中に一覧の集まりが
    /// 変わった (その読み直しの帳簿は付けない。修正 3・修正 4)。
    /// </summary>
    public long Epoch { get; private set; }

    /// <summary>
    /// 一覧が届いた: いちばん新しい集まりとして持ち、決める (最中なら持つだけ)。集まりが変わったときだけ、代を進め、歯止めと失敗の数を消す
    /// (同じ集まりがもう 1 回届いたときは、どれも変えない)。
    /// </summary>
    public TreeSyncDecision Observe(IReadOnlyCollection<string> listNames, IReadOnlyCollection<string> rowNames, bool busy, bool visible)
    {
        ArgumentNullException.ThrowIfNull(listNames);
        // 持っている集まりがあるのは、食い違いが残っている間だけ (一致したら消す)。ふつうの「一致する一覧」では、ここで比べない
        if (Observed is not { } held || !TreeListingSync.SameNames(held, listNames))
        {
            Epoch++;
            // 集まりが変わった: 前の集まりに付いた歯止めと失敗の数は、もう今の集まりの物ではない (修正 5)。読み直しが始まらなかった集まり
            // (隠れている間・ほかの読み直しの最中に届いた物) を挟んで元の集まりに戻ったときも、古い歯止めが残らない
            ClearBrake();
        }
        Observed = listNames;
        return Decide(rowNames, busy, visible);
    }

    /// <summary>自分の操作の行き先: 比べずに読み直すことを頼み、決める。</summary>
    public TreeSyncDecision RequestRead(IReadOnlyCollection<string> rowNames, bool busy, bool visible)
    {
        Force = true;
        return Decide(rowNames, busy, visible);
    }

    /// <summary>
    /// 決める (<paramref name="rowNames"/> は今の行の子の名前、<paramref name="busy"/> は行が読み直しの最中、<paramref name="visible"/> はツリーが見えている)。
    /// 最中なら何も決めない (読み直しがまだ行の子を変えうるので、一致も食い違いも見ない。届いた集まりと頼みは持ったまま、終わったあとの決め直しで決める。修正 3)。
    /// </summary>
    public TreeSyncDecision Decide(IReadOnlyCollection<string> rowNames, bool busy, bool visible)
    {
        ArgumentNullException.ThrowIfNull(rowNames);
        if (busy)
        {
            return TreeSyncDecision.Nothing;
        }
        if (Force)
        {
            if (!visible)
            {
                return new TreeSyncDecision(TreeSyncAction.Queue, null);
            }
            Force = false;
            ClearBrake();
            return new TreeSyncDecision(TreeSyncAction.StartRead, null, Epoch);
        }
        if (Observed is not { } observed)
        {
            return TreeSyncDecision.Nothing;
        }
        if (TreeListingSync.SameNames(observed, rowNames))
        {
            Observed = null;
            ClearBrake();
            return TreeSyncDecision.Nothing;
        }
        var signature = TreeListingSync.Signature(observed);
        if (!string.Equals(signature, FailSignature, StringComparison.Ordinal))
        {
            FailSignature = null;
            FailCount = 0;
        }
        if (string.Equals(signature, Brake, StringComparison.Ordinal))
        {
            return TreeSyncDecision.Nothing;
        }
        if (!visible)
        {
            return new TreeSyncDecision(TreeSyncAction.Queue, signature);
        }
        // ここで歯止めは無い: 歯止めは「今の集まりの読み直しを済ませた」印で、集まりが変わったときに Observe が消す (修正 5。修正 4 ではここで消していた)
        return new TreeSyncDecision(TreeSyncAction.StartRead, signature, Epoch);
    }

    /// <summary>
    /// この状態が始めた読み直しが終わった (<paramref name="token"/> は始めたときに返った決定)。帳簿を付け、すぐ決め直すかを返す。
    /// <list type="bullet">
    /// <item>読み直しの最中に一覧の集まりが変わっていた (<see cref="Epoch"/> が札から進んだ) なら、その読み直しの帳簿 (歯止め・失敗の数) は付けない: その回は終わった。
    /// 同じ集まりがもう 1 回届いただけなら、進んでいないので帳簿を付ける。</item>
    /// <item>そうでなければ: 当てた → 印を歯止めに、失敗の数を消す。失敗 → その印の失敗を数え、2 回で歯止め。捨てた・操作の読み直し (印 null) → 帳簿なし。</item>
    /// <item>すぐ決め直すか: 当てた・捨てたなら常に。失敗なら、頼まれた読み直しが残っている (<see cref="Force"/>) か、集まりが変わっていたときだけ
    /// (失敗した読み直しは、次に届く一覧で試し直す)。</item>
    /// </list>
    /// 呼び出し側は、true のとき、当てたあとの行の子で、最中でない (<c>busy = false</c>) として <see cref="Decide"/> を呼ぶ。
    /// </summary>
    public bool Settled(TreeSyncDecision token, TreeSyncOutcome outcome)
    {
        var newer = Epoch != token.Epoch;
        var signature = token.Signature;
        if (signature is not null && !newer)
        {
            if (outcome == TreeSyncOutcome.Applied)
            {
                Brake = signature;
                FailSignature = null;
                FailCount = 0;
            }
            else if (outcome == TreeSyncOutcome.Failed)
            {
                if (string.Equals(signature, FailSignature, StringComparison.Ordinal))
                {
                    FailCount++;
                }
                else
                {
                    FailSignature = signature;
                    FailCount = 1;
                }
                if (FailCount >= 2)
                {
                    Brake = signature;
                }
            }
        }
        if (outcome != TreeSyncOutcome.Failed)
        {
            return true;
        }
        return Force || newer;
    }

    /// <summary>行の「更新」・子の全部の読み込み: 全部を消し、代を進める (走っている読み直しの札は、もうこの状態の物ではない)。</summary>
    public void Reset()
    {
        Observed = null;
        Force = false;
        ClearBrake();
        Epoch++;
    }

    private void ClearBrake()
    {
        Brake = null;
        FailSignature = null;
        FailCount = 0;
    }
}
