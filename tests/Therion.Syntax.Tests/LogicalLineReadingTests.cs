// The parsers read a file's logical lines straight from its text; the public tokenizer keeps every
// token. Both must see the same lines.

using System.Text;
using Therion.Syntax;

namespace Therion.Syntax.Tests;

public class LogicalLineReadingTests
{
    public static TheoryData<string> Texts => new()
    {
        "",
        "\n\n",
        "# only a comment",
        "survey a -title \"A  b\"  # trailing\r\n  centreline\r\n\tdata normal from to tape\r\n  1 2 3.5\r\nendsurvey",
        "team \"A \\\n B\" \\  \n  notes\n# one\n# two\nequate a@b c@d\n",
        "surface -title x\ngrid 1 2 3\n 4  5\nendsurface\nfix 1 2 3 4\n",
        "layout l\n  surface top\n  scale 1 500\nendlayout\n",
        "point 1.5 -2 station -name [a b]\n",
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void Reading_lines_gives_the_lines_of_the_full_token_list(string text)
    {
        var expected = LogicalLineReader.Split(new TherionTokenizer().Tokenize("a.th", text));
        for (int again = 0; again < 2; again++)   // the second read reuses the thread's buffer
        {
            var actual = TherionTokenizer.ReadLines("a.th", text);
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].Tokens.AsEnumerable(), actual[i].Tokens.AsEnumerable());
                Assert.Equal(expected[i].LeadingComments.AsEnumerable(), actual[i].LeadingComments.AsEnumerable());
                Assert.Equal(expected[i].Span, actual[i].Span);
                Assert.Equal(expected[i].TrailingComment, actual[i].TrailingComment);
            }
        }
    }

    [Fact]
    public void A_file_larger_than_the_shared_buffer_reads_the_same() =>
        Reading_lines_gives_the_lines_of_the_full_token_list(LargeSurvey(20_000));

    [Fact]
    public void Values_a_message_lists_are_in_alphabetical_order()
    {
        var parse = new Th2Parser().Parse("a.th2", "scrap s\nline wall -subtype nonsense\n 1 2\n 3 4\nendline\nendscrap\n");
        var listed = Assert.Single(parse.Diagnostics, d => d.Message.Contains("(allowed: ")).Message;
        var values = listed[(listed.IndexOf("(allowed: ") + 10)..listed.LastIndexOf(')')].Split(", ");
        Assert.True(values.Length > 1);
        Assert.Equal(values.Order(StringComparer.Ordinal), values);
    }

    private static string LargeSurvey(int rows)
    {
        var text = new StringBuilder("survey big\ncentreline\ndata normal from to tape compass clino\n");
        for (int i = 0; i < rows; i++) text.Append(i).Append(' ').Append(i + 1).Append(" 3.2 120 -5\n");
        return text.Append("endcentreline\nendsurvey\n").ToString();
    }
}
