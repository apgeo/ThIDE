// The history graph's layout and folding, as pure data. A row is written "lane | lines": > a line that
// comes in, < one that goes out, = one that passes by, each with its lane, and ~ when it skips commits.

namespace Therion.Vcs.Tests;

public sealed class CommitGraphTests
{
    private static GraphCommit C(string oid, params string[] parents) => GraphCommit.WithParents(oid, parents);

    private static string Text(GraphRow r) => r.Oid + " " + r.Lane + " | " + string.Join(' ', r.Lines.Select(l =>
        (l.Part switch { GraphLinePart.Into => ">", GraphLinePart.Out => "<", _ => "=" }) + l.Lane + (l.SkipsCommits ? "~" : "")))
        + (r.HiddenBelow ? " ..." : "");

    private static string[] Lay(params GraphCommit[] commits) => CommitGraphLayout.Layout(commits).Select(Text).ToArray();

    [Fact]
    public void A_straight_history_is_one_lane()
    {
        var rows = CommitGraphLayout.Layout([C("c", "b"), C("b", "a"), C("a")]);
        Assert.Equal(["c 0 | <0", "b 0 | >0 <0", "a 0 | >0"], rows.Select(Text));
        Assert.All(rows, r => Assert.Equal((1, 1), (r.LaneCount, r.ActiveLanes)));
    }

    [Fact]
    public void A_branch_and_its_merge() =>
        Assert.Equal(["m 0 | <0 <1", "side 1 | =0 >1 <1", "main 0 | >0 =1 <0", "base 0 | >0 >1"],
            Lay(C("m", "main", "side"), C("side", "base"), C("main", "base"), C("base")));

    [Fact]
    public void Criss_cross_merges()
    {
        // Two branches that each merged the other's first commit.
        GraphCommit[] commits = [C("m1", "a1", "b1"), C("m2", "b1", "a1"), C("a1", "r"), C("b1", "r"), C("r")];
        Assert.Equal(["m1 0 | <0 <1", "m2 2 | =0 =1 <2 <0", "a1 0 | >0 =1 =2 <0", "b1 1 | =0 >1 >2 <1", "r 0 | >0 >1"], Lay(commits));
        AssertSameGraph(commits, CommitGraphLayout.Layout(commits));
    }

    [Fact]
    public void An_octopus_merge_has_a_lane_for_each_parent() =>
        Assert.Equal(["o 0 | <0 <1 <2 <3", "d 3 | =0 =1 =2 >3 <3", "c 2 | =0 =1 >2 =3 <2", "b 1 | =0 >1 =2 =3 <1", "a 0 | >0 =1 =2 =3 <0", "r 0 | >0 >1 >2 >3"],
            Lay(C("o", "a", "b", "c", "d"), C("d", "r"), C("c", "r"), C("b", "r"), C("a", "r"), C("r")));

    [Fact]
    public void Several_roots_free_their_lanes() =>
        // An unrelated history merged in, and one that nothing joins.
        Assert.Equal(["m 0 | <0 <1", "x 1 | =0 >1", "a 0 | >0 <0", "lone 1 | =0", "r 0 | >0"],
            Lay(C("m", "a", "x"), C("x"), C("a", "r"), C("lone"), C("r")));

    [Fact]
    public void A_parent_outside_the_page_keeps_its_line_open_and_the_next_page_joins_it()
    {
        var layout = new CommitGraphLayout();
        Assert.Equal(["m 0 | <0 <1", "a 0 | >0 =1 <0"], layout.Append([C("m", "a", "old"), C("a", "older")]).Select(Text));
        Assert.Equal(["old 1 | =0 >1 <1", "older 0 | >0 >1"], layout.Append([C("old", "older"), C("older")]).Select(Text));
    }

    [Fact]
    public void The_current_branch_keeps_the_left_lane_under_newer_work_of_others()
    {
        var rows = CommitGraphLayout.Layout([C("theirs", "head"), C("other", "r"), C("head", "r"), C("r")], firstLane: "head");
        Assert.Equal(["theirs 1 | <1", "other 2 | =1 <2", "head 0 | >1 =2 <0", "r 0 | >0 >2"], rows.Select(Text));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Pages_give_the_same_rows_as_the_whole_and_the_lines_lead_to_the_parents(int seed)
    {
        var commits = Invented(seed, 400);
        var whole = CommitGraphLayout.Layout(commits, commits[7].Oid);
        AssertSameGraph(commits, whole);
        foreach (var size in new[] { 1, 7, 100 })
        {
            var layout = new CommitGraphLayout(commits[7].Oid);
            var paged = commits.Chunk(size).SelectMany(layout.Append).ToList();
            Assert.Equal(whole.Select(Text), paged.Select(Text));
        }
    }

    // ---- folding -----------------------------------------------------------------------------

    private static string[] Fold(GraphCommit[] commits, params string[] shown) =>
        CommitGraphFold.Apply(commits, shown.Contains).Commits
            .Select(c => c.Oid + ":" + string.Join(',', c.Links.Select(l => l.Oid + (l.SkipsCommits ? "~" : ""))) + (c.HiddenBelow ? "..." : "")).ToArray();

    [Fact]
    public void Hidden_commits_are_bridged_by_a_marked_link()
    {
        GraphCommit[] line = [C("e", "d"), C("d", "c"), C("c", "b"), C("b", "a"), C("a")];
        Assert.Equal(["e:d", "d:b~", "b:..."], Fold(line, "e", "d", "b"));
        Assert.Equal(["a:"], Fold(line, "a"));   // the first commit: nothing is hidden below it
        Assert.Equal([], Fold(line));
    }

    [Fact]
    public void A_hidden_merge_leads_to_both_sides_and_a_link_that_says_nothing_new_is_left_out()
    {
        GraphCommit[] g = [C("top", "m"), C("m", "x", "y"), C("y", "r"), C("x", "r"), C("r")];
        Assert.Equal(["top:y~,x~", "y:r", "x:r", "r:"], Fold(g, "top", "x", "y", "r"));
        Assert.Equal(["top:x~", "x:r", "r:"], Fold(g, "top", "x", "r"));
        // A shown merge keeps its true parent; the hidden side's r is reached through it.
        Assert.Equal(["m:x", "x:r", "r:"], Fold(g, "m", "x", "r"));
    }

    [Fact]
    public void The_anchor_is_the_newest_shown_commit_of_the_current_position()
    {
        GraphCommit[] g = [C("other", "r"), C("head", "p"), C("p", "r"), C("r")];
        Assert.Equal("p", CommitGraphFold.Apply(g, o => o is "p" or "other", "head").Anchor);
        Assert.Null(CommitGraphFold.Apply(g, o => o is "other", "head").Anchor);
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 5)]
    [InlineData(3, 20)]
    public void Folded_links_are_never_false(int seed, int oneIn)
    {
        var commits = Invented(seed, 400);
        var parents = commits.ToDictionary(c => c.Oid, c => c.Links.Select(l => l.Oid).ToHashSet());
        var random = new Random(seed);
        var shown = commits.Where(_ => random.Next(oneIn) == 0).Select(c => c.Oid).ToHashSet();
        var folded = CommitGraphFold.Apply(commits, shown.Contains).Commits;
        Assert.Equal(commits.Select(c => c.Oid).Where(shown.Contains), folded.Select(c => c.Oid));
        foreach (var c in folded)
        {
            // Every shown parent is linked as one.
            Assert.Equal(parents[c.Oid].Where(shown.Contains).Order(), c.Links.Where(l => !l.SkipsCommits).Select(l => l.Oid).Order());
            foreach (var l in c.Links.Where(l => l.SkipsCommits))
            {
                Assert.DoesNotContain(l.Oid, parents[c.Oid]);
                Assert.True(IsAncestor(l.Oid, c.Oid));
            }
        }
        AssertSameGraph(folded, CommitGraphLayout.Layout(folded));

        bool IsAncestor(string old, string from)
        {
            var seen = new HashSet<string>();
            var next = new Stack<string>([from]);
            while (next.Count > 0)
                foreach (var p in parents[next.Pop()])
                {
                    if (p == old) return true;
                    if (seen.Add(p)) next.Push(p);
                }
            return false;
        }
    }

    /// <summary>An invented history of a few branches that split and join; newest first.</summary>
    private static GraphCommit[] Invented(int seed, int count)
    {
        var random = new Random(seed);
        var tips = new List<string>();
        var list = new List<GraphCommit>();
        for (int i = 0; i < count; i++)
        {
            var oid = "c" + i;
            if (tips.Count == 0 || random.Next(60) == 0) { list.Add(C(oid)); tips.Add(oid); continue; }
            var at = random.Next(tips.Count);
            var kind = random.Next(10);
            if (kind < 2 && tips.Count < 8) { list.Add(C(oid, tips[at])); tips.Add(oid); }
            else if (kind < 5 && tips.Count > 2)
            {
                var others = tips.Where((_, k) => k != at).OrderBy(_ => random.Next()).Take(1 + random.Next(2)).ToArray();
                list.Add(C(oid, [tips[at], .. others]));
                tips[at] = oid;
                tips.Remove(others[0]);
            }
            else { list.Add(C(oid, tips[at])); tips[at] = oid; }
        }
        list.Reverse();
        return [.. list];
    }

    /// <summary>Follows the lines down the rows: each must lead from a commit to one it is linked to.</summary>
    private static void AssertSameGraph(IReadOnlyList<GraphCommit> commits, IReadOnlyList<GraphRow> rows)
    {
        var running = new Dictionary<int, List<(string From, bool Skips)>>();
        var drawn = new List<string>();
        foreach (var row in rows)
        {
            foreach (var l in row.Lines.Where(l => l.Part == GraphLinePart.Into))
            {
                Assert.True(running.Remove(l.Lane, out var from));
                drawn.AddRange(from!.Select(f => f.From + ">" + row.Oid + f.Skips));
            }
            // What is still running passes by, and nothing else does.
            Assert.Equal(running.Keys.Order(), row.Lines.Where(l => l.Part == GraphLinePart.Through).Select(l => l.Lane).Order());
            Assert.DoesNotContain(row.Lane, running.Keys);
            foreach (var l in row.Lines.Where(l => l.Part == GraphLinePart.Out))
            {
                if (!running.TryGetValue(l.Lane, out var from)) running[l.Lane] = from = [];
                Assert.All(from, f => Assert.Equal(l.SkipsCommits, f.Skips));
                from.Add((row.Oid, l.SkipsCommits));
            }
        }
        Assert.Empty(running);
        Assert.Equal(commits.SelectMany(c => c.Links.Select(l => c.Oid + ">" + l.Oid + l.SkipsCommits)).Order(), drawn.Order());
    }
}
