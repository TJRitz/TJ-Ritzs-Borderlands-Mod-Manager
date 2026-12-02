using TJModManager.Core.Detection;
using Xunit;

namespace TJModManager.Tests;

public class KeyValuesAndSteamTests
{
    private const string ModernVdf = """
        "libraryfolders"
        {
            "0"
            {
                "path"      "C:\\Program Files (x86)\\Steam"
                "label"     ""
                "contentid" "123456789"
                "totalsize" "0"
                "apps"
                {
                    "49520"     "18234567890"
                }
            }
            "1"
            {
                "path"      "D:\\SteamLibrary"
                "label"     "Games"
                "apps"
                {
                    "261640"    "9876543210"
                    "397540"    "55555555555"
                }
            }
            "2"
            {
                "path"      "E:/Games/Steam"
                "apps"      { }
            }
        }
        """;

    private const string LegacyVdf = """
        "LibraryFolders"
        {
            "TimeNextStatsReport"   "1700000000"
            "ContentStatsID"        "12345"
            "1"     "D:\\SteamLibrary"
            "2"     "F:\\Games"
        }
        """;

    [Fact]
    public void ParsesModernMultiLibraryVdf()
    {
        var libs = SteamLibraries.ParseLibraryFolders(ModernVdf);
        Assert.Equal(3, libs.Count);
        Assert.Contains(@"C:\Program Files (x86)\Steam", libs);
        Assert.Contains(@"D:\SteamLibrary", libs);
        Assert.Contains(@"E:\Games\Steam", libs); // forward slashes normalized
    }

    [Fact]
    public void ParsesLegacyVdf()
    {
        var libs = SteamLibraries.ParseLibraryFolders(LegacyVdf);
        Assert.Contains(@"D:\SteamLibrary", libs);
        Assert.Contains(@"F:\Games", libs);
    }

    [Fact]
    public void MalformedVdfDegradesGracefully()
    {
        Assert.Empty(SteamLibraries.ParseLibraryFolders("this is not a vdf {{{"));
        Assert.Empty(SteamLibraries.ParseLibraryFolders(""));
    }

    [Fact]
    public void KeyValuesParserHandlesEscapesAndComments()
    {
        var parsed = KeyValuesParser.Parse("""
            // a comment
            "root"
            {
                "path"  "C:\\Games\\Borderlands 2"
                "nested" { "inner" "value" }
            }
            """);
        var root = KeyValuesParser.GetBlock(parsed, "root");
        Assert.Equal(@"C:\Games\Borderlands 2", KeyValuesParser.GetString(root, "path"));
        Assert.Equal("value", KeyValuesParser.GetString(KeyValuesParser.GetBlock(root, "nested"), "inner"));
    }

    [Fact]
    public void FindInstallPrefersManifestPlusFolder()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"D:\SteamLibrary\steamapps\appmanifest_49520.acf",
            @"D:\SteamLibrary\steamapps\common\Borderlands 2",
        };
        var found = SteamLibraries.FindInstall(
            new[] { @"C:\Steam", @"D:\SteamLibrary" },
            "Borderlands 2", "49520",
            p => existing.Contains(p.Replace('/', '\\')));
        // Compare separator-normalized: Path.Combine uses the host separator.
        Assert.Equal(@"D:\SteamLibrary\steamapps\common\Borderlands 2", found?.Replace('/', '\\'));
    }

    [Fact]
    public void FindInstallReturnsNullWhenAbsent()
    {
        var found = SteamLibraries.FindInstall(
            new[] { @"C:\Steam" }, "Borderlands 3", "397540", _ => false);
        Assert.Null(found);
    }
}
