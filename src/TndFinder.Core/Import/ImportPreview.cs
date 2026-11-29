namespace TndFinder.Core.Import;

/// <summary>UNC パスとドライブ文字パスのどちらに寄せて取り込むか。</summary>
public enum UncPolicy
{
    /// <summary>形の正規化だけ行い、UNC とドライブ文字の相互変換はしない。</summary>
    KeepAsIs,
    PreferLetter,
    PreferUnc,
}

/// <summary>
/// 取り込みの前に見せる件数と警告。件数は Import の結果と同じ数え方
/// (TabCount は配置されるタブ数で、search: のタブは ClosedTabCount 側に入る)。
/// </summary>
public sealed class ImportPreview
{
    public int GroupCount { get; init; }
    public int PaneCount { get; init; }
    public int TabCount { get; init; }
    public int FavoriteCount { get; init; }
    public int ClosedTabCount { get; init; }
    /// <remarks>
    /// 文言には未加工のパス (業務フォルダー名を含みうる) が入る。画面に見せるためのもので、
    /// ログへは PathRedactor などで伏せずに書き出さないこと。
    /// </remarks>
    public List<string> Warnings { get; init; } = new();
}
