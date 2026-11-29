using System.Text.Json;
using System.Text.Json.Serialization;

namespace TndFinder.Core.Model;

/// <summary>
/// <see cref="TabModel.CollapsedGroups"/> だけに付ける変換 (0.2.5。<see cref="WorkspaceJson.Options"/> は変えない)。
/// 既定の読み方は、文字列でない要素 (数・真偽・配列・オブジェクト) や配列でない値があると例外にして、作業場全体を読めなくする。
/// 畳んだ印は失っても害が無い (見出しが開くだけ) ので、その 1 項目のために作業場を読めなくしない:
/// 文字列でない要素は読み飛ばし、配列でない値は null として読む。null の要素は null のまま残す (数えて落とすのは <c>WorkspaceCheck</c>)。
/// 書き方は既定と同じ (文字列の配列。null の要素は null)。文法の壊れた JSON は、ほかの壊れた JSON と同じく例外にする。
/// </summary>
public sealed class LenientStringListJsonConverter : JsonConverter<List<string>>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            // 配列でない値は読み飛ばして null (入れ物は丸ごと読み終える)
            reader.Skip();
            return null;
        }
        var result = new List<string>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.EndArray:
                    return result;
                case JsonTokenType.String:
                    // 対になっていない代用対のエスケープ ("\uD800" など) は、トークンとしては読めるが GetString() が
                    // InvalidOperationException にする (.NET 10 で確かめた)。この 1 つの要素だけ落として続ける
                    // (構造の誤りは Read() が JsonException にするので、ここでは握らない)
                    try
                    {
                        result.Add(reader.GetString()!);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    break;
                case JsonTokenType.Null:
                    result.Add(null!);
                    break;
                case JsonTokenType.StartArray:
                case JsonTokenType.StartObject:
                    reader.Skip();
                    break;
                default:
                    // 数・真偽は読み飛ばす
                    break;
            }
        }
        throw new JsonException("The list ended unexpectedly.");
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var s in value)
        {
            if (s is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStringValue(s);
            }
        }
        writer.WriteEndArray();
    }
}
