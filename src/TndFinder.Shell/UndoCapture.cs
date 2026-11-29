using System.Diagnostics;
using TndFinder.Core.Logging;
using TndFinder.Core.Undo;

namespace TndFinder.Shell;

/// <summary>
/// 1 回の操作 (名前の変更・新しいフォルダー / ファイル・削除・貼り付けの移動) から、「元に戻す」の記録の値 (<see cref="UndoItem"/>) を集める部品 (設計書 5.2、6.2)。
/// 作業用スレッドの上だけで使う (通知は、その操作を出したスレッドの上で順に来る)。
/// <para>
/// 持つ物: 積んだ元のパス (新規作成では、求めた親フォルダーと種類)、操作の前に読んだ元の項目の番号・種類と前のパスの親の番号、項目ごとに通知の中で読んだ物。
/// 項目ごとに、通知の中で読んだ値 (<see cref="Slot.InNotice"/>) と、操作が返った直後に読む値 (<see cref="Slot.AfterReturn"/>。貼り付けの移動で、フォルダーの中身を
/// あとで読む項目だけ。<see cref="ReadAfterReturn"/>) を分けて持つ。
/// </para>
/// <para>
/// 読みには時間の上限がある (Codex 1 回目 F): 操作の前の読みは全体で <see cref="PreReadLimit"/>、通知の中の読みは 1 回の操作の合計で <see cref="NoticeReadBudget"/>。
/// 上限を過ぎた項目は「控えなし」(記録に入らない)。
/// </para>
/// <para>通知の中で例外を出さない: 読みの失敗は「控えなし」に倒す (その項目は記録に入らない)。</para>
/// </summary>
internal sealed class UndoCapture
{
    private const string Module = "UndoCapture";

    /// <summary>操作の前の読み (元の項目と前のパスの親。同じパスは 1 回) の全体の上限。</summary>
    internal static readonly TimeSpan PreReadLimit = TimeSpan.FromSeconds(3);

    /// <summary>通知の中の読み (結果の項目と直下の名前) の、1 回の操作の合計の上限。</summary>
    internal static readonly TimeSpan NoticeReadBudget = TimeSpan.FromSeconds(5);

    /// <summary>読み取りの口 (テストだけが差し替える。既定は <see cref="UndoStat"/>)。</summary>
    internal sealed record Readers(
        Func<IReadOnlyList<string>, TimeSpan, UndoRead[]> ReadBatch,
        Func<string, UndoRead> Read,
        Func<string, string?> ChildNames,
        TimeSpan PreReadLimit,
        TimeSpan NoticeReadBudget)
    {
        public static readonly Readers Default = new(UndoStat.ReadBatch, UndoStat.Read, UndoStat.ChildNames, UndoCapture.PreReadLimit, UndoCapture.NoticeReadBudget);
    }

    /// <summary>積んだ項目 1 つ分の控え。</summary>
    internal sealed class Slot
    {
        /// <summary>積んだ元のパス (新規作成は null)。</summary>
        public string? Source { get; init; }

        /// <summary>操作の前に読んだ、元の項目の番号 (在る・番号ありのときだけ。それ以外は null。Codex 1 回目 A)。</summary>
        public ItemId? SourceId { get; set; }

        /// <summary>操作の前に読んだ、元の項目がフォルダーか (<see cref="SourceId"/> を控えたときだけ。それ以外は null。貼り付けの移動の種類の比べ。Codex 4 U6)。</summary>
        public bool? SourceIsDirectory { get; set; }

        /// <summary>操作の前に読んだ、前のパスの親フォルダーの番号 (在る・フォルダー・再解析点でない・番号ありのときだけ。それ以外は null)。</summary>
        public ItemId? BeforeParent { get; set; }

        /// <summary>この項目の通知を受け取った (2 つ目からは見ない)。</summary>
        public bool Notified { get; set; }

        /// <summary>受け取った通知の HRESULT。</summary>
        public int HResult { get; set; }

        /// <summary>通知が成功 (<c>S_OK</c> 以外の成功のコードを含む)。</summary>
        public bool Succeeded => Notified && HResult >= 0;

        /// <summary>通知の結果の項目のパス (削除ではごみ箱の中の解析名。受け取れなければ null)。</summary>
        public string? Result { get; set; }

        /// <summary>通知の中で、結果の項目を読んだ物 (読んでいなければ null)。</summary>
        public UndoRead? InNotice { get; set; }

        /// <summary>通知の中で読んだ直下の名前の集まり (フォルダーだけ。取れなければ null)。</summary>
        public string? ChildNamesInNotice { get; set; }

        /// <summary>操作が返った直後に、結果の項目を読み直した物 (貼り付けの移動で、フォルダーの中身をあとで読むときだけ。<see cref="ReadAfterReturn"/>)。</summary>
        public UndoRead? AfterReturn { get; set; }

        /// <summary>操作が返った直後に読んだ直下の名前の集まり (<see cref="AfterReturn"/> と同じとき。番号が通知の中の番号と同じときだけ読む)。</summary>
        public string? ChildNamesAfterReturn { get; set; }

        /// <summary>操作が返った直後に、元のパスを読んだ物 (貼り付けの移動だけ。<see cref="ReadAfterReturn"/>。読んでいなければ null)。</summary>
        public UndoRead? SourceAfterReturn { get; set; }

        /// <summary>この項目の下の項目の通知が 1 つでも来た (シェルが中身を別々に処理した。<see cref="MarkChildNotice"/>)。</summary>
        public bool ChildNotices { get; set; }
    }

    private readonly Slot[] _slots;
    private readonly string? _newParent;
    private readonly bool _newFolder;
    private readonly Readers _readers;
    private long _readTicks;
    private long _preReadTicks;
    private long _afterReturnTicks;

    private UndoCapture(Slot[] slots, string? newParent, bool newFolder, Readers? readers)
    {
        _slots = slots;
        _newParent = newParent;
        _newFolder = newFolder;
        _readers = readers ?? Readers.Default;
    }

    /// <summary>名前の変更・削除: 積む元のパスの並び (結果は同じ並びで返す)。</summary>
    public static UndoCapture ForItems(IReadOnlyList<string> sources, Readers? readers = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return new UndoCapture(sources.Select(s => new Slot { Source = s }).ToArray(), null, false, readers);
    }

    /// <summary>新しいフォルダー / ファイル: 求めた親フォルダーと種類 (元の項目は無い)。</summary>
    public static UndoCapture ForNew(string parentDir, bool folder, Readers? readers = null)
    {
        ArgumentNullException.ThrowIfNull(parentDir);
        return new UndoCapture(new[] { new Slot() }, parentDir, folder, readers);
    }

    /// <summary>
    /// <paramref name="keep"/> の位置の項目だけを持つ控え (削除の見直しが外した項目を除く)。操作の前に読んだ値は引き継ぐ。
    /// </summary>
    public UndoCapture Subset(IReadOnlyList<int> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        var slots = keep.Select(i => new Slot
        {
            Source = _slots[i].Source, SourceId = _slots[i].SourceId, SourceIsDirectory = _slots[i].SourceIsDirectory, BeforeParent = _slots[i].BeforeParent,
        }).ToArray();
        return new UndoCapture(slots, _newParent, _newFolder, _readers) { _preReadTicks = _preReadTicks, Log = Log };
    }

    /// <summary>項目ごとの控え (並びは積んだ順)。</summary>
    public IReadOnlyList<Slot> Slots => _slots;

    /// <summary>読みの例外を WARN で 1 行書く先 (作る側が設定する。null なら書かない。通しのレビュー W3)。動きは変えない。</summary>
    public AppLog? Log { get; set; }


    /// <summary>通知の中の読み取り (結果の項目・直下の名前) に使った時間の合計 (計測用)。</summary>
    public TimeSpan NoticeReadTime => TicksToTime(Volatile.Read(ref _readTicks));

    /// <summary>操作の前の読み取り (元の項目・前のパスの親) に使った時間 (計測用)。</summary>
    public TimeSpan PreReadTime => TicksToTime(Volatile.Read(ref _preReadTicks));

    /// <summary>操作が返った直後の読み取り (<see cref="ReadAfterReturn"/>) に使った時間 (計測用)。</summary>
    public TimeSpan AfterReturnReadTime => TicksToTime(Volatile.Read(ref _afterReturnTicks));

    /// <summary>
    /// 積んだ項目の通知でなかった通知 (<see cref="OnPost"/> が null を返した物) の元のパスが、積んだ項目のどれかの下 (区切りの境で見る。大文字と小文字は畳む) なら、
    /// その席に <see cref="Slot.ChildNotices"/> を立てて true (設計書 6.2: 同じボリュームとして扱った項目の下に中の項目の通知が来たら、またぐ場合と同じに読み直す)。投げない。
    /// </summary>
    public bool MarkChildNotice(string? source)
    {
        if (source is null)
        {
            return false;
        }
        var marked = false;
        foreach (var slot in _slots)
        {
            if (slot.Source is { } top && source.StartsWith(top.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                slot.ChildNotices = true;
                marked = true;
            }
        }
        return marked;
    }

    /// <summary>
    /// 操作 (<c>PerformOperations</c>) が返った (か、例外を出した) 直後に、同じスレッドの上で呼ぶ (貼り付けの移動。設計書 6.2):
    /// 1) 全部の項目の元のパスを読む (<see cref="Slot.SourceAfterReturn"/>。「元のパスが無い」は、ここで読んだ物で見る)。
    /// 2) <paramref name="reread"/> が true の項目のうち、成功の通知で結果のパスがあり、通知の中でフォルダー (再解析点でない、番号あり) と読めた物だけ、
    ///    結果の項目を読み直し (<see cref="Slot.AfterReturn"/>)、番号が通知の中の番号と同じ・フォルダー・再解析点でないときだけ、直下の名前を読む
    ///    (<see cref="Slot.ChildNamesAfterReturn"/>)。
    /// 全体で <paramref name="limit"/> まで (過ぎた物は時間切れ・取れない)。投げない (読めなかった物は「見に行けなかった」)。
    /// </summary>
    public void ReadAfterReturn(Func<int, bool> reread, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(reread);
        var start = Stopwatch.GetTimestamp();
        var deadline = DeadlineAfter(limit);
        try
        {
            var sources = new List<string>();
            var sourceAt = new List<int>();
            for (var s = 0; s < _slots.Length; s++)
            {
                if (_slots[s].Source is { } source)
                {
                    sources.Add(source);
                    sourceAt.Add(s);
                }
            }
            var sourceReads = SafeBatch(sources, RemainingUntil(deadline));
            for (var n = 0; n < sourceAt.Count; n++)
            {
                _slots[sourceAt[n]].SourceAfterReturn = sourceReads[n];
            }

            var folders = new List<int>();
            for (var s = 0; s < _slots.Length; s++)
            {
                var slot = _slots[s];
                if (slot.Succeeded && slot.Result is not null
                    && slot.InNotice is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: not null }
                    && reread(s))
                {
                    folders.Add(s);
                }
            }
            if (folders.Count == 0)
            {
                return;
            }
            var again = SafeBatch(folders.Select(s => _slots[s].Result!).ToArray(), RemainingUntil(deadline));
            var namesAt = new List<int>();
            for (var n = 0; n < folders.Count; n++)
            {
                var slot = _slots[folders[n]];
                slot.AfterReturn = again[n];
                if (again[n] is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } id } && id == slot.InNotice!.Value.Id)
                {
                    namesAt.Add(folders[n]);
                }
            }
            if (namesAt.Count == 0)
            {
                return;
            }
            var remaining = RemainingUntil(deadline);
            var names = remaining <= TimeSpan.Zero
                ? new string?[namesAt.Count]
                : UndoStat.ReadEach(namesAt.Select(s => _slots[s].Result!).ToArray(), remaining, _readers.ChildNames, (string?)null, (string?)null);
            for (var n = 0; n < namesAt.Count; n++)
            {
                _slots[namesAt[n]].ChildNamesAfterReturn = names[n];
            }
        }
#pragma warning disable CA1031 // 読めなかった物は「見に行けなかった」・「取れない」のまま (記録に入れない側)
        catch (Exception ex)
        {
            Log?.Warn(Module, $"操作のあとの控えの読みに失敗しました。読めなかった項目は記録に入りません ({ex.GetType().Name})");
        }
#pragma warning restore CA1031
        finally
        {
            Interlocked.Add(ref _afterReturnTicks, Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary>まとめて読む (<see cref="Readers.ReadBatch"/>)。残りが無い・投げた → 全部を時間切れ・見に行けなかった、にする。</summary>
    private UndoRead[] SafeBatch(IReadOnlyList<string> paths, TimeSpan limit)
    {
        if (paths.Count == 0)
        {
            return Array.Empty<UndoRead>();
        }
        if (limit <= TimeSpan.Zero)
        {
            return Enumerable.Repeat(UndoRead.TimedOut, paths.Count).ToArray();
        }
        try
        {
            return _readers.ReadBatch(paths, limit);
        }
#pragma warning disable CA1031 // 読めなければ「見に行けなかった」
        catch (Exception)
        {
            return Enumerable.Repeat(UndoRead.Unreachable, paths.Count).ToArray();
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// 貼り付けの移動の、<paramref name="index"/> の項目の結果が、求めと食い違わないか (Codex 3a Q3。<see cref="MovedItemAt"/> と、「着いた」の判定の両方が使う):
    /// 成功の通知と結果のパスがあり、通知の中の読みが「在る」・再解析点でない・番号あり。控えの元の番号 (<see cref="Slot.SourceId"/>) が求めの番号と同じ。
    /// 結果のボリュームが、求めの貼り付け先のボリュームと同じ。求めの上で同じボリュームの移動 (求めの元の番号のボリュームが貼り付け先と同じ) なら、結果の番号が求めの元の番号と
    /// 全部 (ボリューム・ファイルの番号・作成日時) 同じ。またぐ移動では、番号は変わるのが正しいので比べない。
    /// <paramref name="plannedSameVolume"/> は、呼ぶ側が決めた「同じボリュームの中の移動 (名前の付け替え)」か (ボリュームの番号が同じで、元の親と貼り付け先の
    /// 本当のパスの根が同じ。Codex 4 U8)。通知の中で読んだ結果の種類 (フォルダーかファイルか) は、操作の前に読んだ元の項目の種類と同じこと (Codex 4 U6)。
    /// </summary>
    public bool ResultMatchesRequest(int index, ItemId requestSourceId, ulong destinationVolume, bool plannedSameVolume)
    {
        var slot = _slots[index];
        if (!slot.Succeeded || slot.Result is null
            || slot.InNotice is not { Kind: UndoReadKind.Present, IsReparse: false, Id: { } id } read)
        {
            return false;
        }
        if (slot.SourceId is not { } sourceId || sourceId != requestSourceId)
        {
            return false;
        }
        if (slot.SourceIsDirectory is not { } sourceIsDirectory || read.IsDirectory != sourceIsDirectory)
        {
            return false;
        }
        if (id.Volume != destinationVolume)
        {
            return false;
        }
        return !plannedSameVolume || id == requestSourceId;
    }

    /// <summary>
    /// 貼り付けの移動の、<paramref name="index"/> の項目の記録の値 (設計書 5.2。満たさなければ null。結果が貼り付け先の直下かは、呼ぶ側が見る):
    /// 成功の通知、結果のパス、通知の中の読みが「在る」・番号あり・再解析点でない、前のパスの親の番号あり、操作の前に読んだ元の項目の番号あり、
    /// <b>返った直後に元のパスが「無い」(<c>Missing</c> だけ) と読めた</b>。
    /// 番号の突き合わせは <see cref="ResultMatchesRequest"/> (求めの番号と、求めの貼り付け先のボリュームで見る。Codex 3a Q3)。
    /// フォルダーの直下の名前: <paramref name="reread"/> (ボリュームをまたいだ、か、中の項目の通知が来た) なら、返った直後に読んだ値 (番号を読み直して、
    /// 通知の中の番号と同じだったときだけ在る)。そうでなければ通知の中の値。取れなければ null。
    /// </summary>
    public UndoItem? MovedItemAt(int index, bool reread, ItemId requestSourceId, ulong destinationVolume, bool plannedSameVolume)
    {
        if (!ResultMatchesRequest(index, requestSourceId, destinationVolume, plannedSameVolume))
        {
            return null;
        }
        var slot = _slots[index];
        if (slot.Source is null || slot.Result is null || slot.InNotice is not { Kind: UndoReadKind.Present, IsReparse: false, Id: { } id } read)
        {
            return null;
        }
        if (slot.BeforeParent is null)
        {
            return null;
        }
        if (slot.SourceAfterReturn is not { Kind: UndoReadKind.Missing })
        {
            // 途中で止まった移動・元の場所に別の物が現れた・見に行けなかった を、済んだ物として積まない
            return null;
        }
        string? childNames = null;
        if (read.IsDirectory)
        {
            childNames = reread ? slot.ChildNamesAfterReturn : slot.ChildNamesInNotice;
            if (childNames is null)
            {
                return null;
            }
            if (reread && slot.AfterReturn is { Kind: UndoReadKind.Present } after)
            {
                // 中身をあとで読んだフォルダーは、姿も返った直後の物にそろえる (番号は通知の中の物と同じと確かめてある)
                read = after;
            }
        }
        var stamp = new UndoStamp(id, read.IsDirectory, read.Size, read.Modified, childNames, null);
        return new UndoItem(slot.Source, slot.Result, stamp, slot.BeforeParent);
    }

    /// <summary>
    /// 操作の前に (同じスレッドの上で) 呼ぶ: 元の項目の番号と、前のパスの親フォルダーの番号を読む (設計書 6.2、Codex 1 回目 A・B・F)。
    /// 同じパスは 1 回だけ読み、全部を <see cref="Readers.ReadBatch"/> で <see cref="Readers.PreReadLimit"/> まで待つ。時間切れの物は「読めなかった」。
    /// </summary>
    public void ReadBeforeOperation()
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var paths = new List<string>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            int IndexOf(string p)
            {
                if (!index.TryGetValue(p, out var i))
                {
                    i = paths.Count;
                    paths.Add(p);
                    index[p] = i;
                }
                return i;
            }
            var wanted = new (int Source, int Parent)[_slots.Length];
            for (var s = 0; s < _slots.Length; s++)
            {
                var source = _slots[s].Source;
                var parent = source is null ? null : ParentOf(source);
                wanted[s] = (source is null ? -1 : IndexOf(source), string.IsNullOrEmpty(parent) ? -1 : IndexOf(parent));
            }
            if (paths.Count == 0)
            {
                return;
            }
            UndoRead[] reads;
            try
            {
                reads = _readers.ReadBatch(paths, _readers.PreReadLimit);
            }
#pragma warning disable CA1031 // 読めなければ「番号なし」= 記録に入れない
            catch (Exception ex)
            {
                Log?.Warn(Module, $"操作の前の控えの読みに失敗しました。この操作は記録に入りません ({ex.GetType().Name})");
                return;
            }
#pragma warning restore CA1031
            for (var s = 0; s < _slots.Length; s++)
            {
                var (src, par) = wanted[s];
                if (src >= 0 && reads[src] is { Kind: UndoReadKind.Present, Id: { } sourceId } sourceRead)
                {
                    _slots[s].SourceId = sourceId;
                    _slots[s].SourceIsDirectory = sourceRead.IsDirectory;
                }
                // 親が再解析点なら、番号は先を付け替えても変わらないので控えない (Codex 1 回目 B)
                if (par >= 0 && reads[par] is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false, Id: { } parentId })
                {
                    _slots[s].BeforeParent = parentId;
                }
            }
        }
        finally
        {
            Interlocked.Add(ref _preReadTicks, Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary>
    /// <c>Post…Item</c> の通知の中で呼ぶ。<paramref name="source"/> は通知の元の項目のパス (新規作成では使わない)、<paramref name="result"/> は結果の項目のパス
    /// (成功のときだけ渡す)。受け取った席を返す (積んだ項目の通知でなければ null: フォルダーの完全削除で来る中の項目の通知など)。
    /// 新規作成の席は、結果が求めた親の直下で、求めた種類の通知だけが使う (Codex 1 回目 I)。成功で結果のパスがあれば、その場で読む。投げない。
    /// </summary>
    public Slot? OnPost(string? source, int hresult, string? result)
    {
        if (_newParent is not null)
        {
            return OnPostNew(hresult, result);
        }
        var slot = Match(source);
        if (slot is null)
        {
            return null;
        }
        slot.Notified = true;
        slot.HResult = hresult;
        slot.Result = hresult >= 0 ? result : null;
        if (slot.Result is not null)
        {
            ReadInNotice(slot, slot.Result);
        }
        return slot;
    }

    private Slot? OnPostNew(int hresult, string? result)
    {
        var slot = _slots[0];
        if (slot.Notified)
        {
            return null;
        }
        // 失敗の通知と結果の無い通知は、席を使わない (操作の成否は ShellFileOps.NoticeTrail が、どの通知からも取る)
        if (hresult < 0 || result is null)
        {
            return null;
        }
        if (!IsRequestedParent(ParentOf(result)))
        {
            return null;
        }
        var read = ReadInNotice(slot, result);
        // 種類が違うと読めた通知は、席を使わずに捨てる (読めなかったときは種類が分からないので、席を使い、記録の値は作らない)
        if (read is { Kind: UndoReadKind.Present } r && r.IsDirectory != _newFolder)
        {
            slot.InNotice = null;
            slot.ChildNamesInNotice = null;
            return null;
        }
        slot.Notified = true;
        slot.HResult = hresult;
        slot.Result = result;
        return slot;
    }

    /// <summary>
    /// 新規作成の通知の結果の親が、求めた親か (Codex 2 回目 N6): 綴りが一字一句同じ (末尾の区切りは見ない) なら、そう。大文字と小文字だけ違うときは、
    /// 大文字と小文字を区別するフォルダーでは別の物でありうるので、両方を読み、どちらも在って番号が同じ (null でない) ときだけ、そう
    /// (打ったパスの大文字と小文字が実際の綴りと違うのは、ふつうに起きる)。読みは通知の中の読みの上限の中。それ以外は違う。
    /// </summary>
    private bool IsRequestedParent(string? parent)
    {
        if (parent is null || _newParent is null)
        {
            return false;
        }
        if (string.Equals(parent.TrimEnd('\\', '/'), _newParent.TrimEnd('\\', '/'), StringComparison.Ordinal))
        {
            return true;
        }
        if (!SamePath(parent, _newParent))
        {
            return false;
        }
        return ReadParentInNotice(_newParent) is { Kind: UndoReadKind.Present, Id: { } requested }
            && ReadParentInNotice(parent) is { Kind: UndoReadKind.Present, Id: { } reported }
            && requested == reported;
    }

    /// <summary>通知の中で親フォルダーを読む (<see cref="ReadInNotice"/> と同じ上限。席には書かない)。投げない。</summary>
    private UndoRead ReadParentInNotice(string path)
    {
        var start = Stopwatch.GetTimestamp();
        var deadline = start + NoticeBudgetTicks - Volatile.Read(ref _readTicks);
        var timedOut = false;
        try
        {
            var read = Bounded(() => _readers.Read(path), UndoRead.TimedOut, deadline);
            timedOut = read.Kind == UndoReadKind.TimedOut;
            return read;
        }
#pragma warning disable CA1031 // 通知の中から例外を出さない。読めなければ、同じフォルダーと確かめられない
        catch (Exception)
        {
            return UndoRead.Unreachable;
        }
#pragma warning restore CA1031
        finally
        {
            Interlocked.Add(ref _readTicks, Stopwatch.GetTimestamp() - start);
            if (timedOut || Stopwatch.GetTimestamp() >= deadline)
            {
                ExhaustNoticeBudget();
            }
        }
    }

    /// <summary>この操作の、通知の中の読みの上限 (Stopwatch の刻み)。</summary>
    private long NoticeBudgetTicks => _readers.NoticeReadBudget.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;

    /// <summary>
    /// 時間切れが 1 回起きたら、その操作の通知の中の読みの合計を上限まで進める (そのあとの読みは始めない。測った時間の合計が、待ちの早い戻りで上限に届かず、
    /// 次の読みが始まる、を防ぐ。通しのレビュー V2)。
    /// </summary>
    private void ExhaustNoticeBudget()
    {
        var budget = NoticeBudgetTicks;
        while (true)
        {
            var current = Volatile.Read(ref _readTicks);
            if (current >= budget || Interlocked.CompareExchange(ref _readTicks, budget, current) == current)
            {
                return;
            }
        }
    }

    /// <summary>通知の処理が途中で投げたとき (Codex 1 回目 J): その席を「控えなし」にする。</summary>
    public static void MarkUnstamped(Slot? slot)
    {
        if (slot is not null)
        {
            slot.InNotice = UndoRead.Unreachable;
            slot.ChildNamesInNotice = null;
        }
    }

    /// <summary>
    /// 通知の中の読み。1 回の操作の合計の上限 (<see cref="Readers.NoticeReadBudget"/>) の残りを、1 つずつの読みの上限にする。残りが無ければ読まない (時間切れ)。
    /// </summary>
    private UndoRead ReadInNotice(Slot slot, string result)
    {
        var start = Stopwatch.GetTimestamp();
        // この操作の合計の上限の残りが尽きる時刻 (Stopwatch の刻み)
        var deadline = start + NoticeBudgetTicks - Volatile.Read(ref _readTicks);
        var timedOut = false;
        try
        {
            var read = Bounded(() => _readers.Read(result), UndoRead.TimedOut, deadline);
            timedOut = read.Kind == UndoReadKind.TimedOut;
            slot.InNotice = read;
            slot.ChildNamesInNotice = null;
            // 再解析点はたどらない (直下の名前は先の中身を数えてしまう)。記録にも入らない
            if (read is { Kind: UndoReadKind.Present, IsDirectory: true, IsReparse: false })
            {
                slot.ChildNamesInNotice = Bounded(() => _readers.ChildNames(result), (string?)null, deadline);
            }
            return read;
        }
#pragma warning disable CA1031 // 通知の中から例外を出さない。読めなかった項目は「控えなし」= 記録に入れない
        catch (Exception)
        {
            slot.InNotice = UndoRead.Unreachable;
            slot.ChildNamesInNotice = null;
            return UndoRead.Unreachable;
        }
#pragma warning restore CA1031
        finally
        {
            Interlocked.Add(ref _readTicks, Stopwatch.GetTimestamp() - start);
            // 時間切れ (読みが時間切れを返した、か、期限を過ぎた。直下の名前の時間切れは null で返るので、時刻で見る) なら、残りの読みを始めない (V2)
            if (timedOut || Stopwatch.GetTimestamp() >= deadline)
            {
                ExhaustNoticeBudget();
            }
        }
    }

    /// <summary>
    /// <paramref name="read"/> を、<paramref name="deadline"/> (Stopwatch の時刻) まで待つ。残りが無い・待ちきれない → <paramref name="timedOut"/>。
    /// 待ちきれなかった読みは、終わり次第捨てる (止められない)。
    /// </summary>
    internal static T Bounded<T>(Func<T> read, T timedOut, long deadline)
    {
        var remaining = TicksToTime(deadline - Stopwatch.GetTimestamp());
        // 残りが 1 ms 未満なら始めない (Task.Wait はミリ秒未満を 0 に切り捨てるので、待てない読みを始めるだけ。通しのレビュー V2)
        if (remaining < TimeSpan.FromMilliseconds(1))
        {
            return timedOut;
        }
        var task = Task.Run(read);
        return task.Wait(remaining) ? task.Result : timedOut;
    }

    /// <summary>
    /// <paramref name="index"/> の項目の記録の値。設計書 5.2 の条件を全部満たしたときだけ (満たさなければ null):
    /// 成功の通知、結果のパス、読みが「在る」・番号あり・再解析点でない、フォルダーなら直下の名前あり、
    /// 新規作成なら結果が求めた親の直下で求めた種類、それ以外なら前のパスの親の番号あり、かつ操作の前に読んだ元の項目の番号と同じ (Codex 1 回目 A)。
    /// </summary>
    public UndoItem? ItemAt(int index)
    {
        var slot = _slots[index];
        if (!slot.Succeeded || slot.Result is null
            || slot.InNotice is not { Kind: UndoReadKind.Present, IsReparse: false, Id: { } id } read)
        {
            return null;
        }
        if (read.IsDirectory && slot.ChildNamesInNotice is null)
        {
            return null;
        }
        if (slot.Source is null)
        {
            if (read.IsDirectory != _newFolder || !SamePath(ParentOf(slot.Result), _newParent))
            {
                return null;
            }
        }
        else if (slot.BeforeParent is null || slot.SourceId is not { } sourceId || sourceId != id)
        {
            // 名前の変更・ごみ箱への出し入れでは番号も作成日時も変わらない。違えば、通知のあとに入れ替わった別の物を読んだ
            return null;
        }
        var stamp = new UndoStamp(id, read.IsDirectory, read.Size, read.Modified, read.IsDirectory ? slot.ChildNamesInNotice : null, null);
        return new UndoItem(slot.Source, slot.Result, stamp, slot.Source is null ? null : slot.BeforeParent);
    }

    /// <summary>
    /// 削除の結果: ごみ箱へ送れて記録の値を作れた項目と、成功の通知が来たのに記録の値を作れなかった数
    /// (ごみ箱の中の項目が null = 完全に消えた、または控えを読めなかった)。失敗の通知・通知の来ない項目は、どちらにも数えない。
    /// </summary>
    public (IReadOnlyList<UndoItem> Recycled, int NotRecycled) Recycled()
    {
        var recycled = new List<UndoItem>();
        var notRecycled = 0;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (!_slots[i].Succeeded)
            {
                continue;
            }
            if (ItemAt(i) is { } item)
            {
                recycled.Add(item);
            }
            else
            {
                notRecycled++;
            }
        }
        return (recycled, notRecycled);
    }

    /// <summary>
    /// 通知の元の項目に当たる、まだ通知を受けていない控え (Codex 1 回目 E)。末尾の区切りは見ない。
    /// まず一字一句同じパス。無ければ、大文字と小文字を畳んで当たる控えが全部で<b>ちょうど 1 つ</b>のときだけ、それ (2 つ以上なら、どれにも当てない)。
    /// </summary>
    private Slot? Match(string? source) => MatchOne(_slots, source, s => s.Source, s => s.Notified);

    /// <summary>
    /// 通知の元のパスに当たる、まだ通知を受けていない席 (<see cref="Match"/> の決まり。戻す操作の通知 (<c>ShellUndo</c>) も、この関数を使う)。
    /// 末尾の区切りは見ない。まず一字一句同じパス。無ければ、大文字と小文字を畳んで当たる席が全部で<b>ちょうど 1 つ</b>のときだけ、それ (2 つ以上なら、どれにも当てない)。
    /// </summary>
    internal static T? MatchOne<T>(IReadOnlyList<T> slots, string? source, Func<T, string?> pathOf, Func<T, bool> notified)
        where T : class
    {
        if (source is null)
        {
            return null;
        }
        var key = source.TrimEnd('\\', '/');
        foreach (var slot in slots)
        {
            if (!notified(slot) && pathOf(slot) is { } path && string.Equals(path.TrimEnd('\\', '/'), key, StringComparison.Ordinal))
            {
                return slot;
            }
        }
        T? only = null;
        foreach (var slot in slots)
        {
            if (SamePath(pathOf(slot), source))
            {
                if (only is not null)
                {
                    return null;
                }
                only = slot;
            }
        }
        return only is not null && !notified(only) ? only : null;
    }

    /// <summary>今から <paramref name="limit"/> のちの時刻 (Stopwatch の刻み。<see cref="Bounded"/> の期限に渡す)。</summary>
    internal static long DeadlineAfter(TimeSpan limit) =>
        Stopwatch.GetTimestamp() + (limit.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond);

    /// <summary><paramref name="deadline"/> (Stopwatch の時刻) までの残り。過ぎていれば 0。</summary>
    internal static TimeSpan RemainingUntil(long deadline)
    {
        var remaining = TicksToTime(deadline - Stopwatch.GetTimestamp());
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private static TimeSpan TicksToTime(long ticks) => TimeSpan.FromTicks(ticks * TimeSpan.TicksPerSecond / Stopwatch.Frequency);

    private static string? ParentOf(string path)
    {
        try
        {
            return Path.GetDirectoryName(path.TrimEnd('\\', '/'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static bool SamePath(string? a, string? b) =>
        a is not null && b is not null
        && string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
