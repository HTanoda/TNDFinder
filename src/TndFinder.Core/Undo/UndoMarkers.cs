namespace TndFinder.Core.Undo;

/// <summary>印を入れない (ファイルを変えない) シェルの verb の表 (設計書 5.4)。</summary>
public static class UndoMarkers
{
    private static readonly HashSet<string> Harmless = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "opennewwindow", "opennewtab", "openas", "edit", "print", "copy", "cut",
        "copyaspath", "explore", "find", "runas", "pintohome", "pintohomefile",
    };

    /// <summary>ファイルを変えないと分かっている verb。大文字と小文字は区別しない。null・空は false。</summary>
    public static bool IsHarmlessVerb(string? verb) => !string.IsNullOrEmpty(verb) && Harmless.Contains(verb);
}
