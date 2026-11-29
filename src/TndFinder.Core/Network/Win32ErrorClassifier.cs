using System.ComponentModel;

namespace TndFinder.Core.Network;

/// <summary>
/// Win32 エラーコードの分類。切断 (共有に届かない) と、不在 (届いたが無いと言われた) を分ける。
/// 認証失敗 (1326) やアクセス拒否 (5) はどちらでもない — 共有は応答している。
/// 表は Task 1 の ProbeSpike の実機結果で補正する (本タスク時点で実機の切断ログは未取得)。
/// </summary>
public static class Win32ErrorClassifier
{
    private static readonly HashSet<int> DisconnectCodes = new()
    {
        51,   // ERROR_REM_NOT_LIST
        53,   // ERROR_BAD_NETPATH
        55,   // ERROR_DEV_NOT_EXIST
        59,   // ERROR_UNEXP_NET_ERR
        64,   // ERROR_NETNAME_DELETED
        67,   // ERROR_BAD_NET_NAME
        121,  // ERROR_SEM_TIMEOUT
        1203, // ERROR_NO_NET_OR_BAD_PATH
        1222, // ERROR_NO_NETWORK
        1231, // ERROR_NETWORK_UNREACHABLE
        1232, // ERROR_HOST_UNREACHABLE
        1311, // ERROR_NO_LOGON_SERVERS
    };

    private static readonly HashSet<int> NotFoundCodes = new()
    {
        2,   // ERROR_FILE_NOT_FOUND
        3,   // ERROR_PATH_NOT_FOUND
        267, // ERROR_DIRECTORY (フォルダー名が無効)
    };

    /// <summary>共有に届かないことを示すコードか。</summary>
    public static bool IsDisconnect(int code) => DisconnectCodes.Contains(code);

    /// <summary>届いたうえで「無い」と言われたコードか。</summary>
    public static bool IsNotFound(int code) => NotFoundCodes.Contains(code);

    /// <summary>例外が運ぶ Win32 コード。Win32Exception は NativeErrorCode、IOException は HResult の下位 16 ビット、それ以外は null。</summary>
    public static int? CodeOf(Exception ex) => ex switch
    {
        Win32Exception w => w.NativeErrorCode,
        IOException io => io.HResult & 0xFFFF,
        _ => null,
    };
}
