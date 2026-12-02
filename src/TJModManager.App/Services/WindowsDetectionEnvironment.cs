using System.IO;
using Microsoft.Win32;
using TJModManager.Core.Detection;

namespace TJModManager.App.Services;

/// <summary>Windows implementation of the detection environment.</summary>
public sealed class WindowsDetectionEnvironment : IDetectionEnvironment
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? ReadTextFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    public IEnumerable<string> ListFiles(string directory, string pattern)
    {
        try { return Directory.EnumerateFiles(directory, pattern); }
        catch { return Array.Empty<string>(); }
    }

    public string? SteamRoot
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                var path = key?.GetValue("SteamPath") as string;
                if (!string.IsNullOrWhiteSpace(path))
                    return path.Replace('/', '\\').TrimEnd('\\');
            }
            catch { /* fall through to defaults */ }

            foreach (var candidate in new[]
                     {
                         @"C:\Program Files (x86)\Steam",
                         @"C:\Program Files\Steam",
                     })
            {
                if (Directory.Exists(candidate))
                    return candidate;
            }
            return null;
        }
    }

    public string? EpicManifestsDirectory
    {
        get
        {
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            var dir = Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests");
            return Directory.Exists(dir) ? dir : null;
        }
    }
}
