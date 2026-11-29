namespace TndFinder.Shell.Tests;

/// <summary>物理メモリの使用率 (GlobalMemoryStatusEx)。feedback-3 H09 M3。</summary>
public sealed class SystemMemoryTests
{
    [Fact]
    public void LoadPercent_IsAPercentOfPhysicalMemory()
    {
        var load = SystemMemory.LoadPercent();
        Assert.NotNull(load);
        Assert.InRange(load!.Value, 1, 100);
    }
}
