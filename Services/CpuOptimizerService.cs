using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    public class CpuCleanResult
    {
        public int TamedCount { get; set; }
        public double EstimatedCpuFreed { get; set; }
        public List<string> TamedProcesses { get; set; } = new();

        public string Summary => TamedCount > 0
            ? $"{TamedCount} background {(TamedCount == 1 ? "hog" : "hogs")} tamed to Eco Mode ({string.Join(", ", TamedProcesses.Take(3))}{(TamedProcesses.Count > 3 ? "..." : "")})"
            : "No busy background CPU hogs detected.";
    }

    public class CpuHogItem
    {
        public int Pid { get; set; }
        public string Name { get; set; } = string.Empty;
        public double CpuPercent { get; set; }
        public bool IsForeground { get; set; }
        public string Priority { get; set; } = "Normal";
    }

    public class CpuOptimizerService : IDisposable
    {
        private const int WatchdogIntervalMs = 5000;
        private readonly object _watchdogGate = new();
        private readonly Timer _watchdogTimer;
        private bool _disposed;
        private Dictionary<int, (long CreationTime, long CpuTicks)> _procHistory = new();
        private (ulong IdleTicks, ulong TotalTicks)? _lastWatchdogSystemTimes;
        private ulong _lastSysIdle;
        private ulong _lastSysKernel;
        private ulong _lastSysUser;
        private DateTime _lastSysSample = DateTime.MinValue;

        private bool? _autoTameEnabled;
        public bool AutoTameEnabled
        {
            get
            {
                if (!_autoTameEnabled.HasValue)
                {
                    try
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinGovernor");
                        var val = key?.GetValue("AutoTameEnabled");
                        _autoTameEnabled = val is int i ? (i != 0) : true;
                    }
                    catch
                    {
                        _autoTameEnabled = true;
                    }
                }
                return _autoTameEnabled.Value;
            }
            set
            {
                _autoTameEnabled = value;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinGovernor");
                    key?.SetValue("AutoTameEnabled", value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                }
                catch { }
            }
        }
        public double AutoTameCpuThreshold { get; set; } = 75.0; // Trigger when overall CPU > 75%
        // Or a single background process using about 2.5 threads. 12% alone is only half a thread on a 4-thread CPU.
        public double SingleProcessHogThreshold { get; set; } = Math.Max(12.0, 250.0 / Environment.ProcessorCount);

        public event Action<CpuCleanResult>? OnCpuAutoTamed;
        public event Action<CpuCleanResult>? OnCpuCleanPerformed;

        public CpuOptimizerService()
        {
            // Acquire required NT privileges for quota & process information
            NativeMethods.SetIncreasePrivilege(NativeMethods.SE_PROFILE_SINGLE_PROCESS_NAME);
            NativeMethods.SetIncreasePrivilege(NativeMethods.SE_INCREASE_QUOTA_NAME);

            // Arm a one-shot timer so a slow scan cannot queue an overlapping tick.
            _watchdogTimer = new Timer(WatchdogTick, null, WatchdogIntervalMs, Timeout.Infinite);
        }

        private void WatchdogTick(object? state)
        {
            lock (_watchdogGate)
            {
                if (_disposed) return;
            }

            try
            {
                if (!AutoTameEnabled)
                {
                    _procHistory.Clear();
                    _lastWatchdogSystemTimes = null;
                    return;
                }

                var hogs = SampleWatchdogCpu(out double overallCpu);

                int fgPid = NativeMethods.GetForegroundProcessId();
                int currentPid = Environment.ProcessId;

                // Identify background hogs exceeding thresholds
                var actionableHogs = hogs.Where(h =>
                    h.Pid > 4 &&
                    h.Pid != currentPid &&
                    h.Pid != fgPid &&
                    !SystemProcessAllowlist.IsProtected(h.Name, includeExplorer: true) &&
                    !string.Equals(h.Priority, "Idle", StringComparison.OrdinalIgnoreCase) &&
                    (overallCpu >= AutoTameCpuThreshold || h.CpuPercent >= SingleProcessHogThreshold)
                ).ToList();

                if (actionableHogs.Count > 0)
                {
                    var result = CleanSpecificHogs(actionableHogs, watchdog: true);
                    if (result.TamedCount > 0)
                    {
                        OnCpuAutoTamed?.Invoke(result);
                    }
                }
            }
            catch
            {
                // Silent fail in background watchdog
            }
            finally
            {
                lock (_watchdogGate)
                {
                    if (!_disposed)
                        _watchdogTimer.Change(WatchdogIntervalMs, Timeout.Infinite);
                }
            }
        }

        private List<CpuHogItem> SampleWatchdogCpu(out double overallCpu)
        {
            overallCpu = 0.0;
            var hogs = new List<CpuHogItem>();
            if (!NativeMethods.GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            {
                _procHistory.Clear();
                _lastWatchdogSystemTimes = null;
                return hogs;
            }

            ulong totalTicks = kernelTime.ToUlong() + userTime.ToUlong();
            ulong idleTicks = idleTime.ToUlong();
            ulong totalDelta = 0;
            if (_lastWatchdogSystemTimes is { } previous && totalTicks > previous.TotalTicks &&
                idleTicks >= previous.IdleTicks)
            {
                ulong elapsed = totalTicks - previous.TotalTicks;
                ulong idleDelta = idleTicks - previous.IdleTicks;
                if (idleDelta <= elapsed)
                {
                    totalDelta = elapsed;
                    overallCpu = (double)(totalDelta - idleDelta) / totalDelta * 100.0;
                }
            }

            var processes = Process.GetProcesses();
            var currentHistory = new Dictionary<int, (long CreationTime, long CpuTicks)>(processes.Length);
            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        int pid = process.Id;
                        long creationTime = process.StartTime.ToFileTimeUtc();
                        long cpuTicks = process.TotalProcessorTime.Ticks;
                        currentHistory[pid] = (creationTime, cpuTicks);
                        if (totalDelta > 0 && _procHistory.TryGetValue(pid, out var prior) &&
                            prior.CreationTime == creationTime && cpuTicks > prior.CpuTicks)
                        {
                            double percent = (double)(cpuTicks - prior.CpuTicks) / totalDelta * 100.0;
                            hogs.Add(new CpuHogItem
                            {
                                Pid = pid,
                                Name = process.ProcessName,
                                CpuPercent = Math.Round(Math.Clamp(percent, 0.0, 100.0), 1),
                                Priority = process.PriorityClass.ToString()
                            });
                        }
                    }
                    catch
                    {
                        // A process can exit or deny access while being sampled.
                    }
                }
            }

            // Replacing the snapshot drops exited or inaccessible processes.
            _procHistory = currentHistory;
            _lastWatchdogSystemTimes = (idleTicks, totalTicks);
            return hogs;
        }

        public double GetSystemCpuUsage()
        {
            NativeMethods.FILETIME idleTime, kernelTime, userTime;
            if (!NativeMethods.GetSystemTimes(out idleTime, out kernelTime, out userTime))
                return 0.0;

            ulong currentIdle = idleTime.ToUlong();
            ulong currentKernel = kernelTime.ToUlong();
            ulong currentUser = userTime.ToUlong();

            if (_lastSysSample == DateTime.MinValue)
            {
                _lastSysIdle = currentIdle;
                _lastSysKernel = currentKernel;
                _lastSysUser = currentUser;
                _lastSysSample = DateTime.UtcNow;
                return 0.0;
            }

            ulong kernelDelta = currentKernel > _lastSysKernel ? currentKernel - _lastSysKernel : 0;
            ulong userDelta = currentUser > _lastSysUser ? currentUser - _lastSysUser : 0;
            ulong idleDelta = currentIdle > _lastSysIdle ? currentIdle - _lastSysIdle : 0;

            _lastSysIdle = currentIdle;
            _lastSysKernel = currentKernel;
            _lastSysUser = currentUser;
            _lastSysSample = DateTime.UtcNow;

            ulong totalSys = kernelDelta + userDelta;
            if (totalSys == 0) return 0.0;

            double cpuPercent = (double)(totalSys - idleDelta) / totalSys * 100.0;
            return Math.Clamp(cpuPercent, 0.0, 100.0);
        }

        public List<CpuHogItem> GetTopCpuHogs(int count = 5)
        {
            var hogs = SampleProcessesCpu(150);
            int fgPid = NativeMethods.GetForegroundProcessId();
            int currentPid = Environment.ProcessId;

            return hogs
                .Where(h => h.Pid > 4 && h.Pid != currentPid && !SystemProcessAllowlist.IsProtected(h.Name, includeExplorer: true))
                .Select(h => { h.IsForeground = (h.Pid == fgPid); return h; })
                .OrderByDescending(h => h.CpuPercent)
                .Take(count)
                .ToList();
        }

        public Task<CpuCleanResult> CleanCpuBusyProcessesAsync(double minCpuThreshold = 4.0)
        {
            return Task.Run(() => CleanCpuBusyProcesses(minCpuThreshold));
        }

        public CpuCleanResult CleanCpuBusyProcesses(double minCpuThreshold = 4.0)
        {
            // Sample over a fast 250ms window to accurately catch current CPU spikes
            var hogs = SampleProcessesCpu(250);

            int fgPid = NativeMethods.GetForegroundProcessId();
            int currentPid = Environment.ProcessId;

            var targets = hogs.Where(h =>
                h.Pid > 4 &&
                h.Pid != currentPid &&
                h.Pid != fgPid &&
                !SystemProcessAllowlist.IsProtected(h.Name, includeExplorer: true) &&
                !string.Equals(h.Priority, "Idle", StringComparison.OrdinalIgnoreCase) &&
                h.CpuPercent >= minCpuThreshold
            ).ToList();

            var result = CleanSpecificHogs(targets);
            OnCpuCleanPerformed?.Invoke(result);
            return result;
        }

        private CpuCleanResult CleanSpecificHogs(List<CpuHogItem> hogs, bool watchdog = false)
        {
            var result = new CpuCleanResult();
            double freedCpu = 0.0;

            foreach (var hog in hogs)
            {
                bool tamed;
                if (watchdog)
                {
                    lock (_watchdogGate)
                    {
                        if (_disposed) break;
                        tamed = NativeMethods.TameProcess(hog.Pid, _procHistory[hog.Pid].CreationTime);
                    }
                }
                else
                {
                    tamed = NativeMethods.TameProcess(hog.Pid);
                }
                if (tamed)
                {
                    result.TamedCount++;
                    result.TamedProcesses.Add($"{hog.Name} ({hog.CpuPercent:F0}%)");
                    freedCpu += hog.CpuPercent;
                }
            }

            result.EstimatedCpuFreed = Math.Round(freedCpu, 1);
            return result;
        }

        public bool TameProcess(int pid)
        {
            int currentPid = Environment.ProcessId;
            if (pid <= 4 || pid == currentPid) return false;
            return NativeMethods.TameProcess(pid);
        }

        private List<CpuHogItem> SampleProcessesCpu(int sampleDelayMs)
        {
            NativeMethods.FILETIME idle1, kernel1, user1;
            NativeMethods.GetSystemTimes(out idle1, out kernel1, out user1);
            ulong sys1 = kernel1.ToUlong() + user1.ToUlong();

            var procs1 = Process.GetProcesses();
            var snap1 = new Dictionary<int, (string Name, TimeSpan Cpu, string Priority)>(procs1.Length);

            foreach (var p in procs1)
            {
                try
                {
                    snap1[p.Id] = (p.ProcessName, p.TotalProcessorTime, p.PriorityClass.ToString());
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }

            Thread.Sleep(sampleDelayMs);

            NativeMethods.FILETIME idle2, kernel2, user2;
            NativeMethods.GetSystemTimes(out idle2, out kernel2, out user2);
            ulong sys2 = kernel2.ToUlong() + user2.ToUlong();
            ulong sysDelta = sys2 > sys1 ? sys2 - sys1 : 0;

            var items = new List<CpuHogItem>();
            if (sysDelta == 0) return items;

            var procs2 = Process.GetProcesses();
            foreach (var p in procs2)
            {
                try
                {
                    int pid = p.Id;
                    if (snap1.TryGetValue(pid, out var firstSnap))
                    {
                        TimeSpan cpu2 = p.TotalProcessorTime;
                        double procDelta = (cpu2 - firstSnap.Cpu).TotalMilliseconds * 10000.0; // 100ns units
                        if (procDelta > 0)
                        {
                            double percent = (procDelta / sysDelta) * 100.0;
                            items.Add(new CpuHogItem
                            {
                                Pid = pid,
                                Name = firstSnap.Name,
                                CpuPercent = Math.Round(Math.Clamp(percent, 0.0, 100.0), 1),
                                Priority = firstSnap.Priority
                            });
                        }
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }

            return items;
        }

        public void Dispose()
        {
            lock (_watchdogGate)
            {
                if (_disposed) return;
                _disposed = true;
                _watchdogTimer.Dispose();
            }
        }
    }
}
