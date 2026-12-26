using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using WinGovernor.Models;
using WinGovernor.Services;
using WinGovernor.Services.Storage;

namespace WinGovernor.Views
{
    public partial class StorageView : UserControl
    {
        internal sealed record ClassificationRow(
            string RelativeLabel,
            string Owner,
            string Role,
            string Confidence,
            string ProtectedLabel,
            string LogicalSize,
            long LogicalBytes);

        public event Action<string>? OnStatusNotification;

        private readonly StorageInventoryEngine _engine = new();
        private readonly ObservableCollection<ClassificationRow> _rows = new();
        private CancellationTokenSource? _activeScanCts;
        public bool IsScanning => _activeScanCts != null;
        private bool _isScanning;

        public StorageView()
        {
            InitializeComponent();
            GridClassifications.ItemsSource = _rows;
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024) return $"{bytes} B";
            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes / 1024.0;
            int index = 0;
            while (value >= 1024.0 && index < units.Length - 1)
            {
                value /= 1024.0;
                index++;
            }
            return $"{value:F1} {units[index]}";
        }

        internal static string FormatElapsed(TimeSpan elapsed) =>
            elapsed.TotalSeconds >= 1.0
                ? $"{elapsed.TotalSeconds:F1} s"
                : $"{elapsed.TotalMilliseconds:F0} ms";

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select folder for read-only storage preview",
                Multiselect = false,
            };
            if (dialog.ShowDialog() == true)
            {
                TxtFolderPath.Text = dialog.FolderName;
            }
        }

        private async void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            string path = TxtFolderPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                TxtProgress.Text = "Please choose a folder before scanning.";
                return;
            }

            await RunPreviewScanAsync(path);
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            CancelActiveScan();
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _isScanning)
            {
                CancelActiveScan();
                e.Handled = true;
            }
        }

        private void CancelActiveScan()
        {
            if (_activeScanCts == null || _activeScanCts.IsCancellationRequested) return;
            _activeScanCts.Cancel();
            TxtProgress.Text = "Cancelling scan and stopping workers...";
        }

        internal async Task RunPreviewScanAsync(
            string folderPath,
            StorageScanOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            if (_isScanning) return;

            options ??= AppPreferences.BuildScanOptions();
            _isScanning = true;
            _activeScanCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            TxtFolderPath.Text = folderPath;
            BtnScan.IsEnabled = false;
            BtnBrowse.IsEnabled = false;
            BtnCancel.IsEnabled = true;
            ScanProgressBar.IsIndeterminate = true;
            ScanProgressBar.Value = 0;
            TxtProgress.Text = $"Scanning with up to {options.MaxWorkers} workers...";
            BorderUncertainty.Visibility = Visibility.Collapsed;
            _rows.Clear();
            GridClassifications.Visibility = Visibility.Collapsed;
            TxtEmptyClassifications.Visibility = Visibility.Visible;
            TxtEmptyClassifications.Text = "Scanning...";

            var progress = new Progress<StorageScanProgress>(p =>
            {
                ScanProgressBar.IsIndeterminate = false;
                double pct = p.TotalWorkers > 0 ? (p.CompletedWorkers * 100.0) / p.TotalWorkers : 100.0;
                ScanProgressBar.Value = pct;
                TxtProgress.Text = $"Scanning with {p.TotalWorkers} workers... {p.CompletedWorkers} / {p.TotalWorkers} complete";
            });

            try
            {
                StorageInventorySummary summary = await _engine.ScanAsync(folderPath, options, progress, _activeScanCts.Token);
                IReadOnlyList<StorageClassificationItem> classified = await Task.Run(
                    () => StorageClassifier.ClassifyTopLevelGroups(folderPath, _activeScanCts.Token),
                    _activeScanCts.Token);

                ApplyResults(summary, classified, cancelled: false);
                ScanProgressBar.IsIndeterminate = false;
                ScanProgressBar.Value = 100;
                TxtProgress.Text = summary.TimedOut
                    ? "Scan timed out — partial metadata shown."
                    : $"Scan complete ({summary.WorkersUsed} worker{(summary.WorkersUsed == 1 ? string.Empty : "s")}, {FormatElapsed(summary.Elapsed)}).";
                OnStatusNotification?.Invoke($"Storage preview ready: {FormatBytes(summary.TotalBytes)} across {summary.Files} files.");
            }
            catch (OperationCanceledException)
            {
                ScanProgressBar.IsIndeterminate = false;
                ScanProgressBar.Value = 0;
                TxtProgress.Text = "Cancelled — all worker processes stopped.";
                TxtUncertainty.Text = "Scan was cancelled before completion. No files were modified.";
                BorderUncertainty.Visibility = Visibility.Visible;
                TxtEmptyClassifications.Text = "Scan cancelled.";
                OnStatusNotification?.Invoke("Storage scan cancelled.");
            }
            catch (StorageScanRefusedException ex)
            {
                ScanProgressBar.IsIndeterminate = false;
                ScanProgressBar.Value = 0;
                TxtProgress.Text = ex.Message;
                TxtUncertainty.Text = "Starting folder was refused by safety exclusions (#154).";
                BorderUncertainty.Visibility = Visibility.Visible;
                TxtEmptyClassifications.Text = "No scan results.";
                OnStatusNotification?.Invoke($"▲ Storage scan refused: {ex.Message}");
            }
            catch (Exception ex)
            {
                ScanProgressBar.IsIndeterminate = false;
                ScanProgressBar.Value = 0;
                TxtProgress.Text = $"Scan failed ({ex.GetType().Name}).";
                TxtUncertainty.Text = "Scan could not complete. No files were modified.";
                BorderUncertainty.Visibility = Visibility.Visible;
                TxtEmptyClassifications.Text = "Scan failed.";
                OnStatusNotification?.Invoke($"▲ Storage scan failed: {ex.GetType().Name}");
            }
            finally
            {
                _activeScanCts.Dispose();
                _activeScanCts = null;
                BtnScan.IsEnabled = true;
                BtnBrowse.IsEnabled = true;
                BtnCancel.IsEnabled = false;
                _isScanning = false;
            }
        }

        private void ApplyResults(
            StorageInventorySummary summary,
            IReadOnlyList<StorageClassificationItem> classified,
            bool cancelled)
        {
            TxtTotalSize.Text = FormatBytes(summary.TotalBytes);
            TxtCacheSize.Text = FormatBytes(summary.CacheBytes);
            TxtBuildSize.Text = FormatBytes(summary.BuildBytes);
            TxtEnvSize.Text = FormatBytes(summary.EnvBytes);

            TxtDirsCount.Text = summary.Directories.ToString("N0");
            TxtFilesCount.Text = summary.Files.ToString("N0");
            TxtExcludedCount.Text = summary.Excluded.ToString("N0");
            TxtErrorsCount.Text = summary.Errors.ToString("N0");
            TxtWorkersUsed.Text = summary.WorkersUsed.ToString();
            TxtElapsed.Text = FormatElapsed(summary.Elapsed);

            _rows.Clear();
            foreach (StorageClassificationItem item in classified.OrderByDescending(static i => i.LogicalBytes))
            {
                _rows.Add(new ClassificationRow(
                    RelativeLabel: item.RelativeLabel,
                    Owner: item.Classification.Owner,
                    Role: item.Classification.Role.ToString(),
                    Confidence: item.Classification.Confidence.ToString(),
                    ProtectedLabel: item.Classification.ProtectedSource ? "Yes" : "No",
                    LogicalSize: FormatBytes(item.LogicalBytes),
                    LogicalBytes: item.LogicalBytes));
            }

            bool hasRows = _rows.Count > 0;
            GridClassifications.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
            TxtEmptyClassifications.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
            if (!hasRows) TxtEmptyClassifications.Text = "No top-level groups found.";

            var notes = new List<string>();
            if (cancelled) notes.Add("Scan cancelled before completion.");
            if (summary.TimedOut) notes.Add("One or more workers timed out; totals may be incomplete.");
            if (summary.Excluded > 0) notes.Add($"{summary.Excluded:N0} entries excluded by safety policy (links, hidden/system, offline, or sensitive names).");
            if (summary.Errors > 0) notes.Add($"{summary.Errors:N0} entries could not be read.");
            int unknownCount = classified.Count(static i => i.Classification.Confidence == StorageConfidence.Unknown);
            if (unknownCount > 0) notes.Add($"{unknownCount} group{(unknownCount == 1 ? string.Empty : "s")} classified as Unknown due to missing owner/layout evidence.");
            notes.Add("Logical lengths do not account for NTFS compression, sparse files, or hard links.");

            TxtUncertainty.Text = string.Join(" ", notes);
            BorderUncertainty.Visibility = Visibility.Visible;
        }
    }
}
