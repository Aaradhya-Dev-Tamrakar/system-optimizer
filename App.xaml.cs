using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace WinGovernor
{
    public partial class App : Application
    {
        private const string ShowEventName = @"Local\WinGovernor_Show";
        private const string CrashLogLocation = @"%LOCALAPPDATA%\WinGovernor\crash.log";
        private static readonly object CrashLogLock = new();
        private EventWaitHandle? _showEvent;
        private bool _handlingUiCrash;
        internal static bool IsPortableSession { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            Services.ShellShortcuts.SetProcessAppId();

            DispatcherUnhandledException += (_, args) =>
            {
                args.Handled = true;
                if (_handlingUiCrash) return;
                _handlingUiCrash = true;

                bool saved = ReportCrash(args.Exception, "ui");
                try
                {
                    string details = saved ? $"Crash details were saved to {CrashLogLocation}." : "The crash log could not be saved.";
                    MessageBox.Show($"WinGovernor encountered an unexpected error and will close.\n\n{details}",
                        "WinGovernor", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally
                {
                    Shutdown(1);
                }
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex) ReportCrash(ex, "background");
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
                ReportCrash(args.Exception, "task");

            // Source-tree discovery and execution are developer tools.
#if DEBUG
            bool allowSourceRebuild = true;
#else
            bool allowSourceRebuild = e.Args.Contains("--enable-source-rebuild", StringComparer.OrdinalIgnoreCase);
#endif
            if (allowSourceRebuild && TryRelaunchNewestBuild(e.Args))
            {
                Environment.Exit(0);
                return;
            }

            if (e.Args.Contains(Services.Uninstaller.Argument, StringComparer.OrdinalIgnoreCase))
            {
                int exitCode = Services.Uninstaller.Run(e.Args.Contains(Services.Uninstaller.QuietArgument, StringComparer.OrdinalIgnoreCase));
                Environment.Exit(exitCode);
                return;
            }

            string? executable = Environment.ProcessPath;
            bool install = e.Args.Contains(Services.Installer.Argument, StringComparer.OrdinalIgnoreCase);
            bool portable = e.Args.Contains(Services.Installer.PortableArgument, StringComparer.OrdinalIgnoreCase);
            if (install || (e.Args.Length == 0 && !allowSourceRebuild && Services.Installer.CanInstall(executable)))
            {
                int? exitCode = RunSetup(executable, e.Args, install);
                if (exitCode.HasValue)
                {
                    Shutdown(exitCode.Value);
                    return;
                }
                portable = true;
            }

            IsPortableSession = !Services.ManagedInstall.IsManagedExecutable(executable) &&
                (portable || Services.Installer.CanInstall(executable));
            if (!IsPortableSession &&
                (Services.ManagedInstall.TryOpenInstead(e.Args) || HandOffToRunningInstance(e.Args)))
            {
                Environment.Exit(0);
                return;
            }

            if (!IsPortableSession) StopStaleInstancesAndCleanBak();
            Services.Uninstaller.Register();
            Services.ShellShortcuts.Repair();
            MigrateLegacyData();
            // A crash, or an update that replaced the old copy mid-boost, can leave services paused.
            System.Threading.Tasks.Task.Run(() => Services.TurboBoostService.PausedServices.RestoreAll());
            Services.ThemeService.Initialize();

            if (allowSourceRebuild)
            {
                CheckAndPerformSourceAutoUpdate(e.Args);
            }

            base.OnStartup(e);

            var window = new MainWindow();
            MainWindow = window;
            if (e.Args.Contains("--autostart", StringComparer.OrdinalIgnoreCase)) window.StartInTray();
            else window.Show();
            Services.TelemetryService.Current.Start();

            // A later launch of this same build signals this event instead of starting a second copy.
            if (!IsPortableSession)
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                ThreadPool.RegisterWaitForSingleObject(_showEvent,
                    (_, _) => Dispatcher.BeginInvoke(() => window.ShowFromTray()), null, Timeout.Infinite, false);
            }
        }

        private int? RunSetup(string? executable, string[] args, bool explicitInstall)
        {
            bool quiet = args.Contains(Services.Uninstaller.QuietArgument, StringComparer.OrdinalIgnoreCase);
            var previousShutdownMode = ShutdownMode;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                bool? startup = null;
                if (!quiet)
                {
                    var dialog = new SetupWindow(Services.StartupManagerService.WantsGovernorStartup());
                    if (dialog.ShowDialog() != true) return 2;
                    if (dialog.Portable) return explicitInstall ? 2 : null;
                    startup = dialog.StartWithWindows;
                }
                Services.Installer.Install(executable ?? string.Empty, startup);
                if (!quiet) Services.Installer.LaunchInstalled();
                return 0;
            }
            catch (Exception ex)
            {
                ReportCrash(ex, "install");
                if (!quiet)
                    MessageBox.Show(ex.Message, "WinGovernor Setup", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            finally
            {
                MainWindow = null;
                ShutdownMode = previousShutdownMode;
            }
        }

        private static bool ReportCrash(Exception exception, string source)
        {
            bool saved = false;
            try
            {
                Exception cause = exception is AggregateException aggregate
                    ? aggregate.Flatten().InnerException ?? exception
                    : exception;
                // Exception messages and source paths can contain personal data.
                var frames = new StackTrace(cause, fNeedFileInfo: false).GetFrames()
                    .Select(frame => frame.GetMethod()).OfType<System.Reflection.MethodBase>()
                    .Take(8).Select(method => $"{method.DeclaringType?.FullName}.{method.Name}").ToList();
                string line = $"{DateTimeOffset.UtcNow:O} {source} {cause.GetType().FullName} {cause.HResult:X8} {string.Join(" <- ", frames)}";
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor");
                string path = Path.Combine(folder, "crash.log");
                lock (CrashLogLock)
                {
                    Directory.CreateDirectory(folder);
                    if (File.Exists(path) && new FileInfo(path).Length >= 256 * 1024)
                        File.Move(path, path + ".old", overwrite: true);
                    File.AppendAllText(path, line + Environment.NewLine);
                    saved = true;
                }
                // A failed background task does not close the app, so there is nothing to ask about.
                if (source != "task")
                    Services.PendingCrash.Save($"v{Services.TelemetryService.AppVersion()} {cause.GetType().FullName}\n{string.Join("\n", frames)}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Crash log] {ex.GetType().Name}");
            }

            try { Services.TelemetryService.Current.TrackCrash(exception, source); }
            catch (Exception ex) { Debug.WriteLine($"[Crash telemetry] {ex.GetType().Name}"); }
            return saved;
        }

        /// <summary>Every way out (tray Exit, closing the window, an update, sign-out) ends here.</summary>
        protected override void OnExit(ExitEventArgs e)
        {
            Services.TurboBoostService.PausedServices.RestoreAll(shuttingDown: true);
            base.OnExit(e);
        }

        /// <summary>
        /// If this same exe is already running, bring its window forward (unless this is a boot launch) and tell the caller to exit.
        /// Other builds and versions without the show event fall through and get replaced as before.
        /// </summary>
        private static bool HandOffToRunningInstance(string[] args)
        {
            if (args.Contains("--replace", StringComparer.OrdinalIgnoreCase)) return false;
            string? self = Environment.ProcessPath;
            if (string.IsNullOrEmpty(self)) return false;

            int runningPid = 0;
            foreach (var proc in Process.GetProcessesByName("WinGovernor"))
            {
                using (proc)
                {
                    try
                    {
                        if (proc.Id != Environment.ProcessId && string.Equals(proc.MainModule?.FileName, self, StringComparison.OrdinalIgnoreCase))
                            runningPid = proc.Id;
                    }
                    catch { }
                }
            }
            if (runningPid == 0 || !EventWaitHandle.TryOpenExisting(ShowEventName, out var showEvent)) return false;

            using (showEvent)
            {
                if (!args.Contains("--autostart", StringComparer.OrdinalIgnoreCase))
                {
                    Native.NativeMethods.AllowSetForegroundWindow(runningPid);
                    showEvent.Set();
                }
            }
            return true;
        }

        private static string? FindProjectDir(string exePath)
        {
            string? dir = Path.GetDirectoryName(exePath);
            for (int i = 0; i < 7 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir, "WinGovernor.csproj"))) return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            return null;
        }

        /// <summary>
        /// If a newer WinGovernor.exe exists in this project's bin/publish outputs, launch it and tell the caller to exit.
        /// Prevents boot/autostart from running a stale build.
        /// </summary>
        private static bool TryRelaunchNewestBuild(string[] args)
        {
            try
            {
                if (args.Contains("--no-newer-check", StringComparer.OrdinalIgnoreCase)) return false;

                string? current = Environment.ProcessPath;
                if (string.IsNullOrEmpty(current) || !File.Exists(current)) return false;

                string? projectDir = FindProjectDir(current);
                if (projectDir == null) return false;

                var roots = new[] { Path.Combine(projectDir, "bin"), Path.Combine(projectDir, "publish") };
                var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

                string? newest = roots
                    .Where(Directory.Exists)
                    .SelectMany(r => Directory.EnumerateFiles(r, "WinGovernor.exe", enumOpts))
                    .Where(f => f.IndexOf(Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

                if (newest == null || string.Equals(newest, current, StringComparison.OrdinalIgnoreCase)) return false;
                if (File.GetLastWriteTimeUtc(newest) <= File.GetLastWriteTimeUtc(current).AddSeconds(2)) return false;

                var psi = new ProcessStartInfo
                {
                    FileName = newest,
                    Arguments = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a).Append("--no-newer-check")),
                    WorkingDirectory = Path.GetDirectoryName(newest)!,
                    UseShellExecute = true
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[App] Newest-build check error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Terminates any older running instances of WinGovernor or legacy NovaOptimizer and removes .bak build artifacts.
        /// </summary>
        internal static void StopStaleInstancesAndCleanBak()
        {
            int selfPid = Environment.ProcessId;
            foreach (var name in new[] { "NovaOptimizer", "WinGovernor" })
            {
                try
                {
                    foreach (var proc in Process.GetProcessesByName(name))
                    {
                        using (proc)
                        {
                            if (proc.Id == selfPid) continue;
                            try { proc.Kill(); proc.WaitForExit(1500); } catch { }
                        }
                    }
                }
                catch { }
            }

            try
            {
                string? dir = Path.GetDirectoryName(Environment.ProcessPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    foreach (var bak in Directory.GetFiles(dir, "*.bak"))
                    {
                        try { File.Delete(bak); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>One-time carry-over of preferences and logs saved under the previous NovaOptimizer name.</summary>
        private static void MigrateLegacyData()
        {
            try
            {
                using var legacy = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NovaOptimizer");
                if (legacy != null && Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\WinGovernor") == null)
                {
                    using var target = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\WinGovernor");
                    foreach (var name in legacy.GetValueNames())
                    {
                        target.SetValue(name, legacy.GetValue(name)!, legacy.GetValueKind(name));
                    }
                }
            }
            catch { }

            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string oldDir = Path.Combine(local, "NovaOptimizer");
                string newDir = Path.Combine(local, "WinGovernor");
                if (Directory.Exists(oldDir) && !Directory.Exists(newDir)) Directory.Move(oldDir, newDir);
            }
            catch { }
        }

        private static void CheckAndPerformSourceAutoUpdate(string[] args)
        {
            // Prevent recursive loop if this instance was just launched by an auto-rebuild
            if (args.Contains("--no-source-check", StringComparer.OrdinalIgnoreCase)) return;

            try
            {
                string currentExePath = Environment.ProcessPath ?? "";
                if (string.IsNullOrEmpty(currentExePath) || !File.Exists(currentExePath)) return;

                // Look upward for the project root (.csproj)
                string? searchDir = Path.GetDirectoryName(currentExePath);
                string? projectDir = null;

                for (int i = 0; i < 4 && searchDir != null; i++)
                {
                    if (File.Exists(Path.Combine(searchDir, "WinGovernor.csproj")))
                    {
                        projectDir = searchDir;
                        break;
                    }
                    searchDir = Directory.GetParent(searchDir)?.FullName;
                }

                if (projectDir == null) return;

                DateTime exeWriteTime = File.GetLastWriteTimeUtc(currentExePath);

                // Check source code directories for any file modified after this exe was built
                string[] sourceFolders = new[] { "Services", "Views", "Models", "Native" };
                bool hasNewerSource = false;

                foreach (var folder in sourceFolders)
                {
                    string dirPath = Path.Combine(projectDir, folder);
                    if (!Directory.Exists(dirPath)) continue;

                    var enumOpts = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true
                    };

                    var newerFile = Directory.EnumerateFiles(dirPath, "*.*", enumOpts)
                        .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || 
                                    f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        .Any(f => File.GetLastWriteTimeUtc(f) > exeWriteTime);

                    if (newerFile)
                    {
                        hasNewerSource = true;
                        break;
                    }
                }

                // Check top-level root files (App.xaml, MainWindow.xaml, .csproj)
                if (!hasNewerSource)
                {
                    string[] rootFiles = new[] { "App.xaml", "App.xaml.cs", "MainWindow.xaml", "MainWindow.xaml.cs", "WinGovernor.csproj" };
                    foreach (var rf in rootFiles)
                    {
                        string p = Path.Combine(projectDir, rf);
                        if (File.Exists(p) && File.GetLastWriteTimeUtc(p) > exeWriteTime)
                        {
                            hasNewerSource = true;
                            break;
                        }
                    }
                }

                if (hasNewerSource)
                {
                    // Recompile the project
                    var psi = new ProcessStartInfo
                    {
                        FileName = "dotnet",
                        Arguments = $"build \"{Path.Combine(projectDir, "WinGovernor.csproj")}\" -c Release --nologo -v q",
                        WorkingDirectory = projectDir,
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };

                    using var buildProc = Process.Start(psi);
                    if (buildProc != null)
                    {
                        buildProc.WaitForExit(20000);
                        if (buildProc.ExitCode == 0)
                        {
                            // Dynamically locate the newly compiled binary under bin/Release
                            string releaseBinDir = Path.Combine(projectDir, "bin", "Release");
                            string? newBinaryPath = null;

                            if (Directory.Exists(releaseBinDir))
                            {
                                var candidates = Directory.GetFiles(releaseBinDir, "WinGovernor.exe", SearchOption.AllDirectories);
                                newBinaryPath = candidates.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                            }

                            if (!string.IsNullOrEmpty(newBinaryPath) && File.Exists(newBinaryPath))
                            {
                                var runPsi = new ProcessStartInfo
                                {
                                    FileName = newBinaryPath,
                                    Arguments = "--no-source-check",
                                    UseShellExecute = true
                                };
                                Process.Start(runPsi);
                                Environment.Exit(0);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[App] Source auto-update check error: {ex.Message}");
            }
        }
    }
}
