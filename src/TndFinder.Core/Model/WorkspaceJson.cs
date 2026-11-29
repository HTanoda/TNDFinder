using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TndFinder.Core.Model;

public static class WorkspaceJson
{
    /// <summary>ワークスペース JSON と同じ書式 (DB に入れる一覧・表示設定の JSON もこれを使う)。変更しないこと。</summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 作業場を JSON にする。最上位の <c>SchemaVersion</c> には、モデルの値ではなく <see cref="VersionFor"/> (中身で決める版) を書く
    /// (0.2.3 J08、設計書 3.7)。版を決めるのはここ 1 か所 (作業場・復元ポイント・書き出しの ZIP はどれもここを通る)。モデルは書き換えない。
    /// </summary>
    public static string Serialize(Workspace w)
    {
        ArgumentNullException.ThrowIfNull(w);
        var json = JsonSerializer.Serialize(w, Options);
        // SchemaVersion は Workspace の最初の項目なので、いつも先頭に「{"SchemaVersion":<モデルの値>,」で書かれる。その数だけを差し替える
        var written = Prefix + w.SchemaVersion.ToString(CultureInfo.InvariantCulture);
        if (!json.StartsWith(written, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Workspace JSON does not start with SchemaVersion.");
        }
        return Prefix + VersionFor(w).ToString(CultureInfo.InvariantCulture) + json.Substring(written.Length);
    }

    private const string Prefix = "{\"" + nameof(Workspace.SchemaVersion) + "\":";

    /// <summary>
    /// 書く版: どれかの親タブに非表示のペインが 1 つでもあれば 2、無ければ 1。0.2.2 (版 1 まで読む) は、非表示のペインのある作業場を
    /// 「より新しい版」として開かない (読み飛ばして次の保存で非表示のタブを消すのを防ぐ)。無ければ 0.2.2 でも今までどおり開ける。
    /// <see cref="GroupModel.RatiosByKind"/> は 0.2.2 で消えても比が既定に戻るだけなので、版を上げる理由にしない。
    /// </summary>
    public static int VersionFor(Workspace w)
    {
        ArgumentNullException.ThrowIfNull(w);
        return w.Groups?.Any(g => g?.HiddenPanes is { Count: > 0 }) == true ? 2 : 1;
    }

    /// <summary>
    /// 中身を型に当てはめる前に、版の印 (最上位の <c>SchemaVersion</c>) だけを読む (Task 6 D4: 新しい版の知らない値で読み込みが先に失敗しても、
    /// 版で見分けられるように)。印が無い・数でなければ null。JSON として読めなければ JsonException。
    /// </summary>
    public static int? PeekSchemaVersion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty(nameof(Workspace.SchemaVersion), out var v)
            && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt32(out var n)
                ? n
                : null;
    }

    public static Workspace Deserialize(string json) =>
        JsonSerializer.Deserialize<Workspace>(json, Options)
        ?? throw new JsonException("Workspace JSON was null.");
}
