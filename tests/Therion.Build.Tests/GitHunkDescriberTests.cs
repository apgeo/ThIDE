// What a changed hunk of a sketch did, for the git layer's tooltips: changed options, a changed shape,
// a removed element, or the first lines — on small invented sketches.

using Therion.Build.Git;

namespace Therion.Build.Tests;

public sealed class GitHunkDescriberTests
{
    // Lines 1–13.
    private const string Sketch = """
        encoding  utf-8
        scrap s1 -projection plan
        point 10 20 station -name 1
        line wall -id w1 -subtype pit
          0 0
          10 0
          smooth on
          20 5
        endline
        area water
          w1
        endarea
        endscrap
        """;

    private static GitHunkDescription Describe(GitLineChange change, string text = Sketch) =>
        Assert.IsType<GitHunkDescription>(GitHunkDescriber.Describe(change, text));

    private static GitLineChange Modified(int first, int last, string old, string now) =>
        new(first, last, GitLineChangeKind.Modified, 0, old, now);

    [Fact]
    public void A_changed_option_of_an_element_header_names_only_the_changed_options()
    {
        var d = Describe(Modified(4, 4, "line wall -id w1 -subtype presumed", "line wall -id w1 -subtype pit"));
        Assert.Equal(GitHunkDescriptionKind.Options, d.Kind);
        Assert.Equal("-subtype presumed", d.OldOptions);
        Assert.Equal("-subtype pit", d.NewOptions);
    }

    [Fact]
    public void Options_that_appear_or_go_away_and_option_rows_inside_a_line_count_as_options()
    {
        var gone = Describe(Modified(3, 3, "point 10 20 station -name 1 -clip off", "point 10 20 station -name 1"));
        Assert.Equal((GitHunkDescriptionKind.Options, "-clip off", ""), (gone.Kind, gone.OldOptions, gone.NewOptions));

        var text = Describe(Modified(2, 2, "scrap s1", "scrap s1 -projection plan"));
        Assert.Equal((GitHunkDescriptionKind.Options, "", "-projection plan"), (text.Kind, text.OldOptions, text.NewOptions));

        var row = Describe(Modified(7, 7, "  smooth off", "  smooth on"));
        Assert.Equal((GitHunkDescriptionKind.Options, "smooth off", "smooth on"), (row.Kind, row.OldOptions, row.NewOptions));
    }

    [Fact]
    public void Changed_added_or_removed_point_rows_of_a_line_are_a_shape_change()
    {
        var moved = Describe(Modified(5, 6, "  1 1\n  9 0", "  0 0\n  10 0"));
        Assert.Equal((GitHunkDescriptionKind.Shape, 2), (moved.Kind, moved.Points));

        var added = Describe(new GitLineChange(8, 8, GitLineChangeKind.Added, NewText: "  20 5"));
        Assert.Equal((GitHunkDescriptionKind.Shape, 1), (added.Kind, added.Points));

        var bezier = Describe(Modified(8, 8, "  20 5", "  12 1 18 4 20 5"));
        Assert.Equal((GitHunkDescriptionKind.Shape, 1), (bezier.Kind, bezier.Points));

        var removed = Describe(new GitLineChange(8, 8, GitLineChangeKind.Removed, 2, "  15 2\n  17 3"));
        Assert.Equal((GitHunkDescriptionKind.Shape, 2), (removed.Kind, removed.Points));
    }

    [Fact]
    public void Mixed_changes_show_the_first_old_and_new_lines_three_at_most()
    {
        // Point rows and an option row together.
        var mixed = Describe(Modified(6, 7, "  10 1\n  smooth off", "  10 0\n  smooth on"));
        Assert.Equal(GitHunkDescriptionKind.Text, mixed.Kind);
        Assert.Equal(["10 1"], mixed.OldLines);
        Assert.Equal(["10 0", "smooth on"], mixed.NewLines);

        // A point moved: its position is not an option.
        var moved = Describe(Modified(3, 3, "point 1 2 station -name 1", "point 10 20 station -name 1"));
        Assert.Equal((GitHunkDescriptionKind.Text, "point 1 2 station -name 1", "point 10 20 station -name 1"),
            (moved.Kind, moved.OldLines.Single(), moved.NewLines.Single()));

        // Two elements in one hunk: not one element.
        var two = Describe(Modified(3, 4, "point 10 20 station -name 1\nline wall -id w1", "point 10 20 station -name 1\nline wall -id w1 -subtype pit"));
        Assert.Equal(GitHunkDescriptionKind.Text, two.Kind);

        var added = Describe(new GitLineChange(10, 12, GitLineChangeKind.Added, NewText: "area water\n  w1\nendarea"));
        Assert.Equal((GitHunkDescriptionKind.Text, 0, 3), (added.Kind, added.OldLines.Count, added.NewLines.Count));
    }

    [Fact]
    public void Long_lines_are_cut_to_80_characters_with_an_ellipsis()
    {
        var longText = "point 10 20 label -text \"" + new string('x', 100) + "\"";
        var d = Describe(Modified(3, 3, "point 10 20 station -name 1", longText));
        var line = d.NewLines.Single();
        Assert.Equal(80, line.Length);
        Assert.EndsWith("…", line);
        Assert.StartsWith("point 10 20 label", line);

        var opts = Describe(Modified(3, 3, "point 10 20 station -name 1", "point 10 20 station -name 1 -text \"" + new string('y', 100) + "\""));
        Assert.Equal((GitHunkDescriptionKind.Options, 80), (opts.Kind, opts.NewOptions.Length));
    }

    [Fact]
    public void A_removed_line_is_named_by_its_header_and_point_rows_and_anything_else_by_its_first_line()
    {
        var rows = string.Concat(Enumerable.Range(0, 14).Select(i => $"  {i} {i * 2}\n"));
        var line = Describe(new GitLineChange(10, 10, GitLineChangeKind.Removed, 17, "line wall -id w2\n" + rows + "  smooth off\nendline"));
        Assert.Equal(GitHunkDescriptionKind.Removed, line.Kind);
        Assert.Equal("line wall -id w2", line.OldLines.Single());
        Assert.Equal(14, line.Points);

        var point = Describe(new GitLineChange(4, 4, GitLineChangeKind.Removed, 2, "point 5 5 station -name 9\npoint 6 6 station -name 10"));
        Assert.Equal((GitHunkDescriptionKind.Removed, "point 5 5 station -name 9", 0), (point.Kind, point.OldLines.Single(), point.Points));
    }

    [Fact]
    public void Crlf_files_and_diffs_are_described_like_lf_ones()
    {
        var crlf = Sketch.ReplaceLineEndings("\r\n");
        const string diff = "@@ -4 +4 @@\r\n-line wall -id w1 -subtype presumed\r\n+line wall -id w1 -subtype pit\r\n"
            + "@@ -6 +6 @@\r\n-  10 1\r\n+  10 0\r\n";
        var changes = GitDiffParser.ToLineChanges(GitDiffParser.ParseHunks(diff), 13);
        var describer = new GitHunkDescriber(crlf);

        var options = describer.Describe(changes[0])!;
        Assert.Equal((GitHunkDescriptionKind.Options, "-subtype presumed", "-subtype pit"), (options.Kind, options.OldOptions, options.NewOptions));
        var shape = describer.Describe(changes[1])!;
        Assert.Equal((GitHunkDescriptionKind.Shape, 1), (shape.Kind, shape.Points));
    }

    [Fact]
    public void A_change_read_without_its_text_has_no_description()
    {
        Assert.Null(GitHunkDescriber.Describe(new GitLineChange(1, 3, GitLineChangeKind.Added), Sketch));
        Assert.Null(GitHunkDescriber.Describe(new GitLineChange(4, 4, GitLineChangeKind.Modified), null));
    }

    [Theory]
    [InlineData("point 1 2 label -text \"a # b\" # note", new[] { "point", "1", "2", "label", "-text", "\"a # b\"" })]
    [InlineData("scrap s -scale [0 0 1 0 0 0 1 0 m]", new[] { "scrap", "s", "-scale", "[0 0 1 0 0 0 1 0 m]" })]
    public void Words_keep_quoted_and_bracketed_values_together_and_drop_comments(string line, string[] words) =>
        Assert.Equal(words, GitHunkDescriber.Tokens(line));
}
