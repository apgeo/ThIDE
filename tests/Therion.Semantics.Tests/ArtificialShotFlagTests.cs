// Therion 6.4.1 shot flag `artificial` (therion#791): a man-made passage. It is drawn, modelled and
// used in loop closure like any shot; only the cave length leaves it out, and it is counted in no
// other bucket. Combined with duplicate, surface or splay it changes nothing.
//
// The centreline is the first one of Therion's own regression sample
// samples/tests/artificial-flag-issue-571/data.th (v6.4.1); its database.sql.ref gives that
// centreline LENGTH 30, SURFACE_LENGTH 10, DUPLICATE_LENGTH 10.

using System;
using System.Collections.Generic;
using System.Linq;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Syntax;

namespace Therion.Semantics.Tests;

public class ArtificialShotFlagTests
{
    private const string Sample = """
        survey artificial
          centreline
            data normal from to length compass clino
            1 2 10 0 0
            flags artificial
            2 3 10 0 0
            flags not artificial
            3 4 10 0 0
            flags artificial duplicate
            4 5 10 0 0
            flags not duplicate surface
            5 6 10 0 0
            flags not surface splay
            6 7 10 0 0
            flags not artificial not splay
            group
              flags artificial
              7 8 10 0 0
            endgroup
            8 9 10 0 0
          endcentreline
        endsurvey
        """;

    private static (WorkspaceSemanticModel Model, ParseResult<TherionFile> Parse) Build()
    {
        var parse = new ThParser().Parse("/p/data.th", Sample);
        var dict = new Dictionary<string, ParseResult<TherionFile>>(StringComparer.OrdinalIgnoreCase)
        {
            ["/p/data.th"] = parse,
        };
        return (WorkspaceSemanticModel.Build(dict, Array.Empty<XviFile>()), parse);
    }

    private static ShotFlags FlagsOf(WorkspaceSemanticModel m, string from) =>
        m.PerFile.Values.SelectMany(f => f.Shots).Single(s => s.From.Parts[^1] == from).Flags;

    [Fact]
    public void The_flag_parses_without_a_diagnostic()
    {
        var (_, parse) = Build();
        Assert.DoesNotContain(parse.Diagnostics, d => d.Code.Value == DiagnosticCodes.InvalidFlag);
        Assert.DoesNotContain(parse.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_flag_is_set_and_cleared_like_the_others()
    {
        var (m, _) = Build();
        Assert.Equal(ShotFlags.None, FlagsOf(m, "1"));
        Assert.Equal(ShotFlags.Artificial, FlagsOf(m, "2"));
        Assert.Equal(ShotFlags.None, FlagsOf(m, "3"));
        Assert.Equal(ShotFlags.Artificial | ShotFlags.Duplicate, FlagsOf(m, "4"));
        Assert.Equal(ShotFlags.Artificial | ShotFlags.Surface, FlagsOf(m, "5"));
        Assert.Equal(ShotFlags.Artificial | ShotFlags.Splay, FlagsOf(m, "6"));
        Assert.Equal(ShotFlags.Artificial, FlagsOf(m, "7"));
        Assert.Equal(ShotFlags.None, FlagsOf(m, "8"));        // the group's flag does not leak out
    }

    [Fact]
    public void Lengths_match_Therion_6_4_1()
    {
        var (m, _) = Build();

        var node = Assert.Single(ProjectStatistics.BuildSurveyTree(m));
        Assert.Equal(30, node.Length, 3);                     // Therion LENGTH 30
        Assert.Equal(30, ProjectStatistics.ComputeTotals(m).TotalLength, 3);

        var t = DataAnalytics.ComputeDetailedTotals(m);
        Assert.Equal(30, t.UndergroundLength, 3);
        Assert.Equal(10, t.SurfaceLength, 3);                 // Therion SURFACE_LENGTH 10
        Assert.Equal(10, t.DuplicateLength, 3);               // Therion DUPLICATE_LENGTH 10
        Assert.Equal(10, t.SplayLength, 3);
        Assert.Equal(40, t.TotalLength, 3);                   // underground + surface, as before
    }
}
