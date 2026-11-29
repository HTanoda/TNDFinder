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
