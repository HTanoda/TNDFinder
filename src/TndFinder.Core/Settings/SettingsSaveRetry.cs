namespace TndFinder.Core.Settings;

/// <summary>1 回の保存を終えたあとの、次の動き (<see cref="SettingsSaveRetry.AfterSave"/>)。</summary>
/// <param name="Failures">続けて失敗した回数 (成功したら 0)。</param>
/// <param name="ReRequest">少し待ってから、もう一度保存を頼むか。</param>
public readonly record struct SettingsSaveFollowUp(int Failures, bool ReRequest);

/// <summary>
/// settings.json / keymap.json の保存の失敗をやり直す決まり (feedback-3 H12)。2 段ある:
/// <list type="number">
/// <item><c>SettingsStore</c> の中の短いやり直し: 一時ファイルへの書き込みか置き換えが IOException / UnauthorizedAccessException で失敗したら、
/// <see cref="StoreRetryDelays"/> (100 → 200 → 400 ms) 待って、全部で <see cref="StoreAttempts"/> (4) 回まで試す。読み込みも同じ。</item>
/// <item><c>SettingsSaver</c> の頼み直し: 最後まで失敗したら <see cref="ReRequestDelay"/> (5 秒) 後にもう一度書く。続けての失敗が
/// <see cref="MaxReRequests"/> (3) 回を超えたらやめる。利用者の操作で保存を頼まれたら数え直す。終了時の保存は頼み直さない。</item>
/// </list>
/// </summary>
public static class SettingsSaveRetry
{
    /// <summary>短いやり直しの前の待ち (1 回目の失敗のあと 100 ms、2 回目 200 ms、3 回目 400 ms)。</summary>
    public static IReadOnlyList<TimeSpan> StoreRetryDelays { get; } = new[]
    {
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
    };

    /// <summary>短いやり直しを含めて試す回数。</summary>
    public static int StoreAttempts => StoreRetryDelays.Count + 1;

    /// <summary>
    /// 短いやり直しの待ちの合計 (700 ms)。<see cref="ExitWait"/> より短い。ただしこれは待ちだけの合計で、ワーカーの列に前の仕事が並んでいる時間と
    /// 書き込みそのものの時間は入っていないので、終了時の保存が <see cref="ExitWait"/> に収まることの証明ではない (Task 6 D11)。
    /// 収まらなければ、終了時の保存は WARN を残して続き、書き込みは B2 の列の待ち (合計 10 秒) の中で続く。
    /// </summary>
    public static TimeSpan StoreRetryTotal => StoreRetryDelays.Aggregate(TimeSpan.Zero, (a, b) => a + b);

    /// <summary>終了時の設定の書き込みを待つ上限 (この後に作業場の保存を最大 3 秒待つ)。</summary>
    public static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(2);

    /// <summary>最後まで失敗した保存を頼み直すまでの待ち。</summary>
    public static readonly TimeSpan ReRequestDelay = TimeSpan.FromSeconds(5);

    /// <summary>続けて失敗したときに頼み直す回数の上限。</summary>
    public const int MaxReRequests = 3;

    /// <summary>
    /// 1 回の保存を終えたあとに決める。<paramref name="failuresBefore"/> はこの保存の前までに続けて失敗した回数。
    /// 順は「数える → 頼み直すか → 上限を見る」(数える前に抜ける経路を作らない)。
    /// </summary>
    public static SettingsSaveFollowUp AfterSave(int failuresBefore, bool succeeded, bool onExit)
    {
        if (succeeded)
        {
            return new SettingsSaveFollowUp(0, false);
        }
        // 数える (終了時も数える: 抜ける前に数えておく)
        var failures = failuresBefore + 1;
        // 終了時は頼み直さない (待ちが延びるだけ)
        if (onExit)
        {
            return new SettingsSaveFollowUp(failures, false);
        }
        // 上限を見る: 頼み直しは MaxReRequests 回まで (最初の保存の失敗 + 頼み直しの失敗 3 回で、計 4 回失敗したらやめる)
        return new SettingsSaveFollowUp(failures, failures <= MaxReRequests);
    }
}
