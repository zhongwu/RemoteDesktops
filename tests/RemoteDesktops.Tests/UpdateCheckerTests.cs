using System.Net;
using System.Net.Http;
using System.Text;
using RemoteDesktops.Services;

namespace RemoteDesktops.Tests;

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("v1.2.3", true, 1, 2, 3, 0)]
    [InlineData("V2.0.10", true, 2, 0, 10, 0)]
    [InlineData("1.0", true, 1, 0, 0, 0)]
    [InlineData("1.2.3-beta.1+abc123", true, 1, 2, 3, 0)]
    [InlineData("  1.4.5.2  ", true, 1, 4, 5, 2)]
    [InlineData("", false, 0, 0, 0, 0)]
    [InlineData("not-a-version", false, 0, 0, 0, 0)]
    public void TryParseVersion_handles_prefixes_metadata_and_invalid_values(
        string input, bool expectedOk, int major, int minor, int build, int revision)
    {
        bool ok = UpdateChecker.TryParseVersion(input, out Version parsed);

        Assert.Equal(expectedOk, ok);
        if (expectedOk)
            Assert.Equal(new Version(major, minor, build, revision), parsed);
    }

    [Theory]
    [InlineData("1.0.2", "1.0.1", true)]
    [InlineData("1.1.0", "1.0.9", true)]
    [InlineData("1.0.1", "1.0.1", false)]
    [InlineData("1.0", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    public void IsNewerVersion_compares_normalized_versions(string candidateStr, string currentStr, bool expected)
    {
        Assert.True(UpdateChecker.TryParseVersion(candidateStr, out Version candidate));
        Assert.True(UpdateChecker.TryParseVersion(currentStr, out Version current));

        Assert.Equal(expected, UpdateChecker.IsNewerVersion(candidate, current));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_detects_newer_release_and_selects_msi_asset()
    {
        HttpRequestMessage? captured = null;
        using var http = new HttpClient(new StubHandler(req =>
        {
            captured = req;
            return JsonResponse(HttpStatusCode.OK, """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://github.com/zhongwu/RemoteDesktops/releases/tag/v1.2.0",
              "published_at": "2026-12-23T12:00:00Z",
              "body": "Bug fixes and improvements.",
              "assets": [
                {
                  "name": "RemoteDesktops-1.2.0-win-x64-portable.zip",
                  "browser_download_url": "https://github.com/zhongwu/RemoteDesktops/releases/download/v1.2.0/RemoteDesktops-1.2.0-win-x64-portable.zip"
                },
                {
                  "name": "RemoteDesktops-1.2.0-x64.msi",
                  "browser_download_url": "https://github.com/zhongwu/RemoteDesktops/releases/download/v1.2.0/RemoteDesktops-1.2.0-x64.msi"
                }
              ]
            }
            """);
        }));

        UpdateCheckResult result = await UpdateChecker.CheckForUpdatesAsync(http, new Version(1, 0, 1));

        Assert.NotNull(captured);
        Assert.NotEmpty(captured!.Headers.UserAgent);
        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("v1.2.0", result.LatestTag);
        Assert.Equal(new Version(1, 2, 0, 0), result.LatestVersion);
        Assert.Equal("https://github.com/zhongwu/RemoteDesktops/releases/tag/v1.2.0", result.ReleaseUrl);
        Assert.Equal("RemoteDesktops-1.2.0-x64.msi", result.MsiFileName);
        Assert.Equal(
            "https://github.com/zhongwu/RemoteDesktops/releases/download/v1.2.0/RemoteDesktops-1.2.0-x64.msi",
            result.MsiDownloadUrl);
        Assert.Equal("Bug fixes and improvements.", result.ReleaseNotes);
        Assert.NotNull(result.PublishedAt);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_reports_up_to_date_when_latest_matches_current()
    {
        using var http = new HttpClient(new StubHandler(_ =>
            JsonResponse(HttpStatusCode.OK, """
            {
              "tag_name": "v1.0.1",
              "html_url": "https://github.com/zhongwu/RemoteDesktops/releases/tag/v1.0.1",
              "assets": []
            }
            """)));

        UpdateCheckResult result = await UpdateChecker.CheckForUpdatesAsync(http, new Version(1, 0, 1));

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.MsiDownloadUrl);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_rejects_non_https_urls_from_api()
    {
        using var http = new HttpClient(new StubHandler(_ =>
            JsonResponse(HttpStatusCode.OK, """
            {
              "tag_name": "v2.0.0",
              "html_url": "http://evil.example.com/release",
              "assets": [
                {
                  "name": "RemoteDesktops-2.0.0-x64.msi",
                  "browser_download_url": "http://evil.example.com/setup.msi"
                }
              ]
            }
            """)));

        UpdateCheckResult result = await UpdateChecker.CheckForUpdatesAsync(http, new Version(1, 0, 1));

        Assert.Equal(UpdateChecker.ReleasesPageUrl, result.ReleaseUrl);
        Assert.Null(result.MsiDownloadUrl);
        Assert.Null(result.MsiFileName);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_handles_rate_limit_and_not_found_errors()
    {
        using var notFoundClient = new HttpClient(new StubHandler(_ =>
            JsonResponse(HttpStatusCode.NotFound, "{}")));
        var nfEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateChecker.CheckForUpdatesAsync(notFoundClient, new Version(1, 0, 1)));
        Assert.Contains("No GitHub releases", nfEx.Message);

        using var rateLimitedClient = new HttpClient(new StubHandler(_ =>
        {
            var resp = JsonResponse(HttpStatusCode.Forbidden, "{}");
            resp.Headers.Add("X-RateLimit-Remaining", "0");
            return resp;
        }));
        var rlEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateChecker.CheckForUpdatesAsync(rateLimitedClient, new Version(1, 0, 1)));
        Assert.Contains("rate limit", rlEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json)
        => new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
