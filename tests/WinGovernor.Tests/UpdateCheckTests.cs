using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WinGovernor.Services;

namespace WinGovernor.Tests;

public sealed class UpdateCheckTests
{
    private static async Task<string?> Check(string current, bool insider, string stable, string[] feed,
        string? withoutChecksum = null, string? withoutExe = null, Architecture architecture = Architecture.X64)
    {
        var update = await UpdateService.CheckAsync(new HttpClient(new GitHub(stable, feed, withoutChecksum, withoutExe)),
            UpdateService.ParseTag(current)!, insider, architecture);
        if (update == null) return null;
        string version = UpdateService.Display(update.Version);
        string expectedExe = architecture == Architecture.X86 ? "WinGovernor-x86.exe" : "WinGovernor.exe";
        Assert.EndsWith($"/releases/download/v{version}/{expectedExe}", update.ExeUrl);
        Assert.Equal(update.ExeUrl + ".sha256", update.ShaUrl);
        return version;
    }

    [Theory]
    [InlineData("2.5.0", false, "2.5.0", null)]          // a newer nightly exists, but Stable ignores it
    [InlineData("2.5.0", true, "2.5.0", "2.5.0.57")]
    [InlineData("2.5.0.12", true, "2.5.0", "2.5.0.57")]
    [InlineData("2.5.0.57", true, "2.5.0", null)]
    [InlineData("2.5.0.57", true, "2.5.1", "2.5.1")]     // Stable is newer than the nightly
    [InlineData("2.5.0.57", false, "2.5.0", null)]       // left the Insider channel: no downgrade
    [InlineData("2.5.0.57", false, "2.5.1", "2.5.1")]    // and the next Stable release catches up
    public async Task Each_channel_gets_its_newest_release(string current, bool insider, string stable, string? expected) =>
        Assert.Equal(expected, await Check(current, insider, "v" + stable, ["v2.5.0.9", "v2.5.0.57", "v" + stable, "not-a-version"]));

    [Fact]
    public async Task A_release_without_a_checksum_or_executable_is_skipped()
    {
        Assert.Equal("2.5.0.9", await Check("2.5.0", insider: true, "v2.5.0", ["v2.5.0.57", "v2.5.0.9"], withoutChecksum: "v2.5.0.57"));
        Assert.Equal("2.5.0.9", await Check("2.5.0", insider: true, "v2.5.0", ["v2.5.0.57", "v2.5.0.9"], withoutExe: "v2.5.0.57"));
        Assert.Null(await Check("2.5.0", insider: false, "v2.6.0", [], withoutChecksum: "v2.6.0"));
        Assert.Null(await Check("2.5.0", insider: false, "v2.6.0", [], withoutExe: "v2.6.0"));
    }

    [Theory]
    [InlineData(Architecture.X64, "2.6.0")]
    [InlineData(Architecture.X86, "2.6.0")]
    [InlineData(Architecture.Arm64, null)]
    public async Task Each_architecture_selects_its_own_asset_or_skips_if_unsupported(Architecture architecture, string? expected) =>
        Assert.Equal(expected, await Check("2.5.0", insider: false, "v2.6.0", [], architecture: architecture));

    [Fact]
    public void Each_version_is_announced_once_and_nightlies_only_in_an_open_window()
    {
        string keyPath = $@"Software\WinGovernor.Tests\{Guid.NewGuid():N}";
        bool Announce(string tag, bool windowOpen) =>
            UpdateService.ShouldAnnounce(Registry.CurrentUser, keyPath, UpdateService.ParseTag(tag)!, windowOpen);
        try
        {
            Assert.True(Announce("v2.6.0", windowOpen: false));
            Assert.False(Announce("v2.6.0", windowOpen: false));
            Assert.False(Announce("v2.6.0", windowOpen: true));

            Assert.False(Announce("v2.6.0.4", windowOpen: false));
            Assert.True(Announce("v2.6.0.4", windowOpen: true)); // staying quiet did not use up its turn
            Assert.False(Announce("v2.6.0.4", windowOpen: true));

            Assert.True(Announce("v2.7.0", windowOpen: false));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }

    [Theory]
    [InlineData("v2.5.0", "2.5.0")]
    [InlineData("2.5", "2.5.0")]
    [InlineData("v2.5.0.57", "2.5.0.57")]
    public void Versions_keep_a_fourth_number_only_when_there_is_one(string tag, string shown) =>
        Assert.Equal(shown, UpdateService.Display(UpdateService.ParseTag(tag)!));

    [Theory]
    [InlineData(null)]
    [InlineData("releases")]
    [InlineData("v2.5.0-beta")]
    public void Other_tags_are_ignored(string? tag) => Assert.Null(UpdateService.ParseTag(tag));

    /// <summary>Answers like github.com: /releases/latest redirects to the Stable tag, and the feed lists every release.</summary>
    private sealed class GitHub(string stable, string[] feed, string? withoutChecksum, string? withoutExe) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsoluteUri;
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            if (url.EndsWith("/releases/latest"))
                resp.RequestMessage = new HttpRequestMessage(HttpMethod.Get, url.Replace("latest", "tag/" + stable));
            else if (url.EndsWith("/releases.atom"))
                resp.Content = new StringContent("<feed xmlns=\"http://www.w3.org/2005/Atom\">" +
                    string.Concat(feed.Select(t => $"<entry><id>tag:github.com,2008:Repository/1/{t}</id></entry>")) + "</feed>");
            else if (withoutChecksum != null && url.Contains($"/{withoutChecksum}/") && url.EndsWith(".sha256"))
                resp.StatusCode = HttpStatusCode.NotFound;
            else if (withoutExe != null && url.Contains($"/{withoutExe}/") && url.EndsWith(".exe"))
                resp.StatusCode = HttpStatusCode.NotFound;
            return Task.FromResult(resp);
        }
    }
}
