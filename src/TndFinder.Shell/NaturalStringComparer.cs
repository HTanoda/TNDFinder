namespace TndFinder.Shell;

/// <summary>
/// エクスプローラーと同じ名前の並び (<c>StrCmpLogicalW</c>: 数字を数として比べ、大小を区別しない。「file2」が「file10」より前)。
/// スレッドに依存しない (どのスレッドから呼んでもよい)。null は空文字として扱う。
/// </summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Instance { get; } = new();

    private NaturalStringComparer()
    {
    }

    public int Compare(string? x, string? y) => NativeMethods.StrCmpLogicalW(x ?? string.Empty, y ?? string.Empty);
}
