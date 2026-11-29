using TndFinder.Core.Time;

namespace TndFinder.Core.Tests.Time;

/// <summary>テスト用の固定時刻。Advance で進める。</summary>
public sealed class FakeClock : IClock
{
    public FakeClock(DateTimeOffset now)
    {
        UtcNow = now;
    }

    public DateTimeOffset UtcNow { get; set; }

    public void Advance(TimeSpan by) => UtcNow += by;
}
