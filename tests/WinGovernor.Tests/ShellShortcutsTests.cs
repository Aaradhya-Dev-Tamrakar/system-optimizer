using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class ShellShortcutsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"wg shortcuts {Guid.NewGuid():N}");
    private string Exe => Path.Combine(_root, "WinGovernor.exe");

    public ShellShortcutsTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(Exe, new byte[256]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void AppId_round_trips_on_a_shortcut()
    {
        string lnk = Path.Combine(_root, "WinGovernor.lnk");
        ShellShortcuts.CreateOrUpdate(lnk, Exe, _root);

        Assert.Equal(Exe, ShellShortcuts.GetTarget(lnk));
        Assert.Equal(ShellShortcuts.AppId, ShellShortcuts.GetAppId(lnk));
    }

    [Fact]
    public void Repair_migrates_user_shortcut_to_common_programs_with_AppId()
    {
        string common = Path.Combine(_root, "CommonPrograms");
        string user = Path.Combine(_root, "UserPrograms");
        Directory.CreateDirectory(user);
        string userLnk = Path.Combine(user, "WinGovernor.lnk");
        ShellShortcuts.CreateOrUpdate(userLnk, Exe, _root);

        ShellShortcuts.Repair(common, user, [], Exe);

        string commonLnk = Path.Combine(common, "WinGovernor.lnk");
        Assert.True(File.Exists(commonLnk));
        Assert.Equal(Exe, ShellShortcuts.GetTarget(commonLnk));
        Assert.Equal(ShellShortcuts.AppId, ShellShortcuts.GetAppId(commonLnk));
        Assert.False(File.Exists(userLnk));
    }

    [Fact]
    public void Repair_stamps_matching_pin_and_leaves_unrelated_shortcut_untouched()
    {
        string common = Path.Combine(_root, "CommonPrograms");
        string pins = Path.Combine(_root, "Pins");
        Directory.CreateDirectory(pins);

        string otherExe = Path.Combine(_root, "Other.exe");
        File.WriteAllBytes(otherExe, new byte[64]);

        string matchingPin = Path.Combine(pins, "WinGovernor.lnk");
        string otherPin = Path.Combine(pins, "Other.lnk");
        ShellShortcuts.CreateOrUpdate(otherPin, otherExe, _root);

        // Create a legacy pin without AppId via WScript.Shell COM
        var wshType = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic wsh = Activator.CreateInstance(wshType)!;
        dynamic legacy = wsh.CreateShortcut(matchingPin);
        legacy.TargetPath = Exe;
        legacy.WorkingDirectory = _root;
        legacy.Save();

        Assert.Null(ShellShortcuts.GetAppId(matchingPin));

        ShellShortcuts.Repair(common, Path.Combine(_root, "UserPrograms"), [pins], Exe);

        Assert.Equal(ShellShortcuts.AppId, ShellShortcuts.GetAppId(matchingPin));
        Assert.Equal(otherExe, ShellShortcuts.GetTarget(otherPin));
    }
}
