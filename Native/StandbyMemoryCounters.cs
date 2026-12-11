using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinGovernor.Native
{
    internal static class StandbyMemoryCounters
    {
        private const uint PdhFormatBytes = 0x00000400 | 0x00001000 | 0x00008000; // LARGE | NOSCALE | NOCAP100
        private const uint PdhValidData = 0;
        private const uint PdhNewData = 1;
        private static readonly string[] CounterPaths =
        {
            @"\Memory\Standby Cache Reserve Bytes",
            @"\Memory\Standby Cache Normal Priority Bytes",
            @"\Memory\Standby Cache Core Bytes"
        };
        private static readonly object Sync = new();
        private static readonly IntPtr[] Counters = new IntPtr[CounterPaths.Length];
        private static QueryHandle? _query;

        internal static ulong? ReadBytes()
        {
            // Dashboard updates and cleanup can both sample memory. Reuse one query and serialize reads.
            lock (Sync)
            {
                _query ??= OpenQuery();
                if (_query is null || PdhCollectQueryData(_query) != 0)
                    return null;

                ulong total = 0;
                foreach (IntPtr counter in Counters)
                {
                    if (PdhGetFormattedCounterValue(counter, PdhFormatBytes, IntPtr.Zero, out var value) != 0 ||
                        (value.Status != PdhValidData && value.Status != PdhNewData) ||
                        value.LargeValue < 0)
                        return null;

                    total += (ulong)value.LargeValue;
                }
                return total;
            }
        }

        private static QueryHandle? OpenQuery()
        {
            if (PdhOpenQueryW(null, UIntPtr.Zero, out var query) != 0)
            {
                query.Dispose();
                return null;
            }

            for (int i = 0; i < CounterPaths.Length; i++)
            {
                if (PdhAddEnglishCounterW(query, CounterPaths[i], UIntPtr.Zero, out Counters[i]) != 0)
                {
                    query.Dispose();
                    return null;
                }
            }
            return query;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CounterValue
        {
            public uint Status;
            public long LargeValue;
        }

        private sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public QueryHandle() : base(ownsHandle: true) { }

            protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhOpenQueryW(string? dataSource, UIntPtr userData, out QueryHandle query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint PdhAddEnglishCounterW(QueryHandle query, string path, UIntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCollectQueryData(QueryHandle query);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
