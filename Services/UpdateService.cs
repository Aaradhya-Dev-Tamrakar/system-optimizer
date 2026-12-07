using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace WinGovernor.Services
{
    public record UpdateInfo(Version Version, string ExeUrl, string ShaUrl);

    /// <summary>Checks GitHub Releases for a newer WinGovernor.exe and swaps it in place of the running exe.</summary>
    public static class UpdateService
    {
        // github.com redirects (not the rate-limited api.github.com): /releases/latest -> /releases/tag/vX.Y.Z
        private const string RepoUrl = "https://github.com/Aaradhya-Dev-Tamrakar/system-optimizer";
        private const string ExeAsset = "WinGovernor.exe";
        private const string ShaAsset = "WinGovernor.exe.sha256";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WinGovernor-Updater");
            return http;
        }

        public static Version CurrentVersion =>
            Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

        /// <summary>Returns the latest release if it is newer than this build and ships its checksum; otherwise null.</summary>
        public static async Task<UpdateInfo?> CheckAsync()
        {
            using var page = await Http.GetAsync($"{RepoUrl}/releases/latest", HttpCompletionOption.ResponseHeadersRead);
            page.EnsureSuccessStatusCode();
            string? tag = page.RequestMessage?.RequestUri?.Segments[^1];

            var latest = ParseTag(tag);
            if (latest == null || latest <= CurrentVersion) return null;

            string download = $"{RepoUrl}/releases/download/{tag}";
            string shaUrl = $"{download}/{ShaAsset}";

            // A release without a checksum is never installed.
            using var sha = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, shaUrl));
            return sha.IsSuccessStatusCode ? new UpdateInfo(latest, $"{download}/{ExeAsset}", shaUrl) : null;
        }

        /// <summary>"v2.1.0" or "2.1" -> Version(2,1,0); anything else -> null.</summary>
        public static Version? ParseTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }

        /// <summary>Downloads and verifies the update, swaps it with the running exe and starts it. The caller must then shut down.</summary>
        public static async Task InstallAsync(UpdateInfo update, IProgress<int>? progress = null)
        {
            string current = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running exe.");
            string staged = current + ".new";
            string backup = current + ".bak"; // App.StopStaleInstancesAndCleanBak deletes this on the next start

            // A dev build next to WinGovernor.dll would break if only its exe were swapped for a single-file release.
            if (File.Exists(Path.ChangeExtension(current, ".dll")))
                throw new InvalidOperationException("Updates only apply to the single-file release exe, not a dev build.");

            string expected = (await Http.GetStringAsync(update.ShaUrl)).Trim().Split((char[]?)null, 2)[0].ToLowerInvariant();

            try
            {
                using (var resp = await Http.GetAsync(update.ExeUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long? total = resp.Content.Headers.ContentLength;
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(staged);
                    var buffer = new byte[81920];
                    long done = 0;
                    int read, lastPct = -1;
                    while ((read = await src.ReadAsync(buffer)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read));
                        done += read;
                        int pct = total > 0 ? (int)(done * 100 / total.Value) : -1;
                        if (pct != lastPct) { lastPct = pct; progress?.Report(pct); }
                    }
                }

                string actual;
                await using (var fs = File.OpenRead(staged))
                {
                    actual = Convert.ToHexString(await SHA256.HashDataAsync(fs)).ToLowerInvariant();
                }
                if (actual != expected)
                    throw new InvalidDataException("Downloaded update failed its SHA-256 check.");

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

            // --replace: the new copy must close this one instead of handing off to it.
            Process.Start(new ProcessStartInfo { FileName = current, Arguments = "--replace", UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(current)! });
        }
    }
}
