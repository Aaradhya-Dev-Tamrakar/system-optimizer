using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    public class SystemTweakService
    {
        public List<TweakItem> GetTweaks()
        {
            return new List<TweakItem>
            {
                new TweakItem
                {
                    Id = "GameDVR",
                    Title = "Disable Windows Game DVR / Background Captures",
                    Description = "Stops Windows from constantly recording game screens in the background. Eliminates micro-stutters and improves input response time.",
                    Category = "Gaming Performance",
                    IsApplied = CheckGameDVRDisabled()
                },
                new TweakItem
                {
                    Id = "NetworkThrottling",
                    Title = "Disable Network Throttling for Low Latency",
                    Description = "Windows limits non-multimedia network packets to 10/ms. Disabling throttling eliminates ping spikes in games and live applications.",
                    Category = "Network & Latency",
                    IsApplied = CheckNetworkThrottlingDisabled()
                },
                new TweakItem
                {
                    Id = "SystemResponsiveness",
                    Title = "Prioritize Foreground Applications (100% CPU to Tasks)",
                    Description = "By default Windows reserves 20% CPU for background services. Setting responsiveness to 0 allocates 100% processing priority to foreground apps.",
                    Category = "CPU & Responsiveness",
                    IsApplied = CheckSystemResponsivenessApplied()
                },
                new TweakItem
                {
                    Id = "Telemetry",
                    Title = "Disable Diagnostic Data & Background Telemetry",
                    Description = "Stops Microsoft background telemetry logging and diagnostics uploading, reducing CPU wakeups and disk usage.",
                    Category = "Privacy & Background Bloat",
                    IsApplied = CheckTelemetryDisabled()
                },
                new TweakItem
                {
                    Id = "KillerSuite",
                    Title = "Disable Killer Performance Suite & Network Telemetry",
                    Description = "Disables Killer Network Service, Analytics, and Data Helper. Kills KillerTray.exe and stops the tray icon and background polling permanently.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesDisabled("Killer Network Service", "Killer Analytics Service", "Killer Provider Data Helper Service")
                },
                new TweakItem
                {
                    Id = "IntelSUR",
                    Title = "Disable Intel System Usage Report & Energy Server (esrv.exe)",
                    Description = "Disables ESRV_SVC_QUEENCREEK, USER_ESRV, and Intel SUR services. Terminates esrv.exe and background telemetry.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesDisabled("ESRV_SVC_QUEENCREEK", "USER_ESRV_SVC_QUEENCREEK", "SystemUsageReportSvc_QUEENCREEK")
                },
                new TweakItem
                {
                    Id = "OEMUpdaters",
                    Title = "Set OEM Bloat & Heavy Updaters to Manual (DSA & Acer)",
                    Description = "Sets Acer Care Center, Acer Experience Zone, DSAService, and browser updaters to on-demand Manual startup, saving RAM.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesManualOrDisabled("DSAService", "DSAUpdateService", "AcerEZSvc")
                },
                new TweakItem
                {
                    Id = "AcerTelemetryAndAico",
                    Title = "Disable Acer AICO Parallax, ADESv2 Consent & DI Telemetry",
                    Description = "Disables AICO_svc (250 MB AI Parallax Wallpaper & AC2S), AcerDeviceEnablingServiceV2, and AcerDIAgentSvis. Preserves ASMSvc and AcerServiceSvc so Acer Sense battery/fan controls stay intact.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesDisabled("AICO_svc", "AcerDeviceEnablingServiceV2", "AcerDIAgentSvis")
                },
                new TweakItem
                {
                    Id = "IntelDttTelemetryAndIgs",
                    Title = "Disable Intel DTT Telemetry (dptftcs) & Set IGS to Manual",
                    Description = "Disables Intel DTT Telemetry Collection Service (dptftcs) while preserving the core ipfsvc/ipfumdf thermal engine, and sets IntelGraphicsSoftwareService to on-demand Manual.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesDisabled("dptftcs") && CheckServicesManualOrDisabled("IntelGraphicsSoftwareService")
                },
                new TweakItem
                {
                    Id = "UpdatersPlayGamesTiering",
                    Title = "Set Play Games, Versioned Updaters & Storage Tiering to Manual",
                    Description = "Sets GooglePlayGamesServices* (~101 MB RAM), versioned GoogleUpdater*, edgeupdate, and TieringEngineService to on-demand Manual startup.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesManualOrDisabled("GooglePlayGamesServices*", "GoogleUpdater*", "edgeupdate", "TieringEngineService")
                },
                new TweakItem
                {
                    Id = "LabDaemonsOnDemand",
                    Title = "Set Dev Lab Daemons to On-Demand Manual (Mosquitto)",
                    Description = "Moves mosquitto (listening on 0.0.0.0:1883) and any leftover EEsof EDA License Server to Manual startup so they only run when needed.",
                    Category = "Background Services & Bloat",
                    IsApplied = CheckServicesManualOrDisabled("mosquitto", "EEsof EDA License Server")
                },
                new TweakItem
                {
                    Id = "SchedulerMmcssLatency",
                    Title = "Optimize CPU Scheduler, MMCSS Audio/Games & Timer Resolution",
                    Description = "Configures Win32PrioritySeparation (0x26), elevates MMCSS Audio/Games scheduling to High, and enables GlobalTimerResolutionRequests for consistent call audio and frame pacing.",
                    Category = "CPU & Responsiveness",
                    IsApplied = CheckSchedulerMmcssApplied()
                },
                new TweakItem
                {
                    Id = "WifiLowLatency",
                    Title = "Tune Killer Wi-Fi 7 (BE1750x) for Low-Latency Calls & Gaming",
                    Description = "Disables Packet Coalescing and MIMO Power Save (No SMPS) while enabling Throughput Booster on the wireless adapter to reduce voice/video jitter.",
                    Category = "Network & Latency",
                    IsApplied = CheckWifiLowLatencyApplied()
                },
                new TweakItem
                {
                    Id = "MeteorLakeAcIdleEfficiency",
                    Title = "Lower Balanced AC Min Processor State (80% -> 5%)",
                    Description = "Drops the Balanced power plan AC minimum processor floor from 80% to 5% on Core Ultra 7 155H so idle clocks and fan acoustics drop without changing the Balanced plan.",
                    Category = "Power & Thermals",
                    IsApplied = CheckMeteorLakeAcIdleEfficiencyApplied()
                }
            };
        }

        public bool ApplyTweak(string tweakId)
        {
            if (!NativeMethods.IsAdministrator() && tweakId != "GameDVR")
            {
                return false;
            }

            try
            {
                switch (tweakId)
                {
                    case "GameDVR":
                        return SetGameDVR(false);
                    case "NetworkThrottling":
                        return SetNetworkThrottling(false);
                    case "SystemResponsiveness":
                        return SetSystemResponsiveness(0);
                    case "Telemetry":
                        return SetTelemetry(false);
                    case "KillerSuite":
                        return SetServicesStartupType(4, true, new[] { "KillerTray", "KillerNetworkService", "IntelNetworkHelperService" },
                            "Killer Network Service", "Killer Analytics Service", "Killer Provider Data Helper Service", "Intel Network Helper Service");
                    case "IntelSUR":
                        return SetServicesStartupType(4, true, new[] { "esrv", "esrv_svc", "SurSvc", "IntelSoftwareAssetManagerService" },
                            "ESRV_SVC_QUEENCREEK", "USER_ESRV_SVC_QUEENCREEK", "SystemUsageReportSvc_QUEENCREEK", "Intel(R) SUR QC SAM", "IntelCollectorService", "IntelTelemetryAgent");
                    case "OEMUpdaters":
                        return SetServicesStartupType(3, true, new[] { "DSAService", "DSAUpdateService", "PresentMonService" },
                            "DSAService", "DSAUpdateService", "AcerCCAgentSvis", "AcerEZSvc", "PresentMonSharedService", "edgeupdate");
                    case "AcerTelemetryAndAico":
                        return SetServicesStartupType(4, true, new[] { "AICO Parallax Wallpaper", "AICO AC2S", "ADESv2Svc", "AcerDIAgent" },
                            "AICO_svc", "AcerDeviceEnablingServiceV2", "AcerDIAgentSvis");
                    case "IntelDttTelemetryAndIgs":
                        bool dttOk = SetServicesStartupType(4, true, null, "dptftcs");
                        bool igsOk = SetServicesStartupType(3, true, new[] { "PresentMonService" }, "IntelGraphicsSoftwareService");
                        return dttOk || igsOk;
                    case "UpdatersPlayGamesTiering":
                        return SetServicesStartupType(3, true, new[] { "GooglePlayGamesServices", "GooglePlayGamesServicesOverlay" },
                            "GooglePlayGamesServices*", "GoogleUpdater*", "edgeupdate", "TieringEngineService");
                    case "LabDaemonsOnDemand":
                        return SetServicesStartupType(3, true, new[] { "mosquitto", "lmgrd", "agileesofd" },
                            "mosquitto", "EEsof EDA License Server");
                    case "SchedulerMmcssLatency":
                        return SetSchedulerMmcssLatency(true);
                    case "WifiLowLatency":
                        return SetWifiLowLatency(true);
                    case "MeteorLakeAcIdleEfficiency":
                        return SetMeteorLakeAcIdleEfficiency(5);
                }
            }
            catch { }
            return false;
        }

        public bool RevertTweak(string tweakId)
        {
            if (!NativeMethods.IsAdministrator() && tweakId != "GameDVR")
            {
                return false;
            }

            try
            {
                switch (tweakId)
                {
                    case "GameDVR":
                        return SetGameDVR(true);
                    case "NetworkThrottling":
                        return SetNetworkThrottling(true);
                    case "SystemResponsiveness":
                        return SetSystemResponsiveness(20);
                    case "Telemetry":
                        return SetTelemetry(true);
                    case "KillerSuite":
                        return SetServicesStartupType(2, false, null, "Killer Network Service") &&
                               SetServicesStartupType(3, false, null, "Killer Analytics Service", "Killer Provider Data Helper Service");
                    case "IntelSUR":
                        return SetServicesStartupType(3, false, null, "ESRV_SVC_QUEENCREEK", "USER_ESRV_SVC_QUEENCREEK", "SystemUsageReportSvc_QUEENCREEK", "Intel(R) SUR QC SAM");
                    case "OEMUpdaters":
                        return SetServicesStartupType(2, false, null, "DSAService", "DSAUpdateService", "AcerCCAgentSvis", "AcerEZSvc", "PresentMonSharedService", "edgeupdate");
                    case "AcerTelemetryAndAico":
                        return SetServicesStartupType(2, false, null, "AICO_svc", "AcerDeviceEnablingServiceV2", "AcerDIAgentSvis");
                    case "IntelDttTelemetryAndIgs":
                        return SetServicesStartupType(2, false, null, "dptftcs", "IntelGraphicsSoftwareService");
                    case "UpdatersPlayGamesTiering":
                        return SetServicesStartupType(2, false, null, "GooglePlayGamesServices*", "GoogleUpdater*", "edgeupdate", "TieringEngineService");
                    case "LabDaemonsOnDemand":
                        return SetServicesStartupType(2, false, null, "mosquitto", "EEsof EDA License Server");
                    case "SchedulerMmcssLatency":
                        return SetSchedulerMmcssLatency(false);
                    case "WifiLowLatency":
                        return SetWifiLowLatency(false);
                    case "MeteorLakeAcIdleEfficiency":
                        return SetMeteorLakeAcIdleEfficiency(80);
                }
            }
            catch { }
            return false;
        }

        private List<string> ResolveServicesByPatterns(params string[] patterns)
        {
            var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasWildcard = patterns.Any(p => p.Contains('*'));
            ServiceController[]? allServices = null;

            try
            {
                if (hasWildcard)
                {
                    allServices = ServiceController.GetServices();
                }

                foreach (var pattern in patterns)
                {
                    if (pattern.EndsWith("*", StringComparison.Ordinal) && allServices != null)
                    {
                        string prefix = pattern[..^1];
                        foreach (var svc in allServices)
                        {
                            if (svc.ServiceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            {
                                resolved.Add(svc.ServiceName);
                            }
                        }
                    }
                    else
                    {
                        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{pattern}");
                        if (key != null)
                        {
                            resolved.Add(pattern);
                        }
                    }
                }
            }
            finally
            {
                if (allServices != null)
                {
                    foreach (var svc in allServices) svc.Dispose();
                }
            }

            return resolved.ToList();
        }

        private bool CheckServicesDisabled(params string[] serviceNames)
        {
            var resolved = ResolveServicesByPatterns(serviceNames);
            if (resolved.Count == 0) return false;

            foreach (var name in resolved)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
                    if (key != null)
                    {
                        var val = key.GetValue("Start");
                        if (val is int i && i != 4) return false;
                    }
                }
                catch { }
            }
            return true;
        }

        private bool CheckServicesManualOrDisabled(params string[] serviceNames)
        {
            var resolved = ResolveServicesByPatterns(serviceNames);
            if (resolved.Count == 0) return false;

            foreach (var name in resolved)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
                    if (key != null)
                    {
                        var val = key.GetValue("Start");
                        if (val is int i && i == 2) return false;
                    }
                }
                catch { }
            }
            return true;
        }

        private bool SetServicesStartupType(int startType, bool stopService, string[]? killProcessNames, params string[] serviceNames)
        {
            bool anyConfigured = false;
            var resolved = ResolveServicesByPatterns(serviceNames);
            foreach (var name in resolved)
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}", true);
                    if (key != null)
                    {
                        key.SetValue("Start", startType, RegistryValueKind.DWord);
                        anyConfigured = true;
                    }

                    if (stopService)
                    {
                        try
                        {
                            using var sc = new ServiceController(name);
                            if (sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending)
                            {
                                sc.Stop();
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            if (killProcessNames != null)
            {
                foreach (var proc in killProcessNames)
                {
                    try
                    {
                        var procs = Process.GetProcessesByName(proc);
                        foreach (var p in procs)
                        {
                            try
                            {
                                p.Kill();
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"[SystemTweakService] Error killing process {proc}: {ex.Message}");
                            }
                            finally
                            {
                                p.Dispose();
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[SystemTweakService] Error listing processes for {proc}: {ex.Message}");
                    }
                }
            }

            return anyConfigured;
        }

        private bool CheckGameDVRDisabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore");
                if (key != null)
                {
                    var val = key.GetValue("GameDVR_Enabled");
                    if (val is int i && i == 0) return true;
                }
            }
            catch { }
            return false;
        }

        private bool SetGameDVR(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore");
                key?.SetValue("GameDVR_Enabled", enabled ? 1 : 0, RegistryValueKind.DWord);

                using var policyKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
                policyKey?.SetValue("AllowGameDVR", enabled ? 1 : 0, RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        private bool CheckNetworkThrottlingDisabled()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile");
                if (key != null)
                {
                    var val = key.GetValue("NetworkThrottlingIndex");
                    if (val is int i && (uint)i == 0xFFFFFFFF) return true;
                }
            }
            catch { }
            return false;
        }

        private bool SetNetworkThrottling(bool enabled)
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile");
                key?.SetValue("NetworkThrottlingIndex", enabled ? 10 : unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        private bool CheckSystemResponsivenessApplied()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile");
                if (key != null)
                {
                    var val = key.GetValue("SystemResponsiveness");
                    if (val is int i && i == 0) return true;
                }
            }
            catch { }
            return false;
        }

        private bool SetSystemResponsiveness(int value)
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile");
                key?.SetValue("SystemResponsiveness", value, RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        private bool CheckTelemetryDisabled()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection");
                if (key != null)
                {
                    var val = key.GetValue("AllowTelemetry");
                    if (val is int i && i == 0) return true;
                }
            }
            catch { }
            return false;
        }

        private bool SetTelemetry(bool enabled)
        {
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection");
                key?.SetValue("AllowTelemetry", enabled ? 3 : 0, RegistryValueKind.DWord);
                return true;
            }
            catch { return false; }
        }

        private bool CheckSchedulerMmcssApplied()
        {
            try
            {
                using var prioKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\PriorityControl");
                if (prioKey?.GetValue("Win32PrioritySeparation") is not int pVal || pVal != 0x26) return false;

                using var audioKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio");
                if (!string.Equals(audioKey?.GetValue("Scheduling Category") as string, "High", StringComparison.OrdinalIgnoreCase)) return false;

                using var gamesKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games");
                if (!string.Equals(gamesKey?.GetValue("Scheduling Category") as string, "High", StringComparison.OrdinalIgnoreCase)) return false;

                using var kernelKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\kernel");
                if (kernelKey?.GetValue("GlobalTimerResolutionRequests") is not int tVal || tVal != 1) return false;

                return true;
            }
            catch { return false; }
        }

        private bool SetSchedulerMmcssLatency(bool optimize)
        {
            try
            {
                using var prioKey = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\PriorityControl");
                prioKey?.SetValue("Win32PrioritySeparation", optimize ? 0x26 : 2, RegistryValueKind.DWord);

                using var audioKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio");
                audioKey?.SetValue("Scheduling Category", optimize ? "High" : "Medium", RegistryValueKind.String);
                audioKey?.SetValue("SFIO Priority", optimize ? "High" : "Normal", RegistryValueKind.String);

                using var gamesKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games");
                gamesKey?.SetValue("Scheduling Category", optimize ? "High" : "Medium", RegistryValueKind.String);
                gamesKey?.SetValue("SFIO Priority", optimize ? "High" : "Normal", RegistryValueKind.String);
                gamesKey?.SetValue("Priority", optimize ? 6 : 2, RegistryValueKind.DWord);

                using var kernelKey = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\kernel");
                if (optimize)
                {
                    kernelKey?.SetValue("GlobalTimerResolutionRequests", 1, RegistryValueKind.DWord);
                }
                else
                {
                    kernelKey?.DeleteValue("GlobalTimerResolutionRequests", false);
                }
                return true;
            }
            catch { return false; }
        }

        private bool CheckWifiLowLatencyApplied()
        {
            try
            {
                using var netClass = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}");
                if (netClass == null) return false;

                bool foundAdapter = false;
                foreach (var subName in netClass.GetSubKeyNames())
                {
                    if (!int.TryParse(subName, out _)) continue;
                    using var sub = netClass.OpenSubKey(subName);
                    if (sub == null) continue;

                    var packetCoal = sub.GetValue("*PacketCoalescing")?.ToString();
                    var mimoSave = sub.GetValue("MIMOPowerSaveMode")?.ToString();
                    var tb = sub.GetValue("ThroughputBoosterEnabled")?.ToString();

                    if (packetCoal != null && mimoSave != null && tb != null)
                    {
                        foundAdapter = true;
                        if (packetCoal != "0" || mimoSave != "3" || tb != "1")
                        {
                            return false;
                        }
                    }
                }
                return foundAdapter;
            }
            catch { return false; }
        }

        private bool SetWifiLowLatency(bool lowLatency)
        {
            try
            {
                string pc = lowLatency ? "0" : "1";
                string mimo = lowLatency ? "3" : "0";
                string tb = lowLatency ? "1" : "0";

                string script =
                    "$ErrorActionPreference='SilentlyContinue'; " +
                    "Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object { " +
                    $"  Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword '*PacketCoalescing' -RegistryValue {pc} -NoRestart; " +
                    $"  Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword 'MIMOPowerSaveMode' -RegistryValue {mimo} -NoRestart; " +
                    $"  Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword 'ThroughputBoosterEnabled' -RegistryValue {tb} -NoRestart; " +
                    "}";

                return RunToolProcess("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script}\"") == 0;
            }
            catch { return false; }
        }

        private bool CheckMeteorLakeAcIdleEfficiencyApplied()
        {
            try
            {
                string output = RunToolCapture("powercfg.exe", "/q SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN");
                var match = Regex.Match(output, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out int acPct))
                {
                    return acPct <= 5;
                }
                return false;
            }
            catch { return false; }
        }

        private bool SetMeteorLakeAcIdleEfficiency(int acMinPercent)
        {
            try
            {
                int rc1 = RunToolProcess("powercfg.exe", $"/setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN {acMinPercent}");
                int rc2 = RunToolProcess("powercfg.exe", "/setactive SCHEME_CURRENT");
                return rc1 == 0 && rc2 == 0;
            }
            catch { return false; }
        }

        private static int RunToolProcess(string fileName, string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return -1;
            p.WaitForExit(8000);
            return p.ExitCode;
        }

        private static string RunToolCapture(string fileName, string arguments)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return string.Empty;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return output;
        }
    }
}
