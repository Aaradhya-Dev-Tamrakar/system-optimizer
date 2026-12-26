using System.Windows;
using System.Windows.Threading;
using WinGovernor.Services;
using WinGovernor.Views;

namespace WinGovernor.Tests;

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

            RunOnStaThread(() =>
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

    private static void RunOnStaThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                StorageViewTests.EnsureWpfApp();
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
