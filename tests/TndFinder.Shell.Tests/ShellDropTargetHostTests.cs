using TndFinder.Core.Logging;
using TndFinder.Core.Time;
using Vanara.PInvoke;
using static Vanara.PInvoke.Ole32;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 「元に戻す」(0.3.0) Task 11 のレビューの直し 1: ドロップの印の知らせ (<see cref="ShellDropTargetHost.Dropping"/>) が、シェルのドロップ先へ Drop を渡す前に来ること。
/// 窓を登録しない形 (テストだけのコンストラクター) で作り、<see cref="IDropTarget"/> の呼び出しをテストが直接行う。シェルのドロップ先は
/// <see cref="ShellDropTargetHost.TargetOverrideForTest"/> の作り物 (呼ばれた順を控えるだけ)。本物の <c>RegisterDragDrop</c>・OLE のドラッグ・
/// シェルのドロップ先・クリップボードは使わない。データの入れ物は WPF の <c>DataObject</c> (このプロセスの中だけの物)。
/// </summary>
public sealed class ShellDropTargetHostTests : IDisposable
{
    private const string Folder = @"K:\共有\案件A";

    private readonly string _root = Directory.CreateTempSubdirectory("tndfinder-drop-").FullName;
    private readonly AppLog _log;

    public ShellDropTargetHostTests()
    {
        _log = new AppLog(Path.Combine(_root, "logs"), new SystemClock());
    }

    public void Dispose()
    {
        _log.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private ComIDataObject Data()
    {
        var file = Path.Combine(_root, "報告書.txt");
        File.WriteAllBytes(file, Array.Empty<byte>());
        return (ComIDataObject)new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { file });
    }

    [Fact]
    public void Drop_OnAFolder_CallsDropping_BeforeTheShellTargetsDrop()
    {
        var order = new List<string>();
        var host = new ShellDropTargetHost(_ => Folder, _log, isLinkSink: null)
        {
            TargetOverrideForTest = folder => new RecordingTarget(order, folder),
            Dropping = folder => order.Add("dropping " + folder),
        };
        host.DroppedOnFolder += folder => order.Add("dropped " + folder);
        var effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE;

        var hr = ((IDropTarget)host).Drop(Data(), default, new POINT(10, 10), ref effect);

        Assert.Equal(HRESULT.S_OK, hr);
        Assert.Equal(new[]
        {
            "enter " + Folder,
            "dropping " + Folder,
            "drop " + Folder,
            "dropped " + Folder,
        }, order);
    }

    /// <summary>リンクの受け口 (お気に入りバー) へのドロップは、シェルへ渡さない (ファイルを変えない) ので、印の知らせを出さない。</summary>
    [Fact]
    public void Drop_OnTheLinkSink_DoesNotCallDropping_NorTheShellTarget()
    {
        var order = new List<string>();
        var linked = new List<IReadOnlyList<string>>();
        var host = new ShellDropTargetHost(_ => Folder, _log, isLinkSink: _ => true)
        {
            TargetOverrideForTest = folder => new RecordingTarget(order, folder),
            Dropping = folder => order.Add("dropping " + folder),
        };
        host.FolderDropped += linked.Add;
        var effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_LINK;

        var hr = ((IDropTarget)host).Drop(Data(), default, new POINT(10, 10), ref effect);

        Assert.Equal(HRESULT.S_OK, hr);
        Assert.Equal(DROPEFFECT.DROPEFFECT_LINK, effect);
        Assert.Single(linked);
        Assert.Empty(order);
    }

    /// <summary>見張り: ドロップ先を作れなかったフォルダーでは、シェルへ渡さないので、知らせも出さない。</summary>
    [Fact]
    public void Drop_WhenTheTargetCannotBeMade_DoesNotCallDropping()
    {
        var order = new List<string>();
        var host = new ShellDropTargetHost(_ => Folder, _log, isLinkSink: null)
        {
            TargetOverrideForTest = _ => null,
            Dropping = folder => order.Add("dropping " + folder),
        };
        var effect = DROPEFFECT.DROPEFFECT_COPY;

        _ = ((IDropTarget)host).Drop(Data(), default, new POINT(10, 10), ref effect);

        Assert.Equal(DROPEFFECT.DROPEFFECT_NONE, effect);
        Assert.Empty(order);
    }

    /// <summary>受け取り側が投げても、ドロップは続ける (シェルのドロップ先へ渡す)。</summary>
    [Fact]
    public void Drop_DroppingThrows_StillDrops()
    {
        var order = new List<string>();
        var host = new ShellDropTargetHost(_ => Folder, _log, isLinkSink: null)
        {
            TargetOverrideForTest = folder => new RecordingTarget(order, folder),
            Dropping = _ => throw new InvalidOperationException("テストが作った失敗"),
        };
        var effect = DROPEFFECT.DROPEFFECT_COPY;

        _ = ((IDropTarget)host).Drop(Data(), default, new POINT(10, 10), ref effect);

        Assert.Contains("drop " + Folder, order);
    }

    /// <summary>シェルのドロップ先の作り物: 呼ばれた順を控え、Drop にはコピーを返す (何も動かさない)。</summary>
    /// <summary>
    /// 0.8.1 の試用の V03: ポインターの下のフォルダーが替わったら (リンクの受け口へ入ったときも)、新しいドロップ先が知らせの文を書いたあとに、
    /// ドラッグの絵の窓 (データの DragWindow) へ描き直しの合図を送る (送るまで絵は描き直されない。Microsoft の文書の DragWindow)。
    /// 同じフォルダーの上では送らない。表示役には、今までどおり DragOver を渡す。
    /// </summary>
    [Fact]
    public void Moving_to_another_folder_asks_the_drag_window_to_redraw()
    {
        var order = new List<string>();
        var folder = @"K:\共有\案件A";
        var overLink = false;
        var host = new ShellDropTargetHost(_ => folder, _log, isLinkSink: _ => overLink)
        {
            TargetOverrideForTest = f => new RecordingTarget(order, f),
            HelperForTest = new RecordingHelper(order),
            UpdateDragWindowForTest = w => order.Add($"redraw 0x{w:X}"),
        };
        var target = (IDropTarget)host;
        var effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE;
        target.DragEnter(DataWithDragWindow(0x1234), default, new POINT(10, 10), ref effect);
        effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE;
        target.DragOver(default, new POINT(11, 10), ref effect);
        folder = @"K:\共有\案件B";
        effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE;
        target.DragOver(default, new POINT(10, 40), ref effect);
        overLink = true;
        effect = DROPEFFECT.DROPEFFECT_COPY | DROPEFFECT.DROPEFFECT_MOVE | DROPEFFECT.DROPEFFECT_LINK;
        target.DragOver(default, new POINT(10, 90), ref effect);
        target.DragLeave();

        Assert.Equal(new[]
        {
            @"enter K:\共有\案件A", "helper enter",
            @"over K:\共有\案件A", "helper over",
            @"leave K:\共有\案件A", @"enter K:\共有\案件B", "helper over", "redraw 0x1234",
            @"leave K:\共有\案件B", "helper over", "redraw 0x1234",
            "helper leave",
        }, order);
    }

    /// <summary>DragWindow の形式 (HWND を DWORD で持つ) を読む。無いときは 0。</summary>
    [Fact]
    public void ReadDragWindow_reads_the_dword_or_zero()
    {
        Assert.Equal((IntPtr)0x1234, ShellDropData.ReadDragWindow(DataWithDragWindow(0x1234)));
        Assert.Equal(IntPtr.Zero, ShellDropData.ReadDragWindow(Data()));
    }

    private ComIDataObject DataWithDragWindow(int hwnd)
    {
        var data = (System.Windows.DataObject)Data();
        data.SetData("DragWindow", new MemoryStream(BitConverter.GetBytes(hwnd)));
        return data;
    }

    private sealed class RecordingHelper(List<string> order) : Vanara.PInvoke.Shell32.IDropTargetHelper
    {
        public void DragEnter(HWND hwndTarget, ComIDataObject pDataObject, in POINT ppt, DROPEFFECT dwEffect) => order.Add("helper enter");

        public void DragLeave() => order.Add("helper leave");

        public void DragOver(in POINT ppt, DROPEFFECT dwEffect) => order.Add("helper over");

        public void Drop(ComIDataObject pDataObject, in POINT ppt, DROPEFFECT dwEffect) => order.Add("helper drop");

        public void Show(bool fShow)
        {
        }
    }

    private sealed class RecordingTarget(List<string> order, string folder) : IDropTarget
    {
        public HRESULT DragEnter(ComIDataObject pDataObj, MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
        {
            order.Add("enter " + folder);
            return HRESULT.S_OK;
        }

        public HRESULT DragOver(MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
        {
            order.Add("over " + folder);
            return HRESULT.S_OK;
        }

        public HRESULT DragLeave()
        {
            order.Add("leave " + folder);
            return HRESULT.S_OK;
        }

        public HRESULT Drop(ComIDataObject pDataObj, MouseButtonState grfKeyState, POINT pt, ref DROPEFFECT pdwEffect)
        {
            order.Add("drop " + folder);
            pdwEffect = DROPEFFECT.DROPEFFECT_COPY;
            return HRESULT.S_OK;
        }
    }
}
