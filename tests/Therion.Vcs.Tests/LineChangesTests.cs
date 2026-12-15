namespace Therion.Vcs.Tests;

public class LineChangesTests
{
    private static string Apply(string text, LineEdit e) => text[..e.Offset] + e.Text + text[(e.Offset + e.Length)..];

    [Fact]
    public void Added_modified_and_deleted_lines()
    {
        var head = "a\nb\nc\nd\ne\n";
        var now = "a\nB\nc\nnew\nd\n";   // b changed, new added after c, e deleted
        var changes = LineChanges.Compute(head, now);
        Assert.Equal(3, changes.Count);
        Assert.Equal((LineChangeKind.Modified, 1, 1), (changes[0].Kind, changes[0].Line, changes[0].Count));
        Assert.Equal(["b"], changes[0].OldLines);
        Assert.Equal((LineChangeKind.Added, 3, 1), (changes[1].Kind, changes[1].Line, changes[1].Count));
        Assert.Equal((LineChangeKind.Deleted, 5, 0), (changes[2].Kind, changes[2].Line, changes[2].Count));
        Assert.Equal(["e"], changes[2].OldLines);
    }

    [Fact]
    public void No_changes_for_equal_texts_or_line_endings_alone()
    {
        Assert.Empty(LineChanges.Compute("a\nb\n", "a\nb\n"));
        Assert.Empty(LineChanges.Compute("a\r\nb\r\n", "a\nb\n"));
    }

    [Theory]
    [InlineData("a\nb\nc\nd\ne\n", "a\nB\nc\nnew\nd\n")]
    [InlineData("a\r\nb\r\nc\r\n", "a\r\nX\r\nY\r\nc\r\n")]
    [InlineData("a\nb", "a")]
    [InlineData("a", "a\nb")]
    [InlineData("a\nb\n", "a\nb\nc")]
    [InlineData("", "new\n")]
    [InlineData("old\n", "")]
    [InlineData("x\ny\nz", "z")]
    [InlineData("top\nmid\nend\n", "mid\nend\n")]
    [InlineData("top\nmid\nend\n", "first\ntop\nmid\nend\n")]
    [InlineData("a\nb\nc", "a\nb\nC")]
    public void Reverting_every_change_one_by_one_gives_the_committed_text(string head, string now)
    {
        // Back to front, so earlier changes keep their line numbers.
        var text = now;
        foreach (var change in LineChanges.Compute(head, now).Reverse())
            text = Apply(text, LineChanges.RevertEdit(text, change));
        Assert.Equal(head.Replace("\r\n", "\n"), text.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Reverting_one_change_leaves_the_others_and_uses_the_texts_line_ending()
    {
        var head = "a\r\nb\r\nc\r\nd\r\n";
        var now = "a\r\nB\r\nc\r\nD\r\n";
        var changes = LineChanges.Compute(head, now);
        var text = Apply(now, LineChanges.RevertEdit(now, changes[0]));
        Assert.Equal("a\r\nb\r\nc\r\nD\r\n", text);
    }

    [Fact]
    public void A_deletion_marks_the_line_after_it_or_the_last_line()
    {
        var mid = new LineChange(LineChangeKind.Deleted, 2, 0, 2, 1, ["x"]);
        Assert.True(mid.Covers(2, 5));
        Assert.False(mid.Covers(1, 5));
        var end = new LineChange(LineChangeKind.Deleted, 5, 0, 5, 1, ["x"]);
        Assert.True(end.Covers(4, 5));
        var block = new LineChange(LineChangeKind.Modified, 1, 2, 1, 1, ["y"]);
        Assert.True(block.Covers(1, 5) && block.Covers(2, 5));
        Assert.False(block.Covers(3, 5));
    }

    // Keyboard access to the change markers: the change on a line, and the next or previous one.

    private static readonly IReadOnlyList<LineChange> Three =
    [
        new(LineChangeKind.Added, 2, 3, 2, 0, []),          // lines 2-4
        new(LineChangeKind.Deleted, 8, 0, 6, 2, ["a", "b"]), // before line 8
        new(LineChangeKind.Modified, 12, 1, 10, 1, ["c"]),  // line 12
    ];

    [Theory]
    [InlineData(0, -1)]
    [InlineData(2, 0)]
    [InlineData(4, 0)]
    [InlineData(5, -1)]
    [InlineData(8, 1)]
    [InlineData(12, 2)]
    public void The_change_on_a_line_is_found(int line, int index) =>
        Assert.Same(index < 0 ? null : Three[index], LineChanges.At(Three, line, 20));

    [Theory]
    [InlineData(0, true, 0)]
    [InlineData(3, true, 1)]    // inside the first change: the next one
    [InlineData(8, true, 2)]
    [InlineData(13, true, 0)]   // past the last: back to the first
    [InlineData(13, false, 2)]
    [InlineData(12, false, 1)]
    [InlineData(4, false, 2)]   // inside the first change: before it is nothing, so the last
    [InlineData(9, false, 1)]
    public void Next_and_previous_go_round(int line, bool forward, int index) =>
        Assert.Same(Three[index], LineChanges.Next(Three, line, 20, forward));

    [Fact]
    public void Without_changes_there_is_nowhere_to_go() =>
        Assert.Null(LineChanges.Next([], 3, 10, forward: true));

    [Fact]
    public void A_deletion_at_the_end_is_marked_on_the_last_line()
    {
        var end = new LineChange(LineChangeKind.Deleted, 10, 0, 10, 1, ["x"]);
        Assert.Equal(9, LineChanges.MarkerLine(end, 10));
        Assert.Same(end, LineChanges.At([end], 9, 10));
        Assert.Same(end, LineChanges.Next([end], 0, 10, forward: true));
    }
}

