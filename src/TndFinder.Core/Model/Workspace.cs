using System.Text.Json.Serialization;

namespace TndFinder.Core.Model;

public sealed class Workspace
{
    /// <summary>
    /// この版が読める作業場の JSON の版の上限 (0.2.3: 2)。書く版は中身で決める (<see cref="WorkspaceJson.VersionFor"/>。
    /// 非表示のペインがあれば 2、無ければ 1)。<see cref="SchemaVersion"/> は読んだデータの版で、書くときには使わない。
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// 読んだデータの版。JSON では必ず最初の項目として書く: <see cref="WorkspaceJson.Serialize"/> は、先頭の
    /// <c>{"SchemaVersion":</c> に続く数を、書く版 (<see cref="WorkspaceJson.VersionFor"/>) に差し替える (順が変わると保存が例外になる)。
    /// </summary>
    [JsonPropertyOrder(int.MinValue)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<GroupModel> Groups { get; set; } = new();
    public int ActiveGroupIndex { get; set; }
    public List<ClosedTab> ClosedTabs { get; set; } = new();
    public List<Favorite> Favorites { get; set; } = new();
}
