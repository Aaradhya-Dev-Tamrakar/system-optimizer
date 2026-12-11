using System.ComponentModel;
using Microsoft.Win32;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class PausedServicesTests : IDisposable
{
    private const string ValueName = "PausedServices";
    private readonly string _keyPath = $@"Software\WinGovernor.Tests\{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);

    [Fact]
    public void Pause_records_before_stop_and_the_next_instance_clears_the_record_after_restore()
    {
        string[]? recordedBeforeStop = null;
        RegistryValueKind? kindBeforeStop = null;
        var initial = new PausedServices(Registry.CurrentUser, _keyPath, ["TestService"],
            (_, record) =>
            {
                record();
                using var key = Registry.CurrentUser.OpenSubKey(_keyPath)!;
                recordedBeforeStop = (string[]?)key.GetValue(ValueName);
                kindBeforeStop = key.GetValueKind(ValueName);
                return true;
            }, _ => { });

        Assert.True(initial.Pause("testservice"));
        Assert.Equal(["testservice"], Assert.IsType<string[]>(recordedBeforeStop));
        Assert.Equal(RegistryValueKind.MultiString, kindBeforeStop);

        var restartedServices = new List<string>();
        var reopened = new PausedServices(Registry.CurrentUser, _keyPath, ["TestService"],
            (_, _) => false, restartedServices.Add);
        Assert.Equal(["testservice"], reopened.Names);
        Assert.Equal(["testservice"], reopened.RestoreAll());
        Assert.Equal(["testservice"], restartedServices);
        Assert.Empty(reopened.Names);
        using var keyAfterRestore = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Null(keyAfterRestore.GetValue(ValueName));
    }

    [Fact]
    public void Restore_filters_unknown_names_and_case_insensitive_duplicates()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
            key.SetValue(ValueName, new[] { "ALLOWED", "allowed", "Unknown" }, RegistryValueKind.MultiString);
        var restartedServices = new List<string>();
        var paused = new PausedServices(Registry.CurrentUser, _keyPath, ["Allowed"],
            (_, _) => false, restartedServices.Add);

        Assert.Equal(["ALLOWED"], paused.Names);
        Assert.Equal(["ALLOWED"], paused.RestoreAll());
        Assert.Equal(["ALLOWED"], restartedServices);
        Assert.Empty(paused.Names);
    }

    [Fact]
    public void Pause_rejects_unknown_names_before_accessing_services_or_recording_them()
    {
        bool serviceAccessed = false;
        var paused = new PausedServices(Registry.CurrentUser, _keyPath, ["Allowed"],
            (_, _) => serviceAccessed = true, _ => { });

        Assert.False(paused.Pause("Unknown"));
        Assert.False(serviceAccessed);
        Assert.Empty(paused.Names);
        Assert.Null(Registry.CurrentUser.OpenSubKey(_keyPath));
    }

    [Fact]
    public void A_failed_stop_clears_its_own_record_and_preserves_other_paused_services()
    {
        var paused = new PausedServices(Registry.CurrentUser, _keyPath, ["First", "Second"],
            (name, record) =>
            {
                record();
                if (name == "Second") throw new InvalidOperationException("Stop was refused.");
                return true;
            }, _ => { });

        Assert.True(paused.Pause("First"));
        Assert.False(paused.Pause("Second"));
        Assert.Equal(["First"], paused.Names);
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Equal(["First"], Assert.IsType<string[]>(key.GetValue(ValueName)));
    }

    [Fact]
    public void Restore_keeps_transient_failures_but_drops_services_that_no_longer_exist()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
            key.SetValue(ValueName, new[] { "Missing", "Retry" }, RegistryValueKind.MultiString);
        var paused = new PausedServices(Registry.CurrentUser, _keyPath, ["Missing", "Retry"],
            (_, _) => false, name =>
            {
                if (name == "Missing")
                    throw new InvalidOperationException("Service is missing.", new Win32Exception(1060));
                throw new InvalidOperationException("Restart was refused.");
            });

        Assert.Empty(paused.RestoreAll());
        Assert.Equal(["Retry"], paused.Names);
        using var keyAfterRestore = Registry.CurrentUser.OpenSubKey(_keyPath)!;
        Assert.Equal(["Retry"], Assert.IsType<string[]>(keyAfterRestore.GetValue(ValueName)));
    }
}
