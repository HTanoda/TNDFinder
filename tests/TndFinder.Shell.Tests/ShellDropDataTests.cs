using System.Runtime.InteropServices;
using TndFinder.Shell;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TndFinder.Shell.Tests;

public class ShellDropDataTests
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    [Fact]
    public void ReadPaths_FileDrop_ReturnsPathsInOrder()
    {
        var paths = new[] { Windows, Path.Combine(Windows, "System32") };
        var data = (ComIDataObject)new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, paths);

        Assert.True(ShellDropData.HasPaths(data));
        Assert.Equal(paths, ShellDropData.ReadPaths(data));
    }

    [Fact]
    public void ReadPaths_NoFileFormats_EmptyAndHasPathsFalse()
    {
        var data = (ComIDataObject)new System.Windows.DataObject(System.Windows.DataFormats.UnicodeText, @"C:\Windows");

        Assert.False(ShellDropData.HasPaths(data));
        Assert.Empty(ShellDropData.ReadPaths(data));
    }

    [Fact]
    public void ReadShellIdList_ShellDataObject_ReturnsFileSystemPaths()
    {
        // シェルが作るデータオブジェクト (エクスプローラーからのドラッグと同じ CFSTR_SHELLIDLIST を持つ)
        var children = new[] { "System32", "explorer.exe" };
        var data = CreateShellDataObject(Windows, children);
        try
        {
            Assert.True(ShellDropData.HasPaths(data));
            var expected = children.Select(c => Path.Combine(Windows, c)).ToArray();
            Assert.Equal(expected, ShellDropData.ReadShellIdList(data), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, ShellDropData.ReadPaths(data), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Marshal.ReleaseComObject(data);
        }
    }

    [Fact]
    public void ReadShellIdList_HugeCidl_EmptyWithoutReadingPastBuffer()
    {
        // cidl = 0xFFFFFFFF: uint のまま 4 * (cidl + 2) を計算すると 4 に回り込み、ヘッダーの検査を通ってしまう
        var parent = AbsolutePidlBytes(Windows);
        var block = new byte[8 + parent.Length];
        BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(block, 0);
        BitConverter.GetBytes(8u).CopyTo(block, 4);
        parent.CopyTo(block, 8);

        Assert.Empty(ShellDropData.ReadShellIdList(new CidaDataObject(block)));
    }

    [Fact]
    public void ReadShellIdList_ChildOffsetBeyondBuffer_SkipsOnlyThatChild()
    {
        var parent = AbsolutePidlBytes(Windows);
        var child = ChildPidlBytes(Path.Combine(Windows, "System32"));
        // cidl = 2: 1 つ目は正しい子、2 つ目は GlobalSize の外を指す
        var header = 4 * (2 + 2);
        var block = new byte[header + parent.Length + child.Length];
        BitConverter.GetBytes(2u).CopyTo(block, 0);
        BitConverter.GetBytes((uint)header).CopyTo(block, 4);
        BitConverter.GetBytes((uint)(header + parent.Length)).CopyTo(block, 8);
        BitConverter.GetBytes(0x7FFFFFF0u).CopyTo(block, 12);
        parent.CopyTo(block, header);
        child.CopyTo(block, header + parent.Length);

        Assert.Equal(new[] { Path.Combine(Windows, "System32") }, ShellDropData.ReadShellIdList(new CidaDataObject(block)),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadShellIdList_ChildCbChainRunsPastBuffer_SkipsThatChild()
    {
        var parent = AbsolutePidlBytes(Windows);
        var child = ChildPidlBytes(Path.Combine(Windows, "System32"));
        // cidl = 2: 1 つ目は正しい子、2 つ目は cb が 0x7FF0 で終端が GlobalSize の外 (本体の長さが無制限)
        var header = 4 * (2 + 2);
        var bad = new byte[] { 0xF0, 0x7F, 0x00, 0x00 };
        var block = new byte[header + parent.Length + child.Length + bad.Length];
        BitConverter.GetBytes(2u).CopyTo(block, 0);
        BitConverter.GetBytes((uint)header).CopyTo(block, 4);
        BitConverter.GetBytes((uint)(header + parent.Length)).CopyTo(block, 8);
        BitConverter.GetBytes((uint)(header + parent.Length + child.Length)).CopyTo(block, 12);
        parent.CopyTo(block, header);
        child.CopyTo(block, header + parent.Length);
        bad.CopyTo(block, header + parent.Length + child.Length);

        Assert.Equal(new[] { Path.Combine(Windows, "System32") }, ShellDropData.ReadShellIdList(new CidaDataObject(block)),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadShellIdList_ChildWithoutTerminatorAtBufferEnd_SkipsThatChild()
    {
        var parent = AbsolutePidlBytes(Windows);
        var child = ChildPidlBytes(Path.Combine(Windows, "System32"));
        // 2 つ目の子は 1 つ目と同じ項目だが終端 (cb = 0) が無く、GlobalSize の終わりで切れている。
        // 終端は GlobalSize の外 (確保の切り上げ分、GMEM_ZEROINIT で 0) にしか無いので、境界を見ないと 2 件目として読めてしまう。
        var unterminated = child[..^2];
        var header = 4 * (2 + 2);
        var length = header + parent.Length + child.Length + unterminated.Length;
        // 確保が 16 の倍数 (x64 のヒープ単位) に切り上がって GlobalSize の外に 0 の余りが 2 バイト出るよう、長さをずらす
        var pad = (16 - (length + 2) % 16) % 16;
        var block = new byte[length + pad];
        BitConverter.GetBytes(2u).CopyTo(block, 0);
        BitConverter.GetBytes((uint)(header + pad)).CopyTo(block, 4);
        BitConverter.GetBytes((uint)(header + pad + parent.Length)).CopyTo(block, 8);
        BitConverter.GetBytes((uint)(header + pad + parent.Length + child.Length)).CopyTo(block, 12);
        parent.CopyTo(block, header + pad);
        child.CopyTo(block, header + pad + parent.Length);
        unterminated.CopyTo(block, header + pad + parent.Length + child.Length);

        Assert.Equal(new[] { Path.Combine(Windows, "System32") }, ShellDropData.ReadShellIdList(new CidaDataObject(block)),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadShellIdList_ParentOffsetBeyondBuffer_Empty()
    {
        var child = ChildPidlBytes(Path.Combine(Windows, "System32"));
        var header = 4 * (1 + 2);
        var block = new byte[header + child.Length];
        BitConverter.GetBytes(1u).CopyTo(block, 0);
        BitConverter.GetBytes(0xFFFFFF00u).CopyTo(block, 4);
        BitConverter.GetBytes((uint)header).CopyTo(block, 8);
        child.CopyTo(block, header);

        Assert.Empty(ShellDropData.ReadShellIdList(new CidaDataObject(block)));
    }

    /// <summary>絶対の PIDL (終端の cb = 0 を含む) のバイト列。</summary>
    private static byte[] AbsolutePidlBytes(string path)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _));
        try
        {
            return PidlBytes(pidl);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>親フォルダーからの相対 (最後の 1 項目) の PIDL のバイト列。</summary>
    private static byte[] ChildPidlBytes(string path)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _));
        try
        {
            return PidlBytes(ILFindLastID(pidl));
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static byte[] PidlBytes(IntPtr pidl)
    {
        var bytes = new byte[ILGetSize(pidl)];
        Marshal.Copy(pidl, bytes, 0, bytes.Length);
        return bytes;
    }

    /// <summary>
    /// 手で組んだ CIDA を CFSTR_SHELLIDLIST として返すだけのデータオブジェクト。
    /// GetData のたびに新しい HGLOBAL を作って渡す (受け手の ReleaseStgMedium が GlobalFree する。作れなかった分は finally で解放)。
    /// </summary>
    private sealed class CidaDataObject(byte[] block) : ComIDataObject
    {
        private static readonly short CfShellIdList = unchecked((short)RegisterClipboardFormat("Shell IDList Array"));

        public int QueryGetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format) =>
            format.cfFormat == CfShellIdList ? 0 : DV_E_FORMATETC;

        public void GetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, out System.Runtime.InteropServices.ComTypes.STGMEDIUM medium)
        {
            if (format.cfFormat != CfShellIdList)
            {
                Marshal.ThrowExceptionForHR(DV_E_FORMATETC);
            }
            var hglobal = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, (UIntPtr)block.Length);
            var handedOver = false;
            try
            {
                var p = GlobalLock(hglobal);
                Marshal.Copy(block, 0, p, block.Length);
                GlobalUnlock(hglobal);
                medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM
                {
                    tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL,
                    unionmember = hglobal,
                };
                handedOver = true;
            }
            finally
            {
                if (!handedOver)
                {
                    GlobalFree(hglobal);
                }
            }
        }

        public void GetDataHere(ref System.Runtime.InteropServices.ComTypes.FORMATETC format, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium) =>
            throw new NotSupportedException();

        public int GetCanonicalFormatEtc(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, out System.Runtime.InteropServices.ComTypes.FORMATETC formatOut) =>
            throw new NotSupportedException();

        public void SetData(ref System.Runtime.InteropServices.ComTypes.FORMATETC formatIn, ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium, bool release) =>
            throw new NotSupportedException();

        public System.Runtime.InteropServices.ComTypes.IEnumFORMATETC EnumFormatEtc(System.Runtime.InteropServices.ComTypes.DATADIR direction) =>
            throw new NotSupportedException();

        public int DAdvise(ref System.Runtime.InteropServices.ComTypes.FORMATETC pFormatetc, System.Runtime.InteropServices.ComTypes.ADVF advf,
            System.Runtime.InteropServices.ComTypes.IAdviseSink adviseSink, out int connection) =>
            throw new NotSupportedException();

        public void DUnadvise(int connection) => throw new NotSupportedException();

        public int EnumDAdvise(out System.Runtime.InteropServices.ComTypes.IEnumSTATDATA? enumAdvise) =>
            throw new NotSupportedException();
    }

    private const int DV_E_FORMATETC = unchecked((int)0x80040064);
    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint GMEM_ZEROINIT = 0x0040;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("shell32.dll")]
    private static extern uint ILGetSize(IntPtr pidl);

    private static ComIDataObject CreateShellDataObject(string folder, string[] children)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, IntPtr.Zero, out var parent, 0, out _));
        var childPidls = new IntPtr[children.Length];
        try
        {
            for (var i = 0; i < children.Length; i++)
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(Path.Combine(folder, children[i]), IntPtr.Zero, out childPidls[i], 0, out _));
            }
            var relative = childPidls.Select(ILFindLastID).ToArray();
            var iid = typeof(ComIDataObject).GUID;
            Marshal.ThrowExceptionForHR(SHCreateDataObject(parent, (uint)relative.Length, relative, IntPtr.Zero, ref iid, out var obj));
            return (ComIDataObject)obj;
        }
        finally
        {
            foreach (var p in childPidls)
            {
                if (p != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(p);
                }
            }
            Marshal.FreeCoTaskMem(parent);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern int SHCreateDataObject(IntPtr pidlFolder, uint cidl, IntPtr[] apidl, IntPtr pdtInner, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out object ppv);
}
