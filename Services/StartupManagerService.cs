using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Microsoft.Win32;
using WinGovernor.Native;

namespace WinGovernor.Services
{
    public class StartupManagerService
    {
        private const string TaskName = "WinGovernor_Autostart";
        private const string LegacyTaskName = "NovaOptimizer_Autostart";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppKeyPath = @"Software\WinGovernor";
        private const string MigrationPending = "StartupMigrationPending";

        private sealed record StartupTask(bool Enabled, bool UsesManagedInstall);

        public event Action<bool>? OnGovernorStartupChanged;

        public bool CanEnableGovernorStartup() =>
            NativeMethods.IsAdministrator() && ManagedInstall.IsProtectedExecutable(Environment.ProcessPath);

        internal static bool WantsGovernorStartup() =>
            GetStartupTask(TaskName)?.Enabled == true ||
            GetStartupTask(LegacyTaskName)?.Enabled == true ||
            HasLegacyPreference();

        public bool IsGovernorStartupEnabled()
        {
            try
            {
                return ManagedInstall.IsProtectedExecutable(ManagedInstall.ExecutablePath) &&
                    GetStartupTask(TaskName) is { Enabled: true, UsesManagedInstall: true };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] Could not read startup task: {ex.Message}");
                return false;
            }
        }

        public void MigrateAndHealAutostart()
        {
            try
            {
                if (!NativeMethods.IsAdministrator()) return;

                StartupTask? existing = GetStartupTask(TaskName);
                StartupTask? legacy = GetStartupTask(LegacyTaskName);
                bool requested = existing?.Enabled == true || legacy?.Enabled == true || HasLegacyPreference();
                bool protectedInstall = ManagedInstall.IsProtectedExecutable(ManagedInstall.ExecutablePath);
                bool existingIsSafe = existing is { UsesManagedInstall: true } && protectedInstall;
                if (requested && !(existingIsSafe && existing?.Enabled == true))
                {
                    // Preserve intent if there is no safe installation yet or a scheduler change fails.
                    using var settings = Registry.CurrentUser.CreateSubKey(AppKeyPath);
                    settings.SetValue(MigrationPending, 1, RegistryValueKind.DWord);
                }

                bool currentRetired = existing == null || existingIsSafe || RetireTask(TaskName);
                bool legacyRetired = legacy == null || RetireTask(LegacyTaskName);
                if (!currentRetired || !legacyRetired) return;

                if (requested && protectedInstall && existing is not { Enabled: true, UsesManagedInstall: true })
                {
                    if (!RegisterProtectedTask()) return;
                    existingIsSafe = true;
                }

                if (existingIsSafe) RemoveTaskLimits(TaskName);
                RemoveLegacyRunEntries(clearPending: protectedInstall || !requested);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] Migration failed: {ex.Message}");
            }
        }

        public bool SetGovernorStartup(bool enable) => SetGovernorStartup(enable, installing: false);

        internal bool SetGovernorStartup(bool enable, bool installing)
        {
            try
            {
                if (enable)
                {
                    if ((!installing && !CanEnableGovernorStartup()) || !RegisterProtectedTask()) return false;
                    if (!RetireTask(LegacyTaskName)) return false;
                    RemoveTaskLimits(TaskName);
                }
                else
                {
                    bool currentRetired = RetireTask(TaskName);
                    bool legacyRetired = RetireTask(LegacyTaskName);
                    if (!currentRetired || !legacyRetired) return false;
                }

                RemoveLegacyRunEntries(clearPending: true);
                OnGovernorStartupChanged?.Invoke(enable);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] Could not change startup preference: {ex.Message}");
                return false;
            }
        }

        private static bool HasLegacyPreference()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            using var settings = Registry.CurrentUser.OpenSubKey(AppKeyPath);
            return key?.GetValue("WinGovernor") != null || key?.GetValue("NovaOptimizer") != null ||
                settings?.GetValue(MigrationPending) is 1;
        }

        private static void RemoveLegacyRunEntries(bool clearPending)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            key?.DeleteValue("WinGovernor", throwOnMissingValue: false);
            key?.DeleteValue("NovaOptimizer", throwOnMissingValue: false);
            if (clearPending)
            {
                using var settings = Registry.CurrentUser.OpenSubKey(AppKeyPath, writable: true);
                settings?.DeleteValue(MigrationPending, throwOnMissingValue: false);
            }
        }

        private static bool RegisterProtectedTask()
        {
            string executable = ManagedInstall.ExecutablePath;
            if (!ManagedInstall.IsProtectedExecutable(executable)) return false;
            return TryRunSchtasks(
                $"/create /tn \"{TaskName}\" /tr \"\\\"{executable}\\\" --autostart\" /sc onlogon /rl highest /f");
        }

        private static bool RetireTask(string taskName)
        {
            if (TryRunSchtasks($"/delete /tn \"{taskName}\" /f")) return true;
            var remaining = GetStartupTask(taskName);
            return remaining == null || !remaining.Enabled ||
                TryRunSchtasks($"/change /tn \"{taskName}\" /disable");
        }

        private static StartupTask? GetStartupTask(string taskName)
        {
            try
            {
                dynamic folder = GetTaskFolder();
                dynamic registration = folder.GetTask(taskName);
                string xml = registration.Xml;
                var task = XDocument.Parse(xml).Root!;
                var ns = task.Name.Namespace;
                var actions = task.Element(ns + "Actions")?.Elements().ToArray();
                var exec = actions is { Length: 1 } && actions[0].Name == ns + "Exec" ? actions[0] : null;
                string? command = exec?.Element(ns + "Command")?.Value.Trim().Trim('"');
                string? arguments = exec?.Element(ns + "Arguments")?.Value.Trim();
                string? workingDirectory = exec?.Element(ns + "WorkingDirectory")?.Value.Trim();
                return new StartupTask(
                    (bool)registration.Enabled,
                    ManagedInstall.IsManagedExecutable(command) &&
                        (string.IsNullOrEmpty(workingDirectory) ||
                            string.Equals(workingDirectory, ManagedInstall.DirectoryPath, StringComparison.OrdinalIgnoreCase)) &&
                        string.Equals(arguments, "--autostart", StringComparison.OrdinalIgnoreCase));
            }
            catch (System.Xml.XmlException)
            {
                // A task whose action cannot be read is not trusted.
                return new StartupTask(true, false);
            }
            catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) // task not found
            {
                return null;
            }
        }

        private static dynamic GetTaskFolder()
        {
            dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
            scheduler.Connect();
            return scheduler.GetFolder("\\");
        }

        private static bool TryRunSchtasks(string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
                    Arguments = arguments,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var process = Process.Start(startInfo);
                if (process == null) return false;

                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(4000))
                {
                    process.Kill();
                    return false;
                }
                _ = stdout.GetAwaiter().GetResult();
                _ = stderr.GetAwaiter().GetResult();
                return process.ExitCode == 0;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] Task Scheduler command failed: {ex.Message}");
                return false;
            }
        }

        // schtasks /create has no flags for these settings.
        private static void RemoveTaskLimits(string taskName)
        {
            try
            {
                dynamic folder = GetTaskFolder();
                dynamic definition = folder.GetTask(taskName).Definition;
                dynamic settings = definition.Settings;
                if (!settings.DisallowStartIfOnBatteries && !settings.StopIfGoingOnBatteries && settings.ExecutionTimeLimit == "PT0S") return;

                settings.DisallowStartIfOnBatteries = false;
                settings.StopIfGoingOnBatteries = false;
                settings.ExecutionTimeLimit = "PT0S";
                folder.RegisterTaskDefinition(taskName, definition, 4 /* TASK_UPDATE */, null, null, 3 /* TASK_LOGON_INTERACTIVE_TOKEN */);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Startup] Could not remove task limits: {ex.Message}");
            }
        }
    }
}
