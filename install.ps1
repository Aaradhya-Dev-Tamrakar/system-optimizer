# WinGovernor installer:  irm https://raw.githubusercontent.com/Aaradhya-Dev-Tamrakar/system-optimizer/main/install.ps1 | iex
# Installs the latest release to %LOCALAPPDATA%\Programs\WinGovernor (no admin needed), so the in-app updater can replace it later.
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'   # the progress bar makes downloads very slow in Windows PowerShell 5.1
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    $dir = Join-Path $env:LOCALAPPDATA 'Programs\WinGovernor'
    $exe = Join-Path $dir 'WinGovernor.exe'
    $tmp = "$exe.new"

    # /releases/latest/download/ redirects to the newest release's asset without using the rate-limited GitHub API.
    $base = 'https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/releases/latest/download'

    Write-Host "Installing the latest WinGovernor to $dir ..."
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    try {
        Invoke-WebRequest "$base/WinGovernor.exe" -OutFile $tmp -UseBasicParsing
        $expected = ([Text.Encoding]::ASCII.GetString((Invoke-WebRequest "$base/WinGovernor.exe.sha256" -UseBasicParsing).Content) -split '\s+')[0].Trim().ToLower()
        $actual = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLower()
        if ($actual -ne $expected) { throw "Checksum mismatch: expected $expected, got $actual. Nothing was installed." }

        # A running copy can be renamed but not overwritten; the app deletes *.bak on its next start.
        if (Test-Path $exe) { Move-Item $exe "$exe.bak" -Force }
        Move-Item $tmp $exe
    }
    finally {
        Remove-Item $tmp -ErrorAction SilentlyContinue
    }

    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'WinGovernor.lnk'
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
    $shortcut.TargetPath = $exe
    $shortcut.WorkingDirectory = $dir
    $shortcut.Save()

    Write-Host "Installed. Start Menu shortcut: WinGovernor. Launching (accept the admin prompt) ..."
    Start-Process $exe
}
