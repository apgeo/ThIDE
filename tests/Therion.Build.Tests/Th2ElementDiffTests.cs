// The element-aware diff of a sketch: moved elements are "reordered", not removed and added; changed
// ones are modified with the rows that differ; on small invented sketches, plus one generated sketch
// of about 5000 elements for speed.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Therion.Build.Git;
using Xunit.Abstractions;

namespace Therion.Build.Tests;

public sealed class Th2ElementDiffTests(ITestOutputHelper output)
{
    // Lines 1–10.
    private static readonly string Base = """
        encoding utf-8
        scrap s1 -projection plan
          point 10 20 station -name 1
          point 30 40 station -name 2
          line wall -id w1
            0 0
            10 0
          endline
          point 50 60 label -text "A  b"
        endscrap

        """.ReplaceLineEndings("\n");

    private static IReadOnlyList<GitLineChange> Diff(string old, string now) =>
        Assert.IsAssignableFrom<IReadOnlyList<GitLineChange>>(Th2ElementDiff.Compute(old, now));

    private static string Lines(params string[] rows) => string.Join('\n', rows) + "\n";

    [Fact]
    public void Moving_one_element_to_the_end_flags_only_that_element_as_reordered()
    {
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  point 30 40 station -name 2",
            "  line wall -id w1",
            "    0 0",
            "    10 0",
            "  endline",
            "  point 50 60 label -text \"A  b\"",
            "  point 10 20 station -name 1",
            "endscrap");
        Assert.Equal([new GitLineChange(9, 9, GitLineChangeKind.Reordered)], Diff(Base, now));
    }

    [Fact]
    public void Moving_the_last_of_several_elements_to_the_front_flags_only_that_one()
    {
        var points = Enumerable.Range(1, 6).Select(i => $"  point {i * 10} 0 station -name {i}").ToArray();
        var old = Lines(["scrap s1", .. points, "endscrap"]);
        var now = Lines(["scrap s1", points[5], .. points[..5], "endscrap"]);
        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Reordered)], Diff(old, now));
    }

    [Fact]
    public void A_moved_line_is_one_reordered_range_over_all_its_rows()
    {
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  line wall -id w1",
            "    0 0",
            "    10 0",
            "  endline",
            "  point 10 20 station -name 1",
            "  point 30 40 station -name 2",
            "  point 50 60 label -text \"A  b\"",
            "endscrap");
        Assert.Equal([new GitLineChange(3, 6, GitLineChangeKind.Reordered)], Diff(Base, now));
    }

    [Fact]
    public void An_element_that_moved_and_changed_is_modified_and_described_as_an_option_change()
    {
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  point 30 40 station -name 2",
            "  line wall -id w1",
            "    0 0",
            "    10 0",
            "  endline",
            "  point 50 60 label -text \"A  b\"",
            "  point 10 20 station -name 1a",
            "endscrap");
        var change = Assert.Single(Diff(Base, now));
        Assert.Equal(new GitLineChange(9, 9, GitLineChangeKind.Modified, 0, "  point 10 20 station -name 1", "  point 10 20 station -name 1a"), change);
        var d = GitHunkDescriber.Describe(change, now)!;
        Assert.Equal(GitHunkDescriptionKind.Options, d.Kind);
        Assert.Equal("-name 1", d.OldOptions);
        Assert.Equal("-name 1a", d.NewOptions);
    }

    [Fact]
    public void An_option_change_in_place_is_the_header_row_only()
    {
        var now = Base.Replace("line wall -id w1", "line wall -id w1 -subtype pit");
        var change = Assert.Single(Diff(Base, now));
        Assert.Equal(new GitLineChange(5, 5, GitLineChangeKind.Modified, 0, "  line wall -id w1", "  line wall -id w1 -subtype pit"), change);
        Assert.Equal(GitHunkDescriptionKind.Options, GitHunkDescriber.Describe(change, now)!.Kind);
    }

    [Fact]
    public void A_moved_vertex_is_a_shape_change_of_its_line()
    {
        var now = Base.Replace("    10 0\n", "    12 3\n");
        var change = Assert.Single(Diff(Base, now));
        Assert.Equal(new GitLineChange(7, 7, GitLineChangeKind.Modified, 0, "    10 0", "    12 3"), change);
        var d = GitHunkDescriber.Describe(change, now)!;
        Assert.Equal(GitHunkDescriptionKind.Shape, d.Kind);
        Assert.Equal(1, d.Points);
    }

    [Fact]
    public void A_dragged_point_without_an_id_is_matched_by_the_nearest_point_of_its_type()
    {
        // Station 2 moved a little and went to the end; nothing else changed.
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  point 10 20 station -name 1",
            "  line wall -id w1",
            "    0 0",
            "    10 0",
            "  endline",
            "  point 50 60 label -text \"A  b\"",
            "  point 31 42 station -name 2",
            "endscrap");
        Assert.Equal([new GitLineChange(9, 9, GitLineChangeKind.Modified, 0, "  point 30 40 station -name 2", "  point 31 42 station -name 2")], Diff(Base, now));
    }

    [Fact]
    public void A_renamed_id_with_the_same_points_is_the_same_element_modified()
    {
        // Decision: the -id is matched first, but an element whose -id alone changed is still found by
        // its type and first point, so a rename shows as one modified header, not removed + added.
        var now = Base.Replace("line wall -id w1", "line wall -id w9");
        var change = Assert.Single(Diff(Base, now));
        Assert.Equal(new GitLineChange(5, 5, GitLineChangeKind.Modified, 0, "  line wall -id w1", "  line wall -id w9"), change);
    }

    [Fact]
    public void A_changed_line_is_found_by_its_id_even_when_its_first_point_moved_far()
    {
        var now = Base.Replace("    0 0\n", "    500 500\n");
        Assert.Equal([new GitLineChange(6, 6, GitLineChangeKind.Modified, 0, "    0 0", "    500 500")], Diff(Base, now));
    }

    [Fact]
    public void Added_elements_are_one_range_and_a_removed_one_sits_on_the_next_element_kept()
    {
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  point 10 20 station -name 1",
            "  line wall -id w1",
            "    0 0",
            "    10 0",
            "  endline",
            "  point 50 60 label -text \"A  b\"",
            "  point 70 80 station -name 3",
            "  point 90 80 station -name 4",
            "endscrap");
        Assert.Equal(
            [
                new GitLineChange(4, 4, GitLineChangeKind.Removed, 1, "  point 30 40 station -name 2"),
                new GitLineChange(9, 10, GitLineChangeKind.Added, 0, null, "  point 70 80 station -name 3\n  point 90 80 station -name 4"),
            ],
            Diff(Base, now));
    }

    [Fact]
    public void Removed_elements_at_the_end_of_a_scrap_sit_on_the_last_element_kept_and_count_their_lines()
    {
        var now = Lines(
            "encoding utf-8",
            "scrap s1 -projection plan",
            "  point 10 20 station -name 1",
            "  point 30 40 station -name 2",
            "endscrap");
        var change = Assert.Single(Diff(Base, now));
        Assert.Equal(GitLineChangeKind.Removed, change.Kind);
        Assert.Equal((4, 4, 5), (change.FirstLine, change.LastLine, change.RemovedLines));
        Assert.StartsWith("  line wall -id w1\n", change.OldText);
        var d = GitHunkDescriber.Describe(change, now)!;
        Assert.Equal(GitHunkDescriptionKind.Removed, d.Kind);
        Assert.Equal(2, d.Points);
    }

    [Fact]
    public void Two_identical_elements_pair_up_in_order_and_a_third_one_is_added()
    {
        var old = Lines("scrap s1", "  point 5 5 debris", "  point 5 5 debris", "endscrap");
        var now = Lines("scrap s1", "  point 5 5 debris", "  point 5 5 debris", "  point 5 5 debris", "endscrap");
        Assert.Equal([new GitLineChange(4, 4, GitLineChangeKind.Added, 0, null, "  point 5 5 debris")], Diff(old, now));
        Assert.Empty(Diff(old, old));
    }

    [Fact]
    public void An_element_moved_to_another_scrap_is_removed_there_and_added_here()
    {
        var old = Lines("scrap s1", "  point 1 1 debris", "  point 2 2 station", "endscrap", "scrap s2", "  point 3 3 station", "endscrap");
        var now = Lines("scrap s1", "  point 2 2 station", "endscrap", "scrap s2", "  point 3 3 station", "  point 1 1 debris", "endscrap");
        Assert.Equal(
            [
                new GitLineChange(2, 2, GitLineChangeKind.Removed, 1, "  point 1 1 debris"),
                new GitLineChange(6, 6, GitLineChangeKind.Added, 0, null, "  point 1 1 debris"),
            ],
            Diff(old, now));
    }

    [Fact]
    public void A_scrap_moved_before_another_is_one_reordered_range_from_its_header()
    {
        var old = Lines("scrap s1", "  point 1 1 station", "  point 2 2 station", "endscrap", "scrap s2", "  point 3 3 station", "endscrap");
        var now = Lines("scrap s2", "  point 3 3 station", "endscrap", "scrap s1", "  point 1 1 station", "  point 2 2 station", "endscrap");
        Assert.Equal([new GitLineChange(1, 2, GitLineChangeKind.Reordered)], Diff(old, now));
    }

    [Fact]
    public void A_changed_scrap_header_is_modified_and_its_elements_stay_matched()
    {
        var now = Base.Replace("scrap s1 -projection plan", "scrap s1 -projection extended");
        Assert.Equal([new GitLineChange(2, 2, GitLineChangeKind.Modified, 0, "scrap s1 -projection plan", "scrap s1 -projection extended")], Diff(Base, now));
    }

    [Fact]
    public void Line_ends_indentation_and_trailing_spaces_are_not_changes_but_spaces_inside_quotes_are()
    {
        var crlf = string.Join("\r\n", Base.Split('\n').Select(l => "\t" + l.Trim() + "   "));
        Assert.Empty(Diff(Base, crlf));
        Assert.Empty(Diff("﻿" + Base, Base));

        var text = Diff(Base, Base.Replace("\"A  b\"", "\"A b\""));
        Assert.Equal(GitLineChangeKind.Modified, Assert.Single(text).Kind);
    }

    [Fact]
    public void A_new_file_is_one_added_range_per_scrap()
    {
        var changes = Diff("", Base);
        Assert.Equal([new GitLineChange(1, 9, GitLineChangeKind.Added, 0, null, string.Join('\n', Base.Split('\n')[..9]))], changes);
    }

    [Theory]
    [InlineData("scrap s1\n  line wall\n    0 0\nendscrap\n")]              // no endline
    [InlineData("scrap s1\n  point 1 2 station\n")]                         // no endscrap
    [InlineData("scrap s1\n<<<<<<< HEAD\n  point 1 2 station\n=======\n  point 1 3 station\n>>>>>>> other\nendscrap\n")]
    public void A_version_that_does_not_parse_gives_null(string broken)
    {
        Assert.Null(Th2ElementDiff.Compute(broken, Base));
        Assert.Null(Th2ElementDiff.Compute(Base, broken));
    }

    [Fact]
    public void A_generated_sketch_of_5000_elements_is_compared_well_under_a_second()
    {
        var rnd = new Random(7);
        var scraps = new List<List<string>>();
        for (int s = 0; s < 10; s++)
        {
            var elements = new List<string>();
            for (int i = 0; i < 500; i++)
            {
                double x = rnd.Next(0, 20000) / 10.0, y = rnd.Next(0, 20000) / 10.0;
                string X(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
                elements.Add((i % 5) switch
                {
                    0 => $"line wall -id w{s}_{i}\n" + string.Join('\n', Enumerable.Range(0, 8).Select(k => $"  {X(x + k * 3.5)} {X(y - k * 1.5)}")) + "\nendline",
                    1 => $"line contour\n  {X(x)} {X(y)}\n  {X(x + 4)} {X(y + 2)}\n  {X(x + 9)} {X(y + 1)}\nendline",
                    2 => $"point {X(x)} {X(y)} label -text \"invented {s} {i}\" -align tr",
                    3 => $"point {X(x)} {X(y)} debris",
                    _ => $"point {X(x)} {X(y)} station -name {s}.{i}",
                });
            }
            scraps.Add(elements);
        }
        string Sketch(List<List<string>> all)
        {
            var sb = new StringBuilder("encoding utf-8\n");
            for (int s = 0; s < all.Count; s++)
                sb.Append($"scrap s{s} -projection plan -scale [0 0 1000 0 0.0 0.0 25.4 0.0 m]\n").Append(string.Join('\n', all[s])).Append("\nendscrap\n\n");
            return sb.ToString();
        }
        var old = Sketch(scraps);

        // The new version: in every scrap 20 elements moved elsewhere, 5 dragged a little, 3 removed, 3 added.
        var moved = scraps.Select(l => l.ToList()).ToList();
        foreach (var list in moved)
        {
            for (int k = 0; k < 20; k++)
            {
                int from = rnd.Next(list.Count);
                var e = list[from];
                list.RemoveAt(from);
                list.Insert(rnd.Next(list.Count + 1), e);
            }
            for (int k = 0; k < 5; k++)
            {
                int at = rnd.Next(list.Count);
                var parts = list[at].Split(' ', 3);
                if (parts[0] == "point") list[at] = $"point {parts[1]}1 {parts[2]}";   // x moves a little: 123.4 → 123.41
            }
            for (int k = 0; k < 3; k++) list.RemoveAt(rnd.Next(list.Count));
            for (int k = 0; k < 3; k++) list.Insert(rnd.Next(list.Count + 1), $"point {k} {k} station -name new{k}");
        }
        var now = Sketch(moved);

        Th2ElementDiff.Compute(Base, Base);   // warm up the parser
        var watch = Stopwatch.StartNew();
        var changes = Th2ElementDiff.Compute(old, now);
        watch.Stop();
        output.WriteLine($"{old.Length / 1024} KB, {scraps.Sum(l => l.Count)} elements: {watch.ElapsedMilliseconds} ms, {changes!.Count} changes");

        // About 0.3 s on a desktop; the bound leaves room for slow shared CI runners while still
        // catching a quadratic match (which takes minutes at this size).
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{watch.ElapsedMilliseconds} ms");
        Assert.InRange(old.Length, 300_000, 450_000);
        Assert.Contains(changes, c => c.Kind == GitLineChangeKind.Reordered);
        // Moves are never removals: at most the 30 removed elements (some share a place) and the 30 added ones.
        Assert.InRange(changes.Count(c => c.Kind == GitLineChangeKind.Removed), 1, 30);
        Assert.InRange(changes.Count(c => c.Kind == GitLineChangeKind.Added), 1, 30);
        Assert.InRange(changes.Count(c => c.Kind == GitLineChangeKind.Reordered), 1, 200);
    }
}
