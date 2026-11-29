namespace TndFinder.Core.Undo;

/// <summary>1 つのパスを読んだ結果の種類。</summary>
public enum UndoReadKind { Present, Missing, PathMissing, Unreachable, TimedOut }

/// <summary>
/// 1 つのパスを読んだ結果。<paramref name="StoredName"/> は親フォルダーに記されている綴り。
/// <paramref name="Error"/> は見に行けなかったときの Win32 のエラーの番号 (<see cref="UndoReadKind.Unreachable"/> のときだけ 0 以外になりうる)。
/// 読み取りの側はログを書かないので、呼ぶ側がこの番号をログに書く (設計書 6.1)。
/// </summary>
public readonly record struct UndoRead(
    UndoReadKind Kind, bool IsDirectory, bool IsReparse, long Size, DateTimeOffset Modified, ItemId? Id, string? StoredName, int Error = 0)
{
    public static UndoRead Missing => new(UndoReadKind.Missing, false, false, 0, default, null, null);
    public static UndoRead PathMissing => new(UndoReadKind.PathMissing, false, false, 0, default, null, null);
    public static UndoRead Unreachable => new(UndoReadKind.Unreachable, false, false, 0, default, null, null);
    public static UndoRead TimedOut => new(UndoReadKind.TimedOut, false, false, 0, default, null, null);

    /// <summary>見に行けなかった (Win32 のエラーの番号つき)。</summary>
    public static UndoRead UnreachableWith(int error) => new(UndoReadKind.Unreachable, false, false, 0, default, null, null, error);
}

/// <summary>戻す直前に、項目 1 つについて読んだ物 (設計書 6.3)。</summary>
public sealed record UndoNow(
    UndoRead After,
    UndoRead? Before,
    UndoRead? BeforeParent,
    bool? AncestorReachable,
    string? ChildNames,
    bool ChildNamesFailed,
    string? Tree,
    bool TreeFailed,
    bool? Recyclable);

/// <summary>項目 1 つの結論。</summary>
public enum UndoVerdict { Go, Gone, Replaced, Changed, NotEmpty, Blocked, ParentGone, ParentReplaced, NotRecyclable, Unverifiable }

/// <summary>記録全体の結論 (設計書 6.4)。</summary>
public enum UndoOutcome { Proceed, NothingToUndo, KeepUnverifiable, DropUnverifiable }

public sealed record UndoDecision(UndoOutcome Outcome, IReadOnlyList<int> Go, IReadOnlyList<UndoVerdict> Verdicts);

public static class UndoCheck
{
    /// <summary>
    /// 項目 1 つの結論。設計書 6.3 の表を上から順に見て、最初に外れた行の結論を返す。
    /// 見に行けなかった行に当たったら、その行で <see cref="UndoVerdict.Unverifiable"/>。
    /// </summary>
    public static UndoVerdict Judge(UndoKind kind, UndoItem item, UndoNow now)
    {
        if (kind == UndoKind.Marker)
            return UndoVerdict.Go;

        // 後のパス
        switch (now.After.Kind)
        {
            case UndoReadKind.Missing:
                return UndoVerdict.Gone;
            case UndoReadKind.PathMissing:
                return now.AncestorReachable == true ? UndoVerdict.Gone : UndoVerdict.Unverifiable;
            case UndoReadKind.Unreachable:
            case UndoReadKind.TimedOut:
                return UndoVerdict.Unverifiable;
        }

        // 後のパスの物の番号
        if (now.After.Id is not { } afterId)
            return UndoVerdict.Unverifiable;
        if (afterId != item.Stamp.Id)
            return UndoVerdict.Replaced;
        // 控えは再解析点でない物だけ。今が再解析点なら、同じ番号でも中身の行き先が変わりうる (Codex 1 回目 B)
        if (now.After.IsReparse)
            return UndoVerdict.Changed;
        // 控えの種類 (ファイル / フォルダー) と今の種類が食い違えば、別の物
        if (item.Stamp.IsDirectory != now.After.IsDirectory)
            return UndoVerdict.Replaced;

        // 大きさと更新日時 (ファイル)、直下の名前の集まり・下の全部の指紋 (フォルダー)
        var stamp = item.Stamp;
        // 直下の名前で確かめる種類 (コピー・新しいファイルは下の全部の指紋で確かめる) で、フォルダーの控えに直下の名前が無い記録は、
        // 確かめられない (新しいフォルダーでも、今が空なだけで通さない。Codex 2 回目 N11)
        if (stamp.IsDirectory && stamp.ChildNames is null && kind is not (UndoKind.Copy or UndoKind.NewFile))
            return UndoVerdict.Unverifiable;
        if (!stamp.IsDirectory)
        {
            if (now.After.Size != stamp.Size || now.After.Modified != stamp.Modified)
                return UndoVerdict.Changed;
        }
        else if (kind == UndoKind.NewFolder)
        {
            if (now.ChildNamesFailed || now.ChildNames is null)
                return UndoVerdict.Unverifiable;
            if (now.ChildNames != UndoStamp.EmptyChildNames)
                return UndoVerdict.NotEmpty;
        }
        else if (kind is UndoKind.Copy or UndoKind.NewFile)
        {
            if (now.TreeFailed || now.Tree is null)
                return UndoVerdict.Unverifiable;
            if (now.Tree != stamp.Tree)
                return UndoVerdict.Changed;
        }
        else
        {
            // 記録の側に値が無いときも、「変わっている」と言い切らない (Codex 1 回目 G)
            if (now.ChildNamesFailed || now.ChildNames is null || stamp.ChildNames is null)
                return UndoVerdict.Unverifiable;
            if (now.ChildNames != stamp.ChildNames)
                return UndoVerdict.Changed;
        }

        // ごみ箱へ送る種類 (0.3.0 の製品からは呼ばれない)
        if (kind is UndoKind.Copy or UndoKind.NewFile)
        {
            if (now.Recyclable is null)
                return UndoVerdict.Unverifiable;
            if (now.Recyclable == false)
                return UndoVerdict.NotRecyclable;
        }

        // 作ったフォルダーの戻しは、前のパスも親も見ない
        if (kind is UndoKind.NewFolder or UndoKind.Copy or UndoKind.NewFile)
            return UndoVerdict.Go;

        // 前のパスを持つ種類 (Rename・Recycle・Move): 読みや控えが渡されていなければ、確かめられない (開いたまま通さない)
        if (item.Before is null || item.BeforeParent is null || now.Before is null || now.BeforeParent is null)
            return UndoVerdict.Unverifiable;

        // 前のパス
        {
            var before = now.Before.Value;
            switch (before.Kind)
            {
                case UndoReadKind.Unreachable:
                case UndoReadKind.TimedOut:
                    return UndoVerdict.Unverifiable;
                case UndoReadKind.PathMissing:
                    // 前のパスの途中のフォルダーが無いのに、親が在ると読めた: 2 つの読みが食い違う (Codex 1 回目 C)。
                    // 親が無いときは、下の親の行で ParentGone か Unverifiable
                    if (now.BeforeParent.Value.Kind == UndoReadKind.Present)
                        return UndoVerdict.Unverifiable;
                    break;
                case UndoReadKind.Present:
                    // 大文字と小文字だけの名前の変更の候補で、見比べる証拠が欠けていれば言い切らない (Codex 1 回目 G)
                    if (kind == UndoKind.Rename && IsCaseOnlyRename(item) && (before.Id is null || before.StoredName is null))
                        return UndoVerdict.Unverifiable;
                    if (!IsFreeByCaseOnlyRename(kind, item, before, afterId))
                        return UndoVerdict.Blocked;
                    break;
            }
        }

        // 前のパスの親
        {
            var parent = now.BeforeParent.Value;
            switch (parent.Kind)
            {
                case UndoReadKind.Missing:
                case UndoReadKind.PathMissing:
                    return now.AncestorReachable == true ? UndoVerdict.ParentGone : UndoVerdict.Unverifiable;
                case UndoReadKind.Unreachable:
                case UndoReadKind.TimedOut:
                    return UndoVerdict.Unverifiable;
                case UndoReadKind.Present:
                    if (!parent.IsDirectory)
                        return UndoVerdict.ParentReplaced;
                    if (parent.Id is not { } parentId)
                        return UndoVerdict.Unverifiable;
                    if (parentId != item.BeforeParent.Value)
                        return UndoVerdict.ParentReplaced;
                    // 再解析点の番号は、先を付け替えても変わらない (Codex 1 回目 B)
                    if (parent.IsReparse)
                        return UndoVerdict.ParentReplaced;
                    break;
            }
        }

        return UndoVerdict.Go;
    }

    /// <summary>設計書 6.4。<paramref name="now"/> は記録の項目と同じ並び。</summary>
    public static UndoDecision Decide(UndoRecord record, IReadOnlyList<UndoNow> now, bool unverifiableLastTime)
    {
        if (now.Count != record.Items.Count)
            throw new ArgumentException("now must have one entry per item", nameof(now));

        var verdicts = new UndoVerdict[now.Count];
        for (var i = 0; i < verdicts.Length; i++)
            verdicts[i] = Judge(record.Kind, record.Items[i], now[i]);

        if (verdicts.Contains(UndoVerdict.Unverifiable))
        {
            return new UndoDecision(
                unverifiableLastTime ? UndoOutcome.DropUnverifiable : UndoOutcome.KeepUnverifiable,
                Array.Empty<int>(), verdicts);
        }

        var go = Enumerable.Range(0, verdicts.Length).Where(i => verdicts[i] == UndoVerdict.Go).ToArray();
        return new UndoDecision(go.Length > 0 ? UndoOutcome.Proceed : UndoOutcome.NothingToUndo, go, verdicts);
    }

    /// <summary>名前の変更で、親が同じで、名前が大文字と小文字だけ違う。</summary>
    public static bool IsCaseOnlyRename(UndoItem item)
    {
        if (item.Before is null)
            return false;
        var beforeName = Path.GetFileName(item.Before);
        var afterName = Path.GetFileName(item.After);
        if (string.Equals(beforeName, afterName, StringComparison.Ordinal))
            return false;
        if (!string.Equals(beforeName, afterName, StringComparison.OrdinalIgnoreCase))
            return false;
        return string.Equals(Path.GetDirectoryName(item.Before), Path.GetDirectoryName(item.After), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 前のパスが在っても「空いている」とみなす場合 (設計書 6.3)。
    /// 名前の変更、大文字と小文字だけの違い、親フォルダーに記された綴りが後の名前と同じ、物の番号が後のパスと同じ。
    /// </summary>
    private static bool IsFreeByCaseOnlyRename(UndoKind kind, UndoItem item, UndoRead before, ItemId afterId) =>
        kind == UndoKind.Rename
        && IsCaseOnlyRename(item)
        && before.Id == afterId
        && string.Equals(before.StoredName, Path.GetFileName(item.After), StringComparison.Ordinal);
}
