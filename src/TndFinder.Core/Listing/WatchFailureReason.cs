using TndFinder.Core.Network;

namespace TndFinder.Core.Listing;

/// <summary>
/// フォルダーの見張りを作れなかったとき、そのフォルダーが「在る」「無い」「届かない」のどれかをログ用の短い文にする。
/// 存在確認の bool は失敗を false に潰して「無い」と「見に行けなかった」を区別できないので、例外を投げ分ける聞き方 (probe) を受け取る。
/// 「無い」と言われた (FileNotFound / DirectoryNotFound か、見つからないコード) ときだけが不在で、それ以外の例外は届かなかった扱い。
/// </summary>
public static class WatchFailureReason
{
    /// <summary>probe を 1 回呼んで、結果を文にする (パスは含めない)。probe は共有に届かないと長く止まりうるので、UI スレッドで呼ばない。</summary>
    public static string Describe(Func<FileAttributes> probe)
    {
        try
        {
            probe();
            return "フォルダーは在ります";
        }
        catch (Exception ex)
        {
            var code = Win32ErrorClassifier.CodeOf(ex);
            if (ex is FileNotFoundException or DirectoryNotFoundException
                || (code is int c && Win32ErrorClassifier.IsNotFound(c)))
            {
                return "フォルダーが見つかりません";
            }
            return code is int n ? $"届きません: コード {n}" : $"届きません: コード なし ({ex.GetType().Name})";
        }
    }
}
