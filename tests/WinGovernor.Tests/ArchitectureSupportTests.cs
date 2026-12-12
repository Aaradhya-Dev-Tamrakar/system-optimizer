using System.Runtime.InteropServices;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class ArchitectureSupportTests
{
    [Theory]
    [InlineData(Architecture.X64, "WinGovernor.exe", "WinGovernor.exe.sha256")]
    [InlineData(Architecture.X86, "WinGovernor-x86.exe", "WinGovernor-x86.exe.sha256")]
    public void UpdateService_selects_expected_assets_for_supported_architectures(
        Architecture architecture, string expectedExe, string expectedSha)
    {
        var assets = UpdateService.AssetsFor(architecture);
        Assert.NotNull(assets);
        Assert.Equal(expectedExe, assets.Value.ExeAsset);
        Assert.Equal(expectedSha, assets.Value.ShaAsset);
    }

    [Theory]
    [InlineData(Architecture.Arm64)]
    [InlineData(Architecture.Arm)]
    public void UpdateService_returns_null_for_unsupported_architectures(Architecture architecture) =>
        Assert.Null(UpdateService.AssetsFor(architecture));

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    public void Installer_rejects_32bit_install_on_64bit_windows(bool is64BitOs, bool is64BitProcess, bool expected) =>
        Assert.Equal(expected, Installer.IsSupportedInstallArchitecture(is64BitOs, is64BitProcess));

    [Fact]
    public void PropVariant_layout_matches_native_abi_on_x86_and_x64()
    {
        int expectedSize = IntPtr.Size == 8 ? 24 : 16;
        Assert.Equal(expectedSize, Marshal.SizeOf<ShellShortcuts.PropVariant>());
        Assert.Equal((IntPtr)8, Marshal.OffsetOf<ShellShortcuts.PropVariant>(nameof(ShellShortcuts.PropVariant.ptr)));
    }
}
