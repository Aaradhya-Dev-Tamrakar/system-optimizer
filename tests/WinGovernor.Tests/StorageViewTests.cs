using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using WinGovernor.Models;
using WinGovernor.Native;
using WinGovernor.Services;
using WinGovernor.Views;

namespace WinGovernor.Tests;

public sealed class StorageViewTests : IDisposable
{
    private static readonly object AppLock = new();
    private static bool _appInitialized;
    private readonly string _root;

    public StorageViewTests()
    {
        string raw = Path.Combine(Path.GetTempPath(), $"fx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(raw);
        _root = StorageNativeMethods.ExpandLongPath(Path.GetFullPath(raw));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void FormatBytes_formats_expected_units()
    {
        Assert.Equal("0 B", StorageView.FormatBytes(0));
        Assert.Equal("512 B", StorageView.FormatBytes(512));
        Assert.Equal("1.0 KB", StorageView.FormatBytes(1024));
        Assert.Equal("1.5 MB", StorageView.FormatBytes(1536 * 1024));
        Assert.Equal("2.0 GB", StorageView.FormatBytes(2L * 1024 * 1024 * 1024));
    }

    [Fact]
    public void Controls_support_keyboard_navigation_accessibility_and_have_no_destructive_buttons()
    {
        RunOnStaThread(() =>
        {
            var view = new StorageView();

            var folderBox = Assert.IsType<TextBox>(view.FindName("TxtFolderPath"));
            var btnBrowse = Assert.IsType<Button>(view.FindName("BtnBrowse"));
            var btnScan = Assert.IsType<Button>(view.FindName("BtnScan"));
            var btnCancel = Assert.IsType<Button>(view.FindName("BtnCancel"));

            // Tab order and focusability.
            Assert.Equal(0, folderBox.TabIndex);
            Assert.Equal(1, btnBrowse.TabIndex);
            Assert.Equal(2, btnScan.TabIndex);
            Assert.Equal(3, btnCancel.TabIndex);
            Assert.True(folderBox.Focusable);
            Assert.True(btnBrowse.Focusable);
            Assert.True(btnScan.Focusable);
            Assert.True(btnCancel.Focusable);

            // Screen-reader / UIA labels.
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(folderBox)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btnBrowse)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btnScan)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(btnCancel)));

            // Strictly read-only: no destructive button labels anywhere in the logical tree.
            string[] forbidden = ["delete", "remove", "clean", "purge", "quarantine", "erase"];
            foreach (Button button in EnumerateLogicalChildren<Button>(view))
            {
                string label = button.Content?.ToString() ?? string.Empty;
                foreach (string word in forbidden)
                    Assert.DoesNotContain(word, label, StringComparison.OrdinalIgnoreCase);
            }

            return Task.CompletedTask;
        });
    }

    [Fact]
    public void Preview_scan_populates_size_exclusions_and_uncertainty_without_modifying_files()
    {
        string proj = Path.Combine(_root, "sample-proj");
        string cache = Path.Combine(proj, "cache");
        Directory.CreateDirectory(cache);
        File.WriteAllBytes(Path.Combine(cache, "data.bin"), new byte[2048]);
        File.WriteAllBytes(Path.Combine(cache, "secret.txt"), new byte[32]); // excluded by #154 policy

        string[] before = SnapshotFixture(_root);

        RunOnStaThread(async () =>
        {
            var view = new StorageView();
            await view.RunPreviewScanAsync(_root, new StorageScanOptions { MaxWorkers = 1 });

            var totalText = Assert.IsType<TextBlock>(view.FindName("TxtTotalSize")).Text;
            var excludedText = Assert.IsType<TextBlock>(view.FindName("TxtExcludedCount")).Text;
            var uncertaintyBorder = Assert.IsType<Border>(view.FindName("BorderUncertainty"));
            var uncertaintyText = Assert.IsType<TextBlock>(view.FindName("TxtUncertainty")).Text;
            var grid = Assert.IsType<DataGrid>(view.FindName("GridClassifications"));

            Assert.Equal("2.0 KB", totalText);
            Assert.Equal("1", excludedText);
            Assert.Equal(Visibility.Visible, uncertaintyBorder.Visibility);
            Assert.Contains("excluded", uncertaintyText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Unknown", uncertaintyText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(Visibility.Visible, grid.Visibility);
            Assert.Single(grid.Items);
        });

        Assert.Equal(before, SnapshotFixture(_root));
    }

    [Fact]
    public void Preview_scan_uses_configured_worker_count_from_preferences()
    {
        string testKey = $@"Software\WinGovernor.Tests.{Guid.NewGuid():N}";
        string proj = Path.Combine(_root, "prefs-proj");
        string subA = Path.Combine(proj, "a");
        string subB = Path.Combine(proj, "b");
        Directory.CreateDirectory(subA);
        Directory.CreateDirectory(subB);
        File.WriteAllBytes(Path.Combine(subA, "a.bin"), new byte[128]);
        File.WriteAllBytes(Path.Combine(subB, "b.bin"), new byte[128]);

        try
        {
            AppPreferences.SetStorageMaxWorkers(Registry.CurrentUser, testKey, 1);
            AppPreferences.SetStorageWorkerTimeoutSeconds(Registry.CurrentUser, testKey, 60);
            StorageScanOptions options = AppPreferences.BuildScanOptions(Registry.CurrentUser, testKey);

            RunOnStaThread(async () =>
            {
                var view = new StorageView();
                await view.RunPreviewScanAsync(proj, options);

                var workersText = Assert.IsType<TextBlock>(view.FindName("TxtWorkersUsed")).Text;
                Assert.Equal("1", workersText);
            });
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
        }
    }

    private static void RunOnStaThread(Func<Task> action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                EnsureWpfApp();
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Task task = action();
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    internal static void EnsureWpfApp()
    {
        lock (AppLock)
        {
            if (_appInitialized && Application.Current != null) return;
            if (Application.Current == null)
            {
                var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.InitializeComponent();
            }
            _appInitialized = true;
        }
    }

    private static IEnumerable<T> EnumerateLogicalChildren<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T typed) yield return typed;
            if (child is DependencyObject dep)
            {
                foreach (T nested in EnumerateLogicalChildren<T>(dep))
                    yield return nested;
            }
        }
    }

    private static string[] SnapshotFixture(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .Select(static p => File.Exists(p) ? $"{p}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}" : p)
            .ToArray();
}
