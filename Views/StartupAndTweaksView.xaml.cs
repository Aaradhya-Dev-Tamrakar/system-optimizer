using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using WinGovernor.Controls;
using WinGovernor.Models;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    public partial class StartupAndTweaksView : UserControl
    {
        private readonly StartupManagerService _startupManager;
        private readonly SystemTweakService _systemTweaks;
        private List<TweakItem> _tweaks = new();
        private bool _isSyncingNovaToggle = false;
        private bool _isBindingTweaks = false;

        public event Action<string>? OnStatusNotification;

        public StartupAndTweaksView(StartupManagerService startupManager, SystemTweakService systemTweaks)
        {
            InitializeComponent();
            _startupManager = startupManager;
            _systemTweaks = systemTweaks;

            _startupManager.OnGovernorStartupChanged += (enabled) =>
            {
                Dispatcher.Invoke(() =>
                {
                    _isSyncingNovaToggle = true;
                    ToggleGovernorStartup.IsChecked = enabled;
                    _isSyncingNovaToggle = false;
                });
            };

            LoadData();
        }

        public void LoadData()
        {
            _isBindingTweaks = true;
            try
            {
                _tweaks = _systemTweaks.GetTweaks();
                IcTweaks.ItemsSource = _tweaks;
            }
            finally
            {
                _isBindingTweaks = false;
            }

            _isSyncingNovaToggle = true;
            ToggleGovernorStartup.IsChecked = _startupManager.IsGovernorStartupEnabled();
            _isSyncingNovaToggle = false;
        }

        private void TweakToggle_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isBindingTweaks) return;
            if (sender is ToggleSwitch ts && ts.IsLoaded && ts.Tag is string tweakId)
            {
                var item = _tweaks.Find(t => t.Id == tweakId);
                if (item != null && item.IsApplied == e.NewValue && e.OldValue == e.NewValue) return;
                if (!e.NewValue && !_systemTweaks.HasOriginals(tweakId) && !ConfirmRevertToDefaults(item?.Title ?? tweakId))
                {
                    ResetToggle(ts, true);
                    return;
                }

                var result = e.NewValue ? _systemTweaks.ApplyTweak(tweakId) : _systemTweaks.RevertTweak(tweakId);
                ReportTweak(tweakId, e.NewValue ? "apply" : "revert", result);
                if (result.Ok)
                {
                    OnStatusNotification?.Invoke(e.NewValue ? $"Applied: {item?.Title}" : $"Reverted: {item?.Title}");
                }
                else
                {
                    OnStatusNotification?.Invoke($"▲ Could not {(e.NewValue ? "apply" : "revert")} {item?.Title}: {result.Error}");
                    ResetToggle(ts, !e.NewValue);
                }
            }
        }

        /// <summary>The tweak id, action and success only. The error text can hold paths, so just its type is sent.</summary>
        private static void ReportTweak(string id, string action, TweakResult result)
        {
            TelemetryService.Current.Count($"tweak.{action}");
            TelemetryService.Current.Track("tweak", new() { ["id"] = id, ["action"] = action, ["ok"] = result.Ok, ["error"] = result.ErrorType });
        }

        /// <summary>Puts the switch back without treating that as another click.</summary>
        private void ResetToggle(ToggleSwitch ts, bool value)
        {
            _isBindingTweaks = true;
            try { ts.IsChecked = value; }
            finally { _isBindingTweaks = false; }
        }

        private static bool ConfirmRevertToDefaults(string title) => MessageBox.Show(
            $"\"{title}\" was already on before WinGovernor started saving original settings, so the earlier values are unknown.\n\nTurn it off using typical defaults?",
            "Original settings unknown", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        private void BtnApplyAll_Click(object sender, RoutedEventArgs e)
        {
            int applied = 0;
            var failed = new List<string>();
            _isBindingTweaks = true;
            try
            {
                foreach (var tweak in _tweaks)
                {
                    if (!tweak.IsApplied)
                    {
                        var result = _systemTweaks.ApplyTweak(tweak.Id);
                        ReportTweak(tweak.Id, "apply", result);
                        if (result.Ok)
                        {
                            tweak.IsApplied = true;
                            applied++;
                        }
                        else
                        {
                            failed.Add($"{tweak.Title}: {result.Error}");
                        }
                    }
                }
                IcTweaks.ItemsSource = null;
                IcTweaks.ItemsSource = _tweaks;
            }
            finally
            {
                _isBindingTweaks = false;
            }

            if (failed.Count > 0)
            {
                OnStatusNotification?.Invoke($"▲ Applied {applied} tweaks; {failed.Count} failed. {failed[0]}");
            }
            else
            {
                OnStatusNotification?.Invoke($"Applied {applied} recommended tweaks.");
            }
        }

        private void BtnRevertAll_Click(object sender, RoutedEventArgs e)
        {
            int reverted = 0;
            int skipped = 0;
            var failed = new List<string>();
            _isBindingTweaks = true;
            try
            {
                foreach (var tweak in _tweaks)
                {
                    if (!_systemTweaks.HasOriginals(tweak.Id))
                    {
                        if (tweak.IsApplied) skipped++;
                        continue;
                    }
                    var result = _systemTweaks.RevertTweak(tweak.Id);
                    ReportTweak(tweak.Id, "revert", result);
                    if (result.Ok) reverted++;
                    else failed.Add($"{tweak.Title}: {result.Error}");
                }
            }
            finally
            {
                _isBindingTweaks = false;
            }

            LoadData(); // an original value can itself count as applied, so re-read instead of assuming off

            string left = skipped > 0 ? $" {skipped} with no saved original left alone." : "";
            OnStatusNotification?.Invoke(failed.Count > 0
                ? $"▲ Reverted {reverted} tweaks; {failed.Count} failed. {failed[0]}"
                : $"Restored this PC's own settings for {reverted} tweaks.{left}");
        }

        private void ToggleGovernorStartup_CheckedChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_isSyncingNovaToggle) return;
            if (_startupManager.IsGovernorStartupEnabled() != e.NewValue)
            {
                if (!_startupManager.SetGovernorStartup(e.NewValue))
                {
                    _isSyncingNovaToggle = true;
                    ToggleGovernorStartup.IsChecked = _startupManager.IsGovernorStartupEnabled();
                    _isSyncingNovaToggle = false;
                    OnStatusNotification?.Invoke(e.NewValue && !_startupManager.CanEnableGovernorStartup()
                        ? "Install WinGovernor in Program Files to start it with Windows."
                        : "WinGovernor could not change the Windows startup task.");
                    return;
                }
                OnStatusNotification?.Invoke(e.NewValue
                    ? "WinGovernor registered to start with Windows."
                    : "WinGovernor removed from Windows startup.");
            }
        }
    }
}
