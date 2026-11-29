using TndFinder.Core.Model;

namespace TndFinder.Storage.Tests;

public sealed class ListingCacheRepositoryTests : DbTestBase
{
    private const string P = @"C:\data";

    private static List<ListingEntry> Entries(int n) =>
        Enumerable.Range(0, n).Select(i => new ListingEntry
        {
            Name = $"ファイル{i:D4}.txt",
            Size = i,
            Modified = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.FromHours(9)).AddMinutes(i),
            Attributes = 32,
            TypeText = "テキスト ドキュメント",
        }).ToList();

    [Fact]
    public void ListingCache_PutGet_RoundTrip()
    {
        var repo = new ListingCacheRepository(OpenDb());
        var tab = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.FromHours(9));
        var items = Entries(3);
        items[1].IsDirectory = true;
        items[2].ParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

        Assert.Null(repo.Get(tab));
        repo.Put(tab, @"\\192.0.2.10\共有\フォルダ", at, items);
        var got = repo.Get(tab);

        Assert.NotNull(got);
        Assert.Equal(@"\\192.0.2.10\共有\フォルダ", got.Value.Path);
        Assert.Equal(at, got.Value.At);
        Assert.False(got.Value.Truncated);
        Assert.Equal(3, got.Value.Items.Count);
        Assert.True(got.Value.Items[1].IsDirectory);
        Assert.Equal(items[2].ParsingName, got.Value.Items[2].ParsingName);
        Assert.Equal(items[2].Modified, got.Value.Items[2].Modified);
        Assert.Equal("テキスト ドキュメント", got.Value.Items[0].TypeText);
    }

    [Fact]
    public void ListingCache_LegacyRowWithoutPath_ReturnsEmptyPath()
    {
        var db = OpenDb();
        var repo = new ListingCacheRepository(db);
        var tab = Guid.NewGuid();
        repo.Put(tab, P, Clock.UtcNow, Entries(1));
        using (var cmd = db.Connection.CreateCommand())
        {
            // Task 9 の形式 (path を持たない JSON) に書き換える。
            cmd.CommandText = "UPDATE tab_listing_cache SET json = $json WHERE tab_id = $tab";
            cmd.Parameters.AddWithValue("$tab", tab.ToString("D"));
            cmd.Parameters.AddWithValue("$json", "{\"truncated\":false,\"items\":[{\"name\":\"a.txt\"}]}");
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        var got = repo.Get(tab);

        Assert.NotNull(got);
        Assert.Equal("", got.Value.Path);
        Assert.Single(got.Value.Items);
    }

    [Fact]
    public void ListingCache_Over2000_TruncatedFlag()
    {
        var repo = new ListingCacheRepository(OpenDb());
        var tab = Guid.NewGuid();

        repo.Put(tab, P, Clock.UtcNow, Entries(2500));
        var got = repo.Get(tab);

        Assert.NotNull(got);
        Assert.True(got.Value.Truncated);
        Assert.Equal(2000, got.Value.Items.Count);
        Assert.Equal("ファイル0000.txt", got.Value.Items[0].Name);
        Assert.Equal("ファイル1999.txt", got.Value.Items[^1].Name);
    }

    [Fact]
    public void ListingCache_Exactly2000_NotTruncated()
    {
        var repo = new ListingCacheRepository(OpenDb());
        var tab = Guid.NewGuid();

        repo.Put(tab, P, Clock.UtcNow, Entries(2000));
        var got = repo.Get(tab);

        Assert.NotNull(got);
        Assert.False(got.Value.Truncated);
        Assert.Equal(2000, got.Value.Items.Count);
    }

    [Fact]
    public void ListingCache_RemoveExcept_DeletesOrphans()
    {
        var db = OpenDb();
        var repo = new ListingCacheRepository(db);
        var tabs = Enumerable.Range(0, 1200).Select(_ => Guid.NewGuid()).ToList();
        foreach (var t in tabs)
        {
            repo.Put(t, P, Clock.UtcNow, Entries(1));
        }

        // 孤児 1100 件 = 500 + 500 + 100 の 3 回に分けて削除される
        var live = tabs.Take(100).ToList();
        Assert.Equal(1100, repo.RemoveExcept(live));

        Assert.Equal(100L,WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM tab_listing_cache"));
        Assert.All(live, t => Assert.NotNull(repo.Get(t)));
        Assert.All(tabs.Skip(100), t => Assert.Null(repo.Get(t)));
    }

    [Fact]
    public void ListingCache_RemoveExcept_Empty_DeletesAll()
    {
        var db = OpenDb();
        var repo = new ListingCacheRepository(db);
        repo.Put(Guid.NewGuid(), P, Clock.UtcNow, Entries(1));
        repo.Put(Guid.NewGuid(), P, Clock.UtcNow, Entries(1));

        repo.RemoveExcept(Array.Empty<Guid>());

        Assert.Equal(0L, WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM tab_listing_cache"));
    }

    [Fact]
    public async Task Repositories_ConcurrentCallsOnOneConnection_DoNotFail()
    {
        // FolderListingService はワーカーから Put し、UI は同じ接続で保存・読み込みをする。
        var db = OpenDb();
        var cache = new ListingCacheRepository(db);
        var workspaces = new WorkspaceRepository(db, Clock);
        var views = new FolderViewMemoryRepository(db);
        var tabs = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToList();
        var w = SampleWorkspace();

        var tasks = tabs.Select((t, i) => Task.Run(() =>
        {
            for (var n = 0; n < 50; n++)
            {
                cache.Put(t, P, Clock.UtcNow, Entries(20));
                Assert.NotNull(cache.Get(t));
                if (i % 2 == 0)
                {
                    workspaces.Save(w);
                    Assert.NotNull(workspaces.Load());
                }
                else
                {
                    views.Find(P);
                    views.PruneTo();
                }
            }
        })).ToArray();

        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(60));

        Assert.Equal((long)tabs.Count, WorkspaceDbTests.Scalar(db, "SELECT COUNT(*) FROM tab_listing_cache"));
    }
}
