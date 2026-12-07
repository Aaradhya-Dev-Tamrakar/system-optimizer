# =====================================================================
# WinGovernor - Windows Services Optimization Script
# =====================================================================

# Check if running as Administrator
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "[!] Administrator privileges are required to configure Windows services." -ForegroundColor Red
    Write-Host "    Please right-click 'Run-Optimization.bat' and select 'Run as administrator'." -ForegroundColor Yellow
    exit 1
}

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "   Starting Windows Background Services Optimization      " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan

# 1. KEEP / ENSURE AUTOMATIC
$autoServices = @(
    "chromoting",                          # Chrome Remote Desktop (User explicitly requested Auto)
    "ASMSvc",                              # Acer System Monitor (ws://127.0.0.1:46760 required by Acer Sense)
    "AcerServiceSvc",                      # Acer Service Wrapper (https://localhost:15152 required by Acer Sense)
    "ipfsvc"                               # Intel Innovation Platform Framework thermal service (paired with ipfumdf)
)

# 2. DISABLE (Pure Telemetry, Analytics, Killer Suite, AICO Parallax & System Usage Report)
$disableServices = @(
    "IntelCollectorService",               # Intel Collector Telemetry
    "IntelTelemetryAgent",                 # Intel Telemetry Agent
    "Killer Network Service",              # Launches Killer Performance Suite & KillerTray
    "Killer Analytics Service",            # Killer Analytics Telemetry
    "Killer Provider Data Helper Service", # Killer Provider Telemetry
    "Intel Network Helper Service",        # Intel Network Helper
    "ESRV_SVC_QUEENCREEK",                 # Intel Energy / System Usage Report service (esrv.exe)
    "USER_ESRV_SVC_QUEENCREEK",            # User Energy / Usage Report service
    "SystemUsageReportSvc_QUEENCREEK",     # System Usage Report Service
    "Intel(R) SUR QC SAM",                 # Intel Software Asset Manager / SUR
    "AICO_svc",                            # Acer AICO Parallax Wallpaper & AC2S AI daemon (250 MB OpenVINO/ONNX stack)
    "AcerDeviceEnablingServiceV2",         # ADESv2 OOBE/privacy consent service (127.0.0.1:51779)
    "AcerDIAgentSvis",                     # Acer Device Info Cloud Run telemetry agent (127.0.0.1:4449)
    "dptftcs"                              # Intel DTT Telemetry Collection Service (separate from ipfumdf/ipfsvc thermal engine)
)

# 3. SET TO MANUAL (Heavy Background Updaters, OEM Bloat & On-Demand Dev Daemons)
$manualServices = @(
    "DSAService",                          # Intel Driver & Support Assistant (~111MB RAM)
    "DSAUpdateService",                    # Intel DSA Updater
    "AcerCCAgentSvis",                     # Acer Care Center
    "AcerEZSvc",                           # Acer Experience Zone
    "PresentMonSharedService",             # PresentMon frame capture
    "edgeupdate",                          # Edge background updater
    "IntelGraphicsSoftwareService",        # Intel Graphics Software UI broker (settings persist in driver)
    "TieringEngineService",                # Storage Tiers Management (unnecessary on pure NVMe)
    "mosquitto",                           # Local MQTT broker (was bound to 0.0.0.0:1883)
    "EEsof EDA License Server"             # Leftover Keysight license server if present
)

function Update-ServiceConfig {
    param (
        [string]$ServiceName,
        [string]$TargetStartupType,
        [bool]$StopIfRunning = $true
    )

    $svc = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $svc) {
        $svc = Get-Service -Name "$ServiceName*" -ErrorAction SilentlyContinue | Select-Object -First 1
    }

    if ($svc) {
        try {
            Set-Service -Name $svc.Name -StartupType $TargetStartupType -ErrorAction Stop
            Write-Host ("[OK] {0,-35} -> Startup set to {1}" -f $svc.Name, $TargetStartupType) -ForegroundColor Green

            if ($StopIfRunning -and $svc.Status -eq 'Running' -and $TargetStartupType -ne 'Automatic') {
                Stop-Service -Name $svc.Name -Force -ErrorAction SilentlyContinue
                Write-Host ("     Stopped active process for {0}" -f $svc.Name) -ForegroundColor Yellow
            }
        }
        catch {
            Write-Host ("[FAIL] Could not update {0}: {1}" -f $svc.Name, $_.Exception.Message) -ForegroundColor Red
        }
    } else {
        Write-Host ("[SKIP] Service '{0}' not found on this system." -f $ServiceName) -ForegroundColor DarkGray
    }
}

Write-Host "`n[1/3] Ensuring Keep-Alive Services (Automatic)..." -ForegroundColor White
foreach ($s in $autoServices) {
    Update-ServiceConfig -ServiceName $s -TargetStartupType "Automatic" -StopIfRunning $false
}

Write-Host "`n[2/3] Disabling Telemetry & Tracking Services..." -ForegroundColor White
foreach ($s in $disableServices) {
    Update-ServiceConfig -ServiceName $s -TargetStartupType "Disabled" -StopIfRunning $true
}

Write-Host "`n[3/3] Setting OEM Bloat & Updaters to Manual..." -ForegroundColor White
foreach ($s in $manualServices) {
    Update-ServiceConfig -ServiceName $s -TargetStartupType "Manual" -StopIfRunning $true
}

# Handle dynamic Google Updater & Google Play Games Services if present
Get-Service -Name "GoogleUpdater*", "GooglePlayGamesServices*" -ErrorAction SilentlyContinue | ForEach-Object {
    Update-ServiceConfig -ServiceName $_.Name -TargetStartupType "Manual" -StopIfRunning $true
}

Write-Host "`n[4/6] Terminating lingering background worker processes..." -ForegroundColor White
$processesToKill = @(
    "KillerTray", "KillerNetworkService", "esrv", "esrv_svc", "SurSvc",
    "IntelSoftwareAssetManagerService", "IntelNetworkHelperService",
    "AICO Parallax Wallpaper", "AICO AC2S", "ADESv2Svc", "AcerDIAgent",
    "GooglePlayGamesServices", "GooglePlayGamesServicesOverlay", "mosquitto"
)
foreach ($p in $processesToKill) {
    $running = Get-Process -Name $p -ErrorAction SilentlyContinue
    if ($running) {
        $running | Stop-Process -Force -ErrorAction SilentlyContinue
        Write-Host ("     Killed active process: {0}" -f $p) -ForegroundColor Yellow
    }
}

Write-Host "`n[5/6] Applying Scheduler, MMCSS, Wi-Fi 7 & Balanced AC Idle Tuning..." -ForegroundColor White
try {
    Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\PriorityControl" -Name "Win32PrioritySeparation" -Value 0x26 -Type DWord
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio" -Name "Scheduling Category" -Value "High" -Type String
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio" -Name "SFIO Priority" -Value "High" -Type String
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games" -Name "Scheduling Category" -Value "High" -Type String
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games" -Name "SFIO Priority" -Value "High" -Type String
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games" -Name "Priority" -Value 6 -Type DWord
    New-Item -Path "HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\kernel" -Force | Out-Null
    Set-ItemProperty -Path "HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\kernel" -Name "GlobalTimerResolutionRequests" -Value 1 -Type DWord
    Write-Host "[OK] Scheduler (0x26), MMCSS Audio/Games (High), GlobalTimerResolutionRequests = 1" -ForegroundColor Green
}
catch {
    Write-Host "[WARN] Scheduler/MMCSS tuning failed: $($_.Exception.Message)" -ForegroundColor Yellow
}

Get-NetAdapter | Where-Object Status -eq 'Up' | ForEach-Object {
    try {
        Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword "*PacketCoalescing" -RegistryValue 0 -NoRestart -ErrorAction SilentlyContinue
        Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword "MIMOPowerSaveMode" -RegistryValue 3 -NoRestart -ErrorAction SilentlyContinue
        Set-NetAdapterAdvancedProperty -Name $_.Name -RegistryKeyword "ThroughputBoosterEnabled" -RegistryValue 1 -NoRestart -ErrorAction SilentlyContinue
        Write-Host "[OK] Wi-Fi low-latency applied on adapter: $($_.Name)" -ForegroundColor Green
    }
    catch {
        Write-Host "[WARN] Wi-Fi tuning skipped on $($_.Name): $($_.Exception.Message)" -ForegroundColor Yellow
    }
}

try {
    & powercfg.exe /setacvalueindex SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 5 | Out-Null
    & powercfg.exe /setactive SCHEME_CURRENT | Out-Null
    Write-Host "[OK] Balanced AC minimum processor state set to 5% (from 80%)" -ForegroundColor Green
}
catch {
    Write-Host "[WARN] PowerCfg AC idle tuning failed: $($_.Exception.Message)" -ForegroundColor Yellow
}

Write-Host "`n[6/6] Pruning stale ClaudeCooldown_* tasks & disabling telemetry tasks..." -ForegroundColor White
Get-ScheduledTask -TaskName "ClaudeCooldown_*" -ErrorAction SilentlyContinue | ForEach-Object {
    try {
        Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false -ErrorAction Stop
        Write-Host ("     Pruned stale task: {0}" -f $_.TaskName) -ForegroundColor Yellow
    }
    catch {}
}

$telemetryTaskPatterns = @(
    @{ Path = "\Microsoft\Office\"; Name = "OfficeTelemetryAgentFallBack2016" },
    @{ Path = "\Microsoft\Office\"; Name = "OfficeTelemetryAgentLogOn2016" },
    @{ Path = "\GoogleUserPEH\"; Name = "RunPlatformExperienceHelper*" },
    @{ Path = "\"; Name = "OneDrive Reporting Task*" },
    @{ Path = "\SoftLanding\*"; Name = "*" }
)
foreach ($entry in $telemetryTaskPatterns) {
    Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
        $_.TaskPath -like $entry.Path -and $_.TaskName -like $entry.Name -and $_.State -ne 'Disabled'
    } | ForEach-Object {
        try {
            Disable-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -ErrorAction Stop | Out-Null
            Write-Host ("     Disabled telemetry task: {0}{1}" -f $_.TaskPath, $_.TaskName) -ForegroundColor Yellow
        }
        catch {}
    }
}

Write-Host "`n==========================================================" -ForegroundColor Cyan
Write-Host "   Optimization Complete! Unwanted autostarts disabled.   " -ForegroundColor Green
Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "`nPress any key to close..."
$null = $Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown")
