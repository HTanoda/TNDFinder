namespace TndFinder.Core.Network;

/// <summary>ドライブ (root) の接続状態。</summary>
public enum DriveState
{
    /// <summary>まだ一度も調べていない。</summary>
    Unknown,

    /// <summary>応答がある (パスが無いだけの場合も含む)。</summary>
    Connected,

    /// <summary>確かめられなかった、または切断系のエラーを見た。</summary>
    Disconnected,

    /// <summary>切断中の root を調べ直している最中 (画面の表示用の一時的な状態)。</summary>
    Reconnecting,
}

/// <summary>
/// root 1 つの状態の<b>写し</b>。<see cref="DriveHealthMonitor"/> が返したあとで変わることはない。
/// </summary>
public sealed class DriveRoot
{
    public DriveRoot(string root, bool isNetwork, DriveState state, DateTimeOffset lastProbe)
    {
        Root = root;
        IsNetwork = isNetwork;
        State = state;
        LastProbe = lastProbe;
    }

    /// <summary><c>K:\</c> または <c>\\server\share</c>。</summary>
    public string Root { get; }

    public bool IsNetwork { get; }

    public DriveState State { get; }

    /// <summary>最後にプローブの結果を反映した時刻。一度も調べていなければ <c>default</c>。</summary>
    public DateTimeOffset LastProbe { get; }
}
