using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class PendingCrashTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"wg-crash-{Guid.NewGuid():N}.txt");

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void A_crash_is_offered_until_it_is_cleared()
    {
        Assert.Null(PendingCrash.Read(_path));

        PendingCrash.Save("v2.5.0 System.InvalidOperationException", _path);
        Assert.Equal("v2.5.0 System.InvalidOperationException", PendingCrash.Read(_path));
        Assert.NotNull(PendingCrash.Read(_path)); // a launch that stays in the tray keeps it for later

        PendingCrash.Clear(_path);
        Assert.Null(PendingCrash.Read(_path));
        PendingCrash.Clear(_path); // nothing left to clear
    }

    [Fact]
    public void An_empty_file_is_not_a_crash()
    {
        File.WriteAllText(_path, " \n");
        Assert.Null(PendingCrash.Read(_path));
    }
}
