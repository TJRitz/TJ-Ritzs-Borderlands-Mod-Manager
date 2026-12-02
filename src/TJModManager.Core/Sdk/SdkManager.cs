using System.IO.Compression;
using TJModManager.Core.Games;
using TJModManager.Core.GitHub;
using TJModManager.Core.Install;
using TJModManager.Core.Net;
using TJModManager.Core.State;
using TJModManager.Core.Versioning;

namespace TJModManager.Core.Sdk;

/// <summary>SDK presence/version status for one game.</summary>
public sealed record SdkStatus(
    bool Present,
    string? InstalledVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string Message);

/// <summary>Where an SDK's releases live and which asset fits which game.</summary>
public sealed record SdkSource(string Owner, string Repo, Func<GameDefinition, ReleaseAsset?, ReleaseAsset?> PickAsset);

/// <summary>
/// Installs/updates the Willow2 and Oak SDKs from their official GitHub
/// releases. Installing extracts the release zip into the game root
/// (merge), backing up any file it overwrites.
/// </summary>
public sealed class SdkManager
{
    private readonly Downloader _downloader;
    private readonly GitHubReleasesClient _github;
    private readonly AppPaths _paths;

    public SdkManager(Downloader downloader, AppPaths paths)
    {
        _downloader = downloader;
        _github = new GitHubReleasesClient(downloader);
        _paths = paths;
    }

    public static SdkSource SourceFor(SdkKind kind) => kind switch
    {
        SdkKind.Willow2 => new SdkSource("bl-sdk", "willow2-mod-manager",
            (_, asset) => asset),
        SdkKind.Oak => new SdkSource("bl-sdk", "oak-mod-manager",
            (_, asset) => asset),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Picks the release asset for a game from a release's asset list.</summary>
    public static ReleaseAsset? PickAsset(GameDefinition game, GitHubRelease release)
    {
        var zips = release.Assets
            .Where(a => a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (zips.Count == 0) return null;

        if (game.Sdk == SdkKind.Oak)
        {
            var needle = game.Id == GameId.Borderlands3 ? "bl3" : "wl";
            var match = zips.FirstOrDefault(a =>
                a.Name.Contains(needle, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        // Willow2 ships one download covering BL2/TPS/AoDK; Oak fallback: first zip.
        return zips[0];
    }

    public async Task<SdkStatus> GetStatusAsync(
        GameDefinition game,
        string installRoot,
        string? knownInstalledVersion,
        CancellationToken cancellationToken = default)
    {
        var present = game.SdkMarkerRelativePaths.Any(rel =>
            File.Exists(Path.Combine(installRoot, rel)));

        // The SDK stamps its own version into Plugins/unrealsdk.toml
        // ([mod_manager] display_version) — trust that over our bookkeeping.
        var installedVersion = ReadInstalledSdkVersion(game, installRoot) ?? knownInstalledVersion;

        string? latest = null;
        var updateAvailable = false;
        var message = present ? "SDK installed." : "SDK not installed yet.";
        try
        {
            var source = SourceFor(game.Sdk);
            var release = await _github.GetLatestReleaseAsync(source.Owner, source.Repo, cancellationToken)
                .ConfigureAwait(false);
            if (release is not null)
            {
                latest = release.TagName.TrimStart('v', 'V');
                if (present && installedVersion is not null)
                {
                    updateAvailable = ModVersion.Parse(latest) > ModVersion.Parse(installedVersion);
                    message = updateAvailable
                        ? $"SDK update available: {installedVersion} → {latest}."
                        : $"SDK installed ({installedVersion}, up to date).";
                }
                else if (present)
                {
                    message = $"SDK installed (version unknown — latest is {latest}). Updating once lets the manager track it.";
                }
                else
                {
                    message = $"SDK not installed. Latest version: {latest}.";
                }
            }
        }
        catch (Exception ex)
        {
            message += $" (Couldn't check for the latest SDK version: {ex.Message})";
        }

        return new SdkStatus(present, installedVersion, latest, updateAvailable, message);
    }

    /// <summary>
    /// Reads the installed SDK version from Plugins/unrealsdk.toml
    /// ([mod_manager] display_version, e.g. "3.8 (9097107f)"), or null when
    /// the file/key is missing.
    /// </summary>
    public static string? ReadInstalledSdkVersion(GameDefinition game, string installRoot)
    {
        var candidates = game.Sdk == SdkKind.Willow2
            ? new[] { Path.Combine("Binaries", "Win32", "Plugins", "unrealsdk.toml") }
            : new[] { Path.Combine("OakGame", "Binaries", "Win64", "Plugins", "unrealsdk.toml") };
        foreach (var relative in candidates)
        {
            try
            {
                var path = Path.Combine(installRoot, relative);
                if (!File.Exists(path)) continue;
                var toml = Parsing.MiniToml.Parse(File.ReadAllText(path));
                var display = Parsing.MiniToml.GetString(
                    Parsing.MiniToml.GetTable(toml, "mod_manager"), "display_version");
                if (string.IsNullOrWhiteSpace(display)) continue;
                var paren = display.IndexOf('(');
                return (paren > 0 ? display[..paren] : display).Trim();
            }
            catch { /* fall through to the next candidate / null */ }
        }
        return null;
    }

    /// <summary>Downloads and installs (or updates) the SDK. Returns the installed version on success.</summary>
    public async Task<(bool Success, string Message, string? Version, string? BackupDirectory)> InstallOrUpdateAsync(
        GameDefinition game,
        string installRoot,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var source = SourceFor(game.Sdk);
            var release = await _github.GetLatestReleaseAsync(source.Owner, source.Repo, cancellationToken)
                .ConfigureAwait(false);
            if (release is null)
                return (false, "Couldn't find an SDK release to download. Check your connection and try again.", null, null);

            var asset = PickAsset(game, release);
            if (asset is null)
                return (false, $"The latest SDK release ({release.TagName}) has no downloadable zip for {game.DisplayName}.", null, null);

            _paths.EnsureCreated();
            var downloadPath = Path.Combine(_paths.DownloadsDirectory, asset.Name);
            await _downloader.DownloadAsync(asset.DownloadUrl, downloadPath, progress, cancellationToken)
                .ConfigureAwait(false);

            var backupDir = _paths.BackupDirectoryFor(game.Id.ToString(), "__sdk__");
            var overwritten = ExtractIntoGameRoot(downloadPath, installRoot, backupDir);

            var version = release.TagName.TrimStart('v', 'V');
            var message = overwritten > 0
                ? $"SDK {version} installed for {game.DisplayName}. {overwritten} existing file(s) were backed up first."
                : $"SDK {version} installed for {game.DisplayName}.";
            return (true, message, version, overwritten > 0 ? backupDir : null);
        }
        catch (Exception ex)
        {
            return (false, $"SDK install failed: {ex.Message} Your game files were left as they were, apart from any backup noted.", null, null);
        }
    }

    /// <summary>
    /// Extracts an SDK zip into the game root. Backs up overwritten files.
    /// Strips a single wrapper folder when the zip's contents clearly sit
    /// under one (and that folder isn't a real game folder).
    /// Returns the number of overwritten files.
    /// </summary>
    internal static int ExtractIntoGameRoot(string zipPath, string installRoot, string backupDir)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var fileEntries = archive.Entries
            .Where(e => !string.IsNullOrEmpty(e.Name))
            .Select(e => (Entry: e, Normalized: e.FullName.Replace('\\', '/').TrimStart('/')))
            .ToList();

        var knownRoots = new[] { "OakGame", "Binaries", "sdk_mods", "WillowGame" };
        var prefix = string.Empty;
        var tops = fileEntries.Select(x => TopSegment(x.Normalized)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (tops.Count == 1 && fileEntries.All(x => x.Normalized.Contains('/')) &&
            !knownRoots.Contains(tops[0], StringComparer.OrdinalIgnoreCase))
        {
            prefix = tops[0] + "/";
        }

        var overwritten = 0;
        var rootFull = Path.GetFullPath(installRoot);
        foreach (var (entry, normalized) in fileEntries)
        {
            var relative = normalized[prefix.Length..];
            if (relative.Length == 0) continue;
            var dest = Path.GetFullPath(Path.Combine(rootFull, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // zip-slip guard

            if (File.Exists(dest))
            {
                var backupDest = Path.Combine(backupDir, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(backupDest)!);
                File.Copy(dest, backupDest, overwrite: true);
                overwritten++;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
        return overwritten;
    }

    private static string TopSegment(string path)
    {
        var slash = path.IndexOf('/');
        return slash < 0 ? path : path[..slash];
    }
}
