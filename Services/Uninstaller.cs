using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    /// <summary>The installed app's entry in Programs and Features, and what its Uninstall button runs.</summary>
    internal static class Uninstaller
    {
        public const string Argument = "--uninstall";
        private const string EntryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGovernor";
        private const string AppKeyPath = @"Software\WinGovernor";

        /// <summary>Adds or refreshes the entry. Runs at every launch, so installs and in-app updates both end up listed.</summary>
        public static void Register()
        {
            try
            {
                if (ManagedInstall.IsProtectedExecutable(Environment.ProcessPath))
                    WriteEntry(Registry.LocalMachine, EntryPath, ManagedInstall.ExecutablePath, UpdateService.CurrentVersion);
            }
            catch (Exception ex) // a missing entry must never stop the app from opening
            {
                Debug.WriteLine($"[Uninstall] Could not write the Programs and Features entry: {ex.Message}");
            }
        }

        internal static void WriteEntry(RegistryKey root, string keyPath, string exe, Version version)
        {
            using var key = root.CreateSubKey(keyPath);
            key.SetValue("DisplayName", "WinGovernor");
            key.SetValue("DisplayIcon", exe);
            key.SetValue("DisplayVersion", UpdateService.Display(version));
            key.SetValue("Publisher", "Aaradhya Dev Tamrakar");
            key.SetValue("InstallLocation", Path.GetDirectoryName(exe)!);
            key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); // KB
            key.SetValue("UninstallString", $"\"{exe}\" {Argument}");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            // Without this, Windows shows the date of the last refresh.
            if (key.GetValue("InstallDate") == null) key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>Asks everything first, then uninstalls. The caller must exit straight after, so the exe can be deleted.</summary>
        public static void Run()
        {
            if (!ManagedInstall.IsManagedExecutable(Environment.ProcessPath))
            {
                Show("This copy of WinGovernor is not installed. To remove it, delete its file.", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Uninstall();
            }
            catch (Exception ex)
            {
                Show($"WinGovernor could not be fully uninstalled. You can run Uninstall again.\n\n{ex.Message}", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static void Uninstall()
        {
            if (Show("Uninstall WinGovernor?", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            var tweaks = new SystemTweakService();
            bool restore = false;
            if (tweaks.GetTweaks().Any(t => tweaks.HasOriginals(t.Id)))
            {
                var answer = Show("Put back the Windows settings WinGovernor changed?\n\nChoose No to keep its tweaks.", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
                restore = answer == MessageBoxResult.Yes;
            }

            var deleteData = Show("Also delete your WinGovernor preferences, logs and install ID?\n\nChoose No to keep them for a later reinstall.",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (deleteData is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;

            App.StopStaleInstancesAndCleanBak();
            TurboBoostService.PausedServices.RestoreAll();

            if (restore)
            {
                var failed = tweaks.GetTweaks().Where(t => tweaks.HasOriginals(t.Id))
                    .Select(t => (t.Title, tweaks.RevertTweak(t.Id).Error)).Where(r => r.Error != null)
                    .Select(r => $"{r.Title}: {r.Error}").ToList();
                if (failed.Count > 0 && Show(
                    $"These settings could not be put back:\n\n{string.Join("\n", failed)}\n\nTheir original values stay saved on this PC. Uninstall anyway?",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            }

            if (!new StartupManagerService().SetGovernorStartup(false))
                throw new InvalidOperationException("The Start with Windows task could not be removed.");

            if (deleteData == MessageBoxResult.Yes)
            {
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor");
                if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
                Registry.CurrentUser.DeleteSubKeyTree(AppKeyPath, throwOnMissingSubKey: false);
                // This key also holds the saved originals and paused services. Keep it while either is still needed.
                if (TurboBoostService.PausedServices.Names.Count == 0 && !tweaks.GetTweaks().Any(t => tweaks.HasOriginals(t.Id)))
                    Registry.LocalMachine.DeleteSubKeyTree(AppKeyPath, throwOnMissingSubKey: false);
            }

            File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WinGovernor.lnk"));
            Show("WinGovernor will be removed when you close this message.", MessageBoxButton.OK, MessageBoxImage.Information);
            using var cleanup = Process.Start(CleanupCommand(ManagedInstall.ExecutablePath, $@"HKLM\{EntryPath}"));
        }

        /// <summary>
        /// A running exe cannot delete itself, so cmd retries for about 30 seconds while this process exits.
        /// The entry goes only once the exe has. Everything is inline or in System32: an elevated script file could be tampered with.
        /// </summary>
        internal static ProcessStartInfo CleanupCommand(string exe, string entry)
        {
            string system = Environment.SystemDirectory;
            return new ProcessStartInfo
            {
                FileName = Path.Combine(system, "cmd.exe"),
                // The wait comes first: after the "if", cmd would treat it as part of the condition.
                Arguments = $"/d /e:on /v:off /s /c \"for /l %i in (1,1,30) do (\"{system}\\ping.exe\" -n 2 127.0.0.1 >nul " +
                    $"& rmdir /s /q \"{Path.GetDirectoryName(exe)}\" " +
                    $"& if not exist \"{exe}\" (\"{system}\\reg.exe\" delete \"{entry}\" /f & exit))\"",
                WorkingDirectory = system, // a process working in the install folder would keep it from being deleted
                CreateNoWindow = true,
                UseShellExecute = false
            };
        }

        private static MessageBoxResult Show(string text, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult = MessageBoxResult.None) =>
            MessageBox.Show(text, "Uninstall WinGovernor", buttons, image, defaultResult);
    }
}
