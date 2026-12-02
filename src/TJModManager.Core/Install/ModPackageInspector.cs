using System.IO.Compression;
using System.Text.RegularExpressions;
using TJModManager.Core.Games;
using TJModManager.Core.Parsing;
using TJModManager.Core.State;

namespace TJModManager.Core.Install;

/// <summary>Metadata read from a mod package itself (pyproject.toml), when present.</summary>
public sealed record PackageModInfo(
    string? Name,
    string? Version,
    string? ProjectName,
    IReadOnlyList<string> DependencySpecs,
    IReadOnlyList<GameId> SupportedGames,
    bool IsLibrary);

/// <summary>What a downloaded package turned out to be, and how to install it.</summary>
public sealed record PackagePlan(
    InstalledKind Kind,
    string ModFolderOrFileName,
    string ModuleName,
    string? SdkModEntryPath,
    string? StripPrefix,
    bool IsHybrid,
    PackageModInfo? Info,
    IReadOnlyList<string> Notes);

/// <summary>
/// Inspects a downloaded mod file (.sdkmod or .zip) and decides how it maps
/// into the game folder. Layouts (per the bl-sdk releasing docs):
///  - .sdkmod: zip with exactly one root folder named like the file stem
///  - folder-mod .zip: same internal layout, extracted into sdk_mods/
///  - hybrid .zip: game-root-relative files incl. sdk_mods/ with one entry
///  - legacy .zip: folder with __init__.py, no metadata
/// Traps handled: sdk_mods/ wrapper zips, double-nested folders, loose
/// files at zip root, .sdkmod inside a zip.
/// </summary>
public static class ModPackageInspector
{
    public static PackagePlan Inspect(string filePath)
    {
        var notes = new List<string>();
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(filePath);

        if (ext == ".sdkmod")
        {
            var info = TryReadSdkModInfo(filePath, stem, notes);
            return new PackagePlan(
                InstalledKind.SdkModFile,
                Path.GetFileName(filePath),
                ModuleName: stem,
                SdkModEntryPath: null,
                StripPrefix: null,
                IsHybrid: false,
                Info: info,
                Notes: notes);
        }

        if (ext != ".zip")
            throw new InvalidDataException(
                $"Unsupported mod file type '{ext}'. Expected a .sdkmod or .zip download.");

        using var archive = ZipFile.OpenRead(filePath);
        var fileEntries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => Normalize(e.FullName))
            .ToList();
        if (fileEntries.Count == 0)
            throw new InvalidDataException("The downloaded zip is empty.");

        // Hybrid: sdk_mods/ payload plus other game-root files.
        var hasSdkModsDir = fileEntries.Any(e => e.StartsWith("sdk_mods/", StringComparison.OrdinalIgnoreCase));
        var hasOutsideFiles = fileEntries.Any(e => !e.StartsWith("sdk_mods/", StringComparison.OrdinalIgnoreCase));
        if (hasSdkModsDir && hasOutsideFiles)
        {
            var inner = fileEntries
                .Where(e => e.StartsWith("sdk_mods/", StringComparison.OrdinalIgnoreCase))
                .Select(e => e["sdk_mods/".Length..])
                .ToList();
            var innerSdkMod = inner.FirstOrDefault(e =>
                e.EndsWith(".sdkmod", StringComparison.OrdinalIgnoreCase) && !e.Contains('/'));
            if (innerSdkMod is not null)
            {
                var module = Path.GetFileNameWithoutExtension(innerSdkMod);
                var info = TryReadZipSdkModInfo(archive, "sdk_mods/" + innerSdkMod, module);
                return new PackagePlan(InstalledKind.SdkModFile, innerSdkMod, module,
                    SdkModEntryPath: null, StripPrefix: null, IsHybrid: true, Info: info, Notes: notes);
            }
            var innerTops = inner.Select(TopSegment).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (innerTops.Count == 1)
            {
                var info = TryReadFolderModInfo(archive, "sdk_mods/" + innerTops[0] + "/");
                return new PackagePlan(InstalledKind.Folder, innerTops[0], innerTops[0],
                    SdkModEntryPath: null, StripPrefix: null, IsHybrid: true, Info: info, Notes: notes);
            }
            notes.Add("Hybrid zip's sdk_mods folder holds more than one entry; installing everything as-is.");
            return new PackagePlan(InstalledKind.Folder, innerTops.FirstOrDefault() ?? stem,
                innerTops.FirstOrDefault() ?? stem,
                SdkModEntryPath: null, StripPrefix: null, IsHybrid: true, Info: null, Notes: notes);
        }

        // Descend through wrapper folders: a lone sdk_mods/ wrapper, or a
        // single top folder containing a single same-named folder.
        var prefix = string.Empty;
        while (true)
        {
            var rest = fileEntries.Select(e => e[prefix.Length..]).ToList();
            var tops = rest.Select(TopSegment).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (tops.Count != 1) break;
            var top = tops[0];
            var isSdkModsWrapper = top.Equals("sdk_mods", StringComparison.OrdinalIgnoreCase) &&
                                   rest.All(e => e.Contains('/'));
            var isDoubleNested = rest.All(e => e.StartsWith(top + "/" + top + "/", StringComparison.OrdinalIgnoreCase));
            if (isSdkModsWrapper || isDoubleNested)
            {
                notes.Add($"Flattened wrapper folder '{top}'.");
                prefix += top + "/";
                continue;
            }
            break;
        }

        var effective = fileEntries.Select(e => e[prefix.Length..]).ToList();
        var sdkModEntry = effective.FirstOrDefault(e =>
            e.EndsWith(".sdkmod", StringComparison.OrdinalIgnoreCase) &&
            e.Count(c => c == '/') <= 1);

        if (sdkModEntry is not null)
        {
            var module = Path.GetFileNameWithoutExtension(sdkModEntry);
            var info = TryReadZipSdkModInfo(archive, prefix + sdkModEntry, module);
            return new PackagePlan(
                InstalledKind.SdkModFile,
                Path.GetFileName(sdkModEntry),
                ModuleName: module,
                SdkModEntryPath: prefix + sdkModEntry,
                StripPrefix: prefix,
                IsHybrid: false,
                Info: info,
                Notes: notes);
        }

        // Folder mod: single top folder, or loose files at root.
        var topSegments = effective.Select(TopSegment).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var allInOneFolder = effective.All(e => e.Contains('/')) && topSegments.Count == 1;
        string folderName;
        string? strip;
        if (allInOneFolder)
        {
            folderName = topSegments[0];
            strip = prefix + folderName + "/";
            if (!folderName.Equals(stem, StringComparison.OrdinalIgnoreCase))
                notes.Add($"Mod folder is '{folderName}' (zip is '{stem}') — installed under its real folder name, which is what the game loads.");
        }
        else
        {
            folderName = stem;
            strip = prefix.Length > 0 ? prefix : null;
            notes.Add("Zip had loose files at its root; installed as a folder mod named after the zip.");
        }

        var folderInfo = TryReadFolderModInfo(archive, strip ?? string.Empty);
        return new PackagePlan(
            InstalledKind.Folder,
            folderName,
            ModuleName: folderName,
            SdkModEntryPath: null,
            StripPrefix: strip,
            IsHybrid: false,
            Info: folderInfo,
            Notes: notes);
    }

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string TopSegment(string path)
    {
        var slash = path.IndexOf('/');
        return slash < 0 ? path : path[..slash];
    }

    private static PackageModInfo? TryReadSdkModInfo(string sdkmodPath, string stem, List<string> notes)
    {
        try
        {
            using var archive = ZipFile.OpenRead(sdkmodPath);
            var tops = archive.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .Select(e => TopSegment(Normalize(e.FullName)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (tops.Count != 1 || !tops[0].Equals(stem, StringComparison.OrdinalIgnoreCase))
                notes.Add("This .sdkmod doesn't follow the single-root-folder rule; the game may ignore it. Installed anyway — if it doesn't show in-game, that's why.");
            return ReadPyprojectFromArchive(archive, stem + "/");
        }
        catch { return null; }
    }

    private static PackageModInfo? TryReadZipSdkModInfo(ZipArchive outer, string entryPath, string stem)
    {
        try
        {
            var entry = outer.Entries.FirstOrDefault(e => Normalize(e.FullName) == entryPath);
            if (entry is null) return null;
            using var stream = entry.Open();
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            ms.Position = 0;
            using var inner = new ZipArchive(ms, ZipArchiveMode.Read);
            return ReadPyprojectFromArchive(inner, stem + "/");
        }
        catch { return null; }
    }

    private static PackageModInfo? TryReadFolderModInfo(ZipArchive archive, string stripPrefix)
        => ReadPyprojectFromArchive(archive, stripPrefix);

    /// <summary>Reads pyproject.toml metadata from a package archive (modern mods).</summary>
    internal static PackageModInfo? ReadPyprojectFromArchive(ZipArchive archive, string stripPrefix)
    {
        try
        {
            var entry = archive.Entries.FirstOrDefault(e =>
            {
                var n = Normalize(e.FullName);
                return n.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase) &&
                       Path.GetFileName(n).Equals("pyproject.toml", StringComparison.OrdinalIgnoreCase) &&
                       n[stripPrefix.Length..].Count(c => c == '/') == 0;
            });
            if (entry is null) return null;

            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            var toml = MiniToml.Parse(reader.ReadToEnd());
            return FromToml(toml);
        }
        catch { return null; }
    }

    /// <summary>Reads pyproject.toml metadata from an extracted mod folder.</summary>
    internal static PackageModInfo? ReadPyprojectFromFolder(string folderPath)
    {
        try
        {
            var path = Path.Combine(folderPath, "pyproject.toml");
            if (!File.Exists(path)) return null;
            return FromToml(MiniToml.Parse(File.ReadAllText(path)));
        }
        catch { return null; }
    }

    internal static PackageModInfo FromToml(Dictionary<string, object?> toml)
    {
        var project = MiniToml.GetTable(toml, "project");
        var sdkmod = MiniToml.GetTable(toml, "tool", "sdkmod");
        var projectName = MiniToml.GetString(project, "name");
        var games = BlSdkGames(
            MiniToml.GetStringArray(sdkmod, "supported_games") is { Count: > 0 } g
                ? g
                : MiniToml.GetStringArray(sdkmod, "suppported_games"));
        return new PackageModInfo(
            Name: MiniToml.GetString(sdkmod, "name") ?? projectName,
            Version: MiniToml.GetString(sdkmod, "version") ?? MiniToml.GetString(project, "version"),
            ProjectName: projectName,
            DependencySpecs: MiniToml.GetStringArray(project, "dependencies"),
            SupportedGames: games,
            IsLibrary: string.Equals(MiniToml.GetString(sdkmod, "mod_type"), "Library", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<GameId> BlSdkGames(IReadOnlyList<string> values)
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
        return games.Distinct().ToList();
    }

    /// <summary>Legacy fallback: __version__/__author__ from a folder mod's __init__.py.</summary>
    internal static (string? Version, string? Author) ReadLegacyInit(string initPyPath)
    {
        try
        {
            if (!File.Exists(initPyPath)) return (null, null);
            var text = File.ReadAllText(initPyPath);
            var version = Regex.Match(text, @"__version__\s*=\s*[""']([^""']+)[""']").Groups[1].Value;
            var author = Regex.Match(text, @"__author__\s*=\s*[""']([^""']+)[""']").Groups[1].Value;
            return (version.Length > 0 ? version : null, author.Length > 0 ? author : null);
        }
        catch { return (null, null); }
    }
}
