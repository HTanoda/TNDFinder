using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

/// <summary>テストごとに一時フォルダを作り、開いた DB を先に閉じてから消す。</summary>
public abstract class DbTestBase : IDisposable
{
    private readonly List<WorkspaceDb> _opened = new();

    protected DbTestBase()
    {
        Root = Path.Combine(Path.GetTempPath(), "tndfinder-db-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    protected string Root { get; }

    protected FakeClock Clock { get; } = new(new DateTimeOffset(2026, 11, 8, 3, 4, 5, TimeSpan.Zero));

    protected WorkspaceDb OpenDb(string fileName = "workspace.db")
    {
        var db = WorkspaceDb.Open(Path.Combine(Root, fileName), Clock);
        _opened.Add(db);
        return db;
    }

    public void Dispose()
    {
        foreach (var db in _opened)
        {
            db.Dispose();
        }

        try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    protected static Workspace SampleWorkspace()
    {
        var tab = new TabModel
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            IntendedPath = @"C:\Users\テスト\Documents",
            Alias = "文書",
            History = { @"C:\Users", @"C:\Users\テスト\Documents" },
            HistoryIndex = 1,
            View = new ViewSettings { Mode = ViewMode.List, SortColumn = "System.Size", SortDescending = true },
            LastActivated = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(9)),
        };
        var pane = new PaneModel { Id = Guid.Parse("22222222-2222-2222-2222-222222222222"), Tabs = { tab } };
        return new Workspace
        {
            Groups = { new GroupModel { Id = Guid.Parse("33333333-3333-3333-3333-333333333333"), Name = "既定", Panes = { pane } } },
            Favorites = { new Favorite { Name = "共有", Path = @"\\server\share" } },
        };
    }

    /// <summary>
    /// 架空の小さな作業場の JSON (版だけを変えて使う)。非表示のペインを 1 つ持つ。
    /// Save / Take は書く版を中身で決めるので、任意の版の行はこの文字列を直接入れて作る。
    /// </summary>
    protected static string SmallWorkspaceJson(int version) =>
        "{\"SchemaVersion\":" + version + ",\"Groups\":[{\"Id\":\"33333333-3333-3333-3333-333333333333\",\"Name\":\"既定\","
        + "\"Layout\":{\"Kind\":\"Single\",\"Ratios\":[]},"
        + "\"Panes\":[{\"Id\":\"22222222-2222-2222-2222-222222222222\",\"Tabs\":[{\"Id\":\"11111111-1111-1111-1111-111111111111\",\"IntendedPath\":\"C:\\\\Demo\\\\見積\",\"History\":[\"C:\\\\Demo\\\\見積\"]}]}],"
        + "\"HiddenPanes\":[{\"Id\":\"22222222-2222-2222-2222-222222222223\",\"Tabs\":[{\"Id\":\"11111111-1111-1111-1111-111111111112\",\"IntendedPath\":\"\\\\\\\\demo-sv\\\\share\",\"History\":[\"\\\\\\\\demo-sv\\\\share\"]}]}]}]}";
}
