using TndFinder.Core.Listing;

namespace TndFinder.Core.Tests.Listing;

public class RefreshTargetsTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid C = Guid.Parse("00000000-0000-0000-0000-00000000000c");

    [Fact]
    public void AffectedTabs_SameFolder_DifferentCaseAndTrailingBackslash_IsAffected()
    {
        var tabs = new[] { (A, @"c:\Work\Data\"), (B, @"C:/work/data") };

        var hit = RefreshTargets.AffectedTabs(new[] { @"C:\WORK\DATA" }, tabs);

        Assert.Equal(new[] { A, B }, hit);
    }

    [Fact]
    public void AffectedTabs_SiblingFolder_IsNotAffected()
    {
        var tabs = new[] { (A, @"C:\work\data"), (B, @"C:\work\data2"), (C, @"C:\work") };

        var hit = RefreshTargets.AffectedTabs(new[] { @"C:\work\data" }, tabs);

        Assert.Equal(new[] { A }, hit);
    }

    [Fact]
    public void AffectedTabs_ParentFolderOfRenamedItem_IsAffected()
    {
        var tabs = new[] { (A, @"C:\work"), (B, @"C:\work\old") };

        // 名前を変えた項目そのもの (C:\work\old) ではなく、その親 (C:\work) を読み直す
        var hit = RefreshTargets.AffectedTabs(RefreshTargets.ParentsOf(new[] { @"C:\work\old" }), tabs);

        Assert.Equal(new[] { A }, hit);
    }

    [Fact]
    public void AffectedTabs_TabListedTwice_ReportedOnce()
    {
        // 特別な場所のタブは IntendedPath と解決した実パスの 2 行で渡ってくる
        var tabs = new[] { (A, "デスクトップ"), (A, @"C:\Users\u\Desktop"), (B, @"C:\Users\u\Desktop") };

        var hit = RefreshTargets.AffectedTabs(new[] { @"C:\Users\u\Desktop", @"c:\users\u\desktop\" }, tabs);

        Assert.Equal(new[] { A, B }, hit);
    }

    [Fact]
    public void AffectedTabs_EmptyOrInvalidInputs_AreIgnored()
    {
        var tabs = new[] { (A, ""), (B, @"C:\work") };

        var hit = RefreshTargets.AffectedTabs(new[] { "", "   ", @"C:\work" }, tabs);

        Assert.Equal(new[] { B }, hit);
    }

    [Fact]
    public void ParentsOf_DriveRootItem_IsTheRoot_AndDuplicatesCollapse()
    {
        var parents = RefreshTargets.ParentsOf(new[] { @"C:\a.txt", @"c:\b.txt", @"C:\x\y.txt", @"C:\", "" });

        Assert.Equal(new[] { @"C:\", @"C:\x" }, parents);
    }
}
