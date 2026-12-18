// What one changed hunk of a .th2 sketch did, in a few words for a tooltip: which options of an element
// changed, that only the shape of a line changed, or the first lines it removed and added. Pure text
// work on the hunk and the current file (no Therion parser: the old side is a fragment that would not
// parse); the caller turns the result into words.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Therion.Build.Git;

public enum GitHunkDescriptionKind
{
    /// <summary>Only options of one element changed: <see cref="GitHunkDescription.OldOptions"/> → <see cref="GitHunkDescription.NewOptions"/>.</summary>
    Options,
    /// <summary>Only point rows of one line changed; <see cref="GitHunkDescription.Points"/> rows at most on either side.</summary>
    Shape,
    /// <summary>Anything else: the first removed and added lines (<see cref="GitHunkDescription.OldLines"/>, <see cref="GitHunkDescription.NewLines"/>).</summary>
    Text,
    /// <summary>Lines removed: the first one in <see cref="GitHunkDescription.OldLines"/>, and the points of a removed line when it is one.</summary>
    Removed,
}

/// <summary>
/// The description of one hunk. Lines and option texts are trimmed and cut to
/// <see cref="GitHunkDescriber.MaxLength"/> characters with "…".
/// </summary>
public sealed record GitHunkDescription(GitHunkDescriptionKind Kind)
{
    /// <summary>The changed options as they were (only those that changed or went away); empty when none.</summary>
    public string OldOptions { get; init; } = "";
    /// <summary>The changed options as they are now (only those that changed or are new); empty when none.</summary>
    public string NewOptions { get; init; } = "";
    /// <summary>Shape: the point rows changed; Removed: the point rows of the removed line (0 when not a line).</summary>
    public int Points { get; init; }
    public IReadOnlyList<string> OldLines { get; init; } = [];
    public IReadOnlyList<string> NewLines { get; init; } = [];
}

/// <summary>Describes the hunks of one file against its current text (split once).</summary>
public sealed class GitHunkDescriber
{
    public const int MaxLength = 80;
    /// <summary>At most this many removed and added lines together in a <see cref="GitHunkDescriptionKind.Text"/> description.</summary>
    public const int MaxLines = 3;

    private readonly string[] _lines;
    // For each line of the current file (0-based): the 0-based line of the element it belongs to (a point,
    // the header of a line or area block, a scrap header), or -1 for anything else.
    private readonly int[] _owner;

    public GitHunkDescriber(string? currentText)
    {
        _lines = (currentText ?? "").Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        _owner = new int[_lines.Length];
        int block = -1;
        string? end = null;
        for (int i = 0; i < _lines.Length; i++)
        {
            var key = Keyword(_lines[i]);
            if (end is not null)
            {
                _owner[i] = block;
                if (key == end) end = null;
                continue;
            }
            _owner[i] = -1;
            switch (key)
            {
                case "line" or "area":
                    block = i;
                    end = "end" + key;
                    _owner[i] = i;
                    break;
                case "point" or "scrap":
                    _owner[i] = i;
                    break;
            }
        }
    }

    /// <summary>One-off form of <see cref="Describe(GitLineChange)"/>.</summary>
    public static GitHunkDescription? Describe(GitLineChange change, string? currentText) => new GitHunkDescriber(currentText).Describe(change);

    /// <summary>What <paramref name="change"/> did, or null when the diff was read without its text.</summary>
    public GitHunkDescription? Describe(GitLineChange change)
    {
        var oldRows = Rows(change.OldText);
        var newRows = Rows(change.NewText);
        var old = oldRows.Where(l => l.Length > 0).ToList();
        var now = newRows.Where(l => l.Length > 0).ToList();
        if (old.Count == 0 && now.Count == 0) return null;

        if (change.Kind == GitLineChangeKind.Removed)
        {
            if (InsideBlock(change.FirstLine - 1) && old.All(IsPointRow)) return new(GitHunkDescriptionKind.Shape) { Points = old.Count };
            return Removed(old);
        }

        int owner = OwnerOf(change.FirstLine - 1, change.LastLine - 1);
        if (owner >= 0)
        {
            if (oldRows.Count == newRows.Count && Options(oldRows, newRows, change.FirstLine - 1) is { } options) return options;
            if (IsBlock(owner) && change.FirstLine - 1 > owner && old.Concat(now).All(IsPointRow))
                return new(GitHunkDescriptionKind.Shape) { Points = Math.Max(old.Count, now.Count) };
        }

        int newTake = Math.Min(now.Count, MaxLines - Math.Min(old.Count, 1));
        int oldTake = Math.Min(old.Count, MaxLines - newTake);
        return new(GitHunkDescriptionKind.Text)
        {
            OldLines = old.Take(oldTake).Select(Cut).ToList(),
            NewLines = now.Take(newTake).Select(Cut).ToList(),
        };
    }

    /// <summary>The first removed line; for a removed <c>line</c> block also its point rows.</summary>
    private static GitHunkDescription Removed(IReadOnlyList<string> old)
    {
        int points = 0;
        if (Keyword(old[0]) == "line")
            foreach (var l in old.Skip(1))
            {
                if (Keyword(l) == "endline") break;
                if (IsPointRow(l)) points++;
            }
        return new(GitHunkDescriptionKind.Removed) { OldLines = [Cut(old[0])], Points = points };
    }

    /// <summary>
    /// The options that changed when every line pair is the same element header (same keyword and
    /// positional arguments, only <c>-option</c>s differ) or the same option row inside a line block, and
    /// at least one pair differs; otherwise null.
    /// </summary>
    private GitHunkDescription? Options(IReadOnlyList<string> old, IReadOnlyList<string> now, int firstIndex)
    {
        var before = new List<string>();
        var after = new List<string>();
        for (int k = 0; k < old.Count; k++)
        {
            if (old[k] == now[k]) continue;
            int index = firstIndex + k;
            var o = Tokens(old[k]);
            var n = Tokens(now[k]);
            if (o.Count == 0 || n.Count == 0 || !o[0].Equals(n[0], StringComparison.OrdinalIgnoreCase)) return null;
            if (index < _owner.Length && _owner[index] == index)
            {
                // An element header: keyword and positional arguments, then -options.
                int op = FirstOption(o), np = FirstOption(n);
                if (op != np || !o.Take(op).SequenceEqual(n.Take(np))) return null;
                var oldOpts = OptionGroups(o, op);
                var newOpts = OptionGroups(n, np);
                before.AddRange(oldOpts.Where(g => !newOpts.Contains(g)).Select(g => g.Text));
                after.AddRange(newOpts.Where(g => !oldOpts.Contains(g)).Select(g => g.Text));
            }
            else if (InsideBlock(index) && !IsPointRow(old[k]) && !IsPointRow(now[k]) && !IsNumber(o[0]) && !o[0].StartsWith("end", StringComparison.OrdinalIgnoreCase))
            {
                // An option row of a line point ("smooth off", "subtype pit").
                before.Add(string.Join(' ', o));
                after.Add(string.Join(' ', n));
            }
            else return null;
        }
        if (before.Count == 0 && after.Count == 0) return null;
        return new(GitHunkDescriptionKind.Options) { OldOptions = Cut(string.Join(' ', before)), NewOptions = Cut(string.Join(' ', after)) };
    }

    /// <summary>One <c>-name value…</c> group; <see cref="Occurrence"/> tells repeated names apart.</summary>
    private readonly record struct OptionGroup(string Name, int Occurrence, string Text);

    private static List<OptionGroup> OptionGroups(List<string> tokens, int start)
    {
        var groups = new List<OptionGroup>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = start; i < tokens.Count;)
        {
            int j = i + 1;
            while (j < tokens.Count && !IsOptionName(tokens[j])) j++;
            var name = tokens[i];
            seen[name] = seen.GetValueOrDefault(name) + 1;
            groups.Add(new OptionGroup(name.ToLowerInvariant(), seen[name], string.Join(' ', tokens.Skip(i).Take(j - i))));
            i = j;
        }
        return groups;
    }

    private static int FirstOption(List<string> tokens)
    {
        int i = 0;
        while (i < tokens.Count && !IsOptionName(tokens[i])) i++;
        return i;
    }

    private static bool IsOptionName(string token) => token.Length > 1 && token[0] == '-' && char.IsLetter(token[1]);

    /// <summary>The element all lines of a range belong to (0-based), or -1 when they belong to none or to several.</summary>
    private int OwnerOf(int first, int last)
    {
        if (first < 0 || last >= _owner.Length || last < first) return -1;
        int owner = _owner[first];
        for (int i = first + 1; i <= last; i++)
            if (_owner[i] != owner) return -1;
        return owner;
    }

    private bool IsBlock(int owner) => Keyword(_lines[owner]) is "line" or "area";

    /// <summary>Whether a line lies in the body of a line or area block (not its header).</summary>
    private bool InsideBlock(int index) =>
        index >= 0 && index < _owner.Length && _owner[index] >= 0 && _owner[index] != index && IsBlock(_owner[index]);

    /// <summary>A point row of a line: two or six numbers.</summary>
    internal static bool IsPointRow(string line)
    {
        var t = Tokens(line);
        return t.Count is 2 or 6 && t.All(IsNumber);
    }

    private static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static string? Keyword(string line)
    {
        var t = line.TrimStart();
        int end = 0;
        while (end < t.Length && !char.IsWhiteSpace(t[end])) end++;
        return end == 0 ? null : t[..end].ToLowerInvariant();
    }

    /// <summary>The words of a .th2 line without its comment; <c>"…"</c> and <c>[…]</c> stay one word.</summary>
    internal static List<string> Tokens(string line)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        char close = '\0';
        foreach (var c in line)
        {
            if (close != '\0')
            {
                sb.Append(c);
                if (c == close) close = '\0';
                continue;
            }
            if (c == '#') break;
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            if (c == '"') close = '"';
            else if (c == '[') close = ']';
            sb.Append(c);
        }
        if (sb.Length > 0) tokens.Add(sb.ToString());
        return tokens;
    }

    /// <summary>The lines of a hunk side, trimmed.</summary>
    private static List<string> Rows(string? text) =>
        text is null ? [] : text.Split('\n').Select(l => l.Trim()).ToList();

    internal static string Cut(string s) => s.Length <= MaxLength ? s : s[..(MaxLength - 1)] + "…";
}
