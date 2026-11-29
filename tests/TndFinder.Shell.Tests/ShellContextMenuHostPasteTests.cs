using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using TndFinder.Core.Undo;

namespace TndFinder.Shell.Tests;

/// <summary>
/// Task 5 修正 T3: 貼り付けの verb (verb のスレッド) を、終了時の待ちと WARN のために数える。verb の中身はテストの差し替え
/// (<see cref="ShellContextMenuHost.FolderVerbOverrideForTest"/>) で、クリップボードにもシェルにも触れない。
/// </summary>
public sealed class ShellContextMenuHostPasteTests : IDisposable
{
    private readonly string _logDir = Path.Combine(Path.GetTempPath(), "TndFinder-MenuHost-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AppLog _log;

    public ShellContextMenuHostPasteTests()
    {
        Directory.CreateDirectory(_logDir);
        _log = new AppLog(_logDir, new SystemClock());
    }

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_logDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task A_running_paste_is_counted_and_a_queued_one_is_cancelled_and_counted_at_shutdown()
    {
        var host = new ShellContextMenuHost(_log);
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        host.FolderVerbOverrideForTest = (_, _) =>
        {
            started.Set();
            release.Wait(10_000);
            return new ShellPasteResult(true, Array.Empty<string>());
        };
        var first = host.InvokeFolderVerbAsync(new IntPtr(1), @"C:\架空_貼り付け先", "paste");
        Assert.True(started.Wait(5000));
        var second = host.InvokeFolderVerbAsync(new IntPtr(1), @"C:\架空_貼り付け先", "paste");

        Assert.Equal(1, host.PastesRunning);
        Assert.True(host.PastesInFlight);

        var dispose = Task.Run(host.Dispose);
        // 眠らずに、待っている貼り付けが取り消しになるまで待つ (上限つき。Dispose は、走っている仕事を待つ前に、待っている仕事を取り消す。通しのレビュー V3)
        Assert.True(SpinWait.SpinUntil(() => second.IsCanceled, 10_000));
        release.Set();
        await dispose;
        await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        // 取り消しの数えはタスクの継続で入る (タスクの完了の直後に別のスレッドで)
        SpinWait.SpinUntil(() => host.PastesCancelled == 1, 2000);

        Assert.Equal(0, host.PastesRunning);
        Assert.Equal(1, host.PastesCancelled);
        Assert.False(host.PastesInFlight);
    }

    // ---- 「元に戻す」0.3.0 Task 12: verb を呼ぶ直前の、クリップボードの更新番号の見直し ----
    // クリップボードの読み取り・更新番号の読み直し・verb は、どれもインスタンスの差し替え口だけを通す (本物のクリップボードとシェルに触れない)。

    private const string Destination = @"K:\共有\案件B";

    private static ClipboardFiles CutOf(uint sequence, params string[] paths) => new(paths, true, 2, sequence);

    /// <summary>差し替えを付けた host で 1 回貼り付ける。差し替えの中では数えて控えるだけ (主張は外で)。</summary>
    private async Task<(ShellPasteResult Result, int VerbCalls, int SequenceReads)> PasteWith(
        string verb, Func<ClipboardFiles?> clipboard, uint sequenceAtVerb)
    {
        using var host = new ShellContextMenuHost(_log);
        var verbCalls = 0;
        var sequenceReads = 0;
        host.ClipboardFilesForTest = clipboard;
        host.ClipboardSequenceForTest = () =>
        {
            Interlocked.Increment(ref sequenceReads);
            return sequenceAtVerb;
        };
        host.FolderVerbOverrideForTest = (_, _) =>
        {
            Interlocked.Increment(ref verbCalls);
            return new ShellPasteResult(true, Array.Empty<string>());
        };
        var result = await host.InvokeFolderVerbAsync(new IntPtr(1), Destination, verb);
        return (result, verbCalls, sequenceReads);
    }

    [Fact]
    public async Task Paste_ClipboardSequenceChangedBeforeTheVerb_DoesNotInvoke_AndReportsClipboardChanged()
    {
        var (result, verbCalls, sequenceReads) = await PasteWith("paste", () => CutOf(41, @"K:\共有\案件A\報告書.txt"), sequenceAtVerb: 42);

        Assert.Equal(0, verbCalls);
        Assert.Equal(1, sequenceReads);
        Assert.True(result.ClipboardChanged);
        Assert.False(result.Invoked);
        Assert.Empty(result.MovedFrom);
    }

    [Fact]
    public async Task Paste_ClipboardSequenceUnchanged_InvokesOnce()
    {
        var (result, verbCalls, sequenceReads) = await PasteWith("paste", () => CutOf(41, @"K:\共有\案件A\報告書.txt"), sequenceAtVerb: 41);

        Assert.Equal(1, verbCalls);
        Assert.Equal(1, sequenceReads);
        Assert.False(result.ClipboardChanged);
        Assert.True(result.Invoked);
    }

    [Fact]
    public async Task Paste_ClipboardCouldNotBeOpened_InvokesAsBefore_WithoutComparing()
    {
        var (result, verbCalls, sequenceReads) = await PasteWith("paste", () => null, sequenceAtVerb: 42);

        Assert.Equal(1, verbCalls);
        Assert.Equal(0, sequenceReads);
        Assert.False(result.ClipboardChanged);
    }

    [Fact]
    public async Task PasteLink_DoesNotReadTheClipboard_AndInvokes()
    {
        var clipboardReads = 0;
        var (result, verbCalls, sequenceReads) = await PasteWith("pastelink", () =>
        {
            Interlocked.Increment(ref clipboardReads);
            return CutOf(41, @"K:\共有\案件A\報告書.txt");
        }, sequenceAtVerb: 42);

        Assert.Equal(0, clipboardReads);
        Assert.Equal(1, verbCalls);
        Assert.Equal(0, sequenceReads);
        Assert.False(result.ClipboardChanged);
    }

    [Fact]
    public void ClipboardSeams_WithoutTheVerbOverride_Throw_InsteadOfTouchingTheShell()
    {
        using var host = new ShellContextMenuHost(_log);
        host.ClipboardFilesForTest = () => CutOf(41, @"K:\共有\案件A\報告書.txt");
        Assert.Throws<InvalidOperationException>(() => { _ = host.InvokeFolderVerbAsync(new IntPtr(1), Destination, "paste"); });
    }

    // ---- 読む順 (I2): 更新番号は、データを全部読んだあとに読む。本物のクリップボードには触れない (読み取りは差し替えの関数) ----

    [Fact]
    public void ComposeClipboardRead_ReadsTheSequenceAfterAllTheData()
    {
        // 遅延レンダリングの実体化で番号が 1 つ進む、という仕様を真似る: データを読む前は 41、読んだあとは 42
        var order = new List<string>();
        var sequence = 41u;
        var clip = ShellContextMenuHost.ComposeClipboardRead(
            () => { order.Add("effect"); sequence = 42; return 2u; },
            () => { order.Add("files"); sequence = 42; return (new[] { @"K:\共有\案件A\報告書.txt" }, true); },
            () => { order.Add("sequence"); return sequence; });

        Assert.Equal(new[] { "effect", "files", "sequence" }, order);
        Assert.Equal(42u, clip.Sequence);
        Assert.Equal(new[] { @"K:\共有\案件A\報告書.txt" }, clip.Paths);
        Assert.True(clip.Complete);
        Assert.Equal(2u, clip.Effect);
    }

    [Fact]
    public void ComposeClipboardRead_NoHdrop_StillReadsTheSequenceLast()
    {
        var order = new List<string>();
        var clip = ShellContextMenuHost.ComposeClipboardRead(
            () => { order.Add("effect"); return null; },
            () => { order.Add("files"); return null; },
            () => { order.Add("sequence"); return 7u; });

        Assert.Equal(new[] { "effect", "files", "sequence" }, order);
        Assert.Empty(clip.Paths);
        Assert.False(clip.Complete);
        Assert.Null(clip.Effect);
        Assert.Equal(7u, clip.Sequence);
    }

    // ---- 今までの MovedFrom の値を、広げた読み取りの上に作り直す ----

    [Fact]
    public void CutSourcesOf_Cut_ReturnsThePaths()
    {
        var clip = CutOf(41, @"K:\共有\案件A\報告書.txt", @"K:\共有\案件A\見積.xlsx");
        Assert.Equal(new[] { @"K:\共有\案件A\報告書.txt", @"K:\共有\案件A\見積.xlsx" }, ShellContextMenuHost.CutSourcesOf(clip));
    }

    [Theory]
    [InlineData(1u)] // コピー
    [InlineData(3u)] // コピーと移動
    [InlineData(4u)] // リンクだけ
    public void CutSourcesOf_NotACut_Empty(uint effect)
    {
        var clip = new ClipboardFiles(new[] { @"\\192.0.2.10\共有\見積.xlsx" }, true, effect, 41);
        Assert.Empty(ShellContextMenuHost.CutSourcesOf(clip));
    }

    [Fact]
    public void CutSourcesOf_NoEffect_OrNotOpened_Empty()
    {
        Assert.Empty(ShellContextMenuHost.CutSourcesOf(new ClipboardFiles(new[] { @"\\192.0.2.10\共有\見積.xlsx" }, true, null, 41)));
        Assert.Empty(ShellContextMenuHost.CutSourcesOf(null));
    }

    [Fact]
    public void CutSourcesOf_CutButSomePathsUnread_ReturnsTheReadOnes()
    {
        // 今までどおり、読めたパスだけを返す (全部を読めたかは、道の判定の側が見る)
        var clip = new ClipboardFiles(new[] { @"K:\共有\案件A\報告書.txt" }, false, 2, 41);
        Assert.Equal(new[] { @"K:\共有\案件A\報告書.txt" }, ShellContextMenuHost.CutSourcesOf(clip));
    }
}
