using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    public partial class FeedbackView : UserControl
    {
        public const string PolicyUrl = "https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer/blob/main/PRIVACY.md";

        private bool _loading;

        public event System.Action<string>? OnStatusNotification;

        public FeedbackView()
        {
            InitializeComponent();
            Load();
        }

        public void Load()
        {
            _loading = true;
            var t = TelemetryService.Current;
            ToggleHealth.IsChecked = t.Enabled;
            ToggleNames.IsChecked = t.ShareAppNames;
            ToggleNames.IsEnabled = t.Enabled;
            TxtInstallId.Text = t.InstallId ?? "(none: telemetry is off)";
            TxtPending.Visibility = Visibility.Collapsed;
            _loading = false;
        }

        private void Toggle_Changed(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_loading) return;
            bool health = ToggleHealth.IsChecked;
            TelemetryService.Current.SetConsent(health, health && ToggleNames.IsChecked);
            Load();
            OnStatusNotification?.Invoke(health ? "Sharing is on." : "Sharing is off. Anything waiting to be sent was deleted.");
        }

        private void BtnCopyId_Click(object sender, RoutedEventArgs e)
        {
            if (TelemetryService.Current.InstallId is { } id) Clipboard.SetText(id);
        }

        private void BtnShow_Click(object sender, RoutedEventArgs e)
        {
            var t = TelemetryService.Current;
            string pending = t.PendingText();
            TxtPending.Text = !t.Enabled
                ? "Sharing is off, so nothing is collected or sent."
                : (pending.Length == 0 ? "Nothing is waiting to be sent." : pending)
                  + "\n\nWhen sharing was turned on, this hardware profile was queued:\n"
                  + JsonSerializer.Serialize(DeviceProfile.Collect(), new JsonSerializerOptions { WriteIndented = true });
            TxtPending.Visibility = Visibility.Visible;
        }

        private void BtnPolicy_Click(object sender, RoutedEventArgs e) =>
            Process.Start(new ProcessStartInfo(PolicyUrl) { UseShellExecute = true });
    }
}
