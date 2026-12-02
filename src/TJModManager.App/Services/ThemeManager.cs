using System.Windows;
using System.Windows.Media;
using TJModManager.Core.State;

namespace TJModManager.App.Services;

/// <summary>One selectable theme.</summary>
public sealed record ThemeOption(string Id, string DisplayName, string Category, string PaletteUri);

/// <summary>
/// Runtime theme switching via merged-dictionary swapping (editor pattern):
/// Controls.xaml + Icons.xaml stay merged permanently; exactly one palette
/// dictionary is merged at a time and swapped to re-theme live.
/// </summary>
public static class ThemeManager
{
    public const string CustomThemeId = "Custom";

    public static IReadOnlyList<ThemeOption> Themes { get; } = new[]
    {
        new ThemeOption("BorderlandsOrange", "Borderlands Orange", "Presets", "Themes/Palettes/BorderlandsOrange.xaml"),
        new ThemeOption("Light", "Light", "Presets", "Themes/Palettes/Light.xaml"),
        new ThemeOption("HouseOfBalloons", "House of Balloons", "Weeknd Albums", "Themes/Palettes/HouseOfBalloons.xaml"),
        new ThemeOption("KissLand", "Kiss Land", "Weeknd Albums", "Themes/Palettes/KissLand.xaml"),
        new ThemeOption("Starboy", "Starboy", "Weeknd Albums", "Themes/Palettes/Starboy.xaml"),
        new ThemeOption("AfterHours", "After Hours", "Weeknd Albums", "Themes/Palettes/AfterHours.xaml"),
        new ThemeOption("DawnFM", "Dawn FM", "Weeknd Albums", "Themes/Palettes/DawnFM.xaml"),
        new ThemeOption("HurryUpTomorrow", "Hurry Up Tomorrow", "Weeknd Albums", "Themes/Palettes/HurryUpTomorrow.xaml"),
        new ThemeOption(CustomThemeId, "Custom", "Custom", ""),
    };

    /// <summary>The 15 user-recolorable brush roles (TjWarning stays fixed).</summary>
    public static IReadOnlyList<string> CustomBrushKeys { get; } = new[]
    {
        "TjBackground", "TjSurface", "TjSurfaceMuted", "TjText", "TjTextMuted",
        "TjDisabledText", "TjAccent", "TjAccentText", "TjAccentDark", "TjBorder",
        "TjSelection", "TjSelectionText", "TjButtonBackground", "TjButtonHover",
        "TjControlBackground",
    };

    public static ThemeOption OptionFor(string themeId)
        => Themes.FirstOrDefault(t => t.Id == themeId) ?? Themes[0];

    public static void ApplyTheme(string themeId, AppSettings settings)
    {
        try
        {
            var merged = Application.Current.Resources.MergedDictionaries;
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                if (merged[i].Contains("TjBackground"))
                    merged.RemoveAt(i);
            }

            var dict = themeId == CustomThemeId
                ? BuildCustomThemeDictionary(settings)
                : new ResourceDictionary
                {
                    Source = new Uri(OptionFor(themeId).PaletteUri, UriKind.Relative),
                };
            merged.Add(dict);
        }
        catch (Exception ex)
        {
            ErrorLog.Log($"Theme failed to load: {themeId}", ex);
        }
    }

    /// <summary>
    /// Builds the Custom palette: Borderlands Orange values recolored by the
    /// user's picks, so the dictionary is always complete. TjWarning stays
    /// the contrast-verified amber.
    /// </summary>
    private static ResourceDictionary BuildCustomThemeDictionary(AppSettings settings)
    {
        var dict = new ResourceDictionary
        {
            Source = new Uri("Themes/Palettes/BorderlandsOrange.xaml", UriKind.Relative),
        };
        // Clone into a fresh dictionary so edits don't mutate the cached source.
        var clone = new ResourceDictionary();
        foreach (var key in dict.Keys)
            clone[key] = dict[key];

        foreach (var key in CustomBrushKeys)
        {
            if (settings.CustomColors.TryGetValue(key, out var hex) &&
                TryParseColor(hex, out var color))
            {
                clone[key] = new SolidColorBrush(color);
            }
        }
        if (clone["TjBackground"] is SolidColorBrush bg)
            clone["TjBackgroundImage"] = bg;
        if (clone["TjAccent"] is SolidColorBrush accent)
            clone[SystemColors.HighlightBrushKey] = accent;
        if (clone["TjAccentText"] is SolidColorBrush accentText)
            clone[SystemColors.HighlightTextBrushKey] = accentText;
        if (!string.IsNullOrWhiteSpace(settings.CustomTitleFont))
            clone["TjTitleFont"] = new FontFamily(settings.CustomTitleFont);
        return clone;
    }

    public static bool TryParseColor(string hex, out Color color)
    {
        color = default;
        try
        {
            var converted = ColorConverter.ConvertFromString(hex.Trim());
            if (converted is Color c)
            {
                color = c;
                return true;
            }
        }
        catch { /* invalid hex */ }
        return false;
    }

    public static string ColorToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
