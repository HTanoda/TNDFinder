namespace TndFinder.Core.Paths;

/// <summary>
/// ペインの「＋」(新しいフォルダー / ファイル) の作り先の確かめ (feedback-3 Task 2 の修正 S3)。開いたときのフォルダーと、確定のときのフォルダーが
/// 同じでなければ作らない (小窓を開いたまま、命令・見張りの知らせなどでタブが別のフォルダーへ移った場合に、利用者が見ていない場所へ作らない)。
/// </summary>
public static class NewItemTarget
{
    /// <summary>
    /// 同じフォルダーか (大文字と小文字を区別しない。末尾の区切りは無視)。どちらかが null・空なら false (作らない側に倒す)。
    /// </summary>
    public static bool SameFolder(string? openedIn, string? now)
    {
        if (string.IsNullOrEmpty(openedIn) || string.IsNullOrEmpty(now))
        {
            return false;
        }
        return string.Equals(Trim(openedIn), Trim(now), StringComparison.OrdinalIgnoreCase);
    }

    private static string Trim(string path) => path.Length > 3 ? path.TrimEnd('\\', '/') : path;
}
