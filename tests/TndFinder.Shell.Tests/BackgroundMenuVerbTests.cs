using System.Runtime.InteropServices;
using Vanara.PInvoke;
using Vanara.Windows.Shell;
using Xunit.Abstractions;
using static Vanara.PInvoke.Shell32;

namespace TndFinder.Shell.Tests;

/// <summary>
/// 「元に戻す」(0.3.0) Task 11 の Step 2 (設計書 5.3): 何もない所のメニューの「新規作成 ▸ フォルダー」の verb が <c>NewFolder</c> で届くか。
/// メニューは今ある作り方 (<c>CreateViewObject(IID_IContextMenu)</c> → <c>QueryContextMenu</c>) で作るだけで、画面には出さない
/// (<c>TrackPopupMenuEx</c> も <c>InvokeCommand</c> も呼ばない)。サブメニューの中身は、表示の時と同じく <c>WM_INITMENUPOPUP</c> を
/// <c>IContextMenu3.HandleMenuMsg2</c> へ渡して作らせ、項目ごとに <c>GetCommandString(GCS_VERBW)</c> で verb を読む。
/// 対象は <c>%TEMP%</c> の下にこのテストが作った空のフォルダー。
/// </summary>
public sealed class BackgroundMenuVerbTests : IDisposable
{
    private const uint FirstShellId = 1000;
    private const uint LastShellId = 0x7FFF;
    private const uint WmInitMenuPopup = 0x0117;

    private readonly string _root = Directory.CreateTempSubdirectory("tndfinder-bgmenu-").FullName;
    private readonly ITestOutputHelper _output;

    public BackgroundMenuVerbTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSubMenu(IntPtr hMenu, int pos);

    [DllImport("user32.dll")]
    private static extern uint GetMenuItemID(IntPtr hMenu, int pos);

    /// <summary>
    /// 設計書 5.3 の前提: verb は <c>NewFolder</c> (Windows の <c>CMDSTR_NEWFOLDER</c>)。TND Finder の横取りは、この名前を大文字小文字を区別せずに見る。
    /// </summary>
    [Fact]
    public void BackgroundMenu_NewSubmenu_HasNewFolderVerb()
    {
        var verbs = OnSta(() => ReadVerbs(_root));
        _output.WriteLine("verbs: " + string.Join(" | ", verbs));

        Assert.Contains(verbs, v => string.Equals(v, ShellContextMenuHost.NewFolderVerb, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ReadVerbs(string folderPath)
    {
        var verbs = new List<string>();
        using var folder = new ShellFolder(folderPath);
        var menu = folder.GetViewObject<IContextMenu>(HWND.NULL);
        Assert.NotNull(menu);
        var hmenu = CreatePopupMenu();
        Assert.NotEqual(IntPtr.Zero, hmenu);
        try
        {
            var hr = menu!.QueryContextMenu(new HMENU(hmenu), 0, FirstShellId, LastShellId, CMF.CMF_NORMAL | CMF.CMF_EXPLORE);
            Assert.True(hr.Succeeded, $"QueryContextMenu 0x{(uint)(int)hr:X8}");
            Walk(menu, hmenu, verbs, depth: 0);
            return verbs;
        }
        finally
        {
            DestroyMenu(hmenu);
            Marshal.ReleaseComObject(menu!);
        }
    }

    private static void Walk(IContextMenu menu, IntPtr hmenu, List<string> verbs, int depth)
    {
        var count = GetMenuItemCount(hmenu);
        for (var i = 0; i < count; i++)
        {
            var sub = GetSubMenu(hmenu, i);
            if (sub != IntPtr.Zero)
            {
                if (depth < 3 && menu is IContextMenu3 menu3)
                {
                    // 表示の時と同じく、開く直前の知らせで中身を作らせる (「新規作成」のサブメニューはこれで埋まる)
                    _ = menu3.HandleMenuMsg2(WmInitMenuPopup, sub, (IntPtr)i, out _);
                }
                Walk(menu, sub, verbs, depth + 1);
                continue;
            }

            var id = GetMenuItemID(hmenu, i);
            if (id is < FirstShellId or > LastShellId)
            {
                continue;
            }

            try
            {
                if (menu.GetCommandString(id - FirstShellId, GCS.GCS_VERBW, out var verb).Succeeded && !string.IsNullOrEmpty(verb))
                {
                    verbs.Add(verb);
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
            {
                // verb を返さない項目
            }
        }
    }

    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(60)), "STA のスレッドが時間内に終わりませんでした");
        if (error is not null)
        {
            throw new InvalidOperationException("STA のスレッドで失敗しました", error);
        }
        return result;
    }
}
