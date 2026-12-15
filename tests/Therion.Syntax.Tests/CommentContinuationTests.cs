// Therion joins backslash-continued lines before it strips comments (thinput.cxx), so a comment
// whose line ends in '\' also takes the next line. Mapiah (1.x) writes long comment lines that way.
// Checked against Therion 6: "# text \" then "---" builds cleanly; without the '\' it stops with
// "unknown command -- ---".

using System.Linq;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Syntax.Tests;

public class CommentContinuationTests
{
    private const string Th2 =
        "encoding UTF-8\n" +
        "scrap s1 -projection plan\n" +
        "  # --- Point symbols: complex, Phase 3 (loops, subtypes, repeated instances) \\\n" +
        "      ---\n" +
        "  point 0 0 station -name 1\n" +
        "endscrap\n";

    [Fact]
    public void A_th2_comment_ending_in_a_backslash_takes_the_next_line()
    {
        var r = new Th2Parser().Parse("s.th2", Th2);

        Assert.DoesNotContain(r.Diagnostics, d => d.Code == DiagnosticCodes.UnknownCommand);
        var scrap = Assert.Single(r.Value!.Children.OfType<ScrapBlock>());
        Assert.Single(scrap.Children.OfType<PointObject>());
    }

    [Fact]
    public void A_command_on_a_continued_comment_line_is_part_of_the_comment()
    {
        const string text =
            "encoding UTF-8\n" +
            "scrap s1 -projection plan\n" +
            "  # old station, kept for reference \\\n" +
            "  point 5 5 station -name 9\n" +
            "  point 0 0 station -name 1\n" +
            "endscrap\n";

        var r = new Th2Parser().Parse("s.th2", text);

        var scrap = Assert.Single(r.Value!.Children.OfType<ScrapBlock>());
        Assert.Single(scrap.Children.OfType<PointObject>());
    }

    [Fact]
    public void The_comment_token_spans_both_lines_and_keeps_the_text()
    {
        var tokens = new TherionTokenizer().Tokenize("s.th2", "# a \\\r\n  b\npoint 1 1 station\n");

        var comment = Assert.Single(tokens.Where(t => t.Kind == TherionTokenKind.LineComment));
        Assert.Equal("# a \\\r\n  b", comment.Text);
        Assert.Equal(1, comment.Span.Start.Line);
        Assert.Equal(2, comment.Span.End.Line);
    }

    [Fact]
    public void A_backslash_inside_a_comment_does_not_continue_it()
    {
        var r = new Th2Parser().Parse("s.th2",
            "encoding UTF-8\nscrap s1\n  # C:\\sketches\\a.xvi\n  point 0 0 station -name 1\nendscrap\n");

        var scrap = Assert.Single(r.Value!.Children.OfType<ScrapBlock>());
        Assert.Single(scrap.Children.OfType<PointObject>());
    }

    [Fact]
    public void A_th_comment_ending_in_a_backslash_takes_the_next_line()
    {
        const string text =
            "survey s\n" +
            "  # wrapped comment \\\n" +
            "      not a command\n" +
            "endsurvey\n";

        var r = new ThParser().Parse("s.th", text);

        Assert.DoesNotContain(r.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }
}
