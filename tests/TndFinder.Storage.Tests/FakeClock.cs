using TndFinder.Core.Time;

namespace TndFinder.Storage.Tests;

/// <summary>テスト用の固定時刻。</summary>
public sealed class FakeClock : IClock
{
    public FakeClock(DateTimeOffset now)
    {
        UtcNow = now;
    }

    public DateTimeOffset UtcNow { get; set; }
}
