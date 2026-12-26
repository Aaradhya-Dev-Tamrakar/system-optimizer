using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinGovernor.Native;
using WinGovernor.Services;
using WinGovernor.Views;

namespace WinGovernor
{
    public partial class MainWindow : Window
    {
        private readonly RamOptimizerService _ramOptimizer;
        private readonly CpuOptimizerService _cpuOptimizer;
        private readonly TurboBoostService _turboBoost;
        private readonly StartupManagerService _startupManager;
        private readonly SystemTweakService _systemTweaks;
        private readonly HungProcessWatchdogService _hungWatchdog;

        private readonly TurboBoostView _boostView;
        private readonly StartupAndTweaksView _startupAndTweaksView;
        private readonly HungLogView _hungLogView;
        private readonly StorageView _storageView;
        private readonly FeedbackView _feedbackView;
        private readonly SettingsView _settingsView;
        private string? _lastCrash = PendingCrash.Read(); // read at startup, so a crash in this run waits for the next one

        private readonly DispatcherTimer _headerTimer;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _updateTimer = new() { Interval = UpdateInterval };
        private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(6);
        private static readonly TimeSpan UpdateRetry = TimeSpan.FromMinutes(15); // at logon the network is often not up yet
        private TrayIconManager? _trayManager;
        private bool _isSyncingStartupCheck;
        private bool _isSyncingTrayCheck;

        /// <summary>Shrinks the whole interface when the window is smaller than the layout needs, so nothing is cut off. Never enlarges it.</summary>
        public static double FitScale(double width, double height) => Math.Min(1, Math.Min(width / 1080, height / 560));

        public MainWindow()
        {
            InitializeComponent();

            // Small or highly scaled screens have less room than the default size, which would push the title bar off screen.
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width);
            Height = Math.Min(Height, area.Height);
            SizeChanged += (s, e) =>
            {
                double scale = FitScale(ActualWidth, ActualHeight);
                RootGrid.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
            };

            TxtVersion.Text = $"v{TelemetryService.AppVersion()}";

            // Initialize Services
            _ramOptimizer = new RamOptimizerService();
            _cpuOptimizer = new CpuOptimizerService();
            _turboBoost = new TurboBoostService(_ramOptimizer, _cpuOptimizer);
            _startupManager = new StartupManagerService();
            _systemTweaks = new SystemTweakService();
            _hungWatchdog = new HungProcessWatchdogService();

            // Initialize Views
            _boostView = new TurboBoostView(_ramOptimizer, _turboBoost, _cpuOptimizer);
            _startupAndTweaksView = new StartupAndTweaksView(_startupManager, _systemTweaks);
            _hungLogView = new HungLogView(_hungWatchdog);
            _storageView = new StorageView();
            _feedbackView = new FeedbackView();
            _settingsView = new SettingsView(_ramOptimizer, _cpuOptimizer, _hungWatchdog, _startupManager);
            _storageView.OnStatusNotification += (msg) => ShowNotification(msg);
            _feedbackView.OnStatusNotification += (msg) => ShowNotification(msg);
            _feedbackView.OnJoinInsiderRequested += InsiderOverlay.Open;
            _feedbackView.OnChannelOrConsentChanged += () => _settingsView.Refresh();
            _settingsView.OnStatusNotification += (msg) => ShowNotification(msg);
            _settingsView.OnMinimizeToTrayChanged += SyncMinimizeToTrayCheck;
            _settingsView.OnStartWithWindowsRequested += ApplyStartWithWindows;
            _settingsView.OnJoinInsiderRequested += InsiderOverlay.Open;
            _settingsView.OnLeaveInsiderRequested += LeaveInsider;
            SyncMinimizeToTrayCheck(AppPreferences.MinimizeToTray);
            IsVisibleChanged += (s, e) => { AskConsentIfNeeded(); OfferCrashReport(); OfferPinTip(); };

            // Connect notifications
            _boostView.OnStatusNotification += (msg) => ShowNotification(msg);
            _startupAndTweaksView.OnStatusNotification += (msg) => ShowNotification(msg);
            _hungLogView.OnStatusNotification += (msg) => ShowNotification(msg);

            // Watchdog live notifications & badge
            _hungWatchdog.OnHungDetected += (record) =>
            {
                Dispatcher.Invoke(() =>
                {
                    TelemetryService.Current.Count("hang");
                    TelemetryService.Current.Track("hang", appName: record.ProcessName);
                    ShowNotification($"Hung detected: {record.ProcessName} (PID {record.PID})", "▲");
                    UpdateHungBadge();
                });
            };
            _hungWatchdog.OnHungRecovered += (record) =>
            {
                Dispatcher.Invoke(() =>
                {
                    TelemetryService.Current.Track("hang_end", new() { ["seconds"] = Math.Round(record.HangDurationSeconds) }, record.ProcessName);
                    ShowNotification($"Recovered: {record.ProcessName} after {record.DisplayDuration}");
                    UpdateHungBadge();
                });
            };

            _cpuOptimizer.OnCpuAutoTamed += (res) =>
            {
                Dispatcher.Invoke(() =>
                {
                    var telemetry = TelemetryService.Current;
                    telemetry.Count("autotame");
                    var data = new Dictionary<string, object?> { ["count"] = res.TamedCount };
                    if (telemetry.ShareAppNames)
                        data["apps"] = res.TamedProcesses.Select(p => TelemetryService.SanitizeName(p.Split(" (")[0])).ToList();
                    telemetry.Track("throttled", data);
                    ShowNotification($"Auto-tame: {res.TamedCount} background processes set to EcoQoS.");
                });
            };

            _turboBoost.OnProfileChanged += UpdateModeBadge;

            // Set default view and pause inactive views
            MainContent.Content = _boostView;
            _boostView.ResumeMonitoring();
            _hungLogView.PauseMonitoring();

            // Timer for header CPU and RAM updates
            _headerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _headerTimer.Tick += (s, e) =>
            {
                double cpu = _cpuOptimizer.GetSystemCpuUsage();
                var metrics = _ramOptimizer.GetMemoryMetrics();
                TxtHeaderCpu.Text = $"CPU: {cpu:F0}%";
                TxtHeaderRam.Text = $"RAM: {metrics.InUsePercent:F0}%";
                TxtServiceStatus.Text = $"Hang watchdog running · Auto-clean {(_ramOptimizer.AutoCleanEnabled ? "on" : "off")} · Auto-tame {(_cpuOptimizer.AutoTameEnabled ? "on" : "off")}";
                _trayManager?.UpdateStatus(cpu, metrics.InUsePercent);
            };
            _headerTimer.Start();

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _toastTimer.Tick += (s, e) =>
            {
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300));
                ToastBanner.BeginAnimation(OpacityProperty, fadeOut);
                _toastTimer.Stop();
            };

            _updateTimer.Tick += (s, e) => _ = CheckForUpdatesAsync(interactive: false);

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private System.Windows.Media.Brush GetBrush(string key, string fallbackHex = "#3B82F6")
        {
            try
            {
                if (TryFindResource(key) is System.Windows.Media.Brush b) return b;
            }
            catch { }
            return (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom(fallbackHex)!;
        }

        private void BtnTheme_Click(object sender, RoutedEventArgs e)
        {
            ThemeService.Toggle();
            ShowNotification(ThemeService.Current == AppTheme.Dark ? "Dark theme enabled." : "Light theme enabled.");
        }

        private void UpdateThemeButton()
        {
            // Button shows the theme you will switch TO.
            BtnTheme.Content = ThemeService.Current == AppTheme.Dark ? "" : ""; // Segoe Fluent: Brightness / QuietHours
        }

        private void UpdateModeBadge(BoostProfile profile)
        {
            Dispatcher.Invoke(() =>
            {
                _trayManager?.SetActiveProfile(profile);
                if (profile == BoostProfile.GameMode)
                {
                    TxtBadgeMode.Text = "● GAME BOOST";
                    TxtBadgeMode.Foreground = GetBrush("AccentRed", "#F43F5E");
                    BadgeMode.Background = GetBrush("BadgeBgDanger", "#2A1319");
                    BadgeMode.BorderBrush = GetBrush("BadgeBorderDanger", "#501E29");
                }
                else if (profile == BoostProfile.WorkMode)
                {
                    TxtBadgeMode.Text = "● WORK BOOST";
                    TxtBadgeMode.Foreground = GetBrush("AccentPrimary", "#3B82F6");
                    BadgeMode.Background = GetBrush("BadgeBgPrimary", "#0F2238");
                    BadgeMode.BorderBrush = GetBrush("BadgeBorderPrimary", "#1B3B60");
                }
                else if (profile == BoostProfile.StudyMode)
                {
                    TxtBadgeMode.Text = "● STUDY MODE";
                    TxtBadgeMode.Foreground = GetBrush("AccentBlue", "#60A5FA");
                    BadgeMode.Background = GetBrush("BadgeBgInfo", "#171B38");
                    BadgeMode.BorderBrush = GetBrush("BadgeBorderInfo", "#2B3264");
                }
                else if (profile == BoostProfile.CallMode)
                {
                    TxtBadgeMode.Text = "● CALL BOOST";
                    TxtBadgeMode.Foreground = GetBrush("AccentGreen", "#10B981");
                    BadgeMode.Background = GetBrush("BadgeBgSuccess", "#0B271E");
                    BadgeMode.BorderBrush = GetBrush("BadgeBorderSuccess", "#144A37");
                }
                else if (profile == BoostProfile.IdleMode)
                {
                    TxtBadgeMode.Text = "● IDLE BOOST";
                    TxtBadgeMode.Foreground = GetBrush("AccentCyan", "#06B6D4");
                    BadgeMode.Background = GetBrush("BadgeBgInfo", "#171B38");
                    BadgeMode.BorderBrush = GetBrush("BadgeBorderInfo", "#2B3264");
                }
                else
                {
                    TxtBadgeMode.Text = "● Standard";
                    TxtBadgeMode.Foreground = GetBrush("TextSecondary", "#94A3B8");
                    BadgeMode.Background = GetBrush("BadgeBgDefault", "#131824");
                    BadgeMode.BorderBrush = GetBrush("BorderCard", "#1E293B");
                }
            });
        }

        /// <summary>Boot launch: set up the tray and services without ever showing the window.</summary>
        public void StartInTray()
        {
            new WindowInteropHelper(this).EnsureHandle();
            MainWindow_Loaded(this, new RoutedEventArgs());
            _trayManager?.UpdateTooltip("WinGovernor — Running in background");
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MainWindow_Loaded; // runs once, whether from Loaded or StartInTray
            UpdateThemeButton();
            UpdateModeBadge(_turboBoost.ActiveProfile);
            ThemeService.ThemeChanged += _ =>
            {
                UpdateThemeButton();
                UpdateModeBadge(_turboBoost.ActiveProfile);
            };
            try
            {
                _trayManager = new TrayIconManager(this);
                _trayManager.Initialize();
                if (UpdateService.ConsumePendingUpdatedNotice(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath) is { } updatedVersion)
                {
                    _trayManager.Notify($"Updated to WinGovernor v{updatedVersion}", "WinGovernor updated automatically in the background.");
                }
                _trayManager.OnQuickCleanRequested += () => BtnQuickClean_Click(this, new RoutedEventArgs());
                _trayManager.OnNotificationClicked += () =>
                {
                    ShowFromTray();
                    _ = CheckForUpdatesAsync(interactive: true);
                };
                _trayManager.SetActiveProfile(_turboBoost.ActiveProfile);
                _trayManager.OnProfileRequested += profile =>
                {
                    Dispatcher.Invoke(async () =>
                    {
                        // Picking the active profile again turns it off, like the cards.
                        if (profile == BoostProfile.None || profile == _turboBoost.ActiveProfile)
                            await _turboBoost.DeactivateBoostAsync();
                        else
                            await _turboBoost.ActivateBoostAsync(profile);
                    });
                };
            }
            catch { }
            UpdateHungBadge();

            // Sync Start with Windows checkbox
            _startupManager.OnGovernorStartupChanged += (enabled) =>
            {
                Dispatcher.Invoke(() =>
                {
                    _isSyncingStartupCheck = true;
                    ChkStartWithWindows.IsChecked = enabled;
                    _isSyncingStartupCheck = false;
                    if (MainContent.Content == _settingsView) _settingsView.Refresh();
                });
            };

            _isSyncingStartupCheck = true;
            if (App.IsPortableSession)
            {
                ChkStartWithWindows.IsEnabled = false;
                ChkStartWithWindows.ToolTip = "Install WinGovernor to start it with Windows.";
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                if (!App.IsPortableSession) _startupManager.MigrateAndHealAutostart();
                bool enabledNow = !App.IsPortableSession && _startupManager.IsGovernorStartupEnabled();
                Dispatcher.Invoke(() =>
                {
                    _isSyncingStartupCheck = true;
                    ChkStartWithWindows.IsChecked = enabledNow;
                    _isSyncingStartupCheck = false;
                    if (MainContent.Content == _settingsView) _settingsView.Refresh();
                });
            });
            _isSyncingStartupCheck = false;

            _updateTimer.Start();
            _ = CheckForUpdatesAsync(interactive: false);
        }

        /// <summary>Shown only when the window is actually visible, so a silent start at logon never asks.</summary>
        private void AskConsentIfNeeded()
        {
            if (!IsVisible || TelemetryService.Current.HasAnswered) return;
            ConsentOverlay.Visibility = Visibility.Visible;
        }

        /// <summary>Opens the feedback form filled in with the crash that ended the last run. The user decides whether to send it.</summary>
        private void OfferCrashReport()
        {
            if (!IsVisible || _lastCrash is not { } crash) return;
            _lastCrash = null;
            PendingCrash.Clear();
            NavFeedback.IsChecked = true;
            Nav_Click(NavFeedback, new RoutedEventArgs());
            _feedbackView.ShowCrash(crash);
        }

        private void OfferPinTip()
        {
            if (IsVisible && PinTip.ShouldShow()) PinTipBar.Visibility = Visibility.Visible;
        }

        private void BtnPinTip_Click(object sender, RoutedEventArgs e) => PinTipBar.Visibility = Visibility.Collapsed;

        private void ChkConsentHealth_Changed(object sender, RoutedEventArgs e)
        {
            bool on = ChkConsentHealth.IsChecked == true;
            ChkConsentNames.IsEnabled = on;
            if (!on) ChkConsentNames.IsChecked = false;
        }

        private void BtnConsentSave_Click(object sender, RoutedEventArgs e)
        {
            bool health = ChkConsentHealth.IsChecked == true;
            TelemetryService.Current.SetConsent(health, health && ChkConsentNames.IsChecked == true);
            ConsentOverlay.Visibility = Visibility.Collapsed;
            _feedbackView.Load();
            ShowNotification(health ? "Thanks. Sharing is on." : "Nothing will be shared.");
        }

        private void InsiderOverlay_Joined()
        {
            _feedbackView.Load();
            _settingsView.Refresh();
            ShowNotification("You are on the Insider channel. Nightly builds are offered as updates.");
            _ = CheckForUpdatesAsync(interactive: false);
        }

        private void LeaveInsider()
        {
            TelemetryService.Current.SetInsider(false);
            _feedbackView.Load();
            _settingsView.Refresh();
            ShowNotification("You are back on the Stable channel. Sharing is still on.");
            _ = CheckForUpdatesAsync(interactive: false);
        }

        private void LnkPolicy_Click(object sender, RoutedEventArgs e) => FeedbackView.OpenPolicy();

        private void SyncMinimizeToTrayCheck(bool enabled)
        {
            _isSyncingTrayCheck = true;
            ChkMinimizeToTray.IsChecked = enabled;
            _isSyncingTrayCheck = false;
        }

        private void ChkMinimizeToTray_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingTrayCheck) return;
            bool enabled = ChkMinimizeToTray.IsChecked == true;
            AppPreferences.MinimizeToTray = enabled;
            if (MainContent.Content == _settingsView) _settingsView.Refresh();
        }

        private void ChkStartWithWindows_Changed(object sender, RoutedEventArgs e)
        {
            if (_isSyncingStartupCheck || App.IsPortableSession) return;
            ApplyStartWithWindows(ChkStartWithWindows.IsChecked == true);
        }

        private void ApplyStartWithWindows(bool enable)
        {
            if (App.IsPortableSession) return;
            if (!_startupManager.SetGovernorStartup(enable))
            {
                bool actual = _startupManager.IsGovernorStartupEnabled();
                _isSyncingStartupCheck = true;
                ChkStartWithWindows.IsChecked = actual;
                _isSyncingStartupCheck = false;
                if (MainContent.Content == _settingsView) _settingsView.Refresh();
                ShowNotification(enable && !_startupManager.CanEnableGovernorStartup()
                    ? "Install WinGovernor in Program Files to start it with Windows."
                    : "WinGovernor could not change the Windows startup task.");
                return;
            }
            _isSyncingStartupCheck = true;
            ChkStartWithWindows.IsChecked = enable;
            _isSyncingStartupCheck = false;
            ShowNotification(enable
                ? "WinGovernor registered to start with Windows."
                : "WinGovernor removed from Windows startup.");
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (AppPreferences.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                ShowNotification("WinGovernor is still running in background.");
            }
            else
            {
                _headerTimer.Stop();
                _toastTimer.Stop();
                _updateTimer.Stop();
                _trayManager?.Dispose();
                _ramOptimizer.Dispose();
                _cpuOptimizer.Dispose();
                _hungWatchdog.Dispose();
            }
        }

        private void UpdateHungBadge()
        {
            int count = _hungWatchdog.GetActiveHangCount();
            if (count > 0)
            {
                TxtHungBadge.Text = count.ToString();
                BadgeHungCount.Visibility = Visibility.Visible;
            }
            else
            {
                BadgeHungCount.Visibility = Visibility.Collapsed;
            }
        }

        private void Nav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton rb && rb.Tag is string tag)
            {
                // Pause background monitoring on inactive views
                _boostView.PauseMonitoring();
                _hungLogView.PauseMonitoring();

                switch (tag)
                {
                    case "Boost":
                        MainContent.Content = _boostView;
                        _boostView.ResumeMonitoring();
                        break;
                    case "Tweaks":
                        MainContent.Content = _startupAndTweaksView;
                        break;
                    case "Storage":
                        MainContent.Content = _storageView;
                        break;
                    case "Feedback":
                        _feedbackView.Load();
                        MainContent.Content = _feedbackView;
                        break;
                    case "HungLog":
                        MainContent.Content = _hungLogView;
                        _hungLogView.ResumeMonitoring();
                        break;
                }
            }
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e)
        {
            _boostView.PauseMonitoring();
            _hungLogView.PauseMonitoring();
            NavBoost.IsChecked = false;
            NavTweaks.IsChecked = false;
            NavHungLog.IsChecked = false;
            NavStorage.IsChecked = false;
            NavFeedback.IsChecked = false;
            _settingsView.Refresh();
            MainContent.Content = _settingsView;
        }

        private async void BtnQuickClean_Click(object sender, RoutedEventArgs e)
        {
            TelemetryService.Current.Count("quickclean");
            BtnQuickClean.IsEnabled = false;
            string originalContent = BtnQuickClean.Content?.ToString() ?? "Quick Clean";
            BtnQuickClean.Content = "Cleaning…";

            try
            {
                var ramTask = _ramOptimizer.DeepCleanRamAsync();
                var cpuTask = _cpuOptimizer.CleanCpuBusyProcessesAsync(minCpuThreshold: 4.0);

                await Task.WhenAll(ramTask, cpuTask);

                long freed = await ramTask;
                var cpuResult = await cpuTask;

                double mb = freed / (1024.0 * 1024.0);
                if (mb > 0)
                {
                    if (cpuResult.TamedCount > 0)
                    {
                        ShowNotification($"Quick Clean: {mb:F0} MB RAM freed, {cpuResult.TamedCount} processes set to EcoQoS.");
                    }
                    else
                    {
                        ShowNotification($"Quick Clean: {mb:F0} MB RAM freed. No CPU hogs.");
                    }
                }
                else
                {
                    if (cpuResult.TamedCount > 0)
                    {
                        ShowNotification($"Quick Clean: nothing to free, {cpuResult.TamedCount} processes set to EcoQoS.");
                    }
                    else
                    {
                        ShowNotification("Quick Clean: nothing to free. No CPU hogs.");
                    }
                }
            }
            catch { }
            finally
            {
                BtnQuickClean.Content = originalContent;
                BtnQuickClean.IsEnabled = true;
            }
        }

        public void ShowNotification(string message, string icon = "●")
        {
            // Views flag warnings with a leading "▲ " in the message text.
            if (message.StartsWith("▲ ")) { icon = "▲"; message = message[2..]; }
            Dispatcher.Invoke(() =>
            {
                TxtToastIcon.Text = icon;
                TxtToastIcon.Foreground = GetBrush(icon == "▲" ? "AccentOrange" : "AccentPrimary");
                TxtNotification.Text = message;

                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
                ToastBanner.BeginAnimation(OpacityProperty, fadeIn);

                _toastTimer.Stop();
                _toastTimer.Start();
            });
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            RadioButton? nav = (ctrl, e.Key) switch
            {
                (true, Key.D1 or Key.NumPad1) => NavBoost,
                (true, Key.D2 or Key.NumPad2) => NavTweaks,
                (true, Key.D3 or Key.NumPad3) => NavHungLog,
                (true, Key.D4 or Key.NumPad4) => NavStorage,
                (true, Key.D5 or Key.NumPad5) => NavFeedback,
                _ => null
            };

            if (nav != null)
            {
                nav.IsChecked = true;
                Nav_Click(nav, e);
            }
            else if (e.Key == Key.F5 || (ctrl && e.Key == Key.R))
            {
                if (MainContent.Content == _boostView) _boostView.UpdateMemoryUi();
                else if (MainContent.Content == _startupAndTweaksView) _startupAndTweaksView.LoadData();
                else if (MainContent.Content == _hungLogView) _hungLogView.RefreshData();
                else if (MainContent.Content == _settingsView) _settingsView.Refresh();
                ShowNotification("Refreshed.");
            }
            else if (ctrl && e.Key == Key.OemComma)
            {
                BtnSettings_Click(BtnSettings, e);
            }
            else if (ctrl && e.Key == Key.T)
            {
                BtnTheme_Click(BtnTheme, e);
            }
            else if (e.Key == Key.Escape && ToastBanner.Opacity > 0)
            {
                _toastTimer.Stop();
                ToastBanner.BeginAnimation(OpacityProperty, null);
                ToastBanner.Opacity = 0;
            }
            else
            {
                base.OnPreviewKeyDown(e);
                return;
            }
            e.Handled = true;
        }

        #region Window Controls
        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            if (AppPreferences.MinimizeToTray)
            {
                Hide();
            }
            else
            {
                WindowState = WindowState.Minimized;
            }
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        // A maximized WindowChrome window overhangs every screen edge by the resize frame + padded border;
        // inset the content by that much so the caption buttons, scrollbar and footer stay on screen.
        private void Window_StateChanged(object? sender, EventArgs e)
        {
            bool maximized = WindowState == WindowState.Maximized;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            uint dpi = (uint)Math.Round(96 * scale.DpiScaleX);
            double frame = maximized
                ? (NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXFRAME, dpi)
                   + NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXPADDEDBORDER, dpi)) / scale.DpiScaleX
                : 0;
            RootGrid.Margin = new Thickness(frame);
            BorderThickness = new Thickness(maximized ? 0 : 1);
            BtnMaximize.Content = maximized ? "\uE923" : "\uE922";
            BtnMaximize.ToolTip = maximized ? "Restore" : "Maximize";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(interactive: true);

        private void ShowUpdateDot(string? version)
        {
            string label = version == null ? "Check for updates" : $"Update to v{version}";
            UpdateDot.Visibility = version == null ? Visibility.Collapsed : Visibility.Visible;
            BtnUpdate.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(BtnUpdate, label);
        }

        private bool IsIdleForAutoUpdate() =>
            !(IsVisible && WindowState != WindowState.Minimized)
            && _turboBoost.ActiveProfile == BoostProfile.None
            && !_storageView.IsScanning;

        /// <summary>Quiet mode marks the download button and announces each version once; interactive mode reports every outcome and offers to install.</summary>
        private async Task CheckForUpdatesAsync(bool interactive)
        {
            if (!BtnUpdate.IsEnabled) return; // a check, its question or a download is already running
            BtnUpdate.IsEnabled = false;
            object? previousToolTip = BtnUpdate.ToolTip;
            bool checkedInsider = TelemetryService.Current.Insider;
            if (interactive)
            {
                BtnUpdate.ToolTip = "Checking for updates...";
                ShowNotification("Checking for updates...");
            }
            try
            {
                var update = await UpdateService.CheckAsync(checkedInsider);
                if (UpdateService.ShouldDiscardCheckResult(checkedInsider, TelemetryService.Current.Insider))
                {
                    _updateTimer.Interval = UpdateRetry;
                    return;
                }
                _updateTimer.Interval = UpdateInterval;
                ShowUpdateDot(update == null ? null : UpdateService.Display(update.Version));
                if (update == null)
                {
                    UpdateService.ClearAutoUpdateFailures(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath);
                    if (interactive) ShowNotification($"You're on the latest version (v{TelemetryService.AppVersion()}).");
                    return;
                }
                string version = UpdateService.Display(update.Version);
                if (!interactive)
                {
                    bool windowOpen = IsVisible && WindowState != WindowState.Minimized;
                    bool turboBoostActive = _turboBoost.ActiveProfile != BoostProfile.None;
                    bool storageScanRunning = _storageView.IsScanning;
                    string? currentExe = Environment.ProcessPath;
                    bool isManaged = !string.IsNullOrWhiteSpace(currentExe) && ManagedInstall.IsManagedExecutable(currentExe);
                    bool isProtected = isManaged && ManagedInstall.IsProtectedExecutable(currentExe!);
                    bool isDevBuild = !string.IsNullOrWhiteSpace(currentExe) && System.IO.File.Exists(System.IO.Path.ChangeExtension(currentExe, ".dll"));
                    int failedAttempts = UpdateService.GetAutoUpdateFailures(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath, update.Version);
                    bool autoUpdateEnabled = AppPreferences.AutoUpdate;

                    if (UpdateService.CanAutoUpdate(
                        autoUpdateEnabled: autoUpdateEnabled,
                        insider: checkedInsider,
                        isPortableSession: App.IsPortableSession,
                        isManagedExecutable: isManaged,
                        isProtectedExecutable: isProtected,
                        isDevBuild: isDevBuild,
                        windowOpen: windowOpen,
                        turboBoostActive: turboBoostActive,
                        storageScanRunning: storageScanRunning,
                        targetVersion: update.Version,
                        failedAttemptsForVersion: failedAttempts))
                    {
                        try
                        {
                            await UpdateService.InstallAsync(update, progress: null, silent: true, canProceed: IsIdleForAutoUpdate);
                            UpdateService.ClearAutoUpdateFailures(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath);
                            _trayManager?.Dispose();
                            Application.Current.Shutdown();
                            return;
                        }
                        catch (OperationCanceledException)
                        {
                            _updateTimer.Interval = UpdateRetry;
                            return;
                        }
                        catch (UpdateRelaunchException ex)
                        {
                            UpdateService.ClearAutoUpdateFailures(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath);
                            System.Diagnostics.Debug.WriteLine($"[AutoUpdate] Post-swap relaunch failed for v{version}: {ex}");
                            _trayManager?.Notify($"WinGovernor v{version} installed", "Restart WinGovernor to finish updating.");
                            return;
                        }
                        catch (Exception ex)
                        {
                            int failures = UpdateService.RecordAutoUpdateFailure(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath, update.Version);
                            System.Diagnostics.Debug.WriteLine($"[AutoUpdate] Attempt {failures}/{UpdateService.MaxAutoUpdateAttempts} failed for v{version}: {ex}");
                            _updateTimer.Interval = UpdateRetry;
                            if (failures < UpdateService.MaxAutoUpdateAttempts) return;
                        }
                    }
                    else if (UpdateService.IsTransientlyDeferred(
                        autoUpdateEnabled: autoUpdateEnabled,
                        insider: checkedInsider,
                        isPortableSession: App.IsPortableSession,
                        isManagedExecutable: isManaged,
                        isProtectedExecutable: isProtected,
                        isDevBuild: isDevBuild,
                        windowOpen: windowOpen,
                        turboBoostActive: turboBoostActive,
                        storageScanRunning: storageScanRunning,
                        targetVersion: update.Version,
                        failedAttemptsForVersion: failedAttempts))
                    {
                        _updateTimer.Interval = UpdateRetry;
                    }

                    if (!UpdateService.ShouldAnnounce(update.Version, windowOpen)) return;
                    if (windowOpen) ShowNotification($"Update v{version} is available. Click the download button to install.");
                    else _trayManager?.Notify($"WinGovernor v{version} is available", "Click to update. Nothing is installed until you agree.");
                    return;
                }

                var answer = MessageBox.Show(this,
                    $"WinGovernor v{version} is available (you have v{TelemetryService.AppVersion()}).\n\nDownload it and restart now?",
                    "Update available", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;

                ShowNotification($"Downloading v{version}...");
                _toastTimer.Stop();
                // Progress<T> reports on the UI thread; update the text in place so the toast doesn't re-fade each tick.
                await UpdateService.InstallAsync(update, new Progress<int>(pct =>
                {
                    TxtNotification.Text = pct >= 0 ? $"Downloading v{version}... {pct}%" : $"Downloading v{version}...";
                    // On a slow connection 1% can take longer than a toast lasts, so keep it up until the download ends.
                    _toastTimer.Stop();
                    ToastBanner.BeginAnimation(OpacityProperty, null);
                    ToastBanner.Opacity = 1;
                }));
                _trayManager?.Dispose();
                Application.Current.Shutdown();
            }
            catch (UpdateRelaunchException ex)
            {
                UpdateService.ClearAutoUpdateFailures(Microsoft.Win32.Registry.CurrentUser, UpdateService.DefaultKeyPath);
                if (interactive) ShowNotification($"Update installed — restart WinGovernor to finish ({ex.InnerException?.Message ?? ex.Message}).");
                System.Diagnostics.Debug.WriteLine($"[Update] {ex}");
            }
            catch (Exception ex)
            {
                if (interactive) ShowNotification($"▲ Update failed: {ex.Message}");
                else _updateTimer.Interval = UpdateRetry;
                System.Diagnostics.Debug.WriteLine($"[Update] {ex}");
            }
            finally
            {
                if (interactive && BtnUpdate.ToolTip as string == "Checking for updates...")
                    BtnUpdate.ToolTip = previousToolTip;
                BtnUpdate.IsEnabled = true;
            }
        }
        #endregion
    }
}
