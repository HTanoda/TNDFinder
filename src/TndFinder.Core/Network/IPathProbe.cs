namespace TndFinder.Core.Network;

/// <summary>
/// パスに届くかを調べる (実装は Task 12)。
/// <para>
/// 契約: <b>呼び出し元を同期的にブロックしない</b> (ファイルシステムへの問い合わせは専用スレッドで行い、
/// 未完了の Task をすぐ返す)。<paramref name="timeout"/> を過ぎたら問い合わせが戻っていなくても
/// <see cref="ProbeOutcome.Unreachable"/> を返す。失敗は例外ではなく結果で返す。
/// </para>
/// </summary>
public interface IPathProbe
{
    Task<ProbeResult> ProbeAsync(string path, TimeSpan timeout, CancellationToken ct);
}
