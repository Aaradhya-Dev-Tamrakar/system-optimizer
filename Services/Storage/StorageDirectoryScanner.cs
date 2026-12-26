using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services.Storage
{
    public readonly record struct DirectoryInspectResult(
        IReadOnlyList<StoragePartitionJob> Children,
        StorageInventorySummary Summary);

    public static class StorageDirectoryScanner
    {
        public static DirectoryInspectResult InspectDirectory(StoragePartitionJob job)
        {
            var children = new List<StoragePartitionJob>();
            long dirs = 0;
            long files = 0;
            long excluded = 0;
            long errors = 0;
            long envBytes = 0;
            long cacheBytes = 0;
            long buildBytes = 0;
            long totalBytes = 0;

            bool isDriveRoot = StorageScanPolicy.IsDriveRoot(job.Path);
            try
            {
                using PinnedDirectoryHandle pin = StorageNativeMethods.PinDirectory(job.Path);
                if (!pin.MatchesRequestedPath
                    || !StorageNativeMethods.TryGetFileAttributes(job.Path, out uint preAttrs)
                    || StorageScanPolicy.IsBlockedAttributes(preAttrs, isDriveRoot))
                {
                    return new DirectoryInspectResult(
                        Array.Empty<StoragePartitionJob>(),
                        new StorageInventorySummary { Excluded = 1 });
                }

                List<StorageDirectoryEntry> entries = StorageNativeMethods.EnumerateDirectoryEntries(job.Path);
                dirs = 1;

                foreach (StorageDirectoryEntry entry in entries)
                {
                    if (StorageScanPolicy.IsExcludedName(entry.Name))
                    {
                        excluded++;
                        continue;
                    }

                    if (StorageScanPolicy.IsBlockedAttributes(entry.Attributes, isDriveRoot: false))
                    {
                        excluded++;
                        continue;
                    }

                    if (entry.IsDirectory)
                    {
                        string? childKind = job.Kind ?? StorageScanPolicy.ClassifyFolderName(entry.Name);
                        string childPath = Path.Combine(job.Path, entry.Name);
                        string? groupRoot = job.GroupRoot ?? (childKind != null ? childPath : null);
                        children.Add(new StoragePartitionJob(childPath, groupRoot, childKind));
                    }
                    else
                    {
                        files++;
                        totalBytes += entry.FileSize;
                        switch (job.Kind)
                        {
                            case "env":
                                envBytes += entry.FileSize;
                                break;
                            case "cache":
                                cacheBytes += entry.FileSize;
                                break;
                            case "build":
                                buildBytes += entry.FileSize;
                                break;
                        }
                    }
                }

                // Write sharing permits an empty directory to be replaced by a link in place.
                if (!StorageNativeMethods.TryGetFileAttributes(job.Path, out uint postAttrs)
                    || StorageScanPolicy.IsBlockedAttributes(postAttrs, isDriveRoot))
                {
                    return new DirectoryInspectResult(
                        Array.Empty<StoragePartitionJob>(),
                        new StorageInventorySummary { Excluded = 1 });
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                errors++;
            }

            return new DirectoryInspectResult(
                children,
                new StorageInventorySummary
                {
                    Directories = dirs,
                    Files = files,
                    Excluded = excluded,
                    Errors = errors,
                    EnvBytes = envBytes,
                    CacheBytes = cacheBytes,
                    BuildBytes = buildBytes,
                    TotalBytes = totalBytes,
                });
        }

        public static StorageInventorySummary ScanPartition(
            IEnumerable<StoragePartitionJob> seeds,
            CancellationToken cancellationToken = default)
        {
            var stack = new Stack<StoragePartitionJob>(seeds);
            var totals = new StorageInventorySummary();
            bool timedOut = false;

            while (stack.Count > 0)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }

                StoragePartitionJob current = stack.Pop();
                DirectoryInspectResult result = InspectDirectory(current);
                totals = totals.Add(result.Summary);

                for (int i = 0; i < result.Children.Count; i++)
                    stack.Push(result.Children[i]);
            }

            return timedOut ? totals with { TimedOut = true } : totals;
        }
    }
}
