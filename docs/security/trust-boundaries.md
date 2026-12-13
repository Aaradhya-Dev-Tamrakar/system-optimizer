# WinGovernor Trust Boundaries

Part of [#143](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/143). WinGovernor runs elevated on Windows (`requireAdministrator` in [`app.manifest`](../../app.manifest)) to purge standby memory, control Windows services, and write system tweaks. The boundaries below separate administrator-owned state from standard-user and network inputs.

## 1. Installer and Self-Installer

- **Files:** [`install.ps1`](../../install.ps1), [`Services/Installer.cs`](../../Services/Installer.cs), [`Services/ManagedInstall.cs`](../../Services/ManagedInstall.cs)
- **Elevation and architecture:** Requires an administrator token and rejects 32-bit self-installation onto 64-bit Windows (`Installer.IsSupportedInstallArchitecture`) so WOW64 cannot split installs between `Program Files` and `Program Files (x86)`.
- **Install directory ACLs:** Installs into `%ProgramFiles%\WinGovernor`. `ManagedInstall.IsProtectedExecutable` and `install.ps1` verify that `%ProgramFiles%`, the install directory, and `WinGovernor.exe` are not reparse points, are owned by `Administrators`, `SYSTEM`, or `TrustedInstaller`, and grant no write/modify rights (`0x500D0156`) to standard users.
- **Integrity before swap:** `install.ps1` downloads into a unique `.new` file inside the protected install directory, verifies the lowercase SHA-256 against the release `.sha256` asset before swapping, and restores the backup on swap failure.
- **Legacy migration:** Older per-user copies in `%LOCALAPPDATA%\Programs\WinGovernor` are checked against reparse-point redirects before removal.

## 2. Updater

- **Files:** [`Services/UpdateService.cs`](../../Services/UpdateService.cs), [`.github/workflows/release.yml`](../../.github/workflows/release.yml)
- **Transport and architecture matching:** Queries GitHub Releases over HTTPS and selects `WinGovernor.exe` (`x64`) or `WinGovernor-x86.exe` (`x86`) via `RuntimeInformation.ProcessArchitecture`. Unsupported architectures return no update.
- **Checksum enforcement:** Both the architecture binary and its `.sha256` asset must return HTTP `2xx` on `HEAD` before an update is offered. Staged downloads are verified with `SHA256.HashDataAsync` before `ManagedInstall.ProtectStagedExecutable` copies the protected owner and ACL onto the replacement binary.
- **User agency and code signing:** Updates never download or swap automatically in the background; the user triggers installation explicitly. Authenticode signing to eliminate SmartScreen unknown-publisher warnings is tracked in [#86](https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/issues/86).

## 3. Startup, Tweaks, and Recovery

- **Files:** [`Services/StartupManagerService.cs`](../../Services/StartupManagerService.cs), [`Services/TweakSnapshot.cs`](../../Services/TweakSnapshot.cs), [`Services/PausedServices.cs`](../../Services/PausedServices.cs), [`Services/Uninstaller.cs`](../../Services/Uninstaller.cs)
- **Elevated autostart:** `WinGovernor_Autostart` runs at logon with highest privileges only when pointing to the ACL-protected `%ProgramFiles%\WinGovernor\WinGovernor.exe --autostart`. `GetStartupTask` parses task XML and retires tasks whose command, arguments, or working directory fail validation.
- **Tamper-resistant recovery records:** `TweakSnapshot` stores original values in `HKLM\SOFTWARE\WinGovernor\Originals`, and `PausedServices` stores boost-paused service names in `HKLM\SOFTWARE\WinGovernor\PausedServices` (filtered against a compile-time allowlist). Standard users cannot alter `HKLM` recovery targets that the elevated process later restores.
- **Safe uninstall cleanup:** `Uninstaller.CleanupCommand` performs self-deletion using an inline `System32\cmd.exe` loop invoking only `System32\ping.exe` and `System32\reg.exe`, avoiding writable temporary scripts in user-controlled folders, and removes the Programs and Features entry only once the executable is deleted.

## 4. Telemetry and Validation Privacy

- **Files:** [`Services/TelemetryService.cs`](../../Services/TelemetryService.cs), [`PRIVACY.md`](../../PRIVACY.md), [`App.xaml.cs`](../../App.xaml.cs), [`scripts/validation/recovery_kit.py`](../../scripts/validation/recovery_kit.py)
- **Consent separation:** Nothing is recorded, queued, or transmitted until `TelemetryConsentVersion` and `TelemetryEnabled` are set. Process names (`TelemetryAppNames`) and the Insider nightly channel (`InsiderChannel`) require separate opt-in toggles; turning telemetry off clears `TelemetryInstallId`, `telemetry-queue.jsonl`, and `telemetry-usage.json`.
- **Crash sanitization:** `App.ReportCrash` and `TelemetryService.TrackCrash` record exception types, HResult, and method signatures without exception messages or source file paths.
- **Standard-user diagnostics and evidence checks:** `WinGovernor.Diagnostics` runs unprivileged as a read-only CLI/MCP tool. Validation evidence (`recovery_kit.py` and `release_gate.py`) enforces fail-closed rejection of raw user paths, install IDs, emails, secret patterns, and synthetic SHAs.
