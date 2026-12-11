using Microsoft.Win32;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class PinTipTests : IDisposable
{
    private readonly string _keyPath = $@"Software\WinGovernor.Tests\{Guid.NewGuid():N}";
    private readonly string _pinned = Path.Combine(Path.GetTempPath(), $"wg-pins-{Guid.NewGuid():N}");

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        if (Directory.Exists(_pinned)) Directory.Delete(_pinned, recursive: true);
    }

    private bool Open() => PinTip.ShouldShow(Registry.CurrentUser, _keyPath, _pinned);

    [Fact]
    public void The_tip_shows_only_on_the_second_open()
    {
        Assert.Equal([false, true, false, false], new[] { Open(), Open(), Open(), Open() }); // no pinned folder at all
    }

    [Fact]
    public void A_pinned_app_never_gets_the_tip_even_after_unpinning()
    {
        Directory.CreateDirectory(_pinned);
        string pin = Path.Combine(_pinned, "WinGovernor.lnk");
        File.WriteAllText(Path.Combine(_pinned, "Other App.lnk"), "");
        Assert.False(Open());

        File.WriteAllText(pin, "");
        Assert.False(Open()); // would have been the tip

        File.Delete(pin);
        Assert.False(Open());
    }
}
