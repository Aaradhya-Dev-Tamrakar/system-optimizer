using System.Diagnostics;
using WinGovernor.Models;
using WinGovernor.Native;
using WinGovernor.Services.Storage;

namespace WinGovernor.Tests;

public sealed class StorageInventoryEngineTests : IDisposable
{
    private readonly string _root;

    public StorageInventoryEngineTests()
    {
        // Neutral folder name so #154 start-path exclusions do not refuse the fixture root itself.
        string raw = Path.Combine(Path.GetTempPath(), $"fx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(raw);
        _root = StorageNativeMethods.ExpandLongPath(Path.GetFullPath(raw));
    }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(_root)) return;
            foreach (string entry in Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(entry, FileAttributes.Normal); } catch { }
            }
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task Six_process_scan_matches_single_process_counts_bytes_and_exclusions()
    {
        BuildMixedFixture(_root);
        string[] beforeEntries = SnapshotFixture(_root);

        var engine = new StorageInventoryEngine();
        StorageInventorySummary single = await engine.ScanAsync(_root, new StorageScanOptions { MaxWorkers = 1 });
        StorageInventorySummary six = await engine.ScanAsync(_root, new StorageScanOptions { MaxWorkers = 6 });

        Assert.Equal(1, single.WorkersUsed);
        Assert.Equal(6, six.WorkersUsed);
        Assert.False(single.TimedOut);
        Assert.False(six.TimedOut);
        Assert.Equal(0, single.Errors);
        Assert.Equal(0, six.Errors);

        Assert.Equal(single.Directories, six.Directories);
        Assert.Equal(single.Files, six.Files);
        Assert.Equal(single.Excluded, six.Excluded);
        Assert.Equal(single.EnvBytes, six.EnvBytes);
        Assert.Equal(single.CacheBytes, six.CacheBytes);
        Assert.Equal(single.BuildBytes, six.BuildBytes);
        Assert.Equal(single.TotalBytes, six.TotalBytes);

        // Sanity checks that categorized and excluded entries were actually observed.
        Assert.True(single.EnvBytes > 0);
        Assert.True(single.CacheBytes > 0);
        Assert.True(single.BuildBytes > 0);
        Assert.True(single.Excluded > 0);

        // Read-only invariant: fixture contents must be unchanged.
        Assert.Equal(beforeEntries, SnapshotFixture(_root));
    }

    [Fact]
    public void Partitioner_creates_disjoint_sorted_buckets_bounded_by_worker_count()
    {
        for (int i = 0; i < 12; i++)
        {
            string cacheDir = Path.Combine(_root, $"proj-{i:D2}", "cache");
            Directory.CreateDirectory(cacheDir);
            File.WriteAllBytes(Path.Combine(cacheDir, "a.bin"), [1, 2, 3]);
        }

        StoragePartitionPlan plan = StoragePartitioner.BuildPlan(_root, maxWorkers: 6);
        Assert.Equal(6, plan.Buckets.Count);

        var allPaths = plan.Buckets
            .SelectMany(static b => b)
            .Select(static j => Path.GetFullPath(j.Path).TrimEnd('\\'))
            .ToList();

        Assert.Equal(12, allPaths.Count);
        Assert.Equal(allPaths.Count, allPaths.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        for (int i = 0; i < allPaths.Count; i++)
        {
            string a = allPaths[i] + @"\";
            for (int j = 0; j < allPaths.Count; j++)
            {
                if (i == j) continue;
                Assert.False(allPaths[j].StartsWith(a, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    [Fact]
    public async Task Worker_timeout_kills_stalled_child_process()
    {
        string pidFile = Path.Combine(_root, "worker.pid");
        string cacheDir = Path.Combine(_root, "branch", "cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "item.bin"), [1, 2, 3]);

        // Use cmd/powershell to record PID and sleep well past the timeout.
        var engine = new StorageInventoryEngine(() => new StorageWorkerCommand(
            "powershell.exe",
            $"-NoProfile -NonInteractive -Command \"$PID | Out-File -FilePath '{pidFile}' -Encoding ascii; Start-Sleep -Seconds 30\""));

        var sw = Stopwatch.StartNew();
        StorageInventorySummary summary = await engine.ScanAsync(
            _root,
            new StorageScanOptions
            {
                MaxWorkers = 2,
                UseChildProcessForSingleWorker = true,
                WorkerTimeout = TimeSpan.FromMilliseconds(800),
                TotalTimeout = TimeSpan.FromSeconds(5),
            });
        sw.Stop();

        Assert.True(summary.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));

        if (File.Exists(pidFile) && int.TryParse(File.ReadAllText(pidFile).Trim(), out int pid))
        {
            bool alive = false;
            try
            {
                using var proc = Process.GetProcessById(pid);
                alive = !proc.HasExited;
            }
            catch (ArgumentException)
            {
                alive = false;
            }
            Assert.False(alive);
        }
    }

    [Fact]
    public async Task Cancellation_stops_running_worker_processes()
    {
        string cacheDir = Path.Combine(_root, "branch", "cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "item.bin"), [1, 2, 3]);

        var engine = new StorageInventoryEngine(() => new StorageWorkerCommand(
            "powershell.exe",
            "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\""));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ScanAsync(
                _root,
                new StorageScanOptions
                {
                    MaxWorkers = 2,
                    UseChildProcessForSingleWorker = true,
                    WorkerTimeout = TimeSpan.FromSeconds(30),
                    TotalTimeout = TimeSpan.FromSeconds(30),
                },
                cancellationToken: cts.Token));
    }

    [Theory]
    [InlineData(@"\\server\share\folder")]
    [InlineData(@"\\?\C:\folder")]
    [InlineData("//server/share")]
    [InlineData("NUL")]
    [InlineData("")]
    public void Refuses_network_device_and_empty_start_paths(string path)
    {
        Assert.True(StorageScanPolicy.IsRefusedStartPath(path));
    }

    [Fact]
    public void Refuses_stream_syntax_and_leaks_no_path_in_exception()
    {
        string plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);

        var ex = Assert.Throws<StorageScanRefusedException>(() =>
            StoragePartitioner.PrepareStartPath($"{plain}::$INDEX_ALLOCATION"));

        Assert.Contains("refused", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetFileName(_root), ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Profile_and_system_location_exclusions_match_policy()
    {
        string profile = @"C:\Users\SampleUser";
        string? FakeEnv(string name) => name switch
        {
            "USERPROFILE" => profile,
            "SystemRoot" => @"C:\Windows",
            "ProgramData" => @"C:\ProgramData",
            _ => null,
        };

        string[] refused =
        [
            @"C:\Users",
            profile,
            @"C:\Users\SomeoneElse",
            $@"{profile}\AppData",
            $@"{profile}\AppData\Roaming\app",
            $@"{profile}\AppData\Local",
            @"C:\Windows\Logs",
            @"C:\ProgramData\app",
            @"C:\secrets\sub",
        ];
        string[] allowed =
        [
            $@"{profile}\Documents\project",
            $@"{profile}\AppData\Local\Temp\build",
            @"C:\",
            @"D:\work\project",
        ];

        Assert.All(refused, p => Assert.True(StorageScanPolicy.IsRefusedStartPath(p, FakeEnv, static s => s), p));
        Assert.All(allowed, p => Assert.False(StorageScanPolicy.IsRefusedStartPath(p, FakeEnv, static s => s), p));
    }

    [Fact]
    public void Drive_root_ignores_only_hidden_and_system_attributes()
    {
        uint hiddenSystemDir = StorageNativeMethods.FILE_ATTRIBUTE_DIRECTORY
            | StorageNativeMethods.FILE_ATTRIBUTE_HIDDEN
            | StorageNativeMethods.FILE_ATTRIBUTE_SYSTEM;

        Assert.False(StorageScanPolicy.IsBlockedAttributes(hiddenSystemDir, isDriveRoot: true));
        Assert.True(StorageScanPolicy.IsBlockedAttributes(hiddenSystemDir, isDriveRoot: false));
        Assert.True(StorageScanPolicy.IsBlockedAttributes(
            hiddenSystemDir | StorageNativeMethods.FILE_ATTRIBUTE_REPARSE_POINT,
            isDriveRoot: true));
    }

    private static void BuildMixedFixture(string root)
    {
        for (int i = 0; i < 12; i++)
        {
            string proj = Path.Combine(root, $"proj-{i:D2}");
            Directory.CreateDirectory(proj);
            File.WriteAllBytes(Path.Combine(proj, "readme.txt"), new byte[10 + i]);

            string cache = Path.Combine(proj, "cache");
            Directory.CreateDirectory(cache);
            File.WriteAllBytes(Path.Combine(cache, "c.bin"), new byte[100]);
            File.WriteAllBytes(Path.Combine(cache, "secret.txt"), new byte[50]); // excluded

            if (i % 3 == 0)
            {
                string venv = Path.Combine(proj, ".venv", "Lib");
                Directory.CreateDirectory(venv);
                File.WriteAllBytes(Path.Combine(venv, "mod.py"), new byte[200]);
            }

            if (i % 4 == 0)
            {
                string build = Path.Combine(proj, "build");
                Directory.CreateDirectory(build);
                File.WriteAllBytes(Path.Combine(build, "out.obj"), new byte[300]);
            }
        }

        string hiddenDir = Path.Combine(root, "hidden-dir");
        Directory.CreateDirectory(hiddenDir);
        File.WriteAllBytes(Path.Combine(hiddenDir, "x.bin"), new byte[25]);
        File.SetAttributes(hiddenDir, FileAttributes.Directory | FileAttributes.Hidden);

        string offlineFile = Path.Combine(root, "offline.bin");
        File.WriteAllBytes(offlineFile, new byte[40]);
        File.SetAttributes(offlineFile, FileAttributes.Offline);

        string outside = Path.Combine(root, "proj-00", "cache");
        string link = Path.Combine(root, "junction-link");
        Directory.CreateSymbolicLink(link, outside);
    }

    private static string[] SnapshotFixture(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
