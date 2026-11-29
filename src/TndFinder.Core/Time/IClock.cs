namespace TndFinder.Core.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
