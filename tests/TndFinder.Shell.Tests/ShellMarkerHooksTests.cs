using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using static Vanara.PInvoke.Ole32;
using DragDropEffects = System.Windows.DragDropEffects;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 「元に戻す」(0.3.0) Task 11: シェルへ渡す直前の知らせ (<see cref="ShellContextMenuHost.CommandInvoking"/>)、「新規作成 ▸ フォルダー」の横取り
/// (<see cref="ShellContextMenuHost.NewFolderRequested"/>)、ドラッグの終わり方 (<see cref="ShellDragSource.OutcomeOf"/>)。
/// メニューは作らない・出さない: 選ばれた項目の振り分けを <see cref="ShellContextMenuHost.ChooseShellItemForHarness"/> で通し、シェルの実行は数えるだけ。
/// </summary>
public sealed class ShellMarkerHooksTests : IDisposable
{
    private const int DragDropSDrop = 0x00040100;
    private const int DragDropSCancel = 0x00040101;

    private readonly string _root = Directory.CreateTempSubdirectory("tndfinder-hooks-").FullName;
    private readonly AppLog _log;

    public ShellMarkerHooksTests()
    {
        _log = new AppLog(Path.Combine(_root, "logs"), new SystemClock());
    }

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void CommandInvoking_False_DoesNotInvokeTheShell_NorCommandInvoked()
    {
        var host = new ShellContextMenuHost(_log);
        var asked = new List<string?>();
        var invoked = new List<string?>();
        host.CommandInvoking = verb =>
        {
            asked.Add(verb);
            return false;
        };
        host.CommandInvoked = invoked.Add;
        var shellRuns = 0;

        host.ChooseShellItemForHarness("paste", () => shellRuns++);

        Assert.Equal(new[] { "paste" }, asked);
        Assert.Equal(0, shellRuns);
        Assert.Empty(invoked);
    }

    [Fact]
    public void CommandInvoking_True_IsAskedBeforeTheShellRuns()
    {
        var host = new ShellContextMenuHost(_log);
        var order = new List<string>();
        host.CommandInvoking = verb =>
        {
            order.Add("invoking " + (verb ?? "(なし)"));
            return true;
        };
        host.CommandInvoked = verb => order.Add("invoked " + (verb ?? "(なし)"));

        host.ChooseShellItemForHarness(null, () => order.Add("shell"));

        Assert.Equal(new[] { "invoking (なし)", "shell", "invoked (なし)" }, order);
    }

    [Fact]
    public void NewFolder_WithRequested_GoesToTheApp_WithoutAskingOrRunningTheShell()
    {
        var host = new ShellContextMenuHost(_log);
        var asked = 0;
        var requested = 0;
        host.CommandInvoking = _ =>
        {
            asked++;
            return true;
        };
        host.NewFolderRequested = () => requested++;
        var shellRuns = 0;

        host.ChooseShellItemForHarness(ShellContextMenuHost.NewFolderVerb, () => shellRuns++);

        Assert.Equal(1, requested);
        Assert.Equal(0, asked);
        Assert.Equal(0, shellRuns);
    }

    /// <summary>見張り寄り: 横取りの口が無ければ、ほかの項目と同じにシェルが実行する (知らせも出す)。</summary>
    [Fact]
    public void NewFolder_WithoutRequested_IsAShellItem()
    {
        var host = new ShellContextMenuHost(_log);
        var asked = new List<string?>();
        host.CommandInvoking = verb =>
        {
            asked.Add(verb);
            return true;
        };
        var shellRuns = 0;

        host.ChooseShellItemForHarness(ShellContextMenuHost.NewFolderVerb, () => shellRuns++);

        Assert.Equal(new[] { ShellContextMenuHost.NewFolderVerb }, asked);
        Assert.Equal(1, shellRuns);
    }

    /// <summary>見張り: 名前の変更・削除は今までどおり自前へ回し、シェルへ渡す直前の知らせは出さない (回した先が記録を入れる)。</summary>
    [Fact]
    public void RenameAndDelete_StillGoToTheApp_WithoutAsking()
    {
        var host = new ShellContextMenuHost(_log);
        var asked = 0;
        var renames = 0;
        var deletes = 0;
        host.CommandInvoking = _ =>
        {
            asked++;
            return true;
        };
        host.RenameRequested = () => renames++;
        host.DeleteRequested = _ => deletes++;
        var shellRuns = 0;

        host.ChooseShellItemForHarness("rename", () => shellRuns++);
        host.ChooseShellItemForHarness("delete", () => shellRuns++);

        Assert.Equal((1, 1, 0, 0), (renames, deletes, asked, shellRuns));
    }

    [Fact]
    public void OutcomeOf_Drop_IsDropped_WithTheEffect()
    {
        Assert.Equal(new DragOutcome(DragDropEffects.Move, Dropped: true, Unknown: false),
            ShellDragSource.OutcomeOf(DragDropSDrop, DROPEFFECT.DROPEFFECT_MOVE));
    }

    /// <summary>同じドライブの中の移動では、落とされても効果が NONE のことがある。それでも「落とされた」。</summary>
    [Fact]
    public void OutcomeOf_DropWithNoEffect_IsStillDropped()
    {
        Assert.Equal(new DragOutcome(DragDropEffects.None, Dropped: true, Unknown: false),
            ShellDragSource.OutcomeOf(DragDropSDrop, DROPEFFECT.DROPEFFECT_NONE));
    }

    [Fact]
    public void OutcomeOf_Cancel_IsNeitherDroppedNorUnknown()
    {
        Assert.Equal(new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: false),
            ShellDragSource.OutcomeOf(DragDropSCancel, DROPEFFECT.DROPEFFECT_COPY));
    }

    [Theory]
    [InlineData(unchecked((int)0x80004005))] // E_FAIL
    [InlineData(unchecked((int)0x8007000E))] // E_OUTOFMEMORY
    [InlineData(0)] // S_OK (OLE の約束に無い戻り値)
    public void OutcomeOf_Other_IsUnknown(int hr)
    {
        Assert.Equal(new DragOutcome(DragDropEffects.None, Dropped: false, Unknown: true),
            ShellDragSource.OutcomeOf(hr, DROPEFFECT.DROPEFFECT_COPY));
    }
}
