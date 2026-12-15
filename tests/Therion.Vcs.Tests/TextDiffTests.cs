using System.Diagnostics;
using System.Text;

namespace Therion.Vcs.Tests;

public class TextDiffTests
{
    private static string[] L(string s) => TextLines.Split(s).Lines;

    /// <summary>Applying the blocks to the left lines gives the right lines.</summary>
    private static void AssertRebuilds(IReadOnlyList<string> left, IReadOnlyList<string> right, IReadOnlyList<DiffBlock> blocks)
    {
        var result = new List<string>();
        int i = 0;
        foreach (var b in blocks)
        {
            Assert.True(b.LeftStart >= i, "blocks are in order");
            while (i < b.LeftStart) result.Add(left[i++]);
            for (int k = 0; k < b.RightCount; k++) result.Add(right[b.RightStart + k]);
            i = b.LeftEnd;
        }
        while (i < left.Count) result.Add(left[i++]);
        Assert.Equal(right, result);
        // Lines outside the blocks really are equal on both sides.
        int li = 0, ri = 0;
        foreach (var b in blocks)
        {
            while (li < b.LeftStart) Assert.Equal(left[li++], right[ri++]);
            li = b.LeftEnd;
            ri = b.RightEnd;
        }
    }

    private static int Lcs(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var t = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                t[i, j] = a[i] == b[j] ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
        return t[0, 0];
    }

    [Fact]
    public void Identical_texts_have_no_blocks()
    {
        var d = TextDiff.Compare("a\nb\n", "a\nb\n");
        Assert.True(d.Identical);
        Assert.False(d.LineEndingsDiffer);
    }

    [Fact]
    public void An_inserted_line_is_one_insertion()
    {
        var blocks = TextDiff.Lines(["a", "b", "c"], ["a", "new", "b", "c"]);
        Assert.Equal([new DiffBlock(1, 0, 1, 1)], blocks);
    }

    [Fact]
    public void A_deleted_line_is_one_deletion()
    {
        var blocks = TextDiff.Lines(["a", "b", "c"], ["a", "c"]);
        Assert.Equal([new DiffBlock(1, 1, 1, 0)], blocks);
    }

    [Fact]
    public void A_changed_line_is_one_replacement()
    {
        var blocks = TextDiff.Lines(["1", "2", "3", "4"], ["1", "two", "3", "4"]);
        Assert.Equal([new DiffBlock(1, 1, 1, 1)], blocks);
    }

    [Fact]
    public void Empty_sides()
    {
        Assert.Equal([new DiffBlock(0, 0, 0, 2)], TextDiff.Lines([], ["a", "b"]));
        Assert.Equal([new DiffBlock(0, 2, 0, 0)], TextDiff.Lines(["a", "b"], []));
        Assert.Empty(TextDiff.Lines([], []));
    }

    [Fact]
    public void A_moved_line_shows_as_a_deletion_and_an_insertion()
    {
        var left = new[] { "x", "a", "b", "y" };
        var right = new[] { "a", "b", "x" };
        var blocks = TextDiff.Lines(left, right);
        AssertRebuilds(left, right, blocks);
        Assert.Equal(left.Length + right.Length - 2 * Lcs(left, right), blocks.Sum(b => b.LeftCount + b.RightCount));
    }

    [Fact]
    public void Line_endings_alone_change_no_line_but_are_reported()
    {
        var d = TextDiff.Compare("a\r\nb\r\n", "a\nb\n");
        Assert.True(d.Identical);
        Assert.True(d.LineEndingsDiffer);
        Assert.Equal("\r\n", d.Left.NewLine);
        Assert.Equal("\n", d.Right.NewLine);
    }

    [Fact]
    public void Mixed_line_endings_split_into_the_same_lines()
    {
        var t = TextLines.Split("a\r\nb\nc\rd");
        Assert.Equal(["a", "b", "c", "d"], t.Lines);
        Assert.True(t.MixedEndings);
        Assert.Equal("\r\n", t.NewLine);
        Assert.Equal([""], TextLines.Split("").Lines);
        Assert.Equal(["a", ""], TextLines.Split("a\n").Lines);
    }

    [Fact]
    public void Latin1_text_compares_by_characters()
    {
        // A Therion file in ISO-8859-1, decoded as the editor decodes it, against an edited copy.
        var latin1 = Encoding.Latin1;
        var before = latin1.GetString(latin1.GetBytes("survey peştera\n  # 12° Nord, à côté\n  1 2 5.0 90 0\n"));
        var after = latin1.GetString(latin1.GetBytes("survey peştera\n  # 12° Nord, à côté\n  1 2 5.5 90 0\n"));
        var d = TextDiff.Compare(before, after);
        Assert.Equal([new DiffBlock(2, 1, 2, 1)], d.Blocks);
        Assert.Equal("  # 12° Nord, à côté", d.Left.Lines[1]);
    }

    [Fact]
    public void Random_edits_give_a_minimal_valid_diff()
    {
        var rng = new Random(1234);
        for (int round = 0; round < 400; round++)
        {
            var left = Enumerable.Range(0, rng.Next(0, 25)).Select(_ => "l" + rng.Next(0, 6)).ToArray();
            var right = left.ToList();
            for (int e = rng.Next(0, 8); e > 0; e--)
            {
                var op = rng.Next(3);
                if (op == 0 || right.Count == 0) right.Insert(rng.Next(0, right.Count + 1), "l" + rng.Next(0, 8));
                else if (op == 1) right.RemoveAt(rng.Next(right.Count));
                else right[rng.Next(right.Count)] = "l" + rng.Next(0, 8);
            }
            var blocks = TextDiff.Lines(left, right, out var gaveUp);
            Assert.False(gaveUp);
            AssertRebuilds(left, right, blocks);
            var cost = blocks.Sum(b => b.LeftCount + b.RightCount);
            Assert.Equal(left.Length + right.Count - 2 * Lcs(left, right), cost);
        }
    }

    [Fact]
    public void A_low_cost_limit_gives_up_but_stays_valid()
    {
        var left = Enumerable.Range(0, 300).Select(i => "a" + i).ToArray();
        var right = Enumerable.Range(0, 300).Select(i => i % 3 == 0 ? "b" + i : "a" + i).ToArray();
        var blocks = TextDiff.Lines(left, right, out var gaveUp, costLimit: 5);
        Assert.True(gaveUp);
        AssertRebuilds(left, right, blocks);
    }

    [Fact]
    public void A_large_file_with_scattered_edits_compares_quickly()
    {
        var left = Enumerable.Range(0, 60_000).Select(i => $"  {i} {i + 1} {i % 37}.{i % 10} {i % 360} {i % 90 - 45}").ToArray();
        var right = left.ToList();
        var rng = new Random(7);
        for (int e = 0; e < 600; e++) right[rng.Next(right.Count)] = "changed " + e;
        for (int e = 0; e < 100; e++) right.Insert(rng.Next(right.Count), "inserted " + e);
        var clock = Stopwatch.StartNew();
        var blocks = TextDiff.Lines(left, right, out var gaveUp);
        clock.Stop();
        Assert.False(gaveUp);
        AssertRebuilds(left, right, blocks);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Two_unrelated_large_files_compare_in_bounded_time()
    {
        var left = Enumerable.Range(0, 20_000).Select(i => "left " + i).ToArray();
        var right = Enumerable.Range(0, 20_000).Select(i => "right " + i).ToArray();
        var clock = Stopwatch.StartNew();
        var blocks = TextDiff.Lines(left, right);
        clock.Stop();
        AssertRebuilds(left, right, blocks);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    [Fact]
    public void LineDiff_marks_the_lines_of_each_side()
    {
        var (l, r) = LineDiff.Changed(["x", "a", "b"], ["a", "b", "y"]);
        Assert.Equal([0], l);
        Assert.Equal([2], r);
    }
}

public class WordDiffTests
{
    private static string Cut(string s, CharRange r) => s.Substring(r.Start, r.Length);

    [Fact]
    public void A_changed_number_is_the_only_changed_word()
    {
        var a = "    1 2 5.0 90 0";
        var b = "    1 2 5.25 90 0";
        var (l, r) = WordDiff.Compare(a, b);
        Assert.Equal(["5.0"], l.Select(x => Cut(a, x)));
        Assert.Equal(["5.25"], r.Select(x => Cut(b, x)));
    }

    [Fact]
    public void Words_with_diacritics_are_whole_words()
    {
        var a = "survey pestera -title \"Peştera Mare\"";
        var b = "survey pestera -title \"Peștera Mică\"";
        var (l, r) = WordDiff.Compare(a, b);
        Assert.Equal(["Peştera Mare"], l.Select(x => Cut(a, x)));
        Assert.Equal(["Peștera Mică"], r.Select(x => Cut(b, x)));
    }

    [Fact]
    public void An_added_word_is_marked_on_the_right_only()
    {
        var a = "fix 1 0 0 0";
        var b = "fix 1 0 0 0 # entrance";
        var (l, r) = WordDiff.Compare(a, b);
        Assert.Empty(l);
        Assert.Equal([" # entrance"], r.Select(x => Cut(b, x)));
    }

    [Fact]
    public void Equal_lines_have_no_marks()
    {
        var (l, r) = WordDiff.Compare("same", "same");
        Assert.Empty(l);
        Assert.Empty(r);
    }

    [Fact]
    public void Station_names_with_dots_and_dashes_are_one_word()
    {
        Assert.Equal(["st-3.1", " ", "x"], WordDiff.Tokens("st-3.1 x").Select(t => "st-3.1 x".Substring(t.Start, t.Length)));
    }
}

public class DiffModelTests
{
    [Fact]
    public void An_insertion_makes_space_on_the_left()
    {
        var m = DiffModel.Build("a\nb\n", "a\nnew1\nnew2\nb\n");
        Assert.Equal([new DiffSpacer(0, 2, false)], m.LeftSpacers);
        Assert.Empty(m.RightSpacers);
        Assert.Equal(DiffLineKind.Added, m.RightLines[1].Kind);
        Assert.Equal(DiffLineKind.Added, m.RightLines[2].Kind);
        Assert.Empty(m.LeftLines);
    }

    [Fact]
    public void A_deletion_at_the_top_makes_space_above_the_first_right_line()
    {
        var m = DiffModel.Build("gone\na\n", "a\n");
        Assert.Equal([new DiffSpacer(0, 1, true)], m.RightSpacers);
        Assert.Equal(DiffLineKind.Removed, m.LeftLines[0].Kind);
    }

    [Fact]
    public void A_replacement_pairs_lines_with_word_marks_and_spaces_the_shorter_side()
    {
        var m = DiffModel.Build("x\n1 2 5.0\ny\n", "x\n1 2 5.5\nextra\ny\n");
        Assert.Equal(DiffLineKind.Changed, m.LeftLines[1].Kind);
        Assert.Equal(DiffLineKind.Changed, m.RightLines[1].Kind);
        Assert.Equal(DiffLineKind.Added, m.RightLines[2].Kind);
        Assert.Equal([new CharRange(4, 3)], m.LeftLines[1].Words);
        Assert.Equal([new DiffSpacer(1, 1, false)], m.LeftSpacers);
    }

    [Fact]
    public void Unified_rows_put_removed_before_added()
    {
        var m = DiffModel.Build("a\nold\nb", "a\nnew\nb");
        var rows = m.Unified();
        Assert.Equal(new[] { DiffLineKind.Same, DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Same }, rows.Select(r => r.Kind));
        Assert.Equal(["a", "old", "new", "b"], rows.Select(r => r.Text));
        Assert.Equal((1, -1), (rows[1].LeftLine, rows[1].RightLine));
        Assert.Equal((-1, 1), (rows[2].LeftLine, rows[2].RightLine));
        Assert.Equal((2, 2), (rows[3].LeftLine, rows[3].RightLine));
    }

    [Fact]
    public void Next_and_previous_change_by_line()
    {
        var m = DiffModel.Build("a\nb\nc\nd\ne\nf", "a\nB\nc\nd\nE\nf");
        Assert.Equal(0, m.NextBlock(-1));
        Assert.Equal(1, m.NextBlock(1));
        Assert.Equal(-1, m.NextBlock(4));
        Assert.Equal(1, m.PreviousBlock(5));
        Assert.Equal(0, m.PreviousBlock(4));
        Assert.Equal(-1, m.PreviousBlock(1));
    }
}

public class DiffRowTests
{
    [Fact]
    public void Both_sides_have_the_same_rows_and_lines_map_across()
    {
        var m = DiffModel.Build("gone\na\nb\nc\n", "a\nb\nnew1\nnew2\nc\n");
        var left = m.RowStarts(left: true);
        var right = m.RowStarts(left: false);
        Assert.Equal(left[^1], right[^1]);
        // "a" is left line 1 and right line 0: the same row.
        Assert.Equal(left[1], right[0] + 1);   // right line 0 carries the space above it
        Assert.Equal(1, DiffModel.LineAtRow(left, left[1]));
        Assert.Equal(0, DiffModel.LineAtRow(right, 0.5));
        Assert.Equal(4, DiffModel.LineAtRow(right, right[4] + 0.2));
    }
}
