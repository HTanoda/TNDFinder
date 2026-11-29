namespace TndFinder.Core.Paths;

/// <summary>
/// ドライブ文字とネットワーク共有 (UNC ルート) の対応表。
/// 保存データにはドライブ文字形式と UNC 形式の両方が現れるため、相互に変換できるようにする。
/// </summary>
public sealed class DriveMap
{
    private readonly Dictionary<char, string> _entries = new();

    public IReadOnlyDictionary<char, string> Entries => _entries;

    /// <summary>uncRoot は \\server\share 形式。末尾の \ は取り除く。</summary>
    public void Add(char letter, string uncRoot)
    {
        ArgumentNullException.ThrowIfNull(uncRoot);
        _entries[char.ToUpperInvariant(letter)] = uncRoot.TrimEnd('\\');
    }

    /// <summary>対応表にあるドライブ文字ルートを UNC に置き換える。無ければそのまま返す。</summary>
    public string ToUnc(string path)
    {
        if (path.Length >= 2 && path[1] == ':'
            && (path.Length == 2 || path[2] == '\\')
            && _entries.TryGetValue(char.ToUpperInvariant(path[0]), out var unc))
        {
            return unc + path.Substring(2);
        }
        return path;
    }

    /// <summary>対応表にある UNC ルートをドライブ文字に置き換える。無ければそのまま返す。</summary>
    public string ToLetter(string path)
    {
        foreach (var (letter, unc) in _entries)
        {
            if (path.StartsWith(unc, StringComparison.OrdinalIgnoreCase)
                && (path.Length == unc.Length || path[unc.Length] == '\\'))
            {
                return letter + ":" + path.Substring(unc.Length);
            }
        }
        return path;
    }
}
