using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    public class RamOptimizerService : IDisposable
    {
        private Timer? _watchdogTimer;
        private bool _disposed;
        private bool? _autoCleanEnabled;
        public bool AutoCleanEnabled
        {
            get
            {
                if (!_autoCleanEnabled.HasValue)
                {
                    try
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinGovernor");
                        var val = key?.GetValue("AutoCleanEnabled");
                        _autoCleanEnabled = val is int i ? (i != 0) : true;
                    }
                    catch
                    {
                        _autoCleanEnabled = true;
                    }
                }
                return _autoCleanEnabled.Value;
            }
            set
            {
                _autoCleanEnabled = value;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinGovernor");
                    key?.SetValue("AutoCleanEnabled", value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                }
                catch { }
            }
        }
        // All triggers are shares of total RAM so they behave the same on 8 GB and 32 GB machines.
        public double AutoCleanThresholdPercent { get; set; } = 85.0;    // in-use RAM
        public double AutoCleanStandbyPercent { get; set; } = 20.0;      // standby cache (~3.2 GB on 16 GB)
        public double AutoCleanLowFreePercent { get; set; } = 5.0;       // free RAM nearly gone...
        public double AutoCleanMinStandbyPercent { get; set; } = 5.0;    // ...and enough cache to be worth purging

        /// <summary>
        /// Standby counts as available, so in-use can stay under its threshold while free RAM hits zero;
        /// the low-free trigger covers that, gated on standby so a RAM-full machine doesn't purge every tick for nothing.
        /// </summary>
        public bool ShouldAutoClean(MemoryMetrics m) =>
            m.InUsePercent >= AutoCleanThresholdPercent ||
            (m.StandbyPercent is double standby &&
                (standby >= AutoCleanStandbyPercent ||
                    (m.FreePercent is double free && free < AutoCleanLowFreePercent && standby >= AutoCleanMinStandbyPercent)));

        public string DescribeAutoCleanTriggers(double totalGB) =>
            $"When enabled, WinGovernor purges the standby cache whenever In-Use RAM exceeds {AutoCleanThresholdPercent:F0}%, " +
            $"Standby cache exceeds {AutoCleanStandbyPercent:F0}% of RAM ({totalGB * AutoCleanStandbyPercent / 100:F1} GB), " +
            $"or Free RAM drops below {AutoCleanLowFreePercent:F0}% ({totalGB * AutoCleanLowFreePercent / 100:F1} GB) while cache can still be freed, " +
            "preventing hitching and stutter in demanding workloads.";

        public event Action<long>? OnAutoCleanPerformed;

        public RamOptimizerService()
        {
            // Acquire required NT privileges at startup
            NativeMethods.SetIncreasePrivilege(NativeMethods.SE_PROFILE_SINGLE_PROCESS_NAME);
            NativeMethods.SetIncreasePrivilege(NativeMethods.SE_INCREASE_QUOTA_NAME);

            // Watchdog ticks every 15 seconds
            _watchdogTimer = new Timer(WatchdogTick, null, 15000, 15000);
        }

        private void WatchdogTick(object? state)
        {
            if (_disposed || !AutoCleanEnabled) return;

            // Pause timer to prevent reentrancy during long purges
            _watchdogTimer?.Change(Timeout.Infinite, Timeout.Infinite);

            try
            {
                var metrics = GetMemoryMetrics();
                bool needClean = ShouldAutoClean(metrics);

                if (needClean)
                {
                    long freed = DeepCleanRam();
                    if (freed > 0)
                    {
                        OnAutoCleanPerformed?.Invoke(freed);
                    }
                }
            }
            catch
            {
                // Silent fail in background watchdog
            }
            finally
            {
                // Resume 15-second tick if not disposed
                try
                {
                    if (!_disposed)
                    {
                        _watchdogTimer?.Change(15000, 15000);
                    }
                }
                catch { }
            }
        }

        public MemoryMetrics GetMemoryMetrics()
        {
            var metrics = new MemoryMetrics { StandbyBytes = StandbyMemoryCounters.ReadBytes() };

            var memStatus = new NativeMethods.MEMORYSTATUSEX();
            memStatus.dwLength = (uint)Marshal.SizeOf(typeof(NativeMethods.MEMORYSTATUSEX));

            if (NativeMethods.GlobalMemoryStatusEx(ref memStatus))
            {
                metrics.TotalPhysicalBytes = memStatus.ullTotalPhys;
                metrics.AvailableBytes = memStatus.ullAvailPhys;
            }

            var perfInfo = new NativeMethods.PERFORMANCE_INFORMATION();
            perfInfo.cb = (uint)Marshal.SizeOf(typeof(NativeMethods.PERFORMANCE_INFORMATION));

            if (NativeMethods.GetPerformanceInfo(out perfInfo, perfInfo.cb))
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

        public bool PurgeStandbyList()
        {
            try
            {
                NativeMethods.SetIncreasePrivilege(NativeMethods.SE_PROFILE_SINGLE_PROCESS_NAME);
                int cmd = (int)NativeMethods.SYSTEM_MEMORY_LIST_COMMAND.MemoryPurgeStandbyList;
                uint result = NativeMethods.NtSetSystemInformation(
                    NativeMethods.SystemMemoryListInformation,
                    ref cmd,
                    sizeof(int));

                int lowCmd = (int)NativeMethods.SYSTEM_MEMORY_LIST_COMMAND.MemoryPurgeLowPriorityStandbyList;
                NativeMethods.NtSetSystemInformation(
                    NativeMethods.SystemMemoryListInformation,
                    ref lowCmd,
                    sizeof(int));

                return result == 0;
            }
            catch
            {
                return false;
            }
        }

        public bool PurgeSystemWorkingSet()
        {
            try
            {
                NativeMethods.SetIncreasePrivilege(NativeMethods.SE_INCREASE_QUOTA_NAME);
                int cmd = (int)NativeMethods.SYSTEM_MEMORY_LIST_COMMAND.MemoryEmptyWorkingSets;
                uint result = NativeMethods.NtSetSystemInformation(
                    NativeMethods.SystemMemoryListInformation,
                    ref cmd,
                    sizeof(int));
                return result == 0;
            }
            catch
            {
                return false;
            }
        }

        public int OptimizeWorkingSets()
        {
            int currentPid = Environment.ProcessId;
            int trimmedCount = 0;

            Process[] processes = Process.GetProcesses();
            Parallel.ForEach(processes, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8) }, proc =>
            {
                try
                {
                    if (proc.Id <= 4 || proc.Id == currentPid) return;
                    if (SystemProcessAllowlist.IsProtected(proc.ProcessName)) return;

                    IntPtr hProc = NativeMethods.OpenProcess(
                        NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_QUERY_INFORMATION, 
                        false, 
                        proc.Id);

                    if (hProc != IntPtr.Zero)
                    {
                        try
                        {
                            NativeMethods.EmptyWorkingSet(hProc);
                            NativeMethods.SetProcessWorkingSetSize(hProc, (IntPtr)(-1), (IntPtr)(-1));
                            Interlocked.Increment(ref trimmedCount);
                        }
                        finally
                        {
                            NativeMethods.CloseHandle(hProc);
                        }
                    }
                }
                catch
                {
                    // Ignore inaccessible processes
                }
                finally
                {
                    proc.Dispose();
                }
            });

            return trimmedCount;
        }

        public Task<long> DeepCleanRamAsync()
        {
            return Task.Run(() => DeepCleanRam());
        }

        public long DeepCleanRam()
        {
            var before = GetMemoryMetrics();
            ulong beforeAvail = before.AvailableBytes;

            // 1. Trim process working sets
            OptimizeWorkingSets();

            // 2. Purge Standby List (ISLC / RAMMap technique)
            PurgeStandbyList();

            // 3. Purge system working sets
            PurgeSystemWorkingSet();

            var after = GetMemoryMetrics();
            ulong afterAvail = after.AvailableBytes;

            if (afterAvail > beforeAvail)
            {
                return (long)(afterAvail - beforeAvail);
            }

            if (before.StandbyBytes is ulong beforeStandby && after.StandbyBytes is ulong afterStandby &&
                beforeStandby > afterStandby)
            {
                return (long)(beforeStandby - afterStandby);
            }

            return 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _watchdogTimer?.Dispose();
            }
            catch { }
            _watchdogTimer = null;
        }
    }
}
