using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TndFinder.Shell.Tests;

/// <summary>
/// テストのジャンクションを作る (FSCTL_SET_REPARSE_POINT。cmd の mklink は使わない。管理者の権利は要らない)。
/// 作った側は、先をたどらずに、ジャンクションそれ自体を先に消す (<c>Directory.Delete(link, recursive: false)</c>)。
/// </summary>
internal static class TestJunction
{
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint GenericWrite = 0x40000000;

    /// <summary><paramref name="link"/> を空のフォルダーとして作り、<paramref name="target"/> を指すジャンクションにする。作れなければ false と理由。</summary>
    public static bool TryMake(string link, string target, out string why)
    {
        Directory.CreateDirectory(link);
        var substitute = @"\??\" + Path.GetFullPath(target);
        var print = Path.GetFullPath(target);
        var subBytes = Encoding.Unicode.GetBytes(substitute);
        var printBytes = Encoding.Unicode.GetBytes(print);
        // MountPointReparseBuffer: 4 つの ushort + 名前 2 つ (それぞれ終端 2 バイト)
        var pathBufferLength = subBytes.Length + 2 + printBytes.Length + 2;
        var dataLength = 8 + pathBufferLength;
        var buffer = new byte[8 + dataLength];
        BitConverter.GetBytes(IoReparseTagMountPoint).CopyTo(buffer, 0);
        BitConverter.GetBytes((ushort)dataLength).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);
        BitConverter.GetBytes((ushort)subBytes.Length).CopyTo(buffer, 10);
        BitConverter.GetBytes((ushort)(subBytes.Length + 2)).CopyTo(buffer, 12);
        BitConverter.GetBytes((ushort)printBytes.Length).CopyTo(buffer, 14);
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        using var handle = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            why = "開けない (" + Marshal.GetLastPInvokeError() + ")";
            return false;
        }
        if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
        {
            why = "FSCTL_SET_REPARSE_POINT が失敗 (" + Marshal.GetLastPInvokeError() + ")";
            return false;
        }
        why = "";
        return true;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);
}
