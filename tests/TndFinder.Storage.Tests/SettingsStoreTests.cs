using TndFinder.Core.Logging;
using TndFinder.Core.Settings;

namespace TndFinder.Storage.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tndfinder-settings-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 11, 8, 3, 4, 5, TimeSpan.Zero));

    public SettingsStoreTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private string Dir => Path.Combine(_root, "cfg");

    private SettingsStore NewStore() => new(Dir, _clock, new AppLog(Path.Combine(_root, "logs"), _clock));

    [Fact]
    public void SettingsStore_Load_Missing_ReturnsDefaults()
    {
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Equal(2000, s.Network.ProbeTimeoutMs);
        Assert.Equal(10, s.Network.DisconnectedPollSec);
        Assert.Equal(60, s.Network.ConnectedPollSec);
        Assert.True(s.Network.WatchRemoteFolders);
        Assert.Null(s.Portability.SyncFolder);
        Assert.True(s.Import.CloseExplorerAfterImport);
        Assert.Equal(Keymap.Default.Bindings.Count, store.LoadKeymap().Bindings.Count);
        Assert.False(Directory.Exists(Path.Combine(_root, "logs")));
    }

    [Fact]
    public void SettingsStore_Load_Broken_RenamesAndDefaults()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{ not json");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.False(File.Exists(Path.Combine(Dir, "settings.json")));
        var broken = Directory.GetFiles(Dir, "settings.broken-*.json");
        Assert.Single(broken);
        var expected = _clock.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        Assert.Equal($"settings.broken-{expected}.json", Path.GetFileName(broken[0]));
        Assert.Contains("[WARN] SettingsStore", File.ReadAllText(Directory.GetFiles(Path.Combine(_root, "logs"), "app-*.log")[0]));
    }

    [Fact]
    public void SettingsStore_Load_BrokenKeymap_RenamesAndDefaults()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "keymap.json"), "[1,2");
        var store = NewStore();

        var km = store.LoadKeymap();

        Assert.Equal(CommandIds.TabReopenClosed, km.CommandFor("Ctrl+Shift+T"));
        Assert.Single(Directory.GetFiles(Dir, "keymap.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_SaveLoad_RoundTrip_Utf8NoBom_Lf()
    {
        var store = NewStore();
        var s = new AppSettings();
        s.Appearance.Theme = "Dark";
        s.Tree.Width = 321;
        s.Portability.SyncFolder = @"D:\同期フォルダ";
        s.Window.Left = 10.5;
        s.Window.Maximized = true;
        store.SaveSettings(s);

        var path = Path.Combine(Dir, "settings.json");
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.DoesNotContain((byte)'\r', bytes);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("同期フォルダ", text);
        Assert.False(File.Exists(path + ".tmp"));

        var loaded = store.LoadSettings();
        Assert.Equal("Dark", loaded.Appearance.Theme);
        Assert.Equal(321, loaded.Tree.Width);
        Assert.Equal(@"D:\同期フォルダ", loaded.Portability.SyncFolder);
        Assert.Equal(10.5, loaded.Window.Left);
        Assert.Null(loaded.Window.Top);
        Assert.True(loaded.Window.Maximized);
    }

    [Fact]
    public void SettingsStore_OldFileWithoutDiagnostics_DefaultsOff_RoundTrips()
    {
        // Task 22 より前の settings.json (diagnostics の節が無い) を読んでも既定値 (無効) になり、退避しない
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"appearance\": { \"theme\": \"Dark\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("Dark", s.Appearance.Theme);
        Assert.NotNull(s.Diagnostics);
        Assert.False(s.Diagnostics.UiWatchdog);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Diagnostics.UiWatchdog = true;
        store.SaveSettings(s);
        Assert.Contains("\"uiWatchdog\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().Diagnostics.UiWatchdog);
    }

    [Fact]
    public void SettingsStore_CustomTitleBar_DefaultsOn_OldAppearanceSectionToo_RoundTrips()
    {
        // ui-refresh Task 3 より前の settings.json (appearance に customTitleBar が無い) を読むと既定 (オン) になり、退避しない
        Assert.True(NewStore().LoadSettings().Appearance.CustomTitleBar);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"appearance\": { \"theme\": \"Dark\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("Dark", s.Appearance.Theme);
        Assert.True(s.Appearance.CustomTitleBar);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Appearance.CustomTitleBar = false;
        store.SaveSettings(s);
        Assert.Contains("\"customTitleBar\": false", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.False(store.LoadSettings().Appearance.CustomTitleBar);
    }

    [Fact]
    public void SettingsStore_OldNetworkSectionWithoutWatchRemoteFolders_DefaultsOn_RoundTrips()
    {
        // Task 5 (F17) より前の settings.json (network に watchRemoteFolders が無い) を読むと既定 (オン) になり、退避しない
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"network\": { \"probeTimeoutMs\": 3000, \"disconnectedPollSec\": 10, \"connectedPollSec\": 60 }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(3000, s.Network.ProbeTimeoutMs);
        Assert.True(s.Network.WatchRemoteFolders);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Network.WatchRemoteFolders = false;
        store.SaveSettings(s);
        Assert.Contains("\"watchRemoteFolders\": false", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.False(store.LoadSettings().Network.WatchRemoteFolders);
    }

    [Fact]
    public void SettingsStore_OldTreeSectionWithoutFollowLoadsNetwork_DefaultsOn_RoundTrips()
    {
        // Task 6 (F21) より前の settings.json (tree に followLoadsNetwork が無い) を読むと既定 (オン) になり、退避しない
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"tree\": { \"visible\": true, \"width\": 240, \"followActiveTab\": true, \"sideMode\": \"Tree\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(240, s.Tree.Width);
        Assert.True(s.Tree.FollowLoadsNetwork);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Tree.FollowLoadsNetwork = false;
        store.SaveSettings(s);
        Assert.Contains("\"followLoadsNetwork\": false", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.False(store.LoadSettings().Tree.FollowLoadsNetwork);
    }

    [Fact]
    public void SettingsStore_TreeWidth200_WithoutSchema_BecomesTheNewDefault_AndSaveMarksIt()
    {
        // ui-refresh Task 8: 左ペインの幅の既定は 200 → 256。0.1.x の settings.json は全項目を書くので、古い既定の 200 が保存されている。
        // 版の印 (schema) が無いときだけ、ちょうど 200 を 1 回だけ 256 に読み替える
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"tree\": { \"visible\": true, \"width\": 200, \"followActiveTab\": true, \"sideMode\": \"Tree\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(256, s.Tree.Width);
        store.SaveSettings(s);
        var saved = File.ReadAllText(Path.Combine(Dir, "settings.json"));
        Assert.Contains("\"schema\": 1", saved);
        Assert.Contains("\"width\": 256", saved);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_TreeWidth200_WithSchema_StaysAt200()
    {
        // 読み替えのあとに利用者が 200 に戻した幅は、そのまま使う
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"schema\": 1,\n  \"tree\": { \"visible\": true, \"width\": 200 }\n}\n");

        var s = NewStore().LoadSettings();

        Assert.Equal(200, s.Tree.Width);
        Assert.Equal(1, s.Schema);
    }

    [Fact]
    public void SettingsStore_TreeWidthOtherThan200_WithoutSchema_IsKept_AndSaveMarksIt()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"tree\": { \"visible\": true, \"width\": 240 }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(240, s.Tree.Width);
        store.SaveSettings(s);
        Assert.Contains("\"schema\": 1", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.Equal(240, store.LoadSettings().Tree.Width);
    }

    [Fact]
    public void SettingsStore_TabsMaxRows_DefaultsTo3_RoundTrips()
    {
        // ui-refresh Task 13: タブの列の最大の行数。無い settings.json (と tabs の節に maxRows が無いもの) は既定 3
        Assert.Equal(3, NewStore().LoadSettings().Tabs.MaxRows);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"tabs\": { \"showIcons\": true }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(3, s.Tabs.MaxRows);
        Assert.True(s.Tabs.ShowIcons);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Tabs.MaxRows = 0;
        store.SaveSettings(s);
        Assert.Contains("\"maxRows\": 0", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.Equal(0, store.LoadSettings().Tabs.MaxRows);
        s.Tabs.MaxRows = 7;
        store.SaveSettings(s);
        Assert.Equal(7, store.LoadSettings().Tabs.MaxRows);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(99, 10)]
    public void SettingsStore_TabsMaxRows_OutOfRange_IsClamped(int saved, int expected)
    {
        // 負は 0 (制限なし)、10 を超える値は 10
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), $"{{\n  \"tabs\": {{ \"maxRows\": {saved} }}\n}}\n");

        var s = NewStore().LoadSettings();

        Assert.Equal(expected, s.Tabs.MaxRows);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_AppearanceBackground_DefaultsToDefault_KeepsUnknown_RoundTrips()
    {
        // Task U-C: 背景の色。無い settings.json と、appearance の節に background が無いもの (0.2.1 から上げた人) は "default"
        Assert.Equal("default", NewStore().LoadSettings().Appearance.Background);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"appearance\": { \"theme\": \"Dark\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("Dark", s.Appearance.Theme);
        Assert.Equal("default", s.Appearance.Background);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        // 保存して読み直すと戻る (次の起動で同じ色)。ライト / ダークとは別の値
        s.Appearance.Background = "seafoam";
        store.SaveSettings(s);
        Assert.Contains("\"background\": \"seafoam\"", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        var back = store.LoadSettings();
        Assert.Equal("seafoam", back.Appearance.Background);
        Assert.Equal("Dark", back.Appearance.Theme);

        // null は既定に、知らない値は書き換えずに読む (画面では既定として扱う。BackgroundThemes.Parse)
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"appearance\": { \"background\": null }\n}\n");
        Assert.Equal("default", store.LoadSettings().Appearance.Background);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"appearance\": { \"background\": \"purple\" }\n}\n");
        Assert.Equal("purple", store.LoadSettings().Appearance.Background);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_ListSingleClickOpens_DefaultsToFalse_RoundTrips()
    {
        // 無い settings.json と、list の節にキーが無いもの (前の版から上げた人) は既定 false (ダブルクリックで開く。今までどおり)
        Assert.False(NewStore().LoadSettings().List.SingleClickOpens);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"list\": { \"density\": \"Normal\" }\n}\n");
        var store = NewStore();
        var s = store.LoadSettings();
        Assert.False(s.List.SingleClickOpens);

        s.List.SingleClickOpens = true;
        store.SaveSettings(s);

        Assert.Contains("\"singleClickOpens\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().List.SingleClickOpens);
    }

    [Fact]
    public void SettingsStore_ListDoubleClickBlankGoesUp_DefaultsToFalse_RoundTrips()
    {
        // 無い settings.json と、list の節にキーが無いもの (前の版から上げた人) は既定 false (何も無い所のダブルクリックは今までどおり)
        Assert.False(NewStore().LoadSettings().List.DoubleClickBlankGoesUp);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"list\": { \"density\": \"Normal\" }\n}\n");
        var store = NewStore();
        var s = store.LoadSettings();
        Assert.False(s.List.DoubleClickBlankGoesUp);

        s.List.DoubleClickBlankGoesUp = true;
        store.SaveSettings(s);

        Assert.Contains("\"doubleClickBlankGoesUp\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().List.DoubleClickBlankGoesUp);
    }

    [Fact]
    public void SettingsStore_TreePerGroupVisible_DefaultsToFalse_RoundTrips()
    {
        // 既定は false (無い settings.json と、tree の節にキーが無いもの)。true にして保存して読み直すと true
        Assert.False(NewStore().LoadSettings().Tree.PerGroupVisible);
        var store = NewStore();
        var s = store.LoadSettings();

        s.Tree.PerGroupVisible = true;
        store.SaveSettings(s);

        Assert.Contains("\"perGroupVisible\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().Tree.PerGroupVisible);
    }

    [Fact]
    public void SettingsStore_ListShowHidden_DefaultsToFalse_RoundTrips()
    {
        // 0.2.4: 隠し項目を出す設定。無い settings.json と、list の節に showHidden が無いもの (0.2.3 から上げた人) は既定 false
        Assert.False(NewStore().LoadSettings().List.ShowHidden);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"list\": { \"density\": \"Normal\" }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.False(s.List.ShowHidden);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.List.ShowHidden = true;
        store.SaveSettings(s);
        Assert.Contains("\"showHidden\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().List.ShowHidden);
        s.List.ShowHidden = false;
        store.SaveSettings(s);
        Assert.False(store.LoadSettings().List.ShowHidden);
    }

    [Fact]
    public void SettingsStore_ListDatedFolderPrefix_DefaultsAndRoundTrips()
    {
        // 0.6.0: 日付付きフォルダーの頭の書式。無い settings.json・キーが無い list の節・null は、どれも既定
        Assert.Equal("yyyyMMdd_", NewStore().LoadSettings().List.DatedFolderPrefix);
        Directory.CreateDirectory(Dir);
        var path = Path.Combine(Dir, "settings.json");
        File.WriteAllText(path, "{\n  \"list\": { \"density\": \"Normal\" }\n}\n");
        var store = NewStore();
        Assert.Equal("yyyyMMdd_", store.LoadSettings().List.DatedFolderPrefix);
        File.WriteAllText(path, "{\n  \"list\": { \"datedFolderPrefix\": null }\n}\n");
        var s = store.LoadSettings();
        Assert.Equal("yyyyMMdd_", s.List.DatedFolderPrefix);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.List.DatedFolderPrefix = "yyMMdd_";
        store.SaveSettings(s);
        Assert.Contains("\"datedFolderPrefix\": \"yyMMdd_\"", File.ReadAllText(path));
        Assert.Equal("yyMMdd_", store.LoadSettings().List.DatedFolderPrefix);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_TabsSeparators_DefaultsToTrue_RoundTrips()
    {
        // Task U-B: タブの区切り線。無い settings.json と、tabs の節に separators が無いもの (0.2.1 から上げた人) は既定 true
        Assert.True(NewStore().LoadSettings().Tabs.Separators);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"tabs\": { \"maxRows\": 3, \"keptGroups\": 3 }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.True(s.Tabs.Separators);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Tabs.Separators = false;
        store.SaveSettings(s);
        Assert.Contains("\"separators\": false", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.False(store.LoadSettings().Tabs.Separators);
        s.Tabs.Separators = true;
        store.SaveSettings(s);
        Assert.True(store.LoadSettings().Tabs.Separators);
    }

    [Fact]
    public void SettingsStore_TabsKeptGroups_DefaultsTo3_RoundTrips()
    {
        // feedback-2 H02: ペインの表示を残しておく親タブの数。無い settings.json (と tabs の節に keptGroups が無いもの) は既定 3
        Assert.Equal(3, NewStore().LoadSettings().Tabs.KeptGroups);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{\n  \"tabs\": { \"maxRows\": 2 }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(3, s.Tabs.KeptGroups);
        Assert.Equal(2, s.Tabs.MaxRows);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        s.Tabs.KeptGroups = 1;
        store.SaveSettings(s);
        Assert.Contains("\"keptGroups\": 1", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.Equal(1, store.LoadSettings().Tabs.KeptGroups);
        s.Tabs.KeptGroups = 8;
        store.SaveSettings(s);
        Assert.Equal(8, store.LoadSettings().Tabs.KeptGroups);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(13, 12)]
    public void SettingsStore_TabsKeptGroups_OutOfRange_IsClamped(int saved, int expected)
    {
        // 1〜12 に丸める (0 と負は 1 = 0.2.0 までの動き)
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), $"{{\n  \"tabs\": {{ \"keptGroups\": {saved} }}\n}}\n");

        var s = NewStore().LoadSettings();

        Assert.Equal(expected, s.Tabs.KeptGroups);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_NoFile_DefaultWidthIs256_AndSaveMarksIt()
    {
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(256, s.Tree.Width);
        store.SaveSettings(s);
        Assert.Contains("\"schema\": 1", File.ReadAllText(Path.Combine(Dir, "settings.json")));
    }

    [Theory]
    [InlineData("0.6")]
    [InlineData("null")]
    [InlineData("\"濃い\"")]
    public void SettingsStore_RemovedDimSettings_AreIgnoredOnLoad_AndGoneAfterSave(string opacityJson)
    {
        // ui-refresh Task 5: 非アクティブなペインを薄くする設定 (panes.dimInactive / panes.inactiveOpacity / features.inactivePaneDim) は無くなった。
        // 0.1.x の settings.json に残っていても例外にせず、退避もせず、ほかの値は読む。保存し直すとそのキーは消える
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"appearance\": { \"theme\": \"Dark\" },\n" +
            "  \"panes\": { \"dimInactive\": false, \"inactiveOpacity\": " + opacityJson + " },\n" +
            "  \"features\": { \"statusBar\": false, \"inactivePaneDim\": false }\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("Dark", s.Appearance.Theme);
        Assert.False(s.Features.StatusBar);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));

        store.SaveSettings(s);
        var saved = File.ReadAllText(Path.Combine(Dir, "settings.json"));
        Assert.DoesNotContain("dimInactive", saved);
        Assert.DoesNotContain("inactiveOpacity", saved);
        Assert.DoesNotContain("inactivePaneDim", saved);
        Assert.Contains("\"spotlight\": false", saved); // 0.5.0: panes の節は新しい (spotlight だけ)。古いキーは消える
        Assert.Contains("\"statusBar\": false", saved);
        Assert.Equal("Dark", store.LoadSettings().Appearance.Theme);
    }

    [Fact]
    public void Settings_PanesSpotlight_RoundTrips()
    {
        var store = NewStore();
        var s = store.LoadSettings();
        s.Panes.Spotlight = true;

        store.SaveSettings(s);

        Assert.Contains("\"spotlight\": true", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.True(store.LoadSettings().Panes.Spotlight);
    }

    [Fact]
    public void PaneAddressRows_RoundTrips_AndTheKeyIsCamelCase()
    {
        var store = NewStore();
        var s = store.LoadSettings();
        s.Features.PaneAddressRows = !new FeatureSettings().PaneAddressRows;

        store.SaveSettings(s);

        Assert.Contains("\"paneAddressRows\"", File.ReadAllText(Path.Combine(Dir, "settings.json")));
        Assert.Equal(s.Features.PaneAddressRows, store.LoadSettings().Features.PaneAddressRows);
    }

    [Fact]
    public void PaneAddressRows_MissingKey_FallsBackToTheDefault()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), "{ \"features\": { \"statusBar\": false } }");

        var s = NewStore().LoadSettings();

        Assert.Equal(new FeatureSettings().PaneAddressRows, s.Features.PaneAddressRows);
    }

    [Fact]
    public void Settings_OldPanesKeys_AreSkipped()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"panes\": { \"dimInactive\": true, \"inactiveOpacity\": 0.6 }\n}\n");

        var s = NewStore().LoadSettings();

        Assert.False(s.Panes.Spotlight);
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void Settings_PanesNull_IsDefault()
    {
        var s = new AppSettings { Panes = null! };

        s.Normalize();

        Assert.NotNull(s.Panes);
        Assert.False(s.Panes.Spotlight);
    }

    [Fact]
    public void SettingsStore_Load_NullSections_BecomeDefaults_NotQuarantined()
    {
        // 手で編集して節を null にしても、各節は既定値の入れ物になり、ファイルは退避しない
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{\n  \"appearance\": null, \"tabs\": null, \"panes\": null, \"list\": null, \"tree\": null,\n" +
            "  \"network\": null, \"features\": null, \"portability\": null, \"import\": null,\n" +
            "  \"window\": null, \"diagnostics\": null\n}\n");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Equal("Scroll", s.Tabs.WheelOnTabBar);
        Assert.Equal("SameAsCurrent", s.Tabs.NewTabPath);
        Assert.Equal("Normal", s.List.Density);
        Assert.True(s.Tree.Visible);
        Assert.True(s.Tree.FollowLoadsNetwork);
        Assert.Equal(2000, s.Network.ProbeTimeoutMs);
        Assert.True(s.Network.WatchRemoteFolders);
        Assert.True(s.Features.StatusBar);
        Assert.Null(s.Portability.SyncFolder);
        Assert.True(s.Import.CloseExplorerAfterImport);
        Assert.False(s.Window.Maximized);
        Assert.False(s.Diagnostics.UiWatchdog);
        Assert.True(File.Exists(Path.Combine(Dir, "settings.json")));
        Assert.Empty(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_Load_NullStrings_BecomeDefaults()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"),
            "{ \"appearance\": { \"theme\": null }, \"tabs\": { \"wheelOnTabBar\": null, \"newTabPath\": null }, \"list\": { \"density\": null } }");
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal("System", s.Appearance.Theme);
        Assert.Equal("Scroll", s.Tabs.WheelOnTabBar);
        Assert.Equal("SameAsCurrent", s.Tabs.NewTabPath);
        Assert.Equal("Normal", s.List.Density);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{ \"tabs\": 5 }")]
    [InlineData("{ \"network\": { \"probeTimeoutMs\": \"fast\" } }")]
    public void SettingsStore_Load_Malformed_RenamesAndDefaults(string content)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "settings.json"), content);
        var store = NewStore();

        var s = store.LoadSettings();

        Assert.Equal(2000, s.Network.ProbeTimeoutMs);
        Assert.NotNull(s.Tabs);
        Assert.False(File.Exists(Path.Combine(Dir, "settings.json")));
        Assert.Single(Directory.GetFiles(Dir, "settings.broken-*.json"));
    }

    [Fact]
    public void SettingsStore_Clone_NullSection_BecomesDefault()
    {
        var s = new AppSettings { Import = null!, Features = null! };

        var c = SettingsStore.Clone(s);

        Assert.True(c.Import.CloseExplorerAfterImport);
        Assert.True(c.Features.StatusBar);
    }

    [Fact]
    public void SettingsStore_KeymapSaveLoad_MergesOverridesOntoDefault()
    {
        var store = NewStore();
        store.SaveKeymap(new Keymap(new Dictionary<string, IReadOnlyList<string>>
        {
            [CommandIds.TabNew] = new[] { "Ctrl+T" },
        }));

        var bytes = File.ReadAllBytes(Path.Combine(Dir, "keymap.json"));
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);

        var km = store.LoadKeymap();
        Assert.Equal(CommandIds.TabNew, km.CommandFor("Ctrl+T"));
        Assert.Null(km.CommandFor("Ctrl+N"));
        Assert.Equal(CommandIds.TabClose, km.CommandFor("Ctrl+W"));
    }

    private void WriteKeymapFile(string json)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Path.Combine(Dir, "keymap.json"), json, new System.Text.UTF8Encoding(false));
    }

    [Fact]
    public void LoadKeymap_UserBindingWinsOverACollidingNewDefault()
    {
        // 0.1.0 の keymap.json を手で編集して Ctrl+V を別のコマンドに割り当てていた (その版には list.paste の既定が無かった)
        WriteKeymapFile("{\"bindings\":{\"view.toggleTree\":[\"Ctrl+V\"]}}");

        var km = NewStore().LoadKeymap();

        Assert.Equal(CommandIds.ViewToggleTree, km.CommandFor("Ctrl+V"));
        Assert.Equal(new[] { "Ctrl+V" }, km.Bindings[CommandIds.ViewToggleTree]);
        Assert.Empty(km.Bindings[CommandIds.ListPaste]);
        Assert.Equal(CommandIds.ListCopy, km.CommandFor("Ctrl+C"));
        Assert.Equal(CommandIds.ListCut, km.CommandFor("Ctrl+X"));
    }

    [Fact]
    public void LoadKeymap_UnknownCommandIdDoesNotTakeTheDefaultKey()
    {
        // 綴りの誤り: 存在しないコマンドに Ctrl+C を割り当てても、既定の list.copy の Ctrl+C は残る
        WriteKeymapFile("{\"bindings\":{\"list.coppy\":[\"Ctrl+C\"]}}");

        var km = NewStore().LoadKeymap();

        Assert.Equal(new[] { "Ctrl+C" }, km.Bindings[CommandIds.ListCopy]);
        Assert.Equal(CommandIds.ListCopy, km.CommandFor("Ctrl+C"));
    }

    [Fact]
    public void LoadKeymap_UserFileWithoutTheClipboardKeys_GainsAllThreeDefaults()
    {
        WriteKeymapFile("{\"bindings\":{\"tab.new\":[\"Ctrl+T\"],\"list.rename\":[\"F2\",\"Ctrl+R\"]}}");

        var km = NewStore().LoadKeymap();

        Assert.Equal(CommandIds.ListCopy, km.CommandFor("Ctrl+C"));
        Assert.Equal(CommandIds.ListCut, km.CommandFor("Ctrl+X"));
        Assert.Equal(CommandIds.ListPaste, km.CommandFor("Ctrl+V"));
        Assert.Equal(new[] { "Ctrl+C" }, km.Bindings[CommandIds.ListCopy]);
        Assert.Equal(new[] { "Ctrl+X" }, km.Bindings[CommandIds.ListCut]);
        Assert.Equal(new[] { "Ctrl+V" }, km.Bindings[CommandIds.ListPaste]);
        Assert.Equal(CommandIds.ListRename, km.CommandFor("Ctrl+R"));
    }

    [Fact]
    public void LoadKeymap_ListDeleteWrittenAsDeleteOnly_GainsCtrlD()
    {
        // 0.6.2 より前の版の「keymap.json を開く」が書いた形 (その時の既定のまま)
        WriteKeymapFile("{\"bindings\":{\"list.delete\":[\"Delete\"]}}");

        var km = NewStore().LoadKeymap();

        Assert.Equal(CommandIds.ListDelete, km.CommandFor("Ctrl+D"));
        Assert.Equal(CommandIds.ListDelete, km.CommandFor("Delete"));
    }
}
