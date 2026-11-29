using System.Diagnostics;

namespace TndFinder.Shell.Tests;

/// <summary>
/// <see cref="RecycleBinProbe"/> の純粋な部分 (引数から問い合わせる根を取り出す・待つ時間の上限) だけを確かめる。
/// <c>SHQueryRecycleBinW</c> そのものの答え (ローカル / ネットワーク ドライブ) は要手動確認 (ネットワークのパスには問い合わせない)。
/// </summary>
public sealed class RecycleBinProbeTests
{
    [Theory]
    [InlineData(@"C:\02_文書\20261106_【ABC】見積.xlsx", @"C:\")]
    [InlineData(@"C:\a\b", @"C:\")]
    [InlineData(@"D:\a", @"D:\")]
    [InlineData(@"C:\", @"C:\")]
    [InlineData(@"\\192.0.2.10\共有_サンプル課\02_文書\a.txt", @"\\192.0.2.10\共有_サンプル課")]
    [InlineData(@"\\192.0.2.10\共有_サンプル課\a", @"\\192.0.2.10\共有_サンプル課")]
    public void RootOf_TakesTheRootOfThePath(string path, string expected)
    {
        Assert.Equal(expected, RecycleBinProbe.RootOf(path));
    }

    /// <summary>
    /// 長いパスの <c>\\?\</c> 付き (final F5): <see cref="Path.GetPathRoot(string)"/> は <c>\\?\C:\</c> を返し、API が受け付けないことがある。
    /// 接頭辞を外してから根を取る (ローカルは <c>C:\</c>、UNC は <c>\\server\share</c>)。
    /// </summary>
    [Theory]
    [InlineData(@"\\?\C:\a\b", @"C:\")]
    [InlineData(@"\\?\UNC\192.0.2.10\共有_サンプル課\a", @"\\192.0.2.10\共有_サンプル課")]
    public void RootOf_StripsTheDevicePrefix(string path, string expected)
    {
        Assert.Equal(expected, RecycleBinProbe.RootOf(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("相対\\a.txt")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}")]
    public void RootOf_NoRootForRelativeOrShellNames(string path)
    {
        Assert.Null(RecycleBinProbe.RootOf(path));
    }

    /// <summary>上限より早く答えた見分けは、その答えのまま。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithinLimit_FastAnswer_IsKept(bool answer)
    {
        Assert.Equal(answer, await RecycleBinProbe.WithinLimitAsync(() => answer, TimeSpan.FromSeconds(5)));
    }

    /// <summary>
    /// 応答の遅い共有 (final F5): 上限を過ぎたら答えを待たずに「送れない」(安全な側の文言)。置いていった問い合わせは自分で終わる。
    /// </summary>
    [Fact]
    public async Task WithinLimit_SlowAnswer_IsCannotRecycle_WithoutWaitingForIt()
    {
        using var release = new ManualResetEventSlim(false);
        var finished = new TaskCompletionSource();
        var watch = Stopwatch.StartNew();

        var result = await RecycleBinProbe.WithinLimitAsync(() =>
        {
            try
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return true;
            }
            finally
            {
                finished.TrySetResult();
            }
        }, TimeSpan.FromMilliseconds(200));
        var elapsed = watch.Elapsed;

        Assert.False(result);
        Assert.True(elapsed < TimeSpan.FromSeconds(3), $"上限 200 ms で戻る ({elapsed.TotalMilliseconds:0} ms)");
        Assert.False(finished.Task.IsCompleted);
        release.Set();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>見分けが投げても「送れない」(呼び出し元へ例外を出さない)。</summary>
    [Fact]
    public async Task WithinLimit_ThrowingProbe_IsCannotRecycle()
    {
        Assert.False(await RecycleBinProbe.WithinLimitAsync(() => throw new InvalidOperationException("見分けの失敗"), TimeSpan.FromSeconds(5)));
    }
}
