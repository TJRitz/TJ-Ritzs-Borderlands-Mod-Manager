using TJModManager.Core.Games;
using TJModManager.Core.Versioning;

namespace TJModManager.Core.Catalog;

/// <summary>One mod in the official catalogs, normalized across both databases.</summary>
public sealed record ModEntry(
    string Id,
    string Name,
    SdkKind Sdk,
    string Category,
    string Description,
    string VersionText,
    IReadOnlyList<GameId> SupportedGames,
    string CoopSupport,
    string License,
    string Author,
    IReadOnlyList<string> DependencyIds,
    string DownloadUrl,
    string PageUrl,
    string ChangelogUrl)
{
    /// <summary>PEP 508 project name — the key other mods use to depend on this one.</summary>
    public string ProjectName { get; init; } = string.Empty;

    /// <summary>Raw dependency specifiers as declared (e.g. "command_extensions &gt;= 3.0").</summary>
    public IReadOnlyList<string> RawDependencySpecs { get; init; } = Array.Empty<string>();

    /// <summary>True when the download can't be fetched directly (.rar, Nexus page, missing).</summary>
    public bool ManualDownload { get; init; }

    /// <summary>True when the mod ships native modules (.pyd/.dll) — fragile across SDK updates.</summary>
    public bool UsesNativeModules { get; init; }

    /// <summary>Library mods never auto-enable in-game; they exist for other mods.</summary>
    public bool IsLibrary { get; init; }

    /// <summary>Manually reviewed by the bl-sdk team (site reviews.yml).</summary>
    public bool Reviewed { get; init; }

    public ModVersion Version => ModVersion.Parse(VersionText);
    public bool Supports(GameId game) => SupportedGames.Contains(game);
}

/// <summary>A point-in-time view of both catalogs.</summary>
public sealed record CatalogSnapshot(
    IReadOnlyList<ModEntry> Mods,
    DateTimeOffset FetchedAt,
    IReadOnlyList<string> Warnings)
{
    public IEnumerable<ModEntry> ForGame(GameId game) => Mods.Where(m => m.Supports(game));
    public ModEntry? ById(string id) => Mods.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
    public ModEntry? ByProjectName(string projectName)
        => Mods.FirstOrDefault(m => string.Equals(m.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Loads the mod catalogs. Implementations: live feed + local cache fallback.</summary>
public interface ICatalogSource
{
    Task<CatalogSnapshot> LoadAsync(bool forceRefresh, CancellationToken cancellationToken = default);
}
