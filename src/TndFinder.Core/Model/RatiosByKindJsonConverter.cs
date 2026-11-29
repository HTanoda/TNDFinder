using System.Text.Json;
using System.Text.Json.Serialization;
using TndFinder.Core.Layout;

namespace TndFinder.Core.Model;

/// <summary>
/// <see cref="GroupModel.RatiosByKind"/> だけに付ける変換 (0.2.3 J08。<see cref="WorkspaceJson.Options"/> は変えない)。
/// 書き方は付ける前と同じ (キーは列挙の名前、値は数の配列、辞書の並び順)。読み方も、キーが種類の名前 (大文字・小文字を区別しない) か
/// 数の文字列なら今までどおり。違うのは 2 つだけ: どちらでもないキー (後の版が足した種類など) は値ごと読み飛ばす
/// (作業場全体を読めなくして、古い復元ポイントへ落とさない。設計書 1 と 3.4)。値が「有限の double に読める数」だけの配列でない
/// (null・配列でない物・数でない要素や 1e400 のような数を含む配列) なら、使えない印として null を入れる
/// (落として数えるのは <c>WorkspaceCheck</c>。比は失っても害が無いが、作業場を読めないのは害)。印の null は書くときも JSON の null で書く
/// (検査の前の写しを通っても印のまま戻る)。文法の壊れた JSON は、ほかの壊れた JSON と同じく例外にする。
/// </summary>
public sealed class RatiosByKindJsonConverter : JsonConverter<Dictionary<SplitKind, double[]>>
{
    public override Dictionary<SplitKind, double[]>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("RatiosByKind is not an object.");
        }
        var keys = (JsonConverter<SplitKind>)options.GetConverter(typeof(SplitKind));
        var result = new Dictionary<SplitKind, double[]>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                return result;
            }
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("RatiosByKind has an unexpected token.");
            }
            SplitKind? key;
            try
            {
                // 付ける前の既定の読み方と同じ物で読む (名前・数の文字列。読めなければ JsonException)
                key = keys.ReadAsPropertyName(ref reader, typeof(SplitKind), options);
            }
            catch (JsonException)
            {
                key = null;
            }
            if (!reader.Read())
            {
                break;
            }
            if (key is not { } kind)
            {
                // 知らない種類: 値ごと読み飛ばす。ここで飛ばした物は、直した数 (WorkspaceCheck の Count) に入らない (数えの口が届かない)
                reader.Skip();
                continue;
            }
            // 値は 1 つの JSON の値として丸ごと読む (中の配列・オブジェクトも読み終える。文法の壊れた JSON はここで例外のまま)
            using var value = JsonDocument.ParseValue(ref reader);
            // 使えない値 (null・配列でない・数でない要素・有限の double に収まらない数) には印として null を入れる。WorkspaceCheck が落として 1 つと数える
            // (空の配列を印にすると、比が 0 個の Single では検査を通ってしまう)。空の配列 [] はそのまま空の配列
            result[kind] = ReadRatios(value.RootElement)!;
        }
        throw new JsonException("RatiosByKind ended unexpectedly.");
    }

    // 要素がどれも有限の double に読める数の配列なら、その値。そうでなければ null (使えない印)
    private static double[]? ReadRatios(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var ratios = new double[root.GetArrayLength()];
        var i = 0;
        foreach (var e in root.EnumerateArray())
        {
            // 1e400 のような有限の double に収まらない数は、既定の読み方では例外にならず無限大になる (.NET 10 で確かめた)。
            // 無限大は JSON に書けない (保存・検査の写し・置き換えの写しが ArgumentException になる) ので、使えない値とする
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetDouble(out var d) || !double.IsFinite(d))
            {
                return null;
            }
            ratios[i++] = d;
        }
        return ratios;
    }

    public override void Write(Utf8JsonWriter writer, Dictionary<SplitKind, double[]> value, JsonSerializerOptions options)
    {
        var keys = (JsonConverter<SplitKind>)options.GetConverter(typeof(SplitKind));
        writer.WriteStartObject();
        foreach (var (kind, ratios) in value)
        {
            keys.WriteAsPropertyName(writer, kind, options);
            JsonSerializer.Serialize(writer, ratios, options);
        }
        writer.WriteEndObject();
    }
}
