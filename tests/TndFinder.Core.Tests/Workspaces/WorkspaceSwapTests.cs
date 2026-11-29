using TndFinder.Core.Layout;
using TndFinder.Core.Model;
using TndFinder.Core.Tests.Time;
using TndFinder.Core.Workspaces;

namespace TndFinder.Core.Tests.Workspaces;

/// <summary>Task 6 D3: 入れ替えのあとの画面の作り直しが失敗したら、元の作業場へ戻す。</summary>
public class WorkspaceSwapTests
{
    private static readonly FakeClock Clock = new(new DateTimeOffset(2026, 11, 9, 0, 0, 0, TimeSpan.Zero));

    private static Workspace Named(string name, string path) => new()
    {
        Groups =
        {
            new GroupModel
            {
                Id = Guid.NewGuid(),
                Name = name,
                Layout = PaneLayout.Default(SplitKind.Single),
                Panes = { new PaneModel { Id = Guid.NewGuid(), Tabs = { new TabModel { Id = Guid.NewGuid(), IntendedPath = path, History = { path } } } } },
            },
        },
    };

    [Fact]
    public void RebuildSucceeds_KeepsTheIncomingWorkspace()
    {
        var svc = new WorkspaceService(Named("元", @"C:\データ\元"), Clock);
        var rebuilt = 0;

        WorkspaceSwap.Run(svc.Workspace, Named("新", @"C:\データ\新"), svc.Replace, () => rebuilt++);

        Assert.Equal("新", svc.Workspace.Groups[0].Name);
        Assert.Equal(1, rebuilt);
    }

    [Fact]
    public void RebuildFails_PutsTheOriginalBack_AndRebuildsAgain()
    {
        var svc = new WorkspaceService(Named("元", @"C:\データ\元"), Clock);
        var before = WorkspaceJson.Serialize(svc.Workspace);
        var rebuilt = 0;

        var e = Assert.Throws<WorkspaceRolledBackException>(() => WorkspaceSwap.Run(svc.Workspace, Named("新", @"C:\データ\新"), svc.Replace, () =>
        {
            if (rebuilt++ == 0)
            {
                throw new NullReferenceException("a column was null");
            }
        }));

        Assert.IsType<NullReferenceException>(e.InnerException);
        Assert.Equal(before, WorkspaceJson.Serialize(svc.Workspace));
        Assert.Equal(2, rebuilt);
    }

    [Fact]
    public void RollbackFailsToo_KeepsBothExceptions()
    {
        var svc = new WorkspaceService(Named("元", @"C:\データ\元"), Clock);
        var calls = 0;

        var e = Assert.Throws<AggregateException>(() => WorkspaceSwap.Run(svc.Workspace, Named("新", @"C:\データ\新"), svc.Replace,
            () => throw new InvalidOperationException($"rebuild {++calls}")));

        Assert.Equal(new[] { "rebuild 1", "rebuild 2" }, e.InnerExceptions.Select(x => x.Message));
    }

    [Fact]
    public void RejectedByTheCheck_ChangesNothing_AndDoesNotRebuild()
    {
        var svc = new WorkspaceService(Named("元", @"C:\データ\元"), Clock);
        var before = WorkspaceJson.Serialize(svc.Workspace);
        var rebuilt = 0;
        var incoming = Named("新", @"C:\データ\新");
        incoming.SchemaVersion = Workspace.CurrentSchemaVersion + 1;

        Assert.Throws<InvalidWorkspaceException>(() => WorkspaceSwap.Run(svc.Workspace, incoming, svc.Replace, () => rebuilt++));

        Assert.Equal(before, WorkspaceJson.Serialize(svc.Workspace));
        Assert.Equal(0, rebuilt);
    }
}
