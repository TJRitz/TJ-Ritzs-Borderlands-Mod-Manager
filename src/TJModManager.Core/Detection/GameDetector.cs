using TJModManager.Core.Games;

namespace TJModManager.Core.Detection;

/// <summary>Where a detected install came from.</summary>
public enum InstallSource
{
    NotFound,
    Steam,
    Epic,
    Manual,
}

/// <summary>Detection result for one game.</summary>
public sealed record DetectedGame(
    GameDefinition Game,
    InstallSource Source,
    string? InstallRoot,
    bool ExeVerified,
    bool SdkPresent,
    string? Note)
{
    public bool Found => Source != InstallSource.NotFound && InstallRoot is not null;
}

/// <summary>
/// Filesystem + registry access the detector needs. Abstracted so detection
/// logic is unit-testable off Windows.
/// </summary>
public interface IDetectionEnvironment
{
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string? ReadTextFile(string path);
    IEnumerable<string> ListFiles(string directory, string pattern);

    /// <summary>Steam install root (e.g. C:\Program Files (x86)\Steam), or null.</summary>
    string? SteamRoot { get; }

    /// <summary>Epic manifests directory, or null.</summary>
    string? EpicManifestsDirectory { get; }
}

/// <summary>Detects game installs via manual override → Steam → Epic.</summary>
public sealed class GameDetector
{
    private readonly IDetectionEnvironment _env;

    public GameDetector(IDetectionEnvironment env) => _env = env;

    public DetectedGame Detect(GameDefinition game, string? manualOverride)
    {
        if (!string.IsNullOrWhiteSpace(manualOverride))
        {
            var root = manualOverride.Trim().TrimEnd('\\');
            if (_env.DirectoryExists(root))
                return Build(game, InstallSource.Manual, root, note: "Manual path");
            return Build(game, InstallSource.NotFound, null,
                note: $"Manual path not found: {root}");
        }

        var steam = DetectSteam(game);
        if (steam is not null) return steam;

        var epic = DetectEpic(game);
        if (epic is not null) return epic;

        return Build(game, InstallSource.NotFound, null,
            note: "Not found in Steam or Epic libraries. Set a manual path in Settings if it's installed elsewhere.");
    }

    private DetectedGame? DetectSteam(GameDefinition game)
    {
        var steamRoot = _env.SteamRoot;
        if (string.IsNullOrWhiteSpace(steamRoot)) return null;

        var libraries = new List<string> { steamRoot };
        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        var vdf = _env.ReadTextFile(vdfPath);
        if (vdf is not null)
            libraries.AddRange(SteamLibraries.ParseLibraryFolders(vdf));

        var install = SteamLibraries.FindInstall(libraries, game.SteamFolderName, game.SteamAppId,
            p => _env.FileExists(p) || _env.DirectoryExists(p),
            p => _env.ReadTextFile(p));
        return install is null ? null : Build(game, InstallSource.Steam, install, note: "Steam");
    }

    private DetectedGame? DetectEpic(GameDefinition game)
    {
        var dir = _env.EpicManifestsDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !_env.DirectoryExists(dir)) return null;

        var installs = new List<EpicInstall>();
        foreach (var file in _env.ListFiles(dir, "*.item"))
        {
            var json = _env.ReadTextFile(file);
            if (json is null) continue;
            var parsed = EpicManifests.ParseManifest(json);
            if (parsed is not null) installs.Add(parsed);
        }

        var match = EpicManifests.Find(installs, game.EpicAppNameHint);
        if (match is null || !_env.DirectoryExists(match.InstallLocation)) return null;
        return Build(game, InstallSource.Epic, match.InstallLocation, note: "Epic Games");
    }

    private DetectedGame Build(GameDefinition game, InstallSource source, string? root, string? note)
    {
        var exeVerified = false;
        var sdkPresent = false;
        if (root is not null)
        {
            exeVerified = game.ExeRelativePaths.Any(rel => _env.FileExists(Path.Combine(root, rel)));
            sdkPresent = game.SdkMarkerRelativePaths.Any(rel => _env.FileExists(Path.Combine(root, rel)));
            if (!exeVerified)
                note = (note is null ? "" : note + " — ") +
                       "folder found but the game exe wasn't where expected; double-check this is the right install.";
        }
        return new DetectedGame(game, source, root, exeVerified, sdkPresent, note);
    }
}
