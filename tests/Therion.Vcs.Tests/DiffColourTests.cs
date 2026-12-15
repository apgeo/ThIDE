// What colour and sign each line of a diff gets: an edited line (it has a counterpart on the other side)
// is told apart from a line only one side has, removed text from added text, and every kind has a sign
// in the gutter as well, so nothing depends on colour alone.

namespace Therion.Vcs.Tests;

public sealed class DiffColourTests
{
    [Fact]
    public void Edited_added_and_removed_lines_are_classified_apart()
    {
        var left = "survey north\n  1 2 5.25 90 -3\n  2 3 4.00 80 0\nendsurvey\n";
        var right = "survey north\n  1 2 5.30 91 -3\n  2 3 4.00 80 0\n  3 4 2.10 75 5\n  4 5 1.00 10 0\nendsurvey\n";
        var model = DiffModel.Build(left, right);

        Assert.Equal(DiffLineKind.Changed, model.LeftLines[1].Kind);
        Assert.Equal(DiffLineKind.Changed, model.RightLines[1].Kind);
        Assert.Equal(DiffLineKind.Added, model.RightLines[3].Kind);
        Assert.Equal(DiffLineKind.Added, model.RightLines[4].Kind);
        Assert.False(model.LeftLines.ContainsKey(2));

        // The changed words: on the left the removed text, on the right the added text.
        Assert.Equal("5.25 90", Words(left.Split('\n')[1], model.LeftLines[1].Words));
        Assert.Equal("5.30 91", Words(right.Split('\n')[1], model.RightLines[1].Words));
        Assert.Equal(DiffRole.Removed, DiffMarks.WordRole(leftSide: true));
        Assert.Equal(DiffRole.Added, DiffMarks.WordRole(leftSide: false));
    }

    [Fact]
    public void A_line_only_the_left_has_is_removed()
    {
        var model = DiffModel.Build("a\nb\nc\n", "a\nc\n");
        Assert.Equal(DiffLineKind.Removed, model.LeftLines[1].Kind);
        Assert.Empty(model.RightLines);
    }

    [Fact]
    public void Each_kind_has_its_own_colour_role_and_gutter_sign()
    {
        var kinds = new[] { DiffLineKind.Added, DiffLineKind.Removed, DiffLineKind.Changed };
        Assert.Equal(3, kinds.Select(DiffMarks.LineRole).Distinct().Count());
        Assert.Equal(["+", "−", "~"], kinds.Select(DiffMarks.Glyph));
        Assert.Equal("", DiffMarks.Glyph(DiffLineKind.Same));
        Assert.Equal(DiffRole.None, DiffMarks.LineRole(DiffLineKind.Same));
    }

    [Fact]
    public void An_edit_of_spaces_only_is_marked_as_such()
    {
        var model = DiffModel.Build("  1 2 5.0\n  2 3 4.0\n", "\t1 2 5.0\n  2 3 4.5\n");
        Assert.True(model.LeftLines[0].WhitespaceOnly);
        Assert.True(model.RightLines[0].WhitespaceOnly);
        Assert.False(model.RightLines[1].WhitespaceOnly);
    }

    [Fact]
    public void Inline_rows_say_whether_they_are_half_of_an_edited_line()
    {
        var rows = DiffModel.Build("a\nb\nc\n", "a\nB\nc\nd\n").Unified();
        var removed = Assert.Single(rows, r => r.Kind == DiffLineKind.Removed);
        Assert.True(removed.Edited);
        var added = rows.Where(r => r.Kind == DiffLineKind.Added).ToList();
        Assert.Equal(2, added.Count);
        Assert.True(added[0].Edited);    // "B" replaces "b"
        Assert.False(added[1].Edited);   // "d" is new
    }

    private static string Words(string line, IReadOnlyList<CharRange> words) =>
        string.Join("|", words.Select(w => line.Substring(w.Start, w.Length)));
}
