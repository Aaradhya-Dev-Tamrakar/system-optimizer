using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Win32;

namespace WinGovernor.Services
{
    public record UpdateInfo(Version Version, string ExeUrl, string ShaUrl);

    /// <summary>Thrown when the executable swap succeeded on disk, but relaunching the new process failed.</summary>
    internal sealed class UpdateRelaunchException : Exception
    {
        public UpdateRelaunchException(string message, Exception innerException) : base(message, innerException) { }
    }

    /// <summary>Checks GitHub Releases for a newer WinGovernor.exe and swaps it in place of the running exe.</summary>
    public static class UpdateService
    {
        // github.com redirects (not the rate-limited api.github.com): /releases/latest -> /releases/tag/vX.Y.Z
        private const string RepoUrl = "https://github.com/Aaradhya-Dev-Tamrakar/WinGovernor";

        internal static (string ExeAsset, string ShaAsset)? AssetsFor(Architecture architecture) => architecture switch
        {
            Architecture.X64 => ("WinGovernor.exe", "WinGovernor.exe.sha256"),
            Architecture.X86 => ("WinGovernor-x86.exe", "WinGovernor-x86.exe.sha256"),
            _ => null
        };

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WinGovernor-Updater");
            return http;
        }

        public static Version CurrentVersion =>
            Assembly.GetExecutingAssembly().GetName().Version is { } v ? FourParts(v) : new Version(0, 0, 0, 0);

        /// <summary>Returns the newest release for the channel if it is newer than this build and ships its executable and checksum; otherwise null.</summary>
        public static Task<UpdateInfo?> CheckAsync(bool insider) =>
            CheckAsync(Http, CurrentVersion, insider, RuntimeInformation.ProcessArchitecture);

        internal static Task<UpdateInfo?> CheckAsync(HttpClient http, Version current, bool insider) =>
            CheckAsync(http, current, insider, RuntimeInformation.ProcessArchitecture);

        internal static async Task<UpdateInfo?> CheckAsync(HttpClient http, Version current, bool insider, Architecture architecture)
        {
            if (AssetsFor(architecture) is not { } assets) return null;

            using var page = await http.GetAsync($"{RepoUrl}/releases/latest", HttpCompletionOption.ResponseHeadersRead);
            page.EnsureSuccessStatusCode();
            var tags = new List<string?> { page.RequestMessage?.RequestUri?.Segments[^1] };

            // /releases/latest never points at a pre-release; the feed lists the ten newest releases of both kinds.
            if (insider)
            {
                XNamespace atom = "http://www.w3.org/2005/Atom";
                var feed = XDocument.Parse(await http.GetStringAsync($"{RepoUrl}/releases.atom"));
                tags.AddRange(feed.Descendants(atom + "entry").Select(e => e.Element(atom + "id")?.Value.Split('/')[^1]));
            }

            foreach (var (tag, version) in tags.Select(t => (t, Version: ParseTag(t))).Where(r => r.Version > current).OrderByDescending(r => r.Version))
            {
                string download = $"{RepoUrl}/releases/download/{tag}";
                string exeUrl = $"{download}/{assets.ExeAsset}";
                string shaUrl = $"{download}/{assets.ShaAsset}";

                // A release without both the architecture binary and its checksum is never installed.
                using var sha = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, shaUrl));
                if (!sha.IsSuccessStatusCode) continue;
                using var exe = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, exeUrl));
                if (exe.IsSuccessStatusCode) return new UpdateInfo(version!, exeUrl, shaUrl);
            }
            return null;
        }

        /// <summary>"v2.1.0" or "2.1" -> 2.1.0.0, "v2.1.0.57" -> 2.1.0.57; anything else -> null.</summary>
        public static Version? ParseTag(string? tag) =>
            !string.IsNullOrWhiteSpace(tag) && Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var v) ? FourParts(v) : null;

        // Version treats a missing part as lower than 0, so 2.1.0 and 2.1.0.0 would not be equal.
        private static Version FourParts(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

        /// <summary>Stable reads "2.1.0"; a nightly keeps its fourth number, "2.1.0.57".</summary>
        public static string Display(Version v) => v.ToString(v.Revision > 0 ? 4 : 3);

        internal const string DefaultKeyPath = @"Software\WinGovernor";
        internal const string AutoUpdateAttemptVersionValueName = "AutoUpdateAttemptVersion";
        internal const string AutoUpdateAttemptCountValueName = "AutoUpdateAttemptCount";
        internal const string PendingUpdatedNoticeValueName = "PendingUpdatedNotice";
        internal const int MaxAutoUpdateAttempts = 2;

        /// <summary>True the first time a version should be announced. A nightly never interrupts someone who has the window closed.</summary>
        public static bool ShouldAnnounce(Version version, bool windowOpen) =>
            ShouldAnnounce(Registry.CurrentUser, DefaultKeyPath, version, windowOpen);

        internal static bool ShouldAnnounce(RegistryKey root, string keyPath, Version version, bool windowOpen)
        {
            const string valueName = "AnnouncedUpdate";
            if (version.Revision > 0 && !windowOpen) return false;

            using var key = root.CreateSubKey(keyPath);
            if (key.GetValue(valueName) as string == Display(version)) return false;
            key.SetValue(valueName, Display(version), RegistryValueKind.String);
            return true;
        }

        /// <summary>True only when silent background auto-update is safe to run right now.</summary>
        internal static bool CanAutoUpdate(
            bool autoUpdateEnabled,
            bool insider,
            bool isPortableSession,
            bool isManagedExecutable,
            bool isProtectedExecutable,
            bool isDevBuild,
            bool windowOpen,
            bool turboBoostActive,
            bool storageScanRunning,
            Version targetVersion,
            int failedAttemptsForVersion) =>
            autoUpdateEnabled
            && !insider
            && targetVersion.Revision == 0
            && !isPortableSession
            && isManagedExecutable
            && isProtectedExecutable
            && !isDevBuild
            && !windowOpen
            && !turboBoostActive
            && !storageScanRunning
            && failedAttemptsForVersion < MaxAutoUpdateAttempts;

        /// <summary>True when an eligible Stable auto-update is blocked only by transient user activity.</summary>
        internal static bool IsTransientlyDeferred(
            bool autoUpdateEnabled,
            bool insider,
            bool isPortableSession,
            bool isManagedExecutable,
            bool isProtectedExecutable,
            bool isDevBuild,
            bool windowOpen,
            bool turboBoostActive,
            bool storageScanRunning,
            Version targetVersion,
            int failedAttemptsForVersion) =>
            autoUpdateEnabled
            && !insider
            && targetVersion.Revision == 0
            && !isPortableSession
            && isManagedExecutable
            && isProtectedExecutable
            && !isDevBuild
            && (windowOpen || turboBoostActive || storageScanRunning)
            && failedAttemptsForVersion < MaxAutoUpdateAttempts;

        internal static bool ShouldDiscardCheckResult(bool checkedInsider, bool currentInsider) =>
            checkedInsider != currentInsider;

        internal static int GetAutoUpdateFailures(RegistryKey root, string keyPath, Version version)
        {
            try
            {
                using var key = root.OpenSubKey(keyPath);
                if (key == null) return 0;
                if (key.GetValue(AutoUpdateAttemptVersionValueName) as string != Display(version)) return 0;
                return key.GetValue(AutoUpdateAttemptCountValueName) is int count && count > 0 ? count : 0;
            }
            catch
            {
                return 0;
            }
        }

        internal static int RecordAutoUpdateFailure(RegistryKey root, string keyPath, Version version)
        {
            string target = Display(version);
            int next = GetAutoUpdateFailures(root, keyPath, version) + 1;
            using var key = root.CreateSubKey(keyPath);
            key.SetValue(AutoUpdateAttemptVersionValueName, target, RegistryValueKind.String);
            key.SetValue(AutoUpdateAttemptCountValueName, next, RegistryValueKind.DWord);
            return next;
        }

        internal static void ClearAutoUpdateFailures(RegistryKey root, string keyPath)
        {
            try
            {
                using var key = root.OpenSubKey(keyPath, writable: true);
                if (key == null) return;
                key.DeleteValue(AutoUpdateAttemptVersionValueName, throwOnMissingValue: false);
                key.DeleteValue(AutoUpdateAttemptCountValueName, throwOnMissingValue: false);
            }
            catch
            {
            }
        }

        internal static void SetPendingUpdatedNotice(RegistryKey root, string keyPath, Version version)
        {
            using var key = root.CreateSubKey(keyPath);
            key.SetValue(PendingUpdatedNoticeValueName, Display(version), RegistryValueKind.String);
        }

        internal static string? ConsumePendingUpdatedNotice(RegistryKey root, string keyPath)
        {
            try
            {
                using var key = root.OpenSubKey(keyPath, writable: true);
                if (key?.GetValue(PendingUpdatedNoticeValueName) is not string version || string.IsNullOrWhiteSpace(version))
                    return null;
                key.DeleteValue(PendingUpdatedNoticeValueName, throwOnMissingValue: false);
                return version;
            }
            catch
            {
                return null;
            }
        }

        internal static string BuildRelaunchArguments(bool silent) =>
            silent ? "--replace --autostart" : "--replace";

        /// <summary>Downloads and verifies the update, swaps it with the running exe and starts it. The caller must then shut down.</summary>
        public static async Task InstallAsync(UpdateInfo update, IProgress<int>? progress = null, bool silent = false, Func<bool>? canProceed = null)
        {
            string current = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running exe.");
            bool managedInstall = ManagedInstall.IsManagedExecutable(current);
            if (managedInstall && !ManagedInstall.IsProtectedExecutable(current))
                throw new UnauthorizedAccessException("WinGovernor's install permissions are unsafe. Reinstall from an administrator PowerShell window.");
            string staged = managedInstall ? $"{current}.{Guid.NewGuid():N}.new" : current + ".new";
            string backup = current + ".bak"; // App.StopStaleInstancesAndCleanBak deletes this on the next start

            // A dev build next to WinGovernor.dll would break if only its exe were swapped for a single-file release.
            if (File.Exists(Path.ChangeExtension(current, ".dll")))
                throw new InvalidOperationException("Updates only apply to the single-file release exe, not a dev build.");

            string expected = (await Http.GetStringAsync(update.ShaUrl)).Trim().Split((char[]?)null, 2)[0].ToLowerInvariant();

            try
            {
                await DownloadAsync(Http, update.ExeUrl, staged, progress, TimeSpan.FromSeconds(30));

                if (canProceed != null && !canProceed())
                    throw new OperationCanceledException("Update deferred because the app is no longer idle.");

                string actual;
                await using (var fs = File.OpenRead(staged))
                {
                    actual = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                }
                if (actual != expected)
                    throw new InvalidDataException("Downloaded update failed its SHA-256 check.");
                if (managedInstall)
                    ManagedInstall.ProtectStagedExecutable(staged);

                if (canProceed != null && !canProceed())
                    throw new OperationCanceledException("Update deferred because the app is no longer idle.");

                // A running exe can be renamed but not overwritten.
                File.Move(current, backup, overwrite: true);
                try
                {
                    File.Move(staged, current);
                }
                catch
                {
                    File.Move(backup, current);
                    throw;
                }
            }
            finally
            {
                try { File.Delete(staged); } catch { }
            }

            if (silent)
                SetPendingUpdatedNotice(Registry.CurrentUser, DefaultKeyPath, update.Version);

            try
            {
                // --replace: the new copy must close this one instead of handing off to it.
                // --autostart: quiet auto-updates relaunch minimized in the tray instead of opening the window.
                Process.Start(new ProcessStartInfo { FileName = current, Arguments = BuildRelaunchArguments(silent), UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(current)! });
            }
            catch (Exception ex)
            {
                // The swap already succeeded on disk; keep PendingUpdatedNotice and report a relaunch error, not a failed install.
                throw new UpdateRelaunchException("Update installed, but WinGovernor could not relaunch automatically. Restart WinGovernor to finish.", ex);
            }
        }

        private const int Connections = 8, Attempts = 5;

        /// <summary>
        /// Downloads in parallel parts, because GitHub can limit each connection to a crawl. Uses one connection if the server has no range support.
        /// A part that stalls for <paramref name="idleLimit"/> or breaks resumes where it stopped. The caller checks the SHA-256 of the result.
        /// </summary>
        public static async Task DownloadAsync(HttpClient http, string url, string path, IProgress<int>? progress, TimeSpan idleLimit)
        {
            long? total;
            bool ranges;
            using (var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url)))
            {
                head.EnsureSuccessStatusCode();
                total = head.Content.Headers.ContentLength;
                ranges = total > 0 && head.Headers.AcceptRanges.Contains("bytes");
            }

            using var file = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
            var gate = new object();
            long done = 0;
            int lastPct = -1;

            void Report(long bytes)
            {
                lock (gate)
                {
                    done += bytes;
                    int pct = total > 0 ? (int)(done * 100 / total.Value) : -1;
                    if (pct != lastPct) { lastPct = pct; progress?.Report(pct); }
                }
            }

            if (!ranges)
            {
                await FetchAsync(0, null);
                return;
            }

            long size = total!.Value, part = (size + Connections - 1) / Connections;
            using var stop = new CancellationTokenSource(); // one part giving up ends the others
            await Task.WhenAll(Enumerable.Range(0, Connections).Where(i => i * part < size).Select(async i =>
            {
                long from = i * part, to = Math.Min(from + part, size) - 1;
                for (int attempt = 1; from <= to; attempt++)
                {
                    try { await FetchAsync(from, to, n => from += n, stop.Token); }
                    catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException
                                               && attempt < Attempts && !stop.IsCancellationRequested) { }
                    catch { stop.Cancel(); throw; }
                }
            }));

            async Task FetchAsync(long from, long? to, Action<int>? advanced = null, CancellationToken token = default)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(idleLimit);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (to != null) request.Headers.Range = new RangeHeaderValue(from, to);
                using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
                resp.EnsureSuccessStatusCode();
                if (to != null && resp.StatusCode != HttpStatusCode.PartialContent) throw new HttpRequestException("The server ignored the requested range.");

                await using var src = await resp.Content.ReadAsStreamAsync(idle.Token);
                var buffer = new byte[81920];
                int read;
                while ((to == null || from <= to)
                       && (read = await src.ReadAsync(buffer.AsMemory(0, to == null ? buffer.Length : (int)Math.Min(buffer.Length, to.Value - from + 1)), idle.Token)) > 0)
                {
                    await RandomAccess.WriteAsync(file, buffer.AsMemory(0, read), from, token);
                    from += read;
                    advanced?.Invoke(read);
                    Report(read);
                    idle.CancelAfter(idleLimit);
                }
                if (from <= to) throw new IOException("The connection closed early.");
            }
        }
    }
}
