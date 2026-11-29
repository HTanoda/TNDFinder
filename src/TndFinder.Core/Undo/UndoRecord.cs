namespace TndFinder.Core.Undo;

/// <summary>操作の種類。NewFile と Copy は 0.3.0 では戻さない (名前の表示と印のために残す)。</summary>
public enum UndoKind { Rename, Recycle, Move, NewFolder, NewFile, Copy, Marker }

/// <summary>戻せない操作の印の理由。</summary>
public enum MarkerReason { PermanentDelete, NewFile, ShellPaste, NothingRecorded, Unconfirmed, Drop, Drag, Properties, ShellMenu }

/// <summary>物の番号 (ボリューム、ファイル番号)。作成日時も「同じ物」の見方に入れる (設計書 6.1)。</summary>
public readonly record struct ItemId(ulong Volume, UInt128 File, DateTimeOffset Created);

/// <summary>
/// 戻す前に見比べる控え。<paramref name="ChildNames"/> は直下の名前の集まりのハッシュ、
/// <paramref name="Tree"/> は下の全部の指紋。ファイルは両方 null。
/// </summary>
public sealed record UndoStamp(ItemId Id, bool IsDirectory, long Size, DateTimeOffset Modified, string? ChildNames, string? Tree)
{
    /// <summary>空のフォルダーの <see cref="ChildNames"/>。空でないフォルダーは「個数:ハッシュ」の形なので、ぶつからない。</summary>
    public const string EmptyChildNames = "0";
}

/// <summary>記録の項目 1 つ。操作の前のパス (新規作成では無い)、操作の後のパス、控え、前の親フォルダーの番号。</summary>
public sealed record UndoItem(string? Before, string After, UndoStamp Stamp, ItemId? BeforeParent);

/// <summary>履歴の 1 件。印 (<see cref="UndoKind.Marker"/>) のときは <see cref="Items"/> が空で、<see cref="Marker"/> に理由が入る。</summary>
public sealed record UndoRecord(
    Guid Id,
    UndoKind Kind,
    IReadOnlyList<UndoItem> Items,
    int NotUndoable,
    string? FirstName,
    MarkerReason? Marker)
{
    /// <summary>戻せない操作の印を作る。</summary>
    public static UndoRecord MarkerOf(MarkerReason reason, string? firstName = null, int count = 0) =>
        new(Guid.NewGuid(), UndoKind.Marker, Array.Empty<UndoItem>(), count, firstName, reason);
}
