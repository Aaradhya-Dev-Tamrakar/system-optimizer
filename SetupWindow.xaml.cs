using System.Windows;

namespace WinGovernor
{
    public partial class SetupWindow : Window
    {
        internal SetupWindow(bool startWithWindows)
        {
            InitializeComponent();
            StartupCheck.IsChecked = startWithWindows;
        }

        internal bool StartWithWindows => StartupCheck.IsChecked == true;
        internal bool Portable { get; private set; }

        private void Install(object sender, RoutedEventArgs e) => DialogResult = true;

        private void RunPortable(object sender, RoutedEventArgs e)
        {
            Portable = true;
            DialogResult = true;
        }
    }
}
