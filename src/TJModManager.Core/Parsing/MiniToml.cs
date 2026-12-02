namespace TJModManager.Core.Parsing;

/// <summary>
/// Minimal TOML parser covering the subset used by SDK mod pyproject.toml
/// files: tables, dotted tables, strings (basic/literal/multiline), integers,
/// booleans, arrays, inline tables, comments. Values surface as string,
/// long, double, bool, List&lt;object?&gt;, or Dictionary&lt;string, object?&gt;.
/// Malformed input throws FormatException; callers treat that as "no metadata".
/// </summary>
public static class MiniToml
{
    public static Dictionary<string, object?> Parse(string text)
    {
        var parser = new Parser(text);
        return parser.ParseDocument();
    }

    public static Dictionary<string, object?>? GetTable(Dictionary<string, object?>? table, params string[] path)
    {
        var current = table;
        foreach (var key in path)
        {
            if (current is null) return null;
            if (!current.TryGetValue(key, out var v) || v is not Dictionary<string, object?> next)
                return null;
            current = next;
        }
        return current;
    }

    public static string? GetString(Dictionary<string, object?>? table, string key)
        => table is not null && table.TryGetValue(key, out var v) && v is string s ? s : null;

    public static bool GetBool(Dictionary<string, object?>? table, string key, bool fallback = false)
        => table is not null && table.TryGetValue(key, out var v) && v is bool b ? b : fallback;

    public static IReadOnlyList<string> GetStringArray(Dictionary<string, object?>? table, string key)
    {
        if (table is null || !table.TryGetValue(key, out var v) || v is not List<object?> list)
            return Array.Empty<string>();
        return list.OfType<string>().ToList();
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;

        public Parser(string text) => _text = text.Replace("\r\n", "\n");

        public Dictionary<string, object?> ParseDocument()
        {
            var root = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var current = root;
            while (true)
            {
                SkipWhitespaceAndComments(newlines: true);
                if (_pos >= _text.Length) break;
                if (_text[_pos] == '[')
                {
                    current = ParseTableHeader(root);
                }
                else
                {
                    ParseKeyValue(current);
                }
            }
            return root;
        }

        private Dictionary<string, object?> ParseTableHeader(Dictionary<string, object?> root)
        {
            Expect('[');
            var isArrayOfTables = Peek() == '[';
            if (isArrayOfTables) _pos++;
            var path = ParseKeyPath();
            Expect(']');
            if (isArrayOfTables) Expect(']');

            var current = root;
            for (var i = 0; i < path.Count; i++)
            {
                var segment = path[i];
                var isLast = i == path.Count - 1;
                if (isLast && isArrayOfTables)
                {
                    // [[a.b]] appends a fresh table to the list at a.b.
                    if (!current.TryGetValue(segment, out var existing) || existing is not List<object?> list)
                    {
                        list = new List<object?>();
                        current[segment] = list;
                    }
                    var item = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    list.Add(item);
                    return item;
                }
                if (!current.TryGetValue(segment, out var existingValue))
                {
                    var next = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    current[segment] = next;
                    current = next;
                }
                else if (existingValue is Dictionary<string, object?> dict)
                {
                    current = dict;
                }
                else if (existingValue is List<object?> tables &&
                         tables.LastOrDefault() is Dictionary<string, object?> lastTable)
                {
                    // [a.b] after [[a]] targets the latest array element.
                    current = lastTable;
                }
                else
                {
                    var next = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    current[segment] = next;
                    current = next;
                }
            }
            return current;
        }

        private void ParseKeyValue(Dictionary<string, object?> table)
        {
            var path = ParseKeyPath();
            SkipInlineWhitespace();
            Expect('=');
            SkipInlineWhitespace();
            var value = ParseValue();
            var target = table;
            for (var i = 0; i < path.Count - 1; i++)
            {
                if (!target.TryGetValue(path[i], out var existing) || existing is not Dictionary<string, object?> next)
                {
                    next = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                    target[path[i]] = next;
                }
                target = next;
            }
            target[path[^1]] = value;
        }

        private List<string> ParseKeyPath()
        {
            var path = new List<string>();
            while (true)
            {
                SkipInlineWhitespace();
                path.Add(ParseKey());
                SkipInlineWhitespace();
                if (Peek() == '.') { _pos++; continue; }
                break;
            }
            return path;
        }

        private string ParseKey()
        {
            if (Peek() == '"') return ParseBasicString();
            if (Peek() == '\'') return ParseLiteralString();
            var start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] is '_' or '-'))
                _pos++;
            if (_pos == start) throw new FormatException($"Expected a key at position {_pos}.");
            return _text[start.._pos];
        }

        private object? ParseValue()
        {
            var c = Peek();
            return c switch
            {
                '"' => ParseString(),
                '\'' => ParseString(),
                '[' => ParseArray(),
                '{' => ParseInlineTable(),
                _ => ParseBareValue(),
            };
        }

        private string ParseString()
        {
            if (StartsWith("\"\"\"")) return ParseMultilineString('"');
            if (StartsWith("'''")) return ParseMultilineString('\'');
            return Peek() == '"' ? ParseBasicString() : ParseLiteralString();
        }

        private string ParseBasicString()
        {
            Expect('"');
            var sb = new System.Text.StringBuilder();
            while (_pos < _text.Length)
            {
                var c = _text[_pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && _pos < _text.Length)
                {
                    var esc = _text[_pos++];
                    sb.Append(esc switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        '\\' => '\\',
                        '"' => '"',
                        'u' => ParseUnicodeEscape(4),
                        'U' => ParseUnicodeEscape(8),
                        _ => esc,
                    });
                }
                else sb.Append(c);
            }
            throw new FormatException("Unterminated string.");
        }

        private char ParseUnicodeEscape(int digits)
        {
            if (_pos + digits > _text.Length) throw new FormatException("Bad unicode escape.");
            var hex = _text.Substring(_pos, digits);
            _pos += digits;
            return (char)Convert.ToInt32(hex, 16);
        }

        private string ParseLiteralString()
        {
            Expect('\'');
            var start = _pos;
            while (_pos < _text.Length && _text[_pos] != '\'') _pos++;
            if (_pos >= _text.Length) throw new FormatException("Unterminated literal string.");
            var value = _text[start.._pos];
            _pos++;
            return value;
        }

        private string ParseMultilineString(char quote)
        {
            var delim = new string(quote, 3);
            _pos += 3;
            if (Peek() == '\n') _pos++; // first newline is trimmed
            var end = _text.IndexOf(delim, _pos, StringComparison.Ordinal);
            if (end < 0) throw new FormatException("Unterminated multiline string.");
            var raw = _text[_pos..end];
            _pos = end + 3;
            if (quote == '"')
            {
                // Process escapes + line-ending backslash.
                var sb = new System.Text.StringBuilder();
                for (var i = 0; i < raw.Length; i++)
                {
                    if (raw[i] == '\\' && i + 1 < raw.Length)
                    {
                        var next = raw[i + 1];
                        if (next is '\n' or ' ' or '\t' or '\r')
                        {
                            // Line-ending backslash: skip it and following whitespace/newlines.
                            i++;
                            while (i < raw.Length && raw[i] is ' ' or '\t' or '\n' or '\r') i++;
                            i--;
                            continue;
                        }
                        sb.Append(next switch
                        {
                            'n' => '\n',
                            't' => '\t',
                            'r' => '\r',
                            '\\' => '\\',
                            '"' => '"',
                            _ => next,
                        });
                        i++;
                    }
                    else sb.Append(raw[i]);
                }
                return sb.ToString();
            }
            return raw;
        }

        private List<object?> ParseArray()
        {
            Expect('[');
            var list = new List<object?>();
            while (true)
            {
                SkipWhitespaceAndComments(newlines: true);
                if (Peek() == ']') { _pos++; return list; }
                list.Add(ParseValue());
                SkipWhitespaceAndComments(newlines: true);
                if (Peek() == ',') { _pos++; continue; }
                if (Peek() == ']') { _pos++; return list; }
                throw new FormatException($"Expected ',' or ']' in array at position {_pos}.");
            }
        }

        private Dictionary<string, object?> ParseInlineTable()
        {
            Expect('{');
            var table = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                SkipInlineWhitespace();
                if (Peek() == '}') { _pos++; return table; }
                ParseKeyValue(table);
                SkipInlineWhitespace();
                if (Peek() == ',') { _pos++; continue; }
                if (Peek() == '}') { _pos++; return table; }
                throw new FormatException($"Expected ',' or '}}' in inline table at position {_pos}.");
            }
        }

        private object? ParseBareValue()
        {
            var start = _pos;
            while (_pos < _text.Length && _text[_pos] is not ('\n' or ',' or ']' or '}' or '#'))
                _pos++;
            var raw = _text[start.._pos].Trim();
            if (raw == "true") return true;
            if (raw == "false") return false;
            if (long.TryParse(raw.Replace("_", ""), out var l)) return l;
            if (double.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
            if (raw.Length == 0) throw new FormatException($"Expected a value at position {start}.");
            return raw; // dates and anything else: keep as string
        }

        private char Peek() => _pos < _text.Length ? _text[_pos] : '\0';

        private bool StartsWith(string s) => _text.AsSpan(_pos).StartsWith(s, StringComparison.Ordinal);

        private void Expect(char c)
        {
            if (Peek() != c) throw new FormatException($"Expected '{c}' at position {_pos}.");
            _pos++;
        }

        private void SkipInlineWhitespace()
        {
            while (_pos < _text.Length && _text[_pos] is ' ' or '\t') _pos++;
        }

        private void SkipWhitespaceAndComments(bool newlines)
        {
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (c is ' ' or '\t' or '\r' || (newlines && c == '\n')) { _pos++; continue; }
                if (c == '#')
                {
                    while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
                    continue;
                }
                break;
            }
        }
    }
}
