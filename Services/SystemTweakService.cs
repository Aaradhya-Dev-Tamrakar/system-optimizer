using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using Microsoft.Win32;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    /// <summary>Error is null on success.</summary>
    public sealed record TweakResult(string? Error, string? ErrorType = null)
    {
        public bool Ok => Error == null;
    }

    public class SystemTweakService
    {
        private const string MultimediaProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";
        private const string NetworkAdaptersKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
        private const int Automatic = 2, Manual = 3, Disabled = 4; // service Start values

        private readonly TweakSnapshot _snapshot = TweakSnapshot.CreateDefault();

        /// <summary>The tweaks that can do something on this PC, or that WinGovernor changed and can undo.</summary>
        public List<TweakItem> GetTweaks()
        {
            var result = new List<TweakItem>();
            foreach (var item in AllTweaks())
            {
                var changes = GetChanges(item.Id);
                bool recorded = HasOriginals(item.Id);
                if (changes.Count == 0 && !recorded) continue;

                item.IsApplied = changes.All(c => c.IsSatisfied(TweakSnapshot.Read(c.Location)));
                // Nothing to lower: the floor is already at or below the target, and not because of us.
                if (item.Id == "MeteorLakeAcIdleEfficiency" && item.IsApplied && !recorded) continue;
                result.Add(item);
            }
            return result;
        }

        private static List<TweakItem> AllTweaks() =>
        [
            new TweakItem
            {
                Id = "GameDVR",
                Title = "Disable Windows Game DVR / Background Captures",
                Description = "Stops Windows from constantly recording game screens in the background. Eliminates micro-stutters and improves input response time.",
                Category = "Gaming Performance"
            },
            new TweakItem
            {
                Id = "NetworkThrottling",
                Title = "Disable Network Throttling for Low Latency",
                Description = "Windows limits non-multimedia network packets to 10/ms. Disabling throttling eliminates ping spikes in games and live applications.",
                Category = "Network & Latency"
            },
            new TweakItem
            {
                Id = "SystemResponsiveness",
                Title = "Prioritize Foreground Applications (100% CPU to Tasks)",
                Description = "By default Windows reserves 20% CPU for background services. Setting responsiveness to 0 allocates 100% processing priority to foreground apps.",
                Category = "CPU & Responsiveness"
            },
            new TweakItem
            {
                Id = "Telemetry",
                Title = "Disable Diagnostic Data & Background Telemetry",
                Description = "Stops Microsoft background telemetry logging and diagnostics uploading, reducing CPU wakeups and disk usage.",
                Category = "Privacy & Background Bloat"
            },
            new TweakItem
            {
                Id = "KillerSuite",
                Title = "Disable Killer Performance Suite & Network Telemetry",
                Description = "Disables Killer Network Service, Analytics, and Data Helper. Closes KillerTray.exe and stops the tray icon and background polling.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "IntelSUR",
                Title = "Disable Intel System Usage Report & Energy Server (esrv.exe)",
                Description = "Disables ESRV_SVC_QUEENCREEK, USER_ESRV, and Intel SUR services. Terminates esrv.exe and background telemetry.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "OEMUpdaters",
                Title = "Set PC Maker & Intel Updaters to Manual",
                Description = "Sets Acer Care Center, Acer Experience Zone, Intel Driver & Support Assistant, and PresentMon to on-demand Manual startup, saving RAM.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "AcerTelemetryAndAico",
                Title = "Disable Acer AICO Parallax, ADESv2 Consent & DI Telemetry",
                Description = "Disables AICO_svc (250 MB AI Parallax Wallpaper & AC2S), AcerDeviceEnablingServiceV2, and AcerDIAgentSvis. Preserves ASMSvc and AcerServiceSvc so Acer Sense battery/fan controls stay intact.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "IntelDttTelemetryAndIgs",
                Title = "Disable Intel DTT Telemetry (dptftcs) & Set IGS to Manual",
                Description = "Disables Intel DTT Telemetry Collection Service (dptftcs) while preserving the core ipfsvc/ipfumdf thermal engine, and sets IntelGraphicsSoftwareService to on-demand Manual.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "UpdatersPlayGamesTiering",
                Title = "Set Play Games, Browser Updaters & Storage Tiering to Manual",
                Description = "Sets GooglePlayGamesServices*, versioned GoogleUpdater*, edgeupdate, and TieringEngineService to on-demand Manual startup.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "LabDaemonsOnDemand",
                Title = "Set Dev Lab Daemons to On-Demand Manual",
                Description = "Moves the Mosquitto broker and the EEsof EDA License Server to Manual startup so they only run when needed.",
                Category = "Background Services & Bloat"
            },
            new TweakItem
            {
                Id = "SchedulerMmcssLatency",
                Title = "Optimize CPU Scheduler, MMCSS Audio/Games & Timer Resolution",
                Description = "Configures Win32PrioritySeparation (0x26), elevates MMCSS Audio/Games scheduling to High, and enables GlobalTimerResolutionRequests for consistent call audio and frame pacing.",
                Category = "CPU & Responsiveness"
            },
            new TweakItem
            {
                Id = "WifiLowLatency",
                Title = "Tune Wi-Fi for Low-Latency Calls & Gaming",
                Description = "Disables Packet Coalescing and MIMO Power Save (No SMPS) while enabling Throughput Booster on the wireless adapter to reduce voice/video jitter. Takes effect when the adapter next restarts.",
                Category = "Network & Latency"
            },
            new TweakItem
            {
                Id = "MeteorLakeAcIdleEfficiency",
                Title = "Let the CPU Idle at Lower Clocks When Plugged In",
                Description = "Lowers the current power plan's plugged-in minimum processor state to 5% so idle clocks and fan noise drop.",
                Category = "Power & Thermals"
            }
        ];

        /// <summary>Processes to close once a service tweak has been applied.</summary>
        private static readonly Dictionary<string, string[]> ProcessesToClose = new()
        {
            ["KillerSuite"] = ["KillerTray", "KillerNetworkService", "IntelNetworkHelperService"],
            ["IntelSUR"] = ["esrv", "esrv_svc", "SurSvc", "IntelSoftwareAssetManagerService"],
            ["OEMUpdaters"] = ["DSAService", "DSAUpdateService", "PresentMonService"],
            ["AcerTelemetryAndAico"] = ["AICO Parallax Wallpaper", "AICO AC2S", "ADESv2Svc", "AcerDIAgent"],
            ["IntelDttTelemetryAndIgs"] = ["PresentMonService"],
            ["UpdatersPlayGamesTiering"] = ["GooglePlayGamesServices", "GooglePlayGamesServicesOverlay"],
            ["LabDaemonsOnDemand"] = ["mosquitto", "lmgrd", "agileesofd"]
        };

        /// <summary>Every value a tweak sets, limited to what exists on this PC. Fallbacks only apply when no original was recorded.</summary>
        private static List<TweakChange> GetChanges(string tweakId) => tweakId switch
        {
            "GameDVR" =>
            [
                Reg("HKCU", @"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
                Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, null)
            ],
            "NetworkThrottling" => [Reg("HKLM", MultimediaProfile, "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10)],
            "SystemResponsiveness" => [Reg("HKLM", MultimediaProfile, "SystemResponsiveness", 0, 20)],
            "Telemetry" => [Reg("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null)],
            "SchedulerMmcssLatency" =>
            [
                Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26, 2),
                Reg("HKLM", MultimediaProfile + @"\Tasks\Audio", "Scheduling Category", "High", "Medium"),
                Reg("HKLM", MultimediaProfile + @"\Tasks\Audio", "SFIO Priority", "High", "Normal"),
                Reg("HKLM", MultimediaProfile + @"\Tasks\Games", "Scheduling Category", "High", "Medium"),
                Reg("HKLM", MultimediaProfile + @"\Tasks\Games", "SFIO Priority", "High", "Normal"),
                Reg("HKLM", MultimediaProfile + @"\Tasks\Games", "Priority", 6, 2),
                Reg("HKLM", @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "GlobalTimerResolutionRequests", 1, null)
            ],
            "KillerSuite" => ServiceChanges(
                ("Killer Network Service", Disabled, Automatic),
                ("Killer Analytics Service", Disabled, Manual),
                ("Killer Provider Data Helper Service", Disabled, Manual),
                ("Intel Network Helper Service", Disabled, Manual)),
            "IntelSUR" => ServiceChanges(
                ("ESRV_SVC_QUEENCREEK", Disabled, Manual),
                ("USER_ESRV_SVC_QUEENCREEK", Disabled, Manual),
                ("SystemUsageReportSvc_QUEENCREEK", Disabled, Manual),
                ("Intel(R) SUR QC SAM", Disabled, Manual),
                ("IntelCollectorService", Disabled, Manual),
                ("IntelTelemetryAgent", Disabled, Manual)),
            "OEMUpdaters" => ServiceChanges(
                ("DSAService", Manual, Automatic),
                ("DSAUpdateService", Manual, Automatic),
                ("AcerCCAgentSvis", Manual, Automatic),
                ("AcerEZSvc", Manual, Automatic),
                ("PresentMonSharedService", Manual, Automatic)),
            "AcerTelemetryAndAico" => ServiceChanges(
                ("AICO_svc", Disabled, Automatic),
                ("AcerDeviceEnablingServiceV2", Disabled, Automatic),
                ("AcerDIAgentSvis", Disabled, Automatic)),
            "IntelDttTelemetryAndIgs" => ServiceChanges(
                ("dptftcs", Disabled, Automatic),
                ("IntelGraphicsSoftwareService", Manual, Automatic)),
            "UpdatersPlayGamesTiering" => ServiceChanges(
                ("GooglePlayGamesServices*", Manual, Automatic),
                ("GoogleUpdater*", Manual, Automatic),
                ("edgeupdate", Manual, Automatic),
                ("TieringEngineService", Manual, Manual)),
            "LabDaemonsOnDemand" => ServiceChanges(
                ("mosquitto", Manual, Automatic),
                ("EEsof EDA License Server", Manual, Automatic)),
            "WifiLowLatency" => WifiChanges(),
            "MeteorLakeAcIdleEfficiency" => AcIdleChanges(),
            _ => []
        };

        private static TweakChange Reg(string hive, string path, string name, object target, object? fallback) =>
            new(new TweakLocation(hive, path, name), target, fallback, current => target.Equals(current));

        /// <summary>One change per installed service. A trailing * matches every service with that prefix.</summary>
        private static List<TweakChange> ServiceChanges(params (string Pattern, int Target, int Fallback)[] services)
        {
            using var root = Registry.LocalMachine.OpenSubKey(ServicesKey);
            var installed = root?.GetSubKeyNames() ?? [];
            return services.SelectMany(s => installed
                .Where(name => s.Pattern.EndsWith('*')
                    ? name.StartsWith(s.Pattern[..^1], StringComparison.OrdinalIgnoreCase)
                    : name.Equals(s.Pattern, StringComparison.OrdinalIgnoreCase))
                // Start values rise from Automatic to Disabled, so a service that is already stricter is left alone.
                .Select(name => new TweakChange(new TweakLocation("HKLM", $@"{ServicesKey}\{name}", "Start"), s.Target, s.Fallback,
                    current => current is not int start || start >= s.Target))).ToList();
        }

        private static List<TweakChange> WifiChanges()
        {
            var changes = new List<TweakChange>();
            using var adapters = Registry.LocalMachine.OpenSubKey(NetworkAdaptersKey);
            foreach (var name in adapters?.GetSubKeyNames() ?? [])
            {
                if (!int.TryParse(name, out _)) continue;
                using var adapter = adapters!.OpenSubKey(name);
                if (adapter?.GetValue("*PacketCoalescing") == null || adapter.GetValue("MIMOPowerSaveMode") == null
                    || adapter.GetValue("ThroughputBoosterEnabled") == null) continue;

                string path = $@"{NetworkAdaptersKey}\{name}";
                changes.Add(Reg("HKLM", path, "*PacketCoalescing", "0", "1"));
                changes.Add(Reg("HKLM", path, "MIMOPowerSaveMode", "3", "0"));
                changes.Add(Reg("HKLM", path, "ThroughputBoosterEnabled", "1", "0"));
            }
            return changes;
        }

        private static List<TweakChange> AcIdleChanges()
        {
            if (NativeMethods.GetActivePowerPlan() is not { } plan || NativeMethods.GetAcMinProcessorState(plan) == null) return [];
            return [new TweakChange(new TweakLocation(TweakSnapshot.PowerHive, plan.ToString(), "AcMinProcessorState"), 5, 5,
                current => current is int percent && percent <= 5)];
        }

        /// <summary>False when the tweak was on before WinGovernor recorded anything, so a revert can only write generic defaults.</summary>
        public bool HasOriginals(string tweakId) => _snapshot.HasRecord(tweakId);

        public TweakResult ApplyTweak(string tweakId) => Run(tweakId, () =>
        {
            foreach (var location in _snapshot.Apply(tweakId, GetChanges(tweakId)))
            {
                if (ServiceName(location) is { } service) ControlService(service, start: false);
            }
            foreach (var name in ProcessesToClose.GetValueOrDefault(tweakId, [])) CloseProcesses(name);
        });

        /// <summary>Restores the recorded originals, or writes the fallback values if there are none.</summary>
        public TweakResult RevertTweak(string tweakId) => Run(tweakId, () =>
        {
            if (!HasOriginals(tweakId))
            {
                foreach (var change in GetChanges(tweakId)) TweakSnapshot.Write(change.Location, change.Fallback, createKey: false);
                return;
            }
            foreach (var original in _snapshot.Restore(tweakId))
            {
                if (ServiceName(original.Location) is { } service && original.Data == Automatic.ToString()) ControlService(service, start: true);
            }
        });

        private static TweakResult Run(string tweakId, Action action)
        {
            if (!NativeMethods.IsAdministrator()) return new TweakResult("Administrator rights required.", "NotAdmin");
            try
            {
                action();
                return new TweakResult(Error: null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemTweakService] {tweakId}: {ex}");
                return new TweakResult(ex.Message, ex.GetType().Name);
            }
        }

        private static string? ServiceName(TweakLocation location) =>
            location.Path.StartsWith(ServicesKey + @"\", StringComparison.Ordinal) ? location.Path[(ServicesKey.Length + 1)..] : null;

        /// <summary>Best effort: the startup type is already saved, so a service that refuses changes state at the next boot.</summary>
        private static void ControlService(string name, bool start)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (start)
                {
                    if (sc.Status == ServiceControllerStatus.Stopped) sc.Start();
                }
                else if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
                {
                    sc.Stop();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SystemTweakService] Could not {(start ? "start" : "stop")} {name}: {ex.Message}");
            }
        }

        private static void CloseProcesses(string name)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                using (p)
                {
                    try { p.Kill(); }
                    catch (Exception ex) { Debug.WriteLine($"[SystemTweakService] Error closing {name}: {ex.Message}"); }
                }
            }
        }
    }
}
