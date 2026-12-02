namespace TJModManager.Core.Detection;

/// <summary>Reads Steam's libraryfolders.vdf into a list of library root paths.</summary>
public static class SteamLibraries
{
    /// <summary>
    /// Parses libraryfolders.vdf content (both the modern format with a
    /// "libraryfolders" root of numbered entries and the legacy flat format)
    /// and returns every library root path found, de-duplicated.
    /// </summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdfText)
    {
        var paths = new List<string>();
        try
        {
            var root = KeyValuesParser.Parse(vdfText);
            var folders = KeyValuesParser.GetBlock(root, "libraryfolders") ?? root;

            foreach (var (key, value) in folders)
            {
                if (value is Dictionary<string, object> entry)
                {
                    var path = KeyValuesParser.GetString(entry, "path");
                    if (!string.IsNullOrWhiteSpace(path))
                        paths.Add(Normalize(path));
                }
                else if (value is string s && int.TryParse(key, out _))
                {
                    // Legacy format: "1" "D:\\SteamLibrary"
                    paths.Add(Normalize(s));
                }
            }
        }
        catch
        {
            // Graceful degradation: return what we have (possibly empty).
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');

    /// <summary>
    /// Given library roots and a game's Steam folder name + app id, returns the
    /// install root if the game is present. Prefers the appmanifest's
    /// "installdir" (the authoritative folder name — e.g. AoDK installs into
    /// "Pawpaw"), falling back to the expected folder name.
    /// </summary>
    public static string? FindInstall(
        IEnumerable<string> libraryRoots,
        string steamFolderName,
        string steamAppId,
        Func<string, bool> exists,
        Func<string, string?>? readText = null)
    {
        foreach (var library in libraryRoots)
        {
            var steamapps = Path.Combine(library, "steamapps");
            var manifest = Path.Combine(steamapps, $"appmanifest_{steamAppId}.acf");
            if (exists(manifest))
            {
                var installDir = steamFolderName;
                var manifestText = readText?.Invoke(manifest);
                if (manifestText is not null)
                {
                    var parsed = KeyValuesParser.Parse(manifestText);
                    var appState = KeyValuesParser.GetBlock(parsed, "AppState") ?? parsed;
                    var fromManifest = KeyValuesParser.GetString(appState, "installdir");
                    if (!string.IsNullOrWhiteSpace(fromManifest))
                        installDir = fromManifest;
                }
                var gameDir = Path.Combine(steamapps, "common", installDir);
                if (exists(gameDir))
                    return gameDir;
            }
            // Manifest missing but folder there (moved installs): still count it
            // if the folder exists; the detector verifies the exe separately.
            var fallbackDir = Path.Combine(steamapps, "common", steamFolderName);
            if (exists(fallbackDir))
                return fallbackDir;
        }
        return null;
    }
}
