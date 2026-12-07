using TndFinder.Core.Network;
using TndFinder.Core.Paths;

namespace TndFinder.Core.Listing;

/// <summary>見張りの種類 (<see cref="WatchPolicy.Decide"/>)。</summary>
public enum WatchKind
{
    /// <summary>見張らない (F5 と再接続時の読み直しに任せる)。</summary>
    None,

    /// <summary>ローカルの固定ドライブ。</summary>
    Local,

    /// <summary>ネットワーク (割り当て済みドライブ・UNC)。根が「つながっている」と分かっている間だけ。</summary>
    Remote,
}

/// <summary>
/// フォルダーの変更を <c>FileSystemWatcher</c> で見張るかの判定 (純粋関数)。
/// <list type="bullet">
/// <item>ドライブ文字で始まる実パスで、そのドライブが <see cref="DriveType.Fixed"/> → <see cref="WatchKind.Local"/>
/// (根の状態も設定も見ない)。</item>
/// <item>ドライブが <see cref="DriveType.Network"/>、または UNC (<c>\\server\share\...</c>) → 設定 (<c>Network.WatchRemoteFolders</c>) が
/// オンで、その根が <see cref="DriveState.Connected"/> のときだけ <see cref="WatchKind.Remote"/>。切断・再接続中・まだ調べていない
/// (<see cref="DriveState.Unknown"/>) は見張らない (止まった共有で見張りの作成が詰まるのを避ける。つながったと分かってから付ける)。</item>
/// <item>リムーバブル・光学ドライブ・特別な場所 (PC、デスクトップなどのシェルの名前空間、<c>::{CLSID}</c>)・<c>\\?\</c> / <c>\\.\</c> の付いたパス・
/// 種類の分からないドライブは見張らない (リムーバブルは抜いたときに通知の後始末が要るため)。</item>
/// </list>
/// </summary>
public static class WatchPolicy
{
    /// <summary>
    /// <paramref name="driveTypeOf"/> はドライブのルート (<c>C:\</c>) を受け取り、種類を返す (分からなければ null。UNC では呼ばない)。
    /// <paramref name="rootStateOf"/> は根 (<c>K:\</c> / <c>\\server\share</c>) の接続状態を返す (ネットワークの根のときだけ呼ぶ)。
    /// どちらかが投げたら見張らない。
    /// </summary>
    public static WatchKind Decide(string path, Func<string, DriveType?> driveTypeOf, Func<string, DriveState> rootStateOf,
        bool watchRemoteFolders)
    {
        ArgumentNullException.ThrowIfNull(driveTypeOf);
        ArgumentNullException.ThrowIfNull(rootStateOf);
        var s = PathNormalizer.TrimPath(path);
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return WatchKind.None;
        }
        var kind = PathNormalizer.Classify(s);
        if (kind is not (PathKind.Absolute or PathKind.Unc) || PathNormalizer.RootOf(s) is not { } root)
        {
            return WatchKind.None;
        }
        try
        {
            if (kind == PathKind.Absolute)
            {
                var type = driveTypeOf(root);
                if (type == DriveType.Fixed)
                {
                    return WatchKind.Local;
                }
                if (type != DriveType.Network)
                {
                    return WatchKind.None;
                }
            }
            return watchRemoteFolders && rootStateOf(root) == DriveState.Connected ? WatchKind.Remote : WatchKind.None;
        }
        catch (Exception)
        {
            // 種類・状態を調べられない根は見張らない (読み直しは F5 に任せる)。
            return WatchKind.None;
        }
    }

    /// <summary><see cref="Decide"/> が <see cref="WatchKind.None"/> 以外か。</summary>
    public static bool ShouldWatch(string path, Func<string, DriveType?> driveTypeOf, Func<string, DriveState> rootStateOf,
        bool watchRemoteFolders) => Decide(path, driveTypeOf, rootStateOf, watchRemoteFolders) != WatchKind.None;
}
