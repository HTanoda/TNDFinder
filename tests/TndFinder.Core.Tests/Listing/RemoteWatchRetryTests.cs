using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class RemoteWatchRetryTests
{
    private const string A = @"K:\projects\alpha";
    private const string B = @"K:\projects\beta";
    private const string U = @"\\fileserv01\share\gamma";

    private static readonly DateTimeOffset T0 = new(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);

    [Fact]
    public void Confirmed_NoHistory_Attach()
    {
        var r = new RemoteWatchRetry();

        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0));
    }

    [Fact]
    public void OneQuickStop_ReattachesOnceAtTheNextConfirmation()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);

        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(10)));
    }

    [Fact]
    public void TwoQuickStops_SecondConfirmationHolds_AndReportsTheStartOfTheHoldOnce()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(10)));
        r.Stopped(A, null, T0.AddSeconds(11)); // 付け直しの作成が失敗

        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(A, T0.AddSeconds(70)));
        Assert.Equal(ReattachDecision.Hold, r.Confirmed(A, T0.AddSeconds(130)));
    }

    [Fact]
    public void StrikesExpire_AfterTheLifetime_TheFolderIsAttachedAgain()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);
        r.Confirmed(A, T0.AddSeconds(10));
        r.Stopped(A, Quick, T0.AddSeconds(20));
        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(A, T0.AddSeconds(30)));

        // 1 つ目の数えは T0+10s、2 つ目は T0+30s。1 つ目が消える直前までは止めたまま、消えたら (生きている数えが 1) 付け直す
        Assert.Equal(ReattachDecision.Hold, r.Confirmed(A, T0.AddSeconds(10) + RemoteWatchRetry.StrikeLifetime - TimeSpan.FromMilliseconds(1)));
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(10) + RemoteWatchRetry.StrikeLifetime));
    }

    [Fact]
    public void StopsCausedByTheRootGoingDown_AreNotCounted()
    {
        // 部屋の移動: 60 秒以内に 2 回切れても、切断が原因の停止は数えない
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);
        r.RootWentDown(@"K:\");
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(15)));
        r.Stopped(A, Quick, T0.AddSeconds(20));
        r.RootWentDown(@"k:\");
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(35)));
        r.Stopped(A, null, T0.AddSeconds(36)); // 確かめてから始めるまでの間に根が切れた作成
        r.RootWentDown(@"K:\");

        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(50)));
    }

    [Fact]
    public void RootWentDown_OnlyForgivesStopsUnderThatRoot()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(U, Quick, T0);
        r.Confirmed(U, T0.AddSeconds(1));
        r.Stopped(U, Quick, T0.AddSeconds(2));
        r.RootWentDown(@"K:\");

        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(U, T0.AddSeconds(3)));
    }

    [Fact]
    public void StopsAfterALongRun_AreNotCounted()
    {
        var r = new RemoteWatchRetry();
        for (var i = 0; i < 4; i++)
        {
            r.Stopped(A, Long, T0.AddMinutes(i));
            Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddMinutes(i).AddSeconds(1)));
        }
    }

    [Fact]
    public void QuickStopWindow_Boundary()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, RemoteWatchRetry.QuickStopWindow, T0);
        r.Confirmed(A, T0);
        r.Stopped(A, RemoteWatchRetry.QuickStopWindow - TimeSpan.FromMilliseconds(1), T0.AddSeconds(1));
        r.Confirmed(A, T0.AddSeconds(1));
        r.Stopped(A, null, T0.AddSeconds(2));

        // 60 秒ちょうどは数えない。59.999 秒と作成の失敗で 2 つ
        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(A, T0.AddSeconds(3)));
    }

    [Fact]
    public void ConfirmationsWithoutANewStop_DoNotAddCounts()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(i)));
        }
    }

    [Fact]
    public void Forget_AndClear_ResetTheCounts()
    {
        var r = new RemoteWatchRetry();
        foreach (var key in new[] { A, B })
        {
            r.Stopped(key, Quick, T0);
            r.Confirmed(key, T0);
            r.Stopped(key, Quick, T0);
        }
        r.Forget(A);
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(A, T0.AddSeconds(1)));
        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(B, T0.AddSeconds(1)));

        r.Clear();
        Assert.Equal(ReattachDecision.Attach, r.Confirmed(B, T0.AddSeconds(2)));
    }

    [Fact]
    public void KeysAreCaseInsensitive()
    {
        var r = new RemoteWatchRetry();
        r.Stopped(A, Quick, T0);
        r.Confirmed(A.ToUpperInvariant(), T0);
        r.Stopped(A.ToLowerInvariant(), Quick, T0);

        Assert.Equal(ReattachDecision.HoldStarted, r.Confirmed(A, T0.AddSeconds(1)));
    }
}
