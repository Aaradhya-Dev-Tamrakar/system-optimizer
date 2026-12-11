using System.Diagnostics;
using Microsoft.Win32;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class UninstallerTests : IDisposable
{
    private readonly string _keyPath = $@"Software\WinGovernor.Tests\{Guid.NewGuid():N}";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"wg uninstall {Guid.NewGuid():N}");
    private string Exe => Path.Combine(_dir, "WinGovernor.exe");

    public UninstallerTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Exe, new byte[4096]);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void An_update_refreshes_the_entry_but_keeps_the_install_date()
    {
        Uninstaller.WriteEntry(Registry.CurrentUser, _keyPath, Exe, new Version(2, 6, 1, 0));
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true)!;
        Assert.Equal("WinGovernor", key.GetValue("DisplayName"));
        Assert.Equal("2.6.1", key.GetValue("DisplayVersion"));
        Assert.Equal(4, key.GetValue("EstimatedSize"));
        Assert.Equal($"\"{Exe}\" --uninstall", key.GetValue("UninstallString"));
        Assert.Equal($"\"{Exe}\" --uninstall --quiet", key.GetValue("QuietUninstallString"));
        Assert.Equal("https://aaradhyadt.github.io/WinGovernor/", key.GetValue("URLInfoAbout"));

        key.SetValue("InstallDate", "20200101");
        Uninstaller.WriteEntry(Registry.CurrentUser, _keyPath, Exe, new Version(2, 7, 0, 12));
        Assert.Equal("2.7.0.12", key.GetValue("DisplayVersion"));
        Assert.Equal("20200101", key.GetValue("InstallDate"));
    }

    [Fact]
    public void A_copy_that_is_not_installed_adds_no_entry()
    {
        const string entry = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WinGovernor";
        string? Version() { using var key = Registry.LocalMachine.OpenSubKey(entry); return key?.GetValue("DisplayVersion") as string; }
        string? before = Version();
        Uninstaller.Register(); // the test host is not the installed exe
        Assert.Equal(before, Version());
    }

    [Fact]
    public void The_entry_stays_until_the_exe_is_gone()
    {
        Uninstaller.WriteEntry(Registry.CurrentUser, _keyPath, Exe, new Version(2, 6, 1, 0));
        bool Listed() { using var key = Registry.CurrentUser.OpenSubKey(_keyPath); return key != null; }

        Process cleanup;
        using (File.Open(Exe, FileMode.Open, FileAccess.Read, FileShare.Read)) // in use, like a running exe
        {
            cleanup = Process.Start(Uninstaller.CleanupCommand(Exe, $@"HKCU\{_keyPath}"))!;
            Assert.False(cleanup.WaitForExit(2500));
            Assert.True(File.Exists(Exe));
            Assert.True(Listed());
        }

        using (cleanup) Assert.True(cleanup.WaitForExit(20000));
        Assert.False(Directory.Exists(_dir));
        Assert.False(Listed());
    }

    [Fact]
    public void ShortcutsToRemove_picks_only_matching_targets()
    {
        string other = Path.Combine(_dir, "Other.exe");
        File.WriteAllBytes(other, new byte[128]);
        string matchLnk = Path.Combine(_dir, "WinGovernor.lnk");
        string otherLnk = Path.Combine(_dir, "Other.lnk");
        ShellShortcuts.CreateOrUpdate(matchLnk, Exe, _dir);
        ShellShortcuts.CreateOrUpdate(otherLnk, other, _dir);

        var found = Uninstaller.ShortcutsToRemove([_dir, Path.Combine(_dir, "missing")], Exe).ToList();
        Assert.Equal([matchLnk], found);
    }
}
