using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using ComIDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TndFinder.Shell;

/// <summary>
/// ドロップされたデータオブジェクトからファイルシステムのパスを取り出す (お気に入りバーへのドロップ用)。
/// <c>CF_HDROP</c> を先に、無ければ <c>CFSTR_SHELLIDLIST</c> (Shell IDList Array) を読む。
/// ファイルシステムのパスを持たない項目 (コントロール パネルなど) は飛ばす。パスの中身 (フォルダーか・在るか) には触れない
/// (データオブジェクトを読むだけ。OLE の Drop の中で UI スレッドから呼ばれる)。
/// </summary>
internal static class ShellDropData
{
    private const short CF_HDROP = 15;
    private const string CFSTR_SHELLIDLIST = "Shell IDList Array";
    private const int MaxPath = 32768;

    /// <summary>CIDA の項目数の上限。これを超える cidl は壊れた (または悪意のある) データとして読まない。</summary>
    private const long MaxCidaItems = 65535;

    private static readonly short CfShellIdList = unchecked((short)RegisterClipboardFormat(CFSTR_SHELLIDLIST));

    /// <summary>パスを取り出せる形式 (HDROP か Shell IDList) を持っているか。</summary>
    public static bool HasPaths(ComIDataObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Has(data, CF_HDROP) || Has(data, CfShellIdList);
    }

    /// <summary>パス (ドラッグ元の並び)。読めなければ空。</summary>
    public static IReadOnlyList<string> ReadPaths(ComIDataObject data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Has(data, CF_HDROP))
        {
            var paths = ReadHDrop(data);
            if (paths.Count > 0)
            {
                return paths;
            }
        }
        return Has(data, CfShellIdList) ? ReadShellIdList(data) : Array.Empty<string>();
    }

    private static readonly short CfDragWindow = unchecked((short)RegisterClipboardFormat("DragWindow"));

    /// <summary>
    /// ドラッグの絵の窓 (形式 <c>DragWindow</c>: HWND を DWORD で持つ。0.8.1 の試用の V03)。無い・読めなければ <see cref="IntPtr.Zero"/>。
    /// ドロップ先の知らせの文が変わったら、この窓へ DDWM_UPDATEWINDOW を送るまで、絵は描き直されない (Microsoft の文書「Shell Clipboard Formats」の DragWindow)。
    /// </summary>
    internal static IntPtr ReadDragWindow(ComIDataObject data)
    {
        var fe = Format(CfDragWindow);
        STGMEDIUM medium;
        try
        {
            data.GetData(ref fe, out medium);
        }
        catch (COMException)
        {
            return IntPtr.Zero;
        }
        try
        {
            if (medium.tymed != TYMED.TYMED_HGLOBAL || medium.unionmember == IntPtr.Zero || (long)GlobalSize(medium.unionmember) < 4)
            {
                return IntPtr.Zero;
            }
            var p = GlobalLock(medium.unionmember);
            if (p == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            try
            {
                return (nint)(uint)Marshal.ReadInt32(p);
            }
            finally
            {
                GlobalUnlock(medium.unionmember);
            }
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    internal static IReadOnlyList<string> ReadHDrop(ComIDataObject data) =>
        WithHGlobal(data, CF_HDROP, hglobal =>
        {
            var count = DragQueryFile(hglobal, uint.MaxValue, null, 0);
            var list = new List<string>((int)count);
            var sb = new StringBuilder(MaxPath);
            for (uint i = 0; i < count; i++)
            {
                sb.Clear();
                if (DragQueryFile(hglobal, i, sb, (uint)sb.Capacity) > 0)
                {
                    list.Add(sb.ToString());
                }
            }
            return list;
        });

    /// <summary>
    /// CIDA: <c>UINT cidl; UINT aoffset[cidl + 1]</c>。aoffset[0] が親の PIDL、aoffset[1..] が親からの相対の PIDL。
    /// 親と子をつないだ絶対の PIDL から <c>SHGetPathFromIDListEx</c> でパスを引く。
    /// </summary>
    internal static IReadOnlyList<string> ReadShellIdList(ComIDataObject data) =>
        WithHGlobal(data, CfShellIdList, hglobal =>
        {
            var list = new List<string>();
            var size = (long)GlobalSize(hglobal);
            var p = GlobalLock(hglobal);
            if (p == IntPtr.Zero)
            {
                return list;
            }
            try
            {
                if (size < 8)
                {
                    return list;
                }
                // cidl はドラッグ元が書いた値。uint のまま足すと 0xFFFFFFFE で 0 に回り込み、範囲外を読む (AV でプロセスごと落ちる)。
                // 先に long へ広げ、上限で切ってから表の大きさを GlobalSize と比べる。
                var cidl = (long)(uint)Marshal.ReadInt32(p);
                if (cidl == 0 || cidl > MaxCidaItems || 4L * (cidl + 2) > size)
                {
                    return list;
                }
                var parentOffset = (long)(uint)Marshal.ReadInt32(p, 4);
                if (!IsPidlInside(p, parentOffset, size))
                {
                    return list;
                }
                var parent = p + (nint)parentOffset;
                var sb = new StringBuilder(MaxPath);
                for (long i = 1; i <= cidl; i++)
                {
                    var slot = 4L * (i + 1);
                    if (slot + 4 > size)
                    {
                        break;
                    }
                    var offset = (long)(uint)Marshal.ReadInt32(p + (nint)slot);
                    if (!IsPidlInside(p, offset, size))
                    {
                        continue;
                    }
                    var full = ILCombine(parent, p + (nint)offset);
                    if (full == IntPtr.Zero)
                    {
                        continue;
                    }
                    try
                    {
                        sb.Clear();
                        if (SHGetPathFromIDListEx(full, sb, (uint)sb.Capacity, 0) && sb.Length > 0)
                        {
                            list.Add(sb.ToString());
                        }
                    }
                    finally
                    {
                        ILFree(full);
                    }
                }
                return list;
            }
            finally
            {
                GlobalUnlock(hglobal);
            }
        });

    /// <summary>
    /// <paramref name="offset"/> から始まる PIDL (<c>USHORT cb</c> + 本体 の並び、cb = 0 で終端) が、
    /// 終端まで含めて <paramref name="size"/> の内側に収まっているか。収まらない・終端が無い・cb が 1 の PIDL は壊れている。
    /// </summary>
    private static bool IsPidlInside(IntPtr p, long offset, long size)
    {
        var pos = offset;
        while (true)
        {
            if (pos < 0 || pos + 2 > size)
            {
                return false;
            }
            var cb = (ushort)Marshal.ReadInt16(p + (nint)pos);
            if (cb == 0)
            {
                return true;
            }
            if (cb < 2)
            {
                return false;
            }
            pos += cb;
        }
    }

    private static bool Has(ComIDataObject data, short format)
    {
        var fe = Format(format);
        try
        {
            return data.QueryGetData(ref fe) == 0;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static FORMATETC Format(short format) => new()
    {
        cfFormat = format,
        dwAspect = DVASPECT.DVASPECT_CONTENT,
        lindex = -1,
        ptd = IntPtr.Zero,
        tymed = TYMED.TYMED_HGLOBAL,
    };

    private static IReadOnlyList<string> WithHGlobal(ComIDataObject data, short format, Func<IntPtr, List<string>> read)
    {
        var fe = Format(format);
        STGMEDIUM medium;
        try
        {
            data.GetData(ref fe, out medium);
        }
        catch (COMException)
        {
            return Array.Empty<string>();
        }
        try
        {
            return medium.tymed == TYMED.TYMED_HGLOBAL && medium.unionmember != IntPtr.Zero
                ? read(medium.unionmember)
                : Array.Empty<string>();
        }
        finally
        {
            ReleaseStgMedium(ref medium);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClipboardFormatW")]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    private static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder? lpszFile, uint cch);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr pidl, StringBuilder pszPath, uint cchPath, int uOpts);

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    [DllImport("ole32.dll")]
    private static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);
}
