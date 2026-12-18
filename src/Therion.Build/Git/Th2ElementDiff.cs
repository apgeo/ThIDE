// What changed in a .th2 sketch against an older version of it, element by element instead of line by
// line: an element that only moved within the file (Mapiah rewrites the whole file and changes the
// drawing order) is "reordered", not removed in one place and added in another. Both versions are
// parsed into elements (scrap header, point, line, area, join…), matched, and the result is given in
// the line coordinates of the current file, in the same shape as the line diff so the hunk describer
// and the change navigator work on it unchanged. Pure: the caller supplies both texts.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Therion.Syntax;
using Therion.Syntax.Schema;

namespace Therion.Build.Git;

public static class Th2ElementDiff
{
    /// <summary>
    /// The element changes of <paramref name="currentText"/> against <paramref name="baseText"/>, or null
    /// when either does not parse cleanly (parser errors, an unterminated scrap, line or area): the
    /// caller then falls back to the line diff.
    /// <list type="bullet">
    /// <item>Elements are matched within the same scrap (scraps by id, then the rest in order): first by
    /// identical body (whitespace, indentation and line ends do not count), then by kind and <c>-id</c>,
    /// then by kind and type with the nearest first point — but only an element that kept either its
    /// place (first point; an area's border lines) or its header (type and options): one that changed
    /// both is a different element, removed there and added here. A changed <c>-id</c> alone is
    /// therefore still the same element (found by its point), shown as modified.</item>
    /// <item>A matched element with another body is <see cref="GitLineChangeKind.Modified"/> over the rows
    /// that differ (or Added / Removed rows inside it), with their old and new text.</item>
    /// <item>A matched element with the same body is <see cref="GitLineChangeKind.Reordered"/> when it
    /// left the longest run of elements that kept their relative order — so moving one element to the
    /// end flags that one only. Adjacent reordered elements form one change.</item>
    /// <item>An unmatched current element is Added (adjacent ones together); unmatched old elements are
    /// Removed, on the first line of the next element that kept its place (in the same scrap when there
    /// is one, else the last line of the one before), several at the same place together.</item>
    /// </list>
    /// Lines that belong to no element (comments, blank lines, <c>endscrap</c>) are ignored.
    /// </summary>
    public static IReadOnlyList<GitLineChange>? Compute(string? baseText, string? currentText) =>
        Compute(baseText, currentText, ghosts: false)?.Changes;

    /// <summary>
    /// Like <see cref="Compute(string?, string?)"/>, with the outlines of the removed points, lines and
    /// areas as they were in <paramref name="baseText"/> (<see cref="Th2GhostShapes"/>): an area's border
    /// lines are looked up by <c>-id</c> in its old scrap, a scrap has none. The ghosts together stay
    /// within <see cref="Th2GhostShapes.MaxPointsPerLayer"/> points, in file order; one past it has no ghost.
    /// </summary>
    public static Th2SketchChanges? ComputeWithGhosts(string? baseText, string? currentText) =>
        Compute(baseText, currentText, ghosts: true);

    private static Th2SketchChanges? Compute(string? baseText, string? currentText, bool ghosts)
    {
        var old = Th2DiffSketch.Read(baseText ?? "");
        if (old is null) return null;
        var now = Th2DiffSketch.Read(currentText ?? "");
        if (now is null) return null;
        return new Matcher(old, now).Changes(ghosts);
    }

    private sealed class Matcher(Th2DiffSketch old, Th2DiffSketch now)
    {
        private readonly int[] _curToBase = Filled(now.Elements.Count);
        private readonly int[] _baseToCur = Filled(old.Elements.Count);

        private static int[] Filled(int n)
        {
            var a = new int[n];
            Array.Fill(a, -1);
            return a;
        }

        private void Match(int cur, int bas)
        {
            _curToBase[cur] = bas;
            _baseToCur[bas] = cur;
        }

        public Th2SketchChanges Changes(bool ghosts)
        {
            foreach (var (b, c) in PairGroups())
            {
                if (old.Groups[b].Header is { } bh && now.Groups[c].Header is { } ch) Match(ch, bh);
                MatchGroup(old.Groups[b].Members, now.Groups[c].Members);
            }
            var stable = Stable();

            var changes = new List<GitLineChange>();
            foreach (var e in now.Elements)
            {
                int b = _curToBase[e.Index];
                if (b < 0) Append(changes, new GitLineChange(e.FirstLine, e.LastLine, GitLineChangeKind.Added, 0, null, now.Text(e.FirstLine, e.LastLine)));
                else if (old.Elements[b].Body != e.Body) changes.Add(Narrow(old.Elements[b], e));
                else if (!stable[e.Index]) Append(changes, new GitLineChange(e.FirstLine, e.LastLine, GitLineChangeKind.Reordered));
            }
            var removed = Removed(stable, ghosts);
            var all = Sorted(changes.Concat(removed.All));
            return removed.Ghosts.Count == 0
                ? new Th2SketchChanges(all, all, [])
                : new Th2SketchChanges(all, Sorted(changes.Concat(removed.Beside)), removed.Ghosts);
        }

        private static List<GitLineChange> Sorted(IEnumerable<GitLineChange> changes)
        {
            var list = changes.ToList();
            list.Sort((x, y) => x.FirstLine != y.FirstLine ? x.FirstLine.CompareTo(y.FirstLine) : x.LastLine.CompareTo(y.LastLine));
            return list;
        }

        /// <summary>The top level with itself, scraps by id (in order for repeated ids), then the leftovers in order.</summary>
        private IEnumerable<(int Base, int Cur)> PairGroups()
        {
            yield return (0, 0);
            var byId = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            for (int g = 1; g < old.Groups.Count; g++)
            {
                var id = old.Groups[g].ScrapId;
                if (!byId.TryGetValue(id, out var q)) byId[id] = q = new Queue<int>();
                q.Enqueue(g);
            }
            var pairedBase = new bool[old.Groups.Count];
            var leftCur = new List<int>();
            var pairs = new List<(int, int)>();
            for (int g = 1; g < now.Groups.Count; g++)
            {
                if (byId.TryGetValue(now.Groups[g].ScrapId, out var q) && q.Count > 0)
                {
                    int b = q.Dequeue();
                    pairedBase[b] = true;
                    pairs.Add((b, g));
                }
                else leftCur.Add(g);
            }
            var leftBase = Enumerable.Range(1, Math.Max(0, old.Groups.Count - 1)).Where(g => !pairedBase[g]).ToList();
            for (int k = 0; k < Math.Min(leftBase.Count, leftCur.Count); k++) pairs.Add((leftBase[k], leftCur[k]));
            foreach (var p in pairs) yield return p;
        }

        private void MatchGroup(List<int> bases, List<int> curs)
        {
            // 1. Identical body, in order (two identical elements pair up first with first).
            var byBody = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
            foreach (var b in bases)
            {
                if (_baseToCur[b] >= 0) continue;
                var body = old.Elements[b].Body;
                if (!byBody.TryGetValue(body, out var q)) byBody[body] = q = new Queue<int>();
                q.Enqueue(b);
            }
            foreach (var c in curs)
                if (_curToBase[c] < 0 && byBody.TryGetValue(now.Elements[c].Body, out var q) && q.Count > 0) Match(c, q.Dequeue());

            // 2. Same kind and -id.
            var byId = new Dictionary<(string, string), Queue<int>>();
            foreach (var b in bases)
            {
                if (_baseToCur[b] >= 0 || old.Elements[b].Id is not { } id) continue;
                var key = (old.Elements[b].Kind, id);
                if (!byId.TryGetValue(key, out var q)) byId[key] = q = new Queue<int>();
                q.Enqueue(b);
            }
            foreach (var c in curs)
                if (_curToBase[c] < 0 && now.Elements[c].Id is { } id && byId.TryGetValue((now.Elements[c].Kind, id), out var q))
                    while (q.Count > 0)
                    {
                        int b = q.Dequeue();
                        if (_baseToCur[b] >= 0) continue;
                        Match(c, b);
                        break;
                    }

            // 3. Same kind and type and the same place or the same header: the nearest first point, else the first in order.
            var buckets = new Dictionary<(string, string), List<int>>();
            foreach (var b in bases)
            {
                if (_baseToCur[b] >= 0) continue;
                var key = (old.Elements[b].Kind, old.Elements[b].Type);
                if (!buckets.TryGetValue(key, out var list)) buckets[key] = list = new List<int>();
                list.Add(b);
            }
            foreach (var c in curs)
            {
                if (_curToBase[c] >= 0) continue;
                var e = now.Elements[c];
                if (!buckets.TryGetValue((e.Kind, e.Type), out var list) || list.Count == 0) continue;
                int best = -1;
                double bestScore = double.PositiveInfinity;
                for (int k = 0; k < list.Count; k++)
                {
                    var o = old.Elements[list[k]];
                    if (o.Head != e.Head && (o.Place.Length == 0 || o.Place != e.Place)) continue;
                    double score = e.HasPoint && o.HasPoint ? (o.X - e.X) * (o.X - e.X) + (o.Y - e.Y) * (o.Y - e.Y) : double.MaxValue;
                    if (best < 0 || score < bestScore || (score == bestScore && list[k] < list[best]))
                    {
                        best = k;
                        bestScore = score;
                    }
                }
                if (best < 0) continue;
                Match(c, list[best]);
                list[best] = list[^1];
                list.RemoveAt(list.Count - 1);
            }
        }

        /// <summary>
        /// For each current element: whether it kept its place, i.e. it is matched and lies on a longest
        /// run of matched elements whose old order is increasing (O(n log n)).
        /// </summary>
        private bool[] Stable()
        {
            var cur = new List<int>();
            foreach (var e in now.Elements)
                if (_curToBase[e.Index] >= 0) cur.Add(e.Index);
            var tails = new List<int>();            // position in cur of the smallest tail of each run length
            var parent = new int[cur.Count];
            for (int i = 0; i < cur.Count; i++)
            {
                int v = _curToBase[cur[i]];
                int lo = 0, hi = tails.Count;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (_curToBase[cur[tails[mid]]] < v) lo = mid + 1; else hi = mid;
                }
                parent[i] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
            }
            var stable = new bool[now.Elements.Count];
            for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = parent[i]) stable[cur[i]] = true;
            return stable;
        }

        /// <summary>A modified element: only the rows that differ, as the line diff would give them.</summary>
        private GitLineChange Narrow(Th2DiffElement b, Th2DiffElement e)
        {
            var o = old.Rows(b.FirstLine, b.LastLine);
            var n = now.Rows(e.FirstLine, e.LastLine);
            int p = 0;
            while (p < o.Length && p < n.Length && Th2DiffSketch.NormalizeRow(o[p]) == Th2DiffSketch.NormalizeRow(n[p])) p++;
            int s = 0;
            while (s < o.Length - p && s < n.Length - p
                   && Th2DiffSketch.NormalizeRow(o[^(s + 1)]) == Th2DiffSketch.NormalizeRow(n[^(s + 1)])) s++;
            var oldPart = o[p..^s];
            var newPart = n[p..^s];
            string? Join(string[] rows) => rows.Length == 0 ? null : string.Join('\n', rows);
            if (newPart.Length == 0 && oldPart.Length == 0)
                return new GitLineChange(e.FirstLine, e.LastLine, GitLineChangeKind.Modified, 0, Join(o), Join(n));
            if (newPart.Length == 0)
            {
                int line = Math.Min(e.FirstLine + p, e.LastLine);
                return new GitLineChange(line, line, GitLineChangeKind.Removed, oldPart.Length, Join(oldPart));
            }
            int first = e.FirstLine + p, last = first + newPart.Length - 1;
            return oldPart.Length == 0
                ? new GitLineChange(first, last, GitLineChangeKind.Added, 0, null, Join(newPart))
                : new GitLineChange(first, last, GitLineChangeKind.Modified, 0, Join(oldPart), Join(newPart));
        }

        /// <summary>
        /// The unmatched old elements, one change per place they would have been (<c>All</c>); with
        /// <paramref name="ghosts"/>, also those that have an outline and the changes of the rest (<c>Beside</c>).
        /// </summary>
        private (List<GitLineChange> All, List<GitLineChange> Beside, List<Th2Ghost> Ghosts) Removed(bool[] stable, bool ghosts)
        {
            int count = old.Elements.Count;
            bool Kept(int b) => _baseToCur[b] >= 0 && stable[_baseToCur[b]];
            if (Enumerable.Range(0, count).All(b => _baseToCur[b] >= 0)) return ([], [], []);

            // The nearest kept element after and before each old element, in its group and in the file.
            var nextInGroup = Filled(count);
            var prevInGroup = Filled(count);
            foreach (var g in old.Groups)
            {
                int next = -1;
                for (int k = g.Members.Count - 1; k >= 0; k--)
                {
                    nextInGroup[g.Members[k]] = next;
                    if (Kept(g.Members[k])) next = g.Members[k];
                }
                int prev = -1;
                foreach (var b in g.Members)
                {
                    prevInGroup[b] = prev;
                    if (Kept(b)) prev = b;
                }
            }
            var nextInFile = Filled(count);
            var prevInFile = Filled(count);
            for (int b = count - 1, next = -1; b >= 0; b--)
            {
                nextInFile[b] = next;
                if (Kept(b)) next = b;
            }
            for (int b = 0, prev = -1; b < count; b++)
            {
                prevInFile[b] = prev;
                if (Kept(b)) prev = b;
            }

            var groupOf = new int[count];
            for (int g = 0; g < old.Groups.Count; g++)
                foreach (var b in old.Groups[g].Members) groupOf[b] = g;

            var byAnchor = new Dictionary<int, List<int>>();
            var order = new List<int>();
            var ghostList = new List<Th2Ghost>();
            var ghosted = new HashSet<int>();
            int budget = Th2GhostShapes.MaxPointsPerLayer;
            int maxLine = Math.Max(1, now.LineCount);
            for (int b = 0; b < count; b++)
            {
                if (_baseToCur[b] >= 0) continue;
                int line =
                    nextInGroup[b] >= 0 ? now.Elements[_baseToCur[nextInGroup[b]]].FirstLine
                    : prevInGroup[b] >= 0 ? now.Elements[_baseToCur[prevInGroup[b]]].LastLine
                    : nextInFile[b] >= 0 ? now.Elements[_baseToCur[nextInFile[b]]].FirstLine
                    : prevInFile[b] >= 0 ? now.Elements[_baseToCur[prevInFile[b]]].LastLine
                    : 1;
                line = Math.Clamp(line, 1, maxLine);
                var e = old.Elements[b];
                if (!byAnchor.TryGetValue(line, out var at))
                {
                    byAnchor[line] = at = new List<int>();
                    order.Add(line);
                }
                at.Add(b);
                if (ghosts && Ghost(e, groupOf[b]) is { } shape && shape.Points.Count <= budget)
                {
                    budget -= shape.Points.Count;
                    ghosted.Add(b);
                    ghostList.Add(new Th2Ghost(e.Kind, e.Type, e.Id, Change(line, [b]), shape));
                }
            }

            GitLineChange Change(int line, List<int> elements) => new(line, line, GitLineChangeKind.Removed,
                elements.Sum(b => old.Elements[b].LastLine - old.Elements[b].FirstLine + 1),
                string.Join('\n', elements.Select(b => old.Text(old.Elements[b].FirstLine, old.Elements[b].LastLine))));

            var all = order.Select(l => Change(l, byAnchor[l])).ToList();
            if (ghostList.Count == 0) return (all, all, ghostList);
            var beside = new List<GitLineChange>();
            foreach (var l in order)
                if (byAnchor[l].Where(b => !ghosted.Contains(b)).ToList() is { Count: > 0 } rest) beside.Add(Change(l, rest));
            return (all, beside, ghostList);
        }

        /// <summary>The outline of an old element (<paramref name="group"/> is its scrap), or null.</summary>
        private Th2GhostShape? Ghost(Th2DiffElement e, int group) => e.Node switch
        {
            PointObject p => Th2GhostShapes.Point(p),
            LineObject l => Th2GhostShapes.Line(l),
            AreaObject a => Th2GhostShapes.Area(a, id =>
                old.Groups[group].Members.Select(m => old.Elements[m])
                    .FirstOrDefault(m => m.Kind == "line" && string.Equals(m.Id, id, StringComparison.Ordinal))?.Node as LineObject),
            _ => null,
        };

        /// <summary>Adds an Added or Reordered change, joined to the previous one of the same kind when only blank or comment lines lie between.</summary>
        private void Append(List<GitLineChange> changes, GitLineChange change)
        {
            if (changes.Count > 0 && changes[^1] is var last && last.Kind == change.Kind && last.LastLine < change.FirstLine
                && now.OnlyBlankOrComments(last.LastLine + 1, change.FirstLine - 1))
            {
                changes[^1] = last with
                {
                    LastLine = change.LastLine,
                    NewText = change.Kind == GitLineChangeKind.Added ? now.Text(last.FirstLine, change.LastLine) : null,
                };
                return;
            }
            changes.Add(change);
        }
    }
}

/// <summary>
/// One element of a sketch: what it is, its body without whitespace noise, and its rows (1-based, inclusive).
/// <see cref="Head"/> is the element without its place (type and options), <see cref="Place"/> where it is
/// (first point, or an area's border lines; empty when it has none).
/// </summary>
internal sealed record Th2DiffElement(int Index, string Kind, string Type, string? Id, string Body, int FirstLine, int LastLine,
    bool HasPoint, double X, double Y, string Head, string Place)
{
    /// <summary>The parsed element (a point, line or area for its outline); null for a scrap header.</summary>
    public TherionNode? Node { get; init; }
}

/// <summary>The top level (group 0, with the scrap headers) or one scrap: its element indexes in file order.</summary>
internal sealed record Th2DiffGroup(string ScrapId, int? Header, List<int> Members);

/// <summary>A sketch read into elements, with its rows.</summary>
internal sealed class Th2DiffSketch
{
    private static readonly ParserOptions ParseOptions = new(Validation: SchemaValidationOptions.Off);

    private readonly string[] _rows;
    private readonly int[] _rowStart;

    public List<Th2DiffElement> Elements { get; } = new();
    public List<Th2DiffGroup> Groups { get; } = new();

    /// <summary>The number of lines (a final line end does not start another).</summary>
    public int LineCount { get; }

    private Th2DiffSketch(string text)
    {
        var raw = text.Split('\n');
        _rows = new string[raw.Length];
        _rowStart = new int[raw.Length];
        int offset = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            _rowStart[i] = offset;
            offset += raw[i].Length + 1;
            _rows[i] = raw[i].TrimEnd('\r');
        }
        LineCount = text.Length == 0 ? 0 : text.EndsWith('\n') ? raw.Length - 1 : raw.Length;
    }

    /// <summary>The sketch's elements, or null when it does not parse cleanly.</summary>
    public static Th2DiffSketch? Read(string text)
    {
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        ParseResult<TherionFile> parsed;
        try { parsed = new Th2Parser().Parse("sketch.th2", text, ParseOptions); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
        if (parsed.HasErrors || parsed.Value is not { } file) return null;

        var sketch = new Th2DiffSketch(text);
        sketch.Groups.Add(new Th2DiffGroup("", null, new List<int>()));
        foreach (var node in file.Children)
        {
            if (node is ScrapBlock scrap)
            {
                if (!scrap.IsTerminated) return null;
                int line = sketch.LineOf(scrap.Span.StartOffset);
                int header = sketch.Add(0, "scrap", "", scrap.Id, line, line, null);
                var group = new Th2DiffGroup(scrap.Id, header, new List<int>());
                sketch.Groups.Add(group);
                foreach (var child in scrap.Children)
                    if (!sketch.AddNode(sketch.Groups.Count - 1, child)) return null;
            }
            else if (!sketch.AddNode(0, node)) return null;
        }
        return sketch;
    }

    private bool AddNode(int group, TherionNode node)
    {
        if (node is TrivialComment) return true;
        if (node is ScrapBlock or BlockCommand { IsTerminated: false }) return false;
        int first = LineOf(node.Span.StartOffset);
        int last = LineOf(node.Span.StartOffset + Math.Max(0, node.Span.Length - 1));
        switch (node)
        {
            case PointObject p:
                Add(group, "point", p.BaseType, p.Id, first, last, (p.X, p.Y), NormalizeRow(p.PointType + " " + p.OptionsRaw), node: node);
                return true;
            case LineObject l:
                if (!l.IsTerminated || Terminator(last, "endline") is not { } lineEnd) return false;
                Add(group, "line", l.BaseType, l.Id, first, lineEnd, l.Vertices.Length > 0 ? (l.Vertices[0].X, l.Vertices[0].Y) : null, node: node);
                return true;
            case AreaObject a:
                if (!a.IsTerminated || Terminator(last, "endarea") is not { } areaEnd) return false;
                Add(group, "area", a.BaseType, a.Id, first, areaEnd, null, borders: true, node: node);
                return true;
            case TherionCommand cmd:
                Add(group, cmd.Keyword.ToLowerInvariant(), "", null, first, last, null);
                return true;
            default:
                Add(group, "other", "", null, first, last, null);
                return true;
        }
    }

    /// <param name="head">The element without its place; by default its first row.</param>
    /// <param name="borders">The place is the body after the first row (an area's border lines).</param>
    /// <param name="node">The parsed element, kept for its outline.</param>
    private int Add(int group, string kind, string type, string? id, int first, int last, (double X, double Y)? point,
        string? head = null, bool borders = false, TherionNode? node = null)
    {
        var body = new StringBuilder();
        for (int line = first; line <= last; line++)
        {
            var row = NormalizeRow(_rows[line - 1]);
            if (row.Length == 0) continue;
            if (body.Length > 0) body.Append('\n');
            body.Append(row);
        }
        var text = body.ToString();
        int cut = text.IndexOf('\n');
        string place = point is { } pt ? pt.X.ToString("R", CultureInfo.InvariantCulture) + " " + pt.Y.ToString("R", CultureInfo.InvariantCulture)
            : borders && cut >= 0 ? text[(cut + 1)..] : "";
        int index = Elements.Count;
        Elements.Add(new Th2DiffElement(index, kind, type.ToLowerInvariant(), string.IsNullOrEmpty(id) ? null : id, text,
            first, last, point is not null, point?.X ?? 0, point?.Y ?? 0, head ?? (cut >= 0 ? text[..cut] : text), place) { Node = node });
        Groups[group].Members.Add(index);
        return index;
    }

    /// <summary>The 1-based line a character offset lies on.</summary>
    private int LineOf(int offset)
    {
        int i = Array.BinarySearch(_rowStart, offset);
        return (i >= 0 ? i : ~i - 1) + 1;
    }

    /// <summary>The first line from <paramref name="from"/> on whose first word is <paramref name="keyword"/>.</summary>
    private int? Terminator(int from, string keyword)
    {
        for (int line = Math.Max(1, from); line <= _rows.Length; line++)
            if (FirstWord(_rows[line - 1]).Equals(keyword, StringComparison.OrdinalIgnoreCase)) return line;
        return null;
    }

    private static string FirstWord(string row)
    {
        var t = row.AsSpan().Trim();
        int end = 0;
        while (end < t.Length && !char.IsWhiteSpace(t[end])) end++;
        return t[..end].ToString();
    }

    public string[] Rows(int first, int last) => _rows[(first - 1)..last];

    /// <summary>The rows as they are, joined with <c>\n</c>.</summary>
    public string Text(int first, int last) => string.Join('\n', Rows(first, last));

    public bool OnlyBlankOrComments(int first, int last)
    {
        for (int line = first; line <= last; line++)
        {
            var t = _rows[line - 1].AsSpan().TrimStart();
            if (t.Length > 0 && t[0] != '#') return false;
        }
        return true;
    }

    /// <summary>A row without leading, trailing and repeated whitespace (inside quotes it stays as it is).</summary>
    internal static string NormalizeRow(string row)
    {
        var t = row.AsSpan().Trim();
        var sb = new StringBuilder(t.Length);
        bool quoted = false, space = false;
        foreach (var c in t)
        {
            if (!quoted && char.IsWhiteSpace(c)) { space = true; continue; }
            if (space) { sb.Append(' '); space = false; }
            if (c == '"') quoted = !quoted;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
