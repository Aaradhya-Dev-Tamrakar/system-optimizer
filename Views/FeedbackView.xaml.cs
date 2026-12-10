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

        private void TxtMessage_TextChanged(object sender, TextChangedEventArgs e) =>
            BtnSend.IsEnabled = !string.IsNullOrWhiteSpace(TxtMessage.Text);

        private async void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            string kind = KindBug.IsChecked == true ? "bug" : KindIdea.IsChecked == true ? "idea" : "other";
            int? rating = CmbRating.SelectedIndex > 0 ? CmbRating.SelectedIndex : null;
            string message = TxtMessage.Text;

            BtnSend.IsEnabled = TxtMessage.IsEnabled = false;
            TxtSendStatus.Text = "Sending...";
            var result = await TelemetryService.Current.SendFeedbackAsync(kind, message, rating, TxtContact.Text, ChkIncludePc.IsChecked == true);
            TxtMessage.IsEnabled = true;

            TxtSendStatus.Text = result switch
            {
                FeedbackResult.Sent => "Sent. Thank you!",
                FeedbackResult.Full => "Today's feedback limit has been reached, so this was not sent. Please try again tomorrow.",
                _ => "Could not send. Your text is still here. Check your connection, or try again later."
            };
            if (result == FeedbackResult.Sent)
            {
                TxtMessage.Clear();
                CmbRating.SelectedIndex = 0;
            }
            BtnSend.IsEnabled = !string.IsNullOrWhiteSpace(TxtMessage.Text);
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
