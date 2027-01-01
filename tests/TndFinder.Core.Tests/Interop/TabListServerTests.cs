using System.IO.Pipes;
using System.Text.Json;
using TndFinder.Core.Interop;
using TndFinder.Core.Logging;
using TndFinder.Core.Time;

namespace TndFinder.Core.Tests.Interop;

public sealed class TabListServerTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly string _dir = Directory.CreateTempSubdirectory("tnd-tablist-").FullName;
    private readonly string _pipe = "tnd-test-" + Guid.NewGuid().ToString("N");
    private readonly AppLog _log;

    public TabListServerTests()
    {
        _log = new AppLog(_dir, new SystemClock());
    }

    public void Dispose()
    {
        _log.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private NamedPipeServerStream Create() =>
        new(_pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0);

    private static IReadOnlyCollection<TabListRow> OneTab() => new[] { new TabListRow("見本", @"C:\見本", "親", default) };

    /// <summary>つなぐ。前の相手の片付けの間はつながらないことがあるので、時間内は待つ。</summary>
    private async Task<NamedPipeClientStream> ConnectAsync()
    {
        var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync((int)Limit.TotalMilliseconds);
        return client;
    }

    private async Task<byte[]> AskAsync(byte request = TabListMessage.Request)
    {
        await using var client = await ConnectAsync();
        using var cts = new CancellationTokenSource(Limit);
        await client.WriteAsync(new[] { request }, cts.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int n;
        while ((n = await client.ReadAsync(chunk, cts.Token)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (chunk[n - 1] == TabListMessage.EndOfMessage)
            {
                break;
            }
        }
        return buffer.ToArray();
    }

    private static string? FirstName(byte[] message) =>
        JsonDocument.Parse(message.AsMemory(0, message.Length - 1)).RootElement.GetProperty("tabs")[0].GetProperty("name").GetString();

    [Fact]
    public async Task AnswersEachRequest_AndCollectsOnlyWhenAsked()
    {
        var collected = 0;
        using var server = TabListServer.Start(Create, () => { Interlocked.Increment(ref collected); return OneTab(); }, _log);
        Assert.Equal(0, Volatile.Read(ref collected));
        Assert.Equal("見本", FirstName(await AskAsync()));
        Assert.Equal("見本", FirstName(await AskAsync()));
        Assert.Equal(2, Volatile.Read(ref collected));
    }

    [Fact]
    public async Task UnknownRequest_GetsNothing_AndDoesNotCollect()
    {
        var collected = 0;
        using var server = TabListServer.Start(Create, () => { Interlocked.Increment(ref collected); return OneTab(); }, _log);
        Assert.Empty(await AskAsync(request: 0x7F));
        Assert.Equal(0, Volatile.Read(ref collected));
        Assert.NotEmpty(await AskAsync());
    }

    [Fact]
    public async Task CannotCollectNow_ClosesWithoutAReply()
    {
        using var server = TabListServer.Start(Create, () => null, _log);
        Assert.Empty(await AskAsync());
    }

    [Fact]
    public async Task ACollectorThatThrows_DoesNotStopTheServer()
    {
        var first = true;
        using var server = TabListServer.Start(Create, () =>
        {
            if (first)
            {
                first = false;
                throw new InvalidOperationException();
            }
            return OneTab();
        }, _log);
        Assert.Empty(await AskAsync());
        Assert.Equal("見本", FirstName(await AskAsync()));
    }

    [Fact]
    public async Task ASilentClient_IsDroppedAfterTheTimeout()
    {
        using var server = TabListServer.Start(Create, OneTab, _log, exchangeTimeout: TimeSpan.FromMilliseconds(200));
        await using var silent = await ConnectAsync();
        // 何も頼まずにつないだままの相手は、受け口の側から閉じられ、そのあとの相手に答える
        using var cts = new CancellationTokenSource(Limit);
        Assert.Equal(0, await silent.ReadAsync(new byte[1], cts.Token));
        Assert.Equal("見本", FirstName(await AskAsync()));
    }

    [Fact]
    public async Task Stop_ClosesTheServer()
    {
        var server = TabListServer.Start(Create, OneTab, _log);
        Assert.NotEmpty(await AskAsync());
        server.Stop();
        server.Dispose();
        await using var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(200));
    }

    [Fact]
    public void PipeName_DiffersFromTheSingleInstancePipe() =>
        Assert.Equal("TndFinder.x-0A1B2C3D.Tabs", TabListServer.PipeNameFor("TndFinder.x-0A1B2C3D"));
}
