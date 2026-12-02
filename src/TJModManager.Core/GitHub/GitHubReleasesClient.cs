using System.Text.Json;
using TJModManager.Core.Net;

namespace TJModManager.Core.GitHub;

/// <summary>One downloadable asset on a GitHub release.</summary>
public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

/// <summary>A GitHub release.</summary>
public sealed record GitHubRelease(
    string TagName,
    string Name,
    string HtmlUrl,
    DateTimeOffset PublishedAt,
    bool IsPrerelease,
    IReadOnlyList<ReleaseAsset> Assets,
    string Body = "");

/// <summary>Minimal GitHub releases client (unauthenticated; public repos only).</summary>
public sealed class GitHubReleasesClient
{
    private readonly Downloader _downloader;

    public GitHubReleasesClient(Downloader downloader) => _downloader = downloader;

    public async Task<GitHubRelease?> GetLatestReleaseAsync(string owner, string repo, CancellationToken cancellationToken = default)
    {
        var json = await _downloader.GetStringAsync(
            $"https://api.github.com/repos/{owner}/{repo}/releases/latest", cancellationToken).ConfigureAwait(false);
        return ParseRelease(json);
    }

    public async Task<IReadOnlyList<GitHubRelease>> GetReleasesAsync(string owner, string repo, int count = 5, CancellationToken cancellationToken = default)
    {
        var json = await _downloader.GetStringAsync(
            $"https://api.github.com/repos/{owner}/{repo}/releases?per_page={count}", cancellationToken).ConfigureAwait(false);
        return ParseReleases(json);
    }

    internal static GitHubRelease? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseReleaseElement(doc.RootElement);
    }

    internal static IReadOnlyList<GitHubRelease> ParseReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<GitHubRelease>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var release = ParseReleaseElement(el);
            if (release is not null) list.Add(release);
        }
        return list;
    }

    private static GitHubRelease? ParseReleaseElement(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        string Get(string name) => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var assets = new List<ReleaseAsset>();
        if (el.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assetsEl.EnumerateArray())
            {
                string AGet(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                var size = a.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                assets.Add(new ReleaseAsset(AGet("name"), AGet("browser_download_url"), size));
            }
        }
        var published = el.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String &&
                        DateTimeOffset.TryParse(p.GetString(), out var dto)
            ? dto
            : DateTimeOffset.MinValue;
        var prerelease = el.TryGetProperty("prerelease", out var pr) && pr.ValueKind == JsonValueKind.True;
        return new GitHubRelease(Get("tag_name"), Get("name"), Get("html_url"), published, prerelease, assets, Get("body"));
    }
}
