using System.IO.Compression;
using System.Text.Json;
using TndFinder.Core.Import;
using TndFinder.Core.Model;
using TndFinder.Core.Settings;

namespace TndFinder.Storage.Tests;

public sealed class PortableBundleTests : DbTestBase
{
    private string ZipPath => Path.Combine(Root, "bundle.zip");

    private static AppSettings SampleSettings()
    {
        var s = new AppSettings();
        s.Appearance.Theme = "Dark";
        s.Features.DriveBar = false;
        s.Network.ProbeTimeoutMs = 3500;
        s.Portability.SyncFolder = @"K:\同期";
        return s;
    }

    private static Keymap SampleKeymap() => Keymap.Default.Merge(new Keymap(new Dictionary<string, IReadOnlyList<string>>
    {
        [CommandIds.TabNew] = new[] { "Ctrl+Shift+N" },
        [CommandIds.TabClose] = Array.Empty<string>(),
    }));

    private static IReadOnlyList<FolderViewMemory> SampleMemory() => new[]
    {
        new FolderViewMemory(@"k:\02_文書", new ViewSettings { Mode = ViewMode.List, Filter = "*.xlsx" },
            new DateTimeOffset(2026, 10, 1, 1, 2, 3, TimeSpan.Zero)),
        new FolderViewMemory(@"c:\users", new ViewSettings { Mode = ViewMode.Icons, SortDescending = true },
            new DateTimeOffset(2026, 10, 2, 1, 2, 3, TimeSpan.Zero)),
    };

    [Fact]
    public void Bundle_ExportImport_RoundTrip()
    {
        var w = SampleWorkspace();
        w.ClosedTabs.Add(new ClosedTab { ClosedAt = Clock.UtcNow, Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = @"D:\閉じた", History = { @"D:\閉じた" } } });

        PortableBundle.Export(ZipPath, w, SampleSettings(), SampleKeymap(), SampleMemory(), "0.1.0");

        using (var zip = ZipFile.OpenRead(ZipPath))
        {
            Assert.Equal(
                new[] { "folder-view-memory.json", "keymap.json", "manifest.json", "settings.json", "workspace.json" },
                zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal));
            using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
            Assert.Equal("0.1.0", manifest.RootElement.GetProperty("version").GetString());
            Assert.Equal(Environment.MachineName, manifest.RootElement.GetProperty("machine").GetString());
            Assert.True(manifest.RootElement.TryGetProperty("exportedAt", out _));
        }

        var (w2, s2, k2, m2) = PortableBundle.Import(ZipPath, Array.Empty<(string, string)>());

        Assert.Equal(WorkspaceJson.Serialize(w), WorkspaceJson.Serialize(w2));
        Assert.Equal("Dark", s2.Appearance.Theme);
        Assert.False(s2.Features.DriveBar);
        Assert.Equal(3500, s2.Network.ProbeTimeoutMs);
        Assert.Equal(@"K:\同期", s2.Portability.SyncFolder);
        Assert.Equal(new[] { "Ctrl+Shift+N" }, k2.Bindings[CommandIds.TabNew]);
        Assert.Empty(k2.Bindings[CommandIds.TabClose]);
        Assert.Equal(Keymap.Default.Bindings[CommandIds.NavBack], k2.Bindings[CommandIds.NavBack]);
        Assert.Equal(2, m2.Count);
        Assert.Equal(@"k:\02_文書", m2[0].NormalizedPath);
        Assert.Equal(ViewMode.List, m2[0].View.Mode);
        Assert.Equal("*.xlsx", m2[0].View.Filter);
        Assert.Equal(SampleMemory()[0].LastUsed, m2[0].LastUsed);
        Assert.True(m2[1].View.SortDescending);
    }

    [Fact]
    public void Bundle_Carries_PaneAddressRows()
    {
        var s = SampleSettings();
        s.Features.PaneAddressRows = !new FeatureSettings().PaneAddressRows;

        PortableBundle.Export(ZipPath, SampleWorkspace(), s, SampleKeymap(), SampleMemory(), "0.1.0");
        var (_, s2, _, _) = PortableBundle.Import(ZipPath, Array.Empty<(string, string)>());

        Assert.Equal(s.Features.PaneAddressRows, s2.Features.PaneAddressRows);
    }

    [Fact]
    public void Bundle_ExportImport_KeepsGroupBy()
    {
        var w = SampleWorkspace();
        w.Groups[0].Panes[0].Tabs[0].GroupBy = TndFinder.Core.Listing.ListingColumns.Type;
        w.ClosedTabs.Add(new ClosedTab
        {
            ClosedAt = Clock.UtcNow,
            Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = @"D:\閉じた", History = { @"D:\閉じた" }, GroupBy = TndFinder.Core.Listing.ListingColumns.Size },
        });
        PortableBundle.Export(ZipPath, w, SampleSettings(), SampleKeymap(), SampleMemory(), "0.1.0");

        var (w2, _, _, _) = PortableBundle.Import(ZipPath, Array.Empty<(string, string)>());

        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Type, w2.Groups[0].Panes[0].Tabs[0].GroupBy);
        Assert.Equal(TndFinder.Core.Listing.ListingColumns.Size, w2.ClosedTabs[0].Tab.GroupBy);
    }

    [Fact]
    public void Bundle_ExportImport_KeepsCollapsedGroups()
    {
        var w = SampleWorkspace();
        var tab = w.Groups[0].Panes[0].Tabs[0];
        tab.GroupBy = TndFinder.Core.Listing.ListingColumns.Modified;
        tab.CollapsedGroups = new List<string> { "date.older", "date.today" };
        w.ClosedTabs.Add(new ClosedTab
        {
            ClosedAt = Clock.UtcNow,
            Tab = new TabModel
            {
                Id = Guid.NewGuid(), IntendedPath = @"D:\閉じた", History = { @"D:\閉じた" },
                GroupBy = TndFinder.Core.Listing.ListingColumns.Type, CollapsedGroups = new List<string> { "kind.folder" },
            },
        });
        PortableBundle.Export(ZipPath, w, SampleSettings(), SampleKeymap(), SampleMemory(), "0.1.0");

        var (w2, _, _, _) = PortableBundle.Import(ZipPath, Array.Empty<(string, string)>());

        Assert.Equal(new[] { "date.older", "date.today" }, w2.Groups[0].Panes[0].Tabs[0].CollapsedGroups);
        Assert.Equal(new[] { "kind.folder" }, w2.ClosedTabs[0].Tab.CollapsedGroups);
    }

    [Fact]
    public void Bundle_Import_WithRules_RewritesPaths()
    {
        var w = SampleWorkspace();
        w.Groups[0].Panes[0].Tabs[0].IntendedPath = @"K:\02_文書\予算";
        w.Groups[0].Panes[0].Tabs[0].History = new List<string> { @"K:\02_文書", @"K:\02_文書\予算" };
        w.Favorites[0].Path = @"K:\共有";
        w.ClosedTabs.Add(new ClosedTab { Tab = new TabModel { Id = Guid.NewGuid(), IntendedPath = @"K:\閉じた", History = { @"K:\閉じた" } } });
        PortableBundle.Export(ZipPath, w, SampleSettings(), Keymap.Default, SampleMemory(), "0.1.0");

        var rules = new List<(string, string)> { (@"K:\", @"\\srv\s"), (@"c:\users", @"D:\Users") };
        var (w2, s2, _, m2) = PortableBundle.Import(ZipPath, rules);

        var tab = w2.Groups[0].Panes[0].Tabs[0];
        Assert.Equal(@"\\srv\s\02_文書\予算", tab.IntendedPath);
        Assert.Equal(new[] { @"\\srv\s\02_文書", @"\\srv\s\02_文書\予算" }, tab.History);
        Assert.Equal(@"\\srv\s\共有", w2.Favorites[0].Path);
        Assert.Equal(@"\\srv\s\閉じた", w2.ClosedTabs[0].Tab.IntendedPath);
        Assert.Equal(@"\\srv\s\02_文書", m2[0].NormalizedPath);
        Assert.Equal(@"D:\Users", m2[1].NormalizedPath);
        Assert.Equal(@"\\srv\s\同期", s2.Portability.SyncFolder);
        // zip の中身は書き換えない
        var (again, _, _, _) = PortableBundle.Import(ZipPath, Array.Empty<(string, string)>());
        Assert.Equal(@"K:\02_文書\予算", again.Groups[0].Panes[0].Tabs[0].IntendedPath);
    }

    [Fact]
    public void Bundle_Import_WithARule_AndANullHiddenPane_EndsWithACheckedLoadedWorkspace()
    {
        // 置き換え (PathReplacement.Apply) は検査 (WorkspaceCheck.Prepare) より先に走る。検査が直す形 (非表示のペインの null の要素) で落ちない
        var w = SampleWorkspace();
        var hidden = new PaneModel
        {
            Id = Guid.Parse("22222222-2222-2222-2222-222222222223"),
            Tabs = { new TabModel { Id = Guid.Parse("11111111-1111-1111-1111-111111111112"), IntendedPath = @"\\demo-sv\share\見積", History = { @"\\demo-sv\share\見積" } } },
        };
        w.Groups[0].HiddenPanes = new List<PaneModel> { null!, hidden };
        PortableBundle.Export(ZipPath, w, new AppSettings(), Keymap.Default, Array.Empty<FolderViewMemory>(), "0.1.0");

        (Workspace, AppSettings, Keymap, IReadOnlyList<FolderViewMemory>)? imported = null;
        var ex = Record.Exception(() => imported = PortableBundle.Import(ZipPath, new List<(string, string)> { (@"\\demo-sv\share", @"T:\") }));

        Assert.Null(ex);
        var w2 = imported!.Value.Item1;
        Assert.Equal(2, w2.SchemaVersion);
        var check = TndFinder.Core.Workspaces.WorkspaceCheck.Prepare(w2);
        Assert.True(check.IsUsable, check.Problem);
        Assert.Equal(1, check.Repairs); // null の要素 1 つ
        var svc = new TndFinder.Core.Workspaces.WorkspaceService(check.Workspace!, Clock);
        var loadedHidden = Assert.Single(svc.Workspace.Groups[0].HiddenPanes);
        Assert.Equal(hidden.Id, loadedHidden.Id);
        Assert.Equal(@"T:\見積", loadedHidden.Tabs[0].IntendedPath);
    }

    [Fact]
    public void Bundle_Import_MissingOrNewerVersion_FailsWithMessage()
    {
        PortableBundle.Export(ZipPath, SampleWorkspace(), new AppSettings(), Keymap.Default, Array.Empty<FolderViewMemory>(), "9.0.0");
        var newer = Assert.Throws<PortableBundleException>(() => PortableBundle.Import(ZipPath, Array.Empty<(string, string)>(), new Version(0, 1, 0)));
        Assert.Contains("新しい版", newer.Message);

        var noManifest = Path.Combine(Root, "nomanifest.zip");
        using (var zip = ZipFile.Open(noManifest, ZipArchiveMode.Create))
        {
            using var sw = new StreamWriter(zip.CreateEntry("workspace.json").Open());
            sw.Write(WorkspaceJson.Serialize(SampleWorkspace()));
        }
        var missing = Assert.Throws<PortableBundleException>(() => PortableBundle.Import(noManifest, Array.Empty<(string, string)>()));
        Assert.Contains("manifest.json", missing.Message);

        var notZip = Path.Combine(Root, "not.zip");
        File.WriteAllText(notZip, "これは zip ではない");
        Assert.Throws<PortableBundleException>(() => PortableBundle.Import(notZip, Array.Empty<(string, string)>()));
    }
}
