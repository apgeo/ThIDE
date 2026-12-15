// New passages to highlight: the legs a change added and removed, with survey and team, picked per survey
// or per team member, and matched against the legs a viewer draws (top-down dotted names). Also the check
// that a combined survey file brings no new diagnostic. Invented survey data only.

using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class PassageHighlightTests
{
    private static SurveyChangeSet TwoNewLegsOneGone()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "flags duplicate", "    2 4 6.0 20 5\n    4 5 2.0 30 0\n    4 - 1.0 0 0");
        after["entrance.th"] = Entrance.Replace("    2 3 5.00 180 -10\n", "");
        return Diff(Project(), after);
    }

    [Fact]
    public void Added_and_removed_legs_come_with_their_survey_and_team_splays_left_out()
    {
        var legs = PassageHighlight.FromChanges(TwoNewLegsOneGone());

        Assert.Equal(3, legs.Length);
        Assert.Equal(
            [("2@lower.cave", "4@lower.cave", ChangeKind.Added), ("4@lower.cave", "5@lower.cave", ChangeKind.Added), ("2@entrance.cave", "3@entrance.cave", ChangeKind.Removed)],
            legs.Select(l => (l.From, l.To, l.Kind)));
        Assert.All(legs.Where(l => l.IsAdded), l =>
        {
            Assert.Equal("lower.cave", l.Survey);
            Assert.Equal(["Dan Vasile"], l.Team);
        });
        var gone = legs.Single(l => !l.IsAdded);
        Assert.Equal("entrance.cave", gone.Survey);
        Assert.Equal(["Ana Pop", "Ion Ionescu"], gone.Team);
        Assert.Equal(5.0, gone.Length, 6);
    }

    [Fact]
    public void A_report_carries_its_legs()
    {
        var report = ChangeReportBuilder.Build(TwoNewLegsOneGone(), "a", "b");
        Assert.Equal(3, report.Legs.Length);
        var back = ChangeReportBuilder.FromJson(ChangeReportBuilder.ToJson(report))!;
        Assert.Equal(report.Legs.Select(l => (l.From, l.To, l.Kind)), back.Legs.Select(l => (l.From, l.To, l.Kind)));
    }

    [Fact]
    public void Legs_are_picked_per_survey_and_per_team_member()
    {
        var legs = PassageHighlight.FromChanges(TwoNewLegsOneGone());

        Assert.Equal(2, PassageHighlight.OfSurvey(legs, "lower.cave").Count());
        Assert.Empty(PassageHighlight.OfSurvey(legs, "cave"));
        Assert.Equal(2, PassageHighlight.OfTeamMember(legs, "dan vasile").Count());
        Assert.Equal(["2@entrance.cave"], PassageHighlight.OfTeamMember(legs, "Ion Ionescu").Select(l => l.From));
        Assert.Empty(PassageHighlight.OfTeamMember(legs, "Nobody"));
    }

    [Theory]
    [InlineData("3@sump.cave", "cave.sump.3")]
    [InlineData("N32.11@a.b", "b.a.N32.11")]
    [InlineData("7", "7")]
    public void Full_names_become_top_down_model_names(string full, string model) =>
        Assert.Equal(model, PassageHighlight.ModelName(full));

    [Theory]
    [InlineData("cave.sump.3", "cave.sump.3", true)]
    [InlineData("root.cave.sump.3", "cave.sump.3", true)]
    [InlineData("cave.sump.3", "ump.3", false)]
    [InlineData("cave.sump.3", "cave.sump.4", false)]
    public void Station_names_match_with_or_without_outer_surveys(string a, string b, bool same) =>
        Assert.Equal(same, PassageHighlight.SameStation(a, b));

    [Fact]
    public void Drawn_legs_are_matched_either_way_round_and_under_another_root()
    {
        var legs = PassageHighlight.FromChanges(TwoNewLegsOneGone());
        (string, string)[] drawn =
        [
            ("cave.lower.0", "cave.lower.1"),       // old leg
            ("cave.lower.4", "cave.lower.2"),       // new, the other way round
            ("club.cave.lower.4", "club.cave.lower.5"),   // new, in a model with a survey above the project's
            ("cave.entrance.2", "cave.entrance.3"), // removed
        ];

        var hits = PassageHighlight.Match(drawn, legs);

        Assert.Equal([1, 2, 3], hits.Select(h => h.Index));
        Assert.Equal([ChangeKind.Added, ChangeKind.Added, ChangeKind.Removed], hits.Select(h => h.Leg.Kind));
    }

    [Fact]
    public void Station_names_with_dots_are_matched()
    {
        var leg = new HighlightLeg("N32.11@a.cave", "N32.12@a.cave", ChangeKind.Added, "a.cave", 3, []);
        var hits = PassageHighlight.Match([("root.cave.a.N32.11", "root.cave.a.N32.12")], [leg]);
        Assert.Single(hits);
    }

    // ---- the check of a combined file -----------------------------------------------------------

    private const string Ancestor = "survey north\n  centreline\n    data normal from to length compass clino\n    1 2 5.0 90 0\n  endcentreline\nendsurvey\n";

    private static string With(params string[] rows) =>
        Ancestor.Replace("    1 2 5.0 90 0\n", "    1 2 5.0 90 0\n" + string.Concat(rows.Select(r => "    " + r + "\n")));

    [Fact]
    public void A_combined_file_with_both_sides_rows_has_no_new_diagnostics()
    {
        var combined = With("2 3 4.0 100 -5", "2 4 3.0 200 10");
        Assert.Empty(MergeCheck.NewDiagnostics("north.th", combined, Ancestor, With("2 3 4.0 100 -5"), With("2 4 3.0 200 10")));
    }

    [Fact]
    public void A_combined_file_that_breaks_the_survey_is_refused()
    {
        var combined = With("2 3 4.0 100 -5", "2 4 three 200 10 99");
        var found = MergeCheck.NewDiagnostics("north.th", combined, Ancestor, With("2 3 4.0 100 -5"), Ancestor);
        Assert.NotEmpty(found);
        Assert.False(MergeCheck.Accept("north.th", System.Text.Encoding.UTF8.GetBytes(combined), System.Text.Encoding.UTF8.GetBytes(Ancestor),
            System.Text.Encoding.UTF8.GetBytes(With("2 3 4.0 100 -5")), System.Text.Encoding.UTF8.GetBytes(Ancestor)));
    }

    [Fact]
    public void Findings_a_side_already_had_may_come_along()
    {
        var bad = "2 4 three 200 10 99";
        var combined = With("2 3 4.0 100 -5", bad);
        Assert.Empty(MergeCheck.NewDiagnostics("north.th", combined, Ancestor, With("2 3 4.0 100 -5"), With(bad)));
    }
}
