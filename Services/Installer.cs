using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    internal static class Installer
    {
        internal const string Argument = "--install";
        internal const string PortableArgument = "--portable";

        internal static bool CanInstall(string? path) =>
            !string.IsNullOrEmpty(path) && !ManagedInstall.IsManagedExecutable(path) &&
            !File.Exists(Path.ChangeExtension(path, ".dll"));

        internal static bool IsSupportedInstallArchitecture(bool is64BitOs, bool is64BitProcess) =>
            !is64BitOs || is64BitProcess;

        internal static void Install(string source, bool? startWithWindows)
        {
            if (!IsSupportedInstallArchitecture(Environment.Is64BitOperatingSystem, Environment.Is64BitProcess))
                throw new InvalidOperationException("This is the 32-bit build of WinGovernor. Download WinGovernor.exe for 64-bit Windows.");
            if (!CanInstall(source))
                throw new InvalidOperationException("Run setup from a single-file WinGovernor download.");

            ManagedInstall.EnsureProtectedDirectory();
            string destination = ManagedInstall.ExecutablePath;
            using var installLock = new FileStream(Path.Combine(ManagedInstall.DirectoryPath, "install.lock"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            bool upgrading = File.Exists(destination);
            if (upgrading && !ManagedInstall.IsProtectedExecutable(destination))
                throw new UnauthorizedAccessException("The existing WinGovernor executable is unsafe.");

            string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            if (string.IsNullOrEmpty(programs))
                throw new DirectoryNotFoundException("Cannot locate the Windows Start Menu.");
            string shortcut = Path.Combine(programs, ShellShortcuts.ShortcutName);
            byte[]? previousShortcut = File.Exists(shortcut) ? File.ReadAllBytes(shortcut) : null;

            using var previousEntry = Registry.LocalMachine.OpenSubKey(Uninstaller.EntryPath);
            var previousValues = previousEntry?.GetValueNames().Select(name => (
                Name: name,
                Value: previousEntry.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!,
                Kind: previousEntry.GetValueKind(name))).ToArray();

            bool previousStartup = StartupManagerService.WantsGovernorStartup();
            string staged = $"{destination}.{Guid.NewGuid():N}.new";
            string backup = staged + ".old";
            bool published = false;
            bool changedStartup = false;
            try
            {
                File.Copy(source, staged);
                ManagedInstall.ProtectNewExecutable(staged);
                // Windows lets us rename a running executable, but can reject replacing it in place.
                if (upgrading) File.Move(destination, backup);
                try
                {
                    File.Move(staged, destination);
                }
                catch
                {
                    if (upgrading) File.Move(backup, destination);
                    throw;
                }
                published = true;

                if (!ManagedInstall.IsProtectedExecutable(destination))
                    throw new UnauthorizedAccessException("The installed executable failed its permissions check.");
                Uninstaller.WriteEntry(Registry.LocalMachine, Uninstaller.EntryPath, destination, UpdateService.CurrentVersion);
                ShellShortcuts.Repair(programs, string.Empty, [], destination);
                var startup = new StartupManagerService();
                bool enableStartup = startWithWindows ?? previousStartup;
                if ((enableStartup || previousStartup) &&
                    !(enableStartup && startup.IsGovernorStartupEnabled()))
                {
                    changedStartup = true;
                    if (!startup.SetGovernorStartup(enableStartup, installing: true))
                        throw new InvalidOperationException("Windows could not configure Start with Windows.");
                }
            }
            catch
            {
                if (published)
                {
                    if (upgrading)
                        File.Move(backup, destination, overwrite: true);
                    else
                        File.Delete(destination);
                    if (previousShortcut == null)
                        File.Delete(shortcut);
                    else
                        File.WriteAllBytes(shortcut, previousShortcut);
                    using var entry = Registry.LocalMachine.OpenSubKey(Uninstaller.EntryPath, writable: true);
                    if (previousValues == null)
                        Registry.LocalMachine.DeleteSubKey(Uninstaller.EntryPath, throwOnMissingSubKey: false);
                    else if (entry != null)
                    {
                        foreach (string name in entry.GetValueNames()) entry.DeleteValue(name);
                        foreach (var value in previousValues) entry.SetValue(value.Name, value.Value, value.Kind);
                    }
                    if (changedStartup && (upgrading || !previousStartup) &&
                        !new StartupManagerService().SetGovernorStartup(previousStartup, installing: true))
                        Debug.WriteLine("[Install] Could not restore the previous startup preference.");
                }
                throw;
            }
            finally
            {
                TryDelete(staged);
            }
            TryDelete(backup);
            ShellShortcuts.RepairInstalledShortcuts();
        }

        internal static void LaunchInstalled()
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ManagedInstall.ExecutablePath,
                Arguments = "--replace",
                WorkingDirectory = ManagedInstall.DirectoryPath,
                UseShellExecute = true
            });
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"[Install] Could not remove {path}: {ex.Message}");
            }
        }

    }
}
