namespace TndFinder.Core.Undo;

/// <summary>
/// クリップボードを 1 回開いて読んだ物 (設計書 8.1 の 1)。<paramref name="Paths"/> は <c>CF_HDROP</c> のパスの並び (読めた物だけ)。
/// <paramref name="Complete"/> = <c>CF_HDROP</c> が在り、全部のパスを読めた。<paramref name="Effect"/> = <c>Preferred DropEffect</c>
/// (無ければ null)。<paramref name="Sequence"/> = クリップボードを開いている間に読んだ更新番号。
/// クリップボードを開けなかったときは、この型の値を作らずに null を返す。
/// </summary>
public sealed record ClipboardFiles(IReadOnlyList<string> Paths, bool Complete, uint? Effect, uint Sequence);

/// <summary>貼り付けの道 (設計書 8.1 の表)。</summary>
public enum PasteRoute
{
    /// <summary>何もしない (切り取って、同じフォルダーへ貼り付け)。</summary>
    Nothing,

    /// <summary>自前の転送で移動する。</summary>
    OwnMove,

    /// <summary>自前の転送でコピーする (0.3.0 では使わない)。</summary>
    OwnCopy,

    /// <summary>今までどおり、シェルの verb に任せる。</summary>
    Shell,
}

/// <summary>
/// 道を決めるために読んだ物 (設計書 8.1 の 3)。契約 (Task 12 のレビューの裁定):
/// <list type="bullet">
/// <item><paramref name="Sources"/> = クリップボードのパスを 1 つずつ読んだ物 (同じ順・同じ数)。</item>
/// <item><paramref name="Destination"/> = <b>書いてある貼り付け先のパスを、再解析点をたどらずに読んだ物</b>。<c>IsReparse</c> が true なら <see cref="PasteRoute.Shell"/>
/// (貼り付け先そのものがジャンクションなどの貼り付けは、自前の道に載せない)。</item>
/// <item><paramref name="DestinationFinalPath"/> = <c>UndoStat.FinalPath(貼り付け先)</c> の値 (null なら確かめられなかった → Shell)。
/// 頭の <c>\\?\UNC\</c> は <c>\\</c> に、<c>\\?\</c> (ドライブの前) は外してから、元の項目のパスと同じ決まりで解析する。解析できない → Shell。</item>
/// <item><paramref name="DestinationAncestors"/> = <b>本当のパスの親から根まで</b> (本当のパスそのものは含まない。根を含む。親が先・根が最後) を、
/// 再解析点をたどらずに読んだ物 (V14)。<b>数が、本当のパスの段の数と同じでなければ Shell。</b>
/// 例: <c>K:\共有\案件A</c> → <c>K:\共有</c>・<c>K:\</c> の 2 つ。<c>\\192.0.2.10\共有\案件A\下書き</c> → <c>\\192.0.2.10\共有\案件A</c>・<c>\\192.0.2.10\共有\</c> の 2 つ。
/// 本当のパスが根そのもの (<c>K:\</c>) → 0 個 (このときだけ、空が正しい)。1 つずつ、<c>Present</c> でない・<c>Id</c> が null・<c>Id</c> が元の項目のどれかと同じ → Shell。</item>
/// <item><paramref name="NamesAtDestination"/> = 「貼り付け先 + 元の項目の名前」を読んだ物 (<paramref name="Sources"/> と同じ順・同じ数)。</item>
/// <item><paramref name="DestinationRecyclable"/> = 貼り付け先がごみ箱へ送れる場所か (null = 分からない。0.3.0 の製品は null を渡す)。</item>
/// <item>一覧のどれかが null なら Shell (投げない)。</item>
/// <item><see cref="SourceParentFinalPath"/> = <c>UndoStat.FinalPath(元の項目の親)</c> の値 (元の項目の親は 1 つ、と形の条件が決めている。読めなければ null)。
/// 頭の外し方と解析は <paramref name="DestinationFinalPath"/> と同じ。その根と貼り付け先の本当のパスの根を比べる (Codex 3a の直しの 2 回目 T1。Codex 5 Z7 から、ファイルだけのときも)。</item>
/// </list>
/// </summary>
public sealed record PasteFacts(
    IReadOnlyList<UndoRead> Sources,
    UndoRead Destination,
    string? DestinationFinalPath,
    IReadOnlyList<UndoRead> DestinationAncestors,
    IReadOnlyList<UndoRead> NamesAtDestination,
    bool? DestinationRecyclable)
{
    /// <summary>元の項目の親フォルダーの本当のパス (読めなければ null。null なら Shell)。</summary>
    public string? SourceParentFinalPath { get; init; }
}

/// <summary>
/// 貼り付けを自前の道で行うか、シェルに任せるかを決める (設計書 8.1。純粋な関数。ファイルにもクリップボードにも触れない)。
/// </summary>
public static class PasteRouting
{
    private const uint EffectCopy = 1; // DROPEFFECT_COPY
    private const uint EffectMove = 2; // DROPEFFECT_MOVE

    /// <summary>
    /// クリップボードが切り取り (移動) か: <c>Preferred DropEffect</c> に移動のビットが立ち、コピーのビットが立っていない。
    /// 道を決める所 (<see cref="FormOk"/>) と、走っている移動との重なりの判定 (0.3.1 P03) が、同じ決まりを使うための口。
    /// </summary>
    public static bool IsCut(ClipboardFiles? clip) =>
        clip?.Effect is { } effect && (effect & EffectCopy) == 0 && (effect & EffectMove) != 0;

    /// <summary>
    /// 設計書 8.1 の「形の条件」のうち、文字列で見られる物。満たせば true で、<paramref name="move"/> = 移動 (移動のビットが立ち、コピーのビットが
    /// 立っていない)、<paramref name="sameFolder"/> = 元の項目の親が貼り付け先と同じ (文字列として)。
    /// 見る順: クリップボードが在る → <c>CF_HDROP</c> を全部読めた・1 つ以上 → 効果 (リンクだけ・0 は満たさない) → 貼り付け先がフルパス →
    /// 元の項目が全部フルパスで根でない → 同じパスが 2 回無い → 親が全部同じ → 貼り付け先が元の項目と同じ・その下でない。
    /// パスの比べ方は、大文字と小文字を区別しない序数。末尾の区切りは無視する。<c>/</c>、空の段、<c>.</c> と <c>..</c> の段を含むパスは満たさない
    /// (文字列の比べを外させないため。シェルに任せる)。
    /// </summary>
    public static bool FormOk(ClipboardFiles? clip, string destination, out bool move, out bool sameFolder)
    {
        move = false;
        sameFolder = false;
        if (clip is null || !clip.Complete || clip.Paths.Count == 0)
            return false;

        var isMove = IsCut(clip);
        if (!isMove && clip.Effect is { } effect && (effect & EffectCopy) == 0)
            return false; // リンクだけ、または何も立っていない (効果が無い・コピーのビットが立つ物はコピー)

        if (!TryCanonical(destination, out var dest, out _))
            return false;

        string? parent = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in clip.Paths)
        {
            if (!TryCanonical(path, out var canon, out var parentOf) || parentOf is null)
                return false; // フルパスでない、または根そのもの
            if (!seen.Add(canon))
                return false; // 同じパスが 2 回 (畳んで比べる。シェルの道へ倒す向き)
            if (parent is null)
                parent = parentOf;
            else if (!string.Equals(parent, parentOf, StringComparison.Ordinal))
                return false; // 親の違う物が混ざる。大文字と小文字だけ違う親も、別のフォルダーでありうるので満たさない (Codex 3a Q7)
            if (string.Equals(dest, canon, StringComparison.OrdinalIgnoreCase)
                || dest.StartsWith(canon + @"\", StringComparison.OrdinalIgnoreCase))
                return false; // 貼り付け先が元の項目そのもの・その下 (畳んで比べる。シェルの道へ倒す向き)
        }

        // 「同じフォルダー」は序数で同じときだけ。大文字と小文字だけ違う (どちらとも言えない) ときは満たさない = Shell (Codex 3a Q7)
        if (!string.Equals(parent, dest, StringComparison.Ordinal) && string.Equals(parent, dest, StringComparison.OrdinalIgnoreCase))
            return false;
        move = isMove;
        sameFolder = string.Equals(parent, dest, StringComparison.Ordinal);
        return true;
    }

    /// <summary>
    /// 設計書 8.1 の表。見る順: 形の条件 (<see cref="FormOk"/>) → 移動で親が同じなら <see cref="PasteRoute.Nothing"/> (読んだ物が無くても決まる) →
    /// コピーで <paramref name="copyUndoEnabled"/> が false なら <see cref="PasteRoute.Shell"/> → 読んだ物が無い・一覧が null → 読んだ物の数がクリップボードと合わない →
    /// 元の項目 (在る・番号つき・再解析点でない) → 貼り付け先 (在る・フォルダー・番号つき・再解析点でない) → 本当のパスが在り、解析できる →
    /// 根とボリュームの条件 (元の親の本当のパスの根が、貼り付け先の本当のパスの根と同じ。違うなら、元の項目のボリュームの番号が全部、貼り付け先と違う。ファイルだけでも見る) →
    /// 先祖の数が本当のパスの段の数と同じ → 貼り付け先の番号が元の項目の番号と同じでない → 先祖 (在る・番号つき・元の項目の番号と同じでない) → 移動: 同じ名前が全部「無い」なら <see cref="PasteRoute.OwnMove"/> /
    /// コピー: ごみ箱へ送れる場所で、同じフォルダーへのコピーか、同じ名前が全部「無い」なら <see cref="PasteRoute.OwnCopy"/>。それ以外は全部 <see cref="PasteRoute.Shell"/>。
    /// 製品は 0.3.0 の間 <paramref name="copyUndoEnabled"/> を false で呼ぶ (コピーは全部シェル)。
    /// </summary>
    public static PasteRoute Decide(ClipboardFiles? clip, string destination, PasteFacts? facts, bool copyUndoEnabled)
    {
        if (!FormOk(clip, destination, out var move, out var sameFolder))
            return PasteRoute.Shell;
        if (move && sameFolder)
            return PasteRoute.Nothing;
        if (!move && !copyUndoEnabled)
            return PasteRoute.Shell;
        if (facts is null)
            return PasteRoute.Shell;

        // 欠けていたら Shell に倒す (型の宣言では null にならないが、投げずに断る)
        if (facts.Sources is null || facts.DestinationAncestors is null || facts.NamesAtDestination is null)
            return PasteRoute.Shell;
        var count = clip!.Paths.Count;
        if (facts.Sources.Count != count || facts.NamesAtDestination.Count != count)
            return PasteRoute.Shell;

        var sourceIds = new HashSet<ItemId>();
        for (var i = 0; i < count; i++)
        {
            var source = facts.Sources[i];
            // 再解析点は記録に入れられない (設計書 6.2)。戻せない物を自前の道に載せない
            if (source.Kind != UndoReadKind.Present || source.Id is not { } id || source.IsReparse)
                return PasteRoute.Shell;
            // 同じ物の 2 つの書き方 (長い名前と短い名前など) が混ざっている (Codex 3a Q8 の 2)
            if (!sourceIds.Add(id))
                return PasteRoute.Shell;
            // 保存されている名前が、クリップボードのパスの最後の段と序数で同じ (8.3 の短い名前・綴りの違いで、貼り付け先の別の名前を見ないため。Q8 の 1)
            if (source.StoredName is not { } stored || !string.Equals(stored, LastSegment(clip.Paths[i]), StringComparison.Ordinal))
                return PasteRoute.Shell;
        }

        var destinationRead = facts.Destination;
        if (destinationRead.Kind != UndoReadKind.Present || !destinationRead.IsDirectory || destinationRead.Id is not { } destinationId)
            return PasteRoute.Shell;
        // 貼り付け先そのものがジャンクションなど: Id は再解析点そのものの番号で、指している先の番号ではない (I1)
        if (destinationRead.IsReparse)
            return PasteRoute.Shell;
        if (facts.DestinationFinalPath is null
            || !TryCanonical(WithoutDevicePrefix(facts.DestinationFinalPath), out var finalCanonical, out _, out var finalDepth))
            return PasteRoute.Shell;
        // 自前の道に載せるのは、元の親の本当のパスの根 (ドライブか共有) が貼り付け先の本当のパスの根と同じ (同じボリュームの中の名前の付け替え) か、
        // 根が違い、元の項目のボリュームの番号が全部、貼り付け先と違う (本当に別のボリューム) ときだけ。根が違い、ボリュームの番号が同じ (別の共有・
        // 別の割り当てで同じボリュームを見ている) ときは、ファイルだけでも Shell (Codex 5 Z7)。理由: 戻す操作 (ShellUndo) は、戻したあとの確かめで
        // ボリュームの番号だけを見て「同じボリュームなら、物の番号が同じはず」と決める。別の共有の間では、戻す移動も写してから消す移動になり、
        // 番号が変わるので、正しく戻っても「別の物かもしれない」の知らせが出うる。フォルダーでは、そのうえ、先祖の比べが同じ名前空間の中を見ていない
        // (共有の根が、その上の元のフォルダーを隠しうる。Codex 3a Q5)。
        // 根は、両方とも本当のパスで比べる (書いてあるパスの根 K:\ と、割り当てたドライブの本当のパスの根 \\サーバー\共有\ を比べない。直しの 2 回目 T1)。
        // 元の親の本当のパスが読めない・解析できないときは、同じボリュームの中の移動 (名前の付け替え) かを決められないので、ファイルだけでも Shell (Codex 4 U5・U8)
        var sourceRoot = ResolvedRootOf(facts.SourceParentFinalPath);
        if (sourceRoot is null)
            return PasteRoute.Shell;
        var sameRoot = string.Equals(sourceRoot, RootOf(finalCanonical), StringComparison.OrdinalIgnoreCase);
        if (!sameRoot && facts.Sources.Any(s => s.Id!.Value.Volume == destinationId.Volume))
            return PasteRoute.Shell;
        // 先祖は「本当のパスの親から根まで」。数が段の数と違えば、読みが欠けている・余っている (空で正しいのは、本当のパスが根のときだけ)
        if (facts.DestinationAncestors.Count != finalDepth)
            return PasteRoute.Shell;
        if (sourceIds.Contains(destinationId))
            return PasteRoute.Shell;
        foreach (var ancestor in facts.DestinationAncestors)
        {
            if (ancestor.Kind != UndoReadKind.Present || ancestor.Id is not { } ancestorId)
                return PasteRoute.Shell;
            // 先祖は、再解析点でないフォルダーだけ (読んだ間にジャンクションへ入れ替わった・ファイルに置き換わった、を通さない。Codex 3a Q6)
            if (!ancestor.IsDirectory || ancestor.IsReparse)
                return PasteRoute.Shell;
            if (sourceIds.Contains(ancestorId))
                return PasteRoute.Shell; // 別の書き方で、元のフォルダーの中へ貼り付けようとしている (V14)
        }

        var noSameName = facts.NamesAtDestination.All(n => n.Kind == UndoReadKind.Missing);
        if (move)
            return noSameName ? PasteRoute.OwnMove : PasteRoute.Shell;

        if (facts.DestinationRecyclable != true)
            return PasteRoute.Shell;
        return sameFolder || noSameName ? PasteRoute.OwnCopy : PasteRoute.Shell;
    }

    /// <summary>
    /// ドライブ (<c>C:\…</c>) か UNC (<c>\\サーバー\共有\…</c>) のフルパスを、末尾の区切りを除いた形 (根は <c>C:\</c>・<c>\\サーバー\共有\</c>) にする。
    /// <paramref name="parent"/> は親の同じ形 (根そのものなら null)。
    /// </summary>
    private static bool TryCanonical(string? path, out string canonical, out string? parent) =>
        TryCanonical(path, out canonical, out parent, out _);

    /// <summary>上と同じ。<paramref name="depth"/> は根の下の段の数 (根そのものは 0。<c>K:\共有\案件A</c> は 2、<c>\\サーバー\共有\案件A</c> は 1)。</summary>
    internal static bool TryCanonical(string? path, out string canonical, out string? parent, out int depth)
    {
        canonical = string.Empty;
        parent = null;
        depth = 0;
        if (string.IsNullOrEmpty(path) || path.Contains('/'))
            return false;

        string root;
        string rest;
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
        {
            // ドライブの文字は、大文字と小文字を区別しない (序数で比べる所のために、大文字にそろえる)
            root = char.ToUpperInvariant(path[0]) + ":";
            rest = path[3..];
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = path[2..].Split('\\');
            if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0 || parts[0] is "?" or "."
                || EndsAmbiguously(parts[0]) || EndsAmbiguously(parts[1]))
                return false;
            root = @"\\" + parts[0] + @"\" + parts[1];
            rest = string.Join('\\', parts.Skip(2));
        }
        else
        {
            return false;
        }

        var segments = rest.TrimEnd('\\');
        if (segments.Length == 0)
        {
            canonical = root + @"\";
            return true;
        }

        var split = segments.Split('\\');
        if (split.Any(s => s.Length == 0 || s is "." or ".."))
            return false;
        // 末尾が「.」か空白の段は、Win32 とシェルで名前の扱いが違う (Codex 3a Q8 の 3)
        if (split.Any(EndsAmbiguously))
            return false;

        canonical = root + @"\" + segments;
        parent = split.Length == 1 ? root + @"\" : root + @"\" + string.Join('\\', split[..^1]);
        depth = split.Length;
        return true;
    }

    private static bool EndsAmbiguously(string segment) => segment.EndsWith('.') || segment.EndsWith(' ');

    /// <summary>
    /// 本当のパス (<c>GetFinalPathNameByHandle</c> の値。頭の <c>\\?\</c>・<c>\\?\UNC\</c> は外す) の根 (<c>K:\</c>・<c>\\サーバー\共有\</c>)。null・解析できなければ null。
    /// 道を決める所と、自前の移動の「同じボリュームの中の移動」の決め方 (<c>ShellTransfer</c>) が、同じ解析を使うための口 (Codex 4 U8)。
    /// </summary>
    public static string? ResolvedRootOf(string? finalPath) =>
        finalPath is null ? null : RootOf(WithoutDevicePrefix(finalPath));

    /// <summary>2 つの本当のパスの根が、同じと読めるか (どちらも解析できて、大文字と小文字を畳んで同じ)。</summary>
    public static bool SameResolvedRoot(string? a, string? b) =>
        ResolvedRootOf(a) is { } rootA && ResolvedRootOf(b) is { } rootB && string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);

    /// <summary>解析した形 (<see cref="TryCanonical(string?, out string, out string?, out int)"/> の値) の根 (<c>K:\</c>・<c>\\サーバー\共有\</c>)。解析できなければ null。</summary>
    private static string? RootOf(string path)
    {
        if (!TryCanonical(path, out var canonical, out _, out _))
            return null;
        if (canonical.Length >= 2 && canonical[1] == ':')
            return canonical[..3];
        var parts = canonical[2..].Split('\\');
        return @"\\" + parts[0] + @"\" + parts[1] + @"\";
    }

    /// <summary>
    /// <see cref="RelatedToRunning"/> が比べる組の数の上限 (0.3.3。Codex 6 の指摘 7)。組の数 = (貼り付ける元と、できる物の数) × (走っている元と、その行き先の数)。
    /// 1 組につき <c>SameOrUnder</c> を 2 回 (両向き) 呼び、走っている側のパス 1 つごとに、貼り付け先との比べが 1 回足される (上限のすぐ下で、約 200,000 回)。
    /// 組の数がこれを超えたら、比べずに「関わりが在る」(待つ) と答える (UI スレッドで比べるので、画面を止めない)。
    /// </summary>
    public const long MaxSpellingComparisons = 100_000;

    /// <summary>
    /// 切り取りの貼り付け (<paramref name="sources"/> → <paramref name="destination"/>) が、積まれている・走っている自前の移動 <paramref name="running"/> のどれかと
    /// 関わりが在るか (0.3.2 Q01。関わりが在れば、自前の移動の後ろで待たせる。無ければ、シェルに任せて並べて走らせてよい)。
    /// 走っている移動ごとに、元のパスと行き先のパス (その貼り付け先 + <c>\</c> + 元の名前) を見る。関わりが在る: 貼り付ける元のどれかが、それらと同じか、
    /// 親と子の関係に在る (どちら向きでも)。この貼り付けでできる物 (貼り付け先 + <c>\</c> + 元の名前) が、それらと同じか、親と子の関係に在るときも同じ
    /// (同じ貼り付け先へ、同じ名前の物)。または、貼り付け先が、それらと同じか、その下に在る。
    /// 比べ方: 末尾の <c>\</c> を落とし、大文字と小文字を畳む。「下に在る」は、綴りが「親 + <c>\</c>」で始まること。
    /// 同じ貼り付け先のフォルダーへ別の物を貼り付けるのは、関わりが無い (貼り付け先は、行き先のパスの親に当たるだけ)。
    /// </summary>
    public static bool RelatedToRunning(IReadOnlyList<string> sources, string destination,
        IEnumerable<(IReadOnlyList<string> Sources, string Destination)> running)
    {
        // この貼り付けが触るパス: 元と、できる物 (貼り付け先 + \ + 元の名前)。できる物も見るのは、走っている移動の作りかけと同じ名前でぶつかると、
        // シェルの窓の「置き換える」「統合する」が、作りかけに作用しうるため (0.3.2 の再レビュー M3)
        var mine = sources.Concat(sources.Select(s => destination.TrimEnd('\\') + @"\" + LastSegment(s))).ToList();
        var runs = running.ToList();
        if ((long)mine.Count * runs.Sum(r => 2L * r.Sources.Count) > MaxSpellingComparisons)
            return true; // 多すぎて比べない = 待つ (Codex 6 の指摘 7)
        foreach (var (runSources, runDestination) in runs)
        {
            foreach (var runSource in runSources)
            {
                foreach (var busy in new[] { runSource, runDestination.TrimEnd('\\') + @"\" + LastSegment(runSource) })
                {
                    if (SameOrUnder(destination, busy) || mine.Any(p => SameOrUnder(p, busy) || SameOrUnder(busy, p)))
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// <see cref="RelatedToRunning"/> の、物の番号で見る版 (0.3.2 の再レビュー M1。綴りの違う開き方 = 割り当てたドライブと UNC、ジャンクション越しを拾う)。
    /// 番号は、求めが道を決めた時に読んだ物 (新しく読まない)。関わりが在る: 貼り付け先か、その先祖の番号が、走っている移動の元の番号のどれかと同じ
    /// (移動中の物の中へ貼り付ける)。貼り付ける元の番号が、走っている移動の元の番号のどれかと同じ (同じ物を別の綴りで切り取った)。
    /// 貼り付ける元の番号が、走っている移動の貼り付け先か、その先祖の番号と同じ (走っている移動の貼り付け先か、その親を切り取る)。
    /// 読めていない番号 (<c>default</c>) は、どれとも同じと見ない。
    /// </summary>
    public static bool RelatedByIds(IReadOnlyList<ItemId> sourceIds, ItemId destinationId, IReadOnlyList<ItemId> destinationAncestorIds,
        IEnumerable<(IReadOnlyList<ItemId> SourceIds, ItemId DestinationId, IReadOnlyList<ItemId> DestinationAncestorIds)> running)
    {
        static bool Known(ItemId id) => id != default;
        var mine = sourceIds.Where(Known).ToList();
        var into = destinationAncestorIds.Append(destinationId).Where(Known).ToList();
        foreach (var (runSourceIds, runDestinationId, runAncestorIds) in running)
        {
            var moving = runSourceIds.Where(Known).ToHashSet();
            var runTargets = runAncestorIds.Append(runDestinationId).Where(Known).ToHashSet();
            if (into.Any(moving.Contains) || mine.Any(moving.Contains) || mine.Any(runTargets.Contains))
                return true;
        }
        return false;
    }

    /// <summary>
    /// <see cref="RelatedToRunning"/> と <see cref="RelatedByIds"/> で言い切れない形 (0.3.3。Codex 6 の指摘 1・2)。関わりが在る:
    /// 貼り付ける側のパス (元と貼り付け先) と、走っている側のパス (元と貼り付け先) の組で、物の番号のボリュームが同じで、根の綴り (<c>K:\</c>・<c>\\サーバー\共有\</c>。
    /// 大文字と小文字は畳む) が違う物が在る (入れ子の共有・割り当てたドライブと UNC では、綴りでも先祖の番号でも、同じ木かを言い切れない)。
    /// 貼り付け先の番号が、走っている移動の貼り付け先の番号と同じで、元の最後の段の名前が同じ物が在る (別の綴りで開いた同じ貼り付け先へ、同じ名前の物)。
    /// 根を作れないパスが混じる・パスと番号の数が合わない → 言い切れないので true。読めていない番号 (<c>default</c>) は、どのボリュームとも同じと見ない。
    /// </summary>
    public static bool RelatedOnSameVolume(IReadOnlyList<string> sources, IReadOnlyList<ItemId> sourceIds, string destination, ItemId destinationId,
        IEnumerable<(IReadOnlyList<string> Sources, IReadOnlyList<ItemId> SourceIds, string Destination, ItemId DestinationId)> running)
    {
        // 走っている側の、ボリュームごとの根の綴り
        var theirs = new Dictionary<ulong, HashSet<string>>();
        var names = sources.Select(LastSegment).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var any = false;
        foreach (var (runSources, runSourceIds, runDestination, runDestinationId) in running)
        {
            any = true;
            if (!AddRoots(theirs, runSources, runSourceIds, runDestination, runDestinationId))
                return true;
            if (destinationId != default && destinationId == runDestinationId && runSources.Any(s => names.Contains(LastSegment(s))))
                return true;
        }
        if (!any)
            return false;
        var mine = new Dictionary<ulong, HashSet<string>>();
        if (!AddRoots(mine, sources, sourceIds, destination, destinationId))
            return true;
        // 片方に根が 2 つ以上在れば、どちらかの組は違う。1 つずつなら、同じでないときだけ違う
        return mine.Any(m => theirs.TryGetValue(m.Key, out var roots) && (roots.Count > 1 || m.Value.Count > 1 || !roots.SetEquals(m.Value)));
    }

    /// <summary>
    /// 同じサーバーの別の共有か (0.3.3 の再レビュー I1。共有ごとにボリュームの番号を変えるサーバーでも、入れ子の共有を待たせる)。
    /// 貼り付ける側のパス <paramref name="mine"/> と、走っている移動ごとのパス <paramref name="running"/> (どちらも、書いてあるパスと本当のパスを混ぜてよい) から根を作り
    /// (<see cref="ResolvedRootOf"/>。頭の <c>\\?\UNC\</c> は外す)、どちらも UNC で、サーバーの名前が同じ (大文字と小文字は畳む) で、共有の名前が違う組が在れば true。
    /// 根にできないパス (null・空・解析できない) と、UNC でない根 (ドライブ) は、この決まりでは見ない。同じ共有の中は、綴りと番号の判定に任せる。
    /// </summary>
    public static bool RelatedAcrossShares(IEnumerable<string?> mine, IEnumerable<IEnumerable<string?>> running)
    {
        // 走っている側の UNC の根: サーバー → 共有の集まり
        var theirs = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in running.SelectMany(r => r))
        {
            if (ShareOf(path) is not { } share)
                continue;
            if (!theirs.TryGetValue(share.Server, out var set))
                theirs[share.Server] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(share.Share);
        }
        if (theirs.Count == 0)
            return false;
        return mine.Any(path => ShareOf(path) is { } share && theirs.TryGetValue(share.Server, out var shares)
            && (shares.Count > 1 || !shares.Contains(share.Share)));
    }

    /// <summary>
    /// 同じ名前の物を、根の違う 2 つのネットワークの貼り付け先へ貼り付けるか (0.3.4。Codex 7 の指摘 N1)。関わりが在る: 貼り付ける元の最後の段の名前のどれかが、
    /// 走っている移動の元の最後の段の名前と同じ (大文字と小文字は畳む) で、この貼り付けの貼り付け先と、その移動の貼り付け先が、どちらもネットワーク
    /// (書いてあるパスか、本当のパスの根が UNC) で、共通の根 (サーバーと共有) が 1 つも無い。
    /// 理由: サーバーの別名 (<c>\\nas</c> と <c>\\nas.example.org</c>) で、同じフォルダーが 2 つの共有に見えていると、綴りでも番号でもサーバーの名前でも、同じ場所と言い切れない。
    /// 並べると、シェルの窓の「置き換える」が、移したばかりの物を上書きしうる。別の名前の物・ドライブの貼り付け先・共通の根が在る貼り付け先は、この決まりでは見ない。
    /// </summary>
    public static bool RelatedBySameNameOnAnotherNetworkRoot(IReadOnlyList<string> sources, string destination, string? destinationFinalPath,
        IEnumerable<(IReadOnlyList<string> Sources, string Destination, string? DestinationFinalPath)> running)
    {
        var mine = NetworkRoots(destination, destinationFinalPath);
        if (mine.Count == 0)
            return false;
        var names = sources.Select(LastSegment).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (runSources, runDestination, runFinalPath) in running)
        {
            var theirs = NetworkRoots(runDestination, runFinalPath);
            if (theirs.Count > 0 && !mine.Overlaps(theirs) && runSources.Any(s => names.Contains(LastSegment(s))))
                return true;
        }
        return false;
    }

    // パスの UNC の根 (サーバー\共有。大文字と小文字は畳む)。ドライブ・根にできないパスは入らない
    private static HashSet<string> NetworkRoots(params string?[] paths)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (ShareOf(path) is { } share)
                roots.Add(share.Server + @"\" + share.Share);
        }
        return roots;
    }

    // UNC の根 (\\サーバー\共有\) のサーバーと共有。根にできない・ドライブの根 → null
    private static (string Server, string Share)? ShareOf(string? path)
    {
        if (string.IsNullOrEmpty(path) || ResolvedRootOf(path) is not { } root || !root.StartsWith(@"\\", StringComparison.Ordinal))
            return null;
        var parts = root[2..].Split('\\');
        return (parts[0], parts[1]);
    }

    // パスごとに根を作り、読めている番号のボリュームへ足す。根を作れない・数が合わない → false
    private static bool AddRoots(Dictionary<ulong, HashSet<string>> roots, IReadOnlyList<string> sources, IReadOnlyList<ItemId> sourceIds,
        string destination, ItemId destinationId)
    {
        if (sources.Count != sourceIds.Count)
            return false;
        for (var i = 0; i <= sources.Count; i++)
        {
            var (path, id) = i < sources.Count ? (sources[i], sourceIds[i]) : (destination, destinationId);
            if (RootOf(path) is not { } root)
                return false;
            if (id == default)
                continue;
            if (!roots.TryGetValue(id.Volume, out var set))
                roots[id.Volume] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(root);
        }
        return true;
    }

    /// <summary>
    /// シェルの verb が、つながった項目 (保存した Web ページの <c>.html</c> と、そのフォルダー <c>_files</c> など) を一緒に動かしうる元が在るか (0.3.3。Codex 6 の指摘 3)。
    /// 最後の段の名前が <c>.htm</c>・<c>.html</c>・<c>_files</c>・<c>.files</c>・<c>-files</c> で終わる (大文字と小文字は畳む) 物が 1 つでも在れば true。
    /// 自前の移動は、つながった項目を動かさないフラグを付けているので、こういう元は並べずに自前の移動の後ろで待たせる。
    /// </summary>
    public static bool MayHaveConnectedItems(IReadOnlyList<string> sources) =>
        sources.Select(LastSegment).Any(name => ConnectedEndings.Any(end => name.EndsWith(end, StringComparison.OrdinalIgnoreCase)));

    // ほかの言語の Windows の終わりの名前 (-Dateien など) は拾わない (Ruling 17 の代償)
    private static readonly string[] ConnectedEndings = { ".htm", ".html", "_files", ".files", "-files" };

    /// <summary><paramref name="path"/> が <paramref name="parent"/> と同じか、その下 (末尾の区切りを落とし、大文字と小文字を畳む。「親 + <c>\</c>」で始まる)。</summary>
    internal static bool SameOrUnder(string path, string parent)
    {
        // 呼ぶたびに文字列を作らない (Codex 6 の指摘 7): 長さと、境目の 1 文字と、頭の一致で見る
        var p = path.AsSpan().TrimEnd('\\');
        var q = parent.AsSpan().TrimEnd('\\');
        if (p.Length == q.Length)
            return p.Equals(q, StringComparison.OrdinalIgnoreCase);
        return p.Length > q.Length && p[q.Length] == '\\' && p.StartsWith(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>パスの最後の段 (末尾の区切りは除く)。</summary>
    private static string LastSegment(string path)
    {
        var trimmed = path.TrimEnd('\\');
        var at = trimmed.LastIndexOf('\\');
        return at < 0 ? trimmed : trimmed[(at + 1)..];
    }

    /// <summary>
    /// 本当のパス (<c>GetFinalPathNameByHandle</c> の値) の頭を外す: <c>\\?\UNC\サーバー\…</c> → <c>\\サーバー\…</c>、<c>\\?\C:\…</c> → <c>C:\…</c>。
    /// それ以外 (<c>\\?\Volume{…}</c> など) は、そのまま返す (<see cref="TryCanonical(string?, out string, out string?, out int)"/> が断る)。
    /// </summary>
    internal static string WithoutDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.Length >= 7 && path.StartsWith(@"\\?\", StringComparison.Ordinal) && char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
            return path[4..];
        return path;
    }
}
