using TndFinder.Core.Dialogs;
using TndFinder.Core.Logging;
using TndFinder.Core.Paths;
using TndFinder.Core.Time;
using TndFinder.Core.Undo;
using static Vanara.Windows.Shell.ShellFileOperations;

namespace TndFinder.Shell.Tests;

public sealed class ShellFileOpsTests : IDisposable
{
    private readonly string _root;
    private readonly string _logDir;
    private readonly AppLog _log;
    private readonly ShellStaWorker _worker;

    public ShellFileOpsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "tndfinder-fileops-" + Guid.NewGuid().ToString("N"));
        _logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDir);
        _log = new AppLog(_logDir, new SystemClock());
        _worker = new ShellStaWorker();
    }

    public void Dispose()
    {
        _worker.Dispose();
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// GetAttributes は見に行けなかったときに例外を投げる (Exists と違って false に潰さない)。
    /// 「無い」と言われたときだけ null を返す。
    /// </summary>
    private static FileAttributes? AttributesOrNullIfAbsent(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    [Fact]
    public async Task NewFolder_Rename_Delete_RoundTrip_InTemp()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        // 1) 新しいフォルダー: 戻り値は作られたフルパスで、実体がディレクトリとして在る。
        var created = await ops.NewFolderAsync(parent, "alpha");
        Assert.NotNull(created);
        Assert.Equal(Path.Combine(parent, "alpha"), created, ignoreCase: true);
        var createdAttr = AttributesOrNullIfAbsent(created!);
        Assert.NotNull(createdAttr);
        Assert.True(createdAttr!.Value.HasFlag(FileAttributes.Directory));

        // 2) 名前の変更: 戻り値は新しいフルパス。旧名は無く、新名が在る。
        var renamed = await ops.RenameAsync(created!, "beta");
        Assert.NotNull(renamed);
        Assert.Equal(Path.Combine(parent, "beta"), renamed, ignoreCase: true);
        Assert.Null(AttributesOrNullIfAbsent(created!));
        var renamedAttr = AttributesOrNullIfAbsent(renamed!);
        Assert.NotNull(renamedAttr);
        Assert.True(renamedAttr!.Value.HasFlag(FileAttributes.Directory));

        // 3) 完全に削除: もう無い。削除は常に FOF_NOCONFIRMATION (確認はアプリが出す) なので、シェルの確認ダイアログは出ない。
        Assert.Equal(ShellFailure.None, await ops.DeleteAsync(new[] { renamed! }, permanent: true));
        Assert.Null(AttributesOrNullIfAbsent(renamed!));

        // 親は残っている (削除が親まで及んでいない)。
        Assert.NotNull(AttributesOrNullIfAbsent(parent));
    }

    /// <summary>
    /// Task 5 F7: 種類ごとの数え。作業用スレッドを前の仕事で塞いでおき、削除を積む (積まれている = InFlight)。終了で取り消すと、
    /// 取り消した削除が 1 と数えられ、ファイルは残っている (テストの一時フォルダーの中だけ)。
    /// R08 から、名前の変更は作業用スレッドに積まれない (その操作だけのスレッドで走る) ので、積む操作を削除に替えた (主張は同じ)。
    /// 帳簿で待っている名前の変更の取り消しの数えは <c>Gate_close_counts_a_waiting_rename_as_cancelled_once</c>。
    /// </summary>
    [Fact]
    public async Task Operations_are_counted_by_kind_and_queued_ones_cancelled_at_shutdown_are_reported()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積_元.txt");
        File.WriteAllBytes(file, new byte[4]);
        var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, _log, worker);
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        _ = worker.RunAsync(() =>
        {
            started.Set();
            release.Wait(10_000);
            return 0;
        });
        Assert.True(started.Wait(5000));

        var delete = ops.DeleteAsync(new[] { file }, permanent: true);
        Assert.True(ops.InFlight(Core.Startup.FileOpKind.Delete));
        Assert.False(ops.InFlight(Core.Startup.FileOpKind.Rename));
        Assert.False(ops.WaitUntilIdle(Core.Startup.FileOpKind.Delete, TimeSpan.FromMilliseconds(200)));
        // 帳簿の待ちが明けて、作業用スレッドの列に積まれるまで待つ (塞いでいる仕事と合わせて 2 つ)。積まれる前に終了すると、取り消しではなく「積めなかった」になる
        Assert.True(SpinWait.SpinUntil(() => worker.QueuedCount == 2, 10_000));

        var shutdown = Task.Run(() => worker.Shutdown(TimeSpan.FromSeconds(5), cancelQueued: true));
        // 眠らずに、門が閉じるまで待つ (上限つき。通しのレビュー V3)
        Assert.True(SpinWait.SpinUntil(() => worker.QueueClosed, 10_000));
        release.Set();

        Assert.True(await shutdown);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delete);
        var counts = ops.Counts();
        Assert.Equal(1, counts.Single(c => c.Kind == Core.Startup.FileOpKind.Delete).Cancelled);
        Assert.All(counts, c => Assert.Equal(0, c.Running));
        Assert.False(ops.InFlight(Core.Startup.FileOpKind.Delete));
        Assert.NotNull(AttributesOrNullIfAbsent(file));
    }

    /// <summary>
    /// 0.2.5 の試用 (2026-11-20): 使えない名前の名前の変更は、シェルへ渡す前に断る (「:」「/」「\」を含む名前を受け取ったシェルの名前の変更は戻ってこない)。
    /// 作成 (<c>NewItemAsync</c>) と同じ <see cref="Core.Paths.ItemNameRules"/> の答えで、呼び出しそのものから <see cref="ArgumentException"/>。
    /// シェルへは渡さない: 確認用の差し替え (シェルの代わりに呼ばれる所) を入れておき、それが 1 回も呼ばれないことを見る。
    /// 差し替えを入れてあるので、守りが無いコードで走らせても、本物のシェルには届かない (止まらない・窓が出ない)。
    /// </summary>
    [Theory]
    [InlineData("見積:控え.txt")]
    [InlineData("見積/控え.txt")]
    [InlineData("見積\\控え.txt")]
    [InlineData("見積*.txt")]
    [InlineData("見積?.txt")]
    [InlineData("見積\"控え\".txt")]
    [InlineData("見積<控え>.txt")]
    [InlineData("見積|控え.txt")]
    [InlineData("見積\t控え.txt")]
    [InlineData("見積.")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("NUL")]
    [InlineData("con")]
    [InlineData("lpt¹")]
    public void Rename_to_a_name_the_rules_reject_is_refused_before_the_shell(string newName)
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積_元.txt");
        File.WriteAllBytes(file, new byte[4]);
        var passedToShell = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            RenameOverrideForHarness = (_, name) =>
            {
                passedToShell.Add(name);
                return null;
            },
        };

        var thrown = Assert.Throws<ArgumentException>(() => { _ = ops.RenameReportingAsync(file, newName); });
        Assert.Throws<ArgumentException>(() => { _ = ops.RenameAsync(file, newName); });

        Assert.Equal("newName", thrown.ParamName);
        Assert.Empty(passedToShell);
        Assert.False(ops.InFlight(Core.Startup.FileOpKind.Rename));
        Assert.NotNull(AttributesOrNullIfAbsent(file));
    }

    /// <summary>
    /// 上の守りが、差し替えを入れていない (製品と同じ) ときにも効くこと: 守りが差し替えの分かれ道の中だけに在ると、上のテストは通るが製品では断らない。
    /// 作業用スレッドを先に終わらせておく: 守りが無いコードでは、積む所で <see cref="ObjectDisposedException"/> になり、本物のシェルには届かない
    /// (止まらない・窓が出ない)。守りが在れば、積む前に <see cref="ArgumentException"/>。
    /// </summary>
    [Theory]
    [InlineData("見積:控え.txt")]
    [InlineData("見積/控え.txt")]
    [InlineData("見積\\控え.txt")]
    [InlineData("NUL")]
    public void Rename_to_a_rejected_name_is_refused_without_the_harness_override_too(string newName)
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積_元.txt");
        File.WriteAllBytes(file, new byte[4]);
        var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, _log, worker);
        worker.Dispose();

        Assert.Throws<ArgumentException>(() => { _ = ops.RenameReportingAsync(file, newName); });

        Assert.False(ops.InFlight(Core.Startup.FileOpKind.Rename));
        Assert.NotNull(AttributesOrNullIfAbsent(file));
    }

    /// <summary>上の守りが、使える名前を断らないこと (差し替えに 1 回届く)。</summary>
    [Fact]
    public async Task Rename_to_an_ordinary_name_still_reaches_the_shell()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積_元.txt");
        File.WriteAllBytes(file, new byte[4]);
        var passedToShell = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            RenameOverrideForHarness = (path, name) =>
            {
                passedToShell.Add(name);
                return Path.Combine(Path.GetDirectoryName(path)!, name);
            },
        };

        var renamed = await ops.RenameReportingAsync(file, "見積：控え (2).txt");

        Assert.Equal(new[] { "見積：控え (2).txt" }, passedToShell);
        Assert.Equal(Path.Combine(parent, "見積：控え (2).txt"), renamed.Path);
    }

    /// <summary>
    /// 最終レビュー B の FB7: 作業用スレッドが終わったあと (積めずに同期で投げる) の操作は、積んだと数えたままにしない
    /// (数えが残ると、終了の待ちと WARN が「まだ積まれている」と読む)。対象はテストの一時フォルダーのファイル (積めないので触れない)。
    /// R08 から、作業用スレッドに積むのは削除だけなので、操作を削除に替えた (主張は同じ。例外は、帳簿の待ちのあとなので、タスクに乗って返る)。
    /// </summary>
    [Fact]
    public async Task An_operation_that_cannot_be_queued_is_not_left_counted()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "控え_積めない.txt");
        File.WriteAllBytes(file, new byte[4]);
        var worker = new ShellStaWorker();
        var ops = new ShellFileOps(IntPtr.Zero, _log, worker);
        worker.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => ops.DeleteAsync(new[] { file }, permanent: true));

        Assert.False(ops.InFlight(Core.Startup.FileOpKind.Delete));
        Assert.All(ops.Counts(), c => Assert.Equal(0, c.Running));
        Assert.NotNull(AttributesOrNullIfAbsent(file));
    }

    /// <summary>
    /// Task 5 F5: 項目を開けない (シェルの操作を始める前の失敗) は、シェルが何も出さないので BeforeShell で返す (呼び出し元が知らせる)。
    /// 対象はテストの一時フォルダーの中の、無いファイル (開く所で失敗し、何も消さない・変えない)。
    /// </summary>
    [Fact]
    public async Task Delete_and_rename_of_an_item_that_cannot_be_opened_report_a_failure_before_the_shell()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var keep = Path.Combine(parent, "残す.txt");
        File.WriteAllBytes(keep, new byte[4]);
        var missing = Path.Combine(parent, "無い_見積.txt");
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        Assert.Equal(ShellFailure.BeforeShell, await ops.DeleteAsync(new[] { missing }, permanent: true));
        var renamed = await ops.RenameReportingAsync(missing, "別名.txt");

        Assert.Null(renamed.Path);
        Assert.Equal(ShellFailure.BeforeShell, renamed.Failure);
        Assert.NotNull(AttributesOrNullIfAbsent(keep));
    }

    [Fact]
    public async Task NewFolder_SameNameTwice_ShellPicksNumberedName()
    {
        var parent = Path.Combine(_root, "dup");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var first = await ops.NewFolderAsync(parent, "alpha");
        Assert.Equal(Path.Combine(parent, "alpha"), first, ignoreCase: true);

        // 2 回目は競合ダイアログを出さず、シェルの規則で「alpha (2)」になる。
        var second = await ops.NewFolderAsync(parent, "alpha");
        Assert.NotNull(second);
        Assert.Equal(Path.Combine(parent, "alpha (2)"), second, ignoreCase: true);
        var attr = AttributesOrNullIfAbsent(second!);
        Assert.NotNull(attr);
        Assert.True(attr!.Value.HasFlag(FileAttributes.Directory));

        // 1 つ目は上書きされずに残っている。
        Assert.NotNull(AttributesOrNullIfAbsent(first!));
    }

    [Fact]
    public async Task NewFolder_DatedPrefixTwice_SecondStartsWithPrefix()
    {
        var parent = Path.Combine(_root, "dated");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var name = DatedFolderName.Prefix(DatedFolderName.DefaultFormat, new DateTime(2026, 11, 28));

        var first = await ops.NewFolderAsync(parent, name);
        var second = await ops.NewFolderAsync(parent, name);

        Assert.Equal("20261128_", Path.GetFileName(first));
        Assert.NotNull(second);
        Assert.StartsWith("20261128_", Path.GetFileName(second), StringComparison.Ordinal);
        Assert.NotEqual(first, second, StringComparer.OrdinalIgnoreCase);
        // 測った名前 (2026-11-28、Windows 11): シェルは「名前 (2)」にする
        Assert.Equal("20261128_ (2)", Path.GetFileName(second));
        Assert.True(AttributesOrNullIfAbsent(second!)!.Value.HasFlag(FileAttributes.Directory));
        Assert.NotNull(AttributesOrNullIfAbsent(first!));
    }

    [Fact]
    public async Task NewFile_CreatesEmptyFile_InTemp()
    {
        var parent = Path.Combine(_root, "files");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var created = await ops.NewFileAsync(parent, "memo.txt");
        Assert.NotNull(created);
        Assert.Equal(Path.Combine(parent, "memo.txt"), created, ignoreCase: true);
        var attr = AttributesOrNullIfAbsent(created!);
        Assert.NotNull(attr);
        Assert.False(attr!.Value.HasFlag(FileAttributes.Directory));
        Assert.Equal(0, new FileInfo(created!).Length);
    }

    [Fact]
    public async Task NewFile_SameNameTwice_ShellPicksNumberedName()
    {
        var parent = Path.Combine(_root, "files-dup");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var first = await ops.NewFileAsync(parent, "memo.txt");
        Assert.Equal(Path.Combine(parent, "memo.txt"), first, ignoreCase: true);

        // 2 回目は競合ダイアログを出さず、シェルの規則で「memo (2).txt」になる (拡張子の手前に番号)。
        var second = await ops.NewFileAsync(parent, "memo.txt");
        Assert.NotNull(second);
        Assert.Equal(Path.Combine(parent, "memo (2).txt"), second, ignoreCase: true);
        var attr = AttributesOrNullIfAbsent(second!);
        Assert.NotNull(attr);
        Assert.False(attr!.Value.HasFlag(FileAttributes.Directory));
        Assert.NotNull(AttributesOrNullIfAbsent(first!));
    }

    [Theory]
    [InlineData("a:b.txt")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("memo.txt.")]
    public async Task NewFile_InvalidName_ThrowsBeforeTouchingTheShell(string name)
    {
        var parent = Path.Combine(_root, "files-bad");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        // 引数の検査で返る: ワーカーへ積む前なので、例外は Task ではなく呼び出しそのものから出る。
        Assert.Throws<ArgumentException>(() => { _ = ops.NewFileAsync(parent, name); });
        Assert.Equal(0, _worker.QueuedCount);
        Assert.Empty(Directory.GetFileSystemEntries(parent));
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(unchecked((int)0x80270000), true)]
    [InlineData(unchecked((int)0x800704C7), true)]
    [InlineData(unchecked((int)0x80070005), false)]
    [InlineData(unchecked((int)0x80004005), false)]
    [InlineData(0, false)]
    public void IsUserCancelHResult_Table(int hresult, bool expected)
    {
        Assert.Equal(expected, ShellFileOps.IsUserCancelHResult(hresult));
    }

    /// <summary>
    /// 名前の変更・新しい項目の結果 (Settle) の分類。中止は失敗より先に見る: 中止の HRESULT がイベントの結果で届いても
    /// (AnyOperationsAborted が立たなくても) 「失敗」ではなく「中止」。
    /// </summary>
    [Theory]
    [InlineData(unchecked((int)0x80270000), false, false, ShellOpOutcome.Cancelled)]
    [InlineData(unchecked((int)0x800704C7), false, false, ShellOpOutcome.Cancelled)]
    [InlineData(unchecked((int)0x80270000), true, false, ShellOpOutcome.Cancelled)]
    [InlineData(0, true, false, ShellOpOutcome.Cancelled)]
    [InlineData(unchecked((int)0x80070005), false, false, ShellOpOutcome.Failed)]
    [InlineData(unchecked((int)0x80004005), false, true, ShellOpOutcome.Failed)]
    [InlineData(0, false, true, ShellOpOutcome.Done)]
    [InlineData(0, false, false, ShellOpOutcome.Unconfirmed)]
    public void Classify_CancelBeforeFailure(int hresult, bool anyAborted, bool hasResult, ShellOpOutcome expected)
    {
        Assert.Equal(expected, ShellFileOps.Classify(hresult, anyAborted, hasResult));
    }

    // FOF_NOCONFIRMATION 0x10 / FOF_ALLOWUNDO 0x40 / FOF_WANTNUKEWARNING 0x4000 (Vanara の名前と、同じ意味の値の両方で主張する)
    private const uint FofNoConfirmation = 0x10;
    private const uint FofAllowUndo = 0x40;
    private const uint FofWantNukeWarning = 0x4000;

    /// <summary>
    /// 「ごみ箱へ移動」と表示した Delete: 確認はアプリが出すのでシェルの確認は止め、送れなかったときだけシェルが完全削除の警告を出す (設計 5.12 の安全網)。
    /// </summary>
    [Fact]
    public void DeleteFlags_ShownAsRecycle_NoShellConfirmation_AllowUndo_AndNukeWarning()
    {
        var flags = ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: true);

        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.NoConfirmation));
        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.AllowUndo));
        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.WantNukeWarning));
        Assert.Equal(FofNoConfirmation | FofAllowUndo | FofWantNukeWarning, (uint)flags & (FofNoConfirmation | FofAllowUndo | FofWantNukeWarning));
    }

    /// <summary>
    /// 「完全に削除」と表示した Delete (見分けが「送れない」: ネットワーク ドライブなど): 利用者は完全な削除に同意済みなので、シェルの警告を足さない
    /// (足すと、送れない項目でシェルの白い警告が 2 つ目の確認として出る)。送れると分かればごみ箱へ (AllowUndo は残す)。
    /// </summary>
    [Fact]
    public void DeleteFlags_ShownAsPermanent_NoShellConfirmation_AllowUndo_NoNukeWarning()
    {
        var flags = ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: false);

        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.NoConfirmation));
        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.AllowUndo));
        Assert.False(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.WantNukeWarning));
        Assert.Equal(FofNoConfirmation | FofAllowUndo, (uint)flags & (FofNoConfirmation | FofAllowUndo | FofWantNukeWarning));
    }

    /// <summary>Shift+Delete: 表示はいつも「完全に削除」。警告の有無の引数にかかわらず、確認を止め、元に戻す記録も警告も付けない。</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeleteFlags_ShiftDelete_NoConfirmationOnly(bool warnIfNotRecycled)
    {
        var flags = ShellFileOps.DeleteFlags(permanent: true, warnIfNotRecycled);

        Assert.True(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.NoConfirmation));
        Assert.False(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.AllowUndo));
        Assert.False(flags.HasFlag(Vanara.Windows.Shell.ShellFileOperations.OperationFlags.WantNukeWarning));
        Assert.Equal(FofNoConfirmation, (uint)flags & (FofNoConfirmation | FofAllowUndo | FofWantNukeWarning));
    }

    /// <summary>アプリの確認で「キャンセル」: シェルの中止と同じモジュール・文言の INFO を 1 行。パスは伏せる (フォルダー名を出さない)。</summary>
    [Fact]
    public void ReportDeleteCancelled_WritesOneInfoLine_LikeTheShellCancel()
    {
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var paths = new[] { Path.Combine(_root, "02_文書", "見積書.xlsx"), Path.Combine(_root, "02_文書", "メモ.txt") };

        ops.ReportDeleteCancelled(paths);

        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        var line = Assert.Single(lines);
        Assert.Contains("[INFO] ShellFileOps: delete は中止されました: ", line, StringComparison.Ordinal);
        Assert.Contains("ほか 1 件", line, StringComparison.Ordinal);
        Assert.DoesNotContain("02_文書", line, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, line, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Task 6 (「元に戻す」0.3.0): フラグの整理と、記録の値 ----

    private static readonly OperationFlags[] AllDeleteFlags =
    {
        ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: true),
        ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: false),
        ShellFileOps.DeleteFlags(permanent: true, warnIfNotRecycled: true),
        ShellFileOps.DeleteFlags(permanent: true, warnIfNotRecycled: false),
    };

    private static IEnumerable<OperationFlags> EveryProductFlags() =>
        AllDeleteFlags.Concat(new[] { ShellFileOps.RenameFlags, ShellFileOps.NewItemFlags, ShellTransfer.MoveFlags, ShellUndo.UndoFlags });

    /// <summary>設計書 5.6 (利用者の決定 7): エクスプローラーの「元に戻す」の記録を、どの操作でも残さない。</summary>
    [Fact]
    public void Flags_NoAddUndoRecord_Anywhere()
    {
        Assert.All(EveryProductFlags(), f => Assert.False(f.HasFlag(OperationFlags.AddUndoRecord), f.ToString()));
    }

    /// <summary>設計書 5.6: <c>AllowUndo</c> は、ごみ箱へ送る削除 (Shift+Delete でない削除) だけ。</summary>
    [Fact]
    public void Flags_AllowUndo_OnlyOnDelete()
    {
        Assert.True(ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: true).HasFlag(OperationFlags.AllowUndo));
        Assert.True(ShellFileOps.DeleteFlags(permanent: false, warnIfNotRecycled: false).HasFlag(OperationFlags.AllowUndo));
        Assert.False(ShellFileOps.DeleteFlags(permanent: true, warnIfNotRecycled: true).HasFlag(OperationFlags.AllowUndo));
        Assert.False(ShellFileOps.DeleteFlags(permanent: true, warnIfNotRecycled: false).HasFlag(OperationFlags.AllowUndo));
        Assert.False(ShellFileOps.RenameFlags.HasFlag(OperationFlags.AllowUndo));
        Assert.False(ShellFileOps.NewItemFlags.HasFlag(OperationFlags.AllowUndo));
        Assert.False(ShellTransfer.MoveFlags.HasFlag(OperationFlags.AllowUndo));
    }

    /// <summary>設計書 5.6: <c>FOF_NO_CONNECTED_ELEMENTS</c> (0x2000) を全部に。保存した Web ページの <c>.html</c> と <c>_files</c> を別々の物として扱う。</summary>
    [Fact]
    public void Flags_NoConnectedElements_Everywhere()
    {
        Assert.All(EveryProductFlags(), f =>
        {
            Assert.True(f.HasFlag(OperationFlags.NoConnectedElements), f.ToString());
            Assert.Equal(0x2000u, (uint)f & 0x2000u);
        });
    }

    /// <summary>押した時点の姿 (製品と同じ読み方)。見直しつきの削除に渡す。</summary>
    private static DeleteSeen[] SeenNow(ShellFileOps ops, IReadOnlyList<string> paths) =>
        ops.ReadAtPress(paths).Select(n => new DeleteSeen(n.IsDirectory, n.Size, n.Modified, n.OpenedModified)).ToArray();

    /// <summary>
    /// 作ったばかりのフォルダーの更新日時を決まった値にする。中にファイルを書いた直後は、フォルダーの更新日時 (親の索引の値) があとから動くことがあり、
    /// 削除の見直しが「変わった」でやめる (2026-11-20 に 1 回見た)。見直しの比べ方は変えずに、テストの側で動かない姿にしておく。
    /// </summary>
    private static void StillFolder(string folder) => Directory.SetLastWriteTime(folder, new DateTime(2024, 4, 1, 9, 30, 0, DateTimeKind.Local));

    private static ItemId IdOf(string path)
    {
        var read = UndoStat.Read(path);
        Assert.Equal(UndoReadKind.Present, read.Kind);
        Assert.NotNull(read.Id);
        return read.Id!.Value;
    }

    [Fact]
    public async Task Rename_ReturnsUndoItem_BeforeAfterStampAndParentId()
    {
        var parent = Path.Combine(_root, "work");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積.txt");
        File.WriteAllBytes(file, new byte[7]);
        var parentId = IdOf(parent);
        var fileId = IdOf(file);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var result = await ops.RenameReportingAsync(file, "見積_改.txt");

        var expected = Path.Combine(parent, "見積_改.txt");
        Assert.Equal(ShellOpOutcome.Done, result.Outcome);
        Assert.Equal(expected, result.Path, ignoreCase: true);
        Assert.NotNull(result.Undo);
        var undo = result.Undo!;
        Assert.Equal(file, undo.Before, ignoreCase: true);
        Assert.Equal(expected, undo.After, ignoreCase: true);
        Assert.Equal(parentId, undo.BeforeParent);
        var now = UndoStat.Read(expected);
        Assert.Equal(fileId, undo.Stamp.Id);
        Assert.False(undo.Stamp.IsDirectory);
        Assert.Equal(7, undo.Stamp.Size);
        Assert.Equal(now.Modified, undo.Stamp.Modified);
        Assert.Null(undo.Stamp.ChildNames);
        Assert.Null(undo.Stamp.Tree);
    }

    [Fact]
    public async Task NewFolder_ReturnsUndoItem_WithEmptyChildNames()
    {
        var parent = Path.Combine(_root, "new");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var result = await ops.CreateAsync(parent, "案件A", folder: true);

        var expected = Path.Combine(parent, "案件A");
        Assert.Equal(ShellOpOutcome.Done, result.Outcome);
        Assert.NotNull(result.Undo);
        var undo = result.Undo!;
        Assert.Null(undo.Before);
        Assert.Null(undo.BeforeParent);
        Assert.Equal(expected, undo.After, ignoreCase: true);
        Assert.Equal(IdOf(expected), undo.Stamp.Id);
        Assert.True(undo.Stamp.IsDirectory);
        Assert.Equal(UndoStamp.EmptyChildNames, undo.Stamp.ChildNames);
        Assert.Null(undo.Stamp.Tree);
    }

    [Fact]
    public async Task NewFolder_AutoSuffixedName_StillReturnsUndoItem()
    {
        var parent = Path.Combine(_root, "new-dup");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var first = await ops.CreateAsync(parent, "案件A", folder: true);
        var second = await ops.CreateAsync(parent, "案件A", folder: true);

        var expected = Path.Combine(parent, "案件A (2)");
        Assert.Equal(expected, second.Path, ignoreCase: true);
        Assert.NotNull(first.Undo);
        Assert.NotNull(second.Undo);
        Assert.Equal(expected, second.Undo!.After, ignoreCase: true);
        Assert.Equal(IdOf(expected), second.Undo.Stamp.Id);
        Assert.NotEqual(first.Undo!.Stamp.Id, second.Undo.Stamp.Id);
        Assert.Equal(UndoStamp.EmptyChildNames, second.Undo.Stamp.ChildNames);
    }

    /// <summary>新しいファイルにも、読める値をそのまま返す (0.3.0 では使う側が印にする)。ファイルの控えに直下の名前は無い。</summary>
    [Fact]
    public async Task NewFile_ReturnsUndoItem_WithoutChildNames()
    {
        var parent = Path.Combine(_root, "new-file");
        Directory.CreateDirectory(parent);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var result = await ops.CreateAsync(parent, "メモ.txt", folder: false);

        var expected = Path.Combine(parent, "メモ.txt");
        Assert.NotNull(result.Undo);
        Assert.Equal(expected, result.Undo!.After, ignoreCase: true);
        Assert.False(result.Undo.Stamp.IsDirectory);
        Assert.Equal(0, result.Undo.Stamp.Size);
        Assert.Null(result.Undo.Stamp.ChildNames);
        Assert.Equal(IdOf(expected), result.Undo.Stamp.Id);
    }

    /// <summary>
    /// ごみ箱へ送る削除: 項目ごとに、元のパス・ごみ箱の中の解析名・削除の前と同じ物の番号・前の親の番号を返す。フォルダーの直下の名前は、削除の前と同じ。
    /// 終わりに、ごみ箱の中の自分の物を完全に消す (finally。片付けられなければ落ちる)。
    /// </summary>
    [Fact]
    public async Task Delete_ToRecycleBin_ReturnsRecycledItems_WithBinPathAndSameId()
    {
        var parent = Path.Combine(_root, "recycle");
        var file = Path.Combine(parent, "報告書.txt");
        var folder = Path.Combine(parent, "案件B");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(file, new byte[5]);
        File.WriteAllBytes(Path.Combine(folder, "a.txt"), new byte[1]);
        File.WriteAllBytes(Path.Combine(folder, "b.txt"), new byte[2]);
        StillFolder(folder);
        var parentId = IdOf(parent);
        var fileId = IdOf(file);
        var folderId = IdOf(folder);
        var folderNames = UndoStat.ChildNames(folder);
        Assert.NotNull(folderNames);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var paths = new[] { file, folder };
        ShellDeleteResult? result = null;
        try
        {
            result = await ops.DeleteCheckedAsync(paths, SeenNow(ops, paths), permanent: false, warnIfNotRecycled: false);

            Assert.Equal(DeleteRecheckOutcome.Proceed, result.Decision?.Outcome);
            Assert.Equal(0, result.NotRecycled);
            Assert.Equal(2, result.Recycled.Count);
            var f = Assert.Single(result.Recycled, i => string.Equals(i.Before, file, StringComparison.OrdinalIgnoreCase));
            var d = Assert.Single(result.Recycled, i => string.Equals(i.Before, folder, StringComparison.OrdinalIgnoreCase));
            Assert.Contains("$Recycle.Bin", f.After, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("$Recycle.Bin", d.After, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(fileId, f.Stamp.Id);
            Assert.Equal(5, f.Stamp.Size);
            Assert.False(f.Stamp.IsDirectory);
            Assert.Null(f.Stamp.ChildNames);
            Assert.Equal(folderId, d.Stamp.Id);
            Assert.True(d.Stamp.IsDirectory);
            Assert.Equal(folderNames, d.Stamp.ChildNames);
            Assert.Equal(parentId, f.BeforeParent);
            Assert.Equal(parentId, d.BeforeParent);
            Assert.Equal(fileId, IdOf(f.After));
            Assert.Null(AttributesOrNullIfAbsent(file));
            Assert.Null(AttributesOrNullIfAbsent(folder));
        }
        finally
        {
            await RecycleBinCleanup.PurgeAsync(_worker, _root, result?.Recycled.Select(i => i.After) ?? Enumerable.Empty<string>());
        }
    }

    /// <summary>完全な削除: ごみ箱の中の項目が無い (通知の DestItem が null) ので、記録の値は無く、積んだ項目の数だけ「送れなかった」に数える。</summary>
    [Fact]
    public async Task Delete_Permanent_ReturnsNoRecycledItems_CountsNotRecycled()
    {
        var parent = Path.Combine(_root, "permanent");
        Directory.CreateDirectory(parent);
        var a = Path.Combine(parent, "見積.xlsx");
        var b = Path.Combine(parent, "報告書.txt");
        File.WriteAllBytes(a, new byte[3]);
        File.WriteAllBytes(b, new byte[4]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var paths = new[] { a, b };

        var result = await ops.DeleteCheckedAsync(paths, SeenNow(ops, paths), permanent: true, warnIfNotRecycled: false);

        Assert.Empty(result.Recycled);
        Assert.Equal(2, result.NotRecycled);
        Assert.Null(AttributesOrNullIfAbsent(a));
        Assert.Null(AttributesOrNullIfAbsent(b));
    }

    /// <summary>フォルダーの完全な削除では、中の項目にも通知が来る。数えるのは積んだ項目 (フォルダー 1 つ) の通知だけ。</summary>
    [Fact]
    public async Task Delete_FolderPermanent_ChildNotificationsAreNotCounted()
    {
        var parent = Path.Combine(_root, "permanent-folder");
        var folder = Path.Combine(parent, "案件C");
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { "a.txt", "b.txt", "c.txt" })
        {
            File.WriteAllBytes(Path.Combine(folder, name), new byte[1]);
        }
        StillFolder(folder);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var paths = new[] { folder };

        var result = await ops.DeleteCheckedAsync(paths, SeenNow(ops, paths), permanent: true, warnIfNotRecycled: false);

        Assert.Equal(DeleteRecheckOutcome.Proceed, result.Decision?.Outcome);
        Assert.Empty(result.Recycled);
        Assert.Equal(1, result.NotRecycled);
        Assert.Null(AttributesOrNullIfAbsent(folder));
    }

    /// <summary>
    /// 設計書 5.6: 保存した Web ページの <c>.html</c> だけを (ごみ箱へ) 削除しても、対の <c>_files</c> フォルダーは残る (<c>FOF_NO_CONNECTED_ELEMENTS</c>)。
    /// 記録に入るのは <c>.html</c> だけ。終わりに、ごみ箱の中の自分の物を完全に消す (フラグが無いと <c>_files</c> も入るので、元の場所で探して消す)。
    /// </summary>
    [Fact]
    public async Task Delete_HtmlFile_LeavesItsFilesFolder()
    {
        var parent = Path.Combine(_root, "html");
        var files = Path.Combine(parent, "見本_files");
        Directory.CreateDirectory(files);
        var html = Path.Combine(parent, "見本.html");
        File.WriteAllText(html, "<html></html>");
        File.WriteAllText(Path.Combine(files, "a.txt"), "a");
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        var paths = new[] { html };
        ShellDeleteResult? result = null;
        try
        {
            result = await ops.DeleteCheckedAsync(paths, SeenNow(ops, paths), permanent: false, warnIfNotRecycled: false);

            Assert.Null(AttributesOrNullIfAbsent(html));
            Assert.NotNull(AttributesOrNullIfAbsent(files));
            Assert.NotNull(AttributesOrNullIfAbsent(Path.Combine(files, "a.txt")));
            var item = Assert.Single(result.Recycled);
            Assert.Equal(html, item.Before, ignoreCase: true);
        }
        finally
        {
            await RecycleBinCleanup.PurgeAsync(_worker, _root, result?.Recycled.Select(i => i.After) ?? Enumerable.Empty<string>());
        }
    }

    /// <summary>
    /// 計測 (Task 6 Step 4、設計書 13 章): 1500 個のファイルをごみ箱へ送る削除で、通知の中の控えの読み取りが操作を遅らせる時間 (合計 2 秒以内)。
    /// ふつうの <c>dotnet test</c> では何もしない (利用者のごみ箱に 1500 個を一時に入れるため)。走らせるとき (PowerShell):
    /// <c>$env:TND_PERF_UNDO = '1'; dotnet test tests/TndFinder.Shell.Tests --filter "FullyQualifiedName~Delete_1500Files_ToRecycleBin"</c>。
    /// 結果は標準出力ではなく、一時フォルダーの外 (<c>%TEMP%\tndfinder-undo-perf.txt</c>) に 1 行書く。
    /// </summary>
    [Fact]
    [Trait("Category", "Perf")]
    public async Task Delete_1500Files_ToRecycleBin_NoticeReadsStayUnderTwoSeconds()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TND_PERF_UNDO")))
        {
            return;
        }
        var parent = Path.Combine(_root, "perf");
        Directory.CreateDirectory(parent);
        var paths = Enumerable.Range(0, 1500).Select(i => Path.Combine(parent, $"報告書_{i:D4}.txt")).ToArray();
        foreach (var p in paths)
        {
            File.WriteAllBytes(p, new byte[16]);
        }
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        ShellDeleteResult? result = null;
        string line;
        try
        {
            var seen = SeenNow(ops, paths);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            result = await ops.DeleteCheckedAsync(paths, seen, permanent: false, warnIfNotRecycled: false);
            watch.Stop();
            line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} recycled={result.Recycled.Count} notRecycled={result.NotRecycled} "
                + $"preReads={ops.LastPreReadTime.TotalMilliseconds:F0}ms noticeReads={ops.LastNoticeReadTime.TotalMilliseconds:F0}ms whole={watch.Elapsed.TotalMilliseconds:F0}ms";
        }
        finally
        {
            await RecycleBinCleanup.PurgeAsync(_worker, _root, result?.Recycled.Select(i => i.After) ?? Enumerable.Empty<string>());
        }
        var left = await _worker.RunAsync(() => RecycleBinCleanup.Mine(_root).Count);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "tndfinder-undo-perf.txt"), line + $" leftInBin={left}" + Environment.NewLine);
        Assert.Equal(0, left);
        Assert.Equal(1500, result!.Recycled.Count);
        Assert.True(ops.LastNoticeReadTime + ops.LastPreReadTime < TimeSpan.FromSeconds(2), line);
    }

    // ---- Codex 1 回目の直し ----

    /// <summary>
    /// F: 削除では、控えの操作の前の読みを、見直し (DeleteRecheck) の前に行う (見直しから実行までの間を延ばさない)。
    /// 読みの口を差し替えて、呼ばれた順を控える (読む値は本物)。対象は一時フォルダーのファイル (ごみ箱へ送り、終わりに片付ける)。
    /// </summary>
    [Fact]
    public async Task Delete_PreOperationReads_HappenBeforeTheRecheck()
    {
        var parent = Path.Combine(_root, "order");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "報告書.txt");
        File.WriteAllBytes(file, new byte[3]);
        var order = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            UndoReadersForTest = UndoCapture.Readers.Default with
            {
                ReadBatch = (paths, limit) =>
                {
                    lock (order) { order.Add("capture"); }
                    return UndoStat.ReadBatch(paths, limit);
                },
            },
        };
        var seen = SeenNow(ops, new[] { file });
        ops.RecheckOverrideForHarness = p =>
        {
            lock (order) { order.Add("recheck"); }
            return ItemStat.ReadForRecheck(p);
        };

        // ごみ箱へ送る削除で確かめる (完全削除は、前の読みをしない。直しの 2 回目 M)。終わりに、ごみ箱の中の自分の物を消す
        ShellDeleteResult? result = null;
        try
        {
            result = await ops.DeleteCheckedAsync(new[] { file }, seen, permanent: false, warnIfNotRecycled: false);

            Assert.Equal(DeleteRecheckOutcome.Proceed, result.Decision?.Outcome);
            Assert.Equal(new[] { "capture", "recheck" }, order);
            Assert.Null(AttributesOrNullIfAbsent(file));
        }
        finally
        {
            await RecycleBinCleanup.PurgeAsync(_worker, _root, result?.Recycled.Select(i => i.After) ?? Enumerable.Empty<string>());
        }
    }

    /// <summary>
    /// M: 完全削除 (フラグに AllowUndo が無い) では、控えのための操作の前の読みを行わない (記録を作れないので使われない)。
    /// NotRecycled の数え方は変わらない (完全削除の 2 つのテストが見張り)。
    /// </summary>
    [Fact]
    public async Task Delete_Permanent_SkipsThePreOperationReads()
    {
        var parent = Path.Combine(_root, "permanent-no-pre");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "報告書.txt");
        File.WriteAllBytes(file, new byte[3]);
        var batches = 0;
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            UndoReadersForTest = UndoCapture.Readers.Default with
            {
                ReadBatch = (paths, limit) =>
                {
                    Interlocked.Increment(ref batches);
                    return UndoStat.ReadBatch(paths, limit);
                },
            },
        };

        var result = await ops.DeleteCheckedAsync(new[] { file }, SeenNow(ops, new[] { file }), permanent: true, warnIfNotRecycled: false);

        Assert.Equal(DeleteRecheckOutcome.Proceed, result.Decision?.Outcome);
        Assert.Null(AttributesOrNullIfAbsent(file));
        Assert.Equal(0, Volatile.Read(ref batches));
        Assert.Equal(1, result.NotRecycled);
        Assert.Empty(result.Recycled);
    }

    /// <summary>
    /// J: 通知の処理の中で投げても、外へ出さない。名前の変更そのものは済み、結果のパスは返り、その項目は「控えなし」。WARN にフルパスを書かない。
    /// </summary>
    [Fact]
    public async Task Rename_NoticeHandlerThrows_DoesNotEscape_ItemIsUnstamped()
    {
        var parent = Path.Combine(_root, "throwing");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積.txt");
        File.WriteAllBytes(file, new byte[2]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            NoticeProbeForTest = _ => throw new InvalidCastException("通知の処理の失敗 (試し)"),
        };

        var result = await ops.RenameReportingAsync(file, "見積_改.txt");

        var expected = Path.Combine(parent, "見積_改.txt");
        Assert.NotNull(AttributesOrNullIfAbsent(expected));
        Assert.Equal(ShellOpOutcome.Done, result.Outcome);
        Assert.Equal(expected, result.Path, ignoreCase: true);
        Assert.Null(result.Undo);
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        var warn = Assert.Single(lines, l => l.Contains("rename の通知の処理に失敗しました", StringComparison.Ordinal));
        Assert.Contains("[WARN]", warn, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, warn, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// K: テストの片付けは、元の場所がテストの一時フォルダーの下だと読めた物だけを消す。渡されたパスが外の物なら消さずに、「残っている」で落ちる。
    /// 外の物は、このテストが別の一時フォルダーに作ったファイル (利用者の物には触れない)。
    /// </summary>
    [Fact]
    public async Task RecycleBinCleanup_DoesNotDeleteAKnownPathOutsideTheTestFolder()
    {
        var other = Path.Combine(Path.GetTempPath(), "tndfinder-purge-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(other);
        var outside = Path.Combine(other, "見積.txt");
        File.WriteAllBytes(outside, new byte[1]);
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => RecycleBinCleanup.PurgeAsync(_worker, _root, new[] { outside }));

            Assert.NotNull(AttributesOrNullIfAbsent(outside));
        }
        finally
        {
            try { Directory.Delete(other, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    // ---- Codex 5 Z5: シェルの操作を始めたあとの想定内の失敗 ----

    /// <summary>通知の中の控えの読みを、いつも「見に行けなかった」にする (控えが作れない。操作の前の読みは本物)。</summary>
    private static UndoCapture.Readers UnreadableStamps() => UndoCapture.Readers.Default with { Read = _ => UndoRead.Unreachable };

    /// <summary>操作の直後に投げる差し替え (投げた回数だけを控える。主張は外で行う)。</summary>
    private static Action<string> ThrowAfterPerform(List<string> seen) => what =>
    {
        lock (seen) { seen.Add(what); }
        throw new System.Runtime.InteropServices.COMException("取りやめの印の読みの失敗 (試し)", unchecked((int)0x80004005));
    };

    /// <summary>
    /// 名前の変更は済んだが、控えを読めず、そのあと想定内の例外で終わった: 今までどおり Failed・Path なし・Undo なしで、FaultedAfterStart が立つ。
    /// </summary>
    [Fact]
    public async Task Rename_FaultAfterPerform_StampUnreadable_FailedButFaultedAfterStart()
    {
        var parent = Path.Combine(_root, "z5-rename");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "報告書.txt");
        File.WriteAllBytes(file, new byte[4]);
        var seen = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            UndoReadersForTest = UnreadableStamps(),
            AfterPerformForTest = ThrowAfterPerform(seen),
        };

        var result = await ops.RenameReportingAsync(file, "報告書_改.txt");

        Assert.Equal(new[] { "rename" }, seen);
        Assert.Equal(ShellOpOutcome.Failed, result.Outcome);
        Assert.Null(result.Path);
        Assert.Null(result.Undo);
        Assert.Equal(ShellFailure.None, result.Failure);
        Assert.True(result.FaultedAfterStart);
        // ディスクの上では、名前が変わっている (起きたかどうかが分からない、の中身)
        Assert.NotNull(AttributesOrNullIfAbsent(Path.Combine(parent, "報告書_改.txt")));
        Assert.Null(AttributesOrNullIfAbsent(file));
    }

    /// <summary>新しいフォルダーで同じ形: Failed・Path なし・Undo なしで、FaultedAfterStart が立つ。フォルダーはできている。</summary>
    [Fact]
    public async Task NewFolder_FaultAfterPerform_StampUnreadable_FailedButFaultedAfterStart()
    {
        var parent = Path.Combine(_root, "z5-new");
        Directory.CreateDirectory(parent);
        var seen = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            UndoReadersForTest = UnreadableStamps(),
            AfterPerformForTest = ThrowAfterPerform(seen),
        };

        var result = await ops.CreateAsync(parent, "案件A", folder: true);

        Assert.Equal(new[] { "new-folder" }, seen);
        Assert.Equal(ShellOpOutcome.Failed, result.Outcome);
        Assert.Null(result.Path);
        Assert.Null(result.Undo);
        Assert.True(result.FaultedAfterStart);
        Assert.True(Directory.Exists(Path.Combine(parent, "案件A")));
    }

    /// <summary>見張り: シェルの操作を始める前の失敗 (無いパスの名前の変更) は BeforeShell で、FaultedAfterStart は立たない。</summary>
    [Fact]
    public async Task Rename_FailsBeforeShell_NotFaultedAfterStart()
    {
        var parent = Path.Combine(_root, "z5-missing");
        Directory.CreateDirectory(parent);
        var missing = Path.Combine(parent, "無い.txt");
        var seen = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker) { AfterPerformForTest = ThrowAfterPerform(seen) };

        var result = await ops.RenameReportingAsync(missing, "無い_改.txt");

        Assert.Empty(seen);
        Assert.Equal(ShellOpOutcome.Failed, result.Outcome);
        Assert.Equal(ShellFailure.BeforeShell, result.Failure);
        Assert.False(result.FaultedAfterStart);
    }

    /// <summary>見張り: ふつうに成功した名前の変更と新しいフォルダーでは、FaultedAfterStart は立たない。</summary>
    [Fact]
    public async Task Rename_And_NewFolder_Succeed_NotFaultedAfterStart()
    {
        var parent = Path.Combine(_root, "z5-ok");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積.txt");
        File.WriteAllBytes(file, new byte[2]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var renamed = await ops.RenameReportingAsync(file, "見積_改.txt");
        var created = await ops.CreateAsync(parent, "下書き", folder: true);

        Assert.Equal(ShellOpOutcome.Done, renamed.Outcome);
        Assert.False(renamed.FaultedAfterStart);
        Assert.Equal(ShellOpOutcome.Done, created.Outcome);
        Assert.False(created.FaultedAfterStart);
    }

    /// <summary>見張り: 控えが読めて、そのあと想定内の例外で終わった → 控えは今までどおり返り (起きた変更の控え)、FaultedAfterStart も立つ。</summary>
    [Fact]
    public async Task Rename_FaultAfterPerform_StampRead_KeepsUndo_AndFaultedAfterStart()
    {
        var parent = Path.Combine(_root, "z5-stamped");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "報告書.txt");
        File.WriteAllBytes(file, new byte[4]);
        var seen = new List<string>();
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker) { AfterPerformForTest = ThrowAfterPerform(seen) };

        var result = await ops.RenameReportingAsync(file, "報告書_改.txt");

        Assert.Equal(new[] { "rename" }, seen);
        Assert.Equal(ShellOpOutcome.Failed, result.Outcome);
        Assert.Null(result.Path);
        Assert.NotNull(result.Undo);
        Assert.Equal(Path.Combine(parent, "報告書_改.txt"), result.Undo!.After, ignoreCase: true);
        Assert.True(result.FaultedAfterStart);
    }

    /// <summary>確認用ハーネスの口: 設定されていると、シェルを呼ばずに、差し替えの結果をそのまま返す (ファイルは変わらない)。</summary>
    [Fact]
    public async Task RenameResultOverrideForHarness_ReturnsTheResultAsIs_WithoutTheShell()
    {
        var parent = Path.Combine(_root, "z5-harness");
        Directory.CreateDirectory(parent);
        var file = Path.Combine(parent, "見積.txt");
        File.WriteAllBytes(file, new byte[2]);
        var calls = new List<(string Path, string Name)>();
        var canned = new ShellRenameResult(null, ShellFailure.None, ShellOpOutcome.Failed) { FaultedAfterStart = true };
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            RenameResultOverrideForHarness = (p, n) =>
            {
                calls.Add((p, n));
                return canned;
            },
            RenameOverrideForHarness = (_, _) => throw new InvalidOperationException("先に見ない口が呼ばれた"),
        };

        var result = await ops.RenameReportingAsync(file, "見積_改.txt");

        Assert.Same(canned, result);
        Assert.Equal(new[] { (file, "見積_改.txt") }, calls);
        Assert.NotNull(AttributesOrNullIfAbsent(file));
        // 名前の決まりの確かめは、差し替えより先 (使えない名前は、差し替えに届かない)
        // (呼び出しそのものから同期に投げる。シェルにも差し替えにも渡さない)
        Assert.Throws<ArgumentException>(() => { _ = ops.RenameReportingAsync(file, "見積:改.txt"); });
        Assert.Single(calls);
    }

    // ---- R08 Task 3: 帳簿 (FileOpGate) を通す ----

    private static readonly DateTimeOffset FixedTime = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    /// <summary>
    /// 見直しつきの削除を、作業用スレッドの上の差し替え (シェルの代わり) の中で止める。見直しは決まった姿を返す (本物のフォルダーの日時の揺れを見ない)。
    /// 何も消さない (差し替えなので、シェルに渡らない)。<c>entered</c> が立ったら、削除は作業用スレッドの上で走っている。
    /// </summary>
    private static Task<ShellDeleteResult> StopDeleteIn(ShellFileOps ops, string target, ManualResetEventSlim entered, ManualResetEventSlim release)
    {
        ops.RecheckOverrideForHarness = _ => DeleteNow.Present(true, 0, FixedTime, FixedTime);
        ops.DeleteOverrideForHarness = (_, _) =>
        {
            entered.Set();
            release.Wait(10_000);
        };
        return ops.DeleteCheckedAsync(new[] { target }, new[] { new DeleteSeen(true, 0, FixedTime, FixedTime) }, permanent: true, warnIfNotRecycled: false);
    }

    /// <summary>
    /// R08 の届いた声の形: 作業用スレッドが (大きい削除で) ふさがっていても、関わりの無い新規作成と名前の変更は、その操作だけのスレッドで終わる。
    /// 直す前: どちらも、ふさいだ作業用スレッドの列の後ろに積まれ、5 秒では終わらない。
    /// </summary>
    [Fact]
    public async Task Create_and_rename_finish_while_the_delete_worker_is_blocked()
    {
        var other = Path.Combine(_root, "別");
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(other, "資料.txt"), new byte[3]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        using var hold = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var holder = _worker.RunAsync(() =>
        {
            started.Set();
            hold.Wait(15_000);
            return 0;
        });
        Assert.True(started.Wait(5000));
        try
        {
            var creating = ops.CreateAsync(other, "新しいフォルダー", folder: true);
            var renaming = ops.RenameReportingAsync(Path.Combine(other, "資料.txt"), "資料2.txt");
            Assert.Same(creating, await Task.WhenAny(creating, Task.Delay(5000)));
            Assert.Same(renaming, await Task.WhenAny(renaming, Task.Delay(5000)));
            Assert.True(Directory.Exists(Path.Combine(other, "新しいフォルダー")));
            Assert.True(File.Exists(Path.Combine(other, "資料2.txt")));
            Assert.False(holder.IsCompleted); // 作業用スレッドは、まだふさがっている
        }
        finally
        {
            hold.Set();
            await holder;
        }
    }

    /// <summary>止めた削除の中への新規作成は、削除が終わるまで待ち、待つ知らせ (onWaiting) が 1 回来る。</summary>
    [Fact]
    public async Task Create_inside_an_in_flight_delete_target_waits()
    {
        var target = Path.Combine(_root, "古い資料");
        Directory.CreateDirectory(target);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deleting = StopDeleteIn(ops, target, entered, release);
        try
        {
            Assert.True(entered.Wait(5000));
            var waited = 0;
            var creating = ops.CreateAsync(target, "新しいフォルダー", folder: true, onWaiting: () => Interlocked.Increment(ref waited));

            await Task.Delay(300);
            Assert.False(creating.IsCompleted);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref waited) > 0, 2000));
            release.Set();
            Assert.Same(creating, await Task.WhenAny(creating, Task.Delay(5000)));
            Assert.Equal(1, Volatile.Read(ref waited));
            Assert.True(Directory.Exists(Path.Combine(target, "新しいフォルダー")));
        }
        finally
        {
            release.Set();
            await deleting;
        }
    }

    /// <summary>止めた削除と関わりの無い新規作成は、すぐ終わり、待つ知らせは来ない。</summary>
    [Fact]
    public async Task Unrelated_create_does_not_call_onWaiting()
    {
        var target = Path.Combine(_root, "古い資料");
        var other = Path.Combine(_root, "別");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(other);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deleting = StopDeleteIn(ops, target, entered, release);
        try
        {
            Assert.True(entered.Wait(5000));
            var waited = 0;
            var creating = ops.CreateAsync(other, "新しいフォルダー", folder: true, onWaiting: () => Interlocked.Increment(ref waited));

            Assert.Same(creating, await Task.WhenAny(creating, Task.Delay(5000)));
            Assert.Equal(0, Volatile.Read(ref waited));
            Assert.True(Directory.Exists(Path.Combine(other, "新しいフォルダー")));
        }
        finally
        {
            release.Set();
            await deleting;
        }
    }

    /// <summary>同じ親への新規作成を 2 回続けて出すと、出した順に「新しいフォルダー」「新しいフォルダー (2)」になる (Review Focus 5)。</summary>
    [Fact]
    public async Task Two_new_folders_in_one_parent_keep_their_order()
    {
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        for (var i = 0; i < 20; i++)
        {
            var parent = Path.Combine(_root, "順_" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(parent);

            var first = ops.CreateAsync(parent, "新しいフォルダー", folder: true);
            var second = ops.CreateAsync(parent, "新しいフォルダー", folder: true);

            Assert.Equal("新しいフォルダー", Path.GetFileName((await first).Path));
            Assert.Equal("新しいフォルダー (2)", Path.GetFileName((await second).Path));
        }
    }

    /// <summary>帳簿で待っている名前の変更は、待っている間ずっと「積まれている」(InFlight) に数わる (0 に見える間が無い)。</summary>
    [Fact]
    public async Task A_waiting_rename_stays_in_flight_until_it_starts()
    {
        var target = Path.Combine(_root, "古い資料");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "a.txt"), new byte[1]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deleting = StopDeleteIn(ops, target, entered, release);
        Task<ShellRenameResult>? renaming = null;
        try
        {
            Assert.True(entered.Wait(5000));
            renaming = ops.RenameReportingAsync(Path.Combine(target, "a.txt"), "b.txt");
            var seen = new List<bool>();
            for (var i = 0; i < 50; i++)
            {
                seen.Add(ops.InFlight(Core.Startup.FileOpKind.Rename));
                Thread.Sleep(2);
            }
            Assert.All(seen, Assert.True);
            Assert.False(renaming.IsCompleted);
        }
        finally
        {
            release.Set();
            await deleting;
            if (renaming is not null)
            {
                await renaming;
            }
        }
    }

    /// <summary>帳簿で待っている名前の変更は、門を閉じると取り消しで終わり、「始まる前に取り消した」に 1 回だけ数わる (Review Focus 4)。</summary>
    [Fact]
    public async Task Gate_close_counts_a_waiting_rename_as_cancelled_once()
    {
        var target = Path.Combine(_root, "古い資料");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "a.txt");
        File.WriteAllBytes(file, new byte[1]);
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var deleting = StopDeleteIn(ops, target, entered, release);
        try
        {
            Assert.True(entered.Wait(5000));
            var waited = 0;
            var renaming = ops.RenameReportingAsync(file, "b.txt", onWaiting: () => Interlocked.Increment(ref waited));
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref waited) > 0, 5000)); // 帳簿で待っている

            ops.Gate.Close();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => renaming);
            var counts = ops.Counts();
            Assert.Equal(1, counts.Single(c => c.Kind == Core.Startup.FileOpKind.Rename).Cancelled);
            Assert.Equal(0, counts.Single(c => c.Kind == Core.Startup.FileOpKind.Rename).Running);
            Assert.False(ops.InFlight(Core.Startup.FileOpKind.Rename));
            Assert.NotNull(AttributesOrNullIfAbsent(file));
        }
        finally
        {
            release.Set();
            await deleting;
        }
    }

    /// <summary>確認用ハーネスの差し替えを通る道も、帳簿で待つ (関わりの在る Entry が外れるまで、差し替えは呼ばれない)。</summary>
    [Fact]
    public async Task Harness_overrides_go_through_the_gate()
    {
        var target = Path.Combine(_root, "古い資料");
        Directory.CreateDirectory(target);
        var called = 0;
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker)
        {
            CreateOverrideForHarness = (parent, name, _) =>
            {
                Interlocked.Increment(ref called);
                return new ShellOpResult(ShellOpOutcome.Done, Path.Combine(parent, name));
            },
        };
        var earlier = ops.Gate.Enter(Core.Startup.FileOpKind.Delete, new[] { FileOpTouch.Of(target) });
        try
        {
            var creating = ops.CreateAsync(target, "下書き", folder: true);

            await Task.Delay(300);
            Assert.Equal(0, Volatile.Read(ref called));
            Assert.False(creating.IsCompleted);
            earlier.Dispose();
            Assert.Same(creating, await Task.WhenAny(creating, Task.Delay(5000)));
            Assert.Equal(1, Volatile.Read(ref called));
        }
        finally
        {
            earlier.Dispose();
        }
    }

    /// <summary>「元に戻す」と自前の移動の口 (RunUndoAsync・RunMoveAsync) は、帳簿で待たない (外側で 1 回だけ載せる。設計書 5.5・5.6)。</summary>
    [Fact]
    public async Task Move_and_undo_runners_do_not_enter_the_gate()
    {
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);
        // Parent が空 = 「分からない」= どの操作とも関わりが在る
        using var unknown = ops.Gate.Enter(Core.Startup.FileOpKind.Delete, new[] { new FileOpTouch(string.Empty, "x", false) });

        var undoing = ops.RunUndoAsync<object>("試し", OperationFlags.NoConfirmMkDir, _ => null);
        var moving = ops.RunMoveAsync<object>("試し", OperationFlags.NoConfirmMkDir, _ => null);

        Assert.Same(undoing, await Task.WhenAny(undoing, Task.Delay(2000)));
        Assert.Same(moving, await Task.WhenAny(moving, Task.Delay(2000)));
    }

    /// <summary>
    /// R08 の試用のログの問い: 別のスレッドの新規作成・名前の変更が並んで走っても、走っている完全削除は「中止」と記録されない
    /// (<c>AnyOperationsAborted</c> が立たない)。並んだことは、削除が終わる前に終わった操作の数で確かめる。
    /// </summary>
    [Fact]
    public async Task Parallel_create_and_rename_do_not_mark_a_running_delete_as_aborted()
    {
        var target = Path.Combine(_root, "古い資料");
        for (var d = 0; d < 20; d++)
        {
            var sub = Path.Combine(target, "束_" + d.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(sub);
            for (var f = 0; f < 300; f++)
            {
                File.WriteAllBytes(Path.Combine(sub, "f" + f.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + ".txt"), Array.Empty<byte>());
            }
        }
        var other = Path.Combine(_root, "別");
        Directory.CreateDirectory(other);
        for (var i = 0; i < 30; i++)
        {
            File.WriteAllBytes(Path.Combine(other, "資料_" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + ".txt"), Array.Empty<byte>());
        }
        var ops = new ShellFileOps(IntPtr.Zero, _log, _worker);

        var deleting = ops.DeleteAsync(new[] { target }, permanent: true);
        var finishedBeforeDelete = 0;
        for (var i = 0; i < 30 && !deleting.IsCompleted; i++)
        {
            await ops.CreateAsync(other, "新しいフォルダー", folder: true);
            if (!deleting.IsCompleted)
            {
                finishedBeforeDelete++;
            }
            var n = i.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
            await ops.RenameReportingAsync(Path.Combine(other, "資料_" + n + ".txt"), "名簿_" + n + ".txt");
            if (!deleting.IsCompleted)
            {
                finishedBeforeDelete++;
            }
        }

        Assert.Equal(ShellFailure.None, await deleting);
        Assert.Null(AttributesOrNullIfAbsent(target));
        Assert.True(finishedBeforeDelete > 0, "並んで終わった操作が無い (削除が速すぎる)");
        var lines = Directory.GetFiles(_logDir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
        Assert.DoesNotContain(lines, l => l.Contains("delete は中止されました", StringComparison.Ordinal));
        Console.WriteLine($"並んで終わった操作: {finishedBeforeDelete}");
    }
}
