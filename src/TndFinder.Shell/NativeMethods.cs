using System.Runtime.InteropServices;

namespace TndFinder.Shell;

/// <summary>
/// 直接呼ぶ Win32 API。SetLastError と構造体の形を自分で握るため、Vanara ではなく DllImport で宣言する
/// (Win32 コードを <see cref="Marshal.GetLastPInvokeError"/> で確実に拾う)。
/// </summary>
internal static class NativeMethods
{
    internal const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
    internal const uint FILE_ATTRIBUTE_NORMAL = 0x80;

    internal const int ERROR_FILE_NOT_FOUND = 2;
    internal const int ERROR_PATH_NOT_FOUND = 3;
    internal const int ERROR_NO_MORE_FILES = 18;
    internal const int ERROR_SEM_TIMEOUT = 121;
    internal const int ERROR_INVALID_NAME = 123;
    internal const int ERROR_DIRECTORY = 267;

    internal const int FindExInfoBasic = 1;
    internal const int FindExSearchNameMatch = 0;
    internal const int FIND_FIRST_EX_LARGE_FETCH = 2;

    internal const uint SHGFI_ICON = 0x000000100;
    internal const uint SHGFI_TYPENAME = 0x000000400;
    internal const uint SHGFI_SMALLICON = 0x000000001;
    internal const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    internal const uint SHGFI_PIDL = 0x000000008;
    internal const uint SHGFI_LINKOVERLAY = 0x000008000;

    internal const uint DRIVE_FIXED = 3;
    internal const uint DRIVE_RAMDISK = 6;

    [StructLayout(LayoutKind.Sequential)]
    internal struct FILETIME
    {
        public uint Low;
        public uint High;

        public readonly long ToInt64() => ((long)High << 32) | Low;
    }

    /// <summary><c>GetFileAttributesExW</c> の <c>GetFileExInfoStandard</c> の結果。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WIN32_FILE_ATTRIBUTE_DATA
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesExW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileAttributesEx(string lpFileName, int fInfoLevelId, out WIN32_FILE_ATTRIBUTE_DATA lpFileInformation);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SHFILEINFOW
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    internal sealed class SafeFindHandle : SafeHandle
    {
        public SafeFindHandle()
            : base(IntPtr.Zero, ownsHandle: true)
        {
        }

        public override bool IsInvalid => handle == IntPtr.Zero || handle == new IntPtr(-1);

        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFileAttributesW")]
    internal static extern uint GetFileAttributes(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindFirstFileExW")]
    internal static extern SafeFindHandle FindFirstFileEx(
        string lpFileName,
        int fInfoLevelId,
        out WIN32_FIND_DATAW lpFindFileData,
        int fSearchOp,
        IntPtr lpSearchFilter,
        int dwAdditionalFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "FindNextFileW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindNextFile(SafeFindHandle hFindFile, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FindClose(IntPtr hFindFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetDriveTypeW")]
    internal static extern uint GetDriveType(string lpRootPathName);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    internal static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFOW psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    internal static extern IntPtr SHGetFileInfo(IntPtr pidl, uint dwFileAttributes, ref SHFILEINFOW psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll")]
    internal static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>ファイルのアイコンを引く (番号が負ならリソース ID)。戻り値は引けた数。引いた HICON は DestroyIcon で返す。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    // ---- 右クリックメニュー (ShellContextMenuHost) ----

    internal const uint MF_STRING = 0x00000000;
    internal const uint MF_GRAYED = 0x00000001;
    internal const uint MF_SEPARATOR = 0x00000800;
    internal const uint MF_CHECKED = 0x00000008;
    internal const uint MF_POPUP = 0x00000010;
    internal const uint MF_BYCOMMAND = 0x00000000;

    internal const uint TPM_RIGHTBUTTON = 0x0002;
    internal const uint TPM_RETURNCMD = 0x0100;

    internal const int VK_SHIFT = 0x10;
    internal const int VK_CONTROL = 0x11;

    internal const uint WM_DRAWITEM = 0x002B;
    internal const uint WM_MEASUREITEM = 0x002C;
    internal const uint WM_INITMENUPOPUP = 0x0117;
    internal const uint WM_MENUCHAR = 0x0120;

    internal const uint CMIC_MASK_UNICODE = 0x00004000;
    internal const uint CMIC_MASK_ASYNCOK = 0x00100000;
    internal const uint CMIC_MASK_SHIFT_DOWN = 0x10000000;
    internal const uint CMIC_MASK_PTINVOKE = 0x20000000;
    internal const uint CMIC_MASK_CONTROL_DOWN = 0x40000000;
    internal const int SW_SHOWNORMAL = 1;

    /// <summary>
    /// <c>CMINVOKECOMMANDINFOEX</c>。Vanara の同名構造体は <c>lpVerbW</c> が文字列で MAKEINTRESOURCE を入れられないため、
    /// ID で実行するときに <c>lpVerb</c> と <c>lpVerbW</c> の両方へ同じ ID を入れられるよう、ポインターのまま宣言する
    /// (拡張には <c>CMIC_MASK_UNICODE</c> のとき <c>lpVerbW</c> だけを見るものがある)。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CMINVOKECOMMANDINFOEX
    {
        public uint cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr lpTitle;
        public IntPtr lpVerbW;
        public IntPtr lpParametersW;
        public IntPtr lpDirectoryW;
        public IntPtr lpTitleW;
        public int ptInvokeX;
        public int ptInvokeY;
    }

    internal delegate IntPtr SubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "AppendMenuW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CheckMenuRadioItem(IntPtr hMenu, uint first, uint last, uint check, uint flags);

    /// <summary>前の状態 (MF_CHECKED / MF_UNCHECKED)、項目が無ければ 0xFFFFFFFF。</summary>
    [DllImport("user32.dll")]
    internal static extern uint CheckMenuItem(IntPtr hMenu, uint id, uint flags);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int StrCmpLogicalW(string psz1, string psz2);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    internal static extern short GetKeyState(int nVirtKey);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass, UIntPtr dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc pfnSubclass, UIntPtr uIdSubclass);

    [DllImport("comctl32.dll")]
    internal static extern IntPtr DefSubclassProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    internal static bool IsKeyDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    // ---- クリップボード (ShellContextMenuHost の verb 実行) ----

    internal const uint CF_HDROP = 15;

    /// <summary>このスレッドで OLE を使う (OleSetClipboard / OleGetClipboard の前提)。成功は S_OK / S_FALSE。</summary>
    [DllImport("ole32.dll")]
    internal static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    internal static extern void OleUninitialize();

    /// <summary>このスレッドが OleSetClipboard で置いたデータを、遅延の分も含めて今すぐクリップボードへ書き出し、データオブジェクトを手放す。</summary>
    [DllImport("ole32.dll")]
    internal static extern int OleFlushClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("kernel32.dll")]
    internal static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "RegisterClipboardFormatW")]
    internal static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseClipboard();

    /// <summary>開いたクリップボードを空にする (切り取りの貼り付けのあとの片付け。設計書 8.2。単体テストでは通さない)。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EmptyClipboard();

    /// <summary>クリップボードを開いている間だけ有効なハンドル (遅延レンダリングなら持ち主へ WM_RENDERFORMAT を送って待つ)。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr GetClipboardData(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern UIntPtr GlobalSize(IntPtr hMem);

    /// <summary><paramref name="iFile"/> = 0xFFFFFFFF で件数、<paramref name="lpszFile"/> = null で長さ (終端を除く)。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    internal static extern uint DragQueryFile(IntPtr hDrop, uint iFile, [Out] char[]? lpszFile, uint cch);

    // ---- 開いて読む (UndoStat) ----

    internal const uint FILE_READ_ATTRIBUTES = 0x0080;
    internal const uint FILE_SHARE_READ = 0x1;
    internal const uint FILE_SHARE_WRITE = 0x2;
    internal const uint FILE_SHARE_DELETE = 0x4;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    internal const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    internal const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;

    /// <summary><c>GetFileInformationByHandleEx</c> の情報の種類 (<c>FILE_INFO_BY_HANDLE_CLASS</c>)。</summary>
    internal const int FileBasicInfo = 0;
    internal const int FileStandardInfo = 1;
    internal const int FileIdInfo = 18;

    /// <summary><c>GetFinalPathNameByHandleW</c> の指定: 正規化した名前、ドライブ文字のパス (どちらも 0)。</summary>
    internal const uint FILE_NAME_NORMALIZED = 0x0;

    /// <summary><c>FILE_BASIC_INFO</c> (40 バイト)。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FILE_BASIC_INFO
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    /// <summary><c>FILE_STANDARD_INFO</c> (24 バイト)。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FILE_STANDARD_INFO
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    /// <summary><c>FILE_ID_INFO</c> (24 バイト)。<c>FILE_ID_128</c> はリトル エンディアンの 16 バイトとして、下位 8 と上位 8 に分けて読む。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FILE_ID_INFO
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    /// <summary><c>BY_HANDLE_FILE_INFORMATION</c>。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BY_HANDLE_FILE_INFORMATION
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    internal static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int fileInformationClass, out FILE_BASIC_INFO info, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int fileInformationClass, out FILE_STANDARD_INFO info, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int fileInformationClass, out FILE_ID_INFO info, uint dwBufferSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION info);

    // ---- 作ったフォルダーを、空のときだけ消す (ShellUndo.RemoveIfEmptyAndSame。設計書 7.2) ----

    internal const uint DELETE = 0x00010000;
    internal const int FileStreamInfo = 7;
    internal const int FileDispositionInfo = 4;
    internal const int ERROR_HANDLE_EOF = 38;
    internal const int ERROR_DIR_NOT_EMPTY = 145;
    internal const int ERROR_MORE_DATA = 234;

    /// <summary><c>FILE_STREAM_INFO</c> の名前の位置 (次の項目へのずれ 4、名前の長さ 4、大きさ 8、割り当て 8 のあと)。</summary>
    internal const int StreamNameOffset = 24;

    /// <summary><c>FileStreamInfo</c> など、可変長の答えを受ける形 (<paramref name="buffer"/> は呼ぶ側が確保する)。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int fileInformationClass, IntPtr buffer, uint dwBufferSize);

    /// <summary><c>FileDispositionInfo</c> (<c>FILE_DISPOSITION_INFO</c> は BOOLEAN 1 バイト)。</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, int fileInformationClass, ref byte info, uint dwBufferSize);

    /// <summary>戻り値は書いた文字数 (終端を除く)。足りなければ要る文字数 (終端を含む)。失敗は 0。</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    internal static extern uint GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, [Out] char[] lpszFilePath, uint cchFilePath, uint dwFlags);

    /// <summary>SHGetFileInfo で種類名を引く。失敗したら空文字。ネットワーク先を触らないよう属性指定のみで呼ぶ。</summary>
    internal static string TypeNameByAttributes(string fakeName, uint attributes)
    {
        var info = new SHFILEINFOW();
        var ok = SHGetFileInfo(fakeName, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFOW>(), SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES);
        return ok != IntPtr.Zero ? info.szTypeName ?? "" : "";
    }
}
