using TJModManager.Core.Catalog;
using TJModManager.Core.Dependencies;
using TJModManager.Core.Detection;
using TJModManager.Core.Games;
using TJModManager.Core.Install;
using TJModManager.Core.Net;
using TJModManager.Core.Sdk;
using TJModManager.Core.State;
using TJModManager.Core.Updates;

namespace TJModManager.Core;

/// <summary>Progress + status callback shape used across long operations.</summary>
public sealed record OperationProgress(string Stage, double? Fraction);

/// <summary>Combined result of installing a mod and its dependencies.</summary>
public sealed record ModInstallOutcome(
    bool Success,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Warnings);

/// <summary>
/// The facade the UI talks to. Owns state, detection, catalog, SDK and
/// install operations. Every method returns plain-language outcomes;
/// failures are messages with a next step, never raw exceptions.
/// </summary>
public sealed class ModManagerService
{
    private readonly AppPaths _paths;
    private readonly StateStore _stateStore;
    private readonly GameDetector _detector;
    private readonly ICatalogSource _catalogSource;
    private readonly Downloader _downloader;
    private readonly InstallEngine _installer;
    private readonly SdkManager _sdkManager;

    public AppState State { get; private set; }
    public CatalogSnapshot? Catalog { get; private set; }
    public IReadOnlyDictionary<GameId, DetectedGame> Games { get; private set; } =
        new Dictionary<GameId, DetectedGame>();

    public ModManagerService(
        AppPaths paths,
        IDetectionEnvironment detectionEnvironment,
        ICatalogSource catalogSource,
        Downloader? downloader = null)
    {
        _paths = paths;
        _paths.EnsureCreated();
        _stateStore = new StateStore(paths);
        State = _stateStore.Load();
        _detector = new GameDetector(detectionEnvironment);
        _catalogSource = catalogSource;
        _downloader = downloader ?? new Downloader();
        _installer = new InstallEngine(paths);
        _sdkManager = new SdkManager(_downloader, paths);
    }

    public void SaveState() => _stateStore.Save(State);

    /// <summary>Re-runs game detection for all five games.</summary>
    public IReadOnlyDictionary<GameId, DetectedGame> RefreshGames()
    {
        var map = new Dictionary<GameId, DetectedGame>();
        foreach (var game in GameCatalog.All)
            map[game.Id] = _detector.Detect(game, State.Settings.ManualPathFor(game.Id));
        Games = map;
        return map;
    }

    public async Task<CatalogSnapshot> RefreshCatalogAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        Catalog = await _catalogSource.LoadAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return Catalog;
    }

    public DetectedGame Game(GameId id) => Games[id];

    public Task<SdkStatus> GetSdkStatusAsync(GameId id, CancellationToken cancellationToken = default)
    {
        var detected = Games[id];
        if (!detected.Found)
            return Task.FromResult(new SdkStatus(false, null, null, false,
                $"{detected.Game.DisplayName} isn't installed (or wasn't found), so there's no SDK to manage yet."));
        return _sdkManager.GetStatusAsync(detected.Game, detected.InstallRoot!, State.SdkVersionFor(id), cancellationToken);
    }

    public async Task<(bool Success, string Message)> InstallSdkAsync(
        GameId id,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var detected = Games[id];
        if (!detected.Found)
            return (false, $"{detected.Game.DisplayName} wasn't found. Install the game or set its path in Settings, then try again.");

        progress?.Report(new OperationProgress("Downloading SDK…", 0));
        var (success, message, version, _) = await _sdkManager.InstallOrUpdateAsync(
            detected.Game, detected.InstallRoot!,
            progress is null ? null : new Progress<double>(f => progress.Report(new OperationProgress("Downloading SDK…", f))),
            cancellationToken).ConfigureAwait(false);

        if (success && version is not null)
        {
            State.SdkVersions[id.ToString()] = version;
            SaveState();
            RefreshGames();
        }
        return (success, message);
    }

    /// <summary>
    /// Installs a mod and its dependency closure. Already-installed
    /// dependencies at the latest version are skipped; outdated ones update.
    /// </summary>
    public async Task<ModInstallOutcome> InstallModAsync(
        GameId gameId,
        ModEntry entry,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var messages = new List<string>();
        var warnings = new List<string>();
        var detected = Games[gameId];
        if (!detected.Found)
            return new ModInstallOutcome(false,
                new[] { $"{detected.Game.DisplayName} wasn't found, so there's nowhere to install {entry.Name}. Install the game or set its path in Settings." },
                warnings);
        if (Catalog is null)
            return new ModInstallOutcome(false,
                new[] { "The mod catalog hasn't loaded yet. Refresh the catalog and try again." }, warnings);

        var resolution = DependencyResolver.Resolve(entry, Catalog.ById, gameId);
        foreach (var missing in resolution.MissingDependencyIds)
            warnings.Add($"Dependency '{missing}' isn't in the catalog for {detected.Game.DisplayName}. {entry.Name} may not work fully without it — installing anyway.");
        warnings.AddRange(resolution.CycleWarnings);

        var installed = State.InstalledFor(gameId);
        var allOk = true;
        foreach (var mod in resolution.InstallOrder)
        {
            cancellationToken.ThrowIfCancellationRequested();
            installed.TryGetValue(mod.Id, out var existing);
            if (existing is not null &&
                Versioning.ModVersion.Parse(existing.VersionText) >= Versioning.ModVersion.Parse(mod.VersionText) &&
                !string.IsNullOrWhiteSpace(existing.VersionText))
            {
                messages.Add($"{mod.Name} {existing.VersionText} is already installed and current.");
                continue;
            }

            if (mod.ManualDownload)
            {
                allOk = false;
                messages.Add($"{mod.Name} can't be downloaded automatically (its download isn't a direct .sdkmod/.zip). Open its page, download it, drop it into the game's sdk_mods folder, then hit Refresh on the Installed tab — the manager will pick it up.");
                continue;
            }
            if (mod.UsesNativeModules)
                warnings.Add($"{mod.Name} uses native code modules. Only install it if you trust its author — native code runs with the same access as the game itself.");

            progress?.Report(new OperationProgress($"Downloading {mod.Name}…", 0));
            var downloadPath = Path.Combine(_paths.DownloadsDirectory,
                $"{mod.Id}-{SanitizeFileName(mod.VersionText)}{ExtensionFor(mod.DownloadUrl)}");
            try
            {
                await _downloader.DownloadAsync(mod.DownloadUrl, downloadPath,
                    progress is null ? null : new Progress<double>(f => progress.Report(new OperationProgress($"Downloading {mod.Name}…", f))),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                allOk = false;
                messages.Add($"Couldn't download {mod.Name}: {ex.Message} Check your connection and try again.");
                continue;
            }

            progress?.Report(new OperationProgress($"Installing {mod.Name}…", null));
            var result = _installer.Install(detected.Game, detected.InstallRoot!, mod, downloadPath, existing);
            messages.Add(result.Message);
            warnings.AddRange(result.Warnings);
            if (result.Success && result.Record is not null)
            {
                State.SetInstalled(gameId, result.Record);
                SaveState();
            }
            else
            {
                allOk = false;
            }
        }

        return new ModInstallOutcome(allOk, messages, warnings);
    }

    public (bool Success, string Message) SetModEnabled(GameId gameId, string modId, bool enabled)
    {
        var detected = Games[gameId];
        if (!detected.Found)
            return (false, $"{detected.Game.DisplayName} wasn't found.");
        if (!State.InstalledFor(gameId).TryGetValue(modId, out var mod))
            return (false, "That mod isn't in the manager's records. Refresh the Installed list to adopt mods found on disk.");

        var result = _installer.SetEnabled(detected.Game, detected.InstallRoot!, mod, enabled);
        if (result.Success && result.Record is not null)
        {
            State.SetInstalled(gameId, result.Record);
            SaveState();
        }
        return (result.Success, result.Message);
    }

    public (bool Success, string Message) UninstallMod(GameId gameId, string modId)
    {
        var detected = Games[gameId];
        if (!detected.Found)
            return (false, $"{detected.Game.DisplayName} wasn't found.");
        if (!State.InstalledFor(gameId).TryGetValue(modId, out var mod))
            return (false, "That mod isn't in the manager's records.");

        var result = _installer.Uninstall(detected.Game, detected.InstallRoot!, mod);
        if (result.Success)
        {
            State.RemoveInstalled(gameId, modId);
            SaveState();
        }
        return (result.Success, result.Message);
    }

    /// <summary>Names of installed mods that depend on the given mod (for uninstall warnings).</summary>
    public IReadOnlyList<string> DependentsOf(GameId gameId, string modId)
    {
        if (Catalog is null) return Array.Empty<string>();
        var installed = State.InstalledFor(gameId);
        var names = new List<string>();
        foreach (var other in installed.Values)
        {
            if (other.ModId == modId) continue;
            var entry = Catalog.ById(other.ModId);
            if (entry is not null &&
                entry.DependencyIds.Contains(modId, StringComparer.OrdinalIgnoreCase))
                names.Add(other.Name);
        }
        return names;
    }

    /// <summary>
    /// Adopts mods found on disk that the manager doesn't know about yet,
    /// matching them to catalog entries when possible. Returns how many
    /// were newly adopted.
    /// </summary>
    public int AdoptDiskMods(GameId gameId)
    {
        var detected = Games[gameId];
        if (!detected.Found) return 0;

        var adopted = 0;
        var known = State.InstalledFor(gameId);
        foreach (var disk in DiskScanner.Scan(detected.Game, detected.InstallRoot!))
        {
            var match = Catalog is null ? null : DiskScanner.MatchCatalog(disk, Catalog);
            var id = match?.Id ?? ("disk-" + BlSdkCatalogSource.Slugify(disk.Name ?? disk.RelativePath));
            if (known.ContainsKey(id)) continue;

            State.SetInstalled(gameId, new InstalledMod(
                ModId: id,
                Name: match?.Name ?? disk.Name ?? disk.RelativePath,
                VersionText: disk.Version ?? match?.VersionText ?? string.Empty,
                Kind: disk.Kind,
                RelativePath: disk.RelativePath,
                Files: new[] { Path.Combine(detected.Game.SdkModsFolderName, disk.RelativePath) },
                SourceUrl: match?.DownloadUrl ?? string.Empty,
                InstalledAt: DateTimeOffset.Now,
                Enabled: disk.Enabled));
            adopted++;
        }
        if (adopted > 0) SaveState();
        return adopted;
    }

    public IReadOnlyList<ModUpdate> FindUpdates(GameId gameId)
        => Catalog is null
            ? Array.Empty<ModUpdate>()
            : UpdateChecker.FindUpdates(gameId, State.InstalledFor(gameId), Catalog);

    public async Task<ModInstallOutcome> UpdateAllAsync(
        GameId gameId,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var updates = FindUpdates(gameId);
        if (updates.Count == 0)
            return new ModInstallOutcome(true,
                new[] { $"Everything for {Games[gameId].Game.DisplayName} is already up to date." },
                Array.Empty<string>());

        var messages = new List<string>();
        var warnings = new List<string>();
        var allOk = true;
        foreach (var update in updates)
        {
            var outcome = await InstallModAsync(gameId, update.Latest, progress, cancellationToken).ConfigureAwait(false);
            messages.AddRange(outcome.Messages);
            warnings.AddRange(outcome.Warnings);
            allOk &= outcome.Success;
        }
        return new ModInstallOutcome(allOk, messages, warnings);
    }

    private static string ExtensionFor(string url)
    {
        var path = url.Split('?')[0];
        if (path.EndsWith(".sdkmod", StringComparison.OrdinalIgnoreCase)) return ".sdkmod";
        return ".zip";
    }

    private static string SanitizeFileName(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value.Length == 0 ? "latest" : value;
    }
}
