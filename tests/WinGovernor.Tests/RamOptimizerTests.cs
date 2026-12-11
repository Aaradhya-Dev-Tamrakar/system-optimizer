using WinGovernor.Models;
using WinGovernor.Services;
using Action = WinGovernor.Services.RamOptimizerService.AutoCleanAction;

namespace WinGovernor.Tests;

public sealed class RamOptimizerTests
{
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void In_use_boundary_takes_precedence_over_a_standby_trigger(int gib)
    {
        ulong total = (ulong)gib << 30;
        ulong inUse = FirstByteAtPercent(total, 85);
        ulong standby = FirstByteAtPercent(total, 12);
        Assert.Equal(Action.Full, Decide(total, total - inUse, standby));
        Assert.Equal(Action.StandbyOnly, Decide(total, total - inUse + 1, standby));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void Standby_threshold_selects_standby_only(int gib)
    {
        ulong total = (ulong)gib << 30;
        ulong available = total / 2;
        ulong standby = FirstByteAtPercent(total, 20);
        Assert.Equal(Action.StandbyOnly, Decide(total, available, standby));
        Assert.Equal(Action.None, Decide(total, available, standby - 1));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    public void Low_free_threshold_selects_standby_only(int gib)
    {
        ulong total = (ulong)gib << 30;
        ulong free = FirstByteAtPercent(total, 5);
        ulong standby = FirstByteAtPercent(total, 15);
        Assert.Equal(Action.StandbyOnly, Decide(total, standby + free - 1, standby));
        Assert.Equal(Action.None, Decide(total, standby + free, standby));
    }

    [Fact]
    public void Missing_standby_disables_only_standby_routes()
    {
        const ulong total = 16UL << 30;
        Assert.Equal(Action.None, Decide(total, total / 4, null));
        Assert.Equal(Action.Full, Decide(total, total / 16, null));
    }

    private static Action Decide(ulong total, ulong available, ulong? standby) =>
        RamOptimizerService.GetAutoCleanAction(new MemoryMetrics
        {
            TotalPhysicalBytes = total,
            AvailableBytes = available,
            StandbyBytes = standby
        });

    private static ulong FirstByteAtPercent(ulong total, ulong percent) => (total * percent + 99) / 100;
}
