using System.Text.Json;
using System.Text.Json.Serialization;

namespace TJModManager.Core.State;

/// <summary>
/// App data locations. State lives in %AppData%\TJModManager so it survives
/// the exe being moved (single-file exes often run from Downloads/Desktop,
/// and beside-exe data breaks in protected folders). Backups and the catalog
/// cache live alongside it.
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string StateFile => Path.Combine(Root, "state.json");
    public string CatalogCacheFile => Path.Combine(Root, "catalog-cache.json");
    public string BackupsDirectory => Path.Combine(Root, "backups");
    public string DownloadsDirectory => Path.Combine(Root, "downloads");
    public string LogsDirectory => Path.Combine(Root, "logs");

    public AppPaths(string? rootOverride = null)
    {
        Root = rootOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TJModManager");
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(BackupsDirectory);
        Directory.CreateDirectory(DownloadsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }

    public string BackupDirectoryFor(string gameKey, string modId)
    {
        var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        return Path.Combine(BackupsDirectory, gameKey, Sanitize(modId), stamp);
    }

    private static string Sanitize(string value)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            value = value.Replace(c, '_');
        return value;
    }
}

/// <summary>Loads/saves <see cref="AppState"/> as JSON. Corrupt state resets to defaults with a backup kept.</summary>
public sealed class StateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly AppPaths _paths;

    public StateStore(AppPaths paths) => _paths = paths;

    public AppState Load()
    {
        try
        {
            if (!File.Exists(_paths.StateFile))
                return new AppState();
            var json = File.ReadAllText(_paths.StateFile);
            return JsonSerializer.Deserialize<AppState>(json, Options) ?? new AppState();
        }
        catch
        {
            try
            {
                if (File.Exists(_paths.StateFile))
                    File.Copy(_paths.StateFile, _paths.StateFile + ".corrupt-" + DateTimeOffset.Now.ToString("yyyyMMddHHmmss"), overwrite: true);
            }
            catch { /* best effort */ }
            return new AppState();
        }
    }

    public void Save(AppState state)
    {
        _paths.EnsureCreated();
        var tmp = _paths.StateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Options));
        File.Move(tmp, _paths.StateFile, overwrite: true);
    }

    public static JsonSerializerOptions JsonOptions => Options;
}
