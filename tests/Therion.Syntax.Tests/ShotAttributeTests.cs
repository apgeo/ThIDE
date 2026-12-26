// Therion 6.4.2 `shotattr` (thdata.cxx set_shot_attr): a user defined attribute of the following shots.

using System.Linq;
using Therion.Core;
using Therion.Syntax;

namespace Therion.Syntax.Tests;

public class ShotAttributeTests
{
    private static (ShotAttributeCommand Command, string[] Codes) Parse(string line)
    {
        var r = new ThParser().Parse("/p/a.th",
            $"survey s\n centreline\n  data normal from to length compass clino\n  1 2 5 0 0\n  {line}\n  2 3 5 0 0\n endcentreline\nendsurvey\n");
        var centreline = r.Value.Children.OfType<SurveyCommand>().Single().Children.OfType<CentrelineCommand>().Single();
        Assert.Equal(2, centreline.Children.OfType<DataRow>().Count());   // it is never read as a shot
        return (centreline.Children.OfType<ShotAttributeCommand>().Single(), r.Diagnostics.Select(d => d.Code.Value).ToArray());
    }

    [Theory]
    [InlineData("shotattr rock limestone", "rock", "limestone")]
    [InlineData("shotattr rock_2 \"a \"\"white\"\" marble\"", "rock_2", "a \"white\" marble")]
    [InlineData("shotattr fossil false", "fossil", "false")]   // a value, not a removal
    [InlineData("shotattr fossil \"\"", "fossil", null)]
    [InlineData("shotattr not fossil", "fossil", null)]
    public void A_correct_command_is_read_without_a_word(string line, string name, string? value)
    {
        var (command, codes) = Parse(line);
        Assert.Equal(name, command.Name);
        Assert.Equal(value, command.Value);
        Assert.Empty(codes);
    }

    [Theory]
    [InlineData("shotattr", DiagnosticCodes.MissingRequiredArgument)]
    [InlineData("shotattr rock", DiagnosticCodes.MissingRequiredArgument)]
    [InlineData("shotattr not", DiagnosticCodes.MissingRequiredArgument)]
    [InlineData("shotattr rock white marble", DiagnosticCodes.TooManyArguments)]
    [InlineData("shotattr not rock marble", DiagnosticCodes.TooManyArguments)]
    [InlineData("shotattr _rock marble", DiagnosticCodes.IllegalIdentifier)]
    [InlineData("shotattr rock-type marble", DiagnosticCodes.IllegalIdentifier)]
    public void What_Therion_refuses_is_reported_once(string line, string code) =>
        Assert.Equal([code], Parse(line).Codes);

    [Fact]
    public void The_writer_keeps_it()
    {
        var file = new ThParser().Parse("/p/a.th",
            "centreline\nshotattr rock \"a \"\"white\"\" marble\"\nshotattr not rock\nendcentreline\n").Value;
        var text = new TherionWriter().Write(file);
        Assert.Contains("shotattr rock \"a \"\"white\"\" marble\"\n", text);
        Assert.Contains("shotattr not rock\n", text);
    }
}
