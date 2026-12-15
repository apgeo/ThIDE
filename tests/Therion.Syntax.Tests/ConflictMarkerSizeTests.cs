// Conflict markers of another size than git's seven characters: a repository can set the size per path
// with the conflict-marker-size attribute, and the scanner then finds markers of exactly that size (and
// no longer those of seven). The attribute's value is read as git reads it. Invented survey text only.

using Therion.Core;

namespace Therion.Syntax.Tests;

public sealed class ConflictMarkerSizeTests
{
    private static string Block(int size) =>
        "survey north\n" +
        new string('<', size) + " HEAD\n" +
        "  1 2 5.5 90 0\n" +
        new string('|', size) + " ancestor\n" +
        "  1 2 5.0 90 0\n" +
        new string('=', size) + "\n" +
        "  1 2 7.0 90 0\n" +
        new string('>', size) + " origin/main\n" +
        "endsurvey\n";

    [Theory]
    [InlineData(3)]
    [InlineData(10)]
    [InlineData(32)]
    public void Markers_of_the_given_size_are_found(int size)
    {
        var text = Block(size);
        var scan = ConflictMarkerScanner.Scan(text, size);
        var block = Assert.Single(scan.Blocks);
        Assert.Empty(scan.Stray);
        Assert.Equal("HEAD", block.MineLabel);
        Assert.Equal("origin/main", block.TheirsLabel);
        Assert.True(block.HasAncestor);
        Assert.Equal("  1 2 5.5 90 0\n", text.Substring(block.Mine.Start, block.Mine.Length));
        Assert.Equal("  1 2 7.0 90 0\n", text.Substring(block.Theirs.Start, block.Theirs.Length));
    }

    [Fact]
    public void Markers_of_the_default_size_are_not_markers_when_the_size_is_larger()
    {
        Assert.False(ConflictMarkerScanner.Scan(Block(7), 10).HasMarkers);
        // ... and longer ones are not markers at the default size.
        Assert.False(ConflictMarkerScanner.Scan(Block(10)).HasMarkers);
        Assert.Null(ConflictMarkerScanner.Classify("<<<<<<<<<< HEAD"));
        Assert.Equal(ConflictMarkerKind.Start, ConflictMarkerScanner.Classify("<<<<<<<<<< HEAD", 10));
        Assert.Null(ConflictMarkerScanner.Classify("<<<<<<< HEAD", 10));
    }

    [Fact]
    public void Bytes_are_scanned_with_the_size_too()
    {
        var bytes = System.Text.Encoding.Latin1.GetBytes(Block(9));
        Assert.Single(ConflictMarkerScanner.Scan(bytes, 9).Blocks);
        Assert.False(ConflictMarkerScanner.Scan(bytes).HasMarkers);
    }

    [Fact]
    public void A_size_that_is_not_usable_means_the_default()
    {
        Assert.Single(ConflictMarkerScanner.Scan(Block(7), 0).Blocks);
        Assert.Single(ConflictMarkerScanner.Scan(Block(7), -3).Blocks);
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData("", 7)]
    [InlineData("unspecified", 7)]
    [InlineData("unset", 7)]
    [InlineData("set", 7)]
    [InlineData("0", 7)]
    [InlineData("-4", 7)]
    [InlineData("abc", 7)]
    [InlineData("12", 12)]
    [InlineData(" 9 ", 9)]
    [InlineData("15px", 15)]
    [InlineData("99999999999", 7)]
    public void The_attribute_value_is_read_as_git_reads_it(string? value, int size) =>
        Assert.Equal(size, ConflictMarkerScanner.ParseMarkerSize(value));

    [Fact]
    public void Diagnostics_name_the_marker_of_the_given_size()
    {
        var d = Assert.Single(ConflictMarkerScanner.Diagnostics("survey a\n==========\nendsurvey\n", "/invented/a.th", 10));
        Assert.Equal("Leftover merge conflict marker '=========='.", d.Message);
        Assert.Empty(ConflictMarkerScanner.Diagnostics("survey a\n==========\nendsurvey\n", "/invented/a.th"));
    }
}
