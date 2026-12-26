<#
.SYNOPSIS
Captures a sanitized, read-only Windows state snapshot for WinGovernor recovery and compatibility validation.

.DESCRIPTION
Inspects host OS/hardware/drivers, WinGovernor installation and ACL integrity, shortcuts, scheduled tasks,
registry tweaks, recovery records, paused services, active power scheme, and runtime log counts.
Uses only built-in Windows PowerShell 5.1 cmdlets and omits usernames, computer names, SIDs, MACs,
serial numbers, and TelemetryInstallId values.

.PARAMETER OutputPath
Optional path to write BOM-less UTF-8 JSON. If omitted, writes JSON to stdout.

.PARAMETER Label
Snapshot stage label (e.g., baseline, mutated, post-restore, post-recovery, post-reboot, checkpoint).

.PARAMETER DiagnosticsExe
Optional path to WinGovernor.Diagnostics.exe to capture memory and hang JSON payloads.
#>
[CmdletBinding()]
param(
    [string]$OutputPath = "",
    [string]$Label = "snapshot",
    [string]$DiagnosticsExe = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function ConvertTo-SanitizedPath {
    param([AllowNull()][object]$Value)

    if ($null -eq $Value) { return $null }
    $text = [string]$Value
    if ([string]::IsNullOrWhiteSpace($text)) { return $text }

    $replacements = @(
        @{ Raw = $env:LOCALAPPDATA; Placeholder = "<LOCALAPPDATA>" },
        @{ Raw = $env:APPDATA; Placeholder = "<APPDATA>" },
        @{ Raw = $env:USERPROFILE; Placeholder = "<USERPROFILE>" },
        @{ Raw = [Environment]::GetFolderPath("ProgramFiles"); Placeholder = "<PROGRAMFILES>" },
        @{ Raw = [Environment]::GetFolderPath("ProgramFilesX86"); Placeholder = "<PROGRAMFILESX86>" }
    )

    foreach ($item in $replacements) {
        if (-not [string]::IsNullOrEmpty($item.Raw)) {
            $pattern = [regex]::Escape($item.Raw)
            $text = [regex]::Replace($text, $pattern, $item.Placeholder, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        }
    }

    $text = [regex]::Replace($text, '[A-Za-z]:\\Users\\[^\\/"\s]+', '<USERPROFILE>')
    $text = [regex]::Replace($text, '/(?:Users|home)/[^/\s"]+', '<USERPROFILE>')
    return $text
}

function Get-RegistryValueSafe {
    param(
        [string]$Hive,
        [string]$SubKeyPath,
        [string]$ValueName
    )

    try {
        $baseKey = if ($Hive -eq "HKCU") {
            [Microsoft.Win32.Registry]::CurrentUser
        }
        else {
            [Microsoft.Win32.Registry]::LocalMachine
        }
        $key = $baseKey.OpenSubKey($SubKeyPath, $false)
        if ($null -eq $key) { return $null }
        try {
            $val = $key.GetValue($ValueName, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            if ($val -is [string]) {
                return (ConvertTo-SanitizedPath -Value $val)
            }
            return $val
        }
        finally {
            $key.Dispose()
        }
    }
    catch {
        return $null
    }
}

function Test-ProtectedPathSafe {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    try {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            return $false
        }

        $trusted = @(
            "S-1-5-32-544",
            "S-1-5-18",
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"
        )
        $modifyRights = 0x500D0156
        $acl = Get-Acl -LiteralPath $Path
        $ownerSid = $acl.GetOwner([System.Security.Principal.SecurityIdentifier]).Value
        if ($ownerSid -notin $trusted) { return $false }

        foreach ($rule in $acl.GetAccessRules($true, $true, [System.Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq [System.Security.AccessControl.AccessControlType]::Allow -and
                ($rule.PropagationFlags -band [System.Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0 -and
                (([int]$rule.FileSystemRights) -band $modifyRights) -ne 0 -and
                ($rule.IdentityReference.Value -notin $trusted)) {
                return $false
            }
        }
        return $true
    }
    catch {
        return $false
    }
}

function Get-HostProfile {
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem
    $bios = Get-CimInstance -ClassName Win32_BIOS
    $cpu = Get-CimInstance -ClassName Win32_Processor | Select-Object -First 1

    $ubr = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SOFTWARE\Microsoft\Windows NT\CurrentVersion" -ValueName "UBR"
    $arch = if ([Environment]::Is64BitOperatingSystem) {
        if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "x64" }
    }
    else {
        "x86"
    }

    $fingerprint = ("{0} {1} {2}" -f $cs.Manufacturer, $cs.Model, $bios.SMBIOSBIOSVersion)
    $isVm = $false
    $vmVendor = "Physical"
    if ($fingerprint -match 'VirtualBox|innotek|VBOX') {
        $isVm = $true; $vmVendor = "VirtualBox"
    }
    elseif ($fingerprint -match 'VMware') {
        $isVm = $true; $vmVendor = "VMware"
    }
    elseif ($fingerprint -match 'Virtual Machine|Hyper-V') {
        $isVm = $true; $vmVendor = "Microsoft Hyper-V"
    }
    elseif ($fingerprint -match 'QEMU|Bochs|KVM') {
        $isVm = $true; $vmVendor = "QEMU/KVM"
    }
    elseif ($fingerprint -match 'Xen') {
        $isVm = $true; $vmVendor = "Xen"
    }
    elseif ($fingerprint -match 'Parallels') {
        $isVm = $true; $vmVendor = "Parallels"
    }

    $powerSource = "Unknown"
    try {
        $batteries = @(Get-CimInstance -ClassName Win32_Battery -ErrorAction SilentlyContinue)
        if ($batteries.Count -eq 0) {
            $powerSource = "AC"
        }
        else {
            $status = [int]$batteries[0].BatteryStatus
            if ($status -in @(2, 6, 7, 8, 9)) { $powerSource = "AC" }
            elseif ($status -in @(1, 3, 4, 5, 11)) { $powerSource = "DC" }
        }
    }
    catch {
        $powerSource = "Unknown"
    }

    $drivers = @()
    try {
        $rawDrivers = @(Get-CimInstance -ClassName Win32_PnPSignedDriver -ErrorAction SilentlyContinue | Where-Object {
            $_.DeviceClass -in @("Display", "Net") -or
            ($_.DeviceName -and $_.DeviceName -match 'Intel.*(Dynamic Tuning|Thermal|Platform Framework|DTT|IPF)')
        })
        foreach ($drv in $rawDrivers) {
            if ([string]::IsNullOrWhiteSpace($drv.DeviceName)) { continue }
            $drvDate = $null
            if ($null -ne $drv.DriverDate) {
                try { $drvDate = ([datetime]$drv.DriverDate).ToString("yyyy-MM-dd") } catch { $drvDate = $null }
            }
            $drivers += [pscustomobject]@{
                deviceClass   = [string]$drv.DeviceClass
                deviceName    = [string]$drv.DeviceName
                driverVersion = if ($drv.DriverVersion) { [string]$drv.DriverVersion } else { $null }
                driverDate    = $drvDate
            }
        }
        $drivers = @($drivers | Sort-Object deviceClass, deviceName, driverVersion -Unique)
    }
    catch {
        $drivers = @()
    }

    return [ordered]@{
        osCaption   = [string]$os.Caption
        osVersion   = [string]$os.Version
        osBuild     = [string]$os.BuildNumber
        osUbr       = $ubr
        architecture = $arch
        isVm        = $isVm
        vmVendor    = $vmVendor
        cpuName     = if ($cpu) { ([string]$cpu.Name).Trim() } else { $null }
        totalRamMb  = [int][Math]::Round(([double]$cs.TotalPhysicalMemory) / 1MB)
        powerSource = $powerSource
        drivers     = $drivers
    }
}

function Get-ScheduledTaskSnapshot {
    param([string]$TaskName)

    try {
        $task = Get-ScheduledTask -TaskName $TaskName -TaskPath "\" -ErrorAction Stop
        $action = $task.Actions | Select-Object -First 1
        return [ordered]@{
            exists           = $true
            enabled          = [bool]$task.Settings.Enabled
            execute          = if ($action -and $action.Execute) { ConvertTo-SanitizedPath -Value ([string]$action.Execute).Trim('"') } else { $null }
            arguments        = if ($action -and $action.Arguments) { [string]$action.Arguments } else { $null }
            workingDirectory = if ($action -and $action.WorkingDirectory) { ConvertTo-SanitizedPath -Value ([string]$action.WorkingDirectory) } else { $null }
        }
    }
    catch {
        return [ordered]@{
            exists           = $false
            enabled          = $false
            execute          = $null
            arguments        = $null
            workingDirectory = $null
        }
    }
}

function Get-InstallState {
    $programFiles = [Environment]::GetFolderPath("ProgramFiles")
    $installDir = Join-Path $programFiles "WinGovernor"
    $exePath = Join-Path $installDir "WinGovernor.exe"
    $exeExists = Test-Path -LiteralPath $exePath

    $fileVersion = $null
    $sha256 = $null
    $aclProtected = $null
    if ($exeExists) {
        try {
            $vi = (Get-Item -LiteralPath $exePath).VersionInfo
            $fileVersion = if ($vi.FilePrivatePart -gt 0) {
                "{0}.{1}.{2}.{3}" -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart, $vi.FilePrivatePart
            }
            else {
                "{0}.{1}.{2}" -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart
            }
        }
        catch { $fileVersion = $null }

        try {
            $sha256 = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        catch { $sha256 = $null }

        $aclProtected = (Test-ProtectedPathSafe -Path $programFiles) -and
            (Test-ProtectedPathSafe -Path $installDir) -and
            (Test-ProtectedPathSafe -Path $exePath)
    }

    $staleFiles = @()
    if (Test-Path -LiteralPath $installDir) {
        $staleFiles = @(Get-ChildItem -LiteralPath $installDir -Force -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Extension -in @(".new", ".bak", ".old") } |
            Select-Object -ExpandProperty Name |
            Sort-Object)
    }

    $uninstallEntry = $null
    $uninstallSubKey = "SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGovernor"
    try {
        $ukey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($uninstallSubKey, $false)
        if ($null -ne $ukey) {
            try {
                $uninstallEntry = [ordered]@{}
                foreach ($name in ($ukey.GetValueNames() | Sort-Object)) {
                    $raw = $ukey.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                    if ($raw -is [string]) {
                        $uninstallEntry[$name] = ConvertTo-SanitizedPath -Value $raw
                    }
                    else {
                        $uninstallEntry[$name] = $raw
                    }
                }
            }
            finally {
                $ukey.Dispose()
            }
        }
    }
    catch {
        $uninstallEntry = $null
    }

    $shortcuts = @()
    $shortcutLocations = @(
        @{ Scope = "CommonPrograms"; Dir = [Environment]::GetFolderPath("CommonPrograms") },
        @{ Scope = "Programs"; Dir = [Environment]::GetFolderPath("Programs") },
        @{ Scope = "Desktop"; Dir = [Environment]::GetFolderPath("Desktop") },
        @{ Scope = "CommonDesktop"; Dir = [Environment]::GetFolderPath("CommonDesktopDirectory") },
        @{ Scope = "TaskBar"; Dir = (Join-Path $env:APPDATA "Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar") }
    )
    try {
        $shell = New-Object -ComObject WScript.Shell
        foreach ($loc in $shortcutLocations) {
            if ([string]::IsNullOrEmpty($loc.Dir) -or -not (Test-Path -LiteralPath $loc.Dir)) { continue }
            $lnkFiles = @(Get-ChildItem -LiteralPath $loc.Dir -Filter "*.lnk" -File -ErrorAction SilentlyContinue)
            foreach ($file in $lnkFiles) {
                try {
                    $sc = $shell.CreateShortcut($file.FullName)
                    if ($sc.TargetPath -match 'WinGovernor\.exe$' -or $file.Name -eq "WinGovernor.lnk") {
                        $shortcuts += [pscustomobject]@{
                            scope  = $loc.Scope
                            name   = $file.Name
                            target = ConvertTo-SanitizedPath -Value $sc.TargetPath
                        }
                    }
                }
                catch { }
            }
        }
        $shortcuts = @($shortcuts | Sort-Object scope, name, target)
    }
    catch {
        $shortcuts = @()
    }

    $scheduledTasks = [ordered]@{
        WinGovernor_Autostart   = Get-ScheduledTaskSnapshot -TaskName "WinGovernor_Autostart"
        NovaOptimizer_Autostart = Get-ScheduledTaskSnapshot -TaskName "NovaOptimizer_Autostart"
    }

    $runKeyPath = "Software\Microsoft\Windows\CurrentVersion\Run"
    $legacyRunEntries = [ordered]@{
        WinGovernor   = Get-RegistryValueSafe -Hive "HKCU" -SubKeyPath $runKeyPath -ValueName "WinGovernor"
        NovaOptimizer = Get-RegistryValueSafe -Hive "HKCU" -SubKeyPath $runKeyPath -ValueName "NovaOptimizer"
    }

    return [ordered]@{
        installDir       = "<PROGRAMFILES>\WinGovernor"
        exeExists        = $exeExists
        fileVersion      = $fileVersion
        sha256           = $sha256
        aclProtected     = $aclProtected
        staleFiles       = $staleFiles
        uninstallEntry   = $uninstallEntry
        shortcuts        = $shortcuts
        scheduledTasks   = $scheduledTasks
        legacyRunEntries = $legacyRunEntries
    }
}

function Get-RegistryState {
    $multimedia = "SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile"
    $networkClass = "SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}"

    $wifiAdapters = @()
    try {
        $classKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($networkClass, $false)
        if ($null -ne $classKey) {
            try {
                foreach ($subName in ($classKey.GetSubKeyNames() | Sort-Object)) {
                    $parsed = 0
                    if (-not [int]::TryParse($subName, [ref]$parsed)) { continue }
                    $adapterKey = $classKey.OpenSubKey($subName, $false)
                    if ($null -eq $adapterKey) { continue }
                    try {
                        $pc = $adapterKey.GetValue("*PacketCoalescing", $null)
                        $mimo = $adapterKey.GetValue("MIMOPowerSaveMode", $null)
                        $tb = $adapterKey.GetValue("ThroughputBoosterEnabled", $null)
                        if ($null -ne $pc -and $null -ne $mimo -and $null -ne $tb) {
                            $wifiAdapters += [ordered]@{
                                adapterIndex             = $subName
                                packetCoalescing         = [string]$pc
                                mimoPowerSaveMode        = [string]$mimo
                                throughputBoosterEnabled = [string]$tb
                            }
                        }
                    }
                    finally {
                        $adapterKey.Dispose()
                    }
                }
            }
            finally {
                $classKey.Dispose()
            }
        }
    }
    catch {
        $wifiAdapters = @()
    }

    $tweaks = [ordered]@{
        GameDVR = [ordered]@{
            GameDVR_Enabled = Get-RegistryValueSafe -Hive "HKCU" -SubKeyPath "System\GameConfigStore" -ValueName "GameDVR_Enabled"
            AllowGameDVR    = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SOFTWARE\Policies\Microsoft\Windows\GameDVR" -ValueName "AllowGameDVR"
        }
        NetworkThrottling = [ordered]@{
            NetworkThrottlingIndex = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath $multimedia -ValueName "NetworkThrottlingIndex"
        }
        SystemResponsiveness = [ordered]@{
            SystemResponsiveness = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath $multimedia -ValueName "SystemResponsiveness"
        }
        Telemetry = [ordered]@{
            AllowTelemetry = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SOFTWARE\Policies\Microsoft\Windows\DataCollection" -ValueName "AllowTelemetry"
        }
        SchedulerMmcssLatency = [ordered]@{
            Win32PrioritySeparation       = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SYSTEM\CurrentControlSet\Control\PriorityControl" -ValueName "Win32PrioritySeparation"
            AudioSchedulingCategory       = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($multimedia + "\Tasks\Audio") -ValueName "Scheduling Category"
            AudioSfioPriority             = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($multimedia + "\Tasks\Audio") -ValueName "SFIO Priority"
            GamesSchedulingCategory       = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($multimedia + "\Tasks\Games") -ValueName "Scheduling Category"
            GamesSfioPriority             = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($multimedia + "\Tasks\Games") -ValueName "SFIO Priority"
            GamesPriority                 = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($multimedia + "\Tasks\Games") -ValueName "Priority"
            GlobalTimerResolutionRequests = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SYSTEM\CurrentControlSet\Control\Session Manager\kernel" -ValueName "GlobalTimerResolutionRequests"
        }
        WifiAdapters = $wifiAdapters
    }

    $originalsKeys = @()
    try {
        $origKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\WinGovernor\Originals", $false)
        if ($null -ne $origKey) {
            try { $originalsKeys = @($origKey.GetValueNames() | Sort-Object) }
            finally { $origKey.Dispose() }
        }
    }
    catch { $originalsKeys = @() }

    $pausedServices = @()
    $rawPaused = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SOFTWARE\WinGovernor" -ValueName "PausedServices"
    if ($null -ne $rawPaused) {
        $pausedServices = @($rawPaused | ForEach-Object { [string]$_ } | Sort-Object -Unique)
    }

    $canary = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath "SOFTWARE\WinGovernor" -ValueName "ValidationCanary"

    $hkcuValues = [ordered]@{}
    $installIdPresent = $false
    try {
        $appKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Software\WinGovernor", $false)
        if ($null -ne $appKey) {
            try {
                foreach ($name in ($appKey.GetValueNames() | Sort-Object)) {
                    $val = $appKey.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                    if ($name -eq "TelemetryInstallId") {
                        $installIdPresent = -not [string]::IsNullOrWhiteSpace([string]$val)
                        continue
                    }
                    if ($val -is [string]) {
                        $hkcuValues[$name] = ConvertTo-SanitizedPath -Value $val
                    }
                    else {
                        $hkcuValues[$name] = $val
                    }
                }
            }
            finally {
                $appKey.Dispose()
            }
        }
    }
    catch {
        $hkcuValues = [ordered]@{}
    }

    return [ordered]@{
        tweaks          = $tweaks
        winGovernorHklm = [ordered]@{
            originalsKeys    = $originalsKeys
            pausedServices   = $pausedServices
            validationCanary = $canary
        }
        winGovernorHkcu = [ordered]@{
            telemetryInstallIdPresent = $installIdPresent
            values                    = $hkcuValues
        }
    }
}

function Get-ServicesState {
    $servicesRoot = "SYSTEM\CurrentControlSet\Services"
    $boostServices = @(
        "DiagTrack", "SysMain", "WSearch", "WerSvc", "MapsBroker", "PcaSvc",
        "DPS", "XblAuthManager", "XboxGipSvc", "XboxNetApiSvc", "BITS", "DoSvc"
    )
    $exactTweakServices = @(
        "Killer Network Service", "Killer Analytics Service", "Killer Provider Data Helper Service",
        "Intel Network Helper Service", "ESRV_SVC_QUEENCREEK", "USER_ESRV_SVC_QUEENCREEK",
        "SystemUsageReportSvc_QUEENCREEK", "Intel(R) SUR QC SAM", "IntelCollectorService",
        "IntelTelemetryAgent", "DSAService", "DSAUpdateService", "AcerCCAgentSvis",
        "AcerEZSvc", "PresentMonSharedService", "AICO_svc", "AcerDeviceEnablingServiceV2",
        "AcerDIAgentSvis", "dptftcs", "IntelGraphicsSoftwareService", "edgeupdate",
        "TieringEngineService", "mosquitto", "EEsof EDA License Server"
    )
    $prefixTweakPatterns = @("GooglePlayGamesServices", "GoogleUpdater")

    $targetNames = New-Object System.Collections.Generic.HashSet[string]([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($s in $boostServices) { [void]$targetNames.Add($s) }

    $installedSubKeys = @()
    try {
        $svcKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($servicesRoot, $false)
        if ($null -ne $svcKey) {
            try { $installedSubKeys = @($svcKey.GetSubKeyNames()) }
            finally { $svcKey.Dispose() }
        }
    }
    catch { $installedSubKeys = @() }

    foreach ($installed in $installedSubKeys) {
        if ($installed -in $exactTweakServices) {
            [void]$targetNames.Add($installed)
            continue
        }
        foreach ($prefix in $prefixTweakPatterns) {
            if ($installed.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                [void]$targetNames.Add($installed)
                break
            }
        }
    }

    $liveStatuses = @{}
    try {
        foreach ($sc in [System.ServiceProcess.ServiceController]::GetServices()) {
            try { $liveStatuses[$sc.ServiceName] = [string]$sc.Status }
            finally { $sc.Dispose() }
        }
    }
    catch { }

    $result = [ordered]@{}
    foreach ($name in ($targetNames | Sort-Object)) {
        $startVal = Get-RegistryValueSafe -Hive "HKLM" -SubKeyPath ($servicesRoot + "\" + $name) -ValueName "Start"
        $exists = ($null -ne $startVal) -or $liveStatuses.ContainsKey($name)
        $result[$name] = [ordered]@{
            exists    = $exists
            startType = $startVal
            status    = if ($liveStatuses.ContainsKey($name)) { $liveStatuses[$name] } else { $null }
        }
    }
    return $result
}

function Get-PowerState {
    $schemeGuid = $null
    $schemeName = $null
    $acMin = $null

    try {
        $activeOut = (& powercfg.exe /getactivescheme 2>$null) -join "`n"
        if ($activeOut -match 'GUID:\s*([0-9a-fA-F\-]{36})\s*\(([^)]*)\)') {
            $schemeGuid = $Matches[1].ToLowerInvariant()
            $schemeName = $Matches[2].Trim()
        }
    }
    catch { }

    try {
        $queryOut = (& powercfg.exe /query SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN 2>$null) -join "`n"
        if ($queryOut -match 'Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)') {
            $acMin = [Convert]::ToInt32($Matches[1], 16)
        }
    }
    catch { }

    return [ordered]@{
        activeSchemeGuid           = $schemeGuid
        activeSchemeName           = $schemeName
        acMinProcessorStatePercent = $acMin
    }
}

function Get-RuntimeState {
    param([string]$DiagnosticsCli)

    $procCount = 0
    try {
        $procCount = @(Get-Process -Name "WinGovernor" -ErrorAction SilentlyContinue).Count
    }
    catch { $procCount = 0 }

    $dataDir = Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "WinGovernor"
    $crashPath = Join-Path $dataDir "crash.log"
    $hangPath = Join-Path $dataDir "hung_process_log.jsonl"

    $crashExists = Test-Path -LiteralPath $crashPath
    $crashLines = if ($crashExists) { @((Get-Content -LiteralPath $crashPath -ErrorAction SilentlyContinue)).Count } else { 0 }
    $hangExists = Test-Path -LiteralPath $hangPath
    $hangLines = if ($hangExists) { @((Get-Content -LiteralPath $hangPath -ErrorAction SilentlyContinue)).Count } else { 0 }

    $diagMem = $null
    $diagHangs = $null
    if (-not [string]::IsNullOrWhiteSpace($DiagnosticsCli) -and (Test-Path -LiteralPath $DiagnosticsCli)) {
        try {
            $memText = (& $DiagnosticsCli memory --json 2>$null) -join "`n"
            if (-not [string]::IsNullOrWhiteSpace($memText)) {
                $diagMem = $memText | ConvertFrom-Json
            }
        }
        catch { $diagMem = $null }

        try {
            $hangsText = (& $DiagnosticsCli hangs --json 2>$null) -join "`n"
            if (-not [string]::IsNullOrWhiteSpace($hangsText)) {
                $diagHangs = $hangsText | ConvertFrom-Json
            }
        }
        catch { $diagHangs = $null }
    }

    return [ordered]@{
        runningProcessCount = $procCount
        crashLogExists      = $crashExists
        crashLogLines       = $crashLines
        hangLogExists       = $hangExists
        hangLogLines        = $hangLines
        diagnosticsMemory   = $diagMem
        diagnosticsHangs    = $diagHangs
    }
}

Add-Type -AssemblyName System.ServiceProcess

$snapshot = [ordered]@{
    schemaVersion = 1
    label         = $Label
    capturedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
    host          = Get-HostProfile
    install       = Get-InstallState
    registry      = Get-RegistryState
    services      = Get-ServicesState
    power         = Get-PowerState
    runtime       = Get-RuntimeState -DiagnosticsCli $DiagnosticsExe
}

$json = $snapshot | ConvertTo-Json -Depth 12
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    Write-Output $json
}
else {
    # WriteAllText resolves relative paths against the process directory, not the current location.
    $OutputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
    $parent = Split-Path -Path $OutputPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent) -and -not (Test-Path -LiteralPath $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($OutputPath, $json + [Environment]::NewLine, $utf8NoBom)
    Write-Output ("Snapshot saved: {0}" -f $OutputPath)
}
