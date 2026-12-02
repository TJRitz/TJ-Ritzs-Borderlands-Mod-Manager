namespace TJModManager.Core.Games;

/// <summary>The Borderlands games with an SDK mod scene that this manager supports.</summary>
public enum GameId
{
    Borderlands2,
    PreSequel,
    DragonKeep,
    Borderlands3,
    Wonderlands,
}

/// <summary>Which SDK family a game uses.</summary>
public enum SdkKind
{
    /// <summary>Willow2 Mod Manager (BL2 / TPS / AoDK standalone).</summary>
    Willow2,

    /// <summary>Oak Mod Manager (BL3 / Wonderlands).</summary>
    Oak,
}

/// <summary>Static facts about one supported game.</summary>
public sealed record GameDefinition(
    GameId Id,
    string DisplayName,
    string ShortName,
    SdkKind Sdk,
    string SteamAppId,
    string SteamFolderName,
    string EpicAppNameHint,
    string SdkModsFolderName,
    string[] ExeRelativePaths,
    string[] SdkMarkerRelativePaths)
{
    /// <summary>Full path of the game's sdk_mods folder for a given install root.</summary>
    public string SdkModsPath(string installRoot) => Path.Combine(installRoot, SdkModsFolderName);
}

/// <summary>The five supported games. Folder/exe facts verified against Steam + SDK docs (see FEED-RESEARCH.md).</summary>
public static class GameCatalog
{
    public static readonly GameDefinition Borderlands2 = new(
        Id: GameId.Borderlands2,
        DisplayName: "Borderlands 2",
        ShortName: "BL2",
        Sdk: SdkKind.Willow2,
        SteamAppId: "49520",
        SteamFolderName: "Borderlands 2",
        EpicAppNameHint: "Borderlands 2",
        SdkModsFolderName: "sdk_mods",
        ExeRelativePaths: new[] { @"Binaries\Win32\Borderlands2.exe" },
        SdkMarkerRelativePaths: new[] { @"sdk_mods\__main__.py", @"Binaries\Win32\Plugins\unrealsdk.toml", @"Binaries\Win32\ddraw.dll" });

    public static readonly GameDefinition PreSequel = new(
        Id: GameId.PreSequel,
        DisplayName: "Borderlands: The Pre-Sequel",
        ShortName: "TPS",
        Sdk: SdkKind.Willow2,
        SteamAppId: "261640",
        SteamFolderName: "BorderlandsPreSequel",
        EpicAppNameHint: "Borderlands: The Pre-Sequel",
        SdkModsFolderName: "sdk_mods",
        ExeRelativePaths: new[] { @"Binaries\Win32\BorderlandsPreSequel.exe" },
        SdkMarkerRelativePaths: new[] { @"sdk_mods\__main__.py", @"Binaries\Win32\Plugins\unrealsdk.toml", @"Binaries\Win32\ddraw.dll" });

    public static readonly GameDefinition DragonKeep = new(
        Id: GameId.DragonKeep,
        DisplayName: "Tiny Tina's Assault on Dragon Keep",
        ShortName: "Dragon Keep",
        Sdk: SdkKind.Willow2,
        SteamAppId: "1712840",
        SteamFolderName: "Pawpaw",
        EpicAppNameHint: "Tiny Tina's Assault on Dragon Keep",
        SdkModsFolderName: "sdk_mods",
        ExeRelativePaths: new[] { @"Binaries\Win32\TinyTina.exe", @"Binaries\Win32\Launcher.exe" },
        SdkMarkerRelativePaths: new[] { @"sdk_mods\__main__.py", @"Binaries\Win32\Plugins\unrealsdk.toml", @"Binaries\Win32\ddraw.dll" });

    public static readonly GameDefinition Borderlands3 = new(
        Id: GameId.Borderlands3,
        DisplayName: "Borderlands 3",
        ShortName: "BL3",
        Sdk: SdkKind.Oak,
        SteamAppId: "397540",
        SteamFolderName: "Borderlands 3",
        EpicAppNameHint: "Borderlands 3",
        SdkModsFolderName: "sdk_mods",
        ExeRelativePaths: new[] { @"OakGame\Binaries\Win64\Borderlands3.exe" },
        SdkMarkerRelativePaths: new[] { @"sdk_mods\__main__.py", @"OakGame\Binaries\Win64\Plugins\unrealsdk.toml", @"OakGame\Binaries\Win64\dsound.dll" });

    public static readonly GameDefinition Wonderlands = new(
        Id: GameId.Wonderlands,
        DisplayName: "Tiny Tina's Wonderlands",
        ShortName: "Wonderlands",
        Sdk: SdkKind.Oak,
        SteamAppId: "1286680",
        SteamFolderName: "Tiny Tina's Wonderlands",
        EpicAppNameHint: "Tiny Tina's Wonderlands",
        SdkModsFolderName: "sdk_mods",
        ExeRelativePaths: new[] { @"OakGame\Binaries\Win64\Wonderlands.exe" },
        SdkMarkerRelativePaths: new[] { @"sdk_mods\__main__.py", @"OakGame\Binaries\Win64\Plugins\unrealsdk.toml", @"OakGame\Binaries\Win64\dsound.dll" });

    public static IReadOnlyList<GameDefinition> All { get; } = new[]
    {
        Borderlands2, PreSequel, DragonKeep, Borderlands3, Wonderlands,
    };

    public static GameDefinition ById(GameId id) => All.First(g => g.Id == id);

    public static IEnumerable<GameDefinition> BySdk(SdkKind sdk) => All.Where(g => g.Sdk == sdk);
}
