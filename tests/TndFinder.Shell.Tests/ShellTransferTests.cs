using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using TndFinder.Core.Undo;
using Xunit.Abstractions;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 「元に戻す」(0.3.0) Task 13a: 自前の貼り付けの移動 (<see cref="ShellTransfer"/>。設計書 5.2、6.2、8.2) と、道を決める口 (<see cref="ShellContextMenuHost.PlanPasteAsync"/>。設計書 8.1)。
/// 全部の <c>IFileOperation</c> は、テストの一時フォルダー (%TEMP% の下。ボリュームをまたぐテストは、リポジトリの下の git 管理外の場所) の中だけで、
/// 窓を出さない 4 つのフラグつき (<see cref="ShellFileOps.QuietForTests"/>。<see cref="QuietShellOperations"/> が立てる) で走る。
/// クリップボードは、インスタンスの差し替え口 (<see cref="ShellContextMenuHost.ClipboardFilesForTest"/> など) だけを通す (本物を開かない・読まない・空にしない)。
/// 読みは本物 (<see cref="UndoStat"/>)。<see cref="UndoStat.ReadOverrideForTest"/> を使うほかのクラスと並んで走らせない (<see cref="TimingCollection"/>)。
/// 主張は、差し込み口の外で行う (差し込み口の中では、物を置く・消す・控えるだけ)。
/// </summary>
[Collection(nameof(TimingCollection))]
public sealed class ShellTransferTests : IDisposable
{
    private const uint Sequence = 41;

    private readonly ITestOutputHelper _output;
    private readonly string _root;
    private readonly AppLog _log;
    private readonly ShellStaWorker _transfer;

    public ShellTransferTests(ITestOutputHelper output)
    {
        _output = output;
        _root = Path.Combine(Path.GetTempPath(), "tndfinder-transfer-" + Guid.NewGuid().ToString("N"));
        var logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(logDir);
        _log = new AppLog(logDir, new SystemClock());
        _transfer = new ShellStaWorker();
    }

    public void Dispose()
    {
        UndoStat.ReadOverrideForTest = null;
        _transfer.Dispose();
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- 道具 ----

    private ShellTransfer NewTransfer() => new(IntPtr.Zero, _log, _transfer);

    private string Dir(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Write(string path, string text)
    {
        File.WriteAllText(path, text);
        return path;
    }

    private static ItemId IdOf(string path)
    {
        var read = UndoStat.Read(path);
        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.NotNull(read.Id);
        return read.Id!.Value;
    }

    private static bool IsMissing(string path) => UndoStat.Read(path).Kind is UndoReadKind.Missing or UndoReadKind.PathMissing;

    private static string Tree(string folder) =>
        string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(folder, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/"))
            .OrderBy(s => s, StringComparer.Ordinal));

    private static ClipboardFiles Cut(params string[] paths) => new(paths, true, 2, Sequence);

    /// <summary>クリップボードの読み取りを差し替えた host (本物のクリップボードを開かない)。</summary>
    private ShellContextMenuHost HostWith(ClipboardFiles? clip) => new(_log) { ClipboardFilesForTest = () => clip };

    private async Task<PastePlan> PlanAsync(string destination, ClipboardFiles? clip, CutMemory? memory = null)
    {
        using var host = HostWith(clip);
        return await host.PlanPasteAsync(destination, memory);
    }

    /// <summary>道を決める口を本物の読みで通し、自前の移動の求めを受け取る (OwnMove でなければ落とす)。</summary>
    private async Task<TransferRequest> RequestFor(string destination, params string[] sources)
    {
        var plan = await PlanAsync(destination, Cut(sources));
        Assert.Equal(PasteRoute.OwnMove, plan.Route);
        Assert.NotNull(plan.Request);
        return plan.Request!;
    }

    private static UndoRecord MoveRecord(IReadOnlyList<UndoItem> items) =>
        new(Guid.NewGuid(), UndoKind.Move, items, 0, Path.GetFileName(items[0].Before), null);

    private static string? RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TndFinder.sln")))
            {
                return dir.FullName;
            }
        }
        return null;
    }

    /// <summary>%TEMP% と別のボリュームに作る一時の場所 (リポジトリの下の git 管理外)。同じボリュームしか無ければ null。</summary>
    private string? OtherVolumeRoot()
    {
        var repo = RepoRoot();
        if (repo is null || string.Equals(Path.GetPathRoot(repo), Path.GetPathRoot(_root), StringComparison.OrdinalIgnoreCase))
        {
            _output.WriteLine($"飛ばした: 2 つ目の場所が %TEMP% と同じボリューム、またはリポジトリの根が見つからない ({repo ?? "なし"})");
            return null;
        }
        return Path.Combine(repo, ".superpowers", "test-tmp", Guid.NewGuid().ToString("N"));
    }

    private static void DeleteQuietly(string? folder)
    {
        if (folder is null)
        {
            return;
        }
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- 移動して記録する ----

    [Fact]
    public async Task Move_ThreeFiles_RecordsThree_AllMoved()
    {
        var a = Dir("three", "元");
        var b = Dir("three", "先");
        var files = new[] { "報告書.txt", "見積.xlsx", "メモ.txt" }.Select(n => Write(Path.Combine(a, n), n)).ToArray();
        var ids = files.Select(IdOf).ToArray();
        var parentId = IdOf(a);
        var transfer = NewTransfer();

        var result = await transfer.RunAsync(await RequestFor(b, files));

        Assert.Equal(TransferOutcome.Done, result.Outcome);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal(0, result.NotRecorded);
        Assert.True(result.AllMoved);
        Assert.Null(result.RenamedTo);
        Assert.Equal(0, result.RenamedCount);
        for (var i = 0; i < files.Length; i++)
        {
            var item = result.Items.Single(x => string.Equals(x.Before, files[i], StringComparison.OrdinalIgnoreCase));
            Assert.Equal(Path.Combine(b, Path.GetFileName(files[i])), item.After, ignoreCase: true);
            Assert.Equal(ids[i], item.Stamp.Id);
            Assert.Equal(parentId, item.BeforeParent);
            Assert.True(IsMissing(files[i]));
            Assert.Equal(Path.GetFileName(files[i]), File.ReadAllText(item.After));
        }
        // 製品のフラグ 3 つに、テストの窓を出さない 4 つが足されて走った
        Assert.Equal(ShellTransfer.MoveFlags | OperationFlags.NoUI, transfer.LastOptionsForTest);
    }

    [Fact]
    public async Task Move_Folder_RecordsTopLevelOnly()
    {
        var a = Dir("folder", "元");
        var b = Dir("folder", "先");
        var folder = Dir("folder", "元", "案件A");
        Write(Path.Combine(folder, "x.txt"), "x");
        Write(Path.Combine(Dir("folder", "元", "案件A", "下"), "y.txt"), "y");
        var id = IdOf(folder);

        var result = await NewTransfer().RunAsync(await RequestFor(b, folder));

        var item = Assert.Single(result.Items);
        var after = Path.Combine(b, "案件A");
        Assert.Equal(after, item.After, ignoreCase: true);
        Assert.Equal(id, item.Stamp.Id);
        Assert.True(item.Stamp.IsDirectory);
        Assert.Equal(UndoStat.ChildNames(after), item.Stamp.ChildNames);
        Assert.Equal(0, result.NotRecorded);
        Assert.True(result.AllMoved);
        Assert.True(IsMissing(folder));
        Assert.True(Directory.Exists(a));
    }

    // ---- 確かめのあとに同じ名前ができた: 上書きも統合もしない ----

    [Fact]
    public async Task Move_NameAppearsAtDestination_AfterCheck_NoOverwrite_RenamedInstead()
    {
        var a = Dir("collide", "元");
        var b = Dir("collide", "先");
        var file = Write(Path.Combine(a, "見積.xlsx"), "動かす物");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.BetweenCheckAndRunForTest = () => File.WriteAllText(Path.Combine(b, "見積.xlsx"), "先に在った物");

        var result = await transfer.RunAsync(request);

        Assert.Equal("先に在った物", File.ReadAllText(Path.Combine(b, "見積.xlsx")));
        Assert.NotNull(result.RenamedTo);
        Assert.NotEqual("見積.xlsx", result.RenamedTo);
        Assert.Equal(1, result.RenamedCount);
        var item = Assert.Single(result.Items);
        Assert.Equal(Path.Combine(b, result.RenamedTo!), item.After, ignoreCase: true);
        Assert.Equal("動かす物", File.ReadAllText(item.After));
        Assert.True(result.AllMoved);
        _output.WriteLine($"別の名前: {result.RenamedTo}");
    }

    [Fact]
    public async Task Move_FolderAppearsAtDestination_AfterCheck_NoMerge()
    {
        var b = Dir("nomerge", "先");
        var folder = Dir("nomerge", "元", "案件A");
        Write(Path.Combine(folder, "a.txt"), "動かす中身");
        var request = await RequestFor(b, folder);
        var transfer = NewTransfer();
        transfer.BetweenCheckAndRunForTest = () => Write(Path.Combine(Directory.CreateDirectory(Path.Combine(b, "案件A")).FullName, "z.txt"), "先に在った中身");

        var result = await transfer.RunAsync(request);

        Assert.Equal("z.txt=先に在った中身", Tree(Path.Combine(b, "案件A")));
        Assert.NotNull(result.RenamedTo);
        var item = Assert.Single(result.Items);
        Assert.Equal("a.txt=動かす中身", Tree(item.After));
        Assert.True(IsMissing(folder));
    }

    // ---- 待っている間に変わった: 何もしない ----

    [Fact]
    public async Task Move_SourceReplacedWhileWaiting_ChangedWhileWaiting_NothingMoves()
    {
        var a = Dir("replaced", "元");
        var b = Dir("replaced", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "前の物");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.BeforeStartForTest = () =>
        {
            File.Delete(file);
            File.WriteAllText(file, "作り直した物");
        };

        var result = await transfer.RunAsync(request);

        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.NotRecorded);
        Assert.False(result.AllMoved);
        Assert.Equal("作り直した物", File.ReadAllText(file));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    [Fact]
    public async Task Move_DestinationReplacedWhileWaiting_ChangedWhileWaiting()
    {
        var a = Dir("dest-replaced", "元");
        var b = Dir("dest-replaced", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.BeforeStartForTest = () =>
        {
            Directory.Delete(b);
            Directory.CreateDirectory(b);
        };

        var result = await transfer.RunAsync(request);

        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.NotRecorded);
        Assert.Equal("本文", File.ReadAllText(file));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    // ---- 一部だけ移った ----

    [Fact]
    public async Task Move_OneSourceLocked_RecordsTheOthers_AllMovedFalse()
    {
        var a = Dir("locked", "元");
        var b = Dir("locked", "先");
        var files = new[] { "報告書.txt", "見積.xlsx", "メモ.txt" }.Select(n => Write(Path.Combine(a, n), n)).ToArray();
        var request = await RequestFor(b, files);
        TransferResult result;
        using (new FileStream(files[1], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await NewTransfer().RunAsync(request);
        }

        Assert.Equal(2, result.Items.Count);
        Assert.DoesNotContain(result.Items, i => string.Equals(i.Before, files[1], StringComparison.OrdinalIgnoreCase));
        Assert.False(result.AllMoved);
        Assert.Equal(0, result.NotRecorded);
        Assert.Equal("見積.xlsx", File.ReadAllText(files[1]));
        Assert.True(IsMissing(files[0]));
        Assert.True(IsMissing(files[2]));
        _output.WriteLine($"結論 {result.Outcome}、記録 {result.Items.Count}、記録なし {result.NotRecorded}");
    }

    /// <summary>
    /// 移ったあとに元の場所へ別の物が現れた (その項目の通知の中で、元のパスに同じ名前のファイルを作る): 「返った直後に元のパスが無い」と読めないので、記録に入れず、
    /// 起きたかもしれない側に数え、全部が移ったとは言わない (設計書 5.2、8.2)。
    /// </summary>
    [Fact]
    public async Task Move_SourceReappearsAfterItsNotice_NotRecorded_AllMovedFalse()
    {
        var a = Dir("reappear", "元");
        var b = Dir("reappear", "先");
        var report = Write(Path.Combine(a, "報告書.txt"), "動かした物");
        var memo = Write(Path.Combine(a, "メモ.txt"), "メモ");
        var request = await RequestFor(b, report, memo);
        var transfer = NewTransfer();
        transfer.AfterNoticeForTest = source =>
        {
            if (string.Equals(source, report, StringComparison.OrdinalIgnoreCase))
            {
                File.WriteAllText(source, "あとから現れた物");
            }
        };

        var result = await transfer.RunAsync(request);

        var item = Assert.Single(result.Items);
        Assert.Equal(memo, item.Before, ignoreCase: true);
        Assert.Equal(1, result.NotRecorded);
        Assert.False(result.AllMoved);
        Assert.Equal("動かした物", File.ReadAllText(Path.Combine(b, "報告書.txt")));
        Assert.Equal("あとから現れた物", File.ReadAllText(report));
    }

    // ---- ボリュームをまたぐ ----

    [Fact]
    public async Task Move_AcrossVolumes_RecordsWithNewIds()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            Directory.CreateDirectory(a);
            var files = new[] { "報告書.txt", "見積.xlsx" }.Select(n => Write(Path.Combine(a, n), n)).ToArray();
            var ids = files.Select(IdOf).ToArray();
            var b = Dir("across-files", "先");

            var result = await NewTransfer().RunAsync(await RequestFor(b, files));

            _output.WriteLine($"走った: {Path.GetPathRoot(other)} から {Path.GetPathRoot(_root)}");
            Assert.Equal(2, result.Items.Count);
            Assert.True(result.AllMoved);
            Assert.Equal(0, result.NotRecorded);
            for (var i = 0; i < files.Length; i++)
            {
                var item = result.Items.Single(x => string.Equals(x.Before, files[i], StringComparison.OrdinalIgnoreCase));
                Assert.NotEqual(ids[i].Volume, item.Stamp.Id.Volume);
                Assert.Equal(IdOf(item.After), item.Stamp.Id);
                Assert.True(IsMissing(files[i]));
            }
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    /// <summary>
    /// ボリュームをまたぐフォルダーの移動 (設計書 6.2、V5): フォルダーの通知は中身を移す前に来るので、直下の名前は返った直後に読む。控えの直下の名前が、移した先の直下の
    /// 2 つの名前の集まりと同じ (通知の中で読む作りでは、空のフォルダーの集まりになって落ちる)。続けて <see cref="ShellUndo"/> で戻せる。来た通知の順を出力に書く。
    /// </summary>
    [Fact]
    public async Task Move_FolderAcrossVolumes_StampHasItsChildNames_ThenUndoRestores()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            var folder = Path.Combine(a, "案件A");
            Directory.CreateDirectory(folder);
            Write(Path.Combine(folder, "a.txt"), "あ");
            Write(Path.Combine(folder, "b.txt"), "い");
            var tree = Tree(folder);
            var b = Dir("across-folder", "先");
            var transfer = NewTransfer();
            var notices = new List<string>();
            transfer.NoticeSourcesForTest = notices;
            var entriesAtFolderNotice = -1;
            transfer.AfterNoticeForTest = source =>
            {
                // 控えるだけ: フォルダーの通知の時点で、移した先の直下に在った物の数
                if (string.Equals(source, folder, StringComparison.OrdinalIgnoreCase))
                {
                    entriesAtFolderNotice = Directory.EnumerateFileSystemEntries(Path.Combine(b, "案件A")).Count();
                }
            };

            var result = await transfer.RunAsync(await RequestFor(b, folder));

            _output.WriteLine("通知の順: " + string.Join(" → ", notices.Select(n => Path.GetRelativePath(a, n))));
            _output.WriteLine($"フォルダーの通知の時点で、移した先の直下に在った物: {entriesAtFolderNotice} 個");
            var item = Assert.Single(result.Items);
            var after = Path.Combine(b, "案件A");
            Assert.Equal(UndoStat.ChildNames(after), item.Stamp.ChildNames);
            Assert.StartsWith("2:", item.Stamp.ChildNames);
            Assert.True(result.AllMoved);
            Assert.Equal(0, result.NotRecorded);
            // 積んだフォルダーの通知のほかに、中の項目の通知も来た (中の項目は記録に入らない)
            Assert.Contains(notices, n => string.Equals(n, folder, StringComparison.OrdinalIgnoreCase));
            Assert.True(notices.Count > 1);

            var undo = await new ShellUndo(IntPtr.Zero, _log, _transfer).ExecuteAsync(MoveRecord(result.Items), unverifiableLastTime: false);

            Assert.Equal(UndoOutcome.Proceed, undo.Decision.Outcome);
            Assert.Equal(1, undo.Report!.MovedUnverified);
            Assert.Equal(0, undo.Report.WrongObject);
            Assert.Equal(tree, Tree(folder));
            Assert.True(IsMissing(after));
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    // ---- 戻す ----

    [Fact]
    public async Task MoveThenUndo_RoundTrip()
    {
        var a = Dir("roundtrip", "元");
        var b = Dir("roundtrip", "先");
        var file = Write(Path.Combine(a, "見積.xlsx"), "表");
        var folder = Dir("roundtrip", "元", "案件A");
        Write(Path.Combine(folder, "x.txt"), "x");
        var fileId = IdOf(file);
        var folderId = IdOf(folder);
        var moved = await NewTransfer().RunAsync(await RequestFor(b, file, folder));
        Assert.Equal(2, moved.Items.Count);

        var undo = await new ShellUndo(IntPtr.Zero, _log, _transfer).ExecuteAsync(MoveRecord(moved.Items), unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.Proceed, undo.Decision.Outcome);
        Assert.Equal(2, undo.Report!.Done);
        Assert.Equal(fileId, IdOf(file));
        Assert.Equal(folderId, IdOf(folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    // ---- 保存した Web ページの対 (設計書 5.6) ----

    [Fact]
    public async Task Move_HtmlFile_LeavesItsFilesFolder()
    {
        var a = Dir("html", "元");
        var b = Dir("html", "先");
        var html = Write(Path.Combine(a, "ページ.html"), "<html></html>");
        var files = Dir("html", "元", "ページ_files");
        Write(Path.Combine(files, "a.txt"), "あ");

        var result = await NewTransfer().RunAsync(await RequestFor(b, html));

        Assert.Single(result.Items);
        Assert.True(File.Exists(Path.Combine(b, "ページ.html")));
        Assert.Equal("a.txt=あ", Tree(files));
        Assert.False(Directory.Exists(Path.Combine(b, "ページ_files")));
    }

    // ---- 受けない求め ----

    [Fact]
    public async Task RunAsync_Copy_NotSupported_NothingQueued()
    {
        var a = Dir("copy", "元");
        var b = Dir("copy", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file) with { Move = false };
        var transfer = NewTransfer();

        Assert.Throws<NotSupportedException>(() => { _ = transfer.RunAsync(request); });
        Assert.False(transfer.Running);
        Assert.Equal("本文", File.ReadAllText(file));
    }

    // ---- 道を決める口 (本物の読み) ----

    /// <summary>本当のパスの形 (13b の点検用の事実): <c>\\?\</c> の頭が付かず、書いてある一時フォルダーのパスと同じ形。先祖の数は段の数。</summary>
    [Fact]
    public async Task Plan_RealTempFolders_OwnMove_FinalPathHasNoDevicePrefix()
    {
        var a = Dir("plan", "元");
        var b = Dir("plan", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");

        var request = await RequestFor(b, file);

        _output.WriteLine($"書いてある: {b}");
        _output.WriteLine($"本当のパス: {request.DestinationFinalPath} / 先祖 {request.DestinationAncestorIds.Count}");
        Assert.False(request.DestinationFinalPath.StartsWith(@"\\?\", StringComparison.Ordinal));
        Assert.Equal(b, request.DestinationFinalPath, ignoreCase: true);
        Assert.Equal(b.TrimEnd('\\').Split('\\').Length - 1, request.DestinationAncestorIds.Count);
        Assert.Equal(IdOf(b), request.DestinationId);
        Assert.Equal(new[] { IdOf(file) }, request.SourceIds);
        Assert.Equal(Sequence, request.ClipboardSequence);
    }

    /// <summary>
    /// Codex 5 Z2: 読んだクリップボードの更新番号が 0 (読めなかった) なら、ほかが全部自前の道になる読みでも、求めを作らない (道は Shell)。
    /// 番号 0 の移動が走っていると、同じ切り取りの 2 つ目の貼り付けを「走っている」と見分けられず、終わったあとに覚えも作られない。
    /// </summary>
    [Fact]
    public async Task Plan_ClipboardSequenceZero_Shell_WithoutARequest()
    {
        var a = Dir("plan-seq0", "元");
        var b = Dir("plan-seq0", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");

        var plan = await PlanAsync(b, new ClipboardFiles(new[] { file }, true, 2, 0));

        Assert.Equal(PasteRoute.Shell, plan.Route);
        Assert.Null(plan.Request);
        Assert.NotNull(plan.Clipboard);
        // 見張り: 同じ読みで番号だけ 0 でなければ、自前の道 (ほかの条件で Shell になっていないこと)
        Assert.NotNull(await RequestFor(b, file));
    }

    [Fact]
    public async Task Plan_RealFoldersOnTheOtherVolume_OwnMove()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            var b = Path.Combine(other, "先");
            Directory.CreateDirectory(a);
            Directory.CreateDirectory(b);
            var file = Write(Path.Combine(a, "報告書.txt"), "本文");

            var request = await RequestFor(b, file);

            _output.WriteLine($"本当のパス: {request.DestinationFinalPath} / 先祖 {request.DestinationAncestorIds.Count}");
            Assert.Equal(b, request.DestinationFinalPath, ignoreCase: true);
            Assert.Equal(b.Split('\\').Length - 1, request.DestinationAncestorIds.Count);
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    [Fact]
    public async Task Plan_SameNameAtDestination_Shell()
    {
        var a = Dir("plan-same-name", "元");
        var b = Dir("plan-same-name", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        Write(Path.Combine(b, "報告書.txt"), "先に在る");

        var plan = await PlanAsync(b, Cut(file));

        Assert.Equal(PasteRoute.Shell, plan.Route);
        Assert.Null(plan.Request);
        Assert.NotNull(plan.Clipboard);
    }

    [Fact]
    public async Task Plan_CutIntoTheSameFolder_Nothing()
    {
        var a = Dir("plan-same-folder", "元");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");

        var plan = await PlanAsync(a, Cut(file));

        Assert.Equal(PasteRoute.Nothing, plan.Route);
        Assert.Null(plan.Request);
    }

    [Fact]
    public async Task Plan_Copy_Shell_AndTheClipboardCouldNotBeOpened_Shell()
    {
        var a = Dir("plan-copy", "元");
        var b = Dir("plan-copy", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");

        var copy = await PlanAsync(b, new ClipboardFiles(new[] { file }, true, 1, Sequence));
        var notOpened = await PlanAsync(b, null);

        Assert.Equal(PasteRoute.Shell, copy.Route);
        Assert.Null(copy.Request);
        Assert.Equal(PasteRoute.Shell, notOpened.Route);
        Assert.Null(notOpened.Clipboard);
    }

    // ---- 道を決める口: 本物のジャンクション (設計書 8.1、試作 V14) ----

    /// <summary>
    /// ジャンクション「近道」が切り取ったフォルダー「案件A」を指し、貼り付け先はその下 (<c>先\近道\下書き</c> = <c>元\案件A\下書き</c>)。書いてあるパスの先祖には
    /// 案件A が現れない (V14 で見つからなかった形)。本当のパスの先祖から見つけて、シェルに任せる。verb は差し替えで受ける (呼ばれた回数 1、自前の転送 0)。
    /// </summary>
    [Fact]
    public async Task Paste_DestinationIsJunctionToSource_RoutesToShell()
    {
        var source = Dir("junction-1", "元", "案件A");
        Dir("junction-1", "元", "案件A", "下書き");
        var link = Path.Combine(Dir("junction-1", "先"), "近道");
        await RoutesToShellThroughJunction(link, source, Path.Combine(link, "下書き"), source);
    }

    /// <summary>
    /// ジャンクション「近道」が切り取ったフォルダーの中 (<c>元\案件A\中</c>) を指し、貼り付け先はその下 (<c>先\x\近道\さらに</c> = <c>元\案件A\中\さらに</c>。
    /// 段の数は同じ)。書いてあるパスの先祖には案件A が現れない。本当のパスの先祖から見つけて、シェルに任せる。
    /// </summary>
    [Fact]
    public async Task Paste_DestinationIsInsideJunctionToSourceChild_RoutesToShell()
    {
        var source = Dir("junction-2", "元", "案件A");
        var inner = Dir("junction-2", "元", "案件A", "中");
        Dir("junction-2", "元", "案件A", "中", "さらに");
        var link = Path.Combine(Dir("junction-2", "先", "x"), "近道");
        await RoutesToShellThroughJunction(link, inner, Path.Combine(link, "さらに"), source);
    }

    private async Task RoutesToShellThroughJunction(string link, string target, string destination, string cutFolder)
    {
        try
        {
            if (!TestJunction.TryMake(link, target, out var why))
            {
                _output.WriteLine("飛ばした: ジャンクションを作れない (" + why + ")");
                return;
            }
            Assert.True(UndoStat.Read(link).IsReparse);
            var clip = Cut(cutFolder);
            using var host = HostWith(clip);
            var verbCalls = 0;
            host.ClipboardSequenceForTest = () => Sequence;
            host.FolderVerbOverrideForTest = (_, _) =>
            {
                Interlocked.Increment(ref verbCalls);
                return new ShellPasteResult(true, Array.Empty<string>());
            };
            var transfer = NewTransfer();

            // 13b の流れのとおり: 決める → Shell なら、読んだクリップボードを渡して verb を呼ぶ / OwnMove なら自前の転送
            var plan = await host.PlanPasteAsync(destination, null);
            var transfers = 0;
            if (plan.Route == PasteRoute.OwnMove)
            {
                transfers++;
            }
            else if (plan.Route == PasteRoute.Shell)
            {
                await host.InvokeFolderVerbAsync(new IntPtr(1), destination, "paste", plan.Clipboard);
            }

            _output.WriteLine($"道 {plan.Route}");
            Assert.Equal(PasteRoute.Shell, plan.Route);
            Assert.Null(plan.Request);
            Assert.Equal(1, verbCalls);
            Assert.Equal(0, transfers);
            Assert.False(transfer.Running);
            Assert.True(Directory.Exists(cutFolder));
        }
        finally
        {
            // ジャンクションそのものを先に外す (先の中身は消さない)
            try { Directory.Delete(link, recursive: false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- 切り取りの覚え (道を決める口の中) ----

    [Fact]
    public async Task Plan_CutMemoryHit_AnotherObjectAtTheCutPlace_Stop_WithoutRouting()
    {
        var a = Dir("memory-stop", "元");
        var b = Dir("memory-stop", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "あとからできた別の物");
        var memory = new CutMemory(Sequence, new[] { file }, new[] { IdOf(file) with { File = IdOf(file).File + 1 } });

        var plan = await PlanAsync(b, Cut(file), memory);

        Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
        Assert.Equal(PasteRoute.Nothing, plan.Route);
        Assert.Null(plan.Request);
    }

    [Fact]
    public async Task Plan_CutMemory_SameIdLeft_Pass_RoutesAsUsual()
    {
        var a = Dir("memory-pass", "元");
        var b = Dir("memory-pass", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "移らなかった物");
        // 同じ更新番号のクリップボードは、覚えたのと同じパスの並びを持つ (Codex 3a Q1 の 1 で、並びが違えば止めるようにした。前の組み立ては、覚えに
        // 「移り終わった物」を足していたが、クリップボードには無かった)。移り終わった物を含む形は InvokeFolderVerb_CutMemoryCheckRightBeforeTheVerb_… で見る
        var memory = new CutMemory(Sequence, new[] { file }, new[] { IdOf(file) });

        var plan = await PlanAsync(b, Cut(file), memory);

        Assert.Equal(CutMemoryVerdict.Pass, plan.CutMemory);
        Assert.Equal(PasteRoute.OwnMove, plan.Route);
    }

    [Fact]
    public async Task Plan_CutMemory_OtherSequence_Expired_RoutesAsUsual()
    {
        var a = Dir("memory-expired", "元");
        var b = Dir("memory-expired", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var memory = new CutMemory(Sequence - 1, new[] { file }, new[] { IdOf(file) with { File = 7 } });

        var plan = await PlanAsync(b, Cut(file), memory);

        Assert.Equal(CutMemoryVerdict.Expired, plan.CutMemory);
        Assert.Equal(PasteRoute.OwnMove, plan.Route);
    }

    [Fact]
    public void CheckCutMemory_RealReads_AnotherObject_Stop_AndMoved_Pass()
    {
        var a = Dir("memory-static", "元");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var id = IdOf(file);
        var gone = Path.Combine(a, "見積.xlsx");

        Assert.Equal(CutMemoryVerdict.Stop, ShellContextMenuHost.CheckCutMemory(
            new CutMemory(Sequence, new[] { file }, new[] { id with { File = id.File + 1 } }), Sequence, ShellContextMenuHost.CutMemoryMenuReadLimit));
        Assert.Equal(CutMemoryVerdict.Pass, ShellContextMenuHost.CheckCutMemory(
            new CutMemory(Sequence, new[] { gone, file }, new[] { id with { File = 7 }, id }), Sequence, ShellContextMenuHost.CutMemoryMenuReadLimit));
        Assert.Equal(CutMemoryVerdict.Expired, ShellContextMenuHost.CheckCutMemory(
            new CutMemory(Sequence, new[] { file }, new[] { id }), Sequence + 1, ShellContextMenuHost.CutMemoryMenuReadLimit));
        Assert.Equal(CutMemoryVerdict.NoMemory, ShellContextMenuHost.CheckCutMemory(null, Sequence, ShellContextMenuHost.CutMemoryMenuReadLimit));
    }

    // ---- verb に、読んだクリップボードを渡す (Ruling 18) ----

    [Fact]
    public async Task InvokeFolderVerb_WithTheReadClipboard_DoesNotReadAgain_AndComparesTheSequence()
    {
        var clipboardReads = 0;
        var verbCalls = 0;
        var sequenceAtVerb = Sequence + 1;
        using var host = new ShellContextMenuHost(_log)
        {
            ClipboardFilesForTest = () =>
            {
                Interlocked.Increment(ref clipboardReads);
                return Cut(@"K:\共有\案件A\報告書.txt");
            },
            ClipboardSequenceForTest = () => sequenceAtVerb,
            FolderVerbOverrideForTest = (_, _) =>
            {
                Interlocked.Increment(ref verbCalls);
                return new ShellPasteResult(true, Array.Empty<string>());
            },
        };

        var changed = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(@"K:\共有\案件A\報告書.txt"));
        sequenceAtVerb = Sequence;
        var same = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(@"K:\共有\案件A\報告書.txt"));
        var notOpened = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", null);

        Assert.Equal(0, clipboardReads);
        Assert.True(changed.ClipboardChanged);
        Assert.False(changed.Invoked);
        Assert.False(same.ClipboardChanged);
        Assert.True(same.Invoked);
        Assert.True(notOpened.Invoked);
        Assert.Equal(2, verbCalls);
    }

    // ---- クリップボードを空にする口 (差し替えだけ。本物は単体テストで通さない) ----

    [Fact]
    public async Task ClearClipboard_GoesThroughTheSeam_WithTheRequestSequence()
    {
        var asked = new List<uint>();
        using var host = new ShellContextMenuHost(_log)
        {
            ClearClipboardForTest = s =>
            {
                lock (asked)
                {
                    asked.Add(s);
                }
                return true;
            },
        };

        var cleared = await host.ClearClipboardIfUnchangedAsync(Sequence);

        Assert.True(cleared);
        Assert.Equal(new[] { Sequence }, asked);
    }

    [Fact]
    public void ClearClipboard_OtherSeamsWithoutTheClearSeam_Throw_InsteadOfTouchingTheClipboard()
    {
        using var host = HostWith(Cut(@"K:\共有\案件A\報告書.txt"));
        Assert.Throws<InvalidOperationException>(() => { _ = host.ClearClipboardIfUnchangedAsync(Sequence); });
    }

    [Fact]
    public void AncestorPathsOf_ParentFirst_RootLast()
    {
        Assert.Equal(new[] { @"K:\共有", @"K:\" }, ShellTransfer.AncestorPathsOf(@"K:\共有\案件A"));
        Assert.Equal(new[] { @"\\192.0.2.10\共有" }, ShellTransfer.AncestorPathsOf(@"\\192.0.2.10\共有\案件A"));
        Assert.Empty(ShellTransfer.AncestorPathsOf(@"K:\")!);
    }

    // ---- レビューのあとの直し (1 回目) ----

    /// <summary>
    /// I1: ボリュームをまたぐファイルの移動で、元のファイルを読み取りの共有 (消すことは許さない) で開いたままにする。写すことはできても、元を消せない。
    /// 写しが残っても残らなくても、「何も起きていない」とは言わない: 記録に入らず、起きたかもしれない数が 1 以上、全部が移ったとは言わない。
    /// 通知の HRESULT、写しが残ったか、元が同じ番号で残ったか、結論は出力に書く (主張にしない)。
    /// </summary>
    [Fact]
    public async Task Move_AcrossVolumes_SourceHeldWithoutDeleteShare_NeverReportedAsUntouched()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            Directory.CreateDirectory(a);
            var file = Write(Path.Combine(a, "報告書.txt"), "本文");
            var id = IdOf(file);
            var b = Dir("across-held", "先");
            var request = await RequestFor(b, file);
            var transfer = NewTransfer();
            var hresults = new List<int>();
            transfer.NoticeHResultsForTest = hresults;
            TransferResult result;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                result = await transfer.RunAsync(request);
            }

            var copy = Path.Combine(b, "報告書.txt");
            var sourceNow = UndoStat.Read(file);
            _output.WriteLine($"通知の HRESULT: {(hresults.Count == 0 ? "なし" : string.Join(", ", hresults.Select(h => $"0x{(uint)h:X8}")))}");
            _output.WriteLine($"写しが残った: {File.Exists(copy)}、元が同じ番号で残った: {sourceNow.Kind == UndoReadKind.Present && sourceNow.Id == id}");
            _output.WriteLine($"結論 {result.Outcome}、記録 {result.Items.Count}、記録なし {result.NotRecorded}、全部移った {result.AllMoved}");
            Assert.Empty(result.Items);
            Assert.True(result.NotRecorded >= 1);
            Assert.False(result.AllMoved);
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    /// <summary>M2: <c>PerformOperations</c> のあとに想定外の例外が出たら、タスクを例外で終わらせず、「起きたかもしれない」に倒す。</summary>
    [Fact]
    public async Task Move_UnexpectedExceptionAfterTheShellRan_ReportedAsMaybeChanged()
    {
        var a = Dir("after-run-throws", "元");
        var b = Dir("after-run-throws", "先");
        var files = new[] { "報告書.txt", "見積.xlsx" }.Select(n => Write(Path.Combine(a, n), n)).ToArray();
        var request = await RequestFor(b, files);
        var transfer = NewTransfer();
        transfer.AfterRunForTest = () => throw new InvalidOperationException("テストの想定外の例外");

        var result = await transfer.RunAsync(request);

        Assert.Equal(TransferOutcome.Done, result.Outcome);
        Assert.Empty(result.Items);
        Assert.Equal(2, result.NotRecorded);
        Assert.False(result.AllMoved);
    }

    /// <summary>M3 の 1: 待っている間に、貼り付け先の親が入れ替わった (貼り付け先の番号は同じ・先祖の番号が違う)。</summary>
    [Fact]
    public async Task Move_AncestorReplacedWhileWaiting_ChangedWhileWaiting()
    {
        var a = Dir("ancestor-replaced", "元");
        var parent = Dir("ancestor-replaced", "親");
        var b = Dir("ancestor-replaced", "親", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var destId = IdOf(b);
        var transfer = NewTransfer();
        transfer.BeforeStartForTest = () =>
        {
            var old = parent + "_前";
            Directory.Move(parent, old);
            Directory.CreateDirectory(parent);
            Directory.Move(Path.Combine(old, "先"), b);
        };

        var result = await transfer.RunAsync(request);

        Assert.Equal(destId, IdOf(b));
        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Empty(result.Items);
        Assert.Equal("本文", File.ReadAllText(file));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    /// <summary>M3 の 2: 待っている間に、貼り付け先への道の途中がジャンクションに置き換わった (本当のパスが求めと違う。番号はどれも同じ)。</summary>
    [Fact]
    public async Task Move_FinalPathChangedWhileWaiting_ChangedWhileWaiting()
    {
        var a = Dir("finalpath-changed", "元");
        var middle = Dir("finalpath-changed", "途中");
        var b = Dir("finalpath-changed", "途中", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var real = middle + "_本物";
        var transfer = NewTransfer();
        var made = false;
        var why = "";
        transfer.BeforeStartForTest = () =>
        {
            Directory.Move(middle, real);
            made = TestJunction.TryMake(middle, real, out why);
        };
        try
        {
            var result = await transfer.RunAsync(request);
            if (!made)
            {
                _output.WriteLine("飛ばした: ジャンクションを作れない (" + why + ")");
                return;
            }

            Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
            Assert.Empty(result.Items);
            Assert.Equal("本文", File.ReadAllText(file));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(real, "先")));
        }
        finally
        {
            // ジャンクションそのものを先に外す (先の中身は消さない)
            try { Directory.Delete(middle, recursive: false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// M3 の 3: 元の項目の番号が、貼り付け先の先祖に在る求め (元の項目が貼り付け先の親そのもの。道を決める口を通さずに組み立てる)。
    /// 先祖に元の番号が在る、で止まり、何も動かさない。
    /// </summary>
    [Fact]
    public async Task Move_SourceIdAmongTheAncestors_ChangedWhileWaiting()
    {
        var source = Dir("source-in-ancestors", "案件A");
        var b = Dir("source-in-ancestors", "案件A", "先");
        var tree = Tree(source);
        var final = UndoStat.FinalPath(b)!;
        var ancestors = ShellTransfer.AncestorPathsOf(final)!.Select(IdOf).ToArray();
        // 元の親の本当のパスも入れる (無い求めは、それだけで始めない (Codex 4 U5) ので、先祖の確かめを通らなくなる)
        var request = new TransferRequest(true, new[] { source }, b, new[] { IdOf(source) }, IdOf(b), Sequence, final, ancestors)
        {
            SourceParentFinalPath = UndoStat.FinalPath(Path.GetDirectoryName(source)!),
        };

        var result = await NewTransfer().RunAsync(request);

        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Empty(result.Items);
        Assert.Equal(tree, Tree(source));
    }

    // ---- Codex 3a の直し (Shell の層) ----

    /// <summary><see cref="UndoStat.ReadOverrideForTest"/> を通らない本物の読み (差し替えの中から呼ぶ)。</summary>
    private static UndoRead RealRead(string path)
    {
        using var handle = UndoStat.Open(path, follow: false, out var error);
        if (handle is null)
        {
            return error switch
            {
                NativeMethods.ERROR_FILE_NOT_FOUND => UndoRead.Missing,
                NativeMethods.ERROR_PATH_NOT_FOUND => UndoRead.PathMissing,
                _ => UndoRead.UnreachableWith(error),
            };
        }
        return UndoStat.ReadHandle(handle);
    }

    private static bool SameText(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Q1 の 1: 覚えが当たっているとき、元のパスは 1 回だけ読む (道を決める読みと同じ読み)。その読みで番号が覚えと違えば Stop。</summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_ReadsTheSourceOnce_AndStopsOnAnotherObject()
    {
        var a = Dir("q1-once", "元");
        var b = Dir("q1-once", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var id = IdOf(file);
        var memory = new CutMemory(Sequence, new[] { file }, new[] { id });
        var reads = 0;
        try
        {
            UndoStat.ReadOverrideForTest = path =>
            {
                var read = RealRead(path);
                if (SameText(path, file))
                {
                    Interlocked.Increment(ref reads);
                    return read with { Id = id with { File = id.File + 1 } };
                }
                return read;
            };

            var plan = await PlanAsync(b, Cut(file), memory);

            UndoStat.ReadOverrideForTest = null;
            Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
            Assert.Null(plan.Request);
            Assert.Equal(1, reads);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }
    }

    /// <summary>
    /// Q1 の 1: 覚えの確かめのあと・道を決める読みの前に、移り終わった場所に新しい物ができる (1 回目の読みは「無い」、2 回目からは「在る・新しい番号」)。
    /// 新しい物の番号で自前の移動の求めを作らない。
    /// </summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_ReplacementBetweenReads_NeverBuildsARequestForIt()
    {
        var a = Dir("q1-race", "元");
        var b = Dir("q1-race", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "あとからできた物");
        var oldId = IdOf(file) with { File = IdOf(file).File + 1 };
        var memory = new CutMemory(Sequence, new[] { file }, new[] { oldId });
        var reads = 0;
        try
        {
            UndoStat.ReadOverrideForTest = path =>
                SameText(path, file) && Interlocked.Increment(ref reads) == 1 ? UndoRead.Missing : RealRead(path);

            var plan = await PlanAsync(b, Cut(file), memory);

            UndoStat.ReadOverrideForTest = null;
            _output.WriteLine($"道 {plan.Route}、覚え {plan.CutMemory}、読み {reads} 回");
            Assert.NotEqual(PasteRoute.OwnMove, plan.Route);
            Assert.Null(plan.Request);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }
    }

    /// <summary>Q1 の 2: verb を呼ぶ直前に、覚えをもう一度確かめる。切り取った場所に別の物が在る → verb を呼ばずに CutMemoryStopped。</summary>
    [Fact]
    public async Task InvokeFolderVerb_CutMemoryCheckRightBeforeTheVerb_StopsWithoutInvoking()
    {
        var a = Dir("q1-verb", "元");
        var file = Write(Path.Combine(a, "報告書.txt"), "別の物");
        var gone = Path.Combine(a, "見積.xlsx");
        var id = IdOf(file);
        var verbCalls = 0;
        uint sequenceAtVerb = Sequence;
        using var host = new ShellContextMenuHost(_log)
        {
            ClipboardFilesForTest = () => Cut(file),
            ClipboardSequenceForTest = () => sequenceAtVerb,
            FolderVerbOverrideForTest = (_, _) =>
            {
                Interlocked.Increment(ref verbCalls);
                return new ShellPasteResult(true, Array.Empty<string>());
            },
        };

        var stopped = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(file),
            new CutMemory(Sequence, new[] { file }, new[] { id with { File = id.File + 1 } }));
        var passed = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(gone, file),
            new CutMemory(Sequence, new[] { gone, file }, new[] { id with { File = 7 }, id }));
        sequenceAtVerb = 0;
        var unreadable = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(file),
            new CutMemory(Sequence, new[] { file }, new[] { id }));

        Assert.True(stopped.CutMemoryStopped);
        Assert.False(stopped.Invoked);
        Assert.False(passed.CutMemoryStopped);
        Assert.True(passed.Invoked);
        Assert.True(unreadable.CutMemoryStopped);
        Assert.Equal(1, verbCalls);
    }

    /// <summary>Q11 の a: 覚えが在って、今の更新番号が 0 (読めなかった) → Expired ではなく Stop。</summary>
    [Fact]
    public async Task Plan_CutMemory_SequenceZero_Stop()
    {
        var a = Dir("q11-plan", "元");
        var b = Dir("q11-plan", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        using var host = new ShellContextMenuHost(_log) { ClipboardFilesForTest = () => null, ClipboardSequenceForTest = () => 0 };

        var plan = await host.PlanPasteAsync(b, new CutMemory(Sequence, new[] { file }, new[] { IdOf(file) }));

        Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
        Assert.Equal(PasteRoute.Nothing, plan.Route);
    }

    /// <summary>Q11 の b: verb の直前の見直しで、読んだ時か今の番号が 0 → 比べられないので、今までどおり verb を呼ぶ。</summary>
    [Fact]
    public async Task InvokeFolderVerb_SequenceZero_InvokesWithoutComparing()
    {
        var verbCalls = 0;
        uint sequenceAtVerb = 0;
        using var host = new ShellContextMenuHost(_log)
        {
            ClipboardFilesForTest = () => null,
            ClipboardSequenceForTest = () => sequenceAtVerb,
            FolderVerbOverrideForTest = (_, _) =>
            {
                Interlocked.Increment(ref verbCalls);
                return new ShellPasteResult(true, Array.Empty<string>());
            },
        };

        var nowZero = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(@"K:\共有\案件A\報告書.txt"));
        sequenceAtVerb = 5;
        var readZero = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste",
            new ClipboardFiles(new[] { @"K:\共有\案件A\報告書.txt" }, true, 2, 0));

        Assert.False(nowZero.ClipboardChanged);
        Assert.False(readZero.ClipboardChanged);
        Assert.Equal(2, verbCalls);
    }

    /// <summary>Q11 の c: 求めの更新番号が 0 → 空にする口を呼ばない。</summary>
    [Fact]
    public async Task ClearClipboard_SequenceZero_DoesNotTouch()
    {
        var calls = 0;
        using var host = new ShellContextMenuHost(_log) { ClearClipboardForTest = _ => { Interlocked.Increment(ref calls); return true; } };

        var cleared = await host.ClearClipboardIfUnchangedAsync(0);

        Assert.False(cleared);
        Assert.Equal(0, calls);
    }

    /// <summary>
    /// Q2: ボリュームをまたぐ移動で、どの席にも当てられない通知 (元のパスが読めない) が来た。通知を受けていない席を「手が付く前に止まった」とは言わない。
    /// 元を、消すことを許さない共有で開いたままにして、元が同じ番号で残る形を作る。
    /// </summary>
    [Fact]
    public async Task Move_AcrossVolumes_UnassignableNotice_CountedAsMaybeChanged()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            Directory.CreateDirectory(a);
            var file = Write(Path.Combine(a, "報告書.txt"), "本文");
            var b = Dir("q2-across", "先");
            var request = await RequestFor(b, file);
            var transfer = NewTransfer();
            transfer.NoticeSourceOverrideForTest = _ => null;
            TransferResult result;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                result = await transfer.RunAsync(request);
            }

            _output.WriteLine($"結論 {result.Outcome}、記録 {result.Items.Count}、記録なし {result.NotRecorded}");
            Assert.Empty(result.Items);
            Assert.Equal(1, result.NotRecorded);
            Assert.False(result.AllMoved);
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    /// <summary>Q2 (見張り): 同じボリュームの中の項目は、今までどおり (通知を当てられなくても、元が同じ番号で残れば、何も起きていない)。</summary>
    [Fact]
    public async Task Move_SameVolume_UnassignableNotice_StillUntouched()
    {
        var a = Dir("q2-same", "元");
        var b = Dir("q2-same", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.NoticeSourceOverrideForTest = _ => null;
        TransferResult result;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await transfer.RunAsync(request);
        }

        Assert.Empty(result.Items);
        Assert.Equal(0, result.NotRecorded);
        Assert.Equal("本文", File.ReadAllText(file));
    }

    /// <summary>Q3: 同じボリュームの移動のはずが、通知の中で読んだ結果が別のボリュームの番号 → 記録に入れず、起きたかもしれない側、全部移ったとは言わない。</summary>
    [Fact]
    public async Task Move_SameVolume_ResultOnAnotherVolume_NotRecorded()
    {
        var a = Dir("q3-volume", "元");
        var b = Dir("q3-volume", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var after = Path.Combine(b, "報告書.txt");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            Read = path =>
            {
                var read = UndoStat.Read(path);
                return SameText(path, after) && read.Id is { } id ? read with { Id = id with { Volume = id.Volume + 1 } } : read;
            },
        };

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        // 直しの 2 回目 T2: AllMoved は番号の突き合わせを見ない。結果は貼り付け先の直下 (親の綴りが序数で同じ) で、元は「無い」ので、着いた (前は false)
        Assert.True(result.AllMoved);
    }

    /// <summary>Q3: 控えが自分で読んだ元の番号が、求めの番号と違う → 記録に入れず、全部移ったとは言わない。</summary>
    [Fact]
    public async Task Move_CapturedSourceIdDiffersFromTheRequest_NotRecorded()
    {
        var a = Dir("q3-source", "元");
        var b = Dir("q3-source", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            ReadBatch = (paths, limit) => UndoStat.ReadBatch(paths, limit)
                .Select((r, i) => SameText(paths[i], file) && r.Id is { } id ? r with { Id = id with { File = id.File + 1 } } : r)
                .ToArray(),
        };

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        // 直しの 2 回目 T2: 番号が合わない項目は記録に入らないが、着いた (結果は貼り付け先の直下、元は「無い」) ので AllMoved は true (前は false)
        Assert.True(result.AllMoved);
    }

    /// <summary>Q4 の 1 (見張り): 結果の親が、大文字と小文字だけ違う綴り。親を読んだ番号が貼り付け先と同じなら、直下と認める。</summary>
    [Fact]
    public async Task Move_ResultParentDiffersOnlyInCase_SameId_Recorded()
    {
        var a = Dir("q4-case", "元");
        var b = Dir("q4-case", "Dest");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        var lower = Path.Combine(Path.GetDirectoryName(b)!, "dest");
        transfer.NoticeResultOverrideForTest = r => Path.Combine(lower, Path.GetFileName(r!));

        var result = await transfer.RunAsync(request);

        var item = Assert.Single(result.Items);
        Assert.Equal(Path.Combine(lower, "報告書.txt"), item.After);
        Assert.True(result.AllMoved);
    }

    /// <summary>Q4 の 1: 結果の親が大文字と小文字だけ違う綴りで、その親を読んだ番号が貼り付け先と違う → 直下と認めない。</summary>
    [Fact]
    public async Task Move_ResultParentDiffersOnlyInCase_OtherId_NotRecorded_NotAllMoved()
    {
        var a = Dir("q4-case-other", "元");
        var b = Dir("q4-case-other", "Dest");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        var lower = Path.Combine(Path.GetDirectoryName(b)!, "dest");
        transfer.NoticeResultOverrideForTest = r => Path.Combine(lower, Path.GetFileName(r!));
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            Read = path =>
            {
                var read = UndoStat.Read(path);
                return string.Equals(path.TrimEnd('\\'), lower, StringComparison.Ordinal) && read.Id is { } id ? read with { Id = id with { File = id.File + 1 } } : read;
            },
        };

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        Assert.False(result.AllMoved);
    }

    /// <summary>Q4 の 2: 結果がまったく別の親の下 → 記録に入らず、全部移ったとは言わない (使う側がクリップボードを空にしない)。</summary>
    [Fact]
    public async Task Move_ResultUnderAnotherParent_NotRecorded_NotAllMoved()
    {
        var a = Dir("q4-other", "元");
        var b = Dir("q4-other", "先");
        var elsewhere = Dir("q4-other", "別");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.NoticeResultOverrideForTest = r => Path.Combine(elsewhere, Path.GetFileName(r!));

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        Assert.False(result.AllMoved);
    }

    /// <summary>Q6: 待っている間に、先祖がジャンクション (同じ番号の再解析点) やファイルとして読める → 取りやめる。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Move_AncestorReadsAsReparseOrFileWhileWaiting_ChangedWhileWaiting(bool reparse)
    {
        var a = Dir("q6-" + reparse, "元");
        var parent = Dir("q6-" + reparse, "親");
        var b = Dir("q6-" + reparse, "親", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.BeforeStartForTest = () => UndoStat.ReadOverrideForTest = path =>
        {
            var read = RealRead(path);
            if (!SameText(path, parent))
            {
                return read;
            }
            return reparse ? read with { IsReparse = true } : read with { IsDirectory = false };
        };
        try
        {
            var result = await transfer.RunAsync(request);

            UndoStat.ReadOverrideForTest = null;
            Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
            Assert.Equal("本文", File.ReadAllText(file));
            Assert.Empty(Directory.EnumerateFileSystemEntries(b));
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }
    }

    // ---- 直しの 2 回目 (T2・T3) ----

    /// <summary>
    /// T2: 同じボリュームの移動で、結果の番号が元と違う (ボリュームは同じ、ファイルの番号だけ違う。移すと番号の変わるファイルシステムの形)。
    /// 記録には入らず、起きたかもしれない側に数えるが、着いた (直下・元は「無い」) ので AllMoved は true。
    /// </summary>
    [Fact]
    public async Task Move_SameVolume_ResultFileNumberDiffers_NotRecorded_ButAllMoved()
    {
        var a = Dir("t2-number", "元");
        var b = Dir("t2-number", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var after = Path.Combine(b, "報告書.txt");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            Read = path =>
            {
                var read = UndoStat.Read(path);
                return SameText(path, after) && read.Id is { } id ? read with { Id = id with { File = id.File + 1 } } : read;
            },
        };

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        Assert.True(result.AllMoved);
    }

    /// <summary>
    /// T3 の 1: 「当てられなかった通知が在る」の項だけで、またぐ項目を「何も起きていない」と言わない。元を開いたままにせず、操作はふつうに終わる (例外も取りやめも無い)。
    /// 1 つの通知の元のパスを null にし (どの席にも当たらない)、返った直後の元のパスの読みを「在る・求めと同じ番号」にする (手が付かなかったように見える形)。
    /// </summary>
    [Fact]
    public async Task Move_AcrossVolumes_OnlyAnUnassignableNotice_CountedAsMaybeChanged()
    {
        var other = OtherVolumeRoot();
        if (other is null)
        {
            return;
        }
        try
        {
            var a = Path.Combine(other, "元");
            Directory.CreateDirectory(a);
            var file = Write(Path.Combine(a, "報告書.txt"), "本文");
            var b = Dir("t3-unassignable", "先");
            var request = await RequestFor(b, file);
            var sourceId = request.SourceIds[0];
            var transfer = NewTransfer();
            transfer.NoticeSourceOverrideForTest = _ => null;
            transfer.UndoReadersForTest = UndoCapture.Readers.Default with
            {
                ReadBatch = (paths, limit) => UndoStat.ReadBatch(paths, limit)
                    .Select((r, i) => SameText(paths[i], file) && r.Kind == UndoReadKind.Missing
                        ? new UndoRead(UndoReadKind.Present, false, false, 4, default, sourceId, "報告書.txt")
                        : r)
                    .ToArray(),
            };

            var result = await transfer.RunAsync(request);

            _output.WriteLine($"結論 {result.Outcome}、記録 {result.Items.Count}、記録なし {result.NotRecorded}");
            Assert.Equal(TransferOutcome.Done, result.Outcome);
            Assert.Empty(result.Items);
            Assert.Equal(1, result.NotRecorded);
            Assert.False(result.AllMoved);
        }
        finally
        {
            DeleteQuietly(other);
        }
    }

    /// <summary>T3 の 2: 覚えが当たっていて、クリップボードのパスの並びが覚えの並びと違う → 止める。</summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_ClipboardPathsDifferFromTheMemory_Stop()
    {
        var a = Dir("t3-paths", "元");
        var b = Dir("t3-paths", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        // 覚えの番号は、クリップボードの項目 (報告書.txt) の番号と同じにする: 番号の比べだけでは止まらず、並びの比べだけが止める形
        var otherFile = Path.Combine(a, "見積.xlsx");
        var memory = new CutMemory(Sequence, new[] { otherFile }, new[] { IdOf(file) });

        var plan = await PlanAsync(b, Cut(file), memory);

        Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
        Assert.Equal(PasteRoute.Nothing, plan.Route);
        Assert.Null(plan.Request);
    }

    /// <summary>T3 の 3: 覚えが当たっていて、移り終わった物 (無い) と、番号が同じ物だけ → Pass。移り終わった物が在るので、道はシェル。</summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_WithAMovedItem_Pass_RoutesToShell()
    {
        var a = Dir("t3-moved", "元");
        var b = Dir("t3-moved", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "移らなかった物");
        var gone = Path.Combine(a, "見積.xlsx");
        var id = IdOf(file);
        var memory = new CutMemory(Sequence, new[] { gone, file }, new[] { id with { File = 7 }, id });

        var plan = await PlanAsync(b, Cut(gone, file), memory);

        Assert.Equal(CutMemoryVerdict.Pass, plan.CutMemory);
        Assert.Equal(PasteRoute.Shell, plan.Route);
        Assert.Null(plan.Request);
    }

    /// <summary>T1 (本物の読み): 道を決める読みが、元の項目の親の本当のパスを入れる (一時フォルダーでは、書いてある親と同じ形)。</summary>
    [Fact]
    public void ReadFacts_FillsTheSourceParentFinalPath()
    {
        var a = Dir("t1-facts", "元");
        var b = Dir("t1-facts", "先");
        var folder = Dir("t1-facts", "元", "案件A");

        var facts = ShellContextMenuHost.ReadFacts(new[] { folder }, b, ShellContextMenuHost.PlanReadLimit);

        Assert.Equal(a, facts.SourceParentFinalPath, ignoreCase: true);
    }

    // ---- 最後の直しの波 (Codex 4 と通しのレビュー) ----

    /// <summary>U4: 覚えが当たっていて、クリップボードを開けなかった → 覚えたパスだけを確かめてシェルの道を許さず、止める。</summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_ClipboardNotOpened_Stop()
    {
        var a = Dir("u4-null", "元");
        var b = Dir("u4-null", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        using var host = new ShellContextMenuHost(_log) { ClipboardFilesForTest = () => null, ClipboardSequenceForTest = () => Sequence };

        var plan = await host.PlanPasteAsync(b, new CutMemory(Sequence, new[] { file }, new[] { IdOf(file) }));

        Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
        Assert.Equal(PasteRoute.Nothing, plan.Route);
    }

    /// <summary>U4: 覚えが当たっていて、クリップボードのパスを全部は読めなかった → 止める。</summary>
    [Fact]
    public async Task Plan_CutMemoryMatched_ClipboardIncomplete_Stop()
    {
        var a = Dir("u4-incomplete", "元");
        var b = Dir("u4-incomplete", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");

        var plan = await PlanAsync(b, new ClipboardFiles(new[] { file }, false, 2, Sequence), new CutMemory(Sequence, new[] { file }, new[] { IdOf(file) }));

        Assert.Equal(CutMemoryVerdict.Stop, plan.CutMemory);
        Assert.Equal(PasteRoute.Nothing, plan.Route);
    }

    /// <summary>U5: 待っている間に、元の項目の親の本当のパスが変わった (割り当ての付け替えの形を、本当のパスの読みの差し替えで作る) → 始めない。</summary>
    [Fact]
    public async Task Move_SourceParentFinalPathChangedWhileWaiting_ChangedWhileWaiting()
    {
        var a = Dir("u5-changed", "元");
        var b = Dir("u5-changed", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file);
        var transfer = NewTransfer();
        transfer.FinalPathOverrideForTest = p => SameText(p, a) ? @"\\192.0.2.10\広い共有\元" : UndoStat.FinalPath(p);

        var result = await transfer.RunAsync(request);

        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Equal("本文", File.ReadAllText(file));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    /// <summary>U5: 元の項目の親の本当のパスが無い求めは、始めない。</summary>
    [Fact]
    public async Task Move_RequestWithoutSourceParentFinalPath_NotStarted()
    {
        var a = Dir("u5-null", "元");
        var b = Dir("u5-null", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var request = await RequestFor(b, file) with { SourceParentFinalPath = null };

        var result = await NewTransfer().RunAsync(request);

        Assert.Equal(TransferOutcome.ChangedWhileWaiting, result.Outcome);
        Assert.Equal("本文", File.ReadAllText(file));
    }

    /// <summary>
    /// U8 の準備: 元の親の本当のパスを、根の違う共有の形 (<c>\\192.0.2.10\作業\元</c>) にした求め (ボリュームの番号は同じ。始める直前の確かめも、同じ差し替えで通る)。
    /// 同じサーバーの同じボリュームの上の、別の共有の間の移動の形 (写してから消す移動)。
    /// </summary>
    private async Task<(TransferRequest Request, ShellTransfer Transfer)> CrossShareSameVolume(string a, string b, params string[] sources)
    {
        const string otherShare = @"\\192.0.2.10\作業\元";
        var request = await RequestFor(b, sources) with { SourceParentFinalPath = otherShare };
        var transfer = NewTransfer();
        transfer.FinalPathOverrideForTest = p => SameText(p, a) ? otherShare : UndoStat.FinalPath(p);
        return (request, transfer);
    }

    /// <summary>U8: 根が違いボリュームの番号が同じ項目の、失敗の通知 → 「何も起きていない」と言わない (またぐ移動として数える)。</summary>
    [Fact]
    public async Task Move_CrossShareSameVolume_FailureNotice_CountedAsMaybeChanged()
    {
        var a = Dir("u8-failed", "元");
        var b = Dir("u8-failed", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var (request, transfer) = await CrossShareSameVolume(a, b, file);
        TransferResult result;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await transfer.RunAsync(request);
        }

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
        Assert.Equal("本文", File.ReadAllText(file));
    }

    /// <summary>U8: 根が違いボリュームの番号が同じ項目の、成功の通知・結果の番号が元と違う → 記録に入る (またぐ移動として、番号は比べない)。</summary>
    [Fact]
    public async Task Move_CrossShareSameVolume_ResultIdDiffers_Recorded()
    {
        var a = Dir("u8-recorded", "元");
        var b = Dir("u8-recorded", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var after = Path.Combine(b, "報告書.txt");
        var (request, transfer) = await CrossShareSameVolume(a, b, file);
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            Read = path =>
            {
                var read = UndoStat.Read(path);
                return SameText(path, after) && read.Id is { } id ? read with { Id = id with { File = id.File + 1 } } : read;
            },
        };

        var result = await transfer.RunAsync(request);

        var item = Assert.Single(result.Items);
        Assert.NotEqual(request.SourceIds[0], item.Stamp.Id);
        Assert.True(result.AllMoved);
    }

    /// <summary>U6: 通知の中で読んだ結果の種類が、元の項目の種類と違う (フォルダーを移したのに、結果がファイルと読める) → 記録に入れない。</summary>
    [Fact]
    public async Task Move_ResultKindDiffersFromTheSource_NotRecorded()
    {
        var b = Dir("u6-kind", "先");
        var folder = Dir("u6-kind", "元", "案件A");
        Write(Path.Combine(folder, "a.txt"), "あ");
        var after = Path.Combine(b, "案件A");
        var request = await RequestFor(b, folder);
        var transfer = NewTransfer();
        transfer.UndoReadersForTest = UndoCapture.Readers.Default with
        {
            Read = path =>
            {
                var read = UndoStat.Read(path);
                return SameText(path, after) && read.Kind == UndoReadKind.Present ? read with { IsDirectory = false } : read;
            },
        };

        var result = await transfer.RunAsync(request);

        Assert.Empty(result.Items);
        Assert.Equal(1, result.NotRecorded);
    }

    /// <summary>U7: verb の直前で、切り取りの覚えの確かめのあとにクリップボードが変わった → verb を呼ばない (更新番号の見直しは最後)。</summary>
    [Fact]
    public async Task InvokeFolderVerb_ClipboardChangesDuringTheCutMemoryCheck_DoesNotInvoke()
    {
        var a = Dir("u7", "元");
        var file = Write(Path.Combine(a, "報告書.txt"), "移らなかった物");
        var gone = Path.Combine(a, "見積.xlsx");
        var id = IdOf(file);
        var reads = 0;
        var verbCalls = 0;
        using var host = new ShellContextMenuHost(_log)
        {
            ClipboardFilesForTest = () => null,
            // 1 回目 (覚えの確かめの前) は 41、2 回目 (最後の見直し) は 42: 確かめの間に、利用者が別の物を切り取った形
            ClipboardSequenceForTest = () => Interlocked.Increment(ref reads) == 1 ? Sequence : Sequence + 1,
            FolderVerbOverrideForTest = (_, _) =>
            {
                Interlocked.Increment(ref verbCalls);
                return new ShellPasteResult(true, Array.Empty<string>());
            },
        };

        var result = await host.InvokeFolderVerbAsync(new IntPtr(1), @"K:\共有\案件B", "paste", Cut(gone, file),
            new CutMemory(Sequence, new[] { gone, file }, new[] { id with { File = 7 }, id }));

        Assert.True(result.ClipboardChanged);
        Assert.False(result.Invoked);
        Assert.Equal(0, verbCalls);
        Assert.Equal(2, reads);
    }

    /// <summary>W4 の見張り: 引数 3 つの形 (自分でクリップボードを読む) は internal。テストからは、今までどおり呼べる。</summary>
    [Fact]
    public void InvokeFolderVerb_ThreeArgumentForm_IsInternal()
    {
        var method = typeof(ShellContextMenuHost).GetMethod("InvokeFolderVerbAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            new[] { typeof(IntPtr), typeof(string), typeof(string) });
        Assert.NotNull(method);
        Assert.True(method!.IsAssembly);
    }

    // ---- 計測 (brief の Step 5、設計書 13 章) ----

    /// <summary>
    /// 1500 個のファイルの移動 (同じボリュームの一時フォルダーの中) で、控えの読み取り (操作の前・通知の中・返った直後) が操作の終わりを遅らせる時間 (合計 2 秒以内)。
    /// ふつうの <c>dotnet test</c> では何もしない。走らせるとき (PowerShell):
    /// <c>$env:TND_PERF_UNDO = '1'; dotnet test tests/TndFinder.Shell.Tests --filter "FullyQualifiedName~Move_1500Files"</c>。
    /// 結果は <c>%TEMP%\tndfinder-undo-perf.txt</c> に 1 行書く。
    /// </summary>
    [Fact]
    [Trait("Category", "Perf")]
    public async Task Move_1500Files_ReadsStayUnderTwoSeconds()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TND_PERF_UNDO")))
        {
            return;
        }
        var a = Dir("perf", "元");
        var b = Dir("perf", "先");
        var paths = Enumerable.Range(0, 1500).Select(i => Path.Combine(a, $"報告書_{i:D4}.txt")).ToArray();
        foreach (var p in paths)
        {
            File.WriteAllBytes(p, new byte[16]);
        }
        var request = await RequestFor(b, paths);
        var transfer = NewTransfer();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await transfer.RunAsync(request);
        watch.Stop();

        var (pre, inNotice, after) = transfer.LastReadTimes;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} move recorded={result.Items.Count} notRecorded={result.NotRecorded} allMoved={result.AllMoved} "
            + $"preReads={pre.TotalMilliseconds:F0}ms noticeReads={inNotice.TotalMilliseconds:F0}ms afterReturn={after.TotalMilliseconds:F0}ms check={transfer.LastCheckTime.TotalMilliseconds:F0}ms whole={watch.Elapsed.TotalMilliseconds:F0}ms";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "tndfinder-undo-perf.txt"), line + Environment.NewLine);
        _output.WriteLine(line);
        Assert.Equal(1500, result.Items.Count);
        Assert.True(pre + inNotice + after < TimeSpan.FromSeconds(2), line);
    }
}
