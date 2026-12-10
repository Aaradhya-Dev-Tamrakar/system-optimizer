using System.ServiceProcess;
using Microsoft.Win32;
using WinGovernor.Native;
using WinGovernor.Services;

namespace WinGovernor.Tests;

/// <summary>Runs against a throwaway HKCU key, so it needs no admin rights and touches no real setting.</summary>
public sealed class TweakSnapshotTests : IDisposable
{
    private readonly string _base = $@"Software\WinGovernor.Tests\{Guid.NewGuid():N}";
    private readonly TweakSnapshot _snapshot;

    public TweakSnapshotTests()
    {
        _snapshot = new TweakSnapshot(Registry.CurrentUser, _base + @"\Originals");
        Registry.CurrentUser.CreateSubKey(_base + @"\Settings").Dispose();
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_base, throwOnMissingSubKey: false);

    private TweakLocation At(string name, string key = "Settings") => new("HKCU", $@"{_base}\{key}", name);

    private static TweakChange Set(TweakLocation location, object target) => new(location, target, null, current => target.Equals(current));

    private static (object? Value, RegistryValueKind Kind) Raw(TweakLocation location)
    {
        using var key = Registry.CurrentUser.OpenSubKey(location.Path)!;
        return (key.GetValue(location.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), key.GetValueKind(location.Name));
    }

    [Fact]
    public void Restore_puts_back_the_value_and_type_this_pc_had()
    {
        TweakLocation number = At("Number"), text = At("Text"), path = At("Path"), big = At("Big");
        using (var key = Registry.CurrentUser.OpenSubKey(number.Path, writable: true)!)
        {
            key.SetValue("Number", -1, RegistryValueKind.DWord);
            key.SetValue("Text", "Medium", RegistryValueKind.String);
            key.SetValue("Path", @"%SystemRoot%\x", RegistryValueKind.ExpandString);
            key.SetValue("Big", 1L << 40, RegistryValueKind.QWord);
        }

        _snapshot.Apply("T", [Set(number, 5), Set(text, "High"), Set(path, "y"), Set(big, 1)]);
        Assert.Equal((5, RegistryValueKind.DWord), Raw(number));
        _snapshot.Restore("T");

        Assert.Equal((-1, RegistryValueKind.DWord), Raw(number));
        Assert.Equal(("Medium", RegistryValueKind.String), Raw(text));
        Assert.Equal((@"%SystemRoot%\x", RegistryValueKind.ExpandString), Raw(path));
        Assert.Equal((1L << 40, RegistryValueKind.QWord), Raw(big));
        Assert.False(_snapshot.HasRecord("T"));
    }

    [Fact]
    public void Restore_deletes_a_value_that_did_not_exist()
    {
        var policy = At("AllowTelemetry", "NewPolicyKey");
        _snapshot.Apply("T", [Set(policy, 0)]);
        Assert.Equal(0, TweakSnapshot.Read(policy));

        _snapshot.Restore("T");
        Assert.Null(TweakSnapshot.Read(policy));
    }

    [Fact]
    public void Applying_twice_keeps_the_first_original()
    {
        var value = At("V");
        TweakSnapshot.Write(value, 80, createKey: true);
        _snapshot.Apply("T", [Set(value, 5)]);
        TweakSnapshot.Write(value, 50, createKey: true); // Windows or another tool changes it
        _snapshot.Apply("T", [Set(value, 5)]);

        _snapshot.Restore("T");
        Assert.Equal(80, TweakSnapshot.Read(value));
    }

    [Fact]
    public void Values_already_satisfied_are_neither_changed_nor_recorded()
    {
        var disabledService = At("Start");
        TweakSnapshot.Write(disabledService, 4, createKey: true);

        var written = _snapshot.Apply("T", [new TweakChange(disabledService, 3, 2, current => current is int start && start >= 3)]);

        Assert.Empty(written);
        Assert.Equal(4, TweakSnapshot.Read(disabledService));
        Assert.False(_snapshot.HasRecord("T"));
    }

    [Fact]
    public void A_failed_apply_puts_everything_back()
    {
        var value = At("V");
        TweakSnapshot.Write(value, 80, createKey: true);
        var unwritable = At(new string('x', 16384)); // over the registry's name limit: reads as missing, can't be written

        Assert.ThrowsAny<Exception>(() => _snapshot.Apply("T", [Set(value, 5), Set(unwritable, 1)]));

        Assert.Equal(80, TweakSnapshot.Read(value));
        Assert.False(_snapshot.HasRecord("T"));
    }

    [Fact]
    public void An_unsupported_type_is_refused_before_anything_is_written()
    {
        TweakLocation value = At("V"), binary = At("Binary");
        TweakSnapshot.Write(value, 80, createKey: true);
        using (var key = Registry.CurrentUser.OpenSubKey(binary.Path, writable: true)!) key.SetValue("Binary", new byte[] { 1, 2 });

        Assert.Throws<InvalidDataException>(() => _snapshot.Apply("T", [Set(value, 5), Set(binary, 1)]));
        Assert.Equal(80, TweakSnapshot.Read(value));
    }

    [Fact]
    public void Restore_does_not_recreate_a_key_removed_since()
    {
        var service = At("Start", "Uninstalled");
        TweakSnapshot.Write(service, 2, createKey: true);
        _snapshot.Apply("T", [Set(service, 4)]);
        Registry.CurrentUser.DeleteSubKeyTree(service.Path);

        _snapshot.Restore("T");
        Assert.Null(Registry.CurrentUser.OpenSubKey(service.Path));
        Assert.False(_snapshot.HasRecord("T"));
    }

    [Fact]
    public void Paused_list_ignores_services_a_boost_cannot_pause_and_clears_missing_ones()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(_base, writable: true)!)
            key.SetValue("PausedServices", new[] { "NotInstalled_WinGovernorTest", "Spooler" }, RegistryValueKind.MultiString);
        var paused = new PausedServices(Registry.CurrentUser, _base, ["NotInstalled_WinGovernorTest"]);

        Assert.Equal(["NotInstalled_WinGovernorTest"], paused.Names);
        Assert.Empty(paused.RestoreAll());
        Assert.Empty(paused.Names);
    }

    [Fact]
    public void A_service_that_refuses_to_stop_is_not_left_listed()
    {
        // RpcSs always runs and refuses to stop, so this can't harm the PC.
        using var rpc = new ServiceController("RpcSs");
        Assert.Equal(ServiceControllerStatus.Running, rpc.Status);
        var paused = new PausedServices(Registry.CurrentUser, _base, ["RpcSs"]);

        Assert.False(paused.Pause("RpcSs"));
        Assert.Empty(paused.Names);
    }

    [Fact]
    public void Power_floor_is_read_without_parsing_text()
    {
        var plan = NativeMethods.GetActivePowerPlan();
        Assert.NotNull(plan);
        Assert.InRange(NativeMethods.GetAcMinProcessorState(plan.Value) ?? -1, 0, 100);
    }

    [Fact]
    public void Every_offered_tweak_has_something_to_change()
    {
        var tweaks = new SystemTweakService().GetTweaks();
        Assert.Contains(tweaks, t => t.Id == "GameDVR");
        Assert.All(tweaks, t => Assert.False(string.IsNullOrWhiteSpace(t.Title)));
    }
}
