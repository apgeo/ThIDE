// Line-level links between a sketch and the centreline, as the Mapiah link uses them: the objects of
// a sketch with their lines, station checks (unresolved / ambiguous / equated / fixed), the points that
// draw a station, the station under a .th caret, and where a selected sketch element leads.
// Invented project: a cave with two surveys joined by an equate, one fixed station.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Therion.Semantics;
using Therion.Semantics.Sketches;
using Therion.Syntax;

namespace Therion.Semantics.Tests;

public sealed class SketchLinksTests
{
    private const string MainTh = """
        survey cave
          input entrance.th
          input deep.th
          equate 3@entrance 1@deep
        endsurvey
        """;

    private const string EntranceTh = """
        survey entrance
          centreline
            fix 1 100 200 300
            data normal from to length compass clino
            1 2 10 90 0
            2 3 10 90 0
          endcentreline
          input entrance-plan.th2
        endsurvey
        """;

    private const string DeepTh = """
        survey deep
          centreline
            data normal from to length compass clino
            1 2 5 180 -10
            2 9 5 180 -10
          endcentreline
        endsurvey
        """;

    // Line numbers: 1 encoding, 2 scrap, 3..7 objects, 8 endscrap.
    private const string SketchTh2 = """
        encoding utf-8
        scrap s1 -projection plan
          point 10 20 station -name 1
          point 30 40 station -name 3
          point 50 60 station -name 77
          line wall -id w1
          endline
        endscrap
        """;

    private static WorkspaceSemanticModel Build(params (string Path, string Text)[] files)
    {
        var parsed = new Dictionary<string, ParseResult<TherionFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in files)
            parsed[path] = path.EndsWith(".th2", StringComparison.OrdinalIgnoreCase)
                ? new Th2Parser().Parse(path, text)
                : new ThParser().Parse(path, text);
        return WorkspaceSemanticModel.Build(parsed, Array.Empty<XviFile>(), _ => true);
    }

    private static WorkspaceSemanticModel Cave() => Build(
        ("/p/cave.th", MainTh), ("/p/entrance.th", EntranceTh), ("/p/deep.th", DeepTh), ("/p/entrance-plan.th2", SketchTh2));

    private static ImmutableArray<SketchObject> Sketch(string text = SketchTh2) =>
        SketchLinks.Objects(new Th2Parser().Parse("/p/entrance-plan.th2", text).Value);

    [Fact]
    public void Objects_list_the_scrap_and_its_points_lines_and_areas_with_their_lines()
    {
        var objects = Sketch();
        Assert.Equal(["scrap", "point", "point", "point", "line"], objects.Select(o => o.Kind));
        // Blocks span their opener to their last child (the end… line is not part of the span).
        Assert.Equal(new LineRange(2, 6), objects[0].Lines);
        Assert.Equal(new LineRange(3, 3), objects[1].Lines);
        Assert.Equal("1", objects[1].StationName);
        Assert.Equal(new LineRange(6, 6), objects[4].Lines);
        Assert.Equal("w1", objects[4].Id);
        Assert.All(objects, o => Assert.Equal("s1", o.ScrapId));
    }

    [Fact]
    public void A_caret_on_a_scrap_line_reveals_the_whole_scrap_and_elsewhere_its_own_line()
    {
        var objects = Sketch();
        Assert.Equal(new LineRange(2, 6), SketchLinks.CaretLines(objects, 2));
        Assert.Equal(new LineRange(4, 4), SketchLinks.CaretLines(objects, 4));
    }

    [Fact]
    public void Station_checks_report_unresolved_equated_and_fixed_points()
    {
        var checks = SketchLinks.CheckStations(Cave(), "/p/entrance-plan.th2", Sketch());

        Assert.Equal(3, checks.Length);
        var fixedPoint = checks.Single(c => c.StationName == "1");
        Assert.Equal(SketchStationStatus.Fixed, fixedPoint.Status);
        Assert.Equal(new LineRange(3, 3), fixedPoint.Lines);

        var equated = checks.Single(c => c.StationName == "3");
        Assert.Equal(SketchStationStatus.Equated, equated.Status);
        Assert.Equal(["1@deep"], equated.EquatedWith);
        Assert.False(equated.IsFixed);

        var missing = checks.Single(c => c.StationName == "77");
        Assert.Equal(SketchStationStatus.Unresolved, missing.Status);
        Assert.Equal(new LineRange(5, 5), missing.Lines);
    }

    [Fact]
    public void A_bare_name_shared_by_several_stations_and_not_settled_by_the_file_graph_is_ambiguous()
    {
        // The sketch is input by nothing; "2" exists in both surveys.
        var ws = Build(("/p/cave.th", MainTh), ("/p/entrance.th", EntranceTh.Replace("  input entrance-plan.th2\n", "")),
            ("/p/deep.th", DeepTh), ("/p/loose.th2", "scrap s9\n  point 1 1 station -name 2\nendscrap\n"));
        var objects = SketchLinks.Objects(new Th2Parser().Parse("/p/loose.th2", "scrap s9\n  point 1 1 station -name 2\nendscrap\n").Value);

        var check = Assert.Single(SketchLinks.CheckStations(ws, "/p/loose.th2", objects));
        Assert.Equal(SketchStationStatus.Ambiguous, check.Status);
        Assert.Equal(2, check.Candidates);
    }

    [Fact]
    public void Points_referencing_a_station_are_found_by_resolving_their_names()
    {
        var ws = Cave();
        var station3 = ws.StationsByQn["entrance.3"].Name;
        Assert.Equal([new LineRange(4, 4)], SketchLinks.PointsReferencing(ws, "/p/entrance-plan.th2", Sketch(), station3));
        Assert.Empty(SketchLinks.PointsReferencing(ws, "/p/entrance-plan.th2", Sketch(), ws.StationsByQn["deep.9"].Name));
    }

    [Fact]
    public void The_station_under_a_caret_in_a_th_file_is_found_in_centreline_rows_and_equates()
    {
        var ws = Cave();
        var entrance = ws.PerFile["/p/entrance.th"];
        int row = EntranceTh.IndexOf("2 3 10", StringComparison.Ordinal);
        Assert.Equal("entrance.2", SketchLinks.StationAt(ws, entrance, "/p/entrance.th", row)!.Name.ToString());
        Assert.Equal("entrance.3", SketchLinks.StationAt(ws, entrance, "/p/entrance.th", row + 2)!.Name.ToString());
        Assert.Null(SketchLinks.StationAt(ws, entrance, "/p/entrance.th", EntranceTh.IndexOf("centreline", StringComparison.Ordinal)));

        var main = ws.PerFile["/p/cave.th"];
        int eq = MainTh.IndexOf("3@entrance", StringComparison.Ordinal);
        Assert.Equal("entrance.3", SketchLinks.StationAt(ws, main, "/p/cave.th", eq)!.Name.ToString());
    }

    [Fact]
    public void A_selected_station_point_goes_to_its_definition_or_to_its_sketch_line()
    {
        var ws = Cave();
        var point = new SketchSelection("point", "station", null, "3", "s1", 4, 4);

        var def = SketchLinks.Resolve(ws, "/p/entrance-plan.th2", Sketch(), point, dirty: false, preferStationDefinition: true);
        Assert.Null(def!.SketchLines);
        Assert.Equal("/p/entrance.th", def.StationDefinition!.Value.FilePath);

        var line = SketchLinks.Resolve(ws, "/p/entrance-plan.th2", Sketch(), point, dirty: false, preferStationDefinition: false);
        Assert.Equal(new LineRange(4, 4), line!.SketchLines);

        // An unresolvable station point falls back to its lines.
        var lost = SketchLinks.Resolve(ws, "/p/entrance-plan.th2", Sketch(), point with { Name = "77", FirstLine = 5, LastLine = 5 }, false, true);
        Assert.Equal(new LineRange(5, 5), lost!.SketchLines);
    }

    [Fact]
    public void A_dirty_sketch_is_located_by_id_scrap_or_station_name_or_not_at_all()
    {
        var objects = Sketch();
        // The lines Mapiah sends while dirty are stale: identity wins.
        Assert.Equal(new LineRange(6, 6),
            SketchLinks.Resolve(null, "/p/x.th2", objects, new SketchSelection("line", "wall", "w1", null, "s1", 40, 41), dirty: true, false)!.SketchLines);
        Assert.Equal(new LineRange(2, 6),
            SketchLinks.Resolve(null, "/p/x.th2", objects, new SketchSelection("scrap", null, null, null, "s1", 40, 60), dirty: true, false)!.SketchLines);
        Assert.Equal(new LineRange(4, 4),
            SketchLinks.Resolve(null, "/p/x.th2", objects, new SketchSelection("point", "station", null, "3", "s1", 99, 99), dirty: true, false)!.SketchLines);
        Assert.Null(SketchLinks.Resolve(null, "/p/x.th2", objects, new SketchSelection("line", "wall", null, null, "s1", 40, 41), dirty: true, false));
    }

    [Fact]
    public void Relative_references_drop_the_shared_surveys()
    {
        var a = Therion.Semantics.QualifiedName.Of("cave", "deep", "1");
        Assert.Equal("1@deep", SketchLinks.RelativeReference(a, Therion.Semantics.QualifiedName.Of("cave", "entrance", "3")));
        Assert.Equal("1", SketchLinks.RelativeReference(a, Therion.Semantics.QualifiedName.Of("cave", "deep", "2")));
        Assert.Equal("1@deep.cave", SketchLinks.RelativeReference(a, Therion.Semantics.QualifiedName.Of("other", "x", "2")));
    }

    [Fact]
    public void An_equate_with_a_station_of_a_nested_survey_marks_the_point_equated()
    {
        const string th = """
            survey cave
              input plan.th2
              centreline
                data normal from to length compass clino
                1 2 10 0 0
              endcentreline
              survey side
                centreline
                  data normal from to length compass clino
                  a b 5 270 0
                endcentreline
              endsurvey
              equate 2 b@side
            endsurvey
            """;
        const string th2 = """
            encoding utf-8
            scrap s1 -projection plan
              point 0 0 station -name 2
            endscrap
            """;
        var ws = Build(("/q/cave.th", th), ("/q/plan.th2", th2));
        var checks = SketchLinks.CheckStations(ws, "/q/plan.th2",
            SketchLinks.Objects(new Th2Parser().Parse("/q/plan.th2", th2).Value));

        var equated = Assert.Single(checks);
        Assert.Equal(SketchStationStatus.Equated, equated.Status);
        Assert.Equal(["b@side"], equated.EquatedWith);
    }
}

