using System.Text;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;

namespace TndFinder.Storage.Tests;

/// <summary>
/// feedback-3 H12: settings.json / keymap.json の書き込みの短いやり直し。失敗は差し込み口 (<see cref="SettingsFileOps"/>) で起こし、
/// 待ちは記録するだけ (待たない)。主張はどれも差し込み口の外で行う。
/// </summary>
public sealed class SettingsStoreRetryTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tndfinder-settings-retry-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 8, 3, 4, 5, TimeSpan.Zero));
    private readonly List<TimeSpan> _waits = new();

    public SettingsStoreRetryTests()
    {
        Directory.CreateDirectory(Dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Dir => Path.Combine(_root, "cfg");

    private string LogDir => Path.Combine(_root, "logs");

    private string SettingsPath => Path.Combine(Dir, "settings.json");

    private SettingsStore NewStore(SettingsFileOps ops) =>
        new(Dir, _clock, new AppLog(LogDir, _clock), ops with { Sleep = d => _waits.Add(d) });

    private string[] LogLines() =>
        Directory.Exists(LogDir)
            ? Directory.GetFiles(LogDir, "app-*.log").SelectMany(f => File.ReadAllLines(f)).ToArray()
            : Array.Empty<string>();

    /// <summary>最初の <paramref name="failures"/> 回だけ失敗し、そのあとは本物を呼ぶ置き換え。</summary>
    private static Action<string, string> FailingFirst(int failures, Func<Exception> error, Action<string, string> real, Action? onCall = null)
    {
        var calls = 0;
        return (a, b) =>
        {
            onCall?.Invoke();
            if (calls++ < failures)
            {
                throw error();
            }
            real(a, b);
        };
    }

    private void WriteOldSettings()
    {
        // 古い設定 (テーマが Dark): 失敗したときに壊れずに残っていることを確かめる
        File.WriteAllText(SettingsPath, "{ \"appearance\": { \"theme\": \"Dark\" } }", Utf8NoBom);
    }

    private static AppSettings NewSettings()
    {
        var s = new AppSettings();
        s.Appearance.Theme = "Light";
        return s;
    }

    [Fact]
    public void Save_ReplaceFailsTwice_ThirdAttemptWrites_OneInfo_Waits100Then200()
    {
        WriteOldSettings();
        var real = new SettingsFileOps();
        var replaceCalls = 0;
        var store = NewStore(real with
        {
            Replace = FailingFirst(2, () => new UnauthorizedAccessException("Access to the path is denied."), real.Replace, () => replaceCalls++),
        });

        store.SaveSettings(NewSettings());

        Assert.Equal(3, replaceCalls);
        Assert.Equal("Light", new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadSettings().Appearance.Theme);
        Assert.Equal(new[] { TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200) }, _waits);
        var info = LogLines().Where(l => l.Contains("[INFO]")).ToArray();
        Assert.Single(info);
        Assert.Contains("settings.json を 3 回目で保存できました", info[0]);
        Assert.DoesNotContain(Dir, string.Join("\n", LogLines()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Save_ReplaceAlwaysFails_ThrowsTheLastError_OriginalIntact_ThreeWaits()
    {
        WriteOldSettings();
        var real = new SettingsFileOps();
        var replaceCalls = 0;
        var store = NewStore(real with
        {
            Replace = FailingFirst(int.MaxValue, () => new UnauthorizedAccessException($"denied {replaceCalls}"), real.Replace, () => replaceCalls++),
        });

        var ex = Assert.Throws<UnauthorizedAccessException>(() => store.SaveSettings(NewSettings()));

        Assert.Equal("denied 4", ex.Message);
        Assert.Equal(4, replaceCalls);
        Assert.Equal(new[] { 100.0, 200.0, 400.0 }, _waits.Select(w => w.TotalMilliseconds));
        Assert.Equal("Dark", new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadSettings().Appearance.Theme);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
        Assert.DoesNotContain(LogLines(), l => l.Contains("[INFO]"));
    }

    [Fact]
    public void Save_TempWriteFailsTwice_ThirdAttemptWrites()
    {
        WriteOldSettings();
        var real = new SettingsFileOps();
        var store = NewStore(real with
        {
            WriteAllText = FailingFirst(2, () => new IOException("The process cannot access the file because it is being used by another process."), real.WriteAllText),
        });

        store.SaveSettings(NewSettings());

        Assert.Equal("Light", new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadSettings().Appearance.Theme);
        Assert.Equal(new[] { 100.0, 200.0 }, _waits.Select(w => w.TotalMilliseconds));
        Assert.Single(LogLines(), l => l.Contains("[INFO]") && l.Contains("settings.json を 3 回目で保存できました"));
    }

    [Fact]
    public void Save_TempWriteAlwaysFails_Throws_OriginalIntact_ThreeWaits()
    {
        WriteOldSettings();
        var real = new SettingsFileOps();
        var store = NewStore(real with
        {
            WriteAllText = FailingFirst(int.MaxValue, () => new IOException("in use"), real.WriteAllText),
        });

        Assert.Throws<IOException>(() => store.SaveSettings(NewSettings()));

        Assert.Equal(3, _waits.Count);
        Assert.Equal("Dark", new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadSettings().Appearance.Theme);
    }

    [Fact]
    public void Save_NoFailure_NoWait_NoLog()
    {
        WriteOldSettings();
        var store = NewStore(new SettingsFileOps());

        store.SaveSettings(NewSettings());

        Assert.Empty(_waits);
        Assert.Empty(LogLines());
        Assert.Equal("Light", new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadSettings().Appearance.Theme);
    }

    [Fact]
    public void DefaultTempWrite_WritesExactlyTheText_Utf8WithoutBom()
    {
        // Task 6 B4: 一時ファイルはディスクへ書き出してから置き換える (Flush(true))。停電は作れないので、書いた中身が正しいことだけを確かめる
        var path = Path.Combine(Dir, "probe.tmp");

        new SettingsFileOps().WriteAllText(path, "{\n  \"theme\": \"ダーク\"\n}\n");
        new SettingsFileOps().WriteAllText(path, "{}\n"); // 短い中身で上書きしても、前の中身が残らない

        Assert.Equal(Utf8NoBom.GetBytes("{}\n"), File.ReadAllBytes(path));
    }

    [Fact]
    public void SaveKeymap_ReplaceFailsOnce_SecondAttemptWrites_InfoNamesKeymap()
    {
        var real = new SettingsFileOps();
        var store = NewStore(real with
        {
            Replace = FailingFirst(1, () => new IOException("in use"), real.Replace),
        });

        store.SaveKeymap(new Keymap(new Dictionary<string, IReadOnlyList<string>> { [CommandIds.TabNew] = new[] { "Ctrl+T" } }));

        Assert.Equal(CommandIds.TabNew, new SettingsStore(Dir, _clock, new AppLog(LogDir, _clock)).LoadKeymap().CommandFor("Ctrl+T"));
        Assert.Equal(new[] { 100.0 }, _waits.Select(w => w.TotalMilliseconds));
        Assert.Single(LogLines(), l => l.Contains("[INFO]") && l.Contains("keymap.json を 2 回目で保存できました"));
    }
}
