using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.State;
using TJModManager.Core.Versioning;

namespace TJModManager.Core.Updates;

/// <summary>One installed mod that has a newer catalog version.</summary>
public sealed record ModUpdate(
    InstalledMod Installed,
    ModEntry Latest,
    string CurrentVersion,
    string LatestVersion);

/// <summary>Compares installed mods against the catalog to find updates.</summary>
public static class UpdateChecker
{
    public static IReadOnlyList<ModUpdate> FindUpdates(
        GameId game,
        IReadOnlyDictionary<string, InstalledMod> installed,
        CatalogSnapshot catalog)
    {
        var updates = new List<ModUpdate>();
        foreach (var mod in installed.Values)
        {
            var entry = catalog.ById(mod.ModId);
            if (entry is null || !entry.Supports(game)) continue;
            if (string.IsNullOrWhiteSpace(mod.VersionText)) continue;
            if (ModVersion.Parse(entry.VersionText) > ModVersion.Parse(mod.VersionText))
                updates.Add(new ModUpdate(mod, entry, mod.VersionText, entry.VersionText));
        }
        return updates;
    }
}
