using System.Runtime.InteropServices;

namespace WinGovernor.Diagnostics;

internal static class MacMemoryReader
{
    private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";
    private const int HostVmInfo64 = 4;
    private static readonly Lazy<uint> HostPort = new(MachHostSelf);

    internal static MacMemoryStatus Read()
    {
        nuint physicalSize = sizeof(ulong);
        ulong? physicalBytes = ReadPhysicalMemory("hw.memsize", out ulong physical, ref physicalSize, 0, 0) == 0 &&
            physicalSize == sizeof(ulong) && physical > 0 ? physical : null;

        var expectedSwapSize = (nuint)Marshal.SizeOf<SwapUsage>();
        nuint swapSize = expectedSwapSize;
        ulong? swapUsedBytes = ReadSwapUsage("vm.swapusage", out var swap, ref swapSize, 0, 0) == 0 &&
            swapSize == expectedSwapSize && swap.UsedBytes <= swap.TotalBytes ? swap.UsedBytes : null;

        ulong? compressedBytes = ReadCompressedMemory();
        string status = (physicalBytes, swapUsedBytes, compressedBytes) switch
        {
            (not null, not null, not null) => "ok",
            (null, null, null) => "unavailable",
            _ => "partial"
        };

        return new(status, DateTimeOffset.UtcNow, physicalBytes, swapUsedBytes, compressedBytes);
    }

    private static ulong? ReadCompressedMemory()
    {
        uint host = HostPort.Value;
        // Mach uses 32-bit words for the in/out count of the VM statistics buffer.
        uint count = (uint)Marshal.SizeOf<VmStatistics64>() / sizeof(int);
        uint minimumCount = (uint)(Marshal.OffsetOf<VmStatistics64>(nameof(VmStatistics64.CompressorPageCount))
            .ToInt32() + sizeof(uint)) / sizeof(int);
        if (host == 0 || HostStatistics64(host, HostVmInfo64, out var statistics, ref count) != 0 ||
            count < minimumCount)
            return null;

        return (ulong)statistics.CompressorPageCount * (uint)Environment.SystemPageSize;
    }

    // Layouts from Darwin's sys/sysctl.h and mach/vm_statistics.h.
    [StructLayout(LayoutKind.Sequential)]
    private struct SwapUsage
    {
        public ulong TotalBytes;
        public ulong AvailableBytes;
        public ulong UsedBytes;
        public uint PageSize;
        public int Encrypted;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VmStatistics64
    {
        public uint FreeCount;
        public uint ActiveCount;
        public uint InactiveCount;
        public uint WireCount;
        public ulong ZeroFillCount;
        public ulong Reactivations;
        public ulong PageIns;
        public ulong PageOuts;
        public ulong Faults;
        public ulong CopyOnWriteFaults;
        public ulong Lookups;
        public ulong Hits;
        public ulong Purges;
        public uint PurgeableCount;
        public uint SpeculativeCount;
        public ulong Decompressions;
        public ulong Compressions;
        public ulong SwapIns;
        public ulong SwapOuts;
        public uint CompressorPageCount;
        public uint ThrottledCount;
        public uint ExternalPageCount;
        public uint InternalPageCount;
        public ulong UncompressedPagesInCompressor;
        public ulong SwappedCount;
    }

    [DllImport(SystemLibrary, EntryPoint = "sysctlbyname")]
    private static extern int ReadPhysicalMemory(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out ulong value, ref nuint size, nint newValue, nuint newSize);

    [DllImport(SystemLibrary, EntryPoint = "sysctlbyname")]
    private static extern int ReadSwapUsage(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, out SwapUsage value, ref nuint size, nint newValue, nuint newSize);

    [DllImport(SystemLibrary, EntryPoint = "mach_host_self")]
    private static extern uint MachHostSelf();

    [DllImport(SystemLibrary, EntryPoint = "host_statistics64")]
    private static extern int HostStatistics64(uint host, int flavor, out VmStatistics64 statistics, ref uint count);
}

internal sealed record MacMemoryStatus(string Status, DateTimeOffset SampledAtUtc,
    ulong? TotalPhysicalBytes, ulong? SwapUsedBytes, ulong? CompressedBytes);
