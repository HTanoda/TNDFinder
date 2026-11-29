using System.Runtime.InteropServices;

namespace TndFinder.Shell;

/// <summary>
/// 物理メモリの使用率 (feedback-3 H09 M3)。Windows の <c>GlobalMemoryStatusEx</c> の <c>dwMemoryLoad</c> (0〜100 %) を、その場で問い合わせる
/// (GC の値のように直近の GC の時点やヒープの上限に引きずられない)。どのスレッドから呼んでもよい。
/// </summary>
public static class SystemMemory
{
    /// <summary>物理メモリの使用率 (%)。取れなければ null。</summary>
    public static int? LoadPercent()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.MemoryLoad > 100)
        {
            return null;
        }
        return (int)status.MemoryLoad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
