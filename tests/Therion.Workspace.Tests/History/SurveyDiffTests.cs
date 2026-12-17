using System.Text;
using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class SurveyDiffTests
{
    [Fact]
    public void The_same_project_has_no_changes()
    {
        var d = Diff(Project(), Project());

        Assert.True(d.IsEmpty);
        Assert.False(d.HasSurveyChanges);
    }

    [Fact]
    public void A_checkout_with_CRLF_against_the_LF_commit_is_no_change()
    {
        // core.autocrlf=true: the commit has LF, the working tree CRLF. Neither the data nor the files changed.
        var crlf = Project().ToDictionary(kv => kv.Key, kv => kv.Value.Replace("\n", "\r\n"));

        var d = Diff(Project(), crlf);

        Assert.True(d.IsEmpty);
        Assert.Empty(d.Files);
    }

    [Theory]
    [InlineData("a\nb\n", "a\r\nb\r\n", true)]
    [InlineData("a\r\nb", "a\nb", true)]
    [InlineData("a\nb\n", "a\nc\n", false)]
    [InlineData("a\rb", "a\nb", false)]          // a lone CR is a different byte, not a line ending pair
    [InlineData("a\r\n", "a", false)]
    [InlineData("a\r", "a", false)]
    public void Content_is_the_same_when_only_CRLF_and_LF_differ(string a, string b, bool same) =>
        Assert.Equal(same, SurveyDiff.SameContent(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b)));

    [Fact]
    public void Added_shots_count_their_length_splays_apart()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "flags duplicate", "    2 4 6.0 20 5\n    4 - 1.0 0 0\n    4 - 0.8 90 0");

        var d = Diff(Project(), after);

        var s = Assert.Single(d.Surveys);
        Assert.Equal(("lower.cave", ChangeKind.Changed), (s.Survey, s.Kind));
        Assert.Equal(1, s.ShotsAdded);
        Assert.Equal(6.0, s.LengthAdded, 6);
        Assert.Equal(6.0, s.LengthChange, 6);
        Assert.Equal(2, s.SplaysAdded);
        Assert.Equal(["4@lower.cave"], s.StationsAdded);
        var shot = Assert.Single(s.Shots);
        Assert.Equal((ChangeKind.Added, "2@lower.cave", "4@lower.cave", 6.0), (shot.Kind, shot.From, shot.To, shot.Length));
        Assert.Equal(["Dan Vasile"], s.Team);
        Assert.Equal(["2026.02.15"], s.Dates);
        Assert.Equal([new TeamShare("Dan Vasile", 1, 6.0)], s.AddedBy);
        Assert.Equal(1, d.Totals.ShotsAdded);
        Assert.Equal(2, d.Totals.SplaysAdded);
    }

    [Fact]
    public void Duplicate_and_surface_shots_add_no_length()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "endcentreline",
            "    flags surface\n    2 5 7 0 0\n    flags not surface\n    flags duplicate\n    2 6 8 0 0\n    flags not duplicate\n    2 7 9 0 0 # counts");

        var s = Assert.Single(Diff(Project(), after).Surveys);

        Assert.Equal(3, s.ShotsAdded);
        Assert.Equal(9.0, s.LengthAdded, 6);
        Assert.Equal(9.0, s.LengthChange, 6);
    }

    [Fact]
    public void A_corrected_reading_is_a_changed_shot_with_its_deltas()
    {
        var after = Project();
        after["lower.th"] = Lower.Replace("    1 2 3.0 10 0\n    flags duplicate", "    1 2 3.2 12 -1\n    flags duplicate");

        var s = Assert.Single(Diff(Project(), after).Surveys);

        Assert.Equal((0, 0, 1), (s.ShotsAdded, s.ShotsRemoved, s.ShotsChanged));
        var c = Assert.Single(s.Shots);
        Assert.Equal(ChangeKind.Changed, c.Kind);
        Assert.Equal(0.2, c.LengthDelta, 6);
        Assert.Equal(2.0, c.BearingDelta, 6);
        Assert.Equal(-1.0, c.GradientDelta, 6);
        Assert.Equal(0.2, s.LengthChange, 6);
        // The duplicate shot between the same stations is unchanged: equal shots are matched first.
        Assert.False(c.FlagsChanged);
    }

    [Fact]
    public void A_shot_written_the_other_way_round_is_the_same_shot()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("1 2 10.00 90 0", "2 1 10 270 0").Replace("2 3 5.00 180 -10", "3 2 5 0 10");

        Assert.Empty(Diff(Project(), after).Surveys);
    }

    [Fact]
    public void Units_that_give_the_same_metres_are_no_change()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("1 2 10.00 90 0", "units length centimetres\n    1 2 1000 90 0\n    units length metres");

        Assert.Empty(Diff(Project(), after).Surveys);
    }

    [Fact]
    public void Removed_shots_and_a_removed_survey()
    {
        var after = Project();
        after["cave.th"] = Cave.Replace("  input lower.th\n", "").Replace("  equate 3@entrance 0@lower\n", "");
        after.Remove("lower.th");

        var d = Diff(Project(), after);

        var s = Assert.Single(d.Surveys);
        Assert.Equal(("lower.cave", ChangeKind.Removed), (s.Survey, s.Kind));
        Assert.Equal(3, s.ShotsRemoved);
        Assert.Equal(7.0, s.LengthRemoved, 6);   // the duplicate does not count
        Assert.Equal(-7.0, s.LengthChange, 6);
        Assert.Equal(["Dan Vasile"], s.Team);
        Assert.Contains(d.Equates, e => e.Kind == ChangeKind.Removed);
        Assert.Contains(d.Includes, i => i is { Kind: ChangeKind.Removed, From: "cave.th", To: "lower.th" });
        Assert.Contains(d.Files, f => f is { Kind: FileChangeKind.Removed, Path: "lower.th" });
        Assert.Contains(d.Files, f => f is { Kind: FileChangeKind.Modified, Path: "cave.th" });
    }

    [Fact]
    public void A_new_survey_file_and_its_input()
    {
        var after = Project();
        after["cave.th"] = Insert(Cave, "equate", "  input side.th");
        after["side.th"] = """
            survey side -title "Side passage"
              centreline
                date 2026.03.01
                team "Ana Pop"
                data normal from to length compass clino
                0 1 2.5 0 0
                1 2 2.5 0 0
                1 - 1 90 0
              endcentreline
            endsurvey
            """;

        var d = Diff(Project(), after);

        var s = Assert.Single(d.Surveys);
        Assert.Equal(("side.cave", ChangeKind.Added, "Side passage"), (s.Survey, s.Kind, s.Title));
        Assert.Equal((2, 5.0, 1), (s.ShotsAdded, s.LengthAdded, s.SplaysAdded));
        Assert.Empty(s.Header);
        Assert.Equal(["2026.03.01"], s.Dates);
        Assert.Contains(d.Includes, i => i is { Kind: ChangeKind.Added, From: "cave.th", To: "side.th" });
        Assert.Contains(d.Files, f => f is { Kind: FileChangeKind.Added, Path: "side.th" });
    }

    [Fact]
    public void Header_changes_are_listed_per_field()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("date 2026.02.14", "date 2026.02.13").Replace("team \"Ion Ionescu\"", "team \"Ion Ionescu\"\n    team \"Maria Radu\"\n    instrument compass \"Test-1\"");

        var s = Assert.Single(Diff(Project(), after).Surveys);

        Assert.Contains(s.Header, h => h.Field == HeaderField.Date && h.Added.SequenceEqual(["2026.02.13"]) && h.Removed.SequenceEqual(["2026.02.14"]));
        Assert.Contains(s.Header, h => h.Field == HeaderField.Team && h.Added.SequenceEqual(["Maria Radu"]) && h.Removed.IsEmpty);
        Assert.Contains(s.Header, h => h.Field == HeaderField.Instruments);
        Assert.Equal(0, s.ShotsAdded + s.ShotsChanged + s.ShotsRemoved);
    }

    [Fact]
    public void Fixed_points_added_and_changed_with_their_cs()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("cs UTM34N", "cs UTM35N");
        after["lower.th"] = Insert(Lower, "data normal", "    fix 0 0 0 0");

        var d = Diff(Project(), after);

        var changed = Assert.Single(d.Fixes, f => f.Kind == ChangeKind.Changed);
        Assert.Equal(("1@entrance.cave", "UTM35N", "UTM34N"), (changed.Station, changed.Cs, changed.OldCs));
        var added = Assert.Single(d.Fixes, f => f.Kind == ChangeKind.Added);
        Assert.Equal(("0@lower.cave", null), (added.Station, added.Cs));
        Assert.True(d.HasSurveyChanges);
    }

    [Fact]
    public void Equates_added_and_removed_whatever_their_order()
    {
        var after = Project();
        after["cave.th"] = Cave.Replace("equate 3@entrance 0@lower", "equate 0@lower 3@entrance\n  equate 2@entrance 2@lower");

        var d = Diff(Project(), after);

        var e = Assert.Single(d.Equates);
        Assert.Equal((ChangeKind.Added, "2@entrance.cave"), (e.Kind, e.Stations[0]));
    }

    [Fact]
    public void A_corrected_shot_moves_the_stations_beyond_it()
    {
        var after = Project();
        after["lower.th"] = Lower.Replace("    0 1 4.0 0 -45", "    0 1 4.5 0 -45");

        var s = Assert.Single(Diff(Project(), after).Surveys);

        Assert.Equal(["1@lower.cave", "2@lower.cave"], s.StationsMoved.Select(m => m.Station));
        Assert.All(s.StationsMoved, m => Assert.Equal(0.5, m.Distance, 3));
    }

    [Fact]
    public void Moved_stations_can_be_left_out()
    {
        var after = Project();
        after["lower.th"] = Lower.Replace("    0 1 4.0 0 -45", "    0 1 4.5 0 -45");

        var d = Diff(Project(), after, new SurveyDiffOptions(ComputeMovedStations: false));

        Assert.False(d.MovedStationsComputed);
        Assert.Empty(Assert.Single(d.Surveys).StationsMoved);
    }

    [Fact]
    public void A_local_fix_that_moves_moves_its_piece()
    {
        var before = Project();
        before["lower.th"] = Insert(Lower, "data normal", "    fix 0 10 10 10");
        var after = Project();
        after["lower.th"] = Insert(Lower, "data normal", "    fix 0 10 10 11");

        var d = Diff(before, after);

        Assert.Contains(d.Surveys.SelectMany(s => s.StationsMoved), m => m.Station == "2@lower.cave" && Math.Abs(m.Distance - 1) < 1e-6);
        Assert.Contains(d.Surveys.SelectMany(s => s.StationsMoved), m => m.Station == "1@entrance.cave");
    }

    [Fact]
    public void A_renamed_file_is_one_change()
    {
        var after = Project();
        after["cave.th"] = Cave.Replace("input lower.th", "input deep/lower.th");
        after["deep/lower.th"] = after["lower.th"];
        after.Remove("lower.th");

        var d = Diff(Project(), after);

        Assert.Contains(new FileChange(FileChangeKind.Renamed, "deep/lower.th", "lower.th"), d.Files);
        Assert.DoesNotContain(d.Files, f => f.Kind is FileChangeKind.Added or FileChangeKind.Removed);
        Assert.Empty(d.Surveys);   // the survey data is the same
    }

    [Fact]
    public void A_rename_git_reports_with_edits_is_kept_as_a_rename()
    {
        var after = Project();
        after["cave.th"] = Cave.Replace("input lower.th", "input lower2.th");
        after["lower2.th"] = Lower.Replace("4.0", "4.1");
        after.Remove("lower.th");

        var plain = Diff(Project(), after);
        var hinted = Diff(Project(), after, new SurveyDiffOptions(Renames: [("lower.th", "lower2.th")]));

        Assert.Contains(plain.Files, f => f.Kind == FileChangeKind.Added);
        Assert.Contains(new FileChange(FileChangeKind.Renamed, "lower2.th", "lower.th"), hinted.Files);
    }

    [Fact]
    public void Problems_are_kept_with_their_side()
    {
        var after = Project();
        after["lower.th"] = Lower.Replace("  endcentreline\n", "");

        var d = Diff(Project(), after);

        var p = Assert.Single(d.Problems);
        Assert.Equal((ChangeSide.After, SnapshotProblemKind.ParseError, true), (p.Side, p.Problem.Kind, p.InChangedFile));
    }

    [Fact]
    public void Survey_files_in_any_encoding_compare_by_meaning()
    {
        var before = Project().ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value));
        var after = new Dictionary<string, byte[]>(before)
        {
            ["lower.th"] = Encoding.Latin1.GetBytes("encoding iso8859-1\n" + Lower),
        };

        var d = SurveyDiff.Compare(Bytes(before), Bytes(after), "thconfig");

        Assert.Empty(d.Surveys);
        Assert.Equal([new FileChange(FileChangeKind.Modified, "lower.th")], d.Files);
    }

    [Fact]
    public void Every_data_style_is_compared_in_metres_and_degrees()
    {
        var before = Project();
        before["lower.th"] = """
            survey lower
              centreline
                data cartesian from to easting northing altitude
                0 1 3 4 0
                data diving from to length compass fromdepth todepth
                1 2 5 90 10 13
              endcentreline
            endsurvey
            """;
        var after = Project();
        after["lower.th"] = """
            survey lower
              centreline
                data normal from to length compass clino
                0 1 5 36.86989765 0
                data diving from to length compass depthchange
                1 2 5 90 3
              endcentreline
            endsurvey
            """;

        Assert.Empty(Diff(before, after).Surveys);
    }
}
