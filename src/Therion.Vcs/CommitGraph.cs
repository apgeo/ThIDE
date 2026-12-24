// The history graph as data: commits with their parents in, lanes and lines out. No git runs here, and
// the same commits always give the same picture.
//
// A lane is a column. A row's lines depend only on the rows above it, so a graph can be laid out a page
// at a time: laying out more commits never changes a row that is already on screen, and a line to a
// parent that is not loaded yet simply runs on to the bottom.
//
// With a filter on, most commits are not shown. CommitGraphFold then links each shown commit to its
// nearest shown ancestors; such a link is marked (SkipsCommits), so it is never taken for a parent link.

namespace Therion.Vcs;

/// <summary>A line from a commit down to an older one.</summary>
/// <param name="SkipsCommits">False: <paramref name="Oid"/> is a parent. True: it is an older ancestor, and
/// the commits in between are not shown.</param>
public readonly record struct GraphLink(string Oid, bool SkipsCommits = false);

/// <summary>One commit to lay out, with the older commits it is linked to (its first parent first).</summary>
/// <param name="HiddenBelow">Its history goes on, but no older commit of it is shown.</param>
public sealed record GraphCommit(string Oid, IReadOnlyList<GraphLink> Links, bool HiddenBelow = false)
{
    public static GraphCommit WithParents(string oid, params string[] parents) =>
        new(oid, parents.Select(p => new GraphLink(p)).ToArray());
}

/// <summary>Which part of a row a line crosses.</summary>
public enum GraphLinePart
{
    /// <summary>Down the whole row, in its own lane: it belongs to other commits.</summary>
    Through,
    /// <summary>From the top of its lane to the row's commit.</summary>
    Into,
    /// <summary>From the row's commit to the bottom of its lane.</summary>
    Out,
}

/// <param name="Lane">The line's lane at the row's edge (at the commit it meets the commit's own lane).</param>
public readonly record struct GraphLine(GraphLinePart Part, int Lane, bool SkipsCommits = false);

/// <summary>One row of the graph.</summary>
/// <param name="Lane">The commit's lane, from 0 at the left.</param>
public sealed record GraphRow(string Oid, int Lane, IReadOnlyList<GraphLine> Lines, bool HiddenBelow = false)
{
    /// <summary>How many lanes the row needs (1 for a straight history).</summary>
    public int LaneCount { get; } = Math.Max(Lane, Lines.Count == 0 ? 0 : Lines.Max(l => l.Lane)) + 1;

    /// <summary>How many lines of work run beside each other at this row: its own and those passing by.</summary>
    public int ActiveLanes => 1 + Lines.Count(l => l.Part == GraphLinePart.Through);
}

/// <summary>
/// Puts commits in lanes. Commits come newest first, a commit always before its parents (git's
/// <c>--date-order</c> or <c>--topo-order</c>). The first link of a commit keeps its lane; a lane is
/// free again once its line has reached a commit.
/// </summary>
public sealed class CommitGraphLayout
{
    private struct Slot
    {
        public string? Awaits;
        public bool Skips;
        /// <summary>Kept for a commit nothing leads to yet: no line is drawn.</summary>
        public bool Reserved;
    }

    private readonly List<Slot> _slots = [];

    /// <param name="firstLane">The commit whose line of work gets the leftmost lane (the current branch's
    /// last commit), wherever it is in the list; null: first come, first served.</param>
    public CommitGraphLayout(string? firstLane = null)
    {
        if (firstLane is not null) _slots.Add(new Slot { Awaits = firstLane, Reserved = true });
    }

    /// <summary>The rows of all <paramref name="commits"/> at once.</summary>
    public static IReadOnlyList<GraphRow> Layout(IEnumerable<GraphCommit> commits, string? firstLane = null) =>
        new CommitGraphLayout(firstLane).Append(commits);

    /// <summary>The rows of the next commits, after those already laid out.</summary>
    public IReadOnlyList<GraphRow> Append(IEnumerable<GraphCommit> commits) => commits.Select(Next).ToList();

    private GraphRow Next(GraphCommit commit)
    {
        var lines = new List<GraphLine>();
        int lane = -1;
        for (int i = 0; i < _slots.Count; i++)
        {
            var slot = _slots[i];
            if (slot.Awaits is null) continue;
            if (slot.Awaits != commit.Oid)
            {
                if (!slot.Reserved) lines.Add(new GraphLine(GraphLinePart.Through, i, slot.Skips));
                continue;
            }
            if (lane < 0) lane = i;
            if (!slot.Reserved) lines.Add(new GraphLine(GraphLinePart.Into, i, slot.Skips));
            _slots[i] = default;
        }
        if (lane < 0) lane = FreeSlot();

        for (int n = 0; n < commit.Links.Count; n++)
        {
            var link = commit.Links[n];
            // A further parent joins the line that already leads to it, if there is one of its kind.
            int target = n == 0 ? lane : _slots.FindIndex(s => s.Awaits == link.Oid && (s.Reserved || s.Skips == link.SkipsCommits));
            if (target < 0) target = FreeSlot();
            _slots[target] = new Slot { Awaits = link.Oid, Skips = link.SkipsCommits };
            lines.Add(new GraphLine(GraphLinePart.Out, target, link.SkipsCommits));
        }
        while (_slots.Count > 0 && _slots[^1].Awaits is null) _slots.RemoveAt(_slots.Count - 1);
        return new GraphRow(commit.Oid, lane, lines, commit.HiddenBelow);
    }

    private int FreeSlot()
    {
        var free = _slots.FindIndex(s => s.Awaits is null);
        if (free >= 0) return free;
        _slots.Add(default);
        return _slots.Count - 1;
    }
}

/// <summary>Leaves out the commits a filter hides, and says truthfully how the shown ones hang together.</summary>
public static class CommitGraphFold
{
    /// <summary>A hidden commit stands for at most this many shown ancestors (the newest ones).</summary>
    public const int MaxAncestors = 6;

    /// <summary>How far a check for an ancestor that is reached another way looks.</summary>
    private const int SearchLimit = 64;

    /// <param name="commits">The whole history, newest first, a commit always before its parents.</param>
    /// <param name="isShown">Whether the filter shows a commit.</param>
    /// <param name="anchor">A commit of the history (the current position).</param>
    /// <returns>The shown commits, and the shown commit that stands for <paramref name="anchor"/>: itself or
    /// its newest shown ancestor (null: none).</returns>
    public static (IReadOnlyList<GraphCommit> Commits, string? Anchor) Apply(
        IReadOnlyList<GraphCommit> commits, Func<string, bool> isShown, string? anchor = null)
    {
        var position = new Dictionary<string, int>(commits.Count, StringComparer.Ordinal);
        for (int i = 0; i < commits.Count; i++) position[commits[i].Oid] = i;

        // Oldest first, so that what a parent stands for is known: a shown commit for itself, a hidden
        // one for the nearest shown ancestors (positions, ascending: newest first).
        var standsFor = new int[commits.Count][];
        var links = new Dictionary<int, int[]>();
        var shown = new List<GraphCommit>();
        for (int i = commits.Count - 1; i >= 0; i--)
        {
            var c = commits[i];
            if (!isShown(c.Oid))
            {
                standsFor[i] = Nearest(c, position, standsFor, links);
                continue;
            }
            standsFor[i] = [i];
            var parents = new HashSet<int>();
            var result = new List<GraphLink>();
            var targets = new List<int>();
            var direct = c.Links.Where(l => position.TryGetValue(l.Oid, out var p) && standsFor[p] is [var self] && self == p)
                .Select(l => position[l.Oid]).ToHashSet();
            foreach (var link in c.Links)
            {
                if (!position.TryGetValue(link.Oid, out var p)) { result.Add(link); continue; }   // not in the history given: the line stays open
                if (direct.Contains(p))
                {
                    if (parents.Add(p)) { result.Add(new GraphLink(link.Oid, link.SkipsCommits)); targets.Add(p); }
                    continue;
                }
                foreach (var a in standsFor[p])
                {
                    if (direct.Contains(a) || !parents.Add(a)) continue;
                    result.Add(new GraphLink(commits[a].Oid, SkipsCommits: true));
                    targets.Add(a);
                }
            }
            // A dashed line to a commit that another line leads to anyway says nothing.
            for (int k = targets.Count - 1; k >= 0 && targets.Count > 1; k--)
            {
                var a = targets[k];
                if (direct.Contains(a) || !targets.Any(t => t < a && Reaches(t, a, links))) continue;
                targets.RemoveAt(k);
                result.RemoveAll(l => l.Oid == commits[a].Oid);
            }
            if (targets.Count > 0) links[i] = targets.ToArray();
            shown.Add(new GraphCommit(c.Oid, result, HiddenBelow: result.Count == 0 && c.Links.Count > 0));
        }
        shown.Reverse();
        string? stand = anchor is not null && position.TryGetValue(anchor, out var at) && standsFor[at].Length > 0
            ? commits[standsFor[at][0]].Oid : null;
        return (shown, stand);
    }

    private static int[] Nearest(GraphCommit hidden, Dictionary<string, int> position, int[][] standsFor, Dictionary<int, int[]> links)
    {
        int[]? only = null;
        List<int>? many = null;
        foreach (var link in hidden.Links)
        {
            if (!position.TryGetValue(link.Oid, out var p) || standsFor[p].Length == 0) continue;
            if (only is null) only = standsFor[p];
            else (many ??= [.. only]).AddRange(standsFor[p]);
        }
        if (many is null) return only ?? [];
        var sorted = many.Distinct().Order().ToList();
        for (int k = sorted.Count - 1; k > 0; k--)
            if (sorted.Take(k).Any(t => Reaches(t, sorted[k], links))) sorted.RemoveAt(k);
        return sorted.Take(MaxAncestors).ToArray();
    }

    /// <summary>Whether the lines lead from one shown commit down to an older one (a bounded search: when
    /// it gives up the answer is no, and one line more is drawn than needed).</summary>
    private static bool Reaches(int from, int to, Dictionary<int, int[]> links)
    {
        var seen = new HashSet<int> { from };
        var next = new Stack<int>([from]);
        while (next.Count > 0 && seen.Count <= SearchLimit)
        {
            if (!links.TryGetValue(next.Pop(), out var targets)) continue;
            foreach (var t in targets)
            {
                if (t == to) return true;
                if (t < to && seen.Add(t)) next.Push(t);
            }
        }
        return false;
    }
}
