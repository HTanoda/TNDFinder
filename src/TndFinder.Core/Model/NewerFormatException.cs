namespace TndFinder.Core.Model;

/// <summary>
/// データ (workspace.db / snapshots.db の <c>user_version</c>、作業場の JSON の <c>SchemaVersion</c>) が、このアプリより新しい版で作られている
/// (Task 6 A7)。壊れた物と同じ扱いで退避・作り直し・上書きをしてはいけない (古いインストーラーを入れ直したときに作業場が消える)。
/// 起動は、データに触らずに <see cref="UserText"/> を出してやめる。
/// </summary>
public sealed class NewerFormatException : InvalidOperationException
{
    /// <summary>利用者に見せる文。</summary>
    public const string UserMessage = "このデータは、より新しい版の TND Finder で作られています。新しい版をインストールし直してください。";

    public NewerFormatException(string what, long found, long supported)
        : base($"{what} は新しい版の形式です (形式 {found}、この版が読めるのは {supported} まで)")
    {
        What = what;
        Found = found;
        Supported = supported;
    }

    /// <summary>どのデータか (ファイル名など。パスは入れない)。</summary>
    public string What { get; }

    /// <summary>
    /// 起動をやめるときに見せる文 (最終レビュー A の FA5)。どのファイルか分かるとき (<see cref="What"/> が「xxx.db」で始まる) は、
    /// 心当たりが無いとき (頭だけが壊れた場合など) に先へ進む方法を足す。消させない (別の名前に変える)。ファイル名だけで、パスは書かない。
    /// </summary>
    public string UserText
    {
        get
        {
            var file = FileName(What);
            return file is null
                ? UserMessage
                : $"{UserMessage}心当たりが無いときは、データ フォルダーの {file} を別の名前に変えてから起動してください (消さないでください)。";
        }
    }

    private static string? FileName(string what)
    {
        var head = what.Split(' ', 2)[0];
        return head.EndsWith(".db", StringComparison.OrdinalIgnoreCase) && head.Length > 3 ? head : null;
    }

    public long Found { get; }

    public long Supported { get; }
}
