using TndFinder.Core.Dialogs;
using TndFinder.Core.Logging;
using TndFinder.Core.Startup;
using TndFinder.Core.Time;
using TndFinder.Core.Undo;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using Xunit.Abstractions;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell.Tests;

/// <summary>
/// Task 7: 戻す操作の実行 (動かす向き。<see cref="ShellUndo"/>。設計書 6.3、6.4、7.1、7.3〜7.5)。記録は、Task 6 の操作 (<see cref="ShellFileOps"/>) で本当に作る
/// (移動は、まだ製品に無いので、テストが <c>IFileOperation</c> を直接呼んで記録を手で組み立てる)。全部の <c>IFileOperation</c> は、テストの一時フォルダーの中だけで、
/// 窓を出さない 4 つのフラグつき (<see cref="ShellFileOps.QuietForTests"/>、<see cref="QuietShellOperations"/>)。ごみ箱へ送った自分の物は <see cref="RecycleBinCleanup"/> で片付ける。
/// <para>
/// <see cref="UndoStat.ReadOverrideForTest"/> は静的なので、ほかのテスト クラスと並んで走らせない (<see cref="TimingCollection"/>)。差し込み口は finally で null に戻す。
/// 主張は、差し込み口の外で行う (差し込み口の中では、物を置く・消すだけ)。
/// </para>
/// </summary>
[Collection(nameof(TimingCollection))]
public sealed class ShellUndoTests : IDisposable
{
    private const OperationFlags Quiet = OperationFlags.NoUI | OperationFlags.NoConnectedElements;

    private readonly ITestOutputHelper _output;
    private readonly string _root;
    private readonly AppLog _log;
    private readonly ShellStaWorker _worker;
    private readonly ShellStaWorker _transfer;
    private readonly ShellFileOps _ops;

    public ShellUndoTests(ITestOutputHelper output)
    {
        _output = output;
        _root = Path.Combine(Path.GetTempPath(), "tndfinder-undo-" + Guid.NewGuid().ToString("N"));
        var logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(logDir);
        _log = new AppLog(logDir, new SystemClock());
        _worker = new ShellStaWorker();
        _transfer = new ShellStaWorker();
        _ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
    }

    public void Dispose()
    {
        UndoStat.ReadOverrideForTest = null;
        _transfer.Dispose();
        _worker.Dispose();
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- 道具 ----

    private ShellUndo NewUndo() => new(IntPtr.Zero, _log, _transfer);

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

    private static bool IsPresent(string path) => UndoStat.Read(path).Kind == UndoReadKind.Present;

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static UndoRecord Record(UndoKind kind, params UndoItem[] items) =>
        new(Guid.NewGuid(), kind, items, 0, Path.GetFileName(items[0].Before ?? items[0].After), null);

    /// <summary>中身の姿: 相対のパスと、ファイルの中身 (並べて 1 つの文字列)。</summary>
    private static string Tree(string folder) =>
        string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(folder, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "/"))
            .OrderBy(s => s, StringComparer.Ordinal));

    private static void StillFolder(string folder) => Directory.SetLastWriteTime(folder, new DateTime(2024, 4, 1, 9, 30, 0, DateTimeKind.Local));

    private async Task<UndoItem> RenameAsync(string path, string newName)
    {
        var result = await _ops.RenameReportingAsync(path, newName);
        Assert.Equal(ShellOpOutcome.Done, result.Outcome);
        Assert.NotNull(result.Undo);
        return result.Undo!;
    }

    private async Task<IReadOnlyList<UndoItem>> RecycleAsync(params string[] paths)
    {
        foreach (var p in paths.Where(Directory.Exists))
        {
            StillFolder(p);
        }
        var seen = _ops.ReadAtPress(paths).Select(n => new DeleteSeen(n.IsDirectory, n.Size, n.Modified, n.OpenedModified)).ToArray();
        var result = await _ops.DeleteCheckedAsync(paths, seen, permanent: false, warnIfNotRecycled: false);
        Assert.Equal(DeleteRecheckOutcome.Proceed, result.Decision?.Outcome);
        Assert.Equal(paths.Length, result.Recycled.Count);
        // 積んだ順に並べ直す (記録の並びと、テストの並びをそろえる)
        return paths.Select(p => result.Recycled.Single(i => SamePath(i.Before!, p))).ToArray();
    }

    private Task PurgeAsync(IEnumerable<UndoItem>? items) =>
        RecycleBinCleanup.PurgeAsync(_worker, _root, items?.Select(i => i.After) ?? Enumerable.Empty<string>());

    private Task<int> MineInBinAsync() => _worker.RunAsync(() => RecycleBinCleanup.Mine(_root).Count);

    /// <summary>
    /// 移動 (まだ製品に無い) を、窓を出さないフラグつきの <c>IFileOperation</c> で行い、記録の項目を手で組み立てる (控えは移したあとに読む。前の親の番号は移す前に読む)。
    /// </summary>
    private async Task<UndoItem[]> MoveAsync(string destDir, params string[] sources)
    {
        var parents = sources.Select(s => IdOf(Path.GetDirectoryName(s)!)).ToArray();
        await _worker.RunAsync(() =>
        {
            using var op = new ShellFileOperations(HWND.NULL) { Options = Quiet };
            using var dest = new ShellFolder(destDir);
            var items = sources.Select(s => new ShellItem(s)).ToList();
            try
            {
                foreach (var i in items)
                {
                    op.QueueMoveOperation(i, dest);
                }
                op.PerformOperations();
            }
            finally
            {
                foreach (var i in items)
                {
                    i.Dispose();
                }
            }
        });
        return sources.Select((s, n) => ItemAfterMove(s, Path.Combine(destDir, Path.GetFileName(s)), parents[n])).ToArray();
    }

    private static UndoItem ItemAfterMove(string before, string after, ItemId beforeParent)
    {
        Assert.True(IsMissing(before));
        var read = UndoStat.Read(after);
        Assert.Equal(UndoReadKind.Present, read.Kind);
        var names = read.IsDirectory ? UndoStat.ChildNames(after) : null;
        var stamp = new UndoStamp(read.Id!.Value, read.IsDirectory, read.Size, read.Modified, names, null);
        return new UndoItem(before, after, stamp, beforeParent);
    }

    private static UndoReport ReportOf(UndoExecution result)
    {
        Assert.Equal(UndoOutcome.Proceed, result.Decision.Outcome);
        Assert.NotNull(result.Report);
        return result.Report!;
    }

    private static int SkippedOf(UndoReport report, UndoVerdict verdict) =>
        report.Skipped.TryGetValue(verdict, out var n) ? n : 0;

    // ---- 往復 ----

    [Fact]
    public async Task RenameThenUndo_RestoresOldName()
    {
        var parent = Dir("rename");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var id = IdOf(file);
        var item = await RenameAsync(file, "見積_改.txt");

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(1, report.Done);
        Assert.Null(report.RenamedTo);
        Assert.Equal(parent, report.Destination, ignoreCase: true);
        Assert.Equal(id, IdOf(file));
        Assert.True(IsMissing(item.After));
    }

    [Fact]
    public async Task RecycleThenUndo_RestoresFileWithSameContentAndTime()
    {
        var parent = Dir("recycle-file");
        var file = Write(Path.Combine(parent, "報告書.txt"), "報告の本文");
        File.SetLastWriteTimeUtc(file, new DateTime(2023, 6, 7, 8, 9, 10, DateTimeKind.Utc));
        var id = IdOf(file);
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(file);

            var result = await NewUndo().ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal(1, report.Done);
            Assert.Equal(parent, report.Destination, ignoreCase: true);
            Assert.Equal("報告の本文", File.ReadAllText(file));
            Assert.Equal(new DateTime(2023, 6, 7, 8, 9, 10, DateTimeKind.Utc), File.GetLastWriteTimeUtc(file));
            Assert.Equal(id, IdOf(file));
            Assert.True(IsMissing(items[0].After));
            Assert.Equal(0, await MineInBinAsync());
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    [Fact]
    public async Task RecycleFolderThenUndo_RestoresTree()
    {
        var parent = Dir("recycle-folder");
        var folder = Dir("recycle-folder", "案件A");
        Write(Path.Combine(folder, "a.txt"), "あ");
        Write(Path.Combine(Dir("recycle-folder", "案件A", "下"), "b.txt"), "い");
        var tree = Tree(folder);
        var id = IdOf(folder);
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(folder);

            var result = await NewUndo().ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal(1, report.Done);
            Assert.Equal(tree, Tree(folder));
            Assert.Equal(id, IdOf(folder));
            Assert.Equal(0, await MineInBinAsync());
            Assert.True(IsPresent(parent));
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    [Fact]
    public async Task MoveThenUndo_SameVolume_RestoresToOriginalParent()
    {
        var a = Dir("move", "元");
        var b = Dir("move", "先");
        var file = Write(Path.Combine(a, "見積.xlsx"), "表");
        var folder = Dir("move", "元", "案件A");
        Write(Path.Combine(folder, "x.txt"), "x");
        var fileId = IdOf(file);
        var folderId = IdOf(folder);
        var items = await MoveAsync(b, file, folder);

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(2, report.Done);
        Assert.Equal(a, report.Destination, ignoreCase: true);
        Assert.Equal(fileId, IdOf(file));
        Assert.Equal(folderId, IdOf(folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(b));
    }

    // ---- 戻さない ----

    [Fact]
    public async Task Undo_FileEditedAfterRename_Changed_NothingMoves()
    {
        var parent = Dir("changed");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        File.AppendAllText(item.After, "書き足した");

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.Equal(new[] { UndoVerdict.Changed }, result.Decision.Verdicts);
        Assert.Null(result.Report);
        Assert.True(IsPresent(item.After));
        Assert.True(IsMissing(file));
    }

    [Fact]
    public async Task Undo_FileReplaced_Replaced()
    {
        var parent = Dir("replaced");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        File.Delete(item.After);
        Write(item.After, "本文");

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        Assert.Equal(new[] { UndoVerdict.Replaced }, result.Decision.Verdicts);
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.True(IsPresent(item.After));
        Assert.True(IsMissing(file));
    }

    [Fact]
    public async Task Undo_AfterGone_Gone()
    {
        var parent = Dir("gone");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        File.Delete(item.After);

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        Assert.Equal(new[] { UndoVerdict.Gone }, result.Decision.Verdicts);
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.True(IsMissing(file));
    }

    [Fact]
    public async Task Undo_OriginalNameTaken_Blocked_NothingOverwritten()
    {
        var parent = Dir("blocked");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        Write(file, "置いた");

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        Assert.Equal(new[] { UndoVerdict.Blocked }, result.Decision.Verdicts);
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.Equal("置いた", File.ReadAllText(file));
        Assert.Equal("本文", File.ReadAllText(item.After));
    }

    [Fact]
    public async Task Undo_OriginalParentDeleted_ParentGone_ParentNotRecreated()
    {
        var sub = Dir("parent-gone", "元", "下");
        var b = Dir("parent-gone", "先");
        var file = Write(Path.Combine(sub, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        Directory.Delete(sub);

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        Assert.Equal(new[] { UndoVerdict.ParentGone }, result.Decision.Verdicts);
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.True(IsMissing(sub));
        Assert.True(IsPresent(items[0].After));
    }

    [Fact]
    public async Task Undo_OriginalParentReplaced_ParentReplaced()
    {
        var sub = Dir("parent-replaced", "元", "下");
        var b = Dir("parent-replaced", "先");
        var file = Write(Path.Combine(sub, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        Directory.Move(sub, sub + "-退避");
        Directory.CreateDirectory(sub);

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        Assert.Equal(new[] { UndoVerdict.ParentReplaced }, result.Decision.Verdicts);
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.Empty(Directory.EnumerateFileSystemEntries(sub));
        Assert.True(IsPresent(items[0].After));
    }

    // ---- 一部だけ ----

    [Fact]
    public async Task Undo_ThreeRecycled_OneBlocked_RestoresTwo_ReportsOne()
    {
        var parent = Dir("three");
        var paths = new[] { "見積1.txt", "見積2.txt", "見積3.txt" }.Select(n => Write(Path.Combine(parent, n), n)).ToArray();
        var ids = paths.Select(IdOf).ToArray();
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(paths);
            Write(paths[1], "置いた");

            var result = await NewUndo().ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal(2, report.Done);
            Assert.Equal(1, SkippedOf(report, UndoVerdict.Blocked));
            Assert.Equal(new[] { 0, 2 }, result.Decision.Go);
            Assert.Equal("置いた", File.ReadAllText(paths[1]));
            Assert.Equal(ids[0], IdOf(paths[0]));
            Assert.Equal(ids[2], IdOf(paths[2]));
            Assert.True(IsPresent(items[1].After));
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    // ---- 確かめと実行の間 ----

    [Fact]
    public async Task Undo_FolderAppearsAtOriginalName_AfterCheck_NoMerge_RenamedInstead()
    {
        var parent = Dir("no-merge");
        var folder = Dir("no-merge", "案件A");
        Write(Path.Combine(folder, "a.txt"), "戻す側");
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(folder);
            var undo = NewUndo();
            undo.BetweenCheckAndRunForTest = () =>
            {
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "置いた.txt"), "置いた側");
            };

            var result = await undo.ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal("置いた.txt=置いた側", Tree(folder));
            Assert.NotNull(report.RenamedTo);
            Assert.NotEqual("案件A", report.RenamedTo);
            Assert.Equal("a.txt=戻す側", Tree(Path.Combine(parent, report.RenamedTo!)));
            Assert.Equal(1, report.Done);
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    [Fact]
    public async Task Undo_FileAppearsAtOriginalName_AfterCheck_NoOverwrite()
    {
        var parent = Dir("no-overwrite");
        var file = Write(Path.Combine(parent, "報告書.txt"), "戻す側");
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(file);
            var undo = NewUndo();
            undo.BetweenCheckAndRunForTest = () => File.WriteAllText(file, "置いた側");

            var result = await undo.ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal("置いた側", File.ReadAllText(file));
            Assert.NotNull(report.RenamedTo);
            Assert.Equal("戻す側", File.ReadAllText(Path.Combine(parent, report.RenamedTo!)));
            Assert.Equal(1, report.Done);
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    [Fact]
    public async Task Undo_OriginalParentSwapped_AfterCheck_ReportsWrongPlace_NotDone()
    {
        var orig = Dir("swap-parent", "元");
        var b = Dir("swap-parent", "先");
        var file = Write(Path.Combine(orig, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () =>
        {
            Directory.Move(orig, orig + "-退避");
            Directory.CreateDirectory(orig);
        };

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.WrongPlace);
        Assert.Contains(report.MovedPlaces, p => SamePath(p, file));
        Assert.True(IsPresent(file));
    }

    [Fact]
    public async Task Undo_ItemSwapped_AfterCheck_ReportsWrongObject_NotDone()
    {
        var parent = Dir("swap-item");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () =>
        {
            File.Delete(item.After);
            File.WriteAllText(item.After, "本文");
        };

        var result = await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.WrongObject);
        Assert.Contains(report.MovedPlaces, p => SamePath(p, file));
    }

    [Fact]
    public async Task Undo_OriginalParentDeleted_AfterCheck_ParentGone_ParentNotRecreated()
    {
        var sub = Dir("parent-gone-after-check", "元", "下");
        var b = Dir("parent-gone-after-check", "先");
        var file = Write(Path.Combine(sub, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => Directory.Delete(sub);

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        // Codex 2 回目 N9: 積む直前に戻す物が無くなったら、最初の確かめで分かったときと同じく NothingToUndo (報告なし)
        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Empty(result.Decision.Go);
        Assert.Equal(new[] { UndoVerdict.ParentGone }, result.Decision.Verdicts);
        Assert.True(IsMissing(sub));
        Assert.True(IsPresent(items[0].After));
    }

    /// <summary>
    /// 積んだあと・実行の前に元の親を消すと、シェルは同じパスに親を作り直して、その中へ移す (設計書 6.3、V6)。実行のあとの確かめが、作り直された親の番号が
    /// 控えと違うことで見つけ、「別の場所へ動かしたかもしれません」に数える。見張りではない: 親の番号の確かめを外すと Done が 1 になる (変異確認)。
    /// </summary>
    [Fact]
    public async Task Undo_OriginalParentDeleted_AfterQueue_ShellRecreatesParent_ReportsWrongPlace_NotDone()
    {
        var sub = Dir("parent-gone-after-queue", "元", "下");
        var b = Dir("parent-gone-after-queue", "先");
        var file = Write(Path.Combine(sub, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.AfterQueueForTest = () => Directory.Delete(sub);

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.True(IsPresent(file), "シェルが親を作り直して移す (設計書の前提)");
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.WrongPlace);
        Assert.Contains(report.MovedPlaces, p => SamePath(p, file));
    }

    // ---- 親の項目を作れない ----

    [Fact]
    public async Task Undo_ParentItemFails_ParentStillThere_Unverifiable_NothingRuns_RecordKept()
    {
        var a1 = Dir("parent-item", "元1");
        var a2 = Dir("parent-item", "元2");
        var b = Dir("parent-item", "先");
        var f1 = Write(Path.Combine(a1, "見積1.txt"), "1");
        var f2 = Write(Path.Combine(a2, "見積2.txt"), "2");
        var items = await MoveAsync(b, f1, f2);
        var undo = NewUndo();
        undo.ParentItemFailsForTest = p => SamePath(p, a1);

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Equal(UndoVerdict.Unverifiable, result.Decision.Verdicts[0]);
        Assert.DoesNotContain(UndoVerdict.ParentGone, result.Decision.Verdicts);
        Assert.True(IsPresent(items[0].After));
        Assert.True(IsPresent(items[1].After));
        Assert.True(IsMissing(f1));
        Assert.True(IsMissing(f2));
    }

    [Fact]
    public async Task Undo_ParentItemFails_ParentUnreachable_Unverifiable()
    {
        var a = Dir("parent-unreachable", "元");
        var b = Dir("parent-unreachable", "先");
        var file = Write(Path.Combine(a, "見積.txt"), "本文");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.ParentItemFailsForTest = p => SamePath(p, a);
        // 確かめは本物の読み取りで通し、そのあと (親を読み直す時) だけ「見に行けなかった」にする
        undo.BetweenCheckAndRunForTest = () => UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(53);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Equal(new[] { UndoVerdict.Unverifiable }, result.Decision.Verdicts);
        Assert.True(IsPresent(items[0].After));
        Assert.True(IsMissing(file));
    }

    // ---- ドライブをまたぐ ----

    /// <summary>
    /// ボリュームをまたぐ戻し (設計書 6.2、7.1)。中に 2 ファイルのフォルダーを、リポジトリの下の場所 (git 管理外) から %TEMP% へ移し、戻す。
    /// 効果を、全部が終わってから読むので、直下の名前が控えと同じで「元の場所へ移しました (確かめていません)」に数える
    /// (通知の中で読むと、フォルダーの中身はまだ移っておらず、直下の名前が 0 個で「別の物を動かしたかもしれません」になる)。
    /// 2 つの場所が同じボリュームなら、何もせずに戻る (出力にそう書く)。
    /// </summary>
    [Fact]
    public async Task Undo_FolderAcrossVolumes_ReadsEffectAfterAllDone_ReportsMovedUnverified()
    {
        var repo = RepoRoot();
        if (repo is null || string.Equals(Path.GetPathRoot(repo), Path.GetPathRoot(_root), StringComparison.OrdinalIgnoreCase))
        {
            _output.WriteLine($"飛ばした: 2 つ目の場所が %TEMP% と同じボリューム、またはリポジトリの根が見つからない ({repo ?? "なし"})");
            return;
        }
        var other = Path.Combine(repo, ".superpowers", "test-tmp", Guid.NewGuid().ToString("N"));
        try
        {
            var a = Path.Combine(other, "元");
            var folder = Path.Combine(a, "案件A");
            Directory.CreateDirectory(folder);
            Write(Path.Combine(folder, "a.txt"), "あ");
            Write(Path.Combine(folder, "b.txt"), "い");
            var tree = Tree(folder);
            var b = Dir("across", "先");
            var items = await MoveAsync(b, folder);
            Assert.Equal("2:", items[0].Stamp.ChildNames![..2]);

            var result = await NewUndo().ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

            var report = ReportOf(result);
            _output.WriteLine($"走った: {Path.GetPathRoot(repo)} と {Path.GetPathRoot(_root)}");
            Assert.Equal(0, report.Done);
            Assert.Equal(0, report.WrongObject);
            Assert.Equal(1, report.MovedUnverified);
            Assert.Equal(a, report.Destination, ignoreCase: true);
            Assert.Equal(tree, Tree(folder));
            Assert.True(IsMissing(items[0].After));
        }
        finally
        {
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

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

    // ---- 確かめられない ----

    [Fact]
    public async Task Undo_Unreachable_KeepsEverything_KeepUnverifiable()
    {
        var parent = Dir("unreachable");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        UndoExecution result;
        UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(53);
        try
        {
            result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.True(IsPresent(item.After));
        Assert.True(IsMissing(file));
    }

    [Fact]
    public async Task Undo_UnreachableTwice_DropUnverifiable()
    {
        var parent = Dir("unreachable-twice");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        UndoExecution result;
        UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(53);
        try
        {
            result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: true);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(UndoOutcome.DropUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.True(IsPresent(item.After));
    }

    // ---- 大文字と小文字だけ ----

    [Fact]
    public async Task CaseOnlyRenameThenUndo_RestoresSpelling_ReportsDone()
    {
        var parent = Dir("case");
        var file = Write(Path.Combine(parent, "Report.txt"), "本文");
        var id = IdOf(file);
        var item = await RenameAsync(file, "report.txt");
        Assert.Equal("report.txt", UndoStat.Read(file).StoredName);

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(1, report.Done);
        Assert.Null(report.RenamedTo);
        Assert.Equal("Report.txt", UndoStat.Read(file).StoredName);
        Assert.Equal(id, IdOf(file));
        Assert.Single(Directory.EnumerateFileSystemEntries(parent));
    }

    // ---- 通知が来ない ----

    /// <summary>
    /// 通知を受け取れなかった項目は、物が動いていても動いていなくても「結果を確認できませんでした」に数え、後のパスと戻す先の 2 つの場所を出す
    /// (「行っていません」とは言わない。設計書 7.1)。この差し込み口は、通知を受け取らなかったことにするだけで、シェルは名前を戻している。
    /// </summary>
    [Fact]
    public async Task Undo_NoCallback_IsUnconfirmed_WithBothPlaces()
    {
        var parent = Dir("no-callback");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        var undo = NewUndo();
        undo.DropNoticeForTest = _ => true;

        var result = await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, item.After));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, file));
    }

    // ---- 名前の守り・種類・フラグ ----

    /// <summary>
    /// 元の名前に「:」「/」「\」などが入っている項目は、シェルへ渡さずに「元に戻せませんでした」に数える (渡すと、シェルの名前の変更が戻ってこない)。
    /// パスから取った名前には入らないはずなので、記録と読み取りを手で作る (読み取りの差し替えで、確かめを本物の値で通す)。
    /// </summary>
    [Fact]
    public async Task Undo_RenameBack_NameWithForbiddenCharacter_NotQueued_Failed()
    {
        var parent = Dir("forbidden");
        var file = Write(Path.Combine(parent, "見積_改.txt"), "本文");
        var afterRead = UndoStat.Read(file);
        var parentRead = UndoStat.Read(parent);
        var before = Path.Combine(parent, "見積:控え.txt");
        var stamp = new UndoStamp(afterRead.Id!.Value, false, afterRead.Size, afterRead.Modified, null, null);
        var record = Record(UndoKind.Rename, new UndoItem(before, file, stamp, parentRead.Id!.Value));
        UndoExecution result;
        UndoStat.ReadOverrideForTest = p => SamePath(p, file) ? afterRead : SamePath(p, parent) ? parentRead : UndoRead.Missing;
        try
        {
            result = await NewUndo().ExecuteAsync(record, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(1, report.Failed);
        Assert.Equal(0, report.Done + report.Unconfirmed);
        Assert.Equal("本文", File.ReadAllText(file));
        Assert.Single(Directory.EnumerateFileSystemEntries(parent));
    }

    [Theory]
    [InlineData(UndoKind.NewFile)]
    [InlineData(UndoKind.Copy)]
    public void Kinds_not_built_in_this_task_are_refused(UndoKind kind)
    {
        var stamp = new UndoStamp(new ItemId(1, 2, default), false, 0, default, null, null);
        var record = new UndoRecord(Guid.NewGuid(), kind, new[] { new UndoItem(null, @"K:\共有\案件A\見積.txt", stamp, null) }, 0, "見積.txt", null);

        Assert.Throws<NotSupportedException>(() => { _ = NewUndo().ExecuteAsync(record, unverifiableLastTime: false); });
    }

    [Fact]
    public void A_marker_is_refused()
    {
        Assert.Throws<ArgumentException>(() => { _ = NewUndo().ExecuteAsync(UndoRecord.MarkerOf(MarkerReason.Drop), unverifiableLastTime: false); });
    }

    /// <summary>見張り (定数は空の実装にも在る): 設計書 7.1 のフラグ。シェルの確認に全部「はい」と答える指定・窓を出さない指定・元に戻すの記録は付けない。</summary>
    [Fact]
    public void Flags_Undo_RenameOnCollision_NoConfirmMkDir_NoConnectedElements_Only()
    {
        var flags = ShellUndo.UndoFlags;

        Assert.Equal(OperationFlags.RenameOnCollision | OperationFlags.NoConfirmMkDir | OperationFlags.NoConnectedElements, flags);
        Assert.False(flags.HasFlag(OperationFlags.AllowUndo));
        Assert.False(flags.HasFlag(OperationFlags.AddUndoRecord));
        Assert.False(flags.HasFlag(OperationFlags.NoConfirmation));
        Assert.False(flags.HasFlag(OperationFlags.Silent));
        Assert.False(flags.HasFlag(OperationFlags.NoErrorUI));
    }

    /// <summary>戻す操作も、<see cref="ShellFileOps.QuietForTests"/> の 1 か所を通る (通らないと、テストから利用者の画面に窓が出る)。実際に渡したフラグを見る。</summary>
    [Fact]
    public async Task Undo_UnderQuietForTests_PassesTheNoUiFlags()
    {
        var parent = Dir("quiet");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        var undo = NewUndo();

        await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        Assert.True(ShellFileOps.QuietForTests);
        Assert.NotNull(undo.LastOptionsForTest);
        var passed = undo.LastOptionsForTest!.Value;
        Assert.Equal(OperationFlags.NoUI, passed & OperationFlags.NoUI);
        Assert.Equal(ShellUndo.UndoFlags, passed & ShellUndo.UndoFlags);
    }

    // ---- 終了 ----

    /// <summary>
    /// 1 つ目の戻す操作を、確かめのあとの差し込み口で止めておき (走っている)、2 つ目を後ろに積む (積まれている)。終了の上限を短くすると、
    /// 走っている 1 つ目が <c>Running</c> に、取り消した 2 つ目が <c>Cancelled</c> に数えられ、2 つ目の名前は戻っていない
    /// (Task 7 のレビュー: 名前のとおり、走っている戻す操作の数えも主張する)。
    /// </summary>
    [Fact]
    public async Task Shutdown_CancelsQueuedUndo_CountsRunning()
    {
        var parent = Dir("shutdown");
        var file1 = Write(Path.Combine(parent, "見積1.txt"), "1");
        var file2 = Write(Path.Combine(parent, "見積2.txt"), "2");
        var item1 = await RenameAsync(file1, "見積1_改.txt");
        var item2 = await RenameAsync(file2, "見積2_改.txt");
        var transfer = new ShellStaWorker();
        var undo = new ShellUndo(IntPtr.Zero, _log, transfer);
        using var release = new ManualResetEventSlim();
        using var held = new ManualResetEventSlim();
        undo.BetweenCheckAndRunForTest = () =>
        {
            held.Set();
            release.Wait(10_000);
        };
        Task<UndoExecution>? running = null;
        try
        {
            running = undo.ExecuteAsync(Record(UndoKind.Rename, item1), unverifiableLastTime: false);
            Assert.True(held.Wait(5000));
            var queued = undo.ExecuteAsync(Record(UndoKind.Rename, item2), unverifiableLastTime: false);
            Assert.True(undo.Running);

            var finished = await Task.Run(() => transfer.Shutdown(TimeSpan.FromMilliseconds(300), cancelQueued: true));

            var count = Assert.Single(undo.Counts());
            Assert.False(finished);
            Assert.Equal(FileOpKind.Undo, count.Kind);
            Assert.Equal(1, count.Running);
            Assert.Equal(1, count.Cancelled);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            Assert.True(IsPresent(item2.After));
            Assert.True(IsMissing(file2));
        }
        finally
        {
            release.Set();
        }

        var first = await running!;
        Assert.Equal(1, ReportOf(first).Done);
        Assert.Equal(0, Assert.Single(undo.Counts()).Running);
        Assert.False(undo.Running);
    }

    // ---- Task 7 のレビューの直し ----

    /// <summary>
    /// 直し 1: ボリュームをまたいだフォルダーの戻しで、戻した先の直下の名前を読めなかったときは「別の物を動かしたかもしれません」ではなく
    /// 「結果を確認できませんでした」に数え、後のパスと戻す先を出す。ボリュームをまたいだことは、実行のあとの読み取りの差し替えで作る (同じボリュームの中で走る)。
    /// </summary>
    [Fact]
    public async Task Undo_AcrossVolumes_DestinationNamesUnreadable_Unconfirmed_NotWrongObject()
    {
        var (undo, record, folder, after) = await AcrossVolumesFakedAsync("names", destIsReparse: false);
        undo.ChildNamesAfterRunForTest = _ => null;
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(record, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(0, report.WrongObject);
        Assert.Equal(0, report.MovedUnverified);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, after));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, folder));
    }

    /// <summary>直し 1: ボリュームをまたいだ戻しで、戻した先が再解析点と読めたときも「結果を確認できませんでした」(別の物と言い切らない)。</summary>
    [Fact]
    public async Task Undo_AcrossVolumes_DestinationReadsAsReparse_Unconfirmed_NotWrongObject()
    {
        var (undo, record, folder, after) = await AcrossVolumesFakedAsync("reparse", destIsReparse: true);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(record, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(0, report.WrongObject);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, folder));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, after));
    }

    /// <summary>
    /// フォルダーを移して記録を作り、積んだあとに読み取りを差し替える: 戻した先は「在る・フォルダー・ボリュームの番号だけ違う」
    /// (<paramref name="destIsReparse"/> なら再解析点)、元の親は本物の読み、後のパスは「無い」。差し替えは呼ぶ側が finally で null に戻す。
    /// </summary>
    private async Task<(ShellUndo Undo, UndoRecord Record, string Folder, string After)> AcrossVolumesFakedAsync(string name, bool destIsReparse)
    {
        var a = Dir("across-fake-" + name, "元");
        var b = Dir("across-fake-" + name, "先");
        var folder = Dir("across-fake-" + name, "元", "案件A");
        Write(Path.Combine(folder, "a.txt"), "あ");
        var parentRead = UndoStat.Read(a);
        var items = await MoveAsync(b, folder);
        var stampId = items[0].Stamp.Id;
        var otherVolume = new ItemId(stampId.Volume + 1, stampId.File, stampId.Created);
        var destRead = new UndoRead(UndoReadKind.Present, true, destIsReparse, 0, default, otherVolume, "案件A");
        var undo = NewUndo();
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, folder) ? destRead : SamePath(p, a) ? parentRead : UndoRead.Missing;
        return (undo, Record(UndoKind.Move, items), folder, items[0].After);
    }

    /// <summary>
    /// 直し 2: 作れなかった親を読み直す所で、先祖を開けるかの読み取りが投げても、呼ぶ側へ例外を出さず、確かめられない (何も実行しない) で返す。
    /// </summary>
    [Fact]
    public async Task Undo_ParentItemFails_AncestorReadThrows_Unverifiable_NothingRuns()
    {
        var a = Dir("ancestor-throws", "元");
        var b = Dir("ancestor-throws", "先");
        var file = Write(Path.Combine(a, "見積.txt"), "本文");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.ParentItemFailsForTest = p => SamePath(p, a);
        // 確かめは本物で通し、そのあとは、親そのものは「無い」、先祖の読みは投げる
        undo.BetweenCheckAndRunForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, a) ? UndoRead.Missing : throw new InvalidOperationException("先祖の読み取りの失敗 (テスト)");
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: true);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(UndoOutcome.DropUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Equal(new[] { UndoVerdict.Unverifiable }, result.Decision.Verdicts);
        Assert.True(IsPresent(items[0].After));
        Assert.True(IsMissing(file));
    }

    /// <summary>
    /// 直し 3: 積む直前に「元のフォルダーが無い」と分かった項目は、返す結論でも <c>ParentGone</c> で、<c>Go</c> に入らない (使う側が <c>Go</c> の数を
    /// 「試した数」と読んでも食い違わない)。戻さなかった数は 1 回だけ数える。
    /// </summary>
    [Fact]
    public async Task Undo_ParentDeletedAfterCheck_DecisionSaysParentGone_NotInGo()
    {
        var sub = Dir("decision-parent-gone", "元", "下");
        var other = Dir("decision-parent-gone", "元2");
        var b = Dir("decision-parent-gone", "先");
        var file = Write(Path.Combine(sub, "報告書.txt"), "本文");
        var kept = Write(Path.Combine(other, "見積.txt"), "表");
        var items = await MoveAsync(b, file, kept);
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => Directory.Delete(sub);

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(new[] { 1 }, result.Decision.Go);
        Assert.Equal(new[] { UndoVerdict.ParentGone, UndoVerdict.Go }, result.Decision.Verdicts);
        Assert.Equal(1, SkippedOf(report, UndoVerdict.ParentGone));
        Assert.Equal(1, report.Done);
        Assert.True(IsPresent(kept));
    }

    /// <summary>
    /// 直し 3: 親を確かめられずに何も実行しなかったときは、<c>Go</c> が空で、結論の並びにも <c>Go</c> が残らない
    /// (確かめられた親の項目も、実行していないので <c>Unverifiable</c>)。
    /// </summary>
    [Fact]
    public async Task Undo_ParentItemFails_NoVerdictLeftAsGo()
    {
        var a1 = Dir("no-go-left", "元1");
        var a2 = Dir("no-go-left", "元2");
        var b = Dir("no-go-left", "先");
        var f1 = Write(Path.Combine(a1, "見積1.txt"), "1");
        var f2 = Write(Path.Combine(a2, "見積2.txt"), "2");
        var items = await MoveAsync(b, f1, f2);
        var undo = NewUndo();
        undo.ParentItemFailsForTest = p => SamePath(p, a1);

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Empty(result.Decision.Go);
        Assert.DoesNotContain(UndoVerdict.Go, result.Decision.Verdicts);
        Assert.Equal(new[] { UndoVerdict.Unverifiable, UndoVerdict.Unverifiable }, result.Decision.Verdicts);
        Assert.True(IsMissing(f1));
        Assert.True(IsMissing(f2));
    }

    /// <summary>
    /// 直し 6: 戻す操作の通知の処理が投げても、例外は外へ出ず、その項目は「結果を確認できませんでした」(後のパスと戻す先) に数える
    /// (<see cref="ShellFileOps"/> の 3 つの通知と同じ形)。
    /// </summary>
    [Fact]
    public async Task Undo_NoticeHandlerThrows_ItemUnconfirmed_NotThrown()
    {
        var parent = Dir("notice-throws");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        var undo = NewUndo();
        undo.NoticeProbeForTest = () => throw new InvalidOperationException("通知の処理の失敗 (テスト)");

        var result = await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, item.After));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, file));
    }

    // ---- 作ったフォルダー (Task 8。設計書 7.2) ----

    private async Task<UndoItem> NewFolderAsync(string parent, string name)
    {
        var result = await _ops.CreateAsync(parent, name, folder: true);
        Assert.Equal(ShellOpOutcome.Done, result.Outcome);
        Assert.NotNull(result.Undo);
        return result.Undo!;
    }

    /// <summary>空のフォルダーを作ってすぐ、開いた物の番号を控える (<see cref="ShellUndo.RemoveIfEmptyAndSame(string, ItemId, Action?)"/> を直に呼ぶテスト用)。</summary>
    private (string Path, ItemId Id) EmptyFolder(params string[] parts)
    {
        var path = Dir(parts);
        return (path, IdOf(path));
    }

    /// <summary>フォルダーに名前の付いた追加のデータ (代替データ ストリーム) を 1 バイト書く。</summary>
    private static void WriteNamedStream(string folder) => File.WriteAllBytes(folder + ":メモ", new byte[] { 1 });

    [Fact]
    public async Task NewFolderThenUndo_RemovesEmptyFolder()
    {
        var parent = Dir("new-folder");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        Assert.True(IsPresent(item.After));

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(1, report.Done);
        Assert.Null(report.Destination);
        Assert.Null(report.RenamedTo);
        Assert.Equal(0, report.Failed + report.Unconfirmed);
        Assert.Empty(report.Skipped);
        Assert.Equal(UndoReadKind.Missing, UndoStat.Read(item.After).Kind);
        Assert.True(IsPresent(parent));
    }

    [Fact]
    public async Task Undo_FolderWithFile_NotEmpty_FolderStays()
    {
        var parent = Dir("new-folder-not-empty");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        Write(Path.Combine(item.After, "報告書.txt"), "本文");

        var result = await NewUndo().ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        Assert.Equal(UndoOutcome.NothingToUndo, result.Decision.Outcome);
        Assert.Equal(new[] { UndoVerdict.NotEmpty }, result.Decision.Verdicts);
        Assert.Null(result.Report);
        Assert.Equal("報告書.txt=本文", Tree(item.After));
    }

    [Fact]
    public void RemoveIfEmptyAndSame_Empty_Removed()
    {
        var (path, id) = EmptyFolder("remove-empty", "新しいフォルダー");

        var result = ShellUndo.RemoveIfEmptyAndSame(path, id);

        Assert.Equal(RemoveEmptyResult.Removed, result);
        Assert.Equal(UndoReadKind.Missing, UndoStat.Read(path).Kind);
    }

    [Fact]
    public void RemoveIfEmptyAndSame_FileAddedAfterCheck_NotEmpty_FolderAndFileStay()
    {
        var (path, id) = EmptyFolder("remove-file-after-check", "新しいフォルダー");

        var result = ShellUndo.RemoveIfEmptyAndSame(path, id, () => File.WriteAllText(Path.Combine(path, "報告書.txt"), "本文"));

        Assert.Equal(RemoveEmptyResult.NotEmpty, result);
        Assert.Equal(id, IdOf(path));
        Assert.Equal("報告書.txt=本文", Tree(path));
    }

    /// <summary>
    /// 開いたあとに、元の物の名前を変えて、同じ名前の別のフォルダーを作る (開いた共有が名前の変更を許すので通る)。印は開いた物に付くので、
    /// 消えるのは名前を変えた元の物で、入れ替えた側 (同じパスの新しいフォルダー) は残る。
    /// </summary>
    [Fact]
    public void RemoveIfEmptyAndSame_FolderSwappedAfterOpen_SwappedOneStays()
    {
        var (path, id) = EmptyFolder("remove-swapped", "新しいフォルダー");
        var away = path + "-退避";

        var result = ShellUndo.RemoveIfEmptyAndSame(path, id, () =>
        {
            Directory.Move(path, away);
            Directory.CreateDirectory(path);
        });

        Assert.Equal(RemoveEmptyResult.Removed, result);
        Assert.True(IsPresent(path));
        Assert.NotEqual(id, IdOf(path));
        Assert.Equal(UndoReadKind.Missing, UndoStat.Read(away).Kind);
    }

    [Fact]
    public void RemoveIfEmptyAndSame_DifferentId_DifferentObject()
    {
        var (path, id) = EmptyFolder("remove-different-id", "新しいフォルダー");
        var other = new ItemId(id.Volume, id.File + 1, id.Created);

        var result = ShellUndo.RemoveIfEmptyAndSame(path, other);

        Assert.Equal(RemoveEmptyResult.DifferentObject, result);
        Assert.Equal(id, IdOf(path));
    }

    [Fact]
    public void RemoveIfEmptyAndSame_NamedStream_HasStreams_FolderStays()
    {
        var (path, id) = EmptyFolder("remove-stream", "新しいフォルダー");
        WriteNamedStream(path);

        var result = ShellUndo.RemoveIfEmptyAndSame(path, id);

        Assert.Equal(RemoveEmptyResult.HasStreams, result);
        Assert.Equal(id, IdOf(path));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path + ":メモ"));
    }

    /// <summary>ジャンクション (中は空。開くときは先をたどらない) は、番号が控えと同じでも消さない。先のフォルダーも残る。</summary>
    [Fact]
    public void RemoveIfEmptyAndSame_Junction_NotRemoved()
    {
        var target = Dir("remove-junction", "本物");
        Write(Path.Combine(target, "a.txt"), "あ");
        var link = Path.Combine(_root, "remove-junction", "近道");
        try
        {
            if (!TestJunction.TryMake(link, target, out var why))
            {
                _output.WriteLine("飛ばした: ジャンクションを作れない (" + why + ")");
                return;
            }
            var read = UndoStat.Read(link);
            Assert.True(read.IsReparse);

            var result = ShellUndo.RemoveIfEmptyAndSame(link, read.Id!.Value);

            Assert.Equal(RemoveEmptyResult.DifferentObject, result);
            Assert.True(UndoStat.Read(link).IsReparse);
            Assert.Equal("a.txt=あ", Tree(target));
        }
        finally
        {
            try { Directory.Delete(link, recursive: false); } catch (IOException) { }
        }
    }

    // ---- 作ったフォルダー: 数える先 (補いの表) ----

    /// <summary>
    /// 印を付けたあと、ほかの所がフォルダーを開いたままだと、相手が閉じるまで後のパスは「無い」と読めない (設計書 7.2、11 章、V9)。
    /// 「元に戻しました」とは言わず、「結果を確認できませんでした」に後のパスを出す。
    /// </summary>
    [Fact]
    public async Task Undo_NewFolder_HeldOpenBySomeoneElse_Removed_ButUnconfirmed()
    {
        var parent = Dir("new-folder-held");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        Microsoft.Win32.SafeHandles.SafeFileHandle? holder = null;
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => holder = UndoStat.Open(item.After, follow: false, out _);
        UndoExecution result;
        UndoRead whileHeld;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);
            whileHeld = UndoStat.Read(item.After);
        }
        finally
        {
            holder?.Dispose();
        }

        Assert.NotNull(holder);
        _output.WriteLine($"相手が開いている間の読み: {whileHeld.Kind} (エラー {whileHeld.Error})");
        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Equal(item.After, Assert.Single(report.UnconfirmedPlaces), ignoreCase: true);
        Assert.Equal(UndoReadKind.Missing, UndoStat.Read(item.After).Kind);
    }

    [Fact]
    public async Task Undo_NewFolder_FileAddedAfterCheck_SkippedNotEmpty_FolderAndFileStay()
    {
        var parent = Dir("new-folder-file-after-check");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => File.WriteAllText(Path.Combine(item.After, "報告書.txt"), "本文");

        var result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, SkippedOf(report, UndoVerdict.NotEmpty));
        Assert.Equal(0, report.Failed + report.Unconfirmed);
        Assert.Equal("報告書.txt=本文", Tree(item.After));
    }

    [Fact]
    public async Task Undo_NewFolder_StreamAddedAfterCheck_SkippedNotEmpty_FolderStays()
    {
        var parent = Dir("new-folder-stream-after-check");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => WriteNamedStream(item.After);

        var result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, SkippedOf(report, UndoVerdict.NotEmpty));
        Assert.Equal(item.Stamp.Id, IdOf(item.After));
    }

    [Fact]
    public async Task Undo_NewFolder_SwappedAfterCheck_SkippedReplaced_SwappedOneStays()
    {
        var parent = Dir("new-folder-swapped");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        var away = item.After + "-退避";
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () =>
        {
            Directory.Move(item.After, away);
            Directory.CreateDirectory(item.After);
        };

        var result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, SkippedOf(report, UndoVerdict.Replaced));
        Assert.True(IsPresent(item.After));
        Assert.Equal(item.Stamp.Id, IdOf(away));
    }

    /// <summary>
    /// Codex 2 回目 N8: 消す前の最後の確かめが「確かめられない」で、まだ何も消していなければ、そこでやめて記録を残す
    /// (結論は確かめられない。報告なし。Go は空)。前回も確かめられなかったなら、外す側。
    /// </summary>
    [Theory]
    [InlineData(false, UndoOutcome.KeepUnverifiable)]
    [InlineData(true, UndoOutcome.DropUnverifiable)]
    public async Task Undo_NewFolder_CannotCheck_Unverifiable_NothingRemoved_RecordKept(bool lastTime, UndoOutcome expected)
    {
        var parent = Dir("new-folder-cannot-check-" + lastTime);
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        var undo = NewUndo();
        undo.RemoveForTest = _ => RemoveEmptyResult.CannotCheck;

        var result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: lastTime);

        Assert.Equal(expected, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Empty(result.Decision.Go);
        Assert.Equal(new[] { UndoVerdict.Unverifiable }, result.Decision.Verdicts);
        Assert.True(IsPresent(item.After));
    }

    /// <summary>確かめのあとに消えた (開けない): 「元に戻せませんでした」。何も作り直さない。</summary>
    [Fact]
    public async Task Undo_NewFolder_GoneAfterCheck_Failed()
    {
        var parent = Dir("new-folder-gone-after-check");
        var item = await NewFolderAsync(parent, "新しいフォルダー");
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => Directory.Delete(item.After);

        var result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item), unverifiableLastTime: false);

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.Failed);
        Assert.Equal(0, report.Unconfirmed);
        Assert.True(IsMissing(item.After));
    }

    // ---- Codex 2 回目の直し ----

    /// <summary>戻した先の読み (移した物が元の場所に戻ったとき、その物の番号・大きさ・日時。読み取りの差し替え用)。</summary>
    private static UndoRead BackRead(UndoItem item, string name) =>
        new(UndoReadKind.Present, item.Stamp.IsDirectory, false, item.Stamp.Size, item.Stamp.Modified, item.Stamp.Id, name);

    /// <summary>N1: 戻す先の親の綴りが大文字と小文字だけ違う 2 つの項目は、親を別々に開く (畳んで 1 つにしない。項目ごとの綴りを保つ)。</summary>
    [Fact]
    public async Task Undo_Move_ParentsSpelledOnlyByCase_EachOpensItsOwnSpelling()
    {
        var a = Dir("parent-case", "Draft");
        var b = Dir("parent-case", "先");
        var f1 = Write(Path.Combine(a, "a.txt"), "1");
        var f2 = Write(Path.Combine(a, "b.txt"), "2");
        var items = await MoveAsync(b, f1, f2);
        var lower = Path.Combine(_root, "parent-case", "draft");
        var second = items[1] with { Before = Path.Combine(lower, "b.txt") };
        var opened = new List<string>();
        var undo = NewUndo();
        undo.ParentItemFailsForTest = p =>
        {
            lock (opened)
            {
                opened.Add(p);
            }
            return false;
        };

        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items[0], second), unverifiableLastTime: false);

        Assert.Equal(new[] { a, lower }, opened);
        Assert.Equal(2, ReportOf(result).Done);
        Assert.True(IsPresent(f1));
        Assert.True(IsPresent(f2));
    }

    /// <summary>N2: 転送用のスレッドの門が閉じた (終了が始まった) あとの戻す操作は、積まずに取り消しで断る。何も動かさない。</summary>
    [Fact]
    public async Task Undo_AfterTheTransferGateClosed_IsRefused_NothingQueuedOrMoved()
    {
        var parent = Dir("gate-closed");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        using var transfer = new ShellStaWorker();
        var undo = new ShellUndo(IntPtr.Zero, _log, transfer);
        transfer.CancelQueued();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false));

        var count = Assert.Single(undo.Counts());
        Assert.Equal(0, count.Cancelled);
        Assert.Equal(0, count.Running);
        Assert.False(undo.Running);
        Assert.True(IsPresent(item.After));
        Assert.True(IsMissing(file));
    }

    /// <summary>
    /// N3: 成功の通知のあと、後のパスが「途中のフォルダーが無い」と読めても、先祖を開けなければ (移した元の共有が切れたときも同じエラー)
    /// 「無くなった」とみなさず、「結果を確認できませんでした」に後のパスと戻す先を出す。
    /// </summary>
    [Fact]
    public async Task Undo_AfterPathReadsPathMissing_AncestorsUnreachable_Unconfirmed_NotDone()
    {
        var a = Dir("after-path-missing", "元");
        var b = Dir("after-path-missing", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var parentRead = UndoStat.Read(a);
        var items = await MoveAsync(b, file);
        var back = BackRead(items[0], "報告書.txt");
        var undo = NewUndo();
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, file) ? back : SamePath(p, a) ? parentRead : SamePath(p, items[0].After) ? UndoRead.PathMissing : UndoRead.UnreachableWith(53);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(0, report.Done + report.MovedUnverified);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, items[0].After));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, file));
    }

    private static bool IsAncestorOf(string ancestor, string path) =>
        path.StartsWith(ancestor.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 止まる読み (Codex 3 回目 S5): <see cref="Stall{T}"/> に入った読みは、テストが <see cref="Release"/> を呼ぶまで返らない (待ちの上限 30 秒は、
    /// テストが止まらないための安全のためだけ)。戻す操作が返った時点で <see cref="Returned"/> が 0 なら、止まった読みを待たずに返った (時計で測らない)。
    /// </summary>
    private sealed class StalledRead : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private int _entered;
        private int _returned;

        public int Entered => Volatile.Read(ref _entered);

        public int Returned => Volatile.Read(ref _returned);

        public T Stall<T>(T value)
        {
            Interlocked.Increment(ref _entered);
            _release.Wait(TimeSpan.FromSeconds(30));
            Interlocked.Increment(ref _returned);
            return value;
        }

        public void Release() => _release.Set();

        public void Dispose()
        {
            _release.Set();
            _release.Dispose();
        }
    }

    /// <summary>
    /// N4: 戻す前の先祖の確かめも、読みの全体の上限の中。止まる先祖の読みを待たずに、確かめられないで返す。
    /// 上限は短く (500 ms)、止まる読みは返した時点でまだ返っていない (Codex 3 回目 S5。経過時間では主張しない)。
    /// </summary>
    [Fact]
    public async Task Undo_PreCheck_AncestorReadStalls_BoundedByTheLimit_Unverifiable()
    {
        var a = Dir("stall-ancestor", "元");
        var b = Dir("stall-ancestor", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        var after = items[0].After;
        using var stall = new StalledRead();
        var undo = NewUndo();
        undo.ReadLimit = TimeSpan.FromMilliseconds(500);
        UndoStat.ReadOverrideForTest = p =>
        {
            if (SamePath(p, after))
            {
                return UndoRead.PathMissing;
            }
            if (IsAncestorOf(p, after))
            {
                return stall.Stall(new UndoRead(UndoReadKind.Present, true, false, 0, default, new ItemId(9, 9, default), null));
            }
            return UndoRead.Missing;
        };
        UndoExecution result;
        int returnedAtTheEnd;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
            returnedAtTheEnd = stall.Returned;
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
            stall.Release();
        }

        _output.WriteLine($"止まる読みに入った数 {stall.Entered}");
        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Equal(0, returnedAtTheEnd);
        Assert.True(IsPresent(after));
    }

    /// <summary>N4: 戻す前の直下の名前の列挙も、読みの全体の上限の中。止まる列挙を待たずに、確かめられないで返す (経過時間では主張しない。S5)。</summary>
    [Fact]
    public async Task Undo_PreCheck_ChildNamesStall_BoundedByTheLimit_Unverifiable()
    {
        var a = Dir("stall-names", "元");
        var b = Dir("stall-names", "先");
        var folder = Dir("stall-names", "元", "案件A");
        Write(Path.Combine(folder, "a.txt"), "あ");
        var items = await MoveAsync(b, folder);
        using var stall = new StalledRead();
        var undo = NewUndo();
        undo.ReadLimit = TimeSpan.FromMilliseconds(500);
        undo.ChildNamesBeforeRunForTest = _ => stall.Stall(items[0].Stamp.ChildNames);
        UndoExecution result;
        int returnedAtTheEnd;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
            returnedAtTheEnd = stall.Returned;
        }
        finally
        {
            stall.Release();
        }

        _output.WriteLine($"止まる列挙に入った数 {stall.Entered}");
        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Equal(0, returnedAtTheEnd);
        Assert.True(IsPresent(items[0].After));
        Assert.True(IsMissing(folder));
    }

    /// <summary>N4: 作れなかった親の読み直しも、同じ上限の中。止まる読みを待たずに、何も実行せず確かめられないで返す (経過時間では主張しない。S5)。</summary>
    [Fact]
    public async Task Undo_FailedParentReRead_Stalls_BoundedByTheLimit_Unverifiable()
    {
        var a = Dir("stall-parent", "元");
        var b = Dir("stall-parent", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var items = await MoveAsync(b, file);
        using var stall = new StalledRead();
        var undo = NewUndo();
        undo.ReadLimit = TimeSpan.FromMilliseconds(500);
        undo.ParentItemFailsForTest = p => SamePath(p, a);
        undo.BetweenCheckAndRunForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, a) ? stall.Stall(UndoRead.Missing) : new UndoRead(UndoReadKind.Present, true, false, 0, default, new ItemId(9, 9, default), null);
        UndoExecution result;
        int returnedAtTheEnd;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
            returnedAtTheEnd = stall.Returned;
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
            stall.Release();
        }

        _output.WriteLine($"止まる読みに入った数 {stall.Entered}");
        Assert.Equal(UndoOutcome.KeepUnverifiable, result.Decision.Outcome);
        Assert.Null(result.Report);
        Assert.Equal(0, returnedAtTheEnd);
        Assert.True(IsPresent(items[0].After));
    }

    /// <summary>
    /// N4: 実行のあとの効果の読みにも上限。止まる読みを待たずに、「結果を確認できませんでした」(経過時間では主張しない。S5)。
    /// 上限を短くするのは、積んだあと (実行のあとの段) だけ (戻す前の確かめは、ふつうの上限で本物を読む)。
    /// </summary>
    [Fact]
    public async Task Undo_AfterRun_ReadsStall_BoundedByTheLimit_Unconfirmed()
    {
        var parent = Dir("stall-after-run");
        var file = Write(Path.Combine(parent, "見積.txt"), "本文");
        var item = await RenameAsync(file, "見積_改.txt");
        using var stall = new StalledRead();
        var undo = NewUndo();
        undo.AfterQueueForTest = () =>
        {
            undo.ReadLimit = TimeSpan.FromMilliseconds(500);
            UndoStat.ReadOverrideForTest = _ => stall.Stall(UndoRead.Missing);
        };
        UndoExecution result;
        int returnedAtTheEnd;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);
            returnedAtTheEnd = stall.Returned;
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
            stall.Release();
        }

        _output.WriteLine($"止まる読みに入った数 {stall.Entered}");
        var report = ReportOf(result);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Equal(0, returnedAtTheEnd);
    }

    private static ShellUndo.Slot SlotAt(string after) =>
        new(new UndoItem(@"K:\共有\案件A\元.txt", after, new UndoStamp(new ItemId(1, 2, default), false, 0, default, null, null), null), "元.txt");

    /// <summary>N5: 通知の元のパスは、一字一句同じ席を先に当てる (大文字と小文字を畳んだ一致より先)。</summary>
    [Fact]
    public void MatchNotice_ExactSpellingWinsOverFoldedMatch()
    {
        var upper = SlotAt(@"K:\共有\案件A\Report.txt");
        var lower = SlotAt(@"K:\共有\案件A\report.txt");

        Assert.Same(lower, ShellUndo.MatchNotice(new[] { upper, lower }, @"K:\共有\案件A\report.txt"));
    }

    /// <summary>N5: 畳んで 2 つ以上の席に当たる通知は、どれにも当てない (項目は「通知なし」)。</summary>
    [Fact]
    public void MatchNotice_FoldedMatchOnTwoSlots_TakesNeither()
    {
        var upper = SlotAt(@"K:\共有\案件A\Report.txt");
        var lower = SlotAt(@"K:\共有\案件A\report.txt");

        Assert.Null(ShellUndo.MatchNotice(new[] { upper, lower }, @"K:\共有\案件A\REPORT.txt"));
    }

    /// <summary>見張り: 畳んで 1 つだけに当たる通知は、その席に当てる。</summary>
    [Fact]
    public void MatchNotice_FoldedMatchOnOneSlot_TakesIt()
    {
        var only = SlotAt(@"K:\共有\案件A\Report.txt");

        Assert.Same(only, ShellUndo.MatchNotice(new[] { only }, @"K:\共有\案件A\REPORT.txt"));
    }

    /// <summary>N7: 大文字と小文字だけを戻す名前の変更で、親フォルダーに記されている綴りを読めなければ、「戻した」と言わない。</summary>
    [Fact]
    public async Task CaseOnlyRenameBack_StoredNameUnreadable_Unconfirmed_NotDone()
    {
        var parent = Dir("case-stored-unknown");
        var file = Write(Path.Combine(parent, "Report.txt"), "本文");
        var item = await RenameAsync(file, "report.txt");
        var parentRead = UndoStat.Read(parent);
        var noName = UndoStat.Read(item.After) with { StoredName = null };
        var undo = NewUndo();
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, file) ? noName : SamePath(p, parent) ? parentRead : UndoRead.Missing;
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Rename, item), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.Unconfirmed);
    }

    /// <summary>N7: 戻した先の親が、番号は控えと同じでも再解析点になっていたら、「別の場所へ動かしたかもしれません」(動かした先を出す)。</summary>
    [Fact]
    public async Task Undo_DestinationParentNowReparse_WrongPlace_NotDone()
    {
        var a = Dir("dest-parent-reparse", "元");
        var b = Dir("dest-parent-reparse", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "本文");
        var parentReparse = UndoStat.Read(a) with { IsReparse = true };
        var items = await MoveAsync(b, file);
        var back = BackRead(items[0], "報告書.txt");
        var undo = NewUndo();
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = p =>
            SamePath(p, file) ? back : SamePath(p, a) ? parentReparse : UndoRead.Missing;
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(0, report.Done);
        Assert.Equal(1, report.WrongPlace);
        Assert.Contains(report.MovedPlaces, p => SamePath(p, file));
    }

    /// <summary>N10: シェルの窓で取りやめたかを、ログの 1 行に書く言い方 (読めなければ「不明」)。</summary>
    [Fact]
    public void AbortedNote_SaysYesNoOrUnknown()
    {
        Assert.Equal("あり", ShellUndo.AbortedNote(() => true));
        Assert.Equal("なし", ShellUndo.AbortedNote(() => false));
        Assert.Equal("不明", ShellUndo.AbortedNote(() => throw new System.Runtime.InteropServices.COMException("読めない (テスト)")));
    }

    /// <summary>N12: 別の名前で戻った物が 2 つなら、数えは 2 (名前は最初の 1 つ)。</summary>
    [Fact]
    public async Task Undo_TwoItemsBothRenamedOnCollision_RenamedCountIsTwo()
    {
        var parent = Dir("renamed-two");
        var f1 = Write(Path.Combine(parent, "報告書1.txt"), "戻す側1");
        var f2 = Write(Path.Combine(parent, "報告書2.txt"), "戻す側2");
        IReadOnlyList<UndoItem>? items = null;
        try
        {
            items = await RecycleAsync(f1, f2);
            var undo = NewUndo();
            undo.BetweenCheckAndRunForTest = () =>
            {
                File.WriteAllText(f1, "置いた側1");
                File.WriteAllText(f2, "置いた側2");
            };

            var result = await undo.ExecuteAsync(Record(UndoKind.Recycle, items.ToArray()), unverifiableLastTime: false);

            var report = ReportOf(result);
            Assert.Equal(2, report.Done);
            Assert.Equal(2, report.RenamedCount);
            Assert.NotNull(report.RenamedTo);
            Assert.Equal("置いた側1", File.ReadAllText(f1));
            Assert.Equal("置いた側2", File.ReadAllText(f2));
        }
        finally
        {
            await PurgeAsync(items);
        }
    }

    /// <summary>N12: 作ったフォルダーを消したあとの「確認できない」は、項目ごとに数える (場所の一覧を畳んだ数ではない)。</summary>
    [Fact]
    public async Task Undo_NewFolder_Unconfirmed_IsCountedPerItem()
    {
        var parent = Dir("new-folder-per-item");
        var item = await NewFolderAsync(parent, "Draft");
        var second = item with { After = Path.Combine(parent, "draft") };
        var undo = NewUndo();
        undo.RemoveForTest = _ => RemoveEmptyResult.Removed;
        undo.BetweenCheckAndRunForTest = () => UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(5);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item, second), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(2, report.Unconfirmed);
        Assert.Equal(0, report.Done);
    }

    // ---- N13: 追加のデータの一覧の読み方 ----

    /// <summary><c>FILE_STREAM_INFO</c> の 1 項目 (次までの距離、名前の長さ、大きさ 2 つ、名前)。</summary>
    private static byte[] StreamEntry(int next, string name, int? nameBytes = null)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(name);
        var entry = new byte[24 + bytes.Length];
        BitConverter.GetBytes(next).CopyTo(entry, 0);
        BitConverter.GetBytes(nameBytes ?? bytes.Length).CopyTo(entry, 4);
        bytes.CopyTo(entry, 24);
        return entry;
    }

    private static byte[] StreamBuffer(int size, params (int At, byte[] Bytes)[] parts)
    {
        var buffer = new byte[size];
        foreach (var (at, bytes) in parts)
        {
            bytes.CopyTo(buffer, at);
        }
        return buffer;
    }

    [Fact]
    public void ParseStreams_OnlyTheUnnamedData_None() =>
        Assert.Equal(ShellUndo.StreamCheck.None, ShellUndo.ParseStreams(StreamBuffer(64, (0, StreamEntry(0, "::$DATA")))));

    [Fact]
    public void ParseStreams_NamedStreamAfterTheUnnamedOne_Some() =>
        Assert.Equal(ShellUndo.StreamCheck.Some, ShellUndo.ParseStreams(StreamBuffer(128, (0, StreamEntry(40, "::$DATA")), (40, StreamEntry(0, ":メモ:$DATA")))));

    [Fact]
    public void ParseStreams_NegativeNext_Unknown() =>
        Assert.Equal(ShellUndo.StreamCheck.Unknown, ShellUndo.ParseStreams(StreamBuffer(64, (0, StreamEntry(-8, "::$DATA")))));

    [Fact]
    public void ParseStreams_NextInsideTheEntry_Unknown() =>
        Assert.Equal(ShellUndo.StreamCheck.Unknown, ShellUndo.ParseStreams(StreamBuffer(64, (0, StreamEntry(16, "::$DATA")))));

    [Fact]
    public void ParseStreams_NextBeyondTheBuffer_Unknown() =>
        Assert.Equal(ShellUndo.StreamCheck.Unknown, ShellUndo.ParseStreams(StreamBuffer(64, (0, StreamEntry(1000, "::$DATA")))));

    [Fact]
    public void ParseStreams_HeaderDoesNotFit_Unknown() =>
        Assert.Equal(ShellUndo.StreamCheck.Unknown, ShellUndo.ParseStreams(new byte[6]));

    // ---- P1: 項目の多い記録を、遅いが答える共有で戻す ----

    /// <summary>
    /// 並べて読んでいることを、時計で待たずに確かめる門 (Codex 3 回目 S5): 読みに入った数と、同時に入っていた数の最大を数え、
    /// 2 つ目が同時に入るまで、入った読みを待たせる (待ちの上限 5 秒は、テストが止まらないための安全のためだけ。並べて読んでいれば、すぐに開く)。
    /// </summary>
    private sealed class OverlapGate : IDisposable
    {
        private readonly ManualResetEventSlim _two = new();
        private int _inside;
        private int _peak;

        public int Peak => Volatile.Read(ref _peak);

        public T Enter<T>(Func<T> read)
        {
            var now = Interlocked.Increment(ref _inside);
            try
            {
                int peak;
                while ((peak = Volatile.Read(ref _peak)) < now && Interlocked.CompareExchange(ref _peak, now, peak) != peak)
                {
                }
                if (now >= 2)
                {
                    _two.Set();
                }
                _two.Wait(TimeSpan.FromSeconds(5));
                return read();
            }
            finally
            {
                Interlocked.Decrement(ref _inside);
            }
        }

        public void Dispose()
        {
            _two.Set();
            _two.Dispose();
        }
    }

    /// <summary>
    /// P1: 300 個のファイルを移して戻す。実行のあとの読みを並べて行う (読み取りの差し替え。戻した先・後のパス・元の親の答えは、本物と同じ値を返す)。
    /// 並べていることは、同時に 2 つ以上の読みが入ったことで主張する (Codex 3 回目 S5。前は 1 回 30 ms の読みと上限の競争で見ていた。速さは計測に任せる)。
    /// 全部が「元に戻しました」になる。
    /// </summary>
    [Fact]
    public async Task Undo_ManyItems_SlowButAnsweringReadsAfterRun_AllDone()
    {
        const int count = 300;
        var a = Dir("many-slow", "元");
        var b = Dir("many-slow", "先");
        var files = Enumerable.Range(0, count).Select(n => Write(Path.Combine(a, $"見積{n:D3}.txt"), "x")).ToArray();
        var parentRead = UndoStat.Read(a);
        // 移すのはシェルを通さずに (準備を速くするため)。記録の値は、移したあとに読む (Task 7 の MoveAsync と同じ組み立て)
        var items = files.Select(f =>
        {
            var to = Path.Combine(b, Path.GetFileName(f));
            File.Move(f, to);
            return ItemAfterMove(f, to, parentRead.Id!.Value);
        }).ToArray();
        var back = new Dictionary<string, UndoRead>(StringComparer.OrdinalIgnoreCase);
        var afters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            back[item.Before!] = BackRead(item, Path.GetFileName(item.Before!));
            afters.Add(item.After);
        }
        using var gate = new OverlapGate();
        var undo = NewUndo();
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = p => gate.Enter(() =>
            back.TryGetValue(p, out var r) ? r : SamePath(p, a) ? parentRead : afters.Contains(p) ? UndoRead.Missing : UndoRead.UnreachableWith(53));
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        _output.WriteLine($"300 項目: Done {report.Done}、Unconfirmed {report.Unconfirmed}、同時に入った読みの最大 {gate.Peak}");
        Assert.True(gate.Peak >= 2, $"同時に入った読みの最大 {gate.Peak}");
        Assert.Equal(0, report.Unconfirmed);
        Assert.Equal(count, report.Done);
    }

    /// <summary>
    /// P1: 100 個のフォルダーを移して戻す。戻す前の直下の名前の読みを並べて行い、確かめは通る (<c>KeepUnverifiable</c> にならない)。
    /// 並べていることは、同時に 2 つ以上の読みが入ったことで主張する (Codex 3 回目 S5。前は 1 回 50 ms の読みと 2 秒の上限の競争で見ていて、
    /// スレッド プールが冷えていると落ちうる形だった)。上限はふつうのまま。
    /// 準備はシェルを通さずに作り、確かめのあとに後のフォルダーを消して、シェルの移動を走らせない (見るのは確かめの結論だけ。100 個の移動は遅い)。
    /// </summary>
    [Fact]
    public async Task Undo_ManyFolders_SlowChildNamesBeforeRun_StillProceeds()
    {
        const int count = 100;
        var a = Dir("many-folders", "元");
        var parentId = IdOf(a);
        var items = Enumerable.Range(0, count).Select(n =>
        {
            var after = Dir("many-folders", "先", $"案件{n:D3}");
            return ItemAfterMove(Path.Combine(a, $"案件{n:D3}"), after, parentId);
        }).ToArray();
        var names = items.ToDictionary(i => i.After, i => i.Stamp.ChildNames, StringComparer.OrdinalIgnoreCase);
        using var gate = new OverlapGate();
        var undo = NewUndo();
        undo.ChildNamesBeforeRunForTest = p => gate.Enter(() => names.TryGetValue(p, out var n) ? n : null);
        undo.BetweenCheckAndRunForTest = () =>
        {
            foreach (var item in items)
            {
                Directory.Delete(item.After);
            }
        };
        var result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);

        _output.WriteLine($"100 フォルダー: {result.Decision.Outcome}、同時に入った読みの最大 {gate.Peak}");
        Assert.True(gate.Peak >= 2, $"同時に入った読みの最大 {gate.Peak}");
        Assert.Equal(UndoOutcome.Proceed, result.Decision.Outcome);
        Assert.Equal(count, result.Decision.Go.Count);
    }

    [Fact]
    public void ParseStreams_NameLengthBeyondTheBuffer_Unknown() =>
        Assert.Equal(ShellUndo.StreamCheck.Unknown, ShellUndo.ParseStreams(StreamBuffer(40, (0, StreamEntry(0, "::$DATA", nameBytes: 400)))));

    // ---- Codex 3 回目の直し (S1・S2・S3) ----

    /// <summary>S1: 「確かめる場所」は、大文字と小文字だけ違う 2 つの場所を両方残す (大文字と小文字を区別する共有では別の物でありうる)。同じ綴りは 1 回 (末尾の区切りは見ない)。</summary>
    [Fact]
    public void AddOnce_KeepsPlacesThatDifferOnlyByCase()
    {
        var places = new List<string>();

        ShellUndo.AddOnce(places, @"K:\共有\案件A\Report.txt");
        ShellUndo.AddOnce(places, @"K:\共有\案件A\report.txt");
        ShellUndo.AddOnce(places, @"K:\共有\案件A\report.txt\");

        Assert.Equal(new[] { @"K:\共有\案件A\Report.txt", @"K:\共有\案件A\report.txt" }, places);
    }

    /// <summary>S1: 戻した先のまとめも、大文字と小文字だけ違う 2 つのフォルダーを 1 つにしない (Draft と draft の両方へ戻ったら、1 つの場所を言わない)。</summary>
    [Fact]
    public void OnlyPlace_FoldersThatDifferOnlyByCase_AreTwoPlaces() =>
        Assert.Null(ShellUndo.OnlyPlace(new[] { @"K:\共有\Draft", @"K:\共有\draft" }));

    /// <summary>見張り: 同じ綴りのフォルダーだけなら、その 1 つ。</summary>
    [Fact]
    public void OnlyPlace_SameSpelling_IsThatPlace() =>
        Assert.Equal(@"K:\共有\Draft", ShellUndo.OnlyPlace(new[] { @"K:\共有\Draft", @"K:\共有\Draft" }));

    /// <summary>
    /// S1: 確かめのあとに元の名前の物ができ、シェルが別の名前で戻して成功を知らせた。そのあとの読みが答えない (共有が切れた) ので「結果を確認できませんでした」。
    /// その「確かめる場所」に、記録の 2 つのパスだけでなく、シェルが知らせた別の名前のパス (戻した物が実際に在る所) も出す (設計書 9.4)。
    /// </summary>
    [Fact]
    public async Task Undo_RenamedOnCollision_ThenReadsUnreachable_UnconfirmedPlacesIncludeTheNotifiedDestination()
    {
        var a = Dir("collision-unconfirmed", "元");
        var b = Dir("collision-unconfirmed", "先");
        var file = Write(Path.Combine(a, "報告書.txt"), "戻す側");
        var items = await MoveAsync(b, file);
        var undo = NewUndo();
        undo.BetweenCheckAndRunForTest = () => File.WriteAllText(file, "置いた側");
        undo.AfterQueueForTest = () => UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(53);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.Move, items), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var report = ReportOf(result);
        Assert.Equal(1, report.Unconfirmed);
        Assert.Equal("置いた側", File.ReadAllText(file));
        var moved = Assert.Single(Directory.GetFiles(a), p => !SamePath(p, file));
        Assert.Equal("戻す側", File.ReadAllText(moved));
        _output.WriteLine("確かめる場所: " + string.Join(" | ", report.UnconfirmedPlaces.Select(p => Path.GetRelativePath(_root, p))));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, moved));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, items[0].After));
        Assert.Contains(report.UnconfirmedPlaces, p => SamePath(p, file));
    }

    private static readonly UndoRead FolderRead = new(UndoReadKind.Present, true, false, 0, default, new ItemId(9, 9, default), null);

    /// <summary>
    /// 1 つの元のフォルダー (無い) から移した <paramref name="count"/> 個のファイルの記録 (パスはテストの一時フォルダーの下の架空の物。読みは全部差し替える)。
    /// 後のパスは「無い」、元のパスと元の親も「無い」、元の親の親だけ「在る」と答えさせると、項目ごとに元の親を読み、元の親の先祖をさかのぼる。
    /// </summary>
    private (UndoRecord Record, string Parent, string Grandparent) ManyItemsFromOneMissingParent(int count)
    {
        var grandparent = Path.Combine(_root, "one-parent");
        var parent = Path.Combine(grandparent, "元");
        var items = Enumerable.Range(0, count).Select(n => new UndoItem(
            Path.Combine(parent, $"見積{n:D2}.txt"),
            Path.Combine(grandparent, "先", $"見積{n:D2}.txt"),
            new UndoStamp(new ItemId(1, (UInt128)(100 + n), default), false, 4, default, null, null),
            new ItemId(1, 2, default))).ToArray();
        return (Record(UndoKind.Move, items), parent, grandparent);
    }

    /// <summary>
    /// S2: 同じ元のフォルダーから移した多くの項目を戻す前の確かめで、その元のフォルダーは 1 回だけ読み、その先祖のさかのぼりも 1 回だけ (答えは項目の全部へ配る)。
    /// 回数で主張する (時間では主張しない)。
    /// </summary>
    [Fact]
    public async Task Undo_PreCheck_ManyItemsFromOneParent_ReadsTheParentAndItsAncestorOnce()
    {
        var (record, parent, grandparent) = ManyItemsFromOneMissingParent(20);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        UndoStat.ReadOverrideForTest = p =>
        {
            lock (counts)
            {
                counts[p] = counts.GetValueOrDefault(p) + 1;
            }
            return string.Equals(p, grandparent, StringComparison.Ordinal) ? FolderRead : UndoRead.Missing;
        };
        UndoExecution result;
        try
        {
            result = await NewUndo().ExecuteAsync(record, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        _output.WriteLine($"結論 {result.Decision.Outcome}、元の親を読んだ回数 {counts.GetValueOrDefault(parent)}、その親 {counts.GetValueOrDefault(grandparent)}");
        Assert.Equal(1, counts.GetValueOrDefault(parent));
        Assert.Equal(1, counts.GetValueOrDefault(grandparent));
        Assert.All(record.Items, i => Assert.Equal(1, counts.GetValueOrDefault(i.After)));
        Assert.All(record.Items, i => Assert.Equal(1, counts.GetValueOrDefault(i.Before!)));
    }

    /// <summary>見張り (S2): 重なりを省いても、答えは項目の全部へ配る (どの項目の結論も、1 つだけのときと同じ)。</summary>
    [Fact]
    public async Task Undo_PreCheck_ManyItemsFromOneParent_EveryItemGetsTheSharedAnswer()
    {
        var (record, _, grandparent) = ManyItemsFromOneMissingParent(5);
        var (single, _, _) = ManyItemsFromOneMissingParent(1);
        UndoStat.ReadOverrideForTest = p => string.Equals(p, grandparent, StringComparison.Ordinal) ? FolderRead : UndoRead.Missing;
        UndoExecution many;
        UndoExecution one;
        try
        {
            many = await NewUndo().ExecuteAsync(record, unverifiableLastTime: false);
            one = await NewUndo().ExecuteAsync(single, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        Assert.Equal(one.Decision.Outcome, many.Decision.Outcome);
        Assert.All(many.Decision.Verdicts, v => Assert.Equal(one.Decision.Verdicts[0], v));
    }

    /// <summary>
    /// S3: 戻す前の読みの全部 (最初のまとめ読みを含む) が、段の始めに決めた 1 つの期限を使う (最初のまとめ読みにも残りの時間を渡す)。
    /// 期限の値そのものを控えて比べる (時計で待たない)。
    /// </summary>
    [Fact]
    public async Task Undo_PreCheck_EveryReadSetUsesTheOneDeadlineOfThePhase()
    {
        var (record, _, grandparent) = ManyItemsFromOneMissingParent(3);
        var seen = new List<(ShellUndo.ReadPhase Phase, long Deadline)>();
        var undo = NewUndo();
        undo.ReadDeadlineForTest = (phase, deadline) =>
        {
            lock (seen)
            {
                seen.Add((phase, deadline));
            }
        };
        UndoStat.ReadOverrideForTest = p => string.Equals(p, grandparent, StringComparison.Ordinal) ? FolderRead : UndoRead.Missing;
        try
        {
            await undo.ExecuteAsync(record, unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var before = seen.Where(s => s.Phase == ShellUndo.ReadPhase.BeforeRun).Select(s => s.Deadline).ToArray();
        _output.WriteLine($"戻す前の読みの組 {before.Length}、期限の種類 {before.Distinct().Count()}");
        Assert.True(before.Length >= 2, $"戻す前の読みの組 {before.Length}");
        Assert.Single(before.Distinct());
    }

    /// <summary>
    /// S3: 作ったフォルダーを 2 つ消したあとの効果の読みは、フォルダーごとに新しい期限を始めず、段で 1 つの期限を使う。
    /// 期限の値そのものを控えて比べる (時計で待たない)。
    /// </summary>
    [Fact]
    public async Task Undo_NewFolder_TwoRemoved_EffectReadsShareOneDeadline()
    {
        var parent = Dir("new-folder-one-deadline");
        var item = await NewFolderAsync(parent, "Draft");
        var second = item with { After = Path.Combine(parent, "draft") };
        var seen = new List<(ShellUndo.ReadPhase Phase, long Deadline)>();
        var undo = NewUndo();
        undo.RemoveForTest = _ => RemoveEmptyResult.Removed;
        undo.ReadDeadlineForTest = (phase, deadline) =>
        {
            lock (seen)
            {
                seen.Add((phase, deadline));
            }
        };
        undo.BetweenCheckAndRunForTest = () => UndoStat.ReadOverrideForTest = _ => UndoRead.UnreachableWith(5);
        UndoExecution result;
        try
        {
            result = await undo.ExecuteAsync(Record(UndoKind.NewFolder, item, second), unverifiableLastTime: false);
        }
        finally
        {
            UndoStat.ReadOverrideForTest = null;
        }

        var after = seen.Where(s => s.Phase == ShellUndo.ReadPhase.AfterRun).Select(s => s.Deadline).ToArray();
        _output.WriteLine($"実行のあとの読みの組 {after.Length}、期限の種類 {after.Distinct().Count()}");
        Assert.Equal(2, ReportOf(result).Unconfirmed);
        Assert.True(after.Length >= 2, $"実行のあとの読みの組 {after.Length}");
        Assert.Single(after.Distinct());
    }
}
