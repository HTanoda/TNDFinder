using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TndFinder.Core.Import;
using TndFinder.Core.Model;
using TndFinder.Core.Paths;
using TndFinder.Core.Settings;

namespace TndFinder.Storage;

/// <summary>持ち運びのファイルを読めなかった。Message は利用者にそのまま見せられる日本語。</summary>
public sealed class PortableBundleException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// 設定とワークスペースの持ち運び (別の PC へ移す・作り直す) のための zip。中身は
/// workspace.json (<see cref="WorkspaceJson"/>)、settings.json と keymap.json (<see cref="SettingsStore"/> と同じ書式)、
/// folder-view-memory.json (フォルダーごとの表示設定の記憶)、manifest.json (formatVersion・version・exportedAt・machine)。
/// どれも UTF-8 (BOM なし)。読み込みはファイルを書き換えない (パスの置き換えは読んだ値に対して行う)。
/// </summary>
public sealed class PortableBundle
{
    /// <summary>zip の書式の版。中身の形を変えたら上げる (読めるのはこの版まで)。</summary>
    public const int FormatVersion = 1;

    public const string WorkspaceEntry = "workspace.json";
    public const string SettingsEntry = "settings.json";
    public const string KeymapEntry = "keymap.json";
    public const string MemoryEntry = "folder-view-memory.json";
    public const string ManifestEntry = "manifest.json";

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>この組み立ての版 (manifest の version と、読み込むときの「新しすぎないか」の比較に使う)。</summary>
    public static Version CurrentVersion { get; } = typeof(PortableBundle).Assembly.GetName().Version ?? new Version(0, 0);

    /// <summary>
    /// zip に書き出す。同じ名前のファイルがあれば置き換える (隣の .tmp に書いてから移す)。
    /// version は manifest に書く版 (省略時は <see cref="CurrentVersion"/>)。
    /// </summary>
    public static void Export(string zipPath, Workspace w, AppSettings s, Keymap k, IReadOnlyList<FolderViewMemory> mem, string? version = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(zipPath);
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(k);
        ArgumentNullException.ThrowIfNull(mem);

        var manifest = new Manifest
        {
            FormatVersion = FormatVersion,
            Version = version ?? CurrentVersion.ToString(),
            ExportedAt = DateTimeOffset.Now,
            Machine = Environment.MachineName,
        };
        var tmp = zipPath + ".tmp";
        TryDelete(tmp); // 前回の書き出しの残り (Create は既存のファイルに書けない)
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(zip, ManifestEntry, JsonSerializer.Serialize(manifest, ManifestOptions));
                    WriteEntry(zip, WorkspaceEntry, WorkspaceJson.Serialize(w));
                    WriteEntry(zip, SettingsEntry, SettingsStore.SerializeSettings(s));
                    WriteEntry(zip, KeymapEntry, SettingsStore.SerializeKeymap(k));
                    WriteEntry(zip, MemoryEntry, JsonSerializer.Serialize(mem, WorkspaceJson.Options));
                }
                // 置き換えの前に、中身をディスクへ書き出す (停電のときに、置き換えたあとの ZIP が空・途中にならないように。Task 6 B4。
                // 効果は単体テストでは確かめられない: 停電を起こせないため)
                file.Flush(flushToDisk: true);
            }
            File.Move(tmp, zipPath, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>
    /// zip を読み、pathRules (<see cref="PathReplacement"/>) で作業場・フォルダーの記憶・同期フォルダーのパスを置き換えて返す。
    /// 中身が無い・壊れている・manifest の版が無いか新しすぎる (current、省略時は <see cref="CurrentVersion"/> より新しい) ときは
    /// <see cref="PortableBundleException"/>。ファイルを開けないときの IOException などはそのまま上げる。
    /// settings.json・keymap.json・folder-view-memory.json が無ければ既定値 (空) とする。workspace.json は必須。
    /// </summary>
    public static (Workspace, AppSettings, Keymap, IReadOnlyList<FolderViewMemory>) Import(string zipPath,
        IReadOnlyList<(string, string)> pathRules, Version? current = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(zipPath);
        ArgumentNullException.ThrowIfNull(pathRules);
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(zipPath);
        }
        catch (InvalidDataException ex)
        {
            throw new PortableBundleException("選んだファイルは zip の形式ではありません。TND Finder で書き出したファイルを選んでください。", ex);
        }

        using (zip)
        {
            CheckManifest(zip, current ?? CurrentVersion);

            var workspaceJson = ReadEntry(zip, WorkspaceEntry)
                ?? throw new PortableBundleException($"{WorkspaceEntry} が入っていません。TND Finder で書き出したファイルを選んでください。");
            var w = Parse(WorkspaceEntry, () => WorkspaceJson.Deserialize(workspaceJson));
            var s = ReadEntry(zip, SettingsEntry) is { } sj ? Parse(SettingsEntry, () => SettingsStore.DeserializeSettings(sj)) : new AppSettings();
            var k = ReadEntry(zip, KeymapEntry) is { } kj ? Parse(KeymapEntry, () => SettingsStore.DeserializeKeymap(kj)) : Keymap.Default;
            var mem = ReadEntry(zip, MemoryEntry) is { } mj
                ? Parse(MemoryEntry, () => JsonSerializer.Deserialize<List<FolderViewMemory>>(mj, WorkspaceJson.Options) ?? new List<FolderViewMemory>())
                : new List<FolderViewMemory>();

            if (pathRules.Count == 0)
            {
                return (w, s, k, mem);
            }
            var replaced = PathReplacement.Apply(w, pathRules);
            if (s.Portability.SyncFolder is { } sync)
            {
                s.Portability.SyncFolder = PathReplacement.Apply(sync, pathRules);
            }
            var memReplaced = mem.Select(m =>
            {
                var p = PathReplacement.Apply(m.NormalizedPath, pathRules);
                // 記憶のキーは正規形 (置き換えたときだけ整え直す)
                return ReferenceEquals(p, m.NormalizedPath) ? m : m with { NormalizedPath = PathNormalizer.Normalize(p, null) };
            }).ToList();
            return (replaced, s, k, memReplaced);
        }
    }

    private static void CheckManifest(ZipArchive zip, Version current)
    {
        var json = ReadEntry(zip, ManifestEntry)
            ?? throw new PortableBundleException($"{ManifestEntry} が入っていません。TND Finder で書き出したファイルを選んでください。");
        var manifest = Parse(ManifestEntry, () => JsonSerializer.Deserialize<Manifest>(json, ManifestOptions)
            ?? throw new JsonException("manifest JSON was null."));
        if (string.IsNullOrWhiteSpace(manifest.Version) || !System.Version.TryParse(manifest.Version, out var version))
        {
            throw new PortableBundleException($"{ManifestEntry} に版 (version) が書かれていないため読み込めません。TND Finder で書き出したファイルを選んでください。");
        }
        if (manifest.FormatVersion > FormatVersion || Normalize(version) > Normalize(current))
        {
            throw new PortableBundleException(
                $"このファイルは新しい版の TND Finder ({manifest.Version}) で書き出されたため読み込めません。TND Finder を更新してから読み込んでください。");
        }
    }

    /// <summary>未指定の桁 (-1) を 0 にそろえる (0.1.0 と 0.1.0.0 を同じ版とみなす)。</summary>
    private static Version Normalize(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static T Parse<T>(string entry, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (JsonException ex)
        {
            throw new PortableBundleException($"{entry} の形式が正しくないため読み込めません。", ex);
        }
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        var bytes = Utf8NoBom.GetBytes(text.EndsWith('\n') ? text : text + "\n");
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>無ければ null。壊れた圧縮データは <see cref="PortableBundleException"/>。</summary>
    private static string? ReadEntry(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null)
        {
            return null;
        }
        try
        {
            using var reader = new StreamReader(entry.Open(), Utf8NoBom, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (InvalidDataException ex)
        {
            throw new PortableBundleException($"{name} が壊れているため読み込めません。", ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 片付けられなかった .tmp は次の書き出しで置き換わる
        }
    }

    private sealed class Manifest
    {
        public int FormatVersion { get; set; }
        public string? Version { get; set; }
        public DateTimeOffset ExportedAt { get; set; }
        public string? Machine { get; set; }
    }
}
