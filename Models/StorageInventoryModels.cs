using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WinGovernor.Models
{
    public sealed record StorageScanOptions
    {
        public const int MinWorkers = 1;
        public const int MaxSupportedWorkers = 6;

        public int MaxWorkers { get; init; } = MaxSupportedWorkers;
        public TimeSpan WorkerTimeout { get; init; } = TimeSpan.FromMinutes(2);
        public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromMinutes(5);
        public bool UseChildProcessForSingleWorker { get; init; }

        public void Validate()
        {
            if (MaxWorkers is < MinWorkers or > MaxSupportedWorkers)
                throw new ArgumentOutOfRangeException(nameof(MaxWorkers), $"MaxWorkers must be between {MinWorkers} and {MaxSupportedWorkers}.");
            if (WorkerTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(WorkerTimeout), "WorkerTimeout must be positive.");
            if (TotalTimeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(TotalTimeout), "TotalTimeout must be positive.");
        }
    }

    public sealed record StoragePartitionJob(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("groupRoot")] string? GroupRoot,
        [property: JsonPropertyName("kind")] string? Kind);

    public sealed record StorageWorkerRequest(
        [property: JsonPropertyName("jobs")] IReadOnlyList<StoragePartitionJob> Jobs,
        [property: JsonPropertyName("deadlineUtcTicks")] long DeadlineUtcTicks);

    public sealed record StorageInventorySummary
    {
        [JsonPropertyName("dirs")]
        public long Directories { get; init; }

        [JsonPropertyName("files")]
        public long Files { get; init; }

        [JsonPropertyName("excluded")]
        public long Excluded { get; init; }

        [JsonPropertyName("errors")]
        public long Errors { get; init; }

        [JsonPropertyName("envBytes")]
        public long EnvBytes { get; init; }

        [JsonPropertyName("cacheBytes")]
        public long CacheBytes { get; init; }

        [JsonPropertyName("buildBytes")]
        public long BuildBytes { get; init; }

        [JsonPropertyName("totalBytes")]
        public long TotalBytes { get; init; }

        [JsonPropertyName("workersUsed")]
        public int WorkersUsed { get; init; }

        [JsonPropertyName("timedOut")]
        public bool TimedOut { get; init; }

        [JsonIgnore]
        public TimeSpan Elapsed { get; init; }

        public StorageInventorySummary Add(StorageInventorySummary other) => new()
        {
            Directories = Directories + other.Directories,
            Files = Files + other.Files,
            Excluded = Excluded + other.Excluded,
            Errors = Errors + other.Errors,
            EnvBytes = EnvBytes + other.EnvBytes,
            CacheBytes = CacheBytes + other.CacheBytes,
            BuildBytes = BuildBytes + other.BuildBytes,
            TotalBytes = TotalBytes + other.TotalBytes,
            WorkersUsed = Math.Max(WorkersUsed, other.WorkersUsed),
            TimedOut = TimedOut || other.TimedOut,
            Elapsed = Elapsed >= other.Elapsed ? Elapsed : other.Elapsed,
        };
    }

    public readonly record struct StorageScanProgress(int CompletedWorkers, int TotalWorkers);

    public sealed class StorageScanRefusedException : InvalidOperationException
    {
        public StorageScanRefusedException()
            : base("refused: protected or unsupported starting folder")
        {
        }

        public StorageScanRefusedException(string message)
            : base(message)
        {
        }
    }
}
