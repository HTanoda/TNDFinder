namespace TndFinder.Core.Model;

public sealed class TabModel
{
    public Guid Id { get; set; }
    public string IntendedPath { get; set; } = "";
    public string? Alias { get; set; }
    public string? Color { get; set; }
    public bool Pinned { get; set; }
    public bool Locked { get; set; }
    public List<string> History { get; set; } = new();
    public int HistoryIndex { get; set; }
    public ViewSettings View { get; set; } = new();
    /// <summary>この親タブのこのタブのグループ化の列 (<c>ListingColumns</c> の 4 つのキー)。null = なし。0.2.4 で追加 (0.2.3 は知らない項目として読み飛ばす)。</summary>
    public string? GroupBy { get; set; }
    /// <summary>畳んだグループの見出しのキー (畳んだ順。<c>GroupBy</c> が決めるキーの文字列)。null か空 = 畳んだ物なし。0.2.5 で追加 (0.2.4 は知らない項目として読み飛ばす)。上限と読み方は <c>WorkspaceService.MaxCollapsedGroups</c>。</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(LenientStringListJsonConverter))]
    public List<string>? CollapsedGroups { get; set; }
    public DateTimeOffset LastActivated { get; set; }
}
