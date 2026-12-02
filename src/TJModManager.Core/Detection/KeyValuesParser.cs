namespace TJModManager.Core.Detection;

/// <summary>
/// Minimal parser for Valve KeyValues text files (libraryfolders.vdf,
/// appmanifest_*.acf). Produces a nested dictionary: values are either
/// string or Dictionary&lt;string, object&gt;. Keys are case-insensitive.
/// Malformed input yields whatever could be parsed rather than throwing —
/// detection must degrade gracefully, never crash.
/// </summary>
public static class KeyValuesParser
{
    public static Dictionary<string, object> Parse(string text)
    {
        var tokens = Tokenize(text);
        var pos = 0;
        return ParseBlock(tokens, ref pos, topLevel: true);
    }

    private static Dictionary<string, object> ParseBlock(List<string> tokens, ref int pos, bool topLevel)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        while (pos < tokens.Count)
        {
            var key = tokens[pos++];
            if (key == "}")
            {
                if (topLevel) continue;
                return result;
            }
            if (key == "{") continue; // stray brace, skip defensively
            if (pos >= tokens.Count) break;

            var next = tokens[pos];
            if (next == "{")
            {
                pos++;
                result[key] = ParseBlock(tokens, ref pos, topLevel: false);
            }
            else
            {
                pos++;
                result[key] = next;
            }
        }
        return result;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '{' || c == '}')
            {
                tokens.Add(c.ToString());
                i++;
                continue;
            }
            if (c == '"')
            {
                i++;
                var sb = new System.Text.StringBuilder();
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        i++;
                        sb.Append(text[i] switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            _ => text[i],
                        });
                        i++;
                    }
                    else
                    {
                        sb.Append(text[i++]);
                    }
                }
                i++; // closing quote
                tokens.Add(sb.ToString());
                continue;
            }
            // Unquoted token
            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '{' && text[i] != '}')
                i++;
            tokens.Add(text[start..i]);
        }
        return tokens;
    }

    /// <summary>Reads a string value from a parsed block, or null.</summary>
    public static string? GetString(Dictionary<string, object>? block, string key)
        => block is not null && block.TryGetValue(key, out var v) && v is string s ? s : null;

    /// <summary>Reads a nested block, or null.</summary>
    public static Dictionary<string, object>? GetBlock(Dictionary<string, object>? block, string key)
        => block is not null && block.TryGetValue(key, out var v) && v is Dictionary<string, object> d ? d : null;
}
