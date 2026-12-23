using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace RemoteDesktops.Services;

public sealed record UpdateCheckResult(
    Version CurrentVersion,
    Version LatestVersion,
    string LatestTag,
    string ReleaseUrl,
    string? MsiDownloadUrl,
    string? MsiFileName,
    DateTimeOffset? PublishedAt,
    string? ReleaseNotes,
    bool IsUpdateAvailable);

/// <summary>
/// Checks GitHub Releases for a newer version of RemoteDesktops.
/// </summary>
public static class UpdateChecker
{
    public const string RepositoryUrl = "https://github.com/zhongwu/RemoteDesktops";
    public const string ReleasesPageUrl = "https://github.com/zhongwu/RemoteDesktops/releases";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/zhongwu/RemoteDesktops/releases/latest";

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static Version GetCurrentVersion()
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(UpdateChecker).Assembly;

        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (TryParseVersion(infoVersion, out Version parsed))
            return parsed;

        Version? asmVersion = assembly.GetName().Version;
        return asmVersion != null ? Normalize(asmVersion) : new Version(1, 0, 0, 0);
    }

    public static string FormatVersion(Version version)
    {
        Version norm = Normalize(version);
        return norm.Revision > 0
            ? $"{norm.Major}.{norm.Minor}.{norm.Build}.{norm.Revision}"
            : $"{norm.Major}.{norm.Minor}.{norm.Build}";
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
            s = s[..dashIdx];

        if (!Version.TryParse(s, out Version? parsed) || parsed == null)
            return false;

        version = Normalize(parsed);
        return true;
    }

    public static bool IsNewerVersion(Version candidate, Version current)
        => Normalize(candidate) > Normalize(current);

    public static bool IsSafeHttpsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
               && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    public static Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
        => CheckForUpdatesAsync(SharedHttpClient, GetCurrentVersion(), ct);

    internal static async Task<UpdateCheckResult> CheckForUpdatesAsync(
        HttpClient httpClient,
        Version currentVersion,
        CancellationToken ct = default)
    {
        Version normalizedCurrent = Normalize(currentVersion);

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("RemoteDesktops", FormatVersion(normalizedCurrent)));

        using HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("No GitHub releases have been published yet.");

        if (response.StatusCode == HttpStatusCode.Forbidden
            && response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining)
            && remaining.Any(v => v.Trim() == "0"))
        {
            throw new InvalidOperationException(
                "GitHub API rate limit reached. Please try again later or open the Releases page directly.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        JsonElement root = doc.RootElement;

        string? tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
        if (!TryParseVersion(tagName, out Version latestVersion))
            throw new InvalidDataException($"Could not parse release version tag '{tagName}'.");

        string? htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;
        string releaseUrl = IsSafeHttpsUrl(htmlUrl) ? htmlUrl! : ReleasesPageUrl;

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out var pubProp)
            && pubProp.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(pubProp.GetString(), out DateTimeOffset parsedDate))
        {
            publishedAt = parsedDate;
        }

        string? releaseNotes = root.TryGetProperty("body", out var bodyProp) && bodyProp.ValueKind == JsonValueKind.String
            ? bodyProp.GetString()?.Trim()
            : null;

        string? msiUrl = null;
        string? msiName = null;
        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsProp.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                string? url = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() : null;

                if (string.IsNullOrWhiteSpace(name)
                    || !name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
                    || !IsSafeHttpsUrl(url))
                {
                    continue;
                }

                bool isPreferredX64 = name.Contains("x64", StringComparison.OrdinalIgnoreCase);
                if (msiUrl == null || isPreferredX64)
                {
                    msiUrl = url;
                    msiName = name;
                    if (isPreferredX64)
                        break;
                }
            }
        }

        bool isNewer = IsNewerVersion(latestVersion, normalizedCurrent);

        return new UpdateCheckResult(
            CurrentVersion: normalizedCurrent,
            LatestVersion: latestVersion,
            LatestTag: string.IsNullOrWhiteSpace(tagName) ? $"v{FormatVersion(latestVersion)}" : tagName.Trim(),
            ReleaseUrl: releaseUrl,
            MsiDownloadUrl: msiUrl,
            MsiFileName: msiName,
            PublishedAt: publishedAt,
            ReleaseNotes: string.IsNullOrWhiteSpace(releaseNotes) ? null : releaseNotes,
            IsUpdateAvailable: isNewer);
    }

    private static Version Normalize(Version v)
        => new(
            Math.Max(0, v.Major),
            Math.Max(0, v.Minor),
            Math.Max(0, v.Build),
            Math.Max(0, v.Revision));
}
