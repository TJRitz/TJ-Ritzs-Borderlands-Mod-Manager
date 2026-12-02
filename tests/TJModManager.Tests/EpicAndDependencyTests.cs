using TJModManager.Core.Catalog;
using TJModManager.Core.Dependencies;
using TJModManager.Core.Detection;
using TJModManager.Core.Games;
using Xunit;

namespace TJModManager.Tests;

public class EpicManifestTests
{
    private const string Manifest = """
        {
          "FormatVersion": 0,
          "AppName": "7f9c1e2a4b6d4e8f9a0b1c2d3e4f5a6b",
          "DisplayName": "Borderlands 3",
          "InstallLocation": "C:\\Program Files\\Epic Games\\Borderlands3",
          "AppVersionString": "1.0"
        }
        """;

    [Fact]
    public void ParsesManifest()
    {
        var install = EpicManifests.ParseManifest(Manifest);
        Assert.NotNull(install);
        Assert.Equal("Borderlands 3", install!.DisplayName);
        Assert.Equal(@"C:\Program Files\Epic Games\Borderlands3", install.InstallLocation);
    }

    [Fact]
    public void MalformedManifestReturnsNull()
    {
        Assert.Null(EpicManifests.ParseManifest("{ not json"));
        Assert.Null(EpicManifests.ParseManifest("""{ "AppName": "x" }""")); // no InstallLocation
    }

    [Fact]
    public void FindsByDisplayName()
    {
        var installs = new[]
        {
            EpicManifests.ParseManifest(Manifest)!,
            new EpicInstall("abc", "Some Other Game", @"D:\Games\Other"),
        };
        var found = EpicManifests.Find(installs, "Borderlands 3");
        Assert.NotNull(found);
        Assert.Null(EpicManifests.Find(installs, "Wonderlands"));
    }
}

public class DependencyResolverTests
{
    private static ModEntry Mod(string id, params string[] deps) => new(
        Id: id, Name: id, Sdk: SdkKind.Willow2, Category: "test", Description: "",
        VersionText: "1.0", SupportedGames: new[] { GameId.Borderlands2 },
        CoopSupport: "", License: "", Author: "", DependencyIds: deps,
        DownloadUrl: $"https://example.invalid/{id}.zip", PageUrl: "", ChangelogUrl: "");

    private static Func<string, ModEntry?> Lookup(params ModEntry[] mods)
        => id => mods.FirstOrDefault(m => m.Id == id);

    [Fact]
    public void DependenciesInstallBeforeDependents()
    {
        var cmdExt = Mod("command-extensions");
        var big = Mod("big-mod", "command-extensions");
        var res = DependencyResolver.Resolve(big, Lookup(cmdExt, big), GameId.Borderlands2);
        Assert.Equal(new[] { "command-extensions", "big-mod" }, res.InstallOrder.Select(m => m.Id));
        Assert.Empty(res.MissingDependencyIds);
    }

    [Fact]
    public void TransitiveDependenciesResolveInOrder()
    {
        var a = Mod("a");
        var b = Mod("b", "a");
        var c = Mod("c", "b");
        var res = DependencyResolver.Resolve(c, Lookup(a, b, c), GameId.Borderlands2);
        Assert.Equal(new[] { "a", "b", "c" }, res.InstallOrder.Select(m => m.Id));
    }

    [Fact]
    public void MissingDependencyWarnsButStillInstalls()
    {
        var big = Mod("big-mod", "ghost-dep");
        var res = DependencyResolver.Resolve(big, Lookup(big), GameId.Borderlands2);
        Assert.Equal(new[] { "big-mod" }, res.InstallOrder.Select(m => m.Id));
        Assert.Contains("ghost-dep", res.MissingDependencyIds);
    }

    [Fact]
    public void CycleIsDetectedAndDoesNotHang()
    {
        var a = Mod("a", "b");
        var b = Mod("b", "a");
        var res = DependencyResolver.Resolve(a, Lookup(a, b), GameId.Borderlands2);
        Assert.NotEmpty(res.CycleWarnings);
        Assert.Equal(2, res.InstallOrder.Count);
    }

    [Fact]
    public void DependencyForWrongGameCountsAsMissing()
    {
        var bl3Only = Mod("bl3-only") with { SupportedGames = new[] { GameId.Borderlands3 } };
        var big = Mod("big-mod", "bl3-only");
        var res = DependencyResolver.Resolve(big, Lookup(bl3Only, big), GameId.Borderlands2);
        Assert.Contains("bl3-only", res.MissingDependencyIds);
    }
}
