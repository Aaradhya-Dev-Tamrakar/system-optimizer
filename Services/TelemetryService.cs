using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    /// <summary>
    /// Opt-in health and usage reporting. Nothing is recorded, queued or sent until the user has chosen.
    /// App names are a second, separate choice. See PRIVACY.md for what each event contains.
    /// </summary>
    public sealed class TelemetryService
    {
        /// <summary>Raise when what is collected changes, so existing users are asked again.</summary>
        public const int ConsentVersion = 1;

        /// <summary>The Apps Script web app URL (see telemetry/SETUP.md). While blank, nothing is sent.</summary>
        public const string Endpoint = "https://script.google.com/macros/s/AKfycbwiDoySyguh0IJ9elnRgnbwSRF-pD7NLP_g68j5l3KTIEbGp-FI8NUcXgVYTwC8qKc0/exec";

        private const int MaxQueued = 200, BatchSize = 100;

        public static TelemetryService Current { get; } = new(Registry.CurrentUser, @"Software\WinGovernor", DefaultFolder(), Endpoint);

        private readonly RegistryKey _root;
        private readonly string _key;
        private readonly string _queuePath, _usagePath;
        private readonly string _endpoint;
        private readonly object _lock = new();
        private Timer? _timer;

        public TelemetryService(RegistryKey root, string settingsPath, string folder, string endpoint)
        {
            _root = root;
            _key = settingsPath;
            _endpoint = endpoint;
            Directory.CreateDirectory(folder);
            _queuePath = Path.Combine(folder, "telemetry-queue.jsonl");
            _usagePath = Path.Combine(folder, "telemetry-usage.json");
        }

        private static string DefaultFolder() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinGovernor");

        // ---- choices ----

        /// <summary>True once the user has answered the current consent screen.</summary>
        public bool HasAnswered => GetInt("TelemetryConsentVersion") >= ConsentVersion;
        public bool Enabled => HasAnswered && GetInt("TelemetryEnabled") == 1;
        public bool ShareAppNames => Enabled && GetInt("TelemetryAppNames") == 1;
        /// <summary>Insiders are offered nightly builds. Needs sharing, so turning sharing off returns to Stable.</summary>
        public bool Insider => Enabled && GetInt("InsiderChannel") == 1;
        public string? InstallId => GetString("TelemetryInstallId");

        /// <summary>Records the user's choice. Turning telemetry off deletes the queue, the counts and the install ID.</summary>
        public void SetConsent(bool enabled, bool appNames)
        {
            lock (_lock)
            {
                SetInt("TelemetryConsentVersion", ConsentVersion);
                SetInt("TelemetryEnabled", enabled ? 1 : 0);
                SetInt("TelemetryAppNames", enabled && appNames ? 1 : 0);

                if (!enabled)
                {
                    SetInt("InsiderChannel", 0); // turning sharing on again must not rejoin by itself
                    using var key = _root.OpenSubKey(_key, writable: true);
                    key?.DeleteValue("TelemetryInstallId", throwOnMissingValue: false);
                    key?.DeleteValue("TelemetryDeviceVersion", throwOnMissingValue: false);
                    TryDelete(_queuePath);
                    TryDelete(_usagePath);
                    return;
                }
                if (InstallId == null) SetString("TelemetryInstallId", Guid.NewGuid().ToString("N"));
            }
            SendDeviceProfileIfNew();
        }

        /// <summary>Joins or leaves the Insider channel. Joining does nothing while sharing is off.</summary>
        public void SetInsider(bool insider) => SetInt("InsiderChannel", insider && Enabled ? 1 : 0);

        // ---- recording ----

        /// <summary>Queues an event. A no-op without consent. The app name is dropped unless the user also agreed to share names.</summary>
        public void Track(string type, Dictionary<string, object?>? data = null, string? appName = null)
        {
            if (!Enabled) return;
            var evt = new Dictionary<string, object?> { ["t"] = type, ["ts"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) };
            if (data != null) foreach (var kv in data) evt[kv.Key] = kv.Value;
            if (appName != null && ShareAppNames) evt["app"] = SanitizeName(appName);
            Enqueue(evt);
        }

        /// <summary>Adds one to today's count for a feature. The totals are sent as one event when the day ends.</summary>
        public void Count(string feature)
        {
            if (!Enabled) return;
            lock (_lock)
            {
                var usage = LoadUsage();
                usage.Counts[feature] = usage.Counts.GetValueOrDefault(feature) + 1;
                File.WriteAllText(_usagePath, JsonSerializer.Serialize(usage));
            }
        }

        /// <summary>Exception type and method names only: messages can contain file paths and user names.</summary>
        public void TrackCrash(Exception ex, string source)
        {
            if (!Enabled) return;
            if (ex is AggregateException agg) ex = agg.Flatten().InnerException ?? ex; // the wrapper says nothing about the cause
            var frames = new StackTrace(ex).GetFrames()
                .Select(f => f.GetMethod()).Where(m => m != null)
                .Select(m => $"{m!.DeclaringType?.FullName}.{m.Name}").Take(8).ToList();
            Track("crash", new() { ["source"] = source, ["type"] = ex.GetType().FullName, ["frames"] = frames });
        }

        private void Enqueue(Dictionary<string, object?> evt)
        {
            lock (_lock)
            {
                try
                {
                    var lines = File.Exists(_queuePath) ? File.ReadAllLines(_queuePath).ToList() : new List<string>();
                    lines.Add(JsonSerializer.Serialize(evt));
                    if (lines.Count > MaxQueued) lines = lines.Skip(lines.Count - MaxQueued).ToList();
                    File.WriteAllLines(_queuePath, lines);
                }
                catch (Exception ex) { Debug.WriteLine($"[Telemetry] queue write failed: {ex.Message}"); }
            }
        }

        /// <summary>Everything waiting to be sent, exactly as it will be sent.</summary>
        public string PendingText()
        {
            lock (_lock)
            {
                RollUsage(force: false);
                return File.Exists(_queuePath) ? File.ReadAllText(_queuePath) : "";
            }
        }

        // ---- device profile ----

        private void SendDeviceProfileIfNew()
        {
            string version = AppVersion();
            if (!Enabled || GetString("TelemetryDeviceVersion") == version) return;
            Track("device", DeviceProfile.Collect());
            SetString("TelemetryDeviceVersion", version);
        }

        // ---- sending ----

        /// <summary>Sends once about 2 minutes after launch, then every 6 hours.</summary>
        public void Start()
        {
            if (_endpoint.Length == 0 || _timer != null) return;
            _timer = new Timer(async _ =>
            {
                try { await FlushAsync(); }
                catch (Exception ex) { Debug.WriteLine($"[Telemetry] {ex.Message}"); }
            }, null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(6));
        }

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>Posts waiting events. They leave the queue only if the receiver replies "ok"; otherwise they stay for next time.</summary>
        public async Task<bool> FlushAsync(Func<string, Task<string>>? post = null)
        {
            if (!Enabled || _endpoint.Length == 0) return false;
            SendDeviceProfileIfNew();

            string[] batch;
            lock (_lock)
            {
                RollUsage(force: false);
                batch = File.Exists(_queuePath) ? File.ReadAllLines(_queuePath).Take(BatchSize).ToArray() : [];
            }
            if (batch.Length == 0) return true;

            string payload = JsonSerializer.Serialize(new
            {
                v = 1,
                id = InstallId,
                ver = AppVersion(),
                batch = Guid.NewGuid().ToString("N"),
                events = batch.Select(l => JsonDocument.Parse(l).RootElement)
            });

            string reply;
            try
            {
                reply = post != null ? await post(payload) : await Post(payload);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Telemetry] send failed: {ex.Message}");
                return false;
            }
            if (reply.Trim() != "ok") return false;

            lock (_lock)
            {
                // Drop what was sent. Anything queued meanwhile is after it, and a clear (opt-out) leaves nothing to drop.
                if (File.Exists(_queuePath)) File.WriteAllLines(_queuePath, File.ReadAllLines(_queuePath).Skip(batch.Length));
            }
            return true;
        }

        private async Task<string> Post(string payload)
        {
            using var content = new StringContent(payload, Encoding.UTF8, "text/plain");
            using var resp = await Http.PostAsync(_endpoint, content); // Apps Script answers with a redirect that HttpClient follows
            return await resp.Content.ReadAsStringAsync();
        }

        // ---- feedback ----

        /// <summary>Sends one message the user wrote. Pressing Send is the consent, so this works with telemetry off; the install ID goes along only when it is on.</summary>
        public async Task<FeedbackResult> SendFeedbackAsync(string kind, string message, int? rating, string? contact, bool includePc, Func<string, Task<string>>? post = null)
        {
            if (_endpoint.Length == 0) return FeedbackResult.Failed;
            try
            {
                // No "batch" field: a receiver older than this form then answers "rejected", not an "ok" for something it never stored.
                string payload = JsonSerializer.Serialize(new
                {
                    v = 1,
                    ver = AppVersion(),
                    feedback = new
                    {
                        kind,
                        message = message.Trim(),
                        rating,
                        contact = string.IsNullOrWhiteSpace(contact) ? null : contact.Trim(),
                        id = Enabled ? InstallId : null,
                        device = includePc ? DeviceProfile.Collect() : null
                    }
                });
                string reply = post != null ? await post(payload) : await Post(payload);
                return reply.Trim() switch { "ok" => FeedbackResult.Sent, "full" => FeedbackResult.Full, _ => FeedbackResult.Failed };
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Feedback] send failed: {ex.Message}");
                return FeedbackResult.Failed;
            }
        }

        // ---- daily usage ----

        private sealed class Usage
        {
            public string Date { get; set; } = "";
            public Dictionary<string, int> Counts { get; set; } = new();
        }

        private Usage LoadUsage()
        {
            try
            {
                var usage = File.Exists(_usagePath) ? JsonSerializer.Deserialize<Usage>(File.ReadAllText(_usagePath)) : null;
                if (usage != null && usage.Date == Today()) return usage;
                if (usage != null) EnqueueUsage(usage);
            }
            catch { }
            return new Usage { Date = Today() };
        }

        /// <summary>Turns a finished day's counts into one event.</summary>
        private void RollUsage(bool force)
        {
            if (!File.Exists(_usagePath)) return;
            try
            {
                var usage = JsonSerializer.Deserialize<Usage>(File.ReadAllText(_usagePath));
                if (usage == null || (!force && usage.Date == Today())) return;
                EnqueueUsage(usage);
                File.Delete(_usagePath);
            }
            catch { }
        }

        private void EnqueueUsage(Usage usage)
        {
            if (usage.Counts.Count == 0) return;
            Enqueue(new() { ["t"] = "usage", ["ts"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), ["day"] = usage.Date, ["counts"] = usage.Counts });
        }

        private static string Today() => DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // ---- helpers ----

        /// <summary>A process name only: no path, bounded length, plain characters.</summary>
        public static string SanitizeName(string name)
        {
            name = Path.GetFileName(name.Trim());
            name = Regex.Replace(name, @"[^\w .+()\-]", "");
            return name.Length > 60 ? name[..60] : name;
        }

        public static string AppVersion() => UpdateService.Display(UpdateService.CurrentVersion);

        private int GetInt(string name)
        {
            using var key = _root.OpenSubKey(_key);
            return key?.GetValue(name) is int i ? i : 0;
        }

        private string? GetString(string name)
        {
            using var key = _root.OpenSubKey(_key);
            return key?.GetValue(name) as string;
        }

        private void SetInt(string name, int value)
        {
            using var key = _root.CreateSubKey(_key);
            key.SetValue(name, value, RegistryValueKind.DWord);
        }

        private void SetString(string name, string value)
        {
            using var key = _root.CreateSubKey(_key);
            key.SetValue(name, value, RegistryValueKind.String);
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch { }
        }
    }

    /// <summary>Full means the receiver has reached its daily limit and did not store the message.</summary>
    public enum FeedbackResult { Sent, Full, Failed }

    /// <summary>Hardware facts from the registry, with no PC name, user name or serial number.</summary>
    public static class DeviceProfile
    {
        public static Dictionary<string, object?> Collect()
        {
            return new()
            {
                ["cpu"] = Read(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.Trim(),
                ["threads"] = Environment.ProcessorCount,
                ["ramGB"] = Math.Round(new RamOptimizerService().GetMemoryMetrics().TotalPhysicalGB),
                ["gpu"] = FirstDriverDesc(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", null),
                ["wifi"] = FirstDriverDesc(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}", "MIMOPowerSaveMode"),
                ["maker"] = Read(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer"),
                ["model"] = Read(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName"),
                ["windows"] = $"{Environment.OSVersion.Version.Major}.{Environment.OSVersion.Version.Build}.{Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR", asInt: true)}",
                ["edition"] = Read(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID"),
                ["language"] = CultureInfo.CurrentUICulture.Name,
                ["appVersion"] = TelemetryService.AppVersion()
            };
        }

        private static string? Read(string path, string name, bool asInt = false)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                return key?.GetValue(name)?.ToString();
            }
            catch { return null; }
        }

        /// <summary>The first adapter in a device class, optionally only one that has a given setting (to find the Wi-Fi card).</summary>
        private static string? FirstDriverDesc(string classKey, string? requiredValue)
        {
            try
            {
                using var cls = Registry.LocalMachine.OpenSubKey(classKey);
                foreach (var name in cls?.GetSubKeyNames() ?? [])
                {
                    if (!int.TryParse(name, out _)) continue;
                    using var sub = cls!.OpenSubKey(name);
                    if (requiredValue != null && sub?.GetValue(requiredValue) == null) continue;
                    if (sub?.GetValue("DriverDesc") is string desc) return desc;
                }
            }
            catch { }
            return null;
        }
    }
}
