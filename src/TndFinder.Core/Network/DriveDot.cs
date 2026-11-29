namespace TndFinder.Core.Network;

/// <summary>ドライブのボタンに付ける接続の丸の種類 (設計書 5.2)。</summary>
public enum DotKind
{
    /// <summary>丸を出さない (ローカルのドライブ、まだ確かめていないネットワーク)。</summary>
    None,

    /// <summary>接続中: ok の塗り。</summary>
    Ok,

    /// <summary>再接続中: Caution の塗り。</summary>
    Caution,

    /// <summary>切断中: text-3 の輪郭だけ。</summary>
    Outline,
}

public static class DriveDot
{
    /// <summary>
    /// ローカルのドライブには丸を付けない。未確認のネットワーク ドライブにも出さない (起動直後に全部が切断中に見えないように)。
    /// </summary>
    public static DotKind Of(bool isNetwork, DriveState state)
    {
        if (!isNetwork)
        {
            return DotKind.None;
        }
        return state switch
        {
            DriveState.Connected => DotKind.Ok,
            DriveState.Reconnecting => DotKind.Caution,
            DriveState.Disconnected => DotKind.Outline,
            _ => DotKind.None,
        };
    }
}
