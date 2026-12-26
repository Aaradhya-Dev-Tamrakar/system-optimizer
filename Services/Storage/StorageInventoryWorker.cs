using System;
using System.Text.Json;
using System.Threading;
using WinGovernor.Models;

namespace WinGovernor.Services.Storage
{
    public static class StorageInventoryWorker
    {
        public const string WorkerArgument = "--storage-worker";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };

        public static int RunFromStdIo()
        {
            try
            {
                string payload = Console.In.ReadToEnd();
                if (string.IsNullOrWhiteSpace(payload))
                {
                    Console.Error.WriteLine("scan failed: InvalidDataException");
                    return 1;
                }

                StorageWorkerRequest? request = JsonSerializer.Deserialize<StorageWorkerRequest>(payload, JsonOptions);
                if (request == null || request.Jobs == null)
                {
                    Console.Error.WriteLine("scan failed: InvalidDataException");
                    return 1;
                }

                using var cts = new CancellationTokenSource();
                long nowTicks = DateTime.UtcNow.Ticks;
                long remainingTicks = request.DeadlineUtcTicks - nowTicks;
                if (remainingTicks <= 0)
                {
                    cts.Cancel();
                }
                else
                {
                    TimeSpan remaining = TimeSpan.FromTicks(remainingTicks);
                    if (remaining < TimeSpan.FromDays(1))
                        cts.CancelAfter(remaining);
                }

                StorageInventorySummary summary = StorageDirectoryScanner.ScanPartition(request.Jobs, cts.Token);
                Console.Out.Write(JsonSerializer.Serialize(summary, JsonOptions));
                Console.Out.Flush();
                return summary.TimedOut ? 2 : 0;
            }
            catch (Exception ex)
            {
                // Never echo paths or raw arguments on failure.
                Console.Error.WriteLine($"scan failed: {ex.GetType().Name}");
                return 1;
            }
        }
    }
}
