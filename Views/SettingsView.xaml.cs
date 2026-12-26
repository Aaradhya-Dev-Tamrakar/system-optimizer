using System;
using System.Windows;
using System.Windows.Controls;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    public partial class SettingsView : UserControl
    {
        private readonly RamOptimizerService _ramOptimizer;
        private readonly CpuOptimizerService _cpuOptimizer;
        private readonly HungProcessWatchdogService _hungWatchdog;
        private readonly StartupManagerService _startupManager;
        private bool _isRefreshing = true;

        public event Action<string>? OnStatusNotification;
        public event Action<bool>? OnMinimizeToTrayChanged;
        public event Action<bool>? OnStartWithWindowsRequested;
        public event Action? OnJoinInsiderRequested;
        public event Action? OnLeaveInsiderRequested;

        public SettingsView(
            RamOptimizerService ramOptimizer,
            CpuOptimizerService cpuOptimizer,
            HungProcessWatchdogService hungWatchdog,
            StartupManagerService startupManager)
        {
            InitializeComponent();
            _ramOptimizer = ramOptimizer;
            _cpuOptimizer = cpuOptimizer;
            _hungWatchdog = hungWatchdog;
            _startupManager = startupManager;

            Loaded += (_, _) =>
            {
                ThemeService.ThemeChanged -= OnThemeChanged;
                ThemeService.ThemeChanged += OnThemeChanged;
                Refresh();
            };
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;

            Refresh();
        }

        private void OnThemeChanged(AppTheme _)
        {
            Dispatcher.Invoke(SyncThemeUi);
        }

        private void SyncThemeUi()
        {
            bool wasRefreshing = _isRefreshing;
            _isRefreshing = true;
            try
            {
                bool isDark = ThemeService.Current == AppTheme.Dark;
                ToggleDarkTheme.IsChecked = isDark;
                TxtThemeState.Text = isDark
                    ? "Dark appearance active (Ctrl+T to switch)."
                    : "Light appearance active (Ctrl+T to switch).";
            }
            finally
            {
                _isRefreshing = wasRefreshing;
            }
        }

        public void Refresh()
        {
            _isRefreshing = true;
            try
            {
                // General & Startup
                bool isDark = ThemeService.Current == AppTheme.Dark;
                ToggleDarkTheme.IsChecked = isDark;
                TxtThemeState.Text = isDark
                    ? "Dark appearance active (Ctrl+T to switch)."
                    : "Light appearance active (Ctrl+T to switch).";

                ToggleMinimizeToTray.IsChecked = AppPreferences.MinimizeToTray;

                if (App.IsPortableSession)
                {
                    ToggleStartWithWindows.IsEnabled = false;
                    ToggleStartWithWindows.IsChecked = false;
                    TxtStartupNote.Text = "Install WinGovernor in Program Files to start it with Windows.";
                }
                else
                {
                    ToggleStartWithWindows.IsEnabled = true;
                    ToggleStartWithWindows.IsChecked = _startupManager.IsGovernorStartupEnabled();
                    TxtStartupNote.Text = "Launch silently in the tray when you sign in to Windows.";
                }

                bool isInsider = TelemetryService.Current.Insider;
                if (App.IsPortableSession)
                {
                    ToggleAutoUpdate.IsEnabled = false;
                    ToggleAutoUpdate.IsChecked = false;
                    TxtAutoUpdateNote.Text = "Install WinGovernor in Program Files to enable automatic updates.";
                }
                else if (isInsider)
                {
                    ToggleAutoUpdate.IsEnabled = false;
                    ToggleAutoUpdate.IsChecked = false;
                    TxtAutoUpdateNote.Text = "Automatic updates apply only to verified Stable releases. Return to Stable to re-enable.";
                }
                else
                {
                    ToggleAutoUpdate.IsEnabled = true;
                    ToggleAutoUpdate.IsChecked = AppPreferences.AutoUpdate;
                    TxtAutoUpdateNote.Text = "Silently installs verified Stable releases while idle in the tray.";
                }

                TxtUpdateChannel.Text = isInsider ? "Insider" : "Stable";
                TxtUpdateChannelNote.Text = isInsider
                    ? "Receiving nightly Insider builds."
                    : "Receiving verified Stable releases.";
                BtnJoinInsider.Visibility = Visibility.Visible;
                BtnJoinInsider.Content = isInsider ? "Return to Stable" : "Join Insider";
                System.Windows.Automation.AutomationProperties.SetName(
                    BtnJoinInsider,
                    isInsider ? "Return to Stable update channel" : "Join Insider update channel");

                // Automation & Watchdogs
                ToggleAutoCleanRam.IsChecked = _ramOptimizer.AutoCleanEnabled;
                ToggleAutoTameCpu.IsChecked = _cpuOptimizer.AutoTameEnabled;
                ToggleAutoKillHung.IsChecked = _hungWatchdog.AutoKillEnabled;

                int hungTimeout = Math.Clamp(_hungWatchdog.AutoKillTimeoutSeconds, 5, 300);
                SliderAutoKillTimeout.Value = hungTimeout;
                SliderAutoKillTimeout.IsEnabled = _hungWatchdog.AutoKillEnabled;
                TxtAutoKillTimeout.Text = $"{hungTimeout} s";

                // Storage Scanner
                int workers = AppPreferences.StorageMaxWorkers;
                SliderMaxWorkers.Value = workers;
                TxtMaxWorkers.Text = FormatWorkers(workers);

                int workerTimeout = AppPreferences.StorageWorkerTimeoutSeconds;
                SliderWorkerTimeout.Value = workerTimeout;
                TxtWorkerTimeout.Text = FormatTimeout(workerTimeout);
            }
            finally
            {
                _isRefreshing = false;
            }
        }

        internal static string FormatWorkers(int workers) =>
            workers == 1 ? "1 worker" : $"{workers} workers";

        internal static string FormatTimeout(int seconds) =>
            $"{seconds} s ({seconds / 60.0:F1} min)";

        private void ToggleDarkTheme_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing) return;
            AppTheme target = e.NewValue ? AppTheme.Dark : AppTheme.Light;
            if (ThemeService.Current != target)
            {
                ThemeService.Toggle();
                OnStatusNotification?.Invoke(target == AppTheme.Dark ? "Dark theme enabled." : "Light theme enabled.");
            }
        }

        private void ToggleMinimizeToTray_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing) return;
            if (!AppPreferences.TrySetMinimizeToTray(Microsoft.Win32.Registry.CurrentUser, AppPreferences.DefaultKeyPath, e.NewValue))
            {
                _isRefreshing = true;
                ToggleMinimizeToTray.IsChecked = !e.NewValue;
                _isRefreshing = false;
                OnStatusNotification?.Invoke("▲ Could not save Minimize to tray preference to the registry.");
                return;
            }
            OnMinimizeToTrayChanged?.Invoke(e.NewValue);
            OnStatusNotification?.Invoke(e.NewValue
                ? "Window will minimize to the system tray."
                : "Closing the window will exit WinGovernor.");
        }

        private void ToggleStartWithWindows_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing || App.IsPortableSession) return;
            OnStartWithWindowsRequested?.Invoke(e.NewValue);
            Refresh();
        }

        private void ToggleAutoUpdate_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing || App.IsPortableSession || TelemetryService.Current.Insider) return;
            if (!AppPreferences.TrySetAutoUpdate(Microsoft.Win32.Registry.CurrentUser, AppPreferences.DefaultKeyPath, e.NewValue))
            {
                _isRefreshing = true;
                ToggleAutoUpdate.IsChecked = !e.NewValue;
                _isRefreshing = false;
                OnStatusNotification?.Invoke("▲ Could not save Automatic updates preference to the registry.");
                return;
            }
            OnStatusNotification?.Invoke(e.NewValue
                ? "Automatic Stable updates enabled while idle in the tray."
                : "Automatic updates disabled. Use the title-bar button to update manually.");
        }

        private void BtnJoinInsider_Click(object sender, RoutedEventArgs e)
        {
            if (TelemetryService.Current.Insider)
            {
                OnLeaveInsiderRequested?.Invoke();
                return;
            }
            OnJoinInsiderRequested?.Invoke();
        }

        private void ToggleAutoCleanRam_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing) return;
            _ramOptimizer.AutoCleanEnabled = e.NewValue;
            OnStatusNotification?.Invoke(e.NewValue
                ? "RAM auto-clean watchdog enabled."
                : "RAM auto-clean watchdog disabled.");
        }

        private void ToggleAutoTameCpu_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing) return;
            _cpuOptimizer.AutoTameEnabled = e.NewValue;
            OnStatusNotification?.Invoke(e.NewValue
                ? "CPU EcoQoS auto-tame enabled."
                : "CPU EcoQoS auto-tame disabled.");
        }

        private void ToggleAutoKillHung_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isRefreshing) return;
            _hungWatchdog.AutoKillEnabled = e.NewValue;
            SliderAutoKillTimeout.IsEnabled = e.NewValue;
            OnStatusNotification?.Invoke(e.NewValue
                ? $"Auto-kill hung apps enabled ({_hungWatchdog.AutoKillTimeoutSeconds} s timeout)."
                : "Auto-kill hung apps disabled.");
        }

        private void SliderAutoKillTimeout_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtAutoKillTimeout == null) return;
            int seconds = Math.Clamp((int)Math.Round(e.NewValue), 5, 300);
            TxtAutoKillTimeout.Text = $"{seconds} s";
            if (_isRefreshing) return;
            _hungWatchdog.AutoKillTimeoutSeconds = seconds;
        }

        private void SliderMaxWorkers_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtMaxWorkers == null) return;
            int workers = Math.Clamp((int)Math.Round(e.NewValue), 1, 6);
            TxtMaxWorkers.Text = FormatWorkers(workers);
            if (_isRefreshing) return;
            AppPreferences.StorageMaxWorkers = workers;
        }

        private void SliderWorkerTimeout_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtWorkerTimeout == null) return;
            int seconds = Math.Clamp((int)Math.Round(e.NewValue), AppPreferences.MinTimeoutSeconds, AppPreferences.MaxTimeoutSeconds);
            TxtWorkerTimeout.Text = FormatTimeout(seconds);
            if (_isRefreshing) return;
            AppPreferences.StorageWorkerTimeoutSeconds = seconds;
        }
    }
}
