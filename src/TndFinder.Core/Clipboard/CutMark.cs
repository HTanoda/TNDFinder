namespace TndFinder.Core.Clipboard;

/// <summary>開かずに読んだクリップボードの値。default = 読めない (Sequence 0)。</summary>
public readonly record struct ClipboardStamp(uint Sequence, nint Owner, bool OwnerInThisProcess, bool HasShellItems);

/// <summary>切り取りの印 (不変)。パスは OrdinalIgnoreCase で持つ。</summary>
public sealed class CutMark
{
    private readonly HashSet<string> _paths;

    public CutMark(IEnumerable<string> paths, uint sequence, nint owner)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        Sequence = sequence;
        Owner = owner;
    }

    private CutMark(HashSet<string> paths, uint sequence, nint owner)
    {
        _paths = paths;
        Sequence = sequence;
        Owner = owner;
    }

    public uint Sequence { get; }

    public nint Owner { get; }

    public int Count => _paths.Count;

    public bool Contains(string path) => path is not null && _paths.Contains(path);

    /// <summary>番号だけ進めた印を返す (パスの集まりは使い回す)。</summary>
    public CutMark WithSequence(uint sequence) => new(_paths, sequence, Owner);
}

/// <summary>印を動かす出来事 (設計書 4.2 の入口)。</summary>
public enum ClipboardEvent
{
    /// <summary>Ctrl+X の verb が成功を返した。</summary>
    CutSucceeded,

    /// <summary>Ctrl+C の verb が成功を返した。</summary>
    CopySucceeded,

    /// <summary>Ctrl+X / Ctrl+C の verb が失敗・取りやめ・例外で終わった。</summary>
    VerbFailed,

    /// <summary>右クリックのシェルの項目「切り取り」(verb <c>cut</c>) のあと。</summary>
    MenuCut,

    /// <summary>右クリックのシェルの項目「コピー」(verb <c>copy</c>) のあと。</summary>
    MenuCopy,

    /// <summary>右クリックのシェルの項目「貼り付け」(verb <c>paste</c> / <c>pastelink</c>) のあと。</summary>
    MenuPaste,

    /// <summary>右クリックの、ほかのシェルの項目 (verb が null を含む) のあと。</summary>
    MenuOther,

    /// <summary>クリップボードが変わった知らせ (WM_CLIPBOARDUPDATE)。</summary>
    ClipboardUpdated,

    /// <summary>貼り付け (Ctrl+V、どの道でも) が終わった。</summary>
    PasteFinished,

    /// <summary>自前の移動のあと、クリップボードを空にする口が「空にした」を返した。</summary>
    Emptied,
}

/// <summary>切り取りの印の判定 (純粋な関数。クリップボードには触れない)。</summary>
public static class CutMarkCheck
{
    /// <summary>「進んだ」= 前の番号か今の番号が読めなかった、または番号が違う。</summary>
    private static bool Advanced(uint before, ClipboardStamp now) =>
        before == 0 || now.Sequence == 0 || now.Sequence != before;

    /// <summary>設計書 4.2 の「印を付ける」の条件。</summary>
    public static bool CanMark(uint before, ClipboardStamp now, IReadOnlyList<string>? paths) =>
        before != 0
        && now.Sequence != 0
        && now.Sequence != before
        && now.HasShellItems
        && (now.Owner == 0 || now.OwnerInThisProcess)
        && paths is { Count: > 0 };

    /// <summary>設計書 4.2 の「見直す」。残すなら印 (番号を進めた物のことが在る)、消すなら null。</summary>
    public static CutMark? Review(CutMark? mark, ClipboardStamp now)
    {
        if (mark is null || now.Sequence == 0)
        {
            return null;
        }
        if (now.Sequence == mark.Sequence)
        {
            return mark;
        }
        if (mark.Owner != 0 && now.Owner == mark.Owner && now.HasShellItems)
        {
            return mark.WithSequence(now.Sequence);
        }
        return null;
    }

    /// <summary>
    /// 設計書 4.2 の入口の表。次の印を返す (null = 印なし)。右クリックの切り取り・コピーは、付けられなければ進んでいなくても前の印を消す
    /// (シェルがあとから置く作りだった場合に、もう切り取っていない前の項目が薄いまま残らないように。設計書 4.2 の表の下の理由)。
    /// </summary>
    public static CutMark? Next(CutMark? current, ClipboardEvent ev, uint before, ClipboardStamp now, IReadOnlyList<string>? paths)
    {
        switch (ev)
        {
            case ClipboardEvent.CutSucceeded:
                if (CanMark(before, now, paths))
                {
                    return new CutMark(paths!, now.Sequence, now.Owner);
                }
                return Advanced(before, now) ? null : Review(current, now);
            case ClipboardEvent.MenuCut:
                if (CanMark(before, now, paths))
                {
                    return new CutMark(paths!, now.Sequence, now.Owner);
                }
                return null;
            case ClipboardEvent.CopySucceeded:
            case ClipboardEvent.MenuCopy:
            case ClipboardEvent.Emptied:
                return null;
            case ClipboardEvent.VerbFailed:
            case ClipboardEvent.MenuOther:
                return Advanced(before, now) ? null : Review(current, now);
            default:
                return Review(current, now);
        }
    }

    /// <summary>この出来事で、値を読む必要が在るか (印が無く、付ける出来事でもなければ false)。</summary>
    public static bool NeedsStamp(CutMark? current, ClipboardEvent ev) => ev switch
    {
        ClipboardEvent.CutSucceeded or ClipboardEvent.MenuCut => true,
        ClipboardEvent.CopySucceeded or ClipboardEvent.MenuCopy or ClipboardEvent.Emptied => false,
        _ => current is not null,
    };
}
