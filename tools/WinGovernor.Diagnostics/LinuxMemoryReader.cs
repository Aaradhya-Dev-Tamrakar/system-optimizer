using System.Globalization;

namespace WinGovernor.Diagnostics;

internal static class LinuxMemoryReader
{
    internal static LinuxMemoryStatus Read() => Parse(
        ReadLines("/proc/meminfo"),
        ReadLines("/proc/pressure/memory"));

    internal static LinuxMemoryStatus Parse(IEnumerable<string> meminfo, IEnumerable<string> pressure)
    {
        var memory = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (string line in meminfo)
        {
            int separator = line.IndexOf(':');
            if (separator < 0)
                continue;

            string[] fields = SplitFields(line[(separator + 1)..]);
            if (fields is [var value, "kB"] &&
                ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong kib) &&
                kib <= ulong.MaxValue / 1024)
                memory[line[..separator]] = kib * 1024;
        }

        ulong? total = GetBytes(memory, "MemTotal");
        ulong? available = GetBytes(memory, "MemAvailable");
        if (total == 0)
            total = null;
        if (available > total)
            available = null;
        ulong? swapTotal = GetBytes(memory, "SwapTotal");
        ulong? swapFree = GetBytes(memory, "SwapFree");
        ulong? swapUsed = swapFree <= swapTotal ? swapTotal - swapFree : null;

        double? some = null;
        double? full = null;
        foreach (string line in pressure)
        {
            switch (SplitFields(line))
            {
                case ["some", .. var someFields]:
                    some = ReadAverage(someFields);
                    break;
                case ["full", .. var fullFields]:
                    full = ReadAverage(fullFields);
                    break;
            }
        }

        string status = (total, available, swapTotal, swapUsed, some, full) switch
        {
            (not null, not null, not null, not null, not null, not null) => "ok",
            (null, null, null, null, null, null) => "unavailable",
            _ => "partial"
        };

        return new(status, DateTimeOffset.UtcNow, total, available, total - available, swapTotal, swapUsed, some, full);
    }

    private static string[] ReadLines(string path)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static ulong? GetBytes(Dictionary<string, ulong> memory, string key) =>
        memory.TryGetValue(key, out ulong value) ? value : null;

    private static string[] SplitFields(string line) =>
        line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static double? ReadAverage(string[] fields)
    {
        const string prefix = "avg10=";
        foreach (string field in fields)
        {
            if (field.StartsWith(prefix, StringComparison.Ordinal) &&
                double.TryParse(field.AsSpan(prefix.Length), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out double value) && value is >= 0 and <= 100)
                return value;
        }

        return null;
    }
}

internal sealed record LinuxMemoryStatus(string Status, DateTimeOffset SampledAtUtc,
    ulong? TotalPhysicalBytes, ulong? AvailableBytes, ulong? InUseBytes, ulong? SwapTotalBytes,
    ulong? SwapUsedBytes, double? PressureSomeAvg10Percent, double? PressureFullAvg10Percent);
