using System.Windows;
using System.Windows.Controls;
using WinGovernor.Services;

namespace WinGovernor.Views
{
    /// <summary>Covers the window while the user decides. Joining turns sharing on, because the Insider channel needs it.</summary>
    public partial class InsiderJoinView : UserControl
    {
        public event System.Action? OnJoined;

        public InsiderJoinView() => InitializeComponent();

        public void Open()
        {
            ChkNames.IsChecked = TelemetryService.Current.ShareAppNames;
            BtnCopy.Content = "Copy";
            Visibility = Visibility.Visible;
            ChkNames.Focus();
        }

        private void BtnJoin_Click(object sender, RoutedEventArgs e)
        {
            TelemetryService.Current.SetConsent(true, ChkNames.IsChecked == true);
            TelemetryService.Current.SetInsider(true);
            Visibility = Visibility.Collapsed;
            OnJoined?.Invoke();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;

        private void BtnCopy_Click(object sender, RoutedEventArgs e) =>
            BtnCopy.Content = FeedbackView.Copy(TxtCommand.Text) ? "Copied" : "Try again";

        private void LnkPolicy_Click(object sender, RoutedEventArgs e) => FeedbackView.OpenPolicy();
    }
}
