namespace TJModManager.Core.Parsing;

/// <summary>
/// Minimal YAML parser for the subset used by the bl-sdk site index:
/// front matter (key: value, flow lists/maps, block lists/maps, quoted
/// strings, folded/literal block scalars) and the _data files
/// (categories.yml, reviews.yml). Values surface as string, bool,
/// List&lt;object?&gt;, or Dictionary&lt;string, object?&gt;.
/// </summary>
public static class MiniYaml
{
    /// <summary>Splits a Jekyll file into front-matter YAML and body text.</summary>
    public static (string? FrontMatter, string Body) SplitFrontMatter(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        if (!normalized.StartsWith("---\n") && normalized.TrimStart() != "---")
            return (null, text);
        var start = normalized.IndexOf('\n') + 1;
        var end = normalized.IndexOf("\n---", start, StringComparison.Ordinal);
        if (end < 0) return (null, text);
        var yaml = normalized[start..end];
        var bodyStart = normalized.IndexOf('\n', end + 1);
        var body = bodyStart < 0 ? string.Empty : normalized[(bodyStart + 1)..];
        return (yaml, body);
    }

    public static Dictionary<string, object?> Parse(string yaml)
    {
        var lines = yaml.Replace("\r\n", "\n").Split('\n')
            .Select(StripComment)
            .ToList();
        var pos = 0;
        var result = ParseBlock(lines, ref pos, indent: 0);
        return result as Dictionary<string, object?> ?? new Dictionary<string, object?>();
    }

    public static string? GetString(Dictionary<string, object?>? map, string key)
    {
        if (map is null || !map.TryGetValue(key, out var v)) return null;
        return v switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            _ => null,
        };
    }

    public static bool GetBool(Dictionary<string, object?>? map, string key, bool fallback = false)
    {
        if (map is null || !map.TryGetValue(key, out var v)) return fallback;
        return v switch
        {
            bool b => b,
            string s when bool.TryParse(s, out var parsed) => parsed,
            _ => fallback,
        };
    }

    public static IReadOnlyList<string> GetStringList(Dictionary<string, object?>? map, string key)
    {
        if (map is null || !map.TryGetValue(key, out var v)) return Array.Empty<string>();
        return v switch
        {
            List<object?> list => list.OfType<string>().ToList(),
            string s => new[] { s },
            _ => Array.Empty<string>(),
        };
    }

    public static Dictionary<string, object?>? GetMap(Dictionary<string, object?>? map, string key)
        => map is not null && map.TryGetValue(key, out var v) && v is Dictionary<string, object?> d ? d : null;

    // ---- internals ----

    private sealed record Line(int Indent, string Content);

    private static object? ParseBlock(List<string> rawLines, ref int pos, int indent)
    {
        // Skip blank lines.
        while (pos < rawLines.Count && rawLines[pos].Trim().Length == 0) pos++;
        if (pos >= rawLines.Count) return null;

        var first = Measure(rawLines[pos]);
        if (first.Content.StartsWith("- ") || first.Content == "-")
            return ParseList(rawLines, ref pos, first.Indent);
        return ParseMap(rawLines, ref pos, first.Indent);
    }

    private static Dictionary<string, object?> ParseMap(List<string> lines, ref int pos, int indent)
    {
        var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        while (pos < lines.Count)
        {
            if (lines[pos].Trim().Length == 0) { pos++; continue; }
            var line = Measure(lines[pos]);
            if (line.Indent < indent) break;
            if (line.Indent > indent) { pos++; continue; } // stray deeper line; skip defensively

            var (key, rest) = SplitKey(line.Content);
            if (key is null) { pos++; continue; }
            pos++;

            if (rest.Length == 0)
            {
                // Block value on following lines, or null.
                var nextIndent = PeekIndent(lines, pos);
                if (nextIndent > indent)
                    map[key] = ParseBlock(lines, ref pos, nextIndent);
                else if (nextIndent == indent && IsListItem(lines, pos))
                    map[key] = ParseList(lines, ref pos, indent);
                else
                    map[key] = null;
            }
            else if (rest is ">" or "|" or ">-" or "|-" or ">+" or "|+")
            {
                map[key] = ParseBlockScalar(lines, ref pos, indent, folded: rest.StartsWith('>'));
            }
            else
            {
                map[key] = ParseScalar(rest);
            }
        }
        return map;
    }

    private static List<object?> ParseList(List<string> lines, ref int pos, int indent)
    {
        var list = new List<object?>();
        while (pos < lines.Count)
        {
            if (lines[pos].Trim().Length == 0) { pos++; continue; }
            var line = Measure(lines[pos]);
            if (line.Indent != indent || !(line.Content.StartsWith("- ") || line.Content == "-"))
                break;

            var itemText = line.Content.Length > 1 ? line.Content[2..].Trim() : string.Empty;
            pos++;
            if (itemText.Length == 0)
            {
                var nextIndent = PeekIndent(lines, pos);
                list.Add(nextIndent > indent ? ParseBlock(lines, ref pos, nextIndent) : null);
            }
            else
            {
                var (key, _) = SplitKey(itemText);
                if (key is not null && !itemText.StartsWith('[') && !itemText.StartsWith('{'))
                {
                    // Inline start of a map item: rewrite as a synthetic map.
                    var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    var (_, rest) = SplitKey(itemText);
                    map[key] = rest.Length == 0 ? null : ParseScalar(rest);
                    var nextIndent = PeekIndent(lines, pos);
                    if (nextIndent > indent)
                    {
                        var more = ParseMap(lines, ref pos, nextIndent);
                        foreach (var kv in more) map[kv.Key] = kv.Value;
                    }
                    list.Add(map);
                }
                else
                {
                    list.Add(ParseScalar(itemText));
                }
            }
        }
        return list;
    }

    private static string ParseBlockScalar(List<string> lines, ref int pos, int parentIndent, bool folded)
    {
        var parts = new List<string>();
        var blockIndent = -1;
        while (pos < lines.Count)
        {
            var raw = lines[pos];
            if (raw.Trim().Length == 0) { parts.Add(string.Empty); pos++; continue; }
            var line = Measure(raw);
            if (blockIndent < 0) blockIndent = line.Indent;
            if (line.Indent < blockIndent || line.Indent <= parentIndent) break;
            parts.Add(raw[blockIndent..]);
            pos++;
        }
        while (parts.Count > 0 && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
        return folded ? string.Join(" ", parts.Where(p => p.Length > 0)) : string.Join("\n", parts);
    }

    private static object? ParseScalar(string text)
    {
        text = text.Trim();
        if (text.StartsWith('[') && text.EndsWith(']'))
        {
            var inner = text[1..^1].Trim();
            if (inner.Length == 0) return new List<object?>();
            return SplitFlow(inner).Select(ParseScalar).ToList();
        }
        if (text.StartsWith('{') && text.EndsWith('}'))
        {
            var inner = text[1..^1].Trim();
            var map = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (inner.Length == 0) return map;
            foreach (var pair in SplitFlow(inner))
            {
                var (k, v) = SplitKey(pair);
                if (k is not null) map[k] = ParseScalar(v);
            }
            return map;
        }
        if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
            return text[1..^1].Replace("''", "'");
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            return UnescapeDoubleQuoted(text[1..^1]);
        if (bool.TryParse(text, out var b)) return b;
        if (text is "~" or "null") return null;
        return text;
    }

    private static IEnumerable<string> SplitFlow(string inner)
    {
        var depth = 0;
        var start = 0;
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (inSingle) { if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '"') inDouble = false; continue; }
            switch (c)
            {
                case '\'': inSingle = true; break;
                case '"': inDouble = true; break;
                case '[' or '{': depth++; break;
                case ']' or '}': depth--; break;
                case ',' when depth == 0:
                    yield return inner[start..i].Trim();
                    start = i + 1;
                    break;
            }
        }
        yield return inner[start..].Trim();
    }

    private static (string? Key, string Remainder) SplitKey(string content)
    {
        // Find ": " or trailing ':' outside quotes/flow.
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (inSingle) { if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '"') inDouble = false; continue; }
            if (c == '\'') inSingle = true;
            else if (c == '"') inDouble = true;
            else if (c == ':' && (i == content.Length - 1 || content[i + 1] == ' '))
            {
                var key = content[..i].Trim().Trim('"', '\'');
                if (key.Length == 0) return (null, string.Empty);
                return (key, content[(i + 1)..].Trim());
            }
        }
        return (null, string.Empty);
    }

    private static string UnescapeDoubleQuoted(string s)
        => s.Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", "\n").Replace("\\t", "\t");

    private static Line Measure(string raw)
    {
        var indent = 0;
        while (indent < raw.Length && raw[indent] == ' ') indent++;
        return new Line(indent, raw[indent..].TrimEnd());
    }

    private static int PeekIndent(List<string> lines, int pos)
    {
        var p = pos;
        while (p < lines.Count && lines[p].Trim().Length == 0) p++;
        return p >= lines.Count ? -1 : Measure(lines[p]).Indent;
    }

    private static bool IsListItem(List<string> lines, int pos)
    {
        var p = pos;
        while (p < lines.Count && lines[p].Trim().Length == 0) p++;
        if (p >= lines.Count) return false;
        var content = Measure(lines[p]).Content;
        return content.StartsWith("- ") || content == "-";
    }

    private static string StripComment(string line)
    {
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inSingle) { if (c == '\'') inSingle = false; continue; }
            if (inDouble) { if (c == '"') inDouble = false; continue; }
            if (c == '\'') inSingle = true;
            else if (c == '"') inDouble = true;
            else if (c == '#' && (i == 0 || line[i - 1] == ' '))
                return line[..i].TrimEnd();
        }
        return line;
    }
}
