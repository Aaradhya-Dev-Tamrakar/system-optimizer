# System Diagnostics & Optimization Log

**Date:** September 12, 2026  
**Target Machine:** Acer Swift SFG16-72 (Intel Core Ultra 7 155H, 16 Cores / 22 Threads, 16 GB LPDDR5x)  
**Display:** 16-inch 3.2K OLED 120Hz (16:10)  
**GPU:** Intel(R) Arc(TM) Graphics (Xe-LPG, Driver 32.0.101.8991)

---

## 1. Process & High-CPU Troubleshooting (`dllhost.exe`)
* **Incident:** `dllhost.exe` (PID 4972, COM Surrogate) was consuming >300 seconds of CPU time, causing continuous high fan noise.
* **Resolution:** Terminated via Winaero Tweaker context menu shortcut `Kill not responding tasks` (`taskkill /f /fi "status eq not responding"`).
* **Root Cause Analysis:** A hung/deadlocked media thumbnail decoder or shell extension inside COM Surrogate. Explained mechanics of thumbnail generation, cache corruption, and isolation from `explorer.exe`.

---

## 2. Storage & File System Audit
* **Storage Sense:** Audited current configuration. Confirmed `Automatic User content cleanup` is disabled to prevent cloud-dehydration of local OneDrive desktop files and unintended `Downloads` directory pruning.
* **SSD Optimization (TRIM):** Verified all partitions (C:, D:, E:, F: Dev Drive) are detected as Solid State Drives with native TRIM enabled (`DisableDeleteNotify = 0` on both NTFS and ReFS). Weekly scheduled re-trim is active.

---

## 3. OLED & Display Optimization
* **Desktop Profile:** Pure black `#000000` wallpaper + auto-hiding taskbar. 
  * Pixels physically power off (0 Watts).
  * Eliminates OLED burn-in risk from static taskbar elements.
  * Near-zero Desktop Window Manager (`dwm.exe`) rendering overhead.
* **Gaming Resolution:** Configured to `1680 x 1050 @ 120Hz`:
  * Matches native 16:10 panel aspect ratio perfectly (no stretching or letterboxing).
  * ~73% reduction in pixel rendering load compared to native 3.2K (6.4M -> 1.76M pixels), allowing high frame rates on Intel Arc integrated graphics with sub-millisecond OLED motion clarity.
* **Intel Graphics Software Tuning:**
  * `Frame Synchronization`: Smart VSync enabled.
  * `Low Latency Mode`: On + Boost.
  * `Color Depth`: 10 bits per color (1.07B colors, RGB Full Range).
  * `Panel Self Refresh`: On.
  * `Display Power Saving Technology (DPST)`: Calibrated to prevent contrast/gamma shifts on OLED.

---

## 4. Background Services & Startup Pruning
* **Startup Apps:** Disabled 19 resource-heavy background agents (Docker Desktop, Ollama, Steam, Discord, Opera GX Assistant, Canva Agent, Lively Wallpaper, etc.).
* **Boot Performance:** Achieved a clean **4.8s Last BIOS Time**.
* **AI Tooling & MCP Server Audit:** Verified background `node.exe` and `python.exe` processes belong to idle Antigravity/MCP plugins (`lm-studio`, `sequential-thinking`, `drawio`, `shadcn`, `filesystem`, `super-nlm`, `notebooklm`), all operating silently at 0.0% CPU.

---

## 5. Developer Environment Caches Relocation (Dev Drive `F:`)
* **npm Global Cache:** Relocated to ReFS Dev Drive:
  ```powershell
  npm config set cache F:\.npm-cache --global
  ```
* **Python (`uv` & `pip`) Caches:** Permanently configured in Windows User environment variables:
  ```powershell
  [System.Environment]::SetEnvironmentVariable('UV_CACHE_DIR', 'F:\.uv-cache', 'User')
  [System.Environment]::SetEnvironmentVariable('PIP_CACHE_DIR', 'F:\.pip-cache', 'User')
  ```
  Verified entries in `HKCU:\Environment`.

---

## 6. Battery Longevity
* Enabled Acer Care Center / Acer Sense **80% Battery Charge Limit** (Optimized Battery Protection) to prevent battery swelling and cell degradation while running connected to AC power.

---

## 7. Native Tooling De-Duplication & Redundancy Audit
* **De-Duplication Strategy:** Audited NovaOptimizer codebase against Windows 11 default factory applications and Acer OEM software (`Acer Sense`) to eliminate redundant feature overlap and maintain a zero-overhead footprint.
* **Pruned Redundancies:**
  * **Acer Hardware Fan Control:** Removed internal WMI ACPI fan profile hooks and UI controls. Hardware thermal curves, cooling mode transitions (Quiet, Balanced, Performance), and keyboard shortcuts are delegated exclusively to factory **Acer Sense**.
  * **Pomodoro Focus Timer:** Removed embedded countdown strip and timer loops from Turbo Boost, delegating focus sessions to the factory **Windows Clock ("Focus Sessions")** application (native Spotify integration, break alerts, and Do Not Disturb linking).
  * **Startup Apps Auditor:** Removed third-party startup program registry enumeration and deletion grid. Startup program impact and toggling remain handled by the default factory **Windows Task Manager ("Startup apps" tab)** and **Windows Settings**.
  * **Power Plan Tweaking:** Removed Windows power scheme switching (`powercfg`) from all three boost profiles (Game Boost, Work Boost, Study Mode). Acer Swift laptops maintain optimal thermal envelopes, dynamic CPU boost curves, and acoustic fan tables under the native **Balanced** mode even for gaming; overriding schemes with High Performance via `powercfg` caused unnecessary thermal thrashing and conflict with Acer Sense.
  * **Generic Task Manager & Performance Charts:** Removed standard process list and CPU/RAM history graphs, leaving general task monitoring to native **Windows Task Manager (`taskmgr.exe`)**.
* **Retained Core Differentiators:**
  * **NT Kernel Standby List & Working Set Purge** (`NtSetSystemInformation` + Auto-RAM Watchdog).
  * **Turbo Boost Service Suspension** (temporary pausing of `DiagTrack`, `SysMain`, `WSearch`, etc., with one-click restore).
  * **CPU Cooldown & Hog Tamer** (Windows EcoQoS / Efficiency Mode auto-tamer).
  * **Safe Windows Latency Tweaks** (Network Throttling Index, Game DVR, Foreground CPU Priority).
  * **Hung Process Watchdog & Event Log** (`IsHungAppWindow` detection and recovery logging).

---

## 8. Background Services Optimization & Telemetry Debloat
* **Date:** September 13, 2026
* **Target Services:**
  * **Explicitly Preserved (Automatic):**
    * `chromoting` (Chrome Remote Desktop Service) — Retained on `Automatic` to guarantee persistent remote access.
  * **Disabled (Telemetry, Analytics, Killer Suite & Intel SUR):**
    * `IntelCollectorService` (Intel Collector Service) -> `Disabled` & Stopped.
    * `IntelTelemetryAgent` (Intel Telemetry Agent Service) -> `Disabled` & Stopped.
    * `Killer Network Service` (Parent service spawning `KillerTray.exe` / Killer Performance Suite) -> `Disabled` & Stopped.
    * `Killer Analytics Service` (Killer Analytics Telemetry) -> `Disabled` & Stopped.
    * `Killer Provider Data Helper Service` (Killer Provider Telemetry) -> `Disabled` & Stopped.
    * `Intel Network Helper Service` (Intel Network Helper) -> `Disabled` & Stopped.
    * `ESRV_SVC_QUEENCREEK` / `USER_ESRV_SVC_QUEENCREEK` (Energy Server / `esrv.exe` Intel System Usage Report) -> `Disabled` & Stopped.
    * `SystemUsageReportSvc_QUEENCREEK` / `Intel(R) SUR QC SAM` (Intel System Usage Report & Asset Manager) -> `Disabled` & Stopped.
  * **Set to Manual (OEM Bloat & Heavy Updaters):**
    * `DSAService` (Intel Driver & Support Assistant) -> `Manual` & Stopped (freed ~111 MB RAM).
    * `DSAUpdateService` (Intel DSA Updater) -> `Manual` & Stopped.
    * `AcerCCAgentSvis` (Acer Care Center) -> `Manual` (on-demand).
    * `AcerEZSvc` (Acer Experience Zone) -> `Manual` & Stopped.
    * `PresentMonSharedService` (Intel PresentMon frame capture) -> `Manual` & Stopped.
    * `edgeupdate` & `GoogleUpdater*` (Edge and Google background updaters) -> `Manual` & Stopped.
* **Process Terminations:**
    * Killed lingering `KillerTray.exe` (Intel Killer Performance Suite tray app).
    * Killed lingering `esrv.exe` (Intel System Usage Report).
* **Automation Scripts:**
  * `optimize-services.ps1`: Automated PowerShell script to enforce service states and terminate active memory hogs.
  * `Run-Optimization.bat`: One-click elevated wrapper to execute optimization with UAC elevation.
* **NovaOptimizer Application Integration:**
  * Added **Killer Performance Suite**, **Intel System Usage Report (esrv.exe)**, and **OEM Bloat / Updaters** directly to `SystemTweakService.cs` as interactive switches in the GUI ("Startup & Tweaks" view).
  * Added worker processes (`KillerTray`, `KillerNetworkService`, `esrv`, `esrv_svc`, `SurSvc`) to `TurboBoostService.cs` bloat suppression engine so they are automatically cleaned during Game, Work, and Study boost modes.
  * Rebuilt and published updated application binaries to `publish/NovaOptimizer.exe`.
  * **Auto-Tame & Auto-Purge Startup Default**:
    * Configured **Auto-Tame (CPU Hog Tamer)** and **Auto-Purge (Intelligent Memory Watchdog)** to turn ON automatically by default on every startup.
    * Backed by persistent registry storage (`HKCU\Software\NovaOptimizer`) to remember user preferences across sessions.

---

## 9. Windows Security / Defender Startup Notification Audit
* **Date:** September 16, 2026
* **Symptom:** On every restart, a Windows Security toast notification appeared stating:
  > *"Turn on virus protection. Virus protection is turned off. Tap or click to turn on Antivirus Microsoft Defender."*
  Clicking the toast revealed that Windows Security was already green and fully operational.
* **Integrity & Interference Audit:**
  * **NovaOptimizer Codebase & Scripts:** Verified that neither `NovaOptimizer`, `SystemTweakService.cs`, nor `optimize-services.ps1` modify Defender services (`WinDefend`, `SecurityHealthService`, `wscsvc`) or group policies.
  * **Tamper Protection:** Confirmed `(Get-MpComputerStatus).IsTamperProtected` is `True` (kernel-enforced protection prevents third-party processes from silently modifying Defender state).
  * **Real-Time Protection Status:** Confirmed `RealTimeProtectionEnabled = True`, `AntivirusEnabled = True`, and `AMRunningMode = Normal`.
* **Root Cause Analysis (Event Log Inspection):**
  * Inspected `Microsoft-Windows-Windows Defender/Operational` event logs around boot (Event ID 5007 / 1150):
    * `04:43:43 PM`: Defender started engine initialization following a platform update (`InitializingComponentProgress = InitializeMiscConfigLibrary -> PostPlatformUpdate -> LoadingEngine`). During this brief window, `IsServiceRunning` was `0`.
    * Because the machine achieves a ~4.8s fast NVMe/BIOS boot, Windows Explorer and Windows Security Center (`wscsvc` / `SecurityHealthSystray.exe`) loaded before the Defender engine finished loading signatures into memory.
    * Security Center polled status, found the engine not ready yet, and raised the toast notification.
    * `04:43:54 PM` (11 seconds later): Defender completed initialization (`ServiceStartedSuccessfully`), and Event 1150 confirmed *"Endpoint Protection client is up and running in a healthy state"*.
* **Resolution & Remediation:**
  * **Primary Fix:** Refreshed and finalized security intelligence signatures via `Update-MpSignature` to version `1.459.238.0`, resolving the pending `PostPlatformUpdate` delay.
  * **Fallback / UI Cache Fix:** Re-register/reset the Security app package if notification state persists:
    ```powershell
    Get-AppxPackage *SecHealthUI* | Reset-AppxPackage
    ```
  * **Notification Setting:** Optionally silence non-critical informational notifications under *Windows Security -> Virus & threat protection settings -> Manage notifications -> Receive informational notifications (Off)*.

---

## 10. Core Codebase Fixes, Resource Leakage & Security Hardening
* **Date:** September 23, 2026
* **Scope:** Systematic resolution of bugs, memory leaks, concurrency races, and privilege risks across core services.
* **Key Enhancements & Fixes:**
  * **Memory Leaks & Timer Disposal:** Implemented `IDisposable` in `RamOptimizerService` and wired complete disposal for all service timers (`_ramOptimizer`, `_cpuOptimizer`, `_hungWatchdog`, and `MainWindow` timers) on application exit.
  * **Elimination of Fabricated Metrics:** Refactored `RamOptimizerService.DeepCleanRam` to strictly return genuine bytes freed (`0` when already optimal) instead of a synthetic 50 MB fallback value. Updated UI toast banners to display `"System memory & CPU are already in an optimal state"` when no purge is necessary.
  * **Unified System Process Allowlist:** Created `Native/SystemProcessAllowlist.cs` to eliminate divergent, duplicated critical process collections across RAM and CPU optimization services.
  * **Turbo Boost Concurrency Gate:** Added `SemaphoreSlim` synchronization and automated restoration of previous profile services when switching between Game, Work, and Study modes to eliminate orphaned stopped services and state races.
  * **Security Hardening (Auto-Rebuild Gate):** Gated automatic elevated recompilation in `App.xaml.cs` behind explicit `--enable-source-rebuild` or DEBUG builds, mitigating unauthorized execution of modified source files. Dynamically resolve build output binaries instead of relying on a hardcoded legacy framework path.
  * **Unbounded Log Memory Capping:** Capped in-memory log cache in `HungProcessWatchdogService` to the latest 1,000 entries. Removed unused `System.Management` dependency from project and codebase.
  * **Handle Cleanup:** Ensured all `Process` instances retrieved during service suppression in `SystemTweakService` and `TurboBoostService` are properly disposed via `try/finally` blocks.

---

## 11. Rebranding to Win-Governor, Dual Theme Engine & Decoupled Power Architecture
* **Date:** November 3, 2026
* **Scope:** Architectural rebranding to `Win-Governor`, integration of runtime Light / Dark theme engine, standalone Windows Power Plan governance, startup self-healing, and neon icon modernization.
* **Key Enhancements & Architectural Updates:**
  * **Ecosystem Rebranding (`Win-Governor`):** Rebranded project from `NovaOptimizer` to `Win-Governor`. Refactored root namespace, assembly identity, build targets (`WinGovernor.csproj`), build scripts (`Publish-Release.bat`, `Run.bat`, `sync.ps1`), and registration across central ecosystem registry (`schemas/ecosystem.registry.json`).
  * **Backward Compatibility & Data Migration:** Automated one-time migration of existing user registry settings (`HKCU\Software\NovaOptimizer` -> `HKCU\Software\WinGovernor`) and local app data logs (`%LocalAppData%\NovaOptimizer` -> `%LocalAppData%\WinGovernor`).
  * **Dual-Theme Engine (`ThemeService`):** Implemented runtime dynamic theme switching (☀️ / 🌙) in custom window titlebar with immediate in-place resource mutation:
    * **Light Mode:** Canvas `#F0F0F0`, cards `#FFFFFF`, borders `#D4D4D4`, text `#101010`, accent `#007ACC`.
    * **Dark Mode (Monokai Charcoal):** Canvas `#272822`, cards `#1E1F1C`, borders `#3E3D32`, text `#F8F8F2`, accent `#F92672`.
    * Theme preferences persist in HKCU registry and automatically follow Windows system theme on first launch.
  * **Standalone Decoupled Power Plan Governance:** Added `PowerPlanService` wrapping native `powercfg` to discover and switch power plans directly from Turbo Boost view. Power plan switching is strictly decoupled from Game/Work/Study boosts to preserve acoustic thermal fan envelopes and avoid conflicting with factory Acer Sense.
  * **Startup Self-Healing & Stale Binary Elimination:** Resolved boot target obsolescence where Windows logon launched older build targets. On launch, `WinGovernor` checks whether a newer compiled binary exists under project `bin/` or `publish/` outputs and relaunches into the latest build (`TryRelaunchNewestBuild`). `StartupManagerService.MigrateAndHealAutostart()` migrates legacy tasks and ensures `WinGovernor_Autostart` and HKCU Run keys point directly to the current executable.
  * **Modernized Visual Asset:** Generated transparent-alpha high-resolution assets (`icon.png`, `icon-256.png`, `icon-32.png`, multi-resolution `icon.ico`) from high-contrast neon control governor brief.

---

## 12. REA-Backed Deep Laptop Optimization Audit
* **Date:** December 7, 2026
* **Method:** Static artifact analysis via **Reverse Engineer Anything (REA)** paired with live Windows loopback socket, process, service, scheduled task, `powercfg`, and network adapter telemetry on Acer Swift SFG16-72.
* **Key REA Observations:**
  * **`AcerSense 5.0` (`app.asar` — Evidence `ev_6a55553f...` / `AcerServiceWrapper.exe` — Evidence `ev_5b82e54c...`):** Confirmed `AcerSense` relies on `ASMSvc` (`ws://127.0.0.1:46760` / `:46753`) and `AcerServiceSvc` (`WinSW.NET461` launching `AcerService.exe` on `https://localhost:15152`) for battery charge limiting and fan control. `ADESv2Svc` (`127.0.0.1:51779`) handles privacy-policy consent only, while `AcerDIAgentSvis` (`127.0.0.1:4449`) contacts Cloud Run telemetry endpoints (`device-info-prd-...run.app`) and is unreferenced by `AcerSense`.
  * **`AICO_svc` (Evidence `ev_052279d3...`):** Confirmed `AICO Parallax Wallpaper.exe` and `AICO AC2S.exe` bundle ~250 MB of OpenVINO/ONNX/DirectML/OpenCV parallax & face-tracking models running continuously despite the pure `#000000` OLED wallpaper, with zero thermal or battery dependencies.
  * **`dptftcs` vs `ipfsvc` / `ipfumdf` (Evidence `ev_6c664507...` & `dtt_sw.inf`):** Separated the real Intel Dynamic Tuning thermal engine (`ipfumdf.dll` UMDF + `ipfsvc`) from `dptftcs` (`dptftcs.dll` — `"Telemetry Collection Service v9"`).
  * **`IntelGraphicsSoftware.Service.dll` (Evidence `ev_0e07eaa3...`):** Verified `.NET 10.0` assembly (`103` types, `325` methods, `0` P/Invoke imports) acts solely as an on-demand named-pipe UI broker spawning `PresentMonService.exe`; moving `IntelGraphicsSoftwareService` to `Manual` preserves driver-persisted Smart VSync, Low Latency, 10-bit RGB, and PSR settings.
  * **`DtsApo4Service` (`dts_apo4_oem_config_10251735.xml`):** Confirmed `"100% CPU Offload"` and 230 Hz high-pass speaker protection filter; preserved `DtsApo4Service` and added `audiodg` + `wudfhost` to `SystemProcessAllowlist.cs`.
* **Deep Optimizations Implemented:**
  * **Services & Bloat (`SystemTweakService.cs` + `optimize-services.ps1`):** Added wildcard pattern service matching (`GooglePlayGamesServices*`, `GoogleUpdater*`) plus reversible toggles for `AcerTelemetryAndAico`, `IntelDttTelemetryAndIgs`, `UpdatersPlayGamesTiering`, and `LabDaemonsOnDemand` (`mosquitto` off `0.0.0.0:1883` + orphaned EDA cleanup if present).
  * **Scheduler, MMCSS, Wi-Fi 7 & Meteor Lake AC Idle:** Added `SchedulerMmcssLatency` (`Win32PrioritySeparation = 0x26`, MMCSS `Audio`/`Games = High`, `GlobalTimerResolutionRequests = 1`), `WifiLowLatency` (`*PacketCoalescing = 0`, `MIMOPowerSaveMode = 3 / No SMPS`, `ThroughputBoosterEnabled = 1`), and `MeteorLakeAcIdleEfficiency` (`PROCTHROTTLEMIN` AC 80% -> 5%).
  * **Turbo Boost & UI Integrity:** Added `AICO Parallax Wallpaper`, `AICO AC2S`, `GooglePlayGamesServices`, and `AcerDIAgent` to `TurboBoostService.BloatProcessNames`; guarded `StartupAndTweaksView` against rebinding triggers and verified elevation errors on batch apply/revert.
  * **Scheduled Tasks (`optimize-services.ps1`):** Pruned expired `ClaudeCooldown_*` tasks and disabled Office/GooglePEH/OneDrive-Reporting/SoftLanding telemetry tasks while retaining browser and Zoom security updaters.



