namespace TndFinder.Core.Network;

/// <summary>
/// パスを 1 回調べた結果。<see cref="Unreachable"/> は「確かめられなかった」で、
/// <see cref="Missing"/> (無いと言われた) とは別物として扱う。
/// </summary>
public enum ProbeOutcome
{
    /// <summary>在った (応答があった)。</summary>
    Reachable,

    /// <summary>無いと言われた (ERROR_FILE_NOT_FOUND 2 / ERROR_PATH_NOT_FOUND 3)。共有自体は応答している。</summary>
    Missing,

    /// <summary>時間切れ・切断・拒否など。在るとも無いとも言えない。</summary>
    Unreachable,
}

/// <summary>プローブ 1 回の結果。<paramref name="Win32Error"/> は成功時 0。</summary>
public sealed record ProbeResult(ProbeOutcome Outcome, int Win32Error, TimeSpan Elapsed);
