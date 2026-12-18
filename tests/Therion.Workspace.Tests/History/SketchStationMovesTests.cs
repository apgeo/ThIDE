// Stations the survey data moved, mapped to the station points of a sketch, as the Mapiah link's
// git-stations layer shows them. Invented cave: a main survey with a fixed station and a sub-survey
// joined by an equate; the sketch names a station of the sub-survey as 1.12@sub.

using System.Text;
using Therion.Semantics;
using Therion.Semantics.Sketches;
using Therion.Syntax;
using Therion.Workspace.History;

namespace Therion.Workspace.Tests.History;

public sealed class SketchStationMovesTests
{
    private const string Config = "source cave.th\n";

    private static readonly string Cave = HistoryFixtures.Lf("""
        survey cave
          input sub.th
          centreline
            fix 1 0 0 0
            data normal from to length compass clino
            1 2 10 90 0
            2 3 10 90 0
          endcentreline
          equate 3 0@sub
          input plan.th2
        endsurvey
        """);

    private static readonly string Sub = HistoryFixtures.Lf("""
        survey sub
          centreline
            data normal from to length compass clino
            0 1.11 5 0 0
            1.11 1.12 5 0 0
          endcentreline
        endsurvey
        """);

    // Lines: 1 encoding, 2 scrap, 3 station 1, 4 station 2, 5 station 3, 6 station 1.12@sub, 7 endscrap.
    private static readonly string Plan = HistoryFixtures.Lf("""
        encoding utf-8
        scrap s1 -projection plan
          point 0 0 station -name 1
          point 10 0 station -name 2
          point 20 0 station -name 3
          point 20 10 station -name 1.12@sub
        endscrap
        """);

    private static Dictionary<string, string> Project(string? cave = null, string? sub = null) => new()
    {
        ["thconfig"] = Config,
        ["cave.th"] = cave ?? Cave,
        ["sub.th"] = sub ?? Sub,
        ["plan.th2"] = Plan,
    };

    private static string PlanPath => Path.Combine(HistoryFixtures.Root, "plan.th2");

    private static IReadOnlyDictionary<string, double> Moved(Dictionary<string, string> before, Dictionary<string, string> after) =>
        SketchStationMoves.Compute(HistoryFixtures.Files(before), HistoryFixtures.Files(after), "thconfig", tolerance: 0.05);

    /// <summary>The project as the editors see it (the version on disk), for resolving the sketch's station names.</summary>
    private static WorkspaceSemanticModel Workspace(Dictionary<string, string> texts)
    {
        var parsed = new Dictionary<string, ParseResult<TherionFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, text) in texts)
        {
            var path = Path.Combine(HistoryFixtures.Root, rel);
            if (rel.EndsWith(".th2", StringComparison.Ordinal)) parsed[path] = new Th2Parser().Parse(path, text);
            else if (rel.EndsWith(".th", StringComparison.Ordinal)) parsed[path] = new ThParser().Parse(path, text);
        }
        return WorkspaceSemanticModel.Build(parsed, Array.Empty<XviFile>(), _ => true);
    }

    private static IReadOnlyList<MovedStationPoint> Points(Dictionary<string, string> after, IReadOnlyDictionary<string, double> moved) =>
        SketchStationMoves.Points(Workspace(after), PlanPath, SketchLinks.Objects(new Th2Parser().Parse(PlanPath, Plan).Value), moved);

    [Fact]
    public void A_longer_shot_moves_the_stations_beyond_it_including_those_of_a_sub_survey_and_their_points()
    {
        var after = Project(cave: Cave.Replace("2 3 10 90 0", "2 3 10.42 90 0"));
        var moved = Moved(Project(), after);

        Assert.Equal(["0@sub.cave", "1.11@sub.cave", "1.12@sub.cave", "3@cave"], moved.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.All(moved.Values, d => Assert.Equal(0.42, d, 3));

        var points = Points(after, moved);
        Assert.Equal(
            [
                new MovedStationPoint(new LineRange(5, 5), "3", "3@cave", 0.42),
                new MovedStationPoint(new LineRange(6, 6), "1.12@sub", "1.12@sub.cave", 0.42),
            ],
            points);
    }

    [Fact]
    public void The_numbers_are_those_of_the_what_changed_report()
    {
        var after = Project(cave: Cave.Replace("1 2 10 90 0", "1 2 10 92 0"));
        var report = SurveyDiff.Compare(HistoryFixtures.Files(Project()), HistoryFixtures.Files(after), "thconfig");
        var fromReport = report.Surveys.SelectMany(s => s.StationsMoved).ToDictionary(m => m.Station, m => m.Distance);

        Assert.NotEmpty(fromReport);
        Assert.Equal(fromReport.OrderBy(kv => kv.Key, StringComparer.Ordinal), Moved(Project(), after).OrderBy(kv => kv.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void A_station_that_moved_less_than_the_tolerance_is_not_flagged()
    {
        var after = Project(sub: Sub.Replace("1.11 1.12 5 0 0", "1.11 1.12 5.02 0 0"));
        var moved = Moved(Project(), after);

        Assert.Empty(moved);
        Assert.Empty(Points(after, moved));
        // A tolerance below the change flags it.
        var strict = SketchStationMoves.Compute(HistoryFixtures.Files(Project()), HistoryFixtures.Files(after), "thconfig", tolerance: 0.01);
        Assert.Equal(0.02, Assert.Single(strict).Value, 3);
    }

    [Fact]
    public void A_removed_station_is_not_a_moved_one_and_its_point_is_not_flagged()
    {
        var after = Project(
            cave: Cave.Replace("2 3 10 90 0", "2 3 11 90 0"),
            sub: Sub.Replace("    1.11 1.12 5 0 0\n", ""));
        var moved = Moved(Project(), after);

        Assert.DoesNotContain("1.12@sub.cave", moved.Keys);
        Assert.Contains("1.11@sub.cave", moved.Keys);
        var point = Assert.Single(Points(after, moved));
        Assert.Equal("3", point.Name);
        Assert.Equal(1.0, point.Distance, 3);
    }

    [Fact]
    public void Nothing_moves_when_only_the_sketch_changed_or_a_version_does_not_read()
    {
        var sketchOnly = Project();
        sketchOnly["plan.th2"] = Plan.Replace("point 0 0", "point 1 1");
        Assert.Empty(Moved(Project(), sketchOnly));

        var broken = Project(cave: Cave.Replace("2 3 10 90 0", "2 3 10.42 90 0").Replace("  endcentreline\n", ""));
        Assert.False(SketchStationMoves.ReadsCleanly(HistoryFixtures.Read(broken)));
        Assert.Empty(Moved(Project(), broken));
    }

    [Fact]
    public void A_name_two_moved_stations_could_be_is_left_out()
    {
        // The workspace names the sub-survey's stations from its own file (sub.1.12); which outer survey
        // inputs it only the comparison knows.
        var after = Project();
        var one = new Dictionary<string, double> { ["1.12@sub.cave"] = 0.3 };
        Assert.Equal("1.12@sub.cave", Assert.Single(Points(after, one)).Station);

        var two = new Dictionary<string, double> { ["1.12@sub.cave"] = 0.3, ["1.12@sub.other"] = 0.4 };
        Assert.Empty(Points(after, two));

        // Another sub-survey's station of the same name is not this one.
        Assert.Empty(Points(after, new Dictionary<string, double> { ["1.12@deep.cave"] = 0.3 }));
    }

    [Fact]
    public void The_working_tree_of_a_project_folder_is_read_relative_to_the_repository_top()
    {
        var top = Path.Combine(Path.GetTempPath(), "thide-moves-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(top, "caves", ".hidden"));
            File.WriteAllText(Path.Combine(top, "caves", "cave.th"), Cave, Encoding.UTF8);
            File.WriteAllText(Path.Combine(top, "caves", ".hidden", "x.th"), Sub, Encoding.UTF8);
            File.WriteAllText(Path.Combine(top, "other.th"), Sub, Encoding.UTF8);

            var files = ProjectFiles.FromDiskUnder(top, Path.Combine(top, "caves"));
            Assert.Equal(["caves/cave.th"], files.Paths);
            Assert.NotNull(files.Read("caves/cave.th"));
        }
        finally { Directory.Delete(top, recursive: true); }
    }
}
