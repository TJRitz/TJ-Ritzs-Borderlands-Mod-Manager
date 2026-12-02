using System.Text.Json;

namespace TJModManager.Core.Detection;

/// <summary>One installed app from an Epic Games Launcher manifest (.item JSON).</summary>
public sealed record EpicInstall(string AppName, string DisplayName, string InstallLocation);

/// <summary>Parses Epic Games Launcher manifests.</summary>
public static class EpicManifests
{
    /// <summary>Parses one .item manifest's JSON. Returns null on any malformed input.</summary>
    public static EpicInstall? ParseManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var installLocation = Get(root, "InstallLocation");
            if (string.IsNullOrWhiteSpace(installLocation))
                return null;
            var appName = Get(root, "AppName") ?? string.Empty;
            var displayName = Get(root, "DisplayName") ?? appName;
            return new EpicInstall(appName, displayName, installLocation.Replace('/', '\\').TrimEnd('\\'));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Finds an install whose AppName or DisplayName matches the hint
    /// (case-insensitive contains). Borderlands titles on Epic use display
    /// names like "Borderlands 3"; AppName is an internal id, so the display
    /// name is the reliable match.
    /// </summary>
    public static EpicInstall? Find(IEnumerable<EpicInstall> installs, string displayNameHint)
    {
        foreach (var install in installs)
        {
            if (install.DisplayName.Contains(displayNameHint, StringComparison.OrdinalIgnoreCase) ||
                install.AppName.Contains(displayNameHint, StringComparison.OrdinalIgnoreCase))
                return install;
        }
        return null;
    }

    private static string? Get(JsonElement root, string property)
        => root.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
