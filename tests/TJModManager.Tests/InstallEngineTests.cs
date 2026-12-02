using System.IO.Compression;
using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.Install;
using TJModManager.Core.State;
using Xunit;

namespace TJModManager.Tests;

/// <summary>Builds synthetic mod packages and a fake game folder for install tests.</summary>
public sealed class InstallFixture : IDisposable
{
    public string Root { get; }
    public string GameRoot { get; }
    public string SdkMods => Path.Combine(GameRoot, "sdk_mods");
    public AppPaths Paths { get; }
    public InstallEngine Engine { get; }

    public InstallFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "tjmodmgr-tests-" + Guid.NewGuid().ToString("N"));
        GameRoot = Path.Combine(Root, "Borderlands 2");
        Directory.CreateDirectory(Path.Combine(GameRoot, "Binaries", "Win32"));
        File.WriteAllText(Path.Combine(GameRoot, "Binaries", "Win32", "Borderlands2.exe"), "fake exe");
        Paths = new AppPaths(Path.Combine(Root, "appdata"));
        Paths.EnsureCreated();
        Engine = new InstallEngine(Paths);
    }

    public static ModEntry Entry(string id, string version = "1.0", string url = "https://example.invalid/mod.zip") => new(
        Id: id, Name: id, Sdk: SdkKind.Willow2, Category: "test", Description: "",
        VersionText: version, SupportedGames: new[] { GameId.Borderlands2 },
        CoopSupport: "", License: "", Author: "", DependencyIds: Array.Empty<string>(),
        DownloadUrl: url, PageUrl: "", ChangelogUrl: "");

    /// <summary>Creates a .sdkmod (zip) in the official layout: one root folder named like the stem.</summary>
    public string MakeSdkMod(string fileName, string version, string modName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var path = Path.Combine(Root, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteEntry(zip, stem + "/__init__.py", "# mod code");
        WriteEntry(zip, stem + "/pyproject.toml",
            "[project]\n" +
            $"name = \"{stem}\"\n" +
            $"version = \"{version}\"\n" +
            "authors = [{ name = \"Test Author\" }]\n\n" +
            "[tool.sdkmod]\n" +
            $"name = \"{modName}\"\n" +
            "supported_games = [\"BL2\", \"TPS\"]\n" +
            "download = \"https://example.invalid/" + fileName + "\"\n");
        return path;
    }

    /// <summary>Creates a zip from (entryPath, content) pairs.</summary>
    public string MakeZip(string fileName, params (string Path, string Content)[] entries)
    {
        var path = Path.Combine(Root, fileName);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (p, c) in entries)
            WriteEntry(zip, p, c);
        return path;
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name);
        using var w = new StreamWriter(entry.Open());
        w.Write(content);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
    }
}

public class InstallEngineTests : IClassFixture<InstallFixture>
{
    private readonly InstallFixture _fx;
    private static readonly GameDefinition Game = GameCatalog.Borderlands2;

    public InstallEngineTests(InstallFixture fx) => _fx = fx;

    [Fact]
    public void InstallsSdkModFile()
    {
        var pkg = _fx.MakeSdkMod("coolmod.sdkmod", "1.2.0", "Cool Mod");
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("cool-mod", "1.2.0"), pkg, existing: null);

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.Record);
        Assert.Equal("1.2.0", result.Record!.VersionText); // version read from package pyproject.toml
        Assert.Equal("Cool Mod", result.Record.Name);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "coolmod.sdkmod")));
    }

    [Fact]
    public void InstallsFolderModFromZip()
    {
        var pkg = _fx.MakeZip("foldermod.zip",
            ("FolderMod/__init__.py", "# code"),
            ("FolderMod/pyproject.toml", "[project]\nname = \"FolderMod\"\nversion = \"2.0\"\n\n[tool.sdkmod]\nname = \"Folder Mod\"\n"),
            ("FolderMod/data.txt", "hello"));
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("folder-mod", "2.0"), pkg, existing: null);

        Assert.True(result.Success, result.Message);
        Assert.Equal(InstalledKind.Folder, result.Record!.Kind);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "FolderMod", "__init__.py")));
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "FolderMod", "data.txt")));
    }

    [Fact]
    public void NestedZipTrapIsFlattened()
    {
        // Double-nested: Mod/Mod/__init__.py — must land as sdk_mods/Mod/__init__.py
        var pkg = _fx.MakeZip("nested.zip",
            ("NestedMod/NestedMod/__init__.py", "# code"),
            ("NestedMod/NestedMod/pyproject.toml", "[project]\nname = \"NestedMod\"\nversion = \"1.0\"\n"));
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("nested-mod"), pkg, existing: null);

        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "NestedMod", "__init__.py")));
        Assert.False(Directory.Exists(Path.Combine(_fx.SdkMods, "NestedMod", "NestedMod")));
    }

    [Fact]
    public void SdkModsWrapperZipIsUnwrapped()
    {
        var pkg = _fx.MakeZip("wrapped.zip",
            ("sdk_mods/WrappedMod/__init__.py", "# code"));
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("wrapped-mod"), pkg, existing: null);

        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "WrappedMod", "__init__.py")));
    }

    [Fact]
    public void ZipContainingSdkModInstallsTheSdkMod()
    {
        // Build a zip whose payload is a .sdkmod file.
        var inner = _fx.MakeSdkMod("inner.sdkmod", "3.0", "Inner Mod");
        var outerPath = Path.Combine(_fx.Root, "outer.zip");
        using (var fs = File.Create(outerPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(inner, "inner.sdkmod");
        }

        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("inner-mod", "3.0"), outerPath, existing: null);
        Assert.True(result.Success, result.Message);
        Assert.Equal(InstalledKind.SdkModFile, result.Record!.Kind);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "inner.sdkmod")));
    }

    [Fact]
    public void DisableEnableRoundTripSdkMod()
    {
        var pkg = _fx.MakeSdkMod("toggle.sdkmod", "1.0", "Toggle Mod");
        var installed = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("toggle-mod"), pkg, null).Record!;

        var disabled = _fx.Engine.SetEnabled(Game, _fx.GameRoot, installed, enabled: false);
        Assert.True(disabled.Success, disabled.Message);
        Assert.False(File.Exists(Path.Combine(_fx.SdkMods, "toggle.sdkmod")));
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "toggle.sdkmod.disabled")));

        var enabled = _fx.Engine.SetEnabled(Game, _fx.GameRoot, disabled.Record!, enabled: true);
        Assert.True(enabled.Success, enabled.Message);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "toggle.sdkmod")));
        Assert.False(File.Exists(Path.Combine(_fx.SdkMods, "toggle.sdkmod.disabled")));
    }

    [Fact]
    public void DisableEnableRoundTripFolderMod()
    {
        var pkg = _fx.MakeZip("togglefolder.zip", ("ToggleFolder/__init__.py", "# code"));
        var installed = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("toggle-folder"), pkg, null).Record!;

        var disabled = _fx.Engine.SetEnabled(Game, _fx.GameRoot, installed, enabled: false);
        Assert.True(disabled.Success, disabled.Message);
        Assert.False(Directory.Exists(Path.Combine(_fx.SdkMods, "ToggleFolder")));
        Assert.True(Directory.Exists(Path.Combine(_fx.SdkMods, ".disabled", "ToggleFolder")));

        var enabled = _fx.Engine.SetEnabled(Game, _fx.GameRoot, disabled.Record!, enabled: true);
        Assert.True(enabled.Success, enabled.Message);
        Assert.True(Directory.Exists(Path.Combine(_fx.SdkMods, "ToggleFolder")));
    }

    [Fact]
    public void UpdateBacksUpPreviousVersion()
    {
        var v1 = _fx.MakeSdkMod("updateme.sdkmod", "1.0", "Update Me");
        var first = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("update-me", "1.0"), v1, null).Record!;

        var v2 = _fx.MakeSdkMod("updateme2.sdkmod", "2.0", "Update Me");
        // Same installed file name so the update replaces it:
        File.Move(v2, Path.Combine(_fx.Root, "updateme.sdkmod"), overwrite: true);
        var second = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("update-me", "2.0"),
            Path.Combine(_fx.Root, "updateme.sdkmod"), first);

        Assert.True(second.Success, second.Message);
        Assert.Equal("2.0", second.Record!.VersionText);
        Assert.NotNull(second.BackupDirectory);
        Assert.True(File.Exists(Path.Combine(second.BackupDirectory!, "sdk_mods", "updateme.sdkmod")));
    }

    [Fact]
    public void UninstallMovesToBackupNotDelete()
    {
        var pkg = _fx.MakeSdkMod("removeme.sdkmod", "1.0", "Remove Me");
        var installed = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("remove-me"), pkg, null).Record!;

        var result = _fx.Engine.Uninstall(Game, _fx.GameRoot, installed);
        Assert.True(result.Success, result.Message);
        Assert.False(File.Exists(Path.Combine(_fx.SdkMods, "removeme.sdkmod")));
        Assert.NotNull(result.BackupDirectory);
        Assert.True(File.Exists(Path.Combine(result.BackupDirectory!, "sdk_mods", "removeme.sdkmod")));
        // In-game settings travel with the mod into the backup.
        Assert.True(File.Exists(Path.Combine(result.BackupDirectory!, "sdk_mods", "settings", "removeme.json")));
    }

    [Fact]
    public void InstallWritesInGameEnabledFlag()
    {
        var pkg = _fx.MakeSdkMod("flagmod.sdkmod", "1.0", "Flag Mod");
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("flag-mod"), pkg, null);
        Assert.True(result.Success, result.Message);

        var settings = Path.Combine(_fx.SdkMods, "settings", "flagmod.json");
        Assert.True(File.Exists(settings));
        Assert.Contains("\"enabled\": true", File.ReadAllText(settings));
    }

    [Fact]
    public void HybridZipMergeExtractsIntoGameRoot()
    {
        var pkg = _fx.MakeZip("hybrid.zip",
            ("sdk_mods/HybridMod/__init__.py", "# code"),
            ("sdk_mods/HybridMod/pyproject.toml", "[project]\nname = \"HybridMod\"\nversion = \"1.5\"\n"),
            ("WillowGame/CookedPCConsole/Hybrid.upk", "fake upk"));
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("hybrid-mod", "1.5"), pkg, null);

        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "HybridMod", "__init__.py")));
        Assert.True(File.Exists(Path.Combine(_fx.GameRoot, "WillowGame", "CookedPCConsole", "Hybrid.upk")));
        Assert.Contains(result.Record!.Files, f => f.Contains("Hybrid.upk"));

        var uninstalled = _fx.Engine.Uninstall(Game, _fx.GameRoot, result.Record);
        Assert.True(uninstalled.Success, uninstalled.Message);
        Assert.False(File.Exists(Path.Combine(_fx.GameRoot, "WillowGame", "CookedPCConsole", "Hybrid.upk")));
        Assert.True(File.Exists(Path.Combine(uninstalled.BackupDirectory!, "WillowGame", "CookedPCConsole", "Hybrid.upk")));
    }

    [Fact]
    public void RealOhkoSampleInstallsAndReadsMetadata()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Samples", "ohko.sdkmod");
        Assert.True(File.Exists(sample), "ohko.sdkmod fixture missing");
        var result = _fx.Engine.Install(Game, _fx.GameRoot,
            InstallFixture.Entry("ohko", "3", "https://example.invalid/ohko.sdkmod"), sample, null);

        Assert.True(result.Success, result.Message);
        // The in-package pyproject carries a build hash suffix; the catalog copy says "3".
        Assert.Equal("3 (351af68f)", result.Record!.VersionText);
        Assert.Equal("One-Hit KO", result.Record.Name);
        Assert.True(File.Exists(Path.Combine(_fx.SdkMods, "ohko.sdkmod")));
    }

    [Fact]
    public void DiskScannerAdoptsRealSampleAndMatchesCatalog()
    {
        var sample = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Samples", "ohko.sdkmod");
        Directory.CreateDirectory(_fx.SdkMods);
        File.Copy(sample, Path.Combine(_fx.SdkMods, "ohko.sdkmod"), overwrite: true);

        var disk = DiskScanner.Scan(Game, _fx.GameRoot);
        var found = Assert.Single(disk, d => d.RelativePath == "ohko.sdkmod");
        Assert.True(found.Enabled);
        Assert.Equal("3 (351af68f)", found.Version);
        Assert.Equal("ohko", found.ProjectName);

        var catalog = new CatalogSnapshot(new[]
        {
            InstallFixture.Entry("ohko", "3") with { ProjectName = "ohko" },
        }, DateTimeOffset.Now, Array.Empty<string>());
        var match = DiskScanner.MatchCatalog(found, catalog);
        Assert.NotNull(match);
        Assert.Equal("ohko", match!.Id);
    }

    [Fact]
    public void ZipSlipEntriesAreRefused()
    {
        var pkg = _fx.MakeZip("evil.zip",
            ("EvilMod/__init__.py", "# code"),
            ("EvilMod/../../evil.txt", "pwned"));
        var result = _fx.Engine.Install(Game, _fx.GameRoot, InstallFixture.Entry("evil-mod"), pkg, null);
        Assert.True(result.Success, result.Message);
        Assert.False(File.Exists(Path.Combine(_fx.GameRoot, "evil.txt")));
        Assert.False(File.Exists(Path.Combine(_fx.Root, "evil.txt")));
    }
}
