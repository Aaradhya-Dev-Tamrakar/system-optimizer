using System;
using System.Runtime.InteropServices;
using WinGovernor.Models;

namespace WinGovernor.Native
{
    internal static class MemoryStatusReader
    {
        internal static MemoryMetrics Read()
        {
            var metrics = new MemoryMetrics { StandbyBytes = StandbyMemoryCounters.ReadBytes() };

            var memStatus = new MEMORYSTATUSEX();
            memStatus.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));

            if (GlobalMemoryStatusEx(ref memStatus))
            {
                metrics.TotalPhysicalBytes = memStatus.ullTotalPhys;
                metrics.AvailableBytes = memStatus.ullAvailPhys;
            }

            var perfInfo = new PERFORMANCE_INFORMATION();
            perfInfo.cb = (uint)Marshal.SizeOf(typeof(PERFORMANCE_INFORMATION));

            if (GetPerformanceInfo(out perfInfo, perfInfo.cb))
            {
                ulong pageSize = (ulong)perfInfo.PageSize;
                metrics.CommitTotalBytes = (ulong)perfInfo.CommitTotal * pageSize;
                metrics.CommitLimitBytes = (ulong)perfInfo.CommitLimit * pageSize;
                metrics.PagedPoolBytes = (ulong)perfInfo.KernelPaged * pageSize;
                metrics.NonPagedPoolBytes = (ulong)perfInfo.KernelNonpaged * pageSize;
                metrics.ProcessCount = perfInfo.ProcessCount;
                metrics.ThreadCount = perfInfo.ThreadCount;
                metrics.HandleCount = perfInfo.HandleCount;
            }

            return metrics;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PERFORMANCE_INFORMATION
        {
            public uint cb;
            public UIntPtr CommitTotal;
            public UIntPtr CommitLimit;
            public UIntPtr CommitPeak;
            public UIntPtr PhysicalTotal;
            public UIntPtr PhysicalAvailable;
            public UIntPtr SystemCache;
            public UIntPtr KernelTotal;
            public UIntPtr KernelPaged;
            public UIntPtr KernelNonpaged;
            public UIntPtr PageSize;
            public uint HandleCount;
            public uint ProcessCount;
            public uint ThreadCount;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool GetPerformanceInfo(out PERFORMANCE_INFORMATION pPerformanceInformation, uint cb);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    }
}
