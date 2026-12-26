using Microsoft.Win32;
using WinGovernor.Models;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class AppPreferencesTests : IDisposable
{
    private readonly string _testKeyPath = $@"Software\WinGovernor.Tests.{Guid.NewGuid():N}";

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_testKeyPath, throwOnMissingSubKey: false);
        }
        catch
        {
        }
    }

    [Fact]
    public void Defaults_apply_when_registry_values_are_missing()
    {
        Assert.True(AppPreferences.GetMinimizeToTray(Registry.CurrentUser, _testKeyPath));
        Assert.True(AppPreferences.GetAutoUpdate(Registry.CurrentUser, _testKeyPath));
        Assert.Equal(AppPreferences.DefaultStorageMaxWorkers, AppPreferences.GetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath));
        Assert.Equal(AppPreferences.DefaultTimeoutSeconds, AppPreferences.GetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1, 1)]
    [InlineData(3, 3)]
    [InlineData(6, 6)]
    [InlineData(9, 6)]
    public void StorageMaxWorkers_is_clamped_on_write_and_read(int input, int expected)
    {
        AppPreferences.SetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath, input);
        Assert.Equal(expected, AppPreferences.GetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath));

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_testKeyPath);
        key.SetValue(AppPreferences.StorageMaxWorkersValueName, input, RegistryValueKind.DWord);
        Assert.Equal(expected, AppPreferences.GetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath));
    }

    [Theory]
    [InlineData(5, 30)]
    [InlineData(0, 30)]
    [InlineData(30, 30)]
    [InlineData(180, 180)]
    [InlineData(600, 600)]
    [InlineData(9999, 600)]
    public void StorageWorkerTimeoutSeconds_is_clamped_on_write_and_read(int input, int expected)
    {
        AppPreferences.SetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath, input);
        Assert.Equal(expected, AppPreferences.GetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath));

        using RegistryKey key = Registry.CurrentUser.CreateSubKey(_testKeyPath);
        key.SetValue(AppPreferences.StorageWorkerTimeoutSecondsValueName, input, RegistryValueKind.DWord);
        Assert.Equal(expected, AppPreferences.GetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath));
    }

    [Fact]
    public void Preferences_round_trip_in_registry()
    {
        AppPreferences.SetMinimizeToTray(Registry.CurrentUser, _testKeyPath, false);
        AppPreferences.SetAutoUpdate(Registry.CurrentUser, _testKeyPath, false);
        AppPreferences.SetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath, 2);
        AppPreferences.SetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath, 240);

        Assert.False(AppPreferences.GetMinimizeToTray(Registry.CurrentUser, _testKeyPath));
        Assert.False(AppPreferences.GetAutoUpdate(Registry.CurrentUser, _testKeyPath));
        Assert.Equal(2, AppPreferences.GetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath));
        Assert.Equal(240, AppPreferences.GetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath));

        AppPreferences.SetMinimizeToTray(Registry.CurrentUser, _testKeyPath, true);
        AppPreferences.SetAutoUpdate(Registry.CurrentUser, _testKeyPath, true);
        Assert.True(AppPreferences.GetMinimizeToTray(Registry.CurrentUser, _testKeyPath));
        Assert.True(AppPreferences.GetAutoUpdate(Registry.CurrentUser, _testKeyPath));
    }

    [Fact]
    public void BuildScanOptions_returns_valid_configured_options()
    {
        AppPreferences.SetStorageMaxWorkers(Registry.CurrentUser, _testKeyPath, 2);
        AppPreferences.SetStorageWorkerTimeoutSeconds(Registry.CurrentUser, _testKeyPath, 90);

        StorageScanOptions options = AppPreferences.BuildScanOptions(Registry.CurrentUser, _testKeyPath);
        options.Validate();

        Assert.Equal(2, options.MaxWorkers);
        Assert.Equal(TimeSpan.FromSeconds(90), options.WorkerTimeout);
    }

    [Fact]
    public void TrySet_helpers_report_success_and_persist()
    {
        Assert.True(AppPreferences.TrySetMinimizeToTray(Registry.CurrentUser, _testKeyPath, false));
        Assert.True(AppPreferences.TrySetAutoUpdate(Registry.CurrentUser, _testKeyPath, false));
        Assert.False(AppPreferences.GetMinimizeToTray(Registry.CurrentUser, _testKeyPath));
        Assert.False(AppPreferences.GetAutoUpdate(Registry.CurrentUser, _testKeyPath));
    }
}
