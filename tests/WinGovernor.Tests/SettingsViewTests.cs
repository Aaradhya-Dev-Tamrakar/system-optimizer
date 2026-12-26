using System.Windows;
using System.Windows.Threading;
using WinGovernor.Services;
using WinGovernor.Views;

namespace WinGovernor.Tests;

[Collection("WPF")]
public sealed class SettingsViewTests
{
    [Fact]
    public void Constructing_SettingsView_does_not_overwrite_persisted_slider_values()
    {
        int origWorkers = AppPreferences.StorageMaxWorkers;
        int origWorkerTimeout = AppPreferences.StorageWorkerTimeoutSeconds;

        using var ram = new RamOptimizerService();
        using var cpu = new CpuOptimizerService();
        using var hung = new HungProcessWatchdogService();
        var startup = new StartupManagerService();
        int origHungTimeout = hung.AutoKillTimeoutSeconds;

        try
        {
            AppPreferences.StorageMaxWorkers = 4;
            AppPreferences.StorageWorkerTimeoutSeconds = 180;
            hung.AutoKillTimeoutSeconds = 45;

            WpfTestHost.Run(() =>
            {
                var view = new SettingsView(ram, cpu, hung, startup);
                Assert.NotNull(view);
                Assert.Equal(4, AppPreferences.StorageMaxWorkers);
                Assert.Equal(180, AppPreferences.StorageWorkerTimeoutSeconds);
                Assert.Equal(45, hung.AutoKillTimeoutSeconds);
            });
        }
        finally
        {
            AppPreferences.StorageMaxWorkers = origWorkers;
            AppPreferences.StorageWorkerTimeoutSeconds = origWorkerTimeout;
            hung.AutoKillTimeoutSeconds = origHungTimeout;
        }
    }
}
