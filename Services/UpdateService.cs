using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace WinGovernor.Services
{
    public record UpdateInfo(Version Version, string ExeUrl, string ShaUrl);

    /// <summary>Checks GitHub Releases for a newer WinGovernor.exe and swaps it in place of the running exe.</summary>
    public static class UpdateService
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/Aaradhya-Dev-Tamrakar/system-optimizer/releases/latest";
        private const string ExeAsset = "WinGovernor.exe";
        private const string ShaAsset = "WinGovernor.exe.sha256";

        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WinGovernor-Updater"); // GitHub API rejects requests without one
            return http;
        }

        public static Version CurrentVersion =>
            Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

        /// <summary>Returns the latest release if it is newer than this build and ships both the exe and its checksum; otherwise null.</summary>
        public static async Task<UpdateInfo?> CheckAsync()
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(LatestReleaseApi));
            var root = doc.RootElement;

            var latest = ParseTag(root.GetProperty("tag_name").GetString());
            if (latest == null || latest <= CurrentVersion) return null;

            string? exeUrl = null, shaUrl = null;
            foreach (var asset in root.GetProperty("assets").EnumerateArray())
            {
                string? name = asset.GetProperty("name").GetString();
                string? url = asset.GetProperty("browser_download_url").GetString();
                if (string.Equals(name, ExeAsset, StringComparison.OrdinalIgnoreCase)) exeUrl = url;
                else if (string.Equals(name, ShaAsset, StringComparison.OrdinalIgnoreCase)) shaUrl = url;
            }

            // A release without a checksum is never installed.
            return exeUrl != null && shaUrl != null ? new UpdateInfo(latest, exeUrl, shaUrl) : null;
        }

        /// <summary>"v2.1.0" or "2.1" -> Version(2,1,0); anything else -> null.</summary>
        public static Version? ParseTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag) || !Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }

        /// <summary>Downloads and verifies the update, swaps it with the running exe and starts it. The caller must then shut down.</summary>
        public static async Task InstallAsync(UpdateInfo update)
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
                await using (var src = await Http.GetStreamAsync(update.ExeUrl))
                await using (var dst = File.Create(staged))
                {
                    await src.CopyToAsync(dst);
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

            Process.Start(new ProcessStartInfo { FileName = current, UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(current)! });
        }
    }
}
