namespace TndFinder.Core.Model;

public sealed class PaneModel
{
    public Guid Id { get; set; }
    public List<TabModel> Tabs { get; set; } = new();
    public int ActiveTabIndex { get; set; }
}
