using System.Text;
using Therion.Workspace.History;

namespace Therion.Workspace.Tests.History;

public sealed class SurveyTotalsTests
{
    private const string Cave = """
        survey cave
          survey a
            centreline
              data normal from to length compass clino
              1 2 10 0 0
              2 3 5 90 0
              3 - 1.5 10 0
              flags duplicate
              3 1 11 220 0
              flags not duplicate
              flags surface
              3 s1 40 0 0
              flags not surface
              flags artificial
              3 t1 7 0 0
              flags not artificial
            endcentreline
          endsurvey
          survey b
            centreline
              data normal from to length compass clino
              0 1 2.5 0 0
              station 0 "" entrance
            endcentreline
          endsurvey
          equate 3@a 0@b
        endsurvey
        """;

    private static SurveySnapshot Read(string text) => SurveySnapshotReader.Read(
        ProjectFiles.FromMemory(Path.GetTempPath(), new Dictionary<string, byte[]> { ["cave.th"] = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")) }), "cave.th");

    [Fact]
    public void Totals_count_what_Therion_counts()
    {
        var t = SurveyTotals.Of(Read(Cave));
        Assert.Equal(17.5, t.Length, 6);
        // 1, 2, 3 (= 0@b), s1, t1 and 1@b.
        Assert.Equal((3, 6, 1, 6, 1), (t.Surveys, t.Shots, t.Splays, t.Stations, t.Entrances));
    }

    [Fact]
    public void The_difference_of_two_totals_is_the_sum_of_the_comparison()
    {
        var before = Read(Cave);
        var after = Read(Cave.Replace("2 3 5 90 0", "2 3 6.25 90 0").Replace("3 t1 7 0 0", "3 t1 9 0 0"));
        var diff = SurveyDiff.Compare(before, after);
        Assert.Equal(1.25, SurveyTotals.Of(after).Length - SurveyTotals.Of(before).Length, 6);
        Assert.Equal(1.25, diff.Totals.LengthChange, 6);
    }

    [Fact]
    public void An_empty_project_counts_nothing() =>
        Assert.Equal(new SurveyTotals(0, 0, 0, 0, 0, 0), SurveyTotals.Of(SurveySnapshotReader.Read(ProjectFiles.Empty(Path.GetTempPath()), null)));
}
