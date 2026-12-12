# Run in a PowerShell window opened as administrator (64-bit PowerShell on 64-bit Windows).
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) {
        throw 'Open 64-bit PowerShell with Run as administrator and run this installer again.'
    }
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open PowerShell with Run as administrator and run this installer again.'
    }

    $administrators = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
    $users = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545')
    $trustedOwners = @($administrators.Value, $system.Value, 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    $modifyRights = 0x500D0156 # Write, delete, change ACL/owner, GENERIC_WRITE and GENERIC_ALL

    function Assert-ProtectedPath([string] $Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "The install path contains a redirect: $Path"
        }

        $acl = Get-Acl -LiteralPath $Path
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trustedOwners) {
            throw "The install path is not owned by Windows or Administrators: $Path"
        }
        foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
            if ($rule.AccessControlType -eq 'Allow' -and
                ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -eq 0 -and
                ([int]$rule.FileSystemRights -band $modifyRights) -ne 0 -and
                $rule.IdentityReference.Value -notin $trustedOwners) {
                throw "The install path allows writes by an untrusted principal: $Path"
            }
        }
    }

    $programFiles = [Environment]::GetFolderPath('ProgramFiles')
    if (-not $programFiles) { throw 'Cannot locate Program Files.' }
    Assert-ProtectedPath $programFiles
    $dir = Join-Path $programFiles 'WinGovernor'
    $exe = Join-Path $dir 'WinGovernor.exe'
    if (-not (Test-Path -LiteralPath $dir)) {
        New-Item -ItemType Directory -Path $dir | Out-Null
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetOwner($administrators)
        $acl.SetAccessRuleProtection($true, $false)
        foreach ($entry in @(@($administrators, 'FullControl'), @($system, 'FullControl'), @($users, 'ReadAndExecute'))) {
            $rule = [Security.AccessControl.FileSystemAccessRule]::new(
                $entry[0], [Security.AccessControl.FileSystemRights]$entry[1], 'ContainerInherit, ObjectInherit', 'None', 'Allow')
            $acl.AddAccessRule($rule)
        }
        Set-Acl -LiteralPath $dir -AclObject $acl
    }
    Assert-ProtectedPath $dir

    if (Test-Path -LiteralPath $exe) { Assert-ProtectedPath $exe }
    if ([Environment]::Is64BitOperatingSystem) {
        $exeAsset = 'WinGovernor.exe'
        $shaAsset = 'WinGovernor.exe.sha256'
    } else {
        $exeAsset = 'WinGovernor-x86.exe'
        $shaAsset = 'WinGovernor-x86.exe.sha256'
    }
    $tmp = Join-Path $dir ("WinGovernor-{0}.new" -f [guid]::NewGuid())
    $base = 'https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/releases/latest/download'
    Write-Host "Installing the latest WinGovernor ($exeAsset) to $dir ..."
    try {
        Invoke-WebRequest "$base/$exeAsset" -OutFile $tmp -UseBasicParsing
        $response = (Invoke-WebRequest "$base/$shaAsset" -UseBasicParsing).Content
        if ($response -is [byte[]]) { $response = [Text.Encoding]::ASCII.GetString($response) }
        $expected = ($response.Trim() -split '\s+')[0].ToLowerInvariant()
        $actual = (Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw "Downloaded $exeAsset failed its SHA-256 check." }

        $fileAcl = Get-Acl -LiteralPath $tmp
        $fileAcl.SetOwner($administrators)
        Set-Acl -LiteralPath $tmp -AclObject $fileAcl
        Assert-ProtectedPath $tmp
        $downloadedVersion = (Get-Item -LiteralPath $tmp).VersionInfo
        $version = [version]::new($downloadedVersion.FileMajorPart, $downloadedVersion.FileMinorPart, $downloadedVersion.FileBuildPart)
        if ($version -ge [version]'2.6.5') {
            # Give the verified single-file executable a normal .exe extension for CreateProcess.
            $setup = "$tmp.exe"
            Move-Item -LiteralPath $tmp -Destination $setup
            try {
                $result = Start-Process -FilePath $setup -ArgumentList '--install', '--quiet' -Wait -PassThru
                if ($result.ExitCode -ne 0) { throw "WinGovernor setup exited with code $($result.ExitCode)." }
            }
            finally {
                Remove-Item -LiteralPath $setup -ErrorAction SilentlyContinue
            }
            Start-Process -FilePath $exe -ArgumentList '--replace' -WorkingDirectory $dir
            return
        }
        # Use a unique backup in the protected directory. The app removes its backups on launch.
        $backup = "$tmp.bak"
        if (Test-Path -LiteralPath $exe) { Move-Item -LiteralPath $exe -Destination $backup }
        try {
            Move-Item -LiteralPath $tmp -Destination $exe
        }
        catch {
            if (Test-Path -LiteralPath $backup) { Move-Item -LiteralPath $backup -Destination $exe }
            throw
        }
    }
    finally {
        Remove-Item -LiteralPath $tmp -ErrorAction SilentlyContinue
    }

    # Update any existing elevated launchers before starting the installed copy. Disable a stale
    # launcher first so it remains disabled if repointing fails.
    $action = New-ScheduledTaskAction -Execute $exe -Argument '--autostart' -WorkingDirectory $dir
    $legacyTasks = @(Get-ScheduledTask | Where-Object {
        $_.TaskPath -eq '\' -and $_.TaskName -in 'WinGovernor_Autostart', 'NovaOptimizer_Autostart'
    })
    $enabledTaskNames = @($legacyTasks | Where-Object { $_.Settings.Enabled } | ForEach-Object TaskName)
    foreach ($task in $legacyTasks) {
        if ($task.TaskName -in $enabledTaskNames) { Disable-ScheduledTask -InputObject $task | Out-Null }
    }
    foreach ($task in $legacyTasks) {
        Set-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -Action $action | Out-Null
        if ($task.TaskName -in $enabledTaskNames) { Enable-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath | Out-Null }
    }

    $shell = New-Object -ComObject WScript.Shell
    $commonPrograms = [Environment]::GetFolderPath('CommonPrograms')
    $userPrograms = [Environment]::GetFolderPath('Programs')
    $lnk = Join-Path $commonPrograms 'WinGovernor.lnk'
    $shortcut = $shell.CreateShortcut($lnk)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $dir
    $shortcut.Save()

    $oldUserLnk = Join-Path $userPrograms 'WinGovernor.lnk'
    if (Test-Path -LiteralPath $oldUserLnk) {
        $oldShortcut = $shell.CreateShortcut($oldUserLnk)
        if ($oldShortcut.TargetPath -eq $exe) {
            Remove-Item -LiteralPath $oldUserLnk -Force -ErrorAction SilentlyContinue
        }
    }

    # Older installers put a copy in the user's own folder. Two copies close each other and fight over the
    # startup task, so remove that one. Only WinGovernor's own files go; settings and logs live elsewhere.
    $oldDir = Join-Path $env:LOCALAPPDATA 'Programs\WinGovernor'
    $oldExe = Join-Path $oldDir 'WinGovernor.exe'
    $shortcutFolders = $commonPrograms, $userPrograms, [Environment]::GetFolderPath('Desktop'),
        (Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar')
    try {
        foreach ($file in Get-ChildItem -LiteralPath $shortcutFolders -Filter *.lnk -Recurse -Force -ErrorAction SilentlyContinue) {
            $shortcut = $shell.CreateShortcut($file.FullName)
            if ($shortcut.TargetPath -eq $oldExe) {
                $shortcut.TargetPath = $exe
                $shortcut.WorkingDirectory = $dir
                $shortcut.Save()
            }
        }

        $item = Get-Item -LiteralPath $oldDir -Force -ErrorAction SilentlyContinue
        # A redirect could lead back to the new copy.
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
            $running = @(Get-Process WinGovernor -ErrorAction SilentlyContinue | Where-Object Path -eq $oldExe)
            if ($running) { $running | Stop-Process -Force; $running | Wait-Process -Timeout 10 }
            foreach ($path in $oldExe, "$oldExe.new", "$oldExe.bak") {
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
            }
            if (-not (Get-ChildItem -LiteralPath $oldDir -Force)) { Remove-Item -LiteralPath $oldDir }
            Write-Host "Removed the older copy in $oldDir."
        }
    }
    catch {
        Write-Warning "WinGovernor is installed, but the older copy in $oldDir could not be fully removed: $_"
    }

    $verInfo = (Get-Item -LiteralPath $exe).VersionInfo
    $displayVersion = if ($verInfo.FilePrivatePart -gt 0) {
        "{0}.{1}.{2}.{3}" -f $verInfo.FileMajorPart, $verInfo.FileMinorPart, $verInfo.FileBuildPart, $verInfo.FilePrivatePart
    } else {
        "{0}.{1}.{2}" -f $verInfo.FileMajorPart, $verInfo.FileMinorPart, $verInfo.FileBuildPart
    }
    $uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGovernor'
    if (-not (Test-Path -LiteralPath $uninstallKey)) { New-Item -Path $uninstallKey -Force | Out-Null }
    New-ItemProperty -Path $uninstallKey -Name 'DisplayName' -Value 'WinGovernor' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'DisplayIcon' -Value $exe -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'DisplayVersion' -Value $displayVersion -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'Publisher' -Value 'Aaradhya Dev Tamrakar' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'InstallLocation' -Value $dir -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'EstimatedSize' -Value ([int][Math]::Floor((Get-Item -LiteralPath $exe).Length / 1024)) -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'UninstallString' -Value "`"$exe`" --uninstall" -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'QuietUninstallString' -Value "`"$exe`" --uninstall --quiet" -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'URLInfoAbout' -Value 'https://aaradhyadt.github.io/WinGovernor/' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'NoModify' -Value 1 -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name 'NoRepair' -Value 1 -PropertyType DWord -Force | Out-Null
    if ($null -eq (Get-ItemProperty -Path $uninstallKey -Name 'InstallDate' -ErrorAction SilentlyContinue)) {
        New-ItemProperty -Path $uninstallKey -Name 'InstallDate' -Value (Get-Date).ToString('yyyyMMdd') -PropertyType String -Force | Out-Null
    }

    Write-Host 'Privacy policy: https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/blob/main/PRIVACY.md'
    Write-Host 'To uninstall: Settings > Apps > Installed apps -> WinGovernor'
    Write-Host 'Installed. Launching WinGovernor from its Start Menu shortcut.'
    # --replace: a copy already running from this path would otherwise stay open on the old version.
    Start-Process -FilePath $exe -ArgumentList '--replace' -WorkingDirectory $dir
}
