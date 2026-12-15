// A strict reader for the small part of YAML the server-map workflows are written in: block mappings
// and sequences (a sequence item may start a mapping), plain and single-quoted scalars, literal blocks
// ("|"), full-line comments. Anything else (tabs, flow collections, double quotes, anchors, a duplicate
// key, a plain scalar YAML would read differently, an indentation that does not line up) throws, so a
// test that reads a generated file also checks that it stays inside forms every YAML reader agrees on.

using System.Text;

namespace Therion.Workspace.Tests.ServerMaps;

internal sealed class MiniYaml
{
    private readonly List<string> _lines;
    private int _i;

    private MiniYaml(string text)
    {
        if (text.Contains('\t')) throw new FormatException("a tab");
        if (text.Contains('\r')) throw new FormatException("a CR");
        _lines = text.Split('\n').ToList();
    }

    /// <summary>The document: a Dictionary&lt;string, object?&gt;, a List&lt;object?&gt;, a string, or null.</summary>
    public static object? Parse(string text)
    {
        var y = new MiniYaml(text);
        y.SkipInsignificant();
        if (y._i >= y._lines.Count) return null;
        var node = y.Node(Indent(y._lines[y._i]));
        y.SkipInsignificant();
        if (y._i < y._lines.Count) throw new FormatException($"line {y._i + 1}: unexpected '{y._lines[y._i]}'");
        return node;
    }

    private static int Indent(string line) => line.Length - line.TrimStart(' ').Length;

    private static bool Insignificant(string line) => line.Trim().Length == 0 || line.TrimStart().StartsWith('#');

    private void SkipInsignificant()
    {
        while (_i < _lines.Count && Insignificant(_lines[_i])) _i++;
    }

    private object? Node(int indent)
    {
        var line = _lines[_i];
        if (Indent(line) != indent) throw new FormatException($"line {_i + 1}: indentation");
        var text = line.TrimStart(' ');
        return text == "-" || text.StartsWith("- ", StringComparison.Ordinal) ? Sequence(indent) : Mapping(indent);
    }

    private Dictionary<string, object?> Mapping(int indent)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        while (true)
        {
            SkipInsignificant();
            if (_i >= _lines.Count) return map;
            var line = _lines[_i];
            var ind = Indent(line);
            if (ind < indent) return map;
            if (ind > indent) throw new FormatException($"line {_i + 1}: indentation");
            var text = line[ind..];
            if (text.StartsWith("- ", StringComparison.Ordinal)) return map;
            var colon = KeyEnd(text) ?? throw new FormatException($"line {_i + 1}: not 'key: value'");
            var key = Scalar(text[..colon], _i);
            if (key is null || !map.TryAdd(key, null)) throw new FormatException($"line {_i + 1}: duplicate or empty key");
            var rest = text[(colon + 1)..].Trim();
            _i++;
            map[key] = Value(rest, indent);
        }
    }

    /// <summary>The value after "key:" or "- ": inline, a literal block, or a nested node.</summary>
    private object? Value(string rest, int indent)
    {
        if (rest == "|") return Literal(indent);
        if (rest.Length > 0) return Scalar(rest, _i - 1);
        SkipInsignificant();
        if (_i >= _lines.Count || Indent(_lines[_i]) <= indent)
        {
            // A sequence may sit at the same indentation as its key.
            if (_i < _lines.Count && Indent(_lines[_i]) == indent && _lines[_i].TrimStart().StartsWith("- ", StringComparison.Ordinal))
                return Sequence(indent);
            return null;
        }
        return Node(Indent(_lines[_i]));
    }

    private List<object?> Sequence(int indent)
    {
        var list = new List<object?>();
        while (true)
        {
            SkipInsignificant();
            if (_i >= _lines.Count) return list;
            var line = _lines[_i];
            var ind = Indent(line);
            if (ind < indent) return list;
            if (ind > indent) throw new FormatException($"line {_i + 1}: indentation");
            var text = line[ind..];
            if (!(text == "-" || text.StartsWith("- ", StringComparison.Ordinal))) return list;
            var rest = text.Length > 1 ? text[2..] : "";
            if (rest.Trim().Length > 0 && rest.Trim() != "|" && KeyEnd(rest) is not null)
            {
                // "- key: value": a mapping whose keys line up two columns in.
                _lines[_i] = new string(' ', ind + 2) + rest;
                list.Add(Mapping(ind + 2));
                continue;
            }
            _i++;
            list.Add(Value(rest.Trim(), indent));
        }
    }

    private string Literal(int parentIndent)
    {
        var block = new List<string>();
        int? indent = null;
        while (_i < _lines.Count)
        {
            var line = _lines[_i];
            if (line.Trim().Length == 0) { block.Add(""); _i++; continue; }
            var ind = Indent(line);
            if (ind <= parentIndent) break;
            indent ??= ind;
            if (ind < indent) throw new FormatException($"line {_i + 1}: literal block indentation");
            block.Add(line[indent.Value..]);
            _i++;
        }
        while (block.Count > 0 && block[^1].Length == 0) block.RemoveAt(block.Count - 1);
        if (block.Count == 0) throw new FormatException("an empty literal block");
        return string.Join("\n", block) + "\n";
    }

    /// <summary>Where the key of "key: value" (or "key:") ends, outside quotes; null when the text is not one.</summary>
    private static int? KeyEnd(string text)
    {
        bool quoted = false;
        for (int k = 0; k < text.Length; k++)
        {
            var c = text[k];
            if (c == '\'') quoted = !quoted;
            else if (c == ':' && !quoted && (k + 1 == text.Length || text[k + 1] == ' ')) return k;
        }
        return null;
    }

    private static string? Scalar(string raw, int line)
    {
        var s = raw.Trim();
        if (s.Length == 0) return null;
        if (s[0] == '\'')
        {
            if (s.Length < 2 || s[^1] != '\'') throw new FormatException($"line {line + 1}: unterminated quote");
            var inner = s[1..^1];
            var sb = new StringBuilder();
            for (int k = 0; k < inner.Length; k++)
            {
                if (inner[k] == '\'')
                {
                    if (k + 1 < inner.Length && inner[k + 1] == '\'') { sb.Append('\''); k++; continue; }
                    throw new FormatException($"line {line + 1}: a lone quote inside a quoted scalar");
                }
                sb.Append(inner[k]);
            }
            return sb.ToString();
        }
        if ("[]{}&*!%@`\"|>,?".Contains(s[0])) throw new FormatException($"line {line + 1}: '{s}' starts with an indicator");
        if (s.Contains(": ", StringComparison.Ordinal) || s.Contains(" #", StringComparison.Ordinal) || s.EndsWith(':'))
            throw new FormatException($"line {line + 1}: '{s}' is not a plain scalar");
        return s;
    }
}
