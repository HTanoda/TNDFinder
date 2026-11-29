using TndFinder.Core.Model;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

public class WorkspaceRetentionTests
{
    private static TabModel Tab() => new() { Id = Guid.NewGuid(), IntendedPath = @"C:\x" };

    [Fact]
    public void LiveTabIds_AllGroupsAllPanes_PlusClosedTabs()
    {
        var a = Tab();
        var b = Tab();
        var c = Tab();
        var closed1 = Tab();
        var closed2 = Tab();
        var w = new Workspace
        {
            Groups = new List<GroupModel>
            {
                new() { Id = Guid.NewGuid(), Name = "1", Panes = new List<PaneModel>
                {
                    new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { a } },
                    new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { b } },
                } },
                // アクティブでないグループのタブも残す
                new() { Id = Guid.NewGuid(), Name = "2", Panes = new List<PaneModel>
                {
                    new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { c } },
                } },
            },
            ClosedTabs = new List<ClosedTab>
            {
                new() { Tab = closed1 },
                new() { Tab = closed2 },
            },
        };

        var live = WorkspaceRetention.LiveTabIds(w);

        Assert.Equal(new HashSet<Guid> { a.Id, b.Id, c.Id, closed1.Id, closed2.Id }, live);
    }

    /// <summary>非表示のペイン (0.2.3 J08) のタブのキャッシュも残す (戻したとき同じタブが出る)。</summary>
    [Fact]
    public void LiveTabIds_IncludesHiddenTabs()
    {
        var visible = Tab();
        var hidden1 = Tab();
        var hidden2 = Tab();
        var w = new Workspace
        {
            Groups = new List<GroupModel>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    Name = "1",
                    Panes = new List<PaneModel> { new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { visible } } },
                    HiddenPanes = new List<PaneModel>
                    {
                        new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { hidden1 } },
                        new() { Id = Guid.NewGuid(), Tabs = new List<TabModel> { hidden2 } },
                    },
                },
            },
        };

        var live = WorkspaceRetention.LiveTabIds(w);

        Assert.Equal(new HashSet<Guid> { visible.Id, hidden1.Id, hidden2.Id }, live);
    }

    [Fact]
    public void LiveTabIds_ReopenedClosedTab_KeepsSameId()
    {
        var clock = new Time.FakeClock(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero));
        var keep = Tab();
        var closing = Tab();
        var pane = new PaneModel { Id = Guid.NewGuid(), Tabs = new List<TabModel> { keep, closing } };
        var w = new Workspace
        {
            Groups = new List<GroupModel>
            {
                new() { Id = Guid.NewGuid(), Name = "1", Layout = Core.Layout.PaneLayout.Default(Core.Layout.SplitKind.Single), Panes = new List<PaneModel> { pane } },
            },
        };
        var service = new WorkspaceService(w, clock);

        service.CloseTab(closing);
        // 閉じたタブの ID は閉じた後も残す (戻したときのキャッシュ)
        Assert.Contains(closing.Id, WorkspaceRetention.LiveTabIds(service.Workspace));

        var reopened = service.ReopenLastClosed();
        Assert.Equal(closing.Id, reopened!.Id);
        Assert.Contains(closing.Id, WorkspaceRetention.LiveTabIds(service.Workspace));
    }
}
