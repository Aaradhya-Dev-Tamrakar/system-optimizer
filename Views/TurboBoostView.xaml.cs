using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WinGovernor.Models;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    public partial class TurboBoostView : UserControl
    {
        private readonly RamOptimizerService _ramOptimizer;
        private readonly TurboBoostService _turboBoost;
        private readonly CpuOptimizerService _cpuOptimizer;
        private readonly PowerPlanService _powerPlans = new();
        private readonly DispatcherTimer _timer;
        private int _uiTickCount = 0;
        private bool _isSyncingToggles;

        public event Action<string>? OnStatusNotification;

        public TurboBoostView(RamOptimizerService ramOptimizer, TurboBoostService turboBoost, CpuOptimizerService cpuOptimizer)
        {
            InitializeComponent();
            _ramOptimizer = ramOptimizer;
            _turboBoost = turboBoost;
            _cpuOptimizer = cpuOptimizer;

            _turboBoost.OnLogMessage += LogMessage;
            _turboBoost.OnProfileChanged += ProfileChanged;
            _ramOptimizer.OnAutoCleanPerformed += _ =>
                Dispatcher.Invoke(() => LogMessage("[Auto-Watchdog] Automatic RAM cleanup completed."));
            _cpuOptimizer.OnCpuAutoTamed += (res) =>
            {
                Dispatcher.Invoke(() =>
                {
                    LogMessage($"[Auto-Watchdog] {res.Summary}");
                    OnStatusNotification?.Invoke($"Auto-tame: {res.TamedCount} background processes set to EcoQoS.");
                });
            };
            _cpuOptimizer.OnCpuCleanPerformed += (res) =>
            {
                Dispatcher.Invoke(() =>
                {
                    LogMessage($"[CPU Clean] {res.Summary}");
                });
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) =>
            {
                UpdateMemoryUi();
                UpdateCpuUi();
            };
            _timer.Start();

            _isSyncingToggles = true;
            ToggleAutoClean.IsChecked = _ramOptimizer.AutoCleanEnabled;
            TxtAutoCleanInfo.Text = _ramOptimizer.DescribeAutoCleanTriggers(_ramOptimizer.GetMemoryMetrics().TotalPhysicalGB);
            ToggleAutoTameCpu.IsChecked = _cpuOptimizer.AutoTameEnabled;
            _isSyncingToggles = false;
            UpdateMemoryUi();
            UpdateCpuUi();

            ThemeService.ThemeChanged += _ =>
            {
                ProfileChanged(_turboBoost.ActiveProfile);
                UpdateCpuUi();
            };

            Loaded += (s, e) => { RootScrollViewer.ScrollToTop(); _ = RefreshPowerPlansAsync(); };
        }

        private async System.Threading.Tasks.Task RefreshPowerPlansAsync()
        {
            try
            {
                var plans = await System.Threading.Tasks.Task.Run(() => _powerPlans.GetPlans());
                IcPowerPlans.ItemsSource = plans;
                var active = plans.Find(p => p.IsActive);
                TxtActivePowerPlan.Text = active != null ? $"Active: {active.Name}" : "Active: unknown";
            }
            catch
            {
                TxtActivePowerPlan.Text = "Active: unavailable";
            }
        }

        private async void PowerPlan_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.Tag is Guid id)
            {
                bool ok = await System.Threading.Tasks.Task.Run(() => _powerPlans.SetActivePlan(id));
                await RefreshPowerPlansAsync();
                if (ok)
                {
                    string name = TxtActivePowerPlan.Text.Replace("Active: ", "");
                    LogMessage($"Power plan switched to {name}.");
                    OnStatusNotification?.Invoke($"Power plan: {name}");
                }
                else
                {
                    OnStatusNotification?.Invoke("▲ Could not switch power plan.");
                }
            }
        }

        private void ScrollViewer_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
        {
            e.Handled = true;
        }

        public void PauseMonitoring()
        {
            _timer.Stop();
        }

        public void ResumeMonitoring()
        {
            _isSyncingToggles = true;
            ToggleAutoClean.IsChecked = _ramOptimizer.AutoCleanEnabled;
            ToggleAutoTameCpu.IsChecked = _cpuOptimizer.AutoTameEnabled;
            _isSyncingToggles = false;

            if (!_timer.IsEnabled)
            {
                _timer.Start();
                UpdateMemoryUi();
            }
        }

        public void UpdateMemoryUi()
        {
            var metrics = _ramOptimizer.GetMemoryMetrics();

            TxtInUse.Text = $"{metrics.InUseGB:F1} GB ({metrics.InUsePercent:F0}%)";
            double? standby = metrics.StandbyPercent;
            double? free = metrics.FreePercent;
            TxtStandby.Text = standby.HasValue ? $"{metrics.StandbyGB:F1} GB ({standby:F0}%)" : "Unavailable";
            TxtFree.Text = free.HasValue ? $"{metrics.FreeGB:F1} GB ({free:F0}%)" : "Unavailable";

            RamBarContainer.Visibility = standby.HasValue && free.HasValue ? Visibility.Visible : Visibility.Hidden;
            if (!standby.HasValue || !free.HasValue)
                return;

            ColInUse.Width = new GridLength(Math.Max(1, metrics.InUsePercent), GridUnitType.Star);
            ColStandby.Width = new GridLength(Math.Max(1, standby.Value), GridUnitType.Star);
            ColFree.Width = new GridLength(Math.Max(1, free.Value), GridUnitType.Star);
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

        private Style? GetStyle(string key)
        {
            try
            {
                return TryFindResource(key) as Style;
            }
            catch { }
            return null;
        }

        private void UpdateCpuUi()
        {
            double cpu = _cpuOptimizer.GetSystemCpuUsage();
            PbCpuUsage.Value = cpu;

            if (cpu < 40.0)
            {
                TxtCpuLoadStatus.Text = $"Optimal ({cpu:F0}%)";
                TxtCpuLoadStatus.Foreground = GetBrush("AccentGreen", "#10B981");
                BadgeCpuLoad.Background = GetBrush("BadgeBgSuccess", "#0B271E");
                BadgeCpuLoad.BorderBrush = GetBrush("BadgeBorderSuccess", "#144A37");
            }
            else if (cpu < 70.0)
            {
                TxtCpuLoadStatus.Text = $"Moderate ({cpu:F0}%)";
                TxtCpuLoadStatus.Foreground = GetBrush("AccentYellow", "#EAB308");
                BadgeCpuLoad.Background = GetBrush("BadgeBgWarning", "#291E0E");
                BadgeCpuLoad.BorderBrush = GetBrush("BadgeBorderWarning", "#4D3819");
            }
            else
            {
                TxtCpuLoadStatus.Text = $"High Load ({cpu:F0}%)";
                TxtCpuLoadStatus.Foreground = GetBrush("AccentRed", "#F43F5E");
                BadgeCpuLoad.Background = GetBrush("BadgeBgDanger", "#2A1319");
                BadgeCpuLoad.BorderBrush = GetBrush("BadgeBorderDanger", "#501E29");
            }

            _uiTickCount++;
            if (_uiTickCount % 2 == 0) // refresh hog list every 2 seconds
            {
                var hogs = _cpuOptimizer.GetTopCpuHogs(4);
                IcTopCpuHogs.ItemsSource = hogs;
            }
        }

        private async void BtnGameBoost_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_turboBoost.ActiveProfile == BoostProfile.GameMode)
                {
                    await _turboBoost.DeactivateBoostAsync();
                }
                else
                {
                    await _turboBoost.ActivateBoostAsync(BoostProfile.GameMode);
                    OnStatusNotification?.Invoke("Game Boost active: telemetry, SuperFetch and indexing paused, standby RAM purged.");
                }
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ Could not activate Game Boost: {ex.Message}");
            }
        }

        private async void BtnWorkBoost_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_turboBoost.ActiveProfile == BoostProfile.WorkMode)
                {
                    await _turboBoost.DeactivateBoostAsync();
                }
                else
                {
                    await _turboBoost.ActivateBoostAsync(BoostProfile.WorkMode);
                    OnStatusNotification?.Invoke("Work Boost active: idle working sets trimmed, standby list cleared.");
                }
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ Could not activate Work Boost: {ex.Message}");
            }
        }

        private async void BtnStudyMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_turboBoost.ActiveProfile == BoostProfile.StudyMode)
                {
                    await _turboBoost.DeactivateBoostAsync();
                }
                else
                {
                    await _turboBoost.ActivateBoostAsync(BoostProfile.StudyMode);
                    OnStatusNotification?.Invoke("Study Mode active: distraction apps closed, Balanced power kept.");
                }
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ Could not activate Study Mode: {ex.Message}");
            }
        }

        private async void BtnCallMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_turboBoost.ActiveProfile == BoostProfile.CallMode)
                {
                    await _turboBoost.DeactivateBoostAsync();
                }
                else
                {
                    await _turboBoost.ActivateBoostAsync(BoostProfile.CallMode);
                    OnStatusNotification?.Invoke("Call Boost active: BITS and Delivery Optimization paused, call apps prioritized.");
                }
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ Could not activate Call Boost: {ex.Message}");
            }
        }

        private async void BtnIdleMode_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_turboBoost.ActiveProfile == BoostProfile.IdleMode)
                {
                    await _turboBoost.DeactivateBoostAsync();
                }
                else
                {
                    await _turboBoost.ActivateBoostAsync(BoostProfile.IdleMode);
                    OnStatusNotification?.Invoke("Idle Boost active: background processes set to EcoQoS, standby RAM purged.");
                }
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ Could not activate Idle Boost: {ex.Message}");
            }
        }

        private async void BtnDeepClean_Click(object sender, RoutedEventArgs e)
        {
            BtnDeepClean.IsEnabled = false;
            string origContent = BtnDeepClean.Content?.ToString() ?? "Deep RAM Purge Now";
            BtnDeepClean.Content = "Purging RAM…";

            try
            {
                long freed = await _ramOptimizer.DeepCleanRamAsync();
                double mb = freed / (1024.0 * 1024.0);
                LogMessage($"Manual Deep Purge: Liberated {mb:F0} MB of physical memory.");
                OnStatusNotification?.Invoke($"Deep purge freed {mb:F0} MB of physical RAM.");
                UpdateMemoryUi();
            }
            finally
            {
                BtnDeepClean.Content = origContent;
                BtnDeepClean.IsEnabled = true;
            }
        }

        private void ToggleAutoClean_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isSyncingToggles) return;
            _ramOptimizer.AutoCleanEnabled = e.NewValue;
            LogMessage(_ramOptimizer.AutoCleanEnabled 
                ? "Intelligent Auto-RAM Watchdog enabled (silent background cleaning)." 
                : "Intelligent Auto-RAM Watchdog disabled.");
        }

        private async void BtnTameCpuHogs_Click(object sender, RoutedEventArgs e)
        {
            BtnTameCpuHogs.IsEnabled = false;
            string orig = BtnTameCpuHogs.Content?.ToString() ?? "Tame CPU Hogs Now";
            BtnTameCpuHogs.Content = "Taming…";

            try
            {
                var result = await _cpuOptimizer.CleanCpuBusyProcessesAsync(minCpuThreshold: 4.0);
                if (result.TamedCount > 0)
                {
                    OnStatusNotification?.Invoke($"{result.TamedCount} background processes set to EcoQoS.");
                    LogMessage($"Tamed {result.TamedCount} background CPU hogs: {string.Join(", ", result.TamedProcesses)}");
                }
                else
                {
                    OnStatusNotification?.Invoke("No background process above the CPU threshold.");
                    LogMessage("CPU Tamer scan: All active background processes are operating within normal limits.");
                }
                UpdateCpuUi();
            }
            catch (Exception ex)
            {
                OnStatusNotification?.Invoke($"▲ CPU Tamer notice: {ex.Message}");
            }
            finally
            {
                BtnTameCpuHogs.Content = orig;
                BtnTameCpuHogs.IsEnabled = true;
            }
        }

        private void ToggleAutoTameCpu_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isSyncingToggles) return;
            _cpuOptimizer.AutoTameEnabled = e.NewValue;
            LogMessage(_cpuOptimizer.AutoTameEnabled 
                ? "Intelligent Auto-CPU Watchdog enabled (auto-throttles background hogs >75% CPU)." 
                : "Intelligent Auto-CPU Watchdog disabled.");
        }

        private void BtnTameSingleHog_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is int pid)
            {
                if (_cpuOptimizer.TameProcess(pid))
                {
                    OnStatusNotification?.Invoke($"Process PID {pid} throttled to Windows EcoQoS (Idle Priority).");
                    LogMessage($"Process PID {pid} throttled to Eco Mode (Efficiency cores & Idle priority).");
                    UpdateCpuUi();
                }
            }
        }

        private void ProfileChanged(BoostProfile profile)
        {
            Dispatcher.Invoke(() =>
            {
                var primaryBrush = GetBrush("AccentFill", "#B5532F");
                var borderCard = GetBrush("BorderCard", "#1E293B");
                var bgCard = GetBrush("BgCard", "#131926");
                var dangerBrush = GetBrush("DangerFill", "#A8261E");

                // Reset badges and borders
                BadgeGameActive.Visibility = Visibility.Collapsed;
                BadgeWorkActive.Visibility = Visibility.Collapsed;
                BadgeStudyActive.Visibility = Visibility.Collapsed;
                CardGame.BorderBrush = borderCard;
                CardWork.BorderBrush = borderCard;
                CardStudy.BorderBrush = borderCard;
                CardGame.Background = bgCard;
                CardWork.Background = bgCard;
                CardStudy.Background = bgCard;
                BadgeCallActive.Visibility = Visibility.Collapsed;
                CardCall.BorderBrush = borderCard;
                CardCall.Background = bgCard;
                BtnCallMode.Content = "Activate Call Boost";
                BtnCallMode.Background = primaryBrush;
                BadgeIdleActive.Visibility = Visibility.Collapsed;
                CardIdle.BorderBrush = borderCard;
                CardIdle.Background = bgCard;
                BtnIdleMode.Content = "Activate Idle Boost";
                BtnIdleMode.Background = primaryBrush;

                if (profile == BoostProfile.IdleMode)
                {
                    var cyanBrush = GetBrush("AccentCyan", "#06B6D4");
                    BtnIdleMode.Content = "Deactivate Idle Boost";
                    BtnIdleMode.Background = dangerBrush;
                    BadgeIdleActive.Visibility = Visibility.Visible;
                    CardIdle.BorderBrush = cyanBrush;
                    CardIdle.Background = GetBrush("BgCardActive");

                    BtnGameBoost.Content = "Activate Game Boost";
                    BtnGameBoost.Background = primaryBrush;

                    BtnWorkBoost.Content = "Activate Work Boost";
                    BtnWorkBoost.Background = primaryBrush;

                    BtnStudyMode.Content = "Activate Study Mode";
                    BtnStudyMode.Background = primaryBrush;
                }
                else if (profile == BoostProfile.CallMode)
                {
                    var greenBrush = GetBrush("AccentGreen", "#10B981");
                    BtnCallMode.Content = "Deactivate Call Boost";
                    BtnCallMode.Background = dangerBrush;
                    BadgeCallActive.Visibility = Visibility.Visible;
                    CardCall.BorderBrush = greenBrush;
                    CardCall.Background = GetBrush("BgCardActive");

                    BtnGameBoost.Content = "Activate Game Boost";
                    BtnGameBoost.Background = primaryBrush;

                    BtnWorkBoost.Content = "Activate Work Boost";
                    BtnWorkBoost.Background = primaryBrush;

                    BtnStudyMode.Content = "Activate Study Mode";
                    BtnStudyMode.Background = primaryBrush;
                }
                else if (profile == BoostProfile.GameMode)
                {
                    BtnGameBoost.Content = "Deactivate Game Boost";
                    BtnGameBoost.Background = dangerBrush;
                    BadgeGameActive.Visibility = Visibility.Visible;
                    CardGame.BorderBrush = dangerBrush;
                    CardGame.Background = GetBrush("BgCardActive");

                    BtnWorkBoost.Content = "Activate Work Boost";
                    BtnWorkBoost.Background = primaryBrush;

                    BtnStudyMode.Content = "Activate Study Mode";
                    BtnStudyMode.Background = primaryBrush;
                }
                else if (profile == BoostProfile.WorkMode)
                {
                    BtnWorkBoost.Content = "Deactivate Work Boost";
                    BtnWorkBoost.Background = dangerBrush;
                    BadgeWorkActive.Visibility = Visibility.Visible;
                    CardWork.BorderBrush = primaryBrush;
                    CardWork.Background = GetBrush("BgCardActive");

                    BtnGameBoost.Content = "Activate Game Boost";
                    BtnGameBoost.Background = primaryBrush;

                    BtnStudyMode.Content = "Activate Study Mode";
                    BtnStudyMode.Background = primaryBrush;
                }
                else if (profile == BoostProfile.StudyMode)
                {
                    BtnStudyMode.Content = "Deactivate Study Mode";
                    BtnStudyMode.Background = dangerBrush;
                    BadgeStudyActive.Visibility = Visibility.Visible;
                    CardStudy.BorderBrush = primaryBrush;
                    CardStudy.Background = GetBrush("BgCardActive");

                    BtnGameBoost.Content = "Activate Game Boost";
                    BtnGameBoost.Background = primaryBrush;

                    BtnWorkBoost.Content = "Activate Work Boost";
                    BtnWorkBoost.Background = primaryBrush;
                }
                else
                {
                    BtnGameBoost.Content = "Activate Game Boost";
                    BtnGameBoost.Background = primaryBrush;

                    BtnWorkBoost.Content = "Activate Work Boost";
                    BtnWorkBoost.Background = primaryBrush;

                    BtnStudyMode.Content = "Activate Study Mode";
                    BtnStudyMode.Background = primaryBrush;
                }
            });
        }

        private readonly System.Collections.Generic.List<string> _logEntries = new(100);

        public void LogMessage(string message)
        {
            Dispatcher.Invoke(() =>
            {
                string timestamp = DateTime.Now.ToString("HH:mm:ss");
                string newEntry = $"[{timestamp}] {message}";

                if (_logEntries.Count >= 80)
                {
                    _logEntries.RemoveAt(_logEntries.Count - 1);
                }
                _logEntries.Insert(0, newEntry);

                TxtActivityLog.Text = string.Join("\n", _logEntries);
            });
        }
    }
}
