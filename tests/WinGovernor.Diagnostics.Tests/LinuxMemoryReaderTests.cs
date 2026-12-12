namespace WinGovernor.Diagnostics.Tests;

public sealed class LinuxMemoryReaderTests
{
    [Fact]
    public void ConvertsMeminfoAndReportsPressureWithoutSwap()
    {
        var sample = LinuxMemoryReader.Parse(
            ["MemTotal:  4096 kB", "MemAvailable:\t3072 kB", "SwapTotal: 0 kB", "SwapFree: 0 kB"],
            ["some avg10=0.25 avg60=0.10 avg300=0.02 total=42", "full avg10=0.00 total=0"]);

        Assert.Equal("ok", sample.Status);
        Assert.Equal(4096UL * 1024, sample.TotalPhysicalBytes);
        Assert.Equal(3072UL * 1024, sample.AvailableBytes);
        Assert.Equal(1024UL * 1024, sample.InUseBytes);
        Assert.Equal(0UL, sample.SwapTotalBytes);
        Assert.Equal(0UL, sample.SwapUsedBytes);
        Assert.Equal(0.25, sample.PressureSomeAvg10Percent);
        Assert.Equal(0.0, sample.PressureFullAvg10Percent);
    }

    [Fact]
    public void MissingPressureLeavesPhysicalMemoryAndSwapUsable()
    {
        var sample = LinuxMemoryReader.Parse(
            ["MemTotal: 4096 kB", "MemAvailable: 2048 kB", "SwapTotal: 1024 kB", "SwapFree: 768 kB"], []);

        Assert.Equal("partial", sample.Status);
        Assert.Equal(256UL * 1024, sample.SwapUsedBytes);
        Assert.Null(sample.PressureSomeAvg10Percent);
        Assert.Null(sample.PressureFullAvg10Percent);
    }

    [Fact]
    public void MalformedCountersDoNotProduceImpossibleValues()
    {
        var sample = LinuxMemoryReader.Parse(
            ["MemTotal: 4096 kB", "MemAvailable: 4100 kB", "SwapTotal: 4 kB", "SwapFree: 5 kB"],
            ["some avg10=NaN", "full avg10=101.0"]);

        Assert.Equal("partial", sample.Status);
        Assert.Null(sample.AvailableBytes);
        Assert.Null(sample.InUseBytes);
        Assert.Null(sample.SwapUsedBytes);
        Assert.Null(sample.PressureSomeAvg10Percent);
        Assert.Null(sample.PressureFullAvg10Percent);
    }

    [Fact]
    public void MissingAndOverflowingCountersRemainUnavailable()
    {
        var sample = LinuxMemoryReader.Parse(["MemTotal: 18446744073709551615 kB", "SwapTotal: 12 bytes"], []);

        Assert.Equal("unavailable", sample.Status);
        Assert.Null(sample.TotalPhysicalBytes);
        Assert.Null(sample.SwapTotalBytes);
    }
}
