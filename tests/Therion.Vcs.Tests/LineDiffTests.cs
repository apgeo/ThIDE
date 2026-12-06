namespace Therion.Vcs.Tests;

public class LineDiffTests
{
    [Fact]
    public void An_inserted_line_marks_only_that_line()
    {
        var (l, r) = LineDiff.Changed(["a", "b", "c"], ["a", "new", "b", "c"]);
        Assert.Empty(l);
        Assert.Equal([1], r);
    }

    [Fact]
    public void A_changed_line_is_marked_on_both_sides()
    {
        var (l, r) = LineDiff.Changed(["1", "2", "3", "4"], ["1", "two", "3", "4"]);
        Assert.Equal([1], l);
        Assert.Equal([1], r);
    }

    [Fact]
    public void Deletions_and_reordering()
    {
        var (l, r) = LineDiff.Changed(["x", "a", "b", "y"], ["a", "b", "x"]);
        Assert.Equal([0, 3], l.Order());
        Assert.Equal([2], r);
    }

    [Fact]
    public void Identical_texts_have_no_changes()
    {
        var (l, r) = LineDiff.Changed(LineDiff.Lines("a\r\nb\n"), LineDiff.Lines("a\nb\r\n"));
        Assert.Empty(l);
        Assert.Empty(r);
    }

    [Fact]
    public void Against_an_empty_side_everything_is_new()
    {
        var (l, r) = LineDiff.Changed([], ["a", "b"]);
        Assert.Empty(l);
        Assert.Equal([0, 1], r.Order());
    }
}
