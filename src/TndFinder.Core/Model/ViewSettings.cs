namespace TndFinder.Core.Model;

/// <summary>Same values as Explorer's FOLDERVIEWMODE.</summary>
public enum ViewMode
{
    Icons = 1,
    SmallIcons = 2,
    List = 3,
    Details = 4,
    Thumbnails = 5,
    Tiles = 6,
}

public record ColumnSpec(string PropertyKey, int Width);

public sealed class ViewSettings
{
    public ViewMode Mode { get; set; } = ViewMode.Details;
    public List<ColumnSpec> Columns { get; set; } = new();
    public string SortColumn { get; set; } = "System.ItemNameDisplay";
    public bool SortDescending { get; set; }
    public string? Filter { get; set; }
}
