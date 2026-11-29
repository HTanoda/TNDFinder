namespace TndFinder.Core.Paths;

public enum KnownFolderKind
{
    Desktop,
    Downloads,
    Documents,
    Pictures,
    Music,
    Videos,
}

/// <summary>
/// 既知フォルダー (デスクトップ・ダウンロード・ドキュメント・ピクチャ・ミュージック・ビデオ) の実パスの表。
/// 引くのは文字列の比較だけで、フォルダーそのものには触れない (リダイレクト先が届かない共有でも止まらない)。
/// </summary>
public sealed class KnownFolderTable
{
    private readonly Dictionary<string, KnownFolderKind> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _parents = new(StringComparer.OrdinalIgnoreCase);

    public static KnownFolderTable Empty { get; } = new(Array.Empty<(KnownFolderKind Kind, string Path)>());

    /// <summary>同じパスが複数の種類にあれば、先の物を採る。空のパスは無視する。</summary>
    public KnownFolderTable(IEnumerable<(KnownFolderKind Kind, string Path)> entries)
    {
        foreach (var (kind, path) in entries)
        {
            var key = PathNormalizer.Normalize(path, null);
            if (key.Length == 0)
            {
                continue;
            }
            _byPath.TryAdd(key, kind);
            if (PathNormalizer.ParentOf(key) is { } parent)
            {
                _parents.Add(parent);
            }
        }
    }

    /// <summary>正規化 (大文字小文字・末尾の区切りを無視) したパスが表のどれかと一致すれば、その種類。</summary>
    public KnownFolderKind? Find(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        return _byPath.TryGetValue(PathNormalizer.Normalize(path, null), out var kind) ? kind : null;
    }

    /// <summary>表のどれかの親フォルダーが <paramref name="folder"/> か (一覧の行を 1 つずつ引く前のふるい)。</summary>
    public bool HasChildOf(string? folder)
    {
        return !string.IsNullOrWhiteSpace(folder) && _parents.Contains(PathNormalizer.Normalize(folder, null));
    }
}
