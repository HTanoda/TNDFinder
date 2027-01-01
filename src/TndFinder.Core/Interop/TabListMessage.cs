using System.Text.Encodings.Web;
using System.Text.Json;

namespace TndFinder.Core.Interop;

/// <summary>外へ渡すタブ 1 つ。渡すのはこの 4 つだけ (履歴・絞り込み・色などは渡さない)。</summary>
/// <param name="Name">タブに出ている名前 (別名があれば別名、無ければフォルダー名)。</param>
/// <param name="Path">タブの場所 (<c>PC</c> のような、ファイルの場所でない物もそのまま)。</param>
/// <param name="Group">親タブの名前。</param>
/// <param name="LastActivated">最後に使った時刻。使ったことが無ければ既定値。</param>
public sealed record TabListRow(string Name, string Path, string Group, DateTimeOffset LastActivated);

/// <summary>
/// タブの一覧の電文。JSON (UTF-8、BOM なし) のあとに終わりの印 (NUL) を 1 つ付ける。印が来る前に切れたら、読む側は捨てる。
/// 項目を足すときは <see cref="Version"/> を変えない (読む側は知らない項目を読み飛ばす)。意味を変える・消すときだけ上げる。
/// </summary>
public static class TabListMessage
{
    public const int Version = 1;

    /// <summary>頼む側が送る 1 バイト。ほかの値には何も返さずに閉じる。</summary>
    public const byte Request = 0x01;

    public const byte EndOfMessage = 0x00;

    /// <summary>1 回に渡すタブの上限 (新しく使った順に残す)。切ったことは <c>total</c> と件数の違いで分かる。</summary>
    public const int MaxTabs = 5000;

    // 日本語を \uXXXX にしない (電文を小さく保つ)。HTML には埋め込まない。制御文字 (NUL を含む) はこの設定でも \u で書かれるので、終わりの印と混ざらない
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>新しく使った順に並べて電文にする。時刻は UTC の Unix 時刻 (ミリ秒)、使ったことが無ければ 0。</summary>
    public static byte[] Encode(IReadOnlyCollection<TabListRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, Options))
        {
            w.WriteStartObject();
            w.WriteNumber("version", Version);
            w.WriteNumber("total", rows.Count);
            w.WriteStartArray("tabs");
            foreach (var row in rows.OrderByDescending(r => r.LastActivated).Take(MaxTabs))
            {
                w.WriteStartObject();
                w.WriteString("name", row.Name);
                w.WriteString("path", row.Path);
                w.WriteString("group", row.Group);
                w.WriteNumber("lastActivated", Math.Max(0, row.LastActivated.ToUnixTimeMilliseconds()));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        buffer.WriteByte(EndOfMessage);
        return buffer.ToArray();
    }
}
