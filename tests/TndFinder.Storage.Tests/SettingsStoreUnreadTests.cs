using System.Text;
using TndFinder.Core.Logging;
using TndFinder.Core.Settings;

namespace TndFinder.Storage.Tests;

/// <summary>
/// feedback-3 H12 の続き (Codex のレビュー C): 起動のときに settings.json / keymap.json を読めなかった (別のプロセスが一瞬開いていた、権限) か、
/// 壊れた JSON を退避できなかったときに、あとの保存が本物の設定を既定値で上書きしないこと。
/// 読めなさは、差し込み口 (<see cref="SettingsFileOps.ReadAllText"/>) か、本物のファイルの握り (共有なしで開く) で起こす。
/// </summary>
public sealed class SettingsStoreUnreadTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    // 本物の設定 (架空の値): テーマ Dark、残す数 5
    private const string RealSettings = "{ \"appearance\": { \"theme\": \"Dark\" }, \"tabs\": { \"keptGroups\": 5 } }";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "tndfinder-settings-unread-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 8, 3, 4, 5, TimeSpan.Zero));
    private readonly List<TimeSpan> _waits = new();

    public SettingsStoreUnreadTests()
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

    private string KeymapPath => Path.Combine(Dir, "keymap.json");

    private string Stamp => _clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");

    private SettingsStore NewStore(SettingsFileOps? ops = null) =>
        new(Dir, _clock, new AppLog(LogDir, _clock), (ops ?? new SettingsFileOps()) with { Sleep = d => _waits.Add(d) });

    private string[] LogLines() =>
        Directory.Exists(LogDir)
            ? Directory.GetFiles(LogDir, "app-*.log").SelectMany(f => File.ReadAllLines(f)).ToArray()
            : Array.Empty<string>();

    private static AppSettings Changed()
    {
        var s = new AppSettings();
        s.Appearance.Theme = "Light";
        return s;
    }

    /// <summary>ほかのプロセスが共有なしで開いている状態 (読む・写す・改名する、のどれも失敗する)。</summary>
    private static FileStream HoldExclusively(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.None);

    private static SettingsFileOps ReadFails(int times, Func<Exception> error)
    {
        var real = new SettingsFileOps();
        var calls = 0;
        return real with
        {
            ReadAllText = p =>
            {
                if (calls++ < times)
                {
                    throw error();
                }
                return real.ReadAllText(p);
            },
        };
    }

    [Fact]
    public void Load_ReadFailsTwice_ThirdAttemptReadsTheRealSettings_NoNotice()
    {
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(2, () => new IOException("in use")));

        var s = store.LoadSettings();

        Assert.Equal("Dark", s.Appearance.Theme);
        Assert.Equal(5, s.Tabs.KeptGroups);
        Assert.Null(store.StartupNotice);
        Assert.Equal(new[] { 100.0, 200.0 }, _waits.Select(w => w.TotalMilliseconds));
        Assert.Single(LogLines(), l => l.Contains("[INFO]") && l.Contains("settings.json を 3 回目で読み込めました"));
        Assert.Empty(Directory.GetFiles(Dir, "settings.unread-*.json"));
    }

    [Fact]
    public void Load_ReadAlwaysFails_Defaults_KeepsTheOriginalUnderANewName_ThenSaveMayWrite()
    {
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(int.MaxValue, () => new UnauthorizedAccessException("denied")));

        var s = store.LoadSettings();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Equal(3, _waits.Count);
        var kept = Path.Combine(Dir, $"settings.unread-{Stamp}.json");
        Assert.Equal(RealSettings, File.ReadAllText(kept, Utf8NoBom));
        Assert.Contains($"settings.unread-{Stamp}.json", store.StartupNotice);
        Assert.Contains(LogLines(), l => l.Contains("[WARN]") && l.Contains("settings.json"));
        Assert.DoesNotContain(Dir, string.Join("\n", LogLines()), StringComparison.OrdinalIgnoreCase);

        store.SaveSettings(Changed());

        // 元の中身は別名のファイルに残り、settings.json は新しい中身になる
        Assert.Equal(RealSettings, File.ReadAllText(kept, Utf8NoBom));
        Assert.Equal("Light", NewStore().LoadSettings().Appearance.Theme);
    }

    [Fact]
    public void Load_ReadFails_AndTheCopyFailsToo_SaveDoesNotTouchTheOriginal()
    {
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore();
        AppSettings s;
        using (HoldExclusively(SettingsPath))
        {
            s = store.LoadSettings();
        }

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Empty(Directory.GetFiles(Dir, "settings.unread-*.json"));

        // 握りが外れたあと (ウイルス対策が閉じた) に保存を頼んでも、読めなかった本物の設定は既定値で上書きされない
        var result = store.SaveSettings(Changed());

        // 書かなかったことを呼び出し元へ返す (成功とは言わない。Task 6 D9)
        Assert.Equal(SettingsWriteResult.Skipped, result);
        Assert.Equal(RealSettings, File.ReadAllText(SettingsPath, Utf8NoBom));
        Assert.False(File.Exists(SettingsPath + ".tmp"));
        Assert.Contains("保存しません", store.StartupNotice);
    }

    [Fact]
    public void Load_DirectoryNotFound_WhileTheFolderIsThere_IsUnread_NotMissing()
    {
        // Task 6 D1: DirectoryNotFoundException を「無い」と読まない (データフォルダーの親が一瞬見えない、など)。
        // フォルダーが在るのに DirectoryNotFound が来たら「読めなかった」として扱う
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(int.MaxValue, () => new DirectoryNotFoundException("Could not find a part of the path.")));

        store.LoadSettings();
        store.SaveSettings(Changed());

        Assert.NotNull(store.StartupNotice);
        Assert.Equal(RealSettings, File.ReadAllText(Path.Combine(Dir, $"settings.unread-{Stamp}.json"), Utf8NoBom));
    }

    [Fact]
    public void Load_DirectoryNotFound_AndTheFolderIsReallyAbsent_IsAFirstRun()
    {
        Directory.Delete(Dir, true);
        var store = NewStore();

        store.LoadSettings();

        Assert.Null(store.StartupNotice);
    }

    [Fact]
    public void Load_ReadFails_CopyFailsTwiceThenWorks_IsKept()
    {
        // Task 6 E4: 写しも短くやり直す (一瞬の握りで「この起動の間は保存しない」にしない)
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var copies = 0;
        var real = new SettingsFileOps();
        var store = NewStore(ReadFails(int.MaxValue, () => new IOException("in use")) with
        {
            CopyNoOverwrite = (a, b) =>
            {
                if (copies++ < 2)
                {
                    throw new IOException("in use");
                }
                real.CopyNoOverwrite(a, b);
            },
        });

        store.LoadSettings();

        Assert.Equal(RealSettings, File.ReadAllText(Path.Combine(Dir, $"settings.unread-{Stamp}.json"), Utf8NoBom));
        Assert.DoesNotContain("保存しません", store.StartupNotice);
    }

    [Fact]
    public void FollowingTheNoticeStepByStep_BringsTheOriginalSettingsBack()
    {
        // Task 6 E4: 知らせの戻し方は、そのとおりにやれば戻る手順にする (既定値の settings.json がすでに保存されている)
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(int.MaxValue, () => new IOException("in use")));
        store.LoadSettings();
        store.SaveSettings(Changed());
        var notice = store.StartupNotice!;
        var kept = $"settings.unread-{Stamp}.json";

        // 1. TND Finder を終了する (このテストでは何もしない) 2. 今の settings.json を settings.old-<日時>.json に変える
        var old = $"settings.old-{Stamp}.json";
        Assert.Contains("今の settings.json", notice);
        Assert.Contains(old, notice);
        File.Move(SettingsPath, Path.Combine(Dir, old));
        // 3. 残した写しの名前を settings.json に変える
        Assert.Contains(kept, notice);
        File.Move(Path.Combine(Dir, kept), SettingsPath);

        var back = NewStore().LoadSettings();
        Assert.Equal("Dark", back.Appearance.Theme);
        Assert.Equal(5, back.Tabs.KeptGroups);
    }

    [Fact]
    public void FollowingTheNotice_WhenAnOldNameIsAlreadyTaken_StillWorks()
    {
        // Task 6 N9: 前に一度戻したときの settings.old.json が残っていても、案内どおりの名前変更がぶつからない
        File.WriteAllText(Path.Combine(Dir, "settings.old.json"), "{}", Utf8NoBom);
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(int.MaxValue, () => new IOException("in use")));
        store.LoadSettings();
        store.SaveSettings(Changed());
        var notice = store.StartupNotice!;

        var old = $"settings.old-{Stamp}.json";
        Assert.Contains(old, notice);
        Assert.DoesNotContain("settings.old.json", notice);
        Assert.False(File.Exists(Path.Combine(Dir, old)));
    }

    [Fact]
    public void Load_Missing_IsAFirstRun_NoNotice_SavesNormally()
    {
        var store = NewStore();

        var s = store.LoadSettings();
        store.LoadKeymap();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Null(store.StartupNotice);
        Assert.Empty(_waits);
        Assert.Equal(SettingsWriteResult.Written, store.SaveSettings(Changed()));
        Assert.Equal("Light", NewStore().LoadSettings().Appearance.Theme);
    }

    [Fact]
    public void Load_Broken_QuarantineFails_KeepsACopy_ThenSaveMayWrite()
    {
        const string broken = "{ \"appearance\": { \"theme\": ";
        File.WriteAllText(SettingsPath, broken, Utf8NoBom);
        var store = NewStore();
        AppSettings s;
        // 読むことはできるが、改名 (DELETE の権利が要る) はできない握り
        using (new FileStream(SettingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            s = store.LoadSettings();
        }

        Assert.Equal("System", s.Appearance.Theme);

        store.SaveSettings(Changed());

        // 壊れた中身 (手で直せるかもしれない) は、どこかに残っている
        var keptCopies = Directory.GetFiles(Dir, "settings.*.json").Where(f => !f.EndsWith("settings.json", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(keptCopies, f => File.ReadAllText(f, Utf8NoBom) == broken);
        Assert.NotNull(store.StartupNotice);
    }

    [Fact]
    public void Load_Broken_QuarantineAndCopyFail_SaveDoesNotTouchTheOriginal()
    {
        const string broken = "{ \"appearance\": { \"theme\": ";
        File.WriteAllText(SettingsPath, broken, Utf8NoBom);
        var real = new SettingsFileOps();
        var store = NewStore(real with
        {
            MoveNoOverwrite = (_, _) => throw new IOException("in use"),
            CopyNoOverwrite = (_, _) => throw new IOException("in use"),
        });

        store.LoadSettings();
        store.SaveSettings(Changed());

        Assert.Equal(broken, File.ReadAllText(SettingsPath, Utf8NoBom));
        Assert.Contains("保存しません", store.StartupNotice);
    }

    [Fact]
    public void Load_Broken_TwiceInTheSameSecond_DoesNotOverwriteTheEarlierQuarantine()
    {
        var earlier = Path.Combine(Dir, $"settings.broken-{Stamp}.json");
        File.WriteAllText(earlier, "earlier broken", Utf8NoBom);
        File.WriteAllText(SettingsPath, "{ later broken", Utf8NoBom);

        NewStore().LoadSettings();

        Assert.Equal("earlier broken", File.ReadAllText(earlier, Utf8NoBom));
        Assert.Equal("{ later broken", File.ReadAllText(Path.Combine(Dir, $"settings.broken-{Stamp}-2.json"), Utf8NoBom));
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public void Load_ReadAlwaysFails_UnreadNameTaken_UsesTheNextNumber()
    {
        var taken = Path.Combine(Dir, $"settings.unread-{Stamp}.json");
        File.WriteAllText(taken, "an earlier copy", Utf8NoBom);
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var store = NewStore(ReadFails(int.MaxValue, () => new IOException("in use")));

        store.LoadSettings();

        Assert.Equal("an earlier copy", File.ReadAllText(taken, Utf8NoBom));
        Assert.Equal(RealSettings, File.ReadAllText(Path.Combine(Dir, $"settings.unread-{Stamp}-2.json"), Utf8NoBom));
        Assert.Contains($"settings.unread-{Stamp}-2.json", store.StartupNotice);
    }

    [Fact]
    public void LoadKeymap_ReadFails_AndTheCopyFails_SaveKeymapDoesNotTouchTheOriginal()
    {
        const string realKeymap = "{\"bindings\":{\"tab.new\":[\"Ctrl+T\"]}}";
        File.WriteAllText(KeymapPath, realKeymap, Utf8NoBom);
        var store = NewStore();
        Keymap km;
        using (HoldExclusively(KeymapPath))
        {
            km = store.LoadKeymap();
        }

        // 読めなかったので、利用者の tab.new → Ctrl+T は効かない (既定では Ctrl+T は palette.tabs。0.4.0)
        Assert.Equal(CommandIds.PaletteTabs, km.CommandFor("Ctrl+T"));

        Assert.Equal(SettingsWriteResult.Skipped, store.SaveKeymap(Keymap.Default));

        Assert.Equal(realKeymap, File.ReadAllText(KeymapPath, Utf8NoBom));
        Assert.Contains("keymap.json", store.StartupNotice);
    }

    [Fact]
    public void LoadKeymap_ReadAlwaysFails_KeepsACopy_SettingsStayUnaffected()
    {
        const string realKeymap = "{\"bindings\":{\"tab.new\":[\"Ctrl+T\"]}}";
        File.WriteAllText(KeymapPath, realKeymap, Utf8NoBom);
        File.WriteAllText(SettingsPath, RealSettings, Utf8NoBom);
        var real = new SettingsFileOps();
        var store = NewStore(real with
        {
            ReadAllText = p => p.EndsWith("keymap.json", StringComparison.Ordinal) ? throw new IOException("in use") : real.ReadAllText(p),
        });

        Assert.Equal("Dark", store.LoadSettings().Appearance.Theme);
        store.LoadKeymap();

        Assert.Equal(realKeymap, File.ReadAllText(Path.Combine(Dir, $"keymap.unread-{Stamp}.json"), Utf8NoBom));
        Assert.Contains($"keymap.unread-{Stamp}.json", store.StartupNotice);
        Assert.DoesNotContain("settings.unread", store.StartupNotice);
        Assert.Empty(Directory.GetFiles(Dir, "settings.unread-*.json"));
    }
}
