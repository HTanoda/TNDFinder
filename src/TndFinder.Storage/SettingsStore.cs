using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;
using TndFinder.Core.Time;

namespace TndFinder.Storage;

/// <summary>
/// settings.json / keymap.json の読み書き。UTF-8 (BOM なし)、LF、インデント付き。
/// 壊れたファイルは *.broken-yyyyMMdd-HHmmss.json に改名して既定値を返す (同じ名前があれば -2, -3 … を足す。上書きしない)。
/// 書き込みは .tmp に書いてから File.Move(overwrite)。読み書きとも、失敗したら短くやり直す (<see cref="SettingsSaveRetry"/>)。
/// <para>
/// 読めなかった (やり直しても IOException / UnauthorizedAccessException。「無い」は初めての起動で失敗ではない) か、壊れたファイルを退避できなかったときは、
/// 既定値で続けるが、元のファイルを *.unread-yyyyMMdd-HHmmss.json に写す。写せたら以後の保存は通常どおり、写せなければ
/// その起動の間はそのファイルを保存しない (読めなかっただけの本物の設定を既定値で上書きしない。feedback-3 H12)。
/// どちらも <see cref="StartupNotice"/> で利用者に知らせる。
/// </para>
/// </summary>
public sealed class SettingsStore
{
    private const string Module = "SettingsStore";
    private const string SettingsFile = "settings.json";
    private const string KeymapFile = "keymap.json";

    /// <summary>重ならない名前を探す上限 (stem.tag-stamp.json、-2 … -N)。</summary>
    private const int MaxNameCandidates = 100;

    private readonly string dir;
    private readonly IClock clock;
    private readonly AppLog log;
    private readonly SettingsFileOps ops;

    // ファイル名ごとの「読めなかった」印。読み込み (起動時、UI スレッド) で付け、書き込み (ワーカー) が見る
    private readonly object _gate = new();
    private readonly Dictionary<string, Unread> _unread = new(StringComparer.Ordinal);

    public SettingsStore(string dir, IClock clock, AppLog log)
        : this(dir, clock, log, new SettingsFileOps())
    {
    }

    /// <param name="ops">ファイルの操作と待ち (確認用に差し替えられる。既定は本物)。</param>
    internal SettingsStore(string dir, IClock clock, AppLog log, SettingsFileOps ops)
    {
        this.dir = dir;
        this.clock = clock;
        this.log = log;
        this.ops = ops;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>settings.json を読む。null の節は既定値に置き換え (退避しない)、形式が不正なら退避して既定値。</summary>
    public AppSettings LoadSettings() =>
        (Load<AppSettings>(SettingsFile, json => JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)) ?? new AppSettings()).Normalize();

    /// <summary>起動のときに利用者に知らせる文 (読めなかった設定があるときだけ。<see cref="LoadSettings"/> / <see cref="LoadKeymap"/> の後に読む)。</summary>
    public string? StartupNotice
    {
        get
        {
            lock (_gate)
            {
                var lines = new List<string>();
                foreach (var (file, what, defaults) in new[] { (SettingsFile, "設定", "既定の設定"), (KeymapFile, "キーの割り当て (keymap.json)", "既定の割り当て") })
                {
                    if (!_unread.TryGetValue(file, out var u))
                    {
                        continue;
                    }
                    // 今のファイルを逃がす名前は日時つき (Task 6 N9: 前に戻したときの *.old.json が残っていても、案内どおりの名前変更がぶつからない)
                    var old = $"{Path.GetFileNameWithoutExtension(file)}.old-{Stamp()}.json";
                    lines.Add(u.KeptAs is { } kept
                        ? $"{what}を読み込めなかったため、{defaults}で起動しました。元のファイルはデータフォルダーの {kept} に残してあります。" +
                          $"元に戻すには、TND Finder を終了してから、データフォルダーの今の {file} の名前を {old} に変え、{kept} の名前を {file} に変えてください。"
                        : $"{what}を読み込めなかったため、{defaults}で起動しました。元のファイルを残せなかったため、この起動の間は{what}を保存しません。TND Finder を終了してから、もう一度起動してください。");
                }
                return lines.Count == 0 ? null : string.Join("\n", lines);
            }
        }
    }

    /// <summary>
    /// settings.json を書く。書いたら <see cref="SettingsWriteResult.Written"/>、起動のときに読めず写しも残せなかったので書かなかったら
    /// <see cref="SettingsWriteResult.Skipped"/> (Task 6 D9)。書こうとして失敗したら、短いやり直しのあと最後の例外を投げる。
    /// </summary>
    public SettingsWriteResult SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Write(SettingsFile, SerializeSettings(settings));
    }

    /// <summary>既定のキー割当に keymap.json の上書きを重ねたものを返す。</summary>
    public Keymap LoadKeymap()
    {
        var file = Load<KeymapFileModel>(KeymapFile, json => JsonSerializer.Deserialize<KeymapFileModel>(json, JsonOptions));
        return KeymapFromModel(file);
    }

    /// <summary>渡された Keymap をそのまま保存する (上書き分だけを渡す想定)。</summary>
    public SettingsWriteResult SaveKeymap(Keymap keymap)
    {
        ArgumentNullException.ThrowIfNull(keymap);
        return Write(KeymapFile, SerializeKeymap(keymap));
    }

    // ---- 持ち運び (PortableBundle) と同じ書式で読み書きするための入口 ----

    /// <summary>
    /// settings.json と同じ書式を通した写し (UI スレッドの設定を、書き出しのワーカーへ渡すため)。
    /// </summary>
    public static AppSettings Clone(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return DeserializeSettings(SerializeSettings(settings));
    }

    /// <summary>settings.json と同じ書式の文字列。</summary>
    internal static string SerializeSettings(AppSettings settings) => JsonSerializer.Serialize(settings, JsonOptions);

    /// <summary>settings.json と同じ書式から読む。形式が不正なら JsonException。</summary>
    internal static AppSettings DeserializeSettings(string json) =>
        (JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? throw new JsonException("settings JSON was null.")).Normalize();

    /// <summary>keymap.json と同じ書式の文字列 (渡された割当をそのまま書く)。</summary>
    internal static string SerializeKeymap(Keymap keymap) => JsonSerializer.Serialize(new KeymapFileModel
    {
        Bindings = keymap.Bindings.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal),
    }, JsonOptions);

    /// <summary>keymap.json と同じ書式から読み、<see cref="LoadKeymap"/> と同じく既定の割当に重ねる。形式が不正なら JsonException。</summary>
    internal static Keymap DeserializeKeymap(string json) =>
        KeymapFromModel(JsonSerializer.Deserialize<KeymapFileModel>(json, JsonOptions));

    private static Keymap KeymapFromModel(KeymapFileModel? file)
    {
        if (file?.Bindings is null)
        {
            return Keymap.Default;
        }

        var overrides = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (command, gestures) in file.Bindings)
        {
            overrides[command] = gestures ?? new List<string>();
        }

        return Keymap.Default.Merge(new Keymap(overrides));
    }

    private T? Load<T>(string fileName, Func<string, T?> parse) where T : class
    {
        var path = Path.Combine(dir, fileName);
        string text;
        try
        {
            // 「無い」(FileNotFound / DirectoryNotFound) はやり直さない: 初めての起動で、失敗ではない
            text = WithRetry(n => $"{fileName} を {n} 回目で読み込めました", missingIsFinal: true, () => ops.ReadAllText(path));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException) when (FolderIsAbsent())
        {
            // 置き場所のフォルダーそのものが「無い」と言われた (初めての起動)。フォルダーが在るのに DirectoryNotFound なら下で「読めなかった」(Task 6 D1)
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Warn(Module, $"{fileName} を読めませんでした。既定値で起動します", e);
            KeepUnread(path, fileName);
            return null;
        }

        try
        {
            var value = parse(text);
            if (value is not null)
            {
                return value;
            }
        }
        catch (JsonException)
        {
            // 下で改名する
        }

        Quarantine(path, fileName);
        return null;
    }

    // 置き場所のフォルダーが「無い」と言われたか (例外を投げ分ける API で。確かめられなければ「無い」とは言わない)
    private bool FolderIsAbsent()
    {
        try
        {
            File.GetAttributes(dir);
            return false;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string Stamp() => clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);

    private void Quarantine(string path, string fileName)
    {
        try
        {
            var broken = MoveOrCopyToFreeName(fileName, "broken", path, ops.MoveNoOverwrite);
            log.Warn(Module, $"{fileName} の形式が不正なため {broken} に退避し、既定値を使います");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 退避できないまま上書きしない: 読めなかったときと同じく、写しを残せたときだけ保存してよい
            log.Warn(Module, $"{fileName} の形式が不正で、退避にも失敗しました。既定値で起動します", e);
            KeepUnread(path, fileName);
        }
    }

    /// <summary>
    /// 読めなかった (または退避できなかった) 元のファイルを *.unread-日時.json に写し、「読めなかった」印を付ける。
    /// 写せたら以後の保存は通常どおり、写せなければこの起動の間はそのファイルを保存しない。
    /// </summary>
    private void KeepUnread(string path, string fileName)
    {
        string? kept;
        try
        {
            // 写しも読み書きと同じ短い待ちでやり直す (一瞬の握りで「この起動の間は保存しない」にしない。Task 6 E4)
            kept = WithRetry(n => $"{fileName} を {n} 回目で別名に写せました", missingIsFinal: true,
                () => MoveOrCopyToFreeName(fileName, "unread", path, ops.CopyNoOverwrite));
            log.Warn(Module, $"{fileName} を {kept} に写しました。以後の保存は既定値の上に行います");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            kept = null;
            log.Warn(Module, $"{fileName} を別名に写せませんでした。この起動の間は {fileName} を保存しません", e);
        }
        lock (_gate)
        {
            _unread[fileName] = new Unread(kept);
        }
    }

    /// <summary>
    /// <paramref name="source"/> を stem.tag-日時.json に移す・写す。その名前があれば -2, -3 … を足して試す (上書きしない)。
    /// 使った名前 (ファイル名だけ) を返す。「その名前がある」以外の失敗はそのまま出す。
    /// </summary>
    private string MoveOrCopyToFreeName(string fileName, string tag, string source, Action<string, string> moveOrCopy)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var stamp = Stamp();
        for (var n = 1; ; n++)
        {
            var name = n == 1 ? $"{stem}.{tag}-{stamp}.json" : $"{stem}.{tag}-{stamp}-{n}.json";
            try
            {
                moveOrCopy(source, Path.Combine(dir, name));
                return name;
            }
            catch (IOException e) when (IsAlreadyExists(e) && n < MaxNameCandidates)
            {
                // 同じ秒に前の退避がある: 次の番号へ
            }
        }
    }

    // ERROR_FILE_EXISTS (80) / ERROR_ALREADY_EXISTS (183)
    private static bool IsAlreadyExists(IOException e) => (e.HResult & 0xFFFF) is 80 or 183;

    private SettingsWriteResult Write(string fileName, string json)
    {
        lock (_gate)
        {
            if (_unread.TryGetValue(fileName, out var u) && u.KeptAs is null)
            {
                // 読めなかった本物の設定を、写しを残せないまま既定値で上書きしない (この起動の間の変更は保存しない)
                if (!u.SkipLogged)
                {
                    log.Info(Module, $"{fileName} は起動のときに読めず、別名にも写せなかったため、保存しません");
                    _unread[fileName] = u with { SkipLogged = true };
                }
                return SettingsWriteResult.Skipped;
            }
        }
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, fileName);
        var tmp = target + ".tmp";
        // 一時ファイルへの書き込みと置き換えを 1 組として、失敗したら短く待ってやり直す (別のプロセスが一瞬開いていた、など。H12)
        WithRetry(n => $"{fileName} を {n} 回目で保存できました", missingIsFinal: false, () =>
        {
            ops.WriteAllText(tmp, json + "\n");
            ops.Replace(tmp, target);
            return true;
        });
        return SettingsWriteResult.Written;
    }

    /// <summary>
    /// IOException / UnauthorizedAccessException で失敗したら <see cref="SettingsSaveRetry.StoreRetryDelays"/> だけ待ってやり直す
    /// (全部で <see cref="SettingsSaveRetry.StoreAttempts"/> 回)。2 回目以降で通ったら INFO を 1 行。最後まで駄目なら最後の例外をそのまま出す。
    /// <paramref name="missingIsFinal"/> が true なら「無い」(FileNotFound / DirectoryNotFound) はやり直さずに出す (読み込み: 無いのは失敗ではない)。
    /// </summary>
    private T WithRetry<T>(Func<int, string> succeededAfterRetry, bool missingIsFinal, Func<T> op)
    {
        var delays = SettingsSaveRetry.StoreRetryDelays;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = op();
                if (attempt > 1)
                {
                    log.Info(Module, succeededAfterRetry(attempt));
                }
                return result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                && !(missingIsFinal && (e is FileNotFoundException or DirectoryNotFoundException))
                && attempt < SettingsSaveRetry.StoreAttempts)
            {
                ops.Sleep(delays[attempt - 1]);
            }
        }
    }

    private sealed class KeymapFileModel
    {
        public Dictionary<string, List<string>>? Bindings { get; set; }
    }

    /// <summary>「読めなかった」印。<paramref name="KeptAs"/> は写しの名前 (写せなければ null = 保存しない)。</summary>
    private sealed record Unread(string? KeptAs, bool SkipLogged = false);
}

/// <summary>
/// <see cref="SettingsStore"/> が使うファイルの操作と待ち (既定は本物)。テストで失敗を差し込み、待たずに試すための口。
/// </summary>
internal sealed record SettingsFileOps
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>UTF-8 (BOM なし) で読む。</summary>
    public Func<string, string> ReadAllText { get; init; } = path => File.ReadAllText(path, Utf8NoBom);

    /// <summary>
    /// UTF-8 (BOM なし) で書く (一時ファイル)。置き換えの前に中身をディスクへ書き出す (Flush(true)。停電のときに、置き換えたあとの
    /// settings.json が空・途中にならないように。Task 6 B4。効果は単体テストでは確かめられない: 停電を起こせないため)。
    /// </summary>
    public Action<string, string> WriteAllText { get; init; } = (path, text) =>
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        var bytes = Utf8NoBom.GetBytes(text);
        file.Write(bytes, 0, bytes.Length);
        file.Flush(flushToDisk: true);
    };

    /// <summary>一時ファイルで置き換える (置き換え先があれば上書き)。</summary>
    public Action<string, string> Replace { get; init; } = (tmp, target) => File.Move(tmp, target, overwrite: true);

    /// <summary>写す (写し先があれば IOException。上書きしない)。</summary>
    public Action<string, string> CopyNoOverwrite { get; init; } = (source, dest) => File.Copy(source, dest, overwrite: false);

    /// <summary>改名する (改名先があれば IOException。上書きしない)。</summary>
    public Action<string, string> MoveNoOverwrite { get; init; } = (source, dest) => File.Move(source, dest, overwrite: false);

    /// <summary>やり直しの前に待つ。</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;
}
