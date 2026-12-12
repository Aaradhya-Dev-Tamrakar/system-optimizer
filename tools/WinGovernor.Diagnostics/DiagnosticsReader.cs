using System.Text.Json;
using WinGovernor.Native;
using WinGovernor.Services;

namespace WinGovernor.Diagnostics;

internal static class DiagnosticsReader
{
    internal const int DefaultHangLimit = 10;
    internal const int MaxHangLimit = 100;
    private const int MaxRecentLogEntries = 1000;
    private static readonly JsonSerializerOptions LogJsonOptions = new(JsonSerializerDefaults.Web);

    internal static bool IsValidHangLimit(int limit) => limit is >= 1 and <= MaxHangLimit;

    internal static MemoryStatus GetMemoryStatus()
    {
        var metrics = MemoryStatusReader.Read();
        bool physicalAvailable = metrics.TotalPhysicalBytes > 0;

        return new MemoryStatus(
            physicalAvailable && metrics.StandbyBytes.HasValue ? "ok" :
                physicalAvailable || metrics.StandbyBytes.HasValue ? "partial" : "unavailable",
            DateTimeOffset.UtcNow,
            physicalAvailable ? metrics.TotalPhysicalBytes : null,
            physicalAvailable ? metrics.AvailableBytes : null,
            physicalAvailable ? metrics.InUseBytes : null,
            metrics.StandbyBytes,
            metrics.FreeBytes);
    }

    internal static HangHistory ListRecentHangs(
        int limit = DefaultHangLimit, CancellationToken cancellationToken = default)
    {
        try
        {
            using var stream = new FileStream(HangLogLocation.FilePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var recentEntries = new Queue<HangEntry?>(MaxRecentLogEntries);

            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (recentEntries.Count == MaxRecentLogEntries)
                    recentEntries.Dequeue();
                recentEntries.Enqueue(ParseEntry(line));
            }

            // End-of-episode updates are appended using the same PID and detection timestamp.
            var records = recentEntries.Reverse()
                .OfType<HangEntry>()
                .DistinctBy(entry => (entry.Pid, entry.Timestamp))
                .OrderByDescending(entry => entry.Timestamp)
                .Take(limit)
                .ToArray();

            int skippedEntries = recentEntries.Count(entry => entry is null);
            return new HangHistory(skippedEntries == 0 ? "ok" : "partial", records, skippedEntries);
        }
        catch (FileNotFoundException)
        {
            return new HangHistory("missing", [], 0);
        }
        catch (DirectoryNotFoundException)
        {
            return new HangHistory("missing", [], 0);
        }
        catch (IOException)
        {
            return new HangHistory("unavailable", [], 0);
        }
        catch (UnauthorizedAccessException)
        {
            return new HangHistory("unavailable", [], 0);
        }
    }

    private static HangEntry? ParseEntry(string line)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<HangEntry>(line, LogJsonOptions);
            return entry is { Pid: > 0 } && entry.Timestamp != default ? entry : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

internal sealed record MemoryStatus(string Status, DateTimeOffset SampledAtUtc, ulong? TotalPhysicalBytes,
    ulong? AvailableBytes, ulong? InUseBytes, ulong? StandbyBytes, ulong? FreeBytes);

internal sealed record HangHistory(string Status, HangEntry[] Records, int SkippedEntries);

// Project the log onto diagnostic fields. Executable paths and other log metadata stay local.
internal sealed record HangEntry(DateTimeOffset Timestamp, int Pid, string? ProcessName,
    double HangDurationSeconds, bool Recovered, DateTimeOffset? RecoveredAt, bool KilledByUser, bool Exited);
