using System;
using System.Text.Json.Serialization;

namespace WinGovernor.Models
{
    public class HungProcessRecord
    {
        [JsonPropertyName("timestamp")]
        public DateTime Timestamp { get; set; }

        [JsonPropertyName("processName")]
        public string ProcessName { get; set; } = string.Empty;

        [JsonPropertyName("pid")]
        public int PID { get; set; }

        [JsonPropertyName("filePath")]
        public string FilePath { get; set; } = string.Empty;

        [JsonPropertyName("description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("cpuPercent")]
        public double CpuPercent { get; set; }

        [JsonPropertyName("workingSetMB")]
        public double WorkingSetMB { get; set; }

        [JsonPropertyName("parentProcessName")]
        public string ParentProcessName { get; set; } = string.Empty;

        [JsonPropertyName("parentPID")]
        public int ParentPID { get; set; }

        [JsonPropertyName("hangDurationSeconds")]
        public double HangDurationSeconds { get; set; }

        [JsonPropertyName("recovered")]
        public bool Recovered { get; set; }

        [JsonPropertyName("recoveredAt")]
        public DateTime? RecoveredAt { get; set; }

        [JsonPropertyName("killedByUser")]
        public bool KilledByUser { get; set; }

        /// <summary>The process ended while hung, without us killing it (closed, crashed, or ended elsewhere).</summary>
        [JsonPropertyName("exited")]
        public bool Exited { get; set; }

        /// <summary>Process start time; with PID it identifies the process, since PIDs get reused.</summary>
        [JsonPropertyName("processStartTime")]
        public DateTime? ProcessStartTime { get; set; }

        /// <summary>A kill was refused or failed this episode, so auto-kill stops retrying.</summary>
        [JsonIgnore]
        public bool KillFailed { get; set; }

        // Display helpers for the UI
        [JsonIgnore]
        public string DisplayTimestamp => Timestamp.ToString("yyyy-MM-dd HH:mm:ss");

        [JsonIgnore]
        public string DisplayDuration =>
            HangDurationSeconds < 60 ? $"{HangDurationSeconds:F0}s"
            : HangDurationSeconds < 3600 ? $"{HangDurationSeconds / 60.0:F1}m"
            : $"{HangDurationSeconds / 3600.0:F1}h";

        [JsonIgnore]
        public string DisplayRam => $"{WorkingSetMB:F1} MB";

        [JsonIgnore]
        public string DisplayCpu => $"{CpuPercent:F1}%";

        [JsonIgnore]
        public string DisplayStatus =>
            KilledByUser ? "● Killed"
            : Recovered ? "● Recovered"
            : Exited ? "● Exited"
            : HangDurationSeconds > 0 ? "● Hung"
            : "○ Logged";

        [JsonIgnore]
        public System.Windows.Media.ImageSource? Icon => Native.IconHelper.GetIcon(FilePath, ProcessName);

        [JsonIgnore]
        public string DisplayParent =>
            string.IsNullOrEmpty(ParentProcessName) ? $"PID {ParentPID}" : $"{ParentProcessName} ({ParentPID})";
    }

    /// <summary>
    /// Aggregated view of a repeat-offender process for the summary table.
    /// </summary>
    public class HungProcessSummary
    {
        public string ProcessName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public int HangCount { get; set; }
        public DateTime LastHung { get; set; }
        public double AvgDurationSeconds { get; set; }
        public double TotalRamWastedMB { get; set; }
        public int RecoveryCount { get; set; }

        // Display helpers
        public System.Windows.Media.ImageSource? Icon => Native.IconHelper.GetIcon(FilePath, ProcessName);
        public string DisplayLastHung => LastHung.ToString("yyyy-MM-dd HH:mm:ss");
        public string DisplayAvgDuration =>
            AvgDurationSeconds < 60 ? $"{AvgDurationSeconds:F0}s"
            : AvgDurationSeconds < 3600 ? $"{AvgDurationSeconds / 60.0:F1}m"
            : $"{AvgDurationSeconds / 3600.0:F1}h";
        public string DisplayTotalRam => $"{TotalRamWastedMB:F0} MB";
        public string DisplayRecoveryRate =>
            HangCount > 0 ? $"{(RecoveryCount * 100.0 / HangCount):F0}%" : "N/A";
    }
}
