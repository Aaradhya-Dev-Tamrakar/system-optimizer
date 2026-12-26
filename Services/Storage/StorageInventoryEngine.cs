using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinGovernor.Models;
using WinGovernor.Native;

namespace WinGovernor.Services.Storage
{
    public sealed class StorageInventoryEngine
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        private readonly Func<StorageWorkerCommand> _workerCommandResolver;

        public StorageInventoryEngine()
            : this(StorageWorkerLauncher.ResolveDefault)
        {
        }

        internal StorageInventoryEngine(Func<StorageWorkerCommand> workerCommandResolver)
        {
            _workerCommandResolver = workerCommandResolver ?? throw new ArgumentNullException(nameof(workerCommandResolver));
        }

        public async Task<StorageInventorySummary> ScanAsync(
            string startingFolder,
            StorageScanOptions? options = null,
            IProgress<StorageScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            options ??= new StorageScanOptions();
            options.Validate();

            var stopwatch = Stopwatch.StartNew();
            string startPath = StoragePartitioner.PrepareStartPath(startingFolder);
            StoragePartitionPlan plan = StoragePartitioner.BuildPlan(startPath, options.MaxWorkers);

            StorageInventorySummary total = plan.CoordinatorSummary;
            int bucketCount = plan.Buckets.Count;
            if (bucketCount == 0)
            {
                stopwatch.Stop();
                return total with { WorkersUsed = 1, Elapsed = stopwatch.Elapsed };
            }

            if (options.MaxWorkers == 1 && !options.UseChildProcessForSingleWorker)
            {
                for (int i = 0; i < bucketCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    StorageInventorySummary part = StorageDirectoryScanner.ScanPartition(plan.Buckets[i], cancellationToken);
                    total = total.Add(part);
                    progress?.Report(new StorageScanProgress(i + 1, bucketCount));
                }

                stopwatch.Stop();
                return total with { WorkersUsed = 1, Elapsed = stopwatch.Elapsed };
            }

            using var totalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            totalCts.CancelAfter(options.TotalTimeout);

            using var jobObject = new WindowsJobObject();
            int completed = 0;
            var workerTasks = new Task<StorageInventorySummary>[bucketCount];
            DateTime scanDeadlineUtc = DateTime.UtcNow + options.TotalTimeout;

            for (int i = 0; i < bucketCount; i++)
            {
                IReadOnlyList<StoragePartitionJob> bucket = plan.Buckets[i];
                workerTasks[i] = RunWorkerAsync(
                    bucket,
                    options.WorkerTimeout,
                    scanDeadlineUtc,
                    jobObject,
                    totalCts.Token,
                    () =>
                    {
                        int done = Interlocked.Increment(ref completed);
                        progress?.Report(new StorageScanProgress(done, bucketCount));
                    });
            }

            try
            {
                StorageInventorySummary[] workerResults = await Task.WhenAll(workerTasks).ConfigureAwait(false);
                foreach (StorageInventorySummary result in workerResults)
                    total = total.Add(result);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                stopwatch.Stop();
                return total with { WorkersUsed = bucketCount, TimedOut = true, Elapsed = stopwatch.Elapsed };
            }

            stopwatch.Stop();
            return total with { WorkersUsed = bucketCount, Elapsed = stopwatch.Elapsed };
        }

        private async Task<StorageInventorySummary> RunWorkerAsync(
            IReadOnlyList<StoragePartitionJob> bucket,
            TimeSpan workerTimeout,
            DateTime scanDeadlineUtc,
            WindowsJobObject jobObject,
            CancellationToken cancellationToken,
            Action onCompleted)
        {
            StorageWorkerCommand cmd = _workerCommandResolver();
            var startInfo = new ProcessStartInfo
            {
                FileName = cmd.FileName,
                Arguments = cmd.Arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            DateTime workerDeadline = DateTime.UtcNow + workerTimeout;
            DateTime effectiveDeadline = workerDeadline < scanDeadlineUtc ? workerDeadline : scanDeadlineUtc;
            var request = new StorageWorkerRequest(bucket, effectiveDeadline.Ticks);
            string requestJson = JsonSerializer.Serialize(request, JsonOptions);

            using var process = new Process { StartInfo = startInfo };
            using var workerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            workerCts.CancelAfter(workerTimeout);

            try
            {
                if (!process.Start())
                    return new StorageInventorySummary { Errors = 1 };

                jobObject.TryAssignProcess(process);

                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(workerCts.Token);
                Task<string> stderrTask = process.StandardError.ReadToEndAsync(workerCts.Token);

                await process.StandardInput.WriteAsync(requestJson.AsMemory(), workerCts.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(workerCts.Token).ConfigureAwait(false);
                process.StandardInput.Close();

                await process.WaitForExitAsync(workerCts.Token).ConfigureAwait(false);
                string stdout = await stdoutTask.ConfigureAwait(false);
                _ = await stderrTask.ConfigureAwait(false);

                if (process.ExitCode != 0 && process.ExitCode != 2)
                    return new StorageInventorySummary { Errors = 1 };

                StorageInventorySummary? summary = JsonSerializer.Deserialize<StorageInventorySummary>(stdout, JsonOptions);
                return summary ?? new StorageInventorySummary { Errors = 1 };
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                if (cancellationToken.IsCancellationRequested)
                    throw;
                return new StorageInventorySummary { TimedOut = true, Errors = 1 };
            }
            catch
            {
                TryKillProcessTree(process);
                return new StorageInventorySummary { Errors = 1 };
            }
            finally
            {
                onCompleted();
            }
        }

        private static void TryKillProcessTree(Process process)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort; JobObject KILL_ON_JOB_CLOSE guarantees teardown.
            }
        }
    }
}
