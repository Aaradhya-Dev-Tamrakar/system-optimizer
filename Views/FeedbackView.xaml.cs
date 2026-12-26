using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    public partial class FeedbackView : UserControl
    {
        public const string PolicyUrl = "https://github.com/Aaradhya-Dev-Tamrakar/WinGovernor/blob/main/PRIVACY.md";

        private bool _loading;

        public event System.Action<string>? OnStatusNotification;
        public event System.Action? OnJoinInsiderRequested;
        public event System.Action? OnChannelOrConsentChanged;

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

            TxtChannel.Text = t.Insider ? "Update channel: Insider" : "Update channel: Stable";
            TxtChannelInfo.Text = t.Insider
                ? "You are offered nightly builds as well as Stable releases. Turning off health and usage sharing returns you to Stable."
                : UpdateService.CurrentVersion.Revision > 0
                    ? $"You keep nightly build v{TelemetryService.AppVersion()} until the next Stable release replaces it."
                    : "You are offered finished releases only. Insiders get nightly builds, with new features first and more bugs.";
            BtnChannel.Content = t.Insider ? "Return to Stable" : "Join Insider...";
            _loading = false;
        }

        public void ShowCrash(string details)
        {
            const string question = "WinGovernor closed unexpectedly. What were you doing at the time?\n";
            KindBug.IsChecked = true;
            TxtMessage.Text = $"{question}\n\nCrash details:\n{details}";
            TxtMessage.CaretIndex = question.Length;
            TxtMessage.Focus();
            TxtSendStatus.Text = "Filled in from the last crash. Nothing is sent until you press Send.";
        }

        private void Toggle_Changed(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            if (_loading) return;
            bool health = ToggleHealth.IsChecked, leavesInsider = !health && TelemetryService.Current.Insider;
            TelemetryService.Current.SetConsent(health, health && ToggleNames.IsChecked);
            Load();
            OnChannelOrConsentChanged?.Invoke();
            OnStatusNotification?.Invoke(health ? "Sharing is on." : "Sharing is off. Anything waiting to be sent was deleted."
                + (leavesInsider ? " You are back on the Stable channel." : ""));
        }

        private void BtnChannel_Click(object sender, RoutedEventArgs e)
        {
            if (!TelemetryService.Current.Insider)
            {
                OnJoinInsiderRequested?.Invoke();
                return;
            }
            TelemetryService.Current.SetInsider(false);
            Load();
            OnChannelOrConsentChanged?.Invoke();
            OnStatusNotification?.Invoke("You are back on the Stable channel. Sharing is still on.");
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
            if (TelemetryService.Current.InstallId is { } id) Copy(id);
        }

        /// <summary>False if another program is holding the clipboard.</summary>
        internal static bool Copy(string text)
        {
            try { Clipboard.SetText(text); return true; }
            catch (System.Runtime.InteropServices.COMException) { return false; }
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

        private void BtnPolicy_Click(object sender, RoutedEventArgs e) => OpenPolicy();

        internal static void OpenPolicy() =>
            Process.Start(new ProcessStartInfo(PolicyUrl) { UseShellExecute = true });
    }
}
