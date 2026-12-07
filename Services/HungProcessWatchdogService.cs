using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    public class HungProcessWatchdogService : IDisposable
    {
        private const int MaxCachedRecords = 1000;
        private static readonly string LogDirectory =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor");
        private static readonly string LogFilePath =
            Path.Combine(LogDirectory, "hung_process_log.jsonl");

        private readonly ConcurrentDictionary<int, HungProcessRecord> _activeHangs = new();
        private readonly List<HungProcessRecord> _cachedRecords = new();
        private readonly Timer _watchTimer;
        private readonly object _fileLock = new();
        private bool _disposed;
        private int _scanning;
        private HashSet<int> _seenHungLastScan = new();
        private readonly ConcurrentDictionary<int, byte> _killing = new(); // PIDs mid-kill: scans must not reopen them

        // Auto-kill settings
        private bool? _autoKillEnabled;
        private int? _autoKillTimeoutSeconds;

        /// <summary>
        /// When enabled, hung processes exceeding AutoKillTimeoutSeconds are automatically terminated.
        /// </summary>
        public bool AutoKillEnabled
        {
            get
            {
                if (!_autoKillEnabled.HasValue)
                {
                    try
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinGovernor");
                        var val = key?.GetValue("AutoKillHungEnabled");
                        _autoKillEnabled = val is int i && i != 0;
                    }
                    catch { _autoKillEnabled = false; }
                }
                return _autoKillEnabled.Value;
            }
            set
            {
                _autoKillEnabled = value;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinGovernor");
                    key?.SetValue("AutoKillHungEnabled", value ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
                }
                catch { }
            }
        }

        /// <summary>
        /// Number of seconds a process must remain hung before auto-kill triggers. Default 30.
        /// </summary>
        public int AutoKillTimeoutSeconds
        {
            get
            {
                if (!_autoKillTimeoutSeconds.HasValue)
                {
                    try
                    {
                        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinGovernor");
                        var val = key?.GetValue("AutoKillHungTimeout");
                        _autoKillTimeoutSeconds = val is int i && i >= 5 ? i : 30;
                    }
                    catch { _autoKillTimeoutSeconds = 30; }
                }
                return _autoKillTimeoutSeconds.Value;
            }
            set
            {
                int clamped = Math.Clamp(value, 5, 300);
                _autoKillTimeoutSeconds = clamped;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinGovernor");
                    key?.SetValue("AutoKillHungTimeout", clamped, Microsoft.Win32.RegistryValueKind.DWord);
                }
                catch { }
            }
        }

        /// <summary>
        /// Fired when a new hung process is first detected (not on every tick).
        /// </summary>
        public event Action<HungProcessRecord>? OnHungDetected;

        /// <summary>
        /// Fired when a previously-hung process recovers on its own.
        /// </summary>
        public event Action<HungProcessRecord>? OnHungRecovered;

        /// <summary>
        /// Fired when a hung process is killed (manually or via auto-kill).
        /// </summary>
        public event Action<HungProcessRecord>? OnHungKilled;

        public HungProcessWatchdogService()
        {
            Directory.CreateDirectory(LogDirectory);
            LoadRecordsInitial();
            // Run every 3 seconds
            _watchTimer = new Timer(ScanCallback, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
        }

        private void LoadRecordsInitial()
        {
            lock (_fileLock)
            {
                if (!File.Exists(LogFilePath)) return;
                try
                {
                    var lines = File.ReadAllLines(LogFilePath);
                    var startingIndex = Math.Max(0, lines.Length - MaxCachedRecords);
                    // Each episode is appended at detection and again at its end: keep the last line per episode.
                    var episodes = new Dictionary<(int, DateTime), int>();
                    for (int i = startingIndex; i < lines.Length; i++)
                    {
                        var line = lines[i];
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            var record = JsonSerializer.Deserialize<HungProcessRecord>(line);
                            if (record == null) continue;
                            if (episodes.TryGetValue((record.PID, record.Timestamp), out int idx))
                                _cachedRecords[idx] = record;
                            else
                            {
                                episodes[(record.PID, record.Timestamp)] = _cachedRecords.Count;
                                _cachedRecords.Add(record);
                            }
                        }
                        catch { }
                    }
                    // Episodes still open from a previous run can't be acted on: their PID may now be another process.
                    foreach (var r in _cachedRecords)
                        if (!r.Recovered && !r.KilledByUser) r.Exited = true;
                }
                catch { }
            }
        }

        private void ScanCallback(object? state)
        {
            // System.Threading.Timer callbacks overlap if a scan runs long; skip instead of racing.
            if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
            try
            {
                Scan();
            }
            catch
            {
                // Never let the watchdog crash the app
            }
            finally
            {
                Volatile.Write(ref _scanning, 0);
            }
        }

        /// <summary>
        /// PIDs owning a visible, uncloaked top-level window that Windows reports as hung
        /// (no message pumping for 5s) — the same windows Task Manager flags "Not responding".
        /// </summary>
        private static HashSet<int> GetHungPids()
        {
            var hung = new HashSet<int>();
            int self = Environment.ProcessId;
            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                try
                {
                    // Hidden helper windows and cloaked ones (suspended Store apps) are not user-facing hangs.
                    if (NativeMethods.IsWindowVisible(hWnd)
                        && !(NativeMethods.DwmGetWindowAttribute(hWnd, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                        && NativeMethods.IsHungAppWindow(hWnd))
                    {
                        NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
                        if (pid > 4 && pid != self)
                            hung.Add((int)pid);
                    }
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return hung;
        }

        private static DateTime? TryGetStartTime(int pid)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                return p.StartTime;
            }
            catch { return null; }
        }

        /// <summary>True if the process in the record is still running (same PID and start time).</summary>
        private static bool IsSameProcessAlive(HungProcessRecord record)
        {
            var start = TryGetStartTime(record.PID);
            if (start == null) return false;
            return record.ProcessStartTime == null || record.ProcessStartTime == start;
        }

        private void Scan()
        {
            var hungNow = GetHungPids();
            // A hang must show on two consecutive scans before it's recorded, so brief stalls don't flap.
            var currentlyHungPids = new HashSet<int>(hungNow.Where(pid => _activeHangs.ContainsKey(pid) || _seenHungLastScan.Contains(pid)));
            _seenHungLastScan = hungNow;

            foreach (int pid in currentlyHungPids)
            {
                try
                {
                    if (_killing.ContainsKey(pid)) continue;

                    // Already tracking this hang episode?
                    if (_activeHangs.TryGetValue(pid, out var existing))
                    {
                        existing.HangDurationSeconds = (DateTime.Now - existing.Timestamp).TotalSeconds;
                        continue;
                    }

                    // --- New hang detected! Build the forensic record ---
                    string procName = $"PID {pid}";
                    string filePath = string.Empty;
                    string description = procName;
                    double workingSetMB = 0;
                    double cpuPercent = 0;
                    DateTime? startTime = null;

                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        procName = p.ProcessName;
                        description = procName;
                        try { startTime = p.StartTime; } catch { }

                        try { workingSetMB = p.WorkingSet64 / (1024.0 * 1024.0); } catch { }
                        try
                        {
                            cpuPercent = Math.Round(p.TotalProcessorTime.TotalMilliseconds /
                                (Environment.ProcessorCount * (DateTime.Now - p.StartTime).TotalMilliseconds) * 100.0, 1);
                            if (double.IsNaN(cpuPercent) || double.IsInfinity(cpuPercent)) cpuPercent = 0;
                        }
                        catch { }
                    }
                    catch { }

                    try
                    {
                        string? path = NativeMethods.GetProcessFilePath(pid);
                        if (!string.IsNullOrEmpty(path))
                        {
                            filePath = path;
                            if (File.Exists(path))
                            {
                                var vi = FileVersionInfo.GetVersionInfo(path);
                                description = vi.FileDescription ?? procName;
                            }
                        }
                    }
                    catch { }

                    int parentPid = NativeMethods.GetParentProcessId(pid);
                    string parentProcessName = "(unknown)";
                    if (parentPid > 0)
                    {
                        try
                        {
                            using var parentProc = Process.GetProcessById(parentPid);
                            parentProcessName = parentProc.ProcessName;
                        }
                        catch
                        {
                            parentProcessName = "(exited)";
                        }
                    }

                    var record = new HungProcessRecord
                    {
                        Timestamp = DateTime.Now,
                        ProcessName = procName,
                        PID = pid,
                        FilePath = filePath,
                        Description = string.IsNullOrWhiteSpace(description) ? procName : description,
                        WorkingSetMB = workingSetMB,
                        CpuPercent = cpuPercent,
                        ParentPID = parentPid,
                        ParentProcessName = parentProcessName,
                        ProcessStartTime = startTime,
                        Recovered = false
                    };

                    _activeHangs[pid] = record;
                    AppendRecord(record);
                    OnHungDetected?.Invoke(record);
                }
                catch
                {
                    // Ignore per-process errors
                }
            }

            // --- Check for recoveries: previously hung PIDs that are now responding ---
            foreach (var kvp in _activeHangs.ToArray())
            {
                int pid = kvp.Key;
                if (currentlyHungPids.Contains(pid))
                    continue; // Still hung

                // Process is either responding again or has exited
                if (_activeHangs.TryRemove(pid, out var endedRecord))
                {
                    bool alive = IsSameProcessAlive(endedRecord);
                    endedRecord.Recovered = alive;
                    endedRecord.Exited = !alive;
                    endedRecord.RecoveredAt = DateTime.Now;
                    endedRecord.HangDurationSeconds =
                        (endedRecord.RecoveredAt.Value - endedRecord.Timestamp).TotalSeconds;

                    AppendRecord(endedRecord);
                    if (alive) OnHungRecovered?.Invoke(endedRecord);
                }
            }

            // --- Auto-kill: terminate processes that have been hung longer than the timeout ---
            if (AutoKillEnabled)
            {
                foreach (var kvp in _activeHangs.ToArray())
                {
                    if (!kvp.Value.KillFailed && kvp.Value.HangDurationSeconds >= AutoKillTimeoutSeconds)
                    {
                        KillHungProcess(kvp.Key, isAutoKill: true);
                    }
                }
            }
        }

        /// <summary>
        /// Terminates a hung process the watchdog is currently tracking. Returns true only once the process has exited.
        /// Refuses untracked PIDs, a PID now owned by a different process, processes that have
        /// started responding again, and protected system processes (csrss, dwm, lsass, etc.).
        /// </summary>
        public bool KillHungProcess(int pid, bool isAutoKill = false)
        {
            // Claim the episode first so a concurrent scan can't also close it.
            if (!_activeHangs.TryRemove(pid, out var record))
            {
                Debug.WriteLine($"[HungWatchdog] Refused kill of PID {pid}: not a tracked active hang");
                return false;
            }

            _killing[pid] = 0;
            bool killed = false, reopen = false;
            try
            {
                using var proc = Process.GetProcessById(pid);

                if (record.ProcessStartTime != null && proc.StartTime != record.ProcessStartTime)
                {
                    Debug.WriteLine($"[HungWatchdog] Refused kill of PID {pid}: PID now belongs to another process");
                    return false; // finally: closed as exited
                }

                if (SystemProcessAllowlist.IsProtected(proc.ProcessName, includeExplorer: true))
                {
                    Debug.WriteLine($"[HungWatchdog] Blocked kill of protected process: {proc.ProcessName} (PID {pid})");
                    record.KillFailed = true;
                    reopen = true;
                    return false;
                }

                if (!GetHungPids().Contains(pid))
                {
                    Debug.WriteLine($"[HungWatchdog] Skipped kill of {proc.ProcessName} (PID {pid}): responding again");
                    reopen = true; // next scan records the recovery
                    return false;
                }

                proc.Kill();
                if (!proc.WaitForExit(3000))
                {
                    Debug.WriteLine($"[HungWatchdog] {proc.ProcessName} (PID {pid}) did not exit after termination");
                    record.KillFailed = true;
                    reopen = true;
                    return false;
                }

                killed = true;
                Debug.WriteLine($"[HungWatchdog] {(isAutoKill ? "Auto-killed" : "User killed")} hung process: {proc.ProcessName} (PID {pid})");
                return true;
            }
            catch (ArgumentException)
            {
                return false; // already exited; finally closes the episode as exited
            }
            catch (Exception ex)
            {
                // e.g. access denied on an elevated process
                Debug.WriteLine($"[HungWatchdog] Failed to kill PID {pid}: {ex.Message}");
                record.KillFailed = true;
                reopen = true;
                return false;
            }
            finally
            {
                _killing.TryRemove(pid, out _);
                if (reopen)
                {
                    _activeHangs.TryAdd(pid, record);
                }
                else
                {
                    record.KilledByUser = killed;
                    record.Exited = !killed;
                    record.Recovered = false;
                    record.RecoveredAt = DateTime.Now;
                    record.HangDurationSeconds = (DateTime.Now - record.Timestamp).TotalSeconds;
                    AppendRecord(record);
                    if (killed) OnHungKilled?.Invoke(record);
                }
            }
        }

        /// <summary>
        /// Terminates all currently active hung processes. Returns the count of successfully killed processes.
        /// </summary>
        public int KillAllActiveHangs()
        {
            int killed = 0;
            foreach (var kvp in _activeHangs.ToArray())
            {
                if (KillHungProcess(kvp.Key))
                    killed++;
            }
            return killed;
        }

        private void AppendRecord(HungProcessRecord record)
        {
            try
            {
                string json = JsonSerializer.Serialize(record,
                    new JsonSerializerOptions { WriteIndented = false });

                lock (_fileLock)
                {
                    // An episode's end re-appends the same object: one cache entry per episode.
                    if (!_cachedRecords.Contains(record)) _cachedRecords.Add(record);
                    if (_cachedRecords.Count > MaxCachedRecords)
                    {
                        _cachedRecords.RemoveAt(0);
                    }
                    File.AppendAllText(LogFilePath, json + Environment.NewLine);
                }
            }
            catch
            {
                // Don't crash if we can't write
            }
        }

        /// <summary>
        /// Returns all records from the log file (cached in memory for high speed).
        /// </summary>
        public List<HungProcessRecord> GetAllRecords()
        {
            lock (_fileLock)
            {
                return new List<HungProcessRecord>(_cachedRecords);
            }
        }

        /// <summary>
        /// Returns repeat offenders grouped by process name + path, sorted by hang count descending.
        /// </summary>
        public List<HungProcessSummary> GetRepeatOffenders()
        {
            var records = GetAllRecords();

            return records
                .GroupBy(r => new { r.ProcessName, r.FilePath })
                .Select(g => new HungProcessSummary
                {
                    ProcessName = g.Key.ProcessName,
                    FilePath = g.Key.FilePath,
                    HangCount = g.Count(),
                    LastHung = g.Max(r => r.Timestamp),
                    AvgDurationSeconds = g.Average(r => r.HangDurationSeconds),
                    TotalRamWastedMB = g.Sum(r => r.WorkingSetMB),
                    RecoveryCount = g.Count(r => r.Recovered)
                })
                .OrderByDescending(s => s.HangCount)
                .ToList();
        }

        /// <summary>
        /// Gets records from the last N hours.
        /// </summary>
        public List<HungProcessRecord> GetRecentRecords(int hours = 24)
        {
            var cutoff = DateTime.Now.AddHours(-hours);
            return GetAllRecords().Where(r => r.Timestamp >= cutoff).ToList();
        }

        /// <summary>
        /// Returns the number of currently-tracked active hangs.
        /// </summary>
        public int GetActiveHangCount() => _activeHangs.Count;

        /// <summary>
        /// Gets the currently active hang records (live).
        /// </summary>
        public List<HungProcessRecord> GetActiveHangs() => _activeHangs.Values.ToList();

        /// <summary>
        /// Clears the persistent log file.
        /// </summary>
        public void ClearLog()
        {
            lock (_fileLock)
            {
                try
                {
                    _cachedRecords.Clear();
                    File.WriteAllText(LogFilePath, string.Empty);
                }
                catch { }
            }
        }

        /// <summary>
        /// Exports log records to a CSV file safely.
        /// </summary>
        public bool ExportCsv(string outputPath)
        {
            try
            {
                var records = GetAllRecords();
                var lines = new List<string>
                {
                    "Timestamp,Process Name,PID,File Path,Description,CPU%,RAM (MB),Parent Process,Parent PID,Hang Duration (s),Recovered,Recovered At,Killed By User,Exited"
                };

                foreach (var r in records)
                {
                    lines.Add(string.Join(",",
                        Escape(r.DisplayTimestamp),
                        Escape(r.ProcessName),
                        r.PID,
                        Escape(r.FilePath),
                        Escape(r.Description),
                        r.CpuPercent,
                        $"{r.WorkingSetMB:F1}",
                        Escape(r.ParentProcessName),
                        r.ParentPID,
                        $"{r.HangDurationSeconds:F1}",
                        r.Recovered,
                        r.RecoveredAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "",
                        r.KilledByUser,
                        r.Exited
                    ));
                }

                File.WriteAllLines(outputPath, lines);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (value.Contains(',') || value.Contains('"') || value.Contains('\n'))
                return $"\"{value.Replace("\"", "\"\"")}\"";
            return value;
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _watchTimer.Dispose();
            }
        }
    }
}
