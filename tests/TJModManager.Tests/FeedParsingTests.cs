using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.Install;
using TJModManager.Core.Net;
using TJModManager.Core.Parsing;
using TJModManager.Core.State;
using Xunit;

namespace TJModManager.Tests;

/// <summary>
/// Parser + catalog-mapping tests against fixtures captured from the real
/// bl-sdk feed (Dec 2, 2026), plus a live-feed test gated on TJMM_LIVE=1.
/// </summary>
public class FeedParsingTests
{
    private static string Fixture(string name)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Feed", name));

    [Fact]
    public void MiniTomlParsesOhkoPyproject()
    {
        var toml = MiniToml.Parse(Fixture("ohko-pyproject.toml"));
        var project = MiniToml.GetTable(toml, "project");
        var sdkmod = MiniToml.GetTable(toml, "tool", "sdkmod");

        Assert.Equal("ohko", MiniToml.GetString(project, "name"));
        Assert.Equal("3", MiniToml.GetString(project, "version"));
        Assert.Contains("Makes you die in one hit.", MiniToml.GetString(project, "description"));
        Assert.Equal("One-Hit KO", MiniToml.GetString(sdkmod, "name"));
        Assert.Equal("GPL3", MiniToml.GetString(MiniToml.GetTable(sdkmod, "license"), "name"));
        Assert.EndsWith("ohko.sdkmod", MiniToml.GetString(sdkmod, "download"));
    }

    [Fact]
    public void MiniTomlParsesArrayOfTables()
    {
        var toml = MiniToml.Parse("""
            [project]
            name = "chatlog"
            version = "1"

            [[project.authors]]
            name = "First Author"

            [[project.authors]]
            name = "Second Author"

            [tool.sdkmod]
            download = "https://example.invalid/chatlog.sdkmod"
            """);
        var project = MiniToml.GetTable(toml, "project");
        Assert.NotNull(project);
        var authors = Assert.IsType<List<object?>>(project!["authors"]);
        Assert.Equal(2, authors.Count);
        Assert.Equal("First Author", MiniToml.GetString(authors[0] as Dictionary<string, object?>, "name"));
        Assert.Equal("https://example.invalid/chatlog.sdkmod",
            MiniToml.GetString(MiniToml.GetTable(toml, "tool", "sdkmod"), "download"));
    }

    [Fact]
    public void PackageInfoFromOhkoToml()
    {
        var info = ModPackageInspector.FromToml(MiniToml.Parse(Fixture("ohko-pyproject.toml")));
        Assert.Equal("One-Hit KO", info.Name);
        Assert.Equal("3", info.Version);
        Assert.Equal("ohko", info.ProjectName);
        Assert.False(info.IsLibrary);
    }

    [Fact]
    public void MiniYamlParsesModernFrontMatter()
    {
        var (frontMatter, _) = MiniYaml.SplitFrontMatter(Fixture("ohko.md"));
        Assert.NotNull(frontMatter);
        var fm = MiniYaml.Parse(frontMatter!);
        Assert.Equal("https://raw.githubusercontent.com/apple1417/willow2-sdk-mods/master/ohko/pyproject.toml",
            MiniYaml.GetString(fm, "pyproject_url"));
        Assert.Equal("gameplay", MiniYaml.GetString(fm, "mod_categories"));
        Assert.Equal(2, MiniYaml.GetStringList(fm, "redirect_from").Count);
    }

    [Fact]
    public void MiniYamlParsesLegacyFrontMatter()
    {
        var (frontMatter, body) = MiniYaml.SplitFrontMatter(Fixture("legacy.md"));
        Assert.NotNull(frontMatter);
        var fm = MiniYaml.Parse(frontMatter!);

        Assert.True(MiniYaml.GetBool(fm, "legacy"));
        Assert.Equal("Action Skill Countdown Timer", MiniYaml.GetString(fm, "title"));
        Assert.Equal("RedxYeti", MiniYaml.GetString(fm, "author"));
        Assert.Equal("1.0", MiniYaml.GetString(fm, "version"));
        Assert.Equal("GNU GPLv3", MiniYaml.GetString(MiniYaml.GetMap(fm, "license"), "name"));
        Assert.Equal(new[] { "BL2" }, MiniYaml.GetStringList(fm, "supported_games"));
        Assert.Empty(MiniYaml.GetStringList(fm, "dependencies"));
        Assert.Contains("timer will start", body);
    }

    [Fact]
    public void MiniYamlParsesCategoriesWithFoldedScalars()
    {
        var categories = MiniYaml.Parse(Fixture("categories.yml"));
        Assert.Equal("Cheat", MiniYaml.GetString(MiniYaml.GetMap(categories, "cheat"), "title"));
        Assert.Equal("Developer Tools", MiniYaml.GetString(MiniYaml.GetMap(categories, "dev"), "title"));
        Assert.Equal("Dialog / Audio", MiniYaml.GetString(MiniYaml.GetMap(categories, "dialog"), "title"));
    }

    [Fact]
    public void MiniYamlParsesReviews()
    {
        var reviews = MiniYaml.Parse(Fixture("reviews.yml"));
        var oak = MiniYaml.GetMap(reviews, "oak_mods");
        Assert.NotNull(oak);
        Assert.True(oak!.ContainsKey("blimgui"));
    }

    [Theory]
    [InlineData(new[] { "BL2", "TPS" }, SdkKind.Willow2, new[] { GameId.Borderlands2, GameId.PreSequel })]
    [InlineData(new[] { "aodk" }, SdkKind.Willow2, new[] { GameId.DragonKeep })]
    [InlineData(new string[0], SdkKind.Willow2, new[] { GameId.Borderlands2, GameId.PreSequel, GameId.DragonKeep })]
    [InlineData(new string[0], SdkKind.Oak, new[] { GameId.Borderlands3, GameId.Wonderlands })]
    [InlineData(new[] { "BL1", "BL4" }, SdkKind.Oak, new[] { GameId.Borderlands3, GameId.Wonderlands })]
    public void ParseGamesMapsAndDefaults(string[] values, SdkKind sdk, GameId[] expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.ParseGames(values, sdk));
    }

    [Theory]
    [InlineData("https://github.com/a/b/blob/master/mod.zip", "https://raw.githubusercontent.com/a/b/master/mod.zip")]
    [InlineData("https://github.com/a/b/releases/download/nightly/x.sdkmod", "https://github.com/a/b/releases/download/nightly/x.sdkmod")]
    public void NormalizeDownloadUrlRewritesBlobLinks(string input, string expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.NormalizeDownloadUrl(input));
    }

    [Theory]
    [InlineData("https://example.com/x.sdkmod", false)]
    [InlineData("https://example.com/x.zip", false)]
    [InlineData("https://example.com/x.rar", true)]
    [InlineData("https://www.nexusmods.com/borderlands2/mods/1", true)]
    [InlineData("", true)]
    public void ManualDownloadDetection(string url, bool expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.IsManualDownload(url));
    }

    [Theory]
    [InlineData("command_extensions >= 3.0", "command_extensions")]
    [InlineData("blimgui", "blimgui")]
    [InlineData("  SanitySaver >= 1.2", "SanitySaver")]
    public void DependencyNameExtractsPep508Name(string spec, string expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.DependencyName(spec));
    }

    [Theory]
    [InlineData("command_extensions >= 3.0", "3.1", true)]
    [InlineData("command_extensions >= 3.0", "2.9", false)]
    [InlineData("blimgui", "1.0", true)]
    [InlineData("x == 2", "2.0", true)]
    [InlineData("x ~= 1.4", "1.9", true)]
    [InlineData("x ~= 1.4", "2.0", false)]
    public void VersionSpecEvaluation(string spec, string version, bool expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.VersionSpecSatisfied(spec, version));
    }

    [Theory]
    [InlineData("Commander", "commander")]
    [InlineData("Action Skill Countdown", "action-skill-countdown")]
    [InlineData("bl3_mod_menu", "bl3-mod-menu")]
    public void SlugifyMatchesJekyll(string input, string expected)
    {
        Assert.Equal(expected, BlSdkCatalogSource.Slugify(input));
    }

    /// <summary>
    /// Live-feed verification: loads the real catalog end to end and checks
    /// counts + spot entries. Runs only with TJMM_LIVE=1 (CI sets it).
    /// </summary>
    [Fact]
    public async Task LiveCatalogLoadsWithExpectedCounts()
    {
        if (Environment.GetEnvironmentVariable("TJMM_LIVE") != "1")
            return; // offline run: fixture tests above cover the mapping

        var dir = Path.Combine(Path.GetTempPath(), "tjmodmgr-live-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = new BlSdkCatalogSource(new Downloader(), new AppPaths(dir));
            var snapshot = await source.LoadAsync(forceRefresh: true);

            var willow2 = snapshot.Mods.Count(m => m.Sdk == SdkKind.Willow2);
            var oak = snapshot.Mods.Count(m => m.Sdk == SdkKind.Oak);
            Assert.True(willow2 >= 200, $"Expected >=200 Willow2 mods, got {willow2}");
            Assert.True(oak >= 40, $"Expected >=40 Oak mods, got {oak}");

            var ohko = snapshot.ById("ohko");
            Assert.NotNull(ohko);
            Assert.Equal("One-Hit KO", ohko!.Name);
            Assert.Equal("ohko", ohko.ProjectName);
            Assert.EndsWith("ohko.sdkmod", ohko.DownloadUrl);
            Assert.False(ohko.ManualDownload);

            // A mod with a real dependency resolves to a catalog id.
            var withDeps = snapshot.Mods.FirstOrDefault(m => m.DependencyIds.Count > 0);
            Assert.NotNull(withDeps);

            // A legacy mod carries inline metadata.
            var legacy = snapshot.Mods.FirstOrDefault(m => m.Name == "Action Skill Countdown Timer");
            Assert.NotNull(legacy);
            Assert.Equal("1.0", legacy!.VersionText);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
