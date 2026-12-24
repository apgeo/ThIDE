// The splitter that decides what a configuration would run or write reads lines as Therion does.

using Therion.Build.Isolation;

namespace Therion.Build.Tests;

public sealed class TherionCommandLinesTests
{
    private static List<TherionCommandLine> Read(string text) => [.. TherionCommandLines.Read(text)];

    [Theory]
    [InlineData("a b", new[] { "a", "b" })]
    [InlineData("  a\tb  ", new[] { "a", "b" })]
    [InlineData("\"a b\" c", new[] { "a b", "c" })]
    [InlineData("\"say \"\"hi\"\"\" c", new[] { "say \"hi\"", "c" })]
    [InlineData("[a [b] c] d", new[] { "a [b] c", "d" })]
    [InlineData("a # b", new[] { "a" })]
    [InlineData("a#b c", new[] { "a#b", "c" })]
    [InlineData("a\"b c\"", new[] { "a\"b", "c\"" })]
    [InlineData("\"open", new[] { "open" })]
    [InlineData("", new string[0])]
    public void Arguments_are_split_as_Therion_splits_them(string text, string[] expected) =>
        Assert.Equal(expected, TherionCommandLines.SplitArguments(text));

    [Fact]
    public void A_line_ending_in_a_backslash_continues_and_line_numbers_are_kept()
    {
        var lines = Read("source a.th\nexport map \\  \n  -o \\\r\n x.pdf\nsystem ls\n");

        Assert.Equal(["source", "export", "system"], lines.Select(l => l.Command));
        Assert.Equal(["map", "-o", "x.pdf"], lines[1].Arguments);
        Assert.Equal((2, 3), (lines[1].Line, lines[1].LineCount));
        Assert.Equal(5, lines[2].Line);
        Assert.Equal("source a.th\nexport map \\  \n  -o \\\r\n x.pdf\nsystem ls\n", string.Concat(lines.Select(l => l.Raw)));
    }

    // With a signed char, bytes from 0x80 on count as white space at the end of a line: the backslash
    // before them continues it. Elsewhere it does not. Such a line is written out again.
    [Fact]
    public void A_continuation_that_depends_on_the_platform_is_marked()
    {
        var line = Assert.Single(Read("export map \\\u00C8\n -o x.pdf"));
        Assert.True(line.Ambiguous);
        Assert.Equal(["map", "-o", "x.pdf"], line.Arguments);
        Assert.False(Read("export map \\\n -o x.pdf")[0].Ambiguous);
    }

    [Fact]
    public void A_byte_order_mark_is_not_part_of_the_command() =>
        Assert.Equal("system", Read("\u00EF\u00BB\u00BFsystem ls")[0].Command);

    [Theory]
    [InlineData("plain")]
    [InlineData("two words")]
    [InlineData("say \"hi\"")]
    [InlineData("#start")]
    [InlineData("[x]")]
    [InlineData("")]
    [InlineData("ends\\")]
    [InlineData("\u00C8\u0099")]
    public void A_composed_line_reads_back_as_its_arguments(string argument)
    {
        var line = Assert.Single(Read(TherionCommandLines.Compose("export", ["map", argument, "end"]) + "\n"));
        Assert.Equal(["map", argument, "end"], line.Arguments);
        Assert.False(line.Ambiguous);
    }
}
