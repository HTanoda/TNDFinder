namespace TndFinder.Core.Model;

public sealed class ListingEntry
{
    public string Name { get; set; } = "";
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public DateTimeOffset Modified { get; set; }
    public uint Attributes { get; set; }
    public string TypeText { get; set; } = "";

    /// <summary>Set only for items that cannot be opened via Path + Name (e.g. children of special folders).</summary>
    public string? ParsingName { get; set; }
}
