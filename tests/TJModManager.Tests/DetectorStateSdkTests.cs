using TJModManager.Core.Catalog;
using TJModManager.Core.Detection;
using TJModManager.Core.Games;
using TJModManager.Core.Install;
using TJModManager.Core.Sdk;
using TJModManager.Core.State;
using TJModManager.Core.Updates;
using Xunit;

namespace TJModManager.Tests;

public class FakeDetectionEnvironment : IDetectionEnvironment
{
    public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Directories { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Contents { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? SteamRoot { get; set; }
    public string? EpicManifestsDirectory { get; set; }

    public bool FileExists(string path) => Files.Contains(N(path));
    public bool DirectoryExists(string path) => Directories.Contains(N(path));
    public string? ReadTextFile(string path) => Contents.TryGetValue(N(path), out var c) ? c : null;
    public IEnumerable<string> ListFiles(string directory, string pattern)
        => Files.Where(f => f.StartsWith(N(directory), StringComparison.OrdinalIgnoreCase));

    private static string N(string p) => p.Replace('/', '\\');
}

public class GameDetectorTests
{
    [Fact]
    public void DetectsSteamInstallAcrossLibraries()
    {
        var env = new FakeDetectionEnvironment { SteamRoot = @"C:\Steam" };
        env.Directories.Add(@"C:\Steam");
        env.Files.Add(@"C:\Steam\steamapps\libraryfolders.vdf");
        env.Contents[@"C:\Steam\steamapps\libraryfolders.vdf"] = """
            "libraryfolders" { "0" { "path" "C:\\Steam" } "1" { "path" "D:\\SteamLibrary" } }
            """;
        env.Files.Add(@"D:\SteamLibrary\steamapps\appmanifest_49520.acf");
        env.Directories.Add(@"D:\SteamLibrary\steamapps\common\Borderlands 2");
        env.Files.Add(@"D:\SteamLibrary\steamapps\common\Borderlands 2\Binaries\Win32\Borderlands2.exe");
        env.Files.Add(@"D:\SteamLibrary\steamapps\common\Borderlands 2\Binaries\Win32\Plugins\unrealsdk.toml");
        env.Files.Add(@"D:\SteamLibrary\steamapps\common\Borderlands 2\sdk_mods\__main__.py");

        var detected = new GameDetector(env).Detect(GameCatalog.Borderlands2, manualOverride: null);
        Assert.True(detected.Found);
        Assert.Equal(InstallSource.Steam, detected.Source);
        Assert.True(detected.ExeVerified);
        Assert.True(detected.SdkPresent);
    }

    [Fact]
    public void MissingGameIsGraceful()
    {
        var env = new FakeDetectionEnvironment { SteamRoot = @"C:\Steam" };
        var detected = new GameDetector(env).Detect(GameCatalog.Borderlands3, manualOverride: null);
        Assert.False(detected.Found);
        Assert.Equal(InstallSource.NotFound, detected.Source);
        Assert.Contains("manual path", detected.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ManualOverrideWinsAndMissingManualPathWarns()
    {
        var env = new FakeDetectionEnvironment();
        env.Directories.Add(@"E:\Games\BL2");
        env.Files.Add(@"E:\Games\BL2\Binaries\Win32\Borderlands2.exe");
        var detector = new GameDetector(env);

        var ok = detector.Detect(GameCatalog.Borderlands2, @"E:\Games\BL2");
        Assert.True(ok.Found);
        Assert.Equal(InstallSource.Manual, ok.Source);

        var bad = detector.Detect(GameCatalog.Borderlands2, @"E:\Nope");
        Assert.False(bad.Found);
        Assert.Contains("not found", bad.Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DetectsEpicInstall()
    {
        var env = new FakeDetectionEnvironment { EpicManifestsDirectory = @"C:\ProgramData\Epic\Manifests" };
        env.Directories.Add(@"C:\ProgramData\Epic\Manifests");
        env.Files.Add(@"C:\ProgramData\Epic\Manifests\bl3.item");
        env.Contents[@"C:\ProgramData\Epic\Manifests\bl3.item"] = """
            { "AppName": "xyz", "DisplayName": "Borderlands 3", "InstallLocation": "D:\\Epic\\Borderlands3" }
            """;
        env.Directories.Add(@"D:\Epic\Borderlands3");
        env.Files.Add(@"D:\Epic\Borderlands3\OakGame\Binaries\Win64\Borderlands3.exe");

        var detected = new GameDetector(env).Detect(GameCatalog.Borderlands3, manualOverride: null);
        Assert.True(detected.Found);
        Assert.Equal(InstallSource.Epic, detected.Source);
        Assert.True(detected.ExeVerified);
        Assert.False(detected.SdkPresent);
    }
}

public class StateAndUpdateTests
{
    [Fact]
    public void StateRoundTrips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tjmm-state-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(dir);
        var store = new StateStore(paths);
        var state = new AppState();
        state.SetInstalled(GameId.Borderlands2, new InstalledMod(
            "ohko", "OHKO", "1.0", InstalledKind.SdkModFile, "ohko.sdkmod",
            new[] { "ohko.sdkmod" }, "https://example.invalid/ohko.sdkmod",
            DateTimeOffset.Now, Enabled: true));
        state.SdkVersions["Borderlands2"] = "3.8";
        store.Save(state);

        var loaded = store.Load();
        Assert.Equal("3.8", loaded.SdkVersionFor(GameId.Borderlands2));
        Assert.True(loaded.InstalledFor(GameId.Borderlands2).ContainsKey("ohko"));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void CorruptStateResetsWithBackup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tjmm-state-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(dir);
        paths.EnsureCreated();
        File.WriteAllText(paths.StateFile, "{ not json !!!");
        var loaded = new StateStore(paths).Load();
        Assert.NotNull(loaded);
        Assert.True(Directory.EnumerateFiles(dir, "state.json.corrupt-*").Any());
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void UpdateCheckerFindsNewerVersionsOnly()
    {
        var installed = new Dictionary<string, InstalledMod>
        {
            ["a"] = new("a", "A", "1.0", InstalledKind.SdkModFile, "a.sdkmod", Array.Empty<string>(), "", DateTimeOffset.Now, true),
            ["b"] = new("b", "B", "2.0", InstalledKind.SdkModFile, "b.sdkmod", Array.Empty<string>(), "", DateTimeOffset.Now, true),
            ["c"] = new("c", "C", "", InstalledKind.Folder, "C", Array.Empty<string>(), "", DateTimeOffset.Now, true),
        };
        ModEntry Entry(string id, string v) => new(id, id, SdkKind.Willow2, "", "", v,
            new[] { GameId.Borderlands2 }, "", "", "", Array.Empty<string>(), "", "", "");
        var catalog = new CatalogSnapshot(
            new[] { Entry("a", "1.1"), Entry("b", "2.0"), Entry("c", "9.9") },
            DateTimeOffset.Now, Array.Empty<string>());

        var updates = UpdateChecker.FindUpdates(GameId.Borderlands2, installed, catalog);
        Assert.Single(updates);
        Assert.Equal("a", updates[0].Installed.ModId);
    }
}

public class SdkExtractTests
{
    [Fact]
    public void ExtractsIntoGameRootAndBacksUpOverwrites()
    {
        var root = Path.Combine(Path.GetTempPath(), "tjmm-sdk-" + Guid.NewGuid().ToString("N"));
        var gameRoot = Path.Combine(root, "game");
        Directory.CreateDirectory(Path.Combine(gameRoot, "OakGame", "Binaries", "Win64"));
        File.WriteAllText(Path.Combine(gameRoot, "OakGame", "Binaries", "Win64", "dinput8.dll"), "OLD");

        var zipPath = Path.Combine(root, "sdk.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Add(string name, string content)
            {
                var e = zip.CreateEntry(name);
                using var w = new StreamWriter(e.Open());
                w.Write(content);
            }
            Add("OakGame/Binaries/Win64/dinput8.dll", "NEW");
            Add("OakGame/Binaries/Win64/Plugins/unrealsdk.dll", "SDK");
            Add("sdk_mods/.keep", "");
        }

        var backupDir = Path.Combine(root, "backup");
        var overwritten = SdkManager.ExtractIntoGameRoot(zipPath, gameRoot, backupDir);

        Assert.Equal(1, overwritten);
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(gameRoot, "OakGame", "Binaries", "Win64", "dinput8.dll")));
        Assert.Equal("OLD", File.ReadAllText(Path.Combine(backupDir, "OakGame", "Binaries", "Win64", "dinput8.dll")));
        Assert.True(File.Exists(Path.Combine(gameRoot, "OakGame", "Binaries", "Win64", "Plugins", "unrealsdk.dll")));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void WrapperFolderIsStripped()
    {
        var root = Path.Combine(Path.GetTempPath(), "tjmm-sdk-" + Guid.NewGuid().ToString("N"));
        var gameRoot = Path.Combine(root, "game");
        Directory.CreateDirectory(gameRoot);

        var zipPath = Path.Combine(root, "sdk.zip");
        using (var fs = File.Create(zipPath))
        using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("bl3-sdk/OakGame/Binaries/Win64/dinput8.dll");
            using var w = new StreamWriter(e.Open());
            w.Write("SDK");
        }

        SdkManager.ExtractIntoGameRoot(zipPath, gameRoot, Path.Combine(root, "backup"));
        Assert.True(File.Exists(Path.Combine(gameRoot, "OakGame", "Binaries", "Win64", "dinput8.dll")));
        Assert.False(Directory.Exists(Path.Combine(gameRoot, "bl3-sdk")));
        Directory.Delete(root, recursive: true);
    }
}

public class RealSampleTests
{
    private static string SamplePath(string name)
        => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Samples", name);

    [Fact]
    public void RealOhkoSdkModInspectsCleanly()
    {
        var path = SamplePath("ohko.sdkmod");
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        var plan = ModPackageInspector.Inspect(path);
        Assert.Equal(InstalledKind.SdkModFile, plan.Kind);
        Assert.Equal("ohko.sdkmod", plan.ModFolderOrFileName);
    }

    [Fact]
    public void RealOakSdkModInspectsCleanly()
    {
        var path = SamplePath("BalanceDropperBL3.sdkmod");
        Assert.True(File.Exists(path), $"fixture missing: {path}");
        var plan = ModPackageInspector.Inspect(path);
        Assert.Equal(InstalledKind.SdkModFile, plan.Kind);
    }
}
