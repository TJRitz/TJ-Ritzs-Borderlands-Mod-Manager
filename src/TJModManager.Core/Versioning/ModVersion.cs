namespace TJModManager.Core.Versioning;

/// <summary>
/// A mod version. SDK mods use mostly dotted-numeric versions ("1.2.3"),
/// sometimes with a leading "v" or a suffix ("1.0-beta"). Comparison is
/// numeric per segment; a version with a pre-release suffix sorts before the
/// same version without one. Anything unparseable falls back to a
/// case-insensitive ordinal comparison so updates still surface.
/// </summary>
public sealed class ModVersion : IComparable<ModVersion>, IEquatable<ModVersion>
{
    public string Raw { get; }
    public int[] Segments { get; }
    public string Suffix { get; }
    public bool IsNumeric { get; }

    private ModVersion(string raw, int[] segments, string suffix, bool isNumeric)
    {
        Raw = raw;
        Segments = segments;
        Suffix = suffix;
        IsNumeric = isNumeric;
    }

    public static ModVersion Parse(string? text)
    {
        var raw = (text ?? string.Empty).Trim();
        var work = raw;
        if (work.StartsWith("v", StringComparison.OrdinalIgnoreCase) && work.Length > 1 && char.IsDigit(work[1]))
            work = work[1..];

        var suffix = string.Empty;
        var dash = work.IndexOf('-');
        if (dash >= 0)
        {
            suffix = work[(dash + 1)..];
            work = work[..dash];
        }
        var plus = work.IndexOf('+');
        if (plus >= 0)
            work = work[..plus];

        // The SDK compares dotted-integer tuples; wild versions like
        // "1 (8101b8c9)" must still parse by their leading dotted-int prefix.
        var prefixMatch = System.Text.RegularExpressions.Regex.Match(work.Trim(), @"^(\d+(?:\.\d+)*)");
        if (prefixMatch.Success)
        {
            var segments = prefixMatch.Groups[1].Value.Split('.').Select(int.Parse).ToArray();
            return new ModVersion(raw, segments, suffix, isNumeric: true);
        }

        return new ModVersion(raw, Array.Empty<int>(), suffix, isNumeric: false);
    }

    public int CompareTo(ModVersion? other)
    {
        if (other is null) return 1;
        if (IsNumeric && other.IsNumeric)
        {
            var len = Math.Max(Segments.Length, other.Segments.Length);
            for (var i = 0; i < len; i++)
            {
                var a = i < Segments.Length ? Segments[i] : 0;
                var b = i < other.Segments.Length ? other.Segments[i] : 0;
                if (a != b) return a.CompareTo(b);
            }
            // Same numbers: no suffix (release) beats suffix (pre-release).
            if (Suffix.Length == 0 && other.Suffix.Length > 0) return 1;
            if (Suffix.Length > 0 && other.Suffix.Length == 0) return -1;
            return string.Compare(Suffix, other.Suffix, StringComparison.OrdinalIgnoreCase);
        }
        return string.Compare(Raw, other.Raw, StringComparison.OrdinalIgnoreCase);
    }

    public bool Equals(ModVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => Equals(obj as ModVersion);
    public override int GetHashCode() => IsNumeric
        ? HashCode.Combine(string.Join(".", Segments), Suffix.ToLowerInvariant())
        : Raw.ToLowerInvariant().GetHashCode();

    public static bool operator >(ModVersion a, ModVersion b) => a.CompareTo(b) > 0;
    public static bool operator <(ModVersion a, ModVersion b) => a.CompareTo(b) < 0;
    public static bool operator >=(ModVersion a, ModVersion b) => a.CompareTo(b) >= 0;
    public static bool operator <=(ModVersion a, ModVersion b) => a.CompareTo(b) <= 0;

    public override string ToString() => Raw;
}
