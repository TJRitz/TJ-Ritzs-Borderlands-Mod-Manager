using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using TJModManager.Core.Games;
using TJModManager.Core.Net;
using TJModManager.Core.Parsing;
using TJModManager.Core.State;
using TJModManager.Core.Versioning;

namespace TJModManager.Core.Catalog;

/// <summary>
/// Catalog source mirroring the official bl-sdk site's own data flow:
/// layer 1 is the index in github.com/bl-sdk/bl-sdk.github.io (one Markdown
/// file per mod under _willow2_mods/ and _oak_mods/), layer 2 is each modern
/// mod's pyproject.toml in its author's repo. Legacy Willow2 mods carry all
/// metadata inline in front matter. Results are cached as a JSON snapshot
/// with per-URL ETags for cheap refreshes.
/// </summary>
public sealed class BlSdkCatalogSource : ICatalogSource
{
    private const string TarballUrl = "https://codeload.github.com/bl-sdk/bl-sdk.github.io/tar.gz/refs/heads/master";
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);

    private readonly Downloader _downloader;
    private readonly AppPaths _paths;

    public BlSdkCatalogSource(Downloader downloader, AppPaths paths)
    {
        _downloader = downloader;
        _paths = paths;
    }

    private sealed record CacheFile(
        CatalogSnapshot Snapshot,
        Dictionary<string, string> ETags,
        Dictionary<string, string> PyprojectCache);

    public async Task<CatalogSnapshot> LoadAsync(bool forceRefresh, CancellationToken cancellationToken = default)
    {
        var cache = TryLoadCache();
        if (!forceRefresh && cache is not null &&
            DateTimeOffset.Now - cache.Snapshot.FetchedAt < CacheLifetime)
        {
            return cache.Snapshot;
        }

        var warnings = new List<string>();
        try
        {
            var fresh = await FetchFreshAsync(cache, warnings, cancellationToken).ConfigureAwait(false);
            SaveCache(fresh);
            return fresh.Snapshot;
        }
        catch (Exception ex)
        {
            warnings.Add($"Catalog refresh failed: {ex.Message}");
            if (cache is not null)
            {
                warnings.Add("Showing the last downloaded catalog instead.");
                return cache.Snapshot with { Warnings = warnings };
            }
            return new CatalogSnapshot(Array.Empty<ModEntry>(), DateTimeOffset.Now, warnings);
        }
    }

    private async Task<CacheFile> FetchFreshAsync(CacheFile? cache, List<string> warnings, CancellationToken cancellationToken)
    {
        var etags = cache?.ETags ?? new Dictionary<string, string>();
        var pyprojectCache = cache?.PyprojectCache ?? new Dictionary<string, string>();

        var index = await FetchIndexAsync(etags, cancellationToken).ConfigureAwait(false);

        // Fetch pyprojects for modern mods with bounded concurrency.
        var modern = index.Mods.Where(m => m.PyprojectUrl is not null).ToList();
        using var gate = new SemaphoreSlim(8);
        var fetchTasks = modern.Select(async mod =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var (text, etag) = await FetchTextConditionalAsync(mod.PyprojectUrl!, etags, cancellationToken).ConfigureAwait(false);
                if (text is not null)
                {
                    lock (pyprojectCache) pyprojectCache[mod.PyprojectUrl!] = text;
                    if (etag is not null) lock (etags) etags[mod.PyprojectUrl!] = etag;
                }
            }
            catch (Exception ex)
            {
                lock (warnings) warnings.Add($"Couldn't load details for {mod.Slug}: {ex.Message}");
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(fetchTasks).ConfigureAwait(false);

        var entries = new List<ModEntry>();
        foreach (var mod in index.Mods)
        {
            try
            {
                entries.Add(BuildEntry(mod, index, pyprojectCache, warnings));
            }
            catch (Exception ex)
            {
                warnings.Add($"Skipped {mod.Slug}: {ex.Message}");
            }
        }

        ResolveDependencies(entries, warnings);

        var snapshot = new CatalogSnapshot(entries, DateTimeOffset.Now, warnings);
        return new CacheFile(snapshot, etags, pyprojectCache);
    }

    // ---- index layer ----

    private sealed record IndexMod(
        string Slug,
        SdkKind Sdk,
        Dictionary<string, object?> FrontMatter,
        string Body,
        string? PyprojectUrl);

    private sealed record IndexData(
        IReadOnlyList<IndexMod> Mods,
        Dictionary<string, string> CategoryTitles,
        HashSet<string> ReviewedKeys);

    private async Task<IndexData> FetchIndexAsync(Dictionary<string, string> etags, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, TarballUrl);
        if (etags.TryGetValue(TarballUrl, out var etag))
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);

        using var response = await _downloader.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
        {
            // Index unchanged; caller still re-fetches pyprojects conditionally.
            // We need the index files though — fall back to an unconditional fetch.
            return await FetchIndexUnconditionalAsync(etags, cancellationToken).ConfigureAwait(false);
        }
        response.EnsureSuccessStatusCode();
        if (response.Headers.ETag is not null)
            etags[TarballUrl] = response.Headers.ETag.ToString();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await ParseTarballAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IndexData> FetchIndexUnconditionalAsync(Dictionary<string, string> etags, CancellationToken cancellationToken)
    {
        using var response = await _downloader.Http.GetAsync(TarballUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Headers.ETag is not null)
            etags[TarballUrl] = response.Headers.ETag.ToString();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await ParseTarballAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IndexData> ParseTarballAsync(Stream stream, CancellationToken cancellationToken)
    {
        var mods = new List<IndexMod>();
        var categoryTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reviewed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        var reader = new TarReader(gzip);
        while (await reader.GetNextEntryAsync(copyData: true, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            var path = entry.Name.Replace('\\', '/');
            var firstSlash = path.IndexOf('/');
            if (firstSlash < 0) continue;
            path = path[(firstSlash + 1)..]; // strip repo-root folder

            var isWillow2 = path.StartsWith("_willow2_mods/", StringComparison.Ordinal);
            var isOak = path.StartsWith("_oak_mods/", StringComparison.Ordinal);
            var isCategories = path == "_data/categories.yml";
            var isReviews = path == "_data/reviews.yml";
            if (!isWillow2 && !isOak && !isCategories && !isReviews) continue;
            if (entry.EntryType != TarEntryType.RegularFile || entry.DataStream is null) continue;

            using var sr = new StreamReader(entry.DataStream);
            var text = await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

            if (isCategories)
            {
                var parsed = MiniYaml.Parse(text);
                foreach (var (key, value) in parsed)
                {
                    if (value is Dictionary<string, object?> cat)
                        categoryTitles[key] = MiniYaml.GetString(cat, "title") ?? key;
                }
                continue;
            }
            if (isReviews)
            {
                var parsed = MiniYaml.Parse(text);
                foreach (var (_, value) in parsed)
                {
                    if (value is Dictionary<string, object?> byFile)
                        foreach (var fileKey in byFile.Keys)
                            reviewed.Add(fileKey);
                }
                continue;
            }

            var fileName = Path.GetFileName(path);
            if (fileName.Length == 0) continue;
            var (frontMatter, body) = MiniYaml.SplitFrontMatter(text);
            if (frontMatter is null) continue;
            var fm = MiniYaml.Parse(frontMatter);
            var slug = Slugify(Path.GetFileNameWithoutExtension(fileName));
            mods.Add(new IndexMod(
                Slug: slug,
                Sdk: isWillow2 ? SdkKind.Willow2 : SdkKind.Oak,
                FrontMatter: fm,
                Body: body.Trim(),
                PyprojectUrl: MiniYaml.GetString(fm, "pyproject_url")));
        }

        return new IndexData(mods, categoryTitles, reviewed);
    }

    // ---- entry building ----

    private ModEntry BuildEntry(
        IndexMod mod,
        IndexData index,
        Dictionary<string, string> pyprojectCache,
        List<string> warnings)
    {
        var fm = mod.FrontMatter;
        var isLegacy = MiniYaml.GetBool(fm, "legacy");
        var categories = (MiniYaml.GetString(fm, "mod_categories") ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var categoryKey = categories.FirstOrDefault() ?? "utility";
        var category = index.CategoryTitles.TryGetValue(categoryKey, out var title) ? title : categoryKey;
        var pageUrl = mod.Sdk == SdkKind.Willow2
            ? $"https://bl-sdk.github.io/willow2-mod-db/mods/{mod.Slug}/"
            : $"https://bl-sdk.github.io/oak-mod-db/mods/{mod.Slug}/";
        var reviewed = index.ReviewedKeys.Contains(mod.Slug) ||
                       index.ReviewedKeys.Any(k => Slugify(k) == mod.Slug);

        string name, version, author, description, coop, license, download, changelog, projectName;
        IReadOnlyList<GameId> games;
        IReadOnlyList<string> rawDeps;
        var usesNative = false;
        var isLibrary = false;

        if (!isLegacy && mod.PyprojectUrl is not null &&
            pyprojectCache.TryGetValue(mod.PyprojectUrl, out var pyprojectText))
        {
            var toml = MiniToml.Parse(pyprojectText);
            var project = MiniToml.GetTable(toml, "project");
            var sdkmod = MiniToml.GetTable(toml, "tool", "sdkmod");
            var urls = MiniToml.GetTable(project, "urls");

            projectName = MiniToml.GetString(project, "name") ?? mod.Slug;
            name = MiniToml.GetString(sdkmod, "name") ?? projectName;
            version = MiniToml.GetString(sdkmod, "version") ?? MiniToml.GetString(project, "version") ?? string.Empty;
            author = JoinAuthors(project);
            description = StripHtml(MiniToml.GetString(project, "description") ?? string.Empty);
            coop = MiniToml.GetString(sdkmod, "coop_support") ?? "Unknown";
            license = LicenseName(sdkmod, project);
            download = MiniYaml.GetString(fm, "download") ?? MiniToml.GetString(sdkmod, "download") ?? string.Empty;
            changelog = MiniToml.GetString(urls, "Changelog") ?? MiniToml.GetString(urls, "Source Code") ?? string.Empty;
            games = ParseGames(
                MiniToml.GetStringArray(sdkmod, "supported_games") is { Count: > 0 } g
                    ? g
                    : MiniToml.GetStringArray(sdkmod, "suppported_games"),
                mod.Sdk);
            rawDeps = MiniToml.GetStringArray(project, "dependencies");
            usesNative = MiniToml.GetBool(sdkmod, "uses_native_modules");
            isLibrary = string.Equals(MiniToml.GetString(sdkmod, "mod_type"), "Library", StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            // Legacy (or pyproject fetch failed): front matter carries everything.
            name = MiniYaml.GetString(fm, "title") ?? mod.Slug;
            projectName = name;
            version = MiniYaml.GetString(fm, "version") ?? string.Empty;
            author = MiniYaml.GetString(fm, "author") ?? string.Empty;
            description = StripHtml(mod.Body);
            coop = MiniYaml.GetString(fm, "coop_support") ?? "Unknown";
            license = MiniYaml.GetString(MiniYaml.GetMap(fm, "license"), "name") ?? "Unknown";
            download = MiniYaml.GetString(fm, "download") ?? string.Empty;
            var urls = MiniYaml.GetMap(fm, "urls");
            changelog = MiniYaml.GetString(urls, "Changelog") ?? MiniYaml.GetString(urls, "Source Code") ?? string.Empty;
            games = ParseGames(MiniYaml.GetStringList(fm, "supported_games"), mod.Sdk);
            rawDeps = MiniYaml.GetStringList(fm, "dependencies");
            if (!isLegacy && mod.PyprojectUrl is not null)
                warnings.Add($"{name}: couldn't load its pyproject; showing index data only.");
        }

        download = NormalizeDownloadUrl(download);
        var manual = IsManualDownload(download);

        return new ModEntry(
            Id: mod.Slug,
            Name: name,
            Sdk: mod.Sdk,
            Category: category,
            Description: description,
            VersionText: version,
            SupportedGames: games,
            CoopSupport: coop,
            License: license,
            Author: author,
            DependencyIds: Array.Empty<string>(),
            DownloadUrl: download,
            PageUrl: pageUrl,
            ChangelogUrl: changelog)
        {
            ProjectName = projectName,
            RawDependencySpecs = rawDeps,
            ManualDownload = manual,
            UsesNativeModules = usesNative,
            IsLibrary = isLibrary,
            Reviewed = reviewed,
        };
    }

    private static string JoinAuthors(Dictionary<string, object?>? project)
    {
        if (project is null || !project.TryGetValue("authors", out var v) || v is not List<object?> authors)
        {
            if (project is not null && project.TryGetValue("maintainers", out var m) && m is List<object?> maintainers)
                authors = maintainers;
            else
                return string.Empty;
        }
        var names = authors.OfType<Dictionary<string, object?>>()
            .Select(a => MiniToml.GetString(a, "name"))
            .Where(n => !string.IsNullOrWhiteSpace(n));
        return string.Join(", ", names);
    }

    private static string LicenseName(Dictionary<string, object?>? sdkmod, Dictionary<string, object?>? project)
    {
        var fromSdkmod = MiniToml.GetString(MiniToml.GetTable(sdkmod, "license"), "name");
        if (!string.IsNullOrWhiteSpace(fromSdkmod)) return fromSdkmod;
        var projectLicense = MiniToml.GetString(MiniToml.GetTable(project, "license"), "text");
        return string.IsNullOrWhiteSpace(projectLicense) ? "Unknown" : projectLicense;
    }

    internal static IReadOnlyList<GameId> ParseGames(IReadOnlyList<string> values, SdkKind sdk)
    {
        var games = new List<GameId>();
        foreach (var value in values)
        {
            switch (value.Trim().ToUpperInvariant())
            {
                case "BL2": games.Add(GameId.Borderlands2); break;
                case "TPS": games.Add(GameId.PreSequel); break;
                case "AODK": games.Add(GameId.DragonKeep); break;
                case "BL3": games.Add(GameId.Borderlands3); break;
                case "WL": games.Add(GameId.Wonderlands); break;
            }
        }
        if (games.Count == 0)
        {
            // Absent supported_games means "all games in this catalog".
            games.AddRange(sdk == SdkKind.Willow2
                ? new[] { GameId.Borderlands2, GameId.PreSequel, GameId.DragonKeep }
                : new[] { GameId.Borderlands3, GameId.Wonderlands });
        }
        return games.Distinct().ToList();
    }

    internal static string NormalizeDownloadUrl(string url)
    {
        url = url.Trim();
        // github.com/<owner>/<repo>/blob/<ref>/<path> -> raw.githubusercontent.com/<owner>/<repo>/<ref>/<path>
        var match = Regex.Match(url, @"^https://github\.com/([^/]+)/([^/]+)/blob/(.+)$");
        if (match.Success)
            return $"https://raw.githubusercontent.com/{match.Groups[1].Value}/{match.Groups[2].Value}/{match.Groups[3].Value}";
        return url;
    }

    internal static bool IsManualDownload(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        var lower = url.ToLowerInvariant();
        if (lower.Contains("nexusmods.com")) return true;
        var path = lower.Split('?')[0];
        return !(path.EndsWith(".sdkmod") || path.EndsWith(".zip"));
    }

    internal static string StripHtml(string text)
    {
        var noTags = Regex.Replace(text, "<[^>]+>", " ");
        var decoded = System.Net.WebUtility.HtmlDecode(noTags);
        return Regex.Replace(decoded, @"\s+", " ").Trim();
    }

    internal static string Slugify(string fileName)
    {
        var chars = fileName.ToLowerInvariant()
            .Select(c => char.IsLetterOrDigit(c) ? c : '-')
            .ToArray();
        var slug = new string(chars);
        while (slug.Contains("--")) slug = slug.Replace("--", "-");
        return slug.Trim('-');
    }

    // ---- dependency resolution ----

    private static readonly Regex DependencyNameRegex = new(
        @"^\s*([A-Z0-9][A-Z0-9._-]*[A-Z0-9]|[A-Z0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static string? DependencyName(string spec)
    {
        var match = DependencyNameRegex.Match(spec);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static void ResolveDependencies(List<ModEntry> entries, List<string> warnings)
    {
        var byProjectName = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        var byTitle = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (!string.IsNullOrWhiteSpace(entry.ProjectName))
                byProjectName[entry.ProjectName] = entry;
            byTitle[entry.Name] = entry;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.RawDependencySpecs.Count == 0) continue;
            var resolved = new List<string>();
            foreach (var spec in entry.RawDependencySpecs)
            {
                var depName = DependencyName(spec);
                if (depName is null) continue;
                var target = byProjectName.TryGetValue(depName, out var byName) ? byName
                    : byTitle.TryGetValue(depName, out var byTitleMatch) ? byTitleMatch
                    : null;
                if (target is null)
                {
                    resolved.Add(depName); // surfaces as "missing" in the resolver
                    continue;
                }
                resolved.Add(target.Id);
                if (!VersionSpecSatisfied(spec, target.VersionText))
                    warnings.Add($"{entry.Name} wants {spec}, but the catalog has {target.Name} {target.VersionText}. Installing anyway — if it misbehaves, that's the first thing to check.");
            }
            entries[i] = entry with { DependencyIds = resolved };
        }
    }

    /// <summary>Evaluates simple PEP 508 specifiers (&gt;=, &lt;=, &gt;, &lt;, ==, !=, ~=) against a version.</summary>
    internal static bool VersionSpecSatisfied(string spec, string versionText)
    {
        var match = Regex.Match(spec, @"(>=|<=|==|!=|~=|>|<)\s*([0-9][0-9A-Za-z.\-]*)");
        if (!match.Success) return true;
        var op = match.Groups[1].Value;
        var wanted = ModVersion.Parse(match.Groups[2].Value);
        var actual = ModVersion.Parse(versionText);
        var cmp = actual.CompareTo(wanted);
        return op switch
        {
            ">=" => cmp >= 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            "<" => cmp < 0,
            "==" => cmp == 0,
            "!=" => cmp != 0,
            "~=" => cmp >= 0 && actual.Segments.Length > 0 && wanted.Segments.Length > 0 &&
                    actual.Segments[0] == wanted.Segments[0],
            _ => true,
        };
    }

    // ---- HTTP + cache helpers ----

    private async Task<(string? Text, string? ETag)> FetchTextConditionalAsync(
        string url, Dictionary<string, string> etags, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        string? knownEtag;
        lock (etags) etags.TryGetValue(url, out knownEtag);
        if (knownEtag is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", knownEtag);

        using var response = await _downloader.Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotModified)
            return (null, knownEtag);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return (text, response.Headers.ETag?.ToString());
    }

    private CacheFile? TryLoadCache()
    {
        try
        {
            if (!File.Exists(_paths.CatalogCacheFile)) return null;
            var json = File.ReadAllText(_paths.CatalogCacheFile);
            return JsonSerializer.Deserialize<CacheFile>(json, StateStore.JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void SaveCache(CacheFile cache)
    {
        try
        {
            _paths.EnsureCreated();
            var tmp = _paths.CatalogCacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, StateStore.JsonOptions));
            File.Move(tmp, _paths.CatalogCacheFile, overwrite: true);
        }
        catch
        {
            // Cache write failure is non-fatal; the live snapshot still serves.
        }
    }
}
