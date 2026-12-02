using TJModManager.Core.Games;

namespace TJModManager.Core.State;

/// <summary>How an installed mod physically lives in sdk_mods.</summary>
public enum InstalledKind
{
    /// <summary>A single .sdkmod file.</summary>
    SdkModFile,

    /// <summary>A folder mod (directory inside sdk_mods).</summary>
    Folder,
}

/// <summary>Record of one installed mod.</summary>
public sealed record InstalledMod(
    string ModId,
    string Name,
    string VersionText,
    InstalledKind Kind,
    string RelativePath,
    IReadOnlyList<string> Files,
    string SourceUrl,
    DateTimeOffset InstalledAt,
    bool Enabled);

/// <summary>User settings.</summary>
public sealed record AppSettings
{
    public bool CheckForUpdatesOnLaunch { get; init; } = true;
    public bool CheckForAppUpdates { get; init; } = true;
    public string ThemeId { get; init; } = "BorderlandsOrange";
    public string TextSize { get; init; } = "Medium"; // Small | Medium | Large
    public string NavigationStyle { get; init; } = "Tabs"; // Tabs | Dropdown
    public bool AutoMaximize { get; init; } = true;
    public string LastGame { get; init; } = "Borderlands2";
    public Dictionary<string, string> ManualGamePaths { get; init; } = new();

    /// <summary>Custom theme colors keyed by brush role (hex strings).</summary>
    public Dictionary<string, string> CustomColors { get; init; } = new();
    public string CustomTitleFont { get; init; } = "Segoe UI";

    public string? ManualPathFor(GameId game)
        => ManualGamePaths.TryGetValue(game.ToString(), out var p) && !string.IsNullOrWhiteSpace(p) ? p : null;

    public double UiFontSize => TextSize switch
    {
        "Small" => 11,
        "Large" => 14,
        _ => 12,
    };
}

/// <summary>Everything the app persists between runs.</summary>
public sealed record AppState
{
    public AppSettings Settings { get; set; } = new();

    /// <summary>Installed mods keyed by GameId name, then by mod id.</summary>
    public Dictionary<string, Dictionary<string, InstalledMod>> Installed { get; init; } = new();

    /// <summary>SDK version last installed by the manager, keyed by GameId name.</summary>
    public Dictionary<string, string> SdkVersions { get; init; } = new();

    public string? SdkVersionFor(GameId game)
        => SdkVersions.TryGetValue(game.ToString(), out var v) ? v : null;

    public IReadOnlyDictionary<string, InstalledMod> InstalledFor(GameId game)
        => Installed.TryGetValue(game.ToString(), out var map)
            ? map
            : new Dictionary<string, InstalledMod>();

    public void SetInstalled(GameId game, InstalledMod mod)
    {
        var key = game.ToString();
        if (!Installed.TryGetValue(key, out var map))
            Installed[key] = map = new Dictionary<string, InstalledMod>(StringComparer.OrdinalIgnoreCase);
        map[mod.ModId] = mod;
    }

    public void RemoveInstalled(GameId game, string modId)
    {
        if (Installed.TryGetValue(game.ToString(), out var map))
            map.Remove(modId);
    }
}
