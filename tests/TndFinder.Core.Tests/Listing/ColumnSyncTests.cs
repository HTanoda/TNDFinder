using TndFinder.Core.Listing;
using TndFinder.Core.Model;

namespace TndFinder.Core.Tests.Listing;

public class ColumnSyncTests
{
    private static ColumnSpec[] Specs(params (string Key, int Width)[] cols) =>
        cols.Select(c => new ColumnSpec(c.Key, c.Width)).ToArray();

    private static readonly ColumnSpec[] Four = Specs(
        (ListingColumns.Name, 340), (ListingColumns.Modified, 180), (ListingColumns.Type, 150), (ListingColumns.Size, 100));

    [Fact]
    public void Equal_Keep()
    {
        var wanted = Specs(
            (ListingColumns.Name, 340), (ListingColumns.Modified, 180), (ListingColumns.Type, 150), (ListingColumns.Size, 100));
        Assert.Equal(ColumnSyncAction.Keep, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void WidthOnly_Widths()
    {
        var wanted = Specs(
            (ListingColumns.Name, 420), (ListingColumns.Modified, 180), (ListingColumns.Type, 90), (ListingColumns.Size, 100));
        Assert.Equal(ColumnSyncAction.Widths, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void ReorderedKeys_Rebuild()
    {
        var wanted = Specs(
            (ListingColumns.Name, 340), (ListingColumns.Type, 150), (ListingColumns.Modified, 180), (ListingColumns.Size, 100));
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void DifferentKey_Rebuild()
    {
        var wanted = Specs(
            (ListingColumns.Name, 340), (ListingColumns.Modified, 180), (ListingColumns.Type, 150), ("System.Author", 100));
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void FewerColumns_Rebuild()
    {
        var wanted = Specs((ListingColumns.Name, 340), (ListingColumns.Modified, 180), (ListingColumns.Type, 150));
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void MoreColumns_Rebuild()
    {
        var wanted = Four.Append(new ColumnSpec("System.Author", 120)).ToArray();
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Four, wanted));
    }

    [Fact]
    public void EmptyCurrent_Rebuild()
    {
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Array.Empty<ColumnSpec>(), Four));
    }

    [Fact]
    public void EmptyWanted_Rebuild()
    {
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Four, Array.Empty<ColumnSpec>()));
    }

    [Fact]
    public void BothEmpty_Rebuild()
    {
        // 列が 1 本も無いときは使い回すものが無い (作り直しは今までどおり既定の列を作る経路)
        Assert.Equal(ColumnSyncAction.Rebuild, ColumnSync.Plan(Array.Empty<ColumnSpec>(), Array.Empty<ColumnSpec>()));
    }
}
