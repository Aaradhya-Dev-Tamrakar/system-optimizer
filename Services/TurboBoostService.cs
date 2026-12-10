using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    public enum BoostProfile
    {
        None,
        GameMode,
        WorkMode,
        StudyMode,
        CallMode,
        IdleMode
    }

    public class TurboBoostService
    {
        private readonly RamOptimizerService _ramOptimizer;
        private readonly CpuOptimizerService? _cpuOptimizer;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _servicesLock = new();

        // Background services to pause during Game Mode to stop stutter & micro-hiccups
        private static readonly string[] GameModeServices =
        [
            "DiagTrack",   // Connected User Experiences and Telemetry
            "SysMain",     // SuperFetch (causes disk thrashing during game asset loads)
            "WSearch",     // Windows Search Indexer
            "WerSvc",      // Windows Error Reporting Service
            "MapsBroker",  // Downloaded Maps Manager
            "PcaSvc",      // Program Compatibility Assistant Service
            "DPS"          // Diagnostic Policy Service
        ];

        // Services to suppress in Work / Productivity Mode
        private static readonly string[] WorkModeServices =
        [
            "DiagTrack",
            "WerSvc",
            "MapsBroker",
            "XblAuthManager",
            "XboxGipSvc",
            "XboxNetApiSvc"
        ];

        // Services to suppress in Study / Sustained Focus Mode
        private static readonly string[] StudyModeServices =
        [
            "DiagTrack",
            "WerSvc",
            "MapsBroker",
            "XblAuthManager",
            "XboxGipSvc",
            "XboxNetApiSvc",
            "SysMain"
        ];

        // Services to suppress in Online Call Mode (WhatsApp, Zoom, Teams, Meet)
        // Pauses bandwidth-hogging updaters & disk/CPU indexers without touching audio/network stack
        private static readonly string[] CallModeServices =
        [
            "DiagTrack",
            "SysMain",
            "WSearch",
            "WerSvc",
            "MapsBroker",
            "BITS",
            "DoSvc",
            "XblAuthManager",
            "XboxGipSvc",
            "XboxNetApiSvc"
        ];

        // Communication / call processes to prioritize during Call Mode
        private static readonly string[] CallAppProcessNames =
        [
            "WhatsApp", "WhatsApp.Root", "Zoom", "Teams", "ms-teams", "Discord"
        ];

        // Services to suppress in Idle State Mode (low-power & quiet cooldown)
        private static readonly string[] IdleModeServices =
        [
            "DiagTrack",
            "SysMain",
            "WSearch",
            "WerSvc",
            "MapsBroker",
            "XblAuthManager",
            "XboxGipSvc",
            "XboxNetApiSvc"
        ];

        // Idle background updater workers to terminate
        private static readonly string[] BloatProcessNames =
        [
            "AdobeUpdateService", "GoogleUpdate", "MicrosoftEdgeUpdate",
            "GameBarFTServer", "Cortana",
            "KillerTray", "KillerNetworkService", "esrv", "esrv_svc", "SurSvc",
            "AICO Parallax Wallpaper", "AICO AC2S", "GooglePlayGamesServices", "AcerDIAgent"
        ];

        // Distractions to terminate during Study / Focus mode
        private static readonly string[] DistractionProcessNames =
        [
            "Discord", "Spotify", "Steam", "steamwebhelper",
            "EpicGamesLauncher", "GameBarFTServer", "Teams", "ms-teams"
        ];

        public BoostProfile ActiveProfile { get; private set; } = BoostProfile.None;

        /// <summary>Shared with App, which restores services on exit and after a crash.</summary>
        public static PausedServices PausedServices { get; } = new(Registry.LocalMachine, @"SOFTWARE\WinGovernor",
            GameModeServices.Concat(WorkModeServices).Concat(StudyModeServices).Concat(CallModeServices).Concat(IdleModeServices)
                .Distinct().ToList());

        private readonly List<(int Pid, ProcessPriorityClass PreviousPriority)> _boostedCallProcesses = new();

        public event Action<BoostProfile>? OnProfileChanged;
        public event Action<string>? OnLogMessage;

        public TurboBoostService(RamOptimizerService ramOptimizer, CpuOptimizerService? cpuOptimizer = null)
        {
            _ramOptimizer = ramOptimizer;
            _cpuOptimizer = cpuOptimizer;
        }

        public async Task<bool> ActivateBoostAsync(BoostProfile profile)
        {
            await _gate.WaitAsync();
            try
            {
                if (profile == BoostProfile.None)
                {
                    return await InternalDeactivateBoostAsync();
                }

                // If already on a profile, restore services from previous profile first
                if (ActiveProfile != BoostProfile.None)
                {
                    await InternalDeactivateBoostAsync();
                }

                ActiveProfile = profile;
                OnProfileChanged?.Invoke(profile);
                OnLogMessage?.Invoke($"Activating {profile}...");

                try
                {
                await Task.Run(() =>
                {
                    // 1. Suspend non-critical background services
                    string[] targetServices = profile switch
                    {
                        BoostProfile.GameMode => GameModeServices,
                        BoostProfile.WorkMode => WorkModeServices,
                        BoostProfile.StudyMode => StudyModeServices,
                        BoostProfile.CallMode => CallModeServices,
                        BoostProfile.IdleMode => IdleModeServices,
                        _ => Array.Empty<string>()
                    };

                    foreach (var svcName in targetServices)
                    {
                        if (PausedServices.Pause(svcName)) OnLogMessage?.Invoke($"Paused background service: {svcName}");
                    }

                    // 2. Terminate idle background updater bloatware and distractions
                    int killedCount = 0;
                    var targetsToKill = new List<string>(BloatProcessNames);
                    if (profile == BoostProfile.StudyMode)
                    {
                        targetsToKill.AddRange(DistractionProcessNames);
                    }

                    foreach (var procName in targetsToKill)
                    {
                        try
                        {
                            var procs = Process.GetProcessesByName(procName);
                            foreach (var p in procs)
                            {
                                try
                                {
                                    p.Kill();
                                    killedCount++;
                                }
                                finally
                                {
                                    p.Dispose();
                                }
                            }
                        }
                        catch { }
                    }
                    if (killedCount > 0)
                    {
                        string label = profile == BoostProfile.StudyMode 
                            ? "idle updaters & distraction processes" 
                            : "idle background updater workers";
                        OnLogMessage?.Invoke($"Terminated {killedCount} {label}");
                    }

                    // 2b. Prioritize active call applications in Call Mode
                    if (profile == BoostProfile.CallMode)
                    {
                        int boostedCount = 0;
                        lock (_servicesLock)
                        {
                            _boostedCallProcesses.Clear();
                        }

                        foreach (var procName in CallAppProcessNames)
                        {
                            try
                            {
                                var procs = Process.GetProcessesByName(procName);
                                foreach (var p in procs)
                                {
                                    try
                                    {
                                        var prev = p.PriorityClass;
                                        if (prev == ProcessPriorityClass.Normal || prev == ProcessPriorityClass.BelowNormal)
                                        {
                                            p.PriorityClass = ProcessPriorityClass.AboveNormal;
                                            lock (_servicesLock)
                                            {
                                                _boostedCallProcesses.Add((p.Id, prev));
                                            }
                                            boostedCount++;
                                        }
                                    }
                                    catch { }
                                    finally
                                    {
                                        p.Dispose();
                                    }
                                }
                            }
                            catch { }
                        }

                        if (boostedCount > 0)
                        {
                            OnLogMessage?.Invoke($"Elevated {boostedCount} call app process(es) to AboveNormal priority.");
                        }
                    }

                    // 2c. Engage EcoQoS on background CPU hogs in Idle Mode
                    if (profile == BoostProfile.IdleMode && _cpuOptimizer != null)
                    {
                        var cpuResult = _cpuOptimizer.CleanCpuBusyProcesses(1.0);
                        OnLogMessage?.Invoke($"Idle EcoQoS: {cpuResult.Summary}");
                    }

                    // 3. Heavy RAM Deep Clean
                    long freedBytes = _ramOptimizer.DeepCleanRam();
                    double freedMB = (double)freedBytes / (1024 * 1024);
                    if (freedMB > 0)
                    {
                        OnLogMessage?.Invoke($"Deep RAM purge complete: {freedMB:F1} MB recovered.");
                    }
                    else
                    {
                        OnLogMessage?.Invoke("Deep RAM Purge complete: System memory already optimal.");
                    }
                });

                }
                catch (Exception ex)
                {
                    TelemetryService.Current.Track("boost", new() { ["profile"] = profile.ToString(), ["ok"] = false, ["error"] = ex.GetType().Name });
                    throw;
                }

                TelemetryService.Current.Count($"boost.{profile}");
                TelemetryService.Current.Track("boost", new() { ["profile"] = profile.ToString(), ["ok"] = true });
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<bool> DeactivateBoostAsync()
        {
            await _gate.WaitAsync();
            try
            {
                return await InternalDeactivateBoostAsync();
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<bool> InternalDeactivateBoostAsync()
        {
            if (ActiveProfile == BoostProfile.None) return true;

            OnLogMessage?.Invoke("Restoring standard system configuration...");

            await Task.Run(() =>
            {
                List<(int Pid, ProcessPriorityClass PreviousPriority)> procsToRestore;
                lock (_servicesLock)
                {
                    procsToRestore = new List<(int, ProcessPriorityClass)>(_boostedCallProcesses);
                    _boostedCallProcesses.Clear();
                }

                // 1. Restore services
                foreach (var svcName in PausedServices.RestoreAll())
                {
                    OnLogMessage?.Invoke($"Restored service: {svcName}");
                }

                // 2. Restore call process priorities
                foreach (var (pid, prevPriority) in procsToRestore)
                {
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        if (!p.HasExited)
                        {
                            p.PriorityClass = prevPriority;
                        }
                    }
                    catch { }
                }
            });

            ActiveProfile = BoostProfile.None;
            OnProfileChanged?.Invoke(BoostProfile.None);
            OnLogMessage?.Invoke("Standard mode restored.");
            return true;
        }
    }
}
