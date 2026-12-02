using System.IO.Compression;
using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.State;

namespace TJModManager.Core.Install;

/// <summary>A mod found on disk in sdk_mods, whether or not we installed it.</summary>
public sealed record DiskMod(
    string RelativePath,
    InstalledKind Kind,
    bool Enabled,
    string? Name,
    string? Version,
    string? ProjectName,
    bool? InGameEnabled);

/// <summary>
/// Scans sdk_mods for what's actually there: .sdkmod files (enabled and
/// .disabled), folder mods (incl. the .disabled staging folder), reading
/// pyproject.toml metadata where present and falling back to legacy
/// __init__.py version/author lines. Used to adopt pre-existing mods and
/// to keep state honest with disk.
/// </summary>
public static class DiskScanner
{
    /// <summary>Entries the SDK itself ships; never treated as user mods.</summary>
    private static readonly HashSet<string> BundledModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "mods_base", "console_mod_menu", "keybinds", "legacy_compat", "networking",
        "save_options", "ui_utils", "willow2_mod_menu", "bl3_mod_menu",
        "__main__.py", "__init__.py", "__pycache__",
    };

    public static IReadOnlyList<DiskMod> Scan(GameDefinition game, string installRoot)
    {
        var sdkMods = game.SdkModsPath(installRoot);
        var found = new List<DiskMod>();
        if (!Directory.Exists(sdkMods)) return found;

        foreach (var file in Directory.EnumerateFiles(sdkMods))
        {
            var name = Path.GetFileName(file);
            if (BundledModules.Contains(name)) continue;
            if (name.EndsWith(".sdkmod", StringComparison.OrdinalIgnoreCase))
            {
                found.Add(ReadSdkMod(game, installRoot, file, name, enabled: true));
            }
            else if (name.EndsWith(".sdkmod" + InstallEngine.DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            {
                var realName = name[..^InstallEngine.DisabledSuffix.Length];
                found.Add(ReadSdkMod(game, installRoot, file, realName, enabled: false));
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(sdkMods))
        {
            var name = Path.GetFileName(dir);
            if (BundledModules.Contains(name)) continue;
            if (name.Equals(InstallEngine.DisabledFolderName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(InstallEngine.LegacyDisabledFolderName, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var inner in Directory.EnumerateDirectories(dir))
                {
                    var innerName = Path.GetFileName(inner);
                    found.Add(ReadFolderMod(game, installRoot, inner, innerName, enabled: false));
                }
                continue;
            }
            if (name.StartsWith('.')) continue; // loader skips dot-prefixed
            if (name.Contains('.')) continue;   // dotted folders aren't imported as packages
            found.Add(ReadFolderMod(game, installRoot, dir, name, enabled: true));
        }

        return found;
    }

    private static DiskMod ReadSdkMod(GameDefinition game, string installRoot, string file, string realName, bool enabled)
    {
        var stem = Path.GetFileNameWithoutExtension(realName);
        PackageModInfo? info = null;
        try
        {
            using var archive = ZipFile.OpenRead(file);
            info = ModPackageInspector.ReadPyprojectFromArchive(archive, stem + "/");
        }
        catch { /* unreadable package: adopt by name */ }

        return new DiskMod(
            RelativePath: realName,
            Kind: InstalledKind.SdkModFile,
            Enabled: enabled,
            Name: info?.Name ?? stem,
            Version: info?.Version,
            ProjectName: info?.ProjectName,
            InGameEnabled: InstallEngine.ReadInGameEnabled(game, installRoot, stem));
    }

    private static DiskMod ReadFolderMod(GameDefinition game, string installRoot, string dir, string name, bool enabled)
    {
        var info = ModPackageInspector.ReadPyprojectFromFolder(dir);
        var (legacyVersion, _) = info is null
            ? ModPackageInspector.ReadLegacyInit(Path.Combine(dir, "__init__.py"))
            : (null, null);

        return new DiskMod(
            RelativePath: name,
            Kind: InstalledKind.Folder,
            Enabled: enabled,
            Name: info?.Name ?? name,
            Version: info?.Version ?? legacyVersion,
            ProjectName: info?.ProjectName,
            InGameEnabled: InstallEngine.ReadInGameEnabled(game, installRoot, name));
    }

    /// <summary>
    /// Matches a disk mod to a catalog entry: by project.name first, then by
    /// module/stem, then by display name/title.
    /// </summary>
    public static ModEntry? MatchCatalog(DiskMod disk, CatalogSnapshot catalog)
    {
        if (!string.IsNullOrWhiteSpace(disk.ProjectName))
        {
            var byProject = catalog.Mods.FirstOrDefault(m =>
                m.ProjectName.Equals(disk.ProjectName, StringComparison.OrdinalIgnoreCase));
            if (byProject is not null) return byProject;
        }

        var stem = disk.Kind == InstalledKind.SdkModFile
            ? Path.GetFileNameWithoutExtension(disk.RelativePath)
            : disk.RelativePath;
        var byStem = catalog.Mods.FirstOrDefault(m =>
            m.ProjectName.Equals(stem, StringComparison.OrdinalIgnoreCase) ||
            m.Id.Equals(BlSdkCatalogSource.Slugify(stem), StringComparison.OrdinalIgnoreCase));
        if (byStem is not null) return byStem;

        return catalog.Mods.FirstOrDefault(m =>
            m.Name.Equals(disk.Name, StringComparison.OrdinalIgnoreCase) ||
            m.Name.Equals(stem, StringComparison.OrdinalIgnoreCase));
    }
}
