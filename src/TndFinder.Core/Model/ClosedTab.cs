namespace TndFinder.Core.Model;

public sealed class ClosedTab
{
    public DateTimeOffset ClosedAt { get; set; }
    public Guid GroupId { get; set; }
    public Guid PaneId { get; set; }
    public int Index { get; set; }
    public TabModel Tab { get; set; } = new();
}
