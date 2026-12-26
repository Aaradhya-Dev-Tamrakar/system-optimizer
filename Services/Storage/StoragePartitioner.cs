using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services.Storage
{
    public sealed record StoragePartitionPlan(
        StorageInventorySummary CoordinatorSummary,
        IReadOnlyList<IReadOnlyList<StoragePartitionJob>> Buckets);

    public static class StoragePartitioner
    {
        public static string PrepareStartPath(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                throw new StorageScanRefusedException();

            // Check raw syntax before Path.GetFullPath can normalize or resolve device paths.
            if (rawPath.StartsWith(@"\\", StringComparison.Ordinal) || rawPath.StartsWith("//", StringComparison.Ordinal))
                throw new StorageScanRefusedException();

            string full = Path.GetFullPath(rawPath);
            string expanded = StorageNativeMethods.ExpandLongPath(full);
            if (StorageScanPolicy.IsRefusedStartPath(expanded))
                throw new StorageScanRefusedException();

            return expanded;
        }

        public static StoragePartitionPlan BuildPlan(string startPath, int maxWorkers)
        {
            if (maxWorkers is < StorageScanOptions.MinWorkers or > StorageScanOptions.MaxSupportedWorkers)
                throw new ArgumentOutOfRangeException(nameof(maxWorkers));

            DirectoryInspectResult rootResult = StorageDirectoryScanner.InspectDirectory(
                new StoragePartitionJob(startPath, GroupRoot: null, Kind: null));

            if (rootResult.Summary.Directories == 0)
                throw new StorageScanRefusedException("refused: starting folder is linked, excluded or unreadable");

            StorageInventorySummary coordinator = rootResult.Summary;
            var pending = new List<StoragePartitionJob>();

            foreach (StoragePartitionJob child in rootResult.Children)
            {
                if (child.Kind != null)
                {
                    pending.Add(child);
                }
                else
                {
                    DirectoryInspectResult level1 = StorageDirectoryScanner.InspectDirectory(child);
                    coordinator = coordinator.Add(level1.Summary);
                    pending.AddRange(level1.Children);
                }
            }

            List<StoragePartitionJob> uniqueSorted = DeduplicateAndSort(pending);
            int bucketCount = uniqueSorted.Count == 0 ? 0 : Math.Min(maxWorkers, uniqueSorted.Count);
            var buckets = new List<List<StoragePartitionJob>>(bucketCount);
            for (int i = 0; i < bucketCount; i++)
                buckets.Add(new List<StoragePartitionJob>());

            for (int i = 0; i < uniqueSorted.Count; i++)
                buckets[i % bucketCount].Add(uniqueSorted[i]);

            return new StoragePartitionPlan(coordinator, buckets);
        }

        internal static List<StoragePartitionJob> DeduplicateAndSort(IEnumerable<StoragePartitionJob> jobs)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<StoragePartitionJob>();

            foreach (StoragePartitionJob job in jobs.OrderBy(static j => j.Path, StringComparer.OrdinalIgnoreCase))
            {
                string normalized = Normalize(job.Path);
                if (!seen.Add(normalized)) continue;
                result.Add(job);
            }

            return result;
        }

        private static string Normalize(string path)
        {
            string full = Path.GetFullPath(path);
            return full.TrimEnd('\\', '/');
        }
    }
}
