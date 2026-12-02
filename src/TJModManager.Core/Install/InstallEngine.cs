using System.IO.Compression;
using System.Text.Json;
using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.State;

namespace TJModManager.Core.Install;

/// <summary>Outcome of an install/update/uninstall operation.</summary>
public sealed record InstallResult(
    bool Success,
    string Message,
    InstalledMod? Record,
    string? BackupDirectory,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Installs, enables/disables, updates and uninstalls mods. Every
/// destructive step backs up first; uninstall moves files to the backup
/// area instead of deleting them.
///
/// Enable/disable (verified against pyunrealsdk's loader — see
/// FEED-RESEARCH.md): the loader imports *.sdkmod files and top-level
/// folders in sdk_mods/, skipping dot-prefixed entries. So:
///  - .sdkmod → rename to .sdkmod.disabled (suffix no longer matches)
///  - folder  → move under sdk_mods/.disabled/ (dot-prefixed, not scanned)
/// Separately, the in-game menu persists per-mod state in
/// sdk_mods/settings/&lt;module&gt;.json ("enabled"); a mod with no settings
/// file starts disabled in-game. On install we write enabled:true (Standard
/// mods) so a fresh install is actually on at first launch.
/// </summary>
public sealed class InstallEngine
{
    public const string DisabledFolderName = ".disabled";
    public const string LegacyDisabledFolderName = "disabled";
    public const string DisabledSuffix = ".disabled";

    private readonly AppPaths _paths;

    public InstallEngine(AppPaths paths) => _paths = paths;

    /// <summary>
    /// Installs a downloaded package for <paramref name="entry"/>. If the mod
    /// is already installed, its current files are backed up first (this is
    /// also the update path).
    /// </summary>
    public InstallResult Install(
        GameDefinition game,
        string installRoot,
        ModEntry entry,
        string downloadedFilePath,
        InstalledMod? existing)
    {
        var warnings = new List<string>();
        try
        {
            var plan = ModPackageInspector.Inspect(downloadedFilePath);
            warnings.AddRange(plan.Notes);

            var sdkMods = game.SdkModsPath(installRoot);
            Directory.CreateDirectory(sdkMods);

            string? backupDir = null;
            if (existing is not null)
                backupDir = BackupInstalled(game, installRoot, existing);

            List<string> installedFiles;
            if (plan.IsHybrid)
            {
                installedFiles = ExtractHybrid(downloadedFilePath, installRoot, ref backupDir, game, entry);
            }
            else if (plan.Kind == InstalledKind.SdkModFile)
            {
                var dest = Path.Combine(sdkMods, plan.ModFolderOrFileName);
                ExtractSdkMod(downloadedFilePath, plan, dest);
                installedFiles = new List<string> { Path.Combine(game.SdkModsFolderName, plan.ModFolderOrFileName) };
            }
            else
            {
                var destDir = Path.Combine(sdkMods, plan.ModFolderOrFileName);
                if (Directory.Exists(destDir))
                {
                    backupDir ??= _paths.BackupDirectoryFor(game.Id.ToString(), entry.Id);
                    Directory.CreateDirectory(backupDir);
                    MoveDirectory(destDir, Path.Combine(backupDir, plan.ModFolderOrFileName));
                    warnings.Add("An existing folder with the same name was backed up before installing.");
                }
                var relative = ExtractFolderMod(downloadedFilePath, plan, destDir);
                installedFiles = relative.Select(r => Path.Combine(game.SdkModsFolderName, r)).ToList();
            }

            var version = plan.Info?.Version ?? entry.VersionText;
            var record = new InstalledMod(
                ModId: entry.Id,
                Name: plan.Info?.Name ?? entry.Name,
                VersionText: version,
                Kind: plan.Kind,
                RelativePath: plan.ModFolderOrFileName,
                Files: installedFiles,
                SourceUrl: entry.DownloadUrl,
                InstalledAt: DateTimeOffset.Now,
                Enabled: true);

            if (!entry.IsLibrary && !(plan.Info?.IsLibrary ?? false))
                WriteInGameEnabled(game, installRoot, plan.ModuleName, enabled: true);

            var verb = existing is null ? "Installed" : "Updated";
            return new InstallResult(true,
                $"{verb} {record.Name} {version} for {game.DisplayName}. It'll be active next time you launch the game.",
                record, backupDir, warnings);
        }
        catch (Exception ex)
        {
            return new InstallResult(false,
                $"Couldn't install {entry.Name}: {ex.Message}",
                null, null, warnings);
        }
    }

    /// <summary>Enables or disables an installed mod without deleting anything.</summary>
    public InstallResult SetEnabled(GameDefinition game, string installRoot, InstalledMod mod, bool enabled)
    {
        try
        {
            var sdkMods = game.SdkModsPath(installRoot);
            var current = Path.Combine(sdkMods, mod.RelativePath);

            if (mod.Kind == InstalledKind.SdkModFile)
            {
                var disabledPath = current + DisabledSuffix;
                if (enabled)
                {
                    if (File.Exists(current)) return Ok(mod with { Enabled = true }, $"{mod.Name} is already enabled.");
                    if (!File.Exists(disabledPath)) return Fail($"{mod.Name}'s file wasn't found in sdk_mods. It may have been moved outside the manager.");
                    File.Move(disabledPath, current);
                }
                else
                {
                    if (File.Exists(disabledPath)) return Ok(mod with { Enabled = false }, $"{mod.Name} is already disabled.");
                    if (!File.Exists(current)) return Fail($"{mod.Name}'s file wasn't found in sdk_mods. It may have been moved outside the manager.");
                    File.Move(current, disabledPath);
                }
            }
            else
            {
                var disabledDir = Path.Combine(sdkMods, DisabledFolderName);
                var disabledPath = Path.Combine(disabledDir, mod.RelativePath);
                var legacyDisabledPath = Path.Combine(sdkMods, LegacyDisabledFolderName, mod.RelativePath);
                if (enabled)
                {
                    if (Directory.Exists(current)) return Ok(mod with { Enabled = true }, $"{mod.Name} is already enabled.");
                    var source = Directory.Exists(disabledPath) ? disabledPath
                        : Directory.Exists(legacyDisabledPath) ? legacyDisabledPath
                        : null;
                    if (source is null) return Fail($"{mod.Name}'s folder wasn't found in sdk_mods. It may have been moved outside the manager.");
                    Directory.CreateDirectory(sdkMods);
                    Directory.Move(source, current);
                }
                else
                {
                    if (Directory.Exists(disabledPath)) return Ok(mod with { Enabled = false }, $"{mod.Name} is already disabled.");
                    if (!Directory.Exists(current)) return Fail($"{mod.Name}'s folder wasn't found in sdk_mods. It may have been moved outside the manager.");
                    Directory.CreateDirectory(disabledDir);
                    Directory.Move(current, disabledPath);
                }
            }

            return Ok(mod with { Enabled = enabled },
                enabled ? $"{mod.Name} enabled." : $"{mod.Name} disabled. It stays on disk, the game just won't load it.");
        }
        catch (Exception ex)
        {
            return Fail($"Couldn't {(enabled ? "enable" : "disable")} {mod.Name}: {ex.Message}");
        }
    }

    /// <summary>Uninstalls by moving the mod's files (and its in-game settings) into the backup area.</summary>
    public InstallResult Uninstall(GameDefinition game, string installRoot, InstalledMod mod)
    {
        try
        {
            var backupDir = BackupInstalled(game, installRoot, mod, move: true);
            return new InstallResult(true,
                $"Removed {mod.Name} from {game.DisplayName}. Its files were moved to your backups, not deleted.",
                null, backupDir, Array.Empty<string>());
        }
        catch (Exception ex)
        {
            return Fail($"Couldn't uninstall {mod.Name}: {ex.Message}");
        }
    }

    /// <summary>Copies (or moves) an installed mod's files into a fresh backup directory.</summary>
    public string BackupInstalled(GameDefinition game, string installRoot, InstalledMod mod, bool move = false)
    {
        var backupDir = _paths.BackupDirectoryFor(game.Id.ToString(), mod.ModId);
        Directory.CreateDirectory(backupDir);

        // Files are game-root-relative; fall back to the sdk_mods entry for
        // records created before file tracking (adopted mods).
        var relativeFiles = mod.Files.Count > 0
            ? mod.Files
            : new[] { Path.Combine(game.SdkModsFolderName, mod.RelativePath) };

        foreach (var relative in relativeFiles)
        {
            foreach (var candidate in Candidates(game, installRoot, mod, relative))
            {
                var dest = Path.Combine(backupDir, relative);
                if (File.Exists(candidate))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    if (move) File.Move(candidate, dest, overwrite: true);
                    else File.Copy(candidate, dest, overwrite: true);
                }
                else if (Directory.Exists(candidate))
                {
                    if (move) MoveDirectory(candidate, dest);
                    else CopyDirectory(candidate, dest);
                }
            }
        }

        // The in-game settings file travels with the mod.
        var moduleName = ModuleNameOf(mod);
        var settingsPath = SettingsPath(game, installRoot, moduleName);
        if (File.Exists(settingsPath))
        {
            var dest = Path.Combine(backupDir, game.SdkModsFolderName, "settings", moduleName + ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (move) File.Move(settingsPath, dest, overwrite: true);
            else File.Copy(settingsPath, dest, overwrite: true);
        }

        return backupDir;
    }

    private static IEnumerable<string> Candidates(GameDefinition game, string installRoot, InstalledMod mod, string relative)
    {
        yield return Path.Combine(installRoot, relative);
        if (mod.Kind == InstalledKind.SdkModFile)
        {
            yield return Path.Combine(installRoot, relative + DisabledSuffix);
        }
        else
        {
            // Folder mods may currently live under .disabled/ (or legacy disabled/).
            var folderRelative = Path.Combine(game.SdkModsFolderName, mod.RelativePath);
            if (relative.StartsWith(folderRelative, StringComparison.OrdinalIgnoreCase))
            {
                var tail = relative[folderRelative.Length..].TrimStart(Path.DirectorySeparatorChar);
                yield return Path.Combine(installRoot, game.SdkModsFolderName, DisabledFolderName, mod.RelativePath, tail);
                yield return Path.Combine(installRoot, game.SdkModsFolderName, LegacyDisabledFolderName, mod.RelativePath, tail);
            }
        }
    }

    internal static string ModuleNameOf(InstalledMod mod)
        => mod.Kind == InstalledKind.SdkModFile
            ? Path.GetFileNameWithoutExtension(mod.RelativePath)
            : mod.RelativePath;

    internal static string SettingsPath(GameDefinition game, string installRoot, string moduleName)
        => Path.Combine(game.SdkModsPath(installRoot), "settings", moduleName + ".json");

    /// <summary>
    /// Writes the in-game "enabled" flag for a mod, preserving any options
    /// and keybinds the in-game menu already saved. Safe while the game is
    /// closed; the game reads it at startup.
    /// </summary>
    public static void WriteInGameEnabled(GameDefinition game, string installRoot, string moduleName, bool enabled)
    {
        try
        {
            var path = SettingsPath(game, installRoot, moduleName);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var root = new Dictionary<string, JsonElement>();
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        root[prop.Name] = prop.Value.Clone();
            }
            root["enabled"] = JsonDocument.Parse(enabled ? "true" : "false").RootElement.Clone();
            File.WriteAllText(path, JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Best effort: the mod still installs; the user can enable it in-game.
        }
    }

    /// <summary>Reads the in-game enabled flag, or null when no settings file exists.</summary>
    public static bool? ReadInGameEnabled(GameDefinition game, string installRoot, string moduleName)
    {
        try
        {
            var path = SettingsPath(game, installRoot, moduleName);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("enabled", out var v))
                return v.ValueKind == JsonValueKind.True;
            return null;
        }
        catch { return null; }
    }

    private static void ExtractSdkMod(string downloadedFilePath, PackagePlan plan, string dest)
    {
        if (plan.SdkModEntryPath is null)
        {
            File.Copy(downloadedFilePath, dest, overwrite: true);
            return;
        }
        using var archive = ZipFile.OpenRead(downloadedFilePath);
        var entry = archive.Entries.First(e =>
            e.FullName.Replace('\\', '/').TrimStart('/') == plan.SdkModEntryPath);
        entry.ExtractToFile(dest, overwrite: true);
    }

    private static List<string> ExtractFolderMod(string downloadedFilePath, PackagePlan plan, string destDir)
    {
        Directory.CreateDirectory(destDir);
        var installed = new List<string>();
        using var archive = ZipFile.OpenRead(downloadedFilePath);
        var strip = plan.StripPrefix ?? string.Empty;
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (!normalized.StartsWith(strip, StringComparison.OrdinalIgnoreCase)) continue;
            var relative = normalized[strip.Length..];
            if (relative.Length == 0) continue;

            var dest = Path.GetFullPath(Path.Combine(destDir, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(Path.GetFullPath(destDir), StringComparison.OrdinalIgnoreCase))
                continue; // zip-slip guard
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
            installed.Add(Path.Combine(plan.ModFolderOrFileName, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        return installed;
    }

    /// <summary>Hybrid zips merge-extract into the game root; overwritten files are backed up.</summary>
    private List<string> ExtractHybrid(
        string downloadedFilePath,
        string installRoot,
        ref string? backupDir,
        GameDefinition game,
        ModEntry entry)
    {
        var installed = new List<string>();
        var rootFull = Path.GetFullPath(installRoot);
        using var archive = ZipFile.OpenRead(downloadedFilePath);
        foreach (var zipEntry in archive.Entries)
        {
            var normalized = zipEntry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrEmpty(zipEntry.Name)) continue;
            var dest = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard

            if (File.Exists(dest))
            {
                backupDir ??= _paths.BackupDirectoryFor(game.Id.ToString(), entry.Id);
                var backupDest = Path.Combine(backupDir, normalized.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(backupDest)!);
                File.Copy(dest, backupDest, overwrite: true);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            zipEntry.ExtractToFile(dest, overwrite: true);
            installed.Add(normalized.Replace('/', Path.DirectorySeparatorChar));
        }
        return installed;
    }

    internal static void MoveDirectory(string source, string dest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        try
        {
            Directory.Move(source, dest);
        }
        catch (IOException)
        {
            CopyDirectory(source, dest);
            Directory.Delete(source, recursive: true);
        }
    }

    internal static void CopyDirectory(string source, string dest)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(dest, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static InstallResult Ok(InstalledMod record, string message)
        => new(true, message, record, null, Array.Empty<string>());

    private static InstallResult Fail(string message)
        => new(false, message, null, null, Array.Empty<string>());
}
