using TndFinder.Core.Import;
using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

public sealed class FolderViewMemoryRepositoryTests : DbTestBase
{
    [Fact]
    public void FolderViewMemory_UpsertFind_PruneTo2000()
    {
        var db = OpenDb();
        var repo = new FolderViewMemoryRepository(db);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        Assert.Null(repo.Find(@"c:\none"));

        var view = new ViewSettings
        {
            Mode = ViewMode.Thumbnails,
            Columns = { new ColumnSpec("System.ItemNameDisplay", 240) },
            SortColumn = "System.DateModified",
            SortDescending = true,
            Filter = "*.jpg",
        };
        repo.Upsert(new FolderViewMemory(@"c:\写真", view, start));
        var found = repo.Find(@"c:\写真");
        Assert.NotNull(found);
        Assert.Equal(ViewMode.Thumbnails, found.Mode);
        Assert.Equal(new ColumnSpec("System.ItemNameDisplay", 240), Assert.Single(found.Columns));
        Assert.Equal("System.DateModified", found.SortColumn);
        Assert.True(found.SortDescending);
        Assert.Equal("*.jpg", found.Filter);

        // 同じキーは置き換え
        repo.Upsert(new FolderViewMemory(@"c:\写真", new ViewSettings { Mode = ViewMode.List }, start.AddDays(1)));
        Assert.Equal(ViewMode.List, repo.Find(@"c:\写真")!.Mode);
        Assert.Equal(1L, WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM folder_view_memory"));

        // 2010 件にして PruneTo(2000): 最も古く使った 10 件が消える
        for (var i = 0; i < 2009; i++)
        {
            repo.Upsert(new FolderViewMemory($@"c:\d{i:D4}", new ViewSettings(), start.AddMinutes(-i)));
        }

        Assert.Equal(2010L, WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM folder_view_memory"));
        var deleted = repo.PruneTo();

        Assert.Equal(10, deleted);
        Assert.Equal(2000L, WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM folder_view_memory"));
        Assert.NotNull(repo.Find(@"c:\写真"));
        Assert.NotNull(repo.Find(@"c:\d1998"));
        Assert.Null(repo.Find(@"c:\d1999"));
        Assert.Null(repo.Find(@"c:\d2008"));
        Assert.Equal(0, repo.PruneTo());
    }

    [Fact]
    public void FolderViewMemory_UpsertAll_All_RoundTrip()
    {
        var repo = new FolderViewMemoryRepository(OpenDb());
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        repo.Upsert(new FolderViewMemory(@"c:\old", new ViewSettings { Mode = ViewMode.Icons }, start));

        var n = repo.UpsertAll(new[]
        {
            new FolderViewMemory(@"c:\old", new ViewSettings { Mode = ViewMode.List }, start.AddDays(2)),
            new FolderViewMemory(@"k:\新", new ViewSettings { Filter = "*.pdf" }, start.AddDays(1)),
        });

        Assert.Equal(2, n);
        var all = repo.All();
        // 最近使った順
        Assert.Equal(new[] { @"c:\old", @"k:\新" }, all.Select(m => m.NormalizedPath));
        Assert.Equal(ViewMode.List, all[0].View.Mode);
        Assert.Equal(start.AddDays(2), all[0].LastUsed);
        Assert.Equal("*.pdf", all[1].View.Filter);
    }
}
