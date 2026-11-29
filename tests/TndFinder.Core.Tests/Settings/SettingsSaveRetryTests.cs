using TndFinder.Core.Settings;

namespace TndFinder.Core.Tests.Settings;

public class SettingsSaveRetryTests
{
    [Fact]
    public void StoreRetry_IsFourAttempts_100_200_400_AndTheWaitsAloneAreShorterThanTheExitWait()
    {
        Assert.Equal(4, SettingsSaveRetry.StoreAttempts);
        Assert.Equal(new[] { 100.0, 200.0, 400.0 }, SettingsSaveRetry.StoreRetryDelays.Select(d => d.TotalMilliseconds));
        Assert.Equal(TimeSpan.FromMilliseconds(700), SettingsSaveRetry.StoreRetryTotal);
        // 待ちだけの合計が ExitWait より短い、までしか言えない (Task 6 D11): ワーカーの列の待ちと書き込みの時間は入っていないので、
        // 終了時の保存が ExitWait に収まることの証明ではない
        Assert.True(SettingsSaveRetry.StoreRetryTotal < SettingsSaveRetry.ExitWait);
    }

    [Fact]
    public void Failure_IsCounted_AndReRequested()
    {
        var f = SettingsSaveRetry.AfterSave(0, succeeded: false, onExit: false);

        Assert.Equal(new SettingsSaveFollowUp(1, true), f);
    }

    [Fact]
    public void ConsecutiveFailures_ReRequestThreeTimes_ThenStop()
    {
        var failures = 0;
        var reRequests = 0;
        // 最初の保存 + 頼み直し 3 回 = 4 回失敗したところでやめる
        for (var i = 0; i < 10; i++)
        {
            var f = SettingsSaveRetry.AfterSave(failures, succeeded: false, onExit: false);
            failures = f.Failures;
            if (!f.ReRequest)
            {
                break;
            }
            reRequests++;
        }

        Assert.Equal(SettingsSaveRetry.MaxReRequests, reRequests);
        Assert.Equal(4, failures);
    }

    [Fact]
    public void Success_ResetsTheCount_AndDoesNotReRequest()
    {
        Assert.Equal(new SettingsSaveFollowUp(0, false), SettingsSaveRetry.AfterSave(3, succeeded: true, onExit: false));
        // 数え直したあとは、また頼み直す
        Assert.Equal(new SettingsSaveFollowUp(1, true), SettingsSaveRetry.AfterSave(0, succeeded: false, onExit: false));
    }

    [Fact]
    public void ExitSave_IsCounted_ButNeverReRequested()
    {
        Assert.Equal(new SettingsSaveFollowUp(1, false), SettingsSaveRetry.AfterSave(0, succeeded: false, onExit: true));
        Assert.Equal(new SettingsSaveFollowUp(0, false), SettingsSaveRetry.AfterSave(2, succeeded: true, onExit: true));
    }
}
