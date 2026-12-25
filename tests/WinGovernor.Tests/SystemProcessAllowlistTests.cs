using WinGovernor.Native;

namespace WinGovernor.Tests;

public sealed class SystemProcessAllowlistTests
{
    [Theory]
    [InlineData("System")]
    [InlineData("CSRSS")]
    [InlineData("wininit")]
    [InlineData("WINLOGON")]
    [InlineData("services")]
    [InlineData("lsass")]
    [InlineData("svchost")]
    [InlineData("audiodg")]
    public void Core_windows_process_names_are_protected_regardless_of_case(string name)
    {
        Assert.True(SystemProcessAllowlist.IsProtected(name));
        Assert.True(SystemProcessAllowlist.IsProtected(name, includeExplorer: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explorer_protection_follows_the_opt_in_flag(bool includeExplorer)
    {
        Assert.Equal(includeExplorer, SystemProcessAllowlist.IsProtected("EXPLORER", includeExplorer));
        Assert.False(SystemProcessAllowlist.IsProtected("ExampleApplication", includeExplorer));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n")]
    public void Missing_or_whitespace_names_are_protected(string? name)
    {
        Assert.True(SystemProcessAllowlist.IsProtected(name));
    }

    [Fact]
    public void No_memory_command_can_empty_every_process_at_once()
    {
        // Command 2 (MemoryEmptyWorkingSets) is system-wide, so it would bypass this list.
        Assert.False(Enum.IsDefined((NativeMethods.SYSTEM_MEMORY_LIST_COMMAND)2));
    }
}
