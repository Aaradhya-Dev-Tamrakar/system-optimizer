using System.IO;
using WinGovernor.Services;
using Xunit;

namespace WinGovernor.Tests;

public class ManagedInstallTests
{
    [Theory]
    [InlineData("2.5.0.0", "2.5.0.9", true)]  // older
    [InlineData("2.5.0.9", "2.5.0.9", true)]  // same
    [InlineData("2.5.0.10", "2.5.0.9", false)] // a newer download can be tried
    public void Only_the_same_or_an_older_version_gives_way(string version, string installed, bool expected) =>
        Assert.Equal(expected, ManagedInstall.IsSpareCopy(@"C:\Elsewhere\WinGovernor.exe", new Version(version), new Version(installed)));

    [Fact]
    public void The_installed_copy_never_gives_way_to_itself() =>
        Assert.False(ManagedInstall.IsSpareCopy(ManagedInstall.ExecutablePath, new Version(2, 5, 0, 0), new Version(2, 5, 0, 0)));

    [Fact]
    public void A_source_build_still_runs()
    {
        // The test output folder holds WinGovernor.dll, as a source build does.
        string exe = Path.Combine(AppContext.BaseDirectory, "WinGovernor.exe");
        Assert.True(File.Exists(Path.ChangeExtension(exe, ".dll")));
        Assert.False(ManagedInstall.IsSpareCopy(exe, new Version(2, 5, 0, 0), new Version(2, 5, 0, 0)));
    }
}
