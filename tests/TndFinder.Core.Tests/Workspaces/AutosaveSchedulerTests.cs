using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

public class AutosaveSchedulerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeClock _clock = new(T0);

    // 既存のテストは、壁の時計と経過時間がいっしょに進む形 (時計を戻すテストは下で別に作る)
    private AutosaveScheduler Create() => new(_clock, elapsed: () => _clock.UtcNow - T0);

    // ---- Task 6 B5: 間隔は経過時間で測る (壁の時計が戻っても遅れない) ----

    private TimeSpan _mono;

    private AutosaveScheduler CreateWithSeparateClocks() => new(_clock, elapsed: () => _mono);

    private void Pass(TimeSpan d)
    {
        _mono += d;
        _clock.Advance(d);
    }

    [Fact]
    public void WallClockSetBackAnHour_TheSaveStillComesAfterTwoSeconds()
    {
        var s = CreateWithSeparateClocks();
        Pass(TimeSpan.FromSeconds(30));
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromHours(-1)); // 利用者や時刻合わせが時計を 1 時間戻した
        Pass(TimeSpan.FromSeconds(2));

        Assert.True(s.ShouldSave(out _));
    }

    [Fact]
    public void WallClockSetBackAnHour_TheRetryWaitIsStillTenSeconds()
    {
        var s = CreateWithSeparateClocks();
        s.MarkDirty();
        Pass(TimeSpan.FromSeconds(2));
        Assert.True(s.ShouldSave(out _));
        s.MarkFailed();
        _clock.Advance(TimeSpan.FromHours(-1));
        Pass(TimeSpan.FromSeconds(10));

        Assert.True(s.ShouldSave(out _));
    }

    [Fact]
    public void WallClockSetBackAnHour_ThePeriodicRestorePointStillComesAfterAnHourOfRunning()
    {
        var s = CreateWithSeparateClocks();
        _clock.Advance(TimeSpan.FromHours(-1));
        Pass(TimeSpan.FromHours(1));
        s.MarkDirty();
        Pass(TimeSpan.FromSeconds(2));

        Assert.True(s.ShouldSave(out var snap));
        Assert.True(snap);
    }

    [Fact]
    public void WallClockJumpsAheadADay_DoesNotSaveEarly()
    {
        var s = CreateWithSeparateClocks();
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromDays(1)); // 時計が先へ飛んでも、まとめの 2 秒は経過時間で待つ
        Pass(TimeSpan.FromSeconds(1));

        Assert.False(s.ShouldSave(out var snap));
        Assert.False(snap);
    }

    [Fact]
    public void NotDirty_NeverSaves()
    {
        var s = Create();
        _clock.Advance(TimeSpan.FromHours(2));

        Assert.False(s.ShouldSave(out var snap));
        Assert.False(snap);
        Assert.False(s.IsDirty);
    }

    [Fact]
    public void Dirty_After2s_Saves()
    {
        var s = Create();
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(2));

        Assert.True(s.ShouldSave(out _));
        Assert.False(s.IsDirty);
        // 保存したら、次の変更までは保存しない
        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.False(s.ShouldSave(out _));
    }

    [Fact]
    public void Dirty_Within2s_Waits()
    {
        var s = Create();
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromMilliseconds(1999));

        Assert.False(s.ShouldSave(out _));
        Assert.True(s.IsDirty);

        // 続けて変更すると、最後の変更から数え直す
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(s.ShouldSave(out _));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(s.ShouldSave(out _));
    }

    [Fact]
    public void Burst_OfChanges_SavesOnce()
    {
        var s = Create();
        _clock.Advance(TimeSpan.FromMinutes(30)); // しばらく変更が無かった後の最初の変更でも、すぐには保存しない
        var saves = 0;
        for (var i = 0; i < 50; i++)
        {
            s.MarkDirty();
            _clock.Advance(TimeSpan.FromMilliseconds(10));
            if (s.ShouldSave(out _))
            {
                saves++;
            }
        }
        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (s.ShouldSave(out _))
            {
                saves++;
            }
        }

        Assert.Equal(1, saves);
    }

    [Fact]
    public void Dirty_Over5min_SavesEvenIfChanging()
    {
        var s = Create();
        var savedAt = new List<TimeSpan>();
        for (var sec = 1; sec <= 330; sec++)
        {
            s.MarkDirty();
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (s.ShouldSave(out _))
            {
                savedAt.Add(_clock.UtcNow - T0);
            }
        }

        // 最初の未保存の変更 (0 秒) から 5 分ちょうどで 1 回。次の 5 分はまだ来ていない
        Assert.Equal(new[] { TimeSpan.FromMinutes(5) }, savedAt);
        Assert.True(s.IsDirty);
    }

    [Fact]
    public void Snapshot_OnlyHourly()
    {
        var s = Create();
        var snapshots = new List<TimeSpan>();
        var saves = 0;
        // 10 分ごとに変更 → 2 秒後に保存、を 3 時間
        for (var minute = 0; minute < 180; minute += 10)
        {
            _clock.UtcNow = T0 + TimeSpan.FromMinutes(minute);
            s.MarkDirty();
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(s.ShouldSave(out var snap));
            saves++;
            if (snap)
            {
                snapshots.Add(_clock.UtcNow - T0);
            }
        }

        Assert.Equal(18, saves);
        // 起動 (T0) から 1 時間以上たった最初の保存 (1:00:02)、さらにそこからちょうど 1 時間後の保存 (2:00:02)。
        // 間の 50 分・1:50:02 などは 1 時間に満たないので撮らない
        Assert.Equal(new[] { new TimeSpan(1, 0, 2), new TimeSpan(2, 0, 2) }, snapshots);
    }

    /// <summary>
    /// 書き込みに失敗した保存は取り戻す: 失敗の印で未保存に戻り、10 秒は試さない (毎秒書かない)、10 秒たった次の判定で保存する。
    /// </summary>
    [Fact]
    public void Failed_RetriesAfterBackoff_NotEveryTick()
    {
        var s = Create();
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(s.ShouldSave(out _));
        Assert.False(s.IsDirty);

        s.MarkFailed();
        Assert.True(s.IsDirty);

        // 1 秒ごとの判定 (9 回、9 秒まで) では保存しない
        var savedEarly = 0;
        for (var i = 0; i < 9; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            if (s.ShouldSave(out _)) savedEarly++;
        }
        Assert.Equal(0, savedEarly);
        Assert.True(s.IsDirty);

        // 10 秒たった次の判定で保存する
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(s.ShouldSave(out _));
        Assert.False(s.IsDirty);
    }

    [Fact]
    public void Failed_NewChangeDuringBackoff_StillWaitsForBackoff()
    {
        var s = Create();
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(s.ShouldSave(out _));
        s.MarkFailed();

        // 待ちの間の変更は、2 秒のまとめを満たしても 10 秒の待ちより先には保存しない
        _clock.Advance(TimeSpan.FromSeconds(3));
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(3));
        Assert.False(s.ShouldSave(out _));
        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.True(s.ShouldSave(out _));

        // 成功した後 (次の失敗の印が無い) は、いつもの 2 秒に戻る
        s.MarkDirty();
        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(s.ShouldSave(out _));
    }
}
