using System.Globalization;
using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class SurveyCommitMessageTests
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-GB");
    private static readonly CultureInfo Ro = CultureInfo.GetCultureInfo("ro-RO");

    private static Dictionary<string, string> WithSidePassage(int shots)
    {
        var p = Project();
        p["cave.th"] = Insert(Cave, "equate", "  input side.th");
        var rows = string.Join("\n", Enumerable.Range(0, shots).Select(i => $"    {i} {i + 1} 4.7 0 0"));
        p["side.th"] = $"survey side -title \"Lower passage\"\n  centreline\n    date 2026.02.14\n    team \"Ana Pop\"\n    team \"Ion Ionescu\"\n" +
                       $"    data normal from to length compass clino\n{rows}\n  endcentreline\nendsurvey\n";
        return p;
    }

    [Fact]
    public void A_new_survey_gives_structured_data()
    {
        var msg = SurveyCommitMessage.Build(Diff(Project(), WithSidePassage(2)))!;

        Assert.Equal(CommitMessageKeys.AddSurvey, msg.Subject.Key);
        Assert.Equal("Lower passage", msg.Subject["survey"]);
        Assert.Equal("2", msg.Subject["shots"]);
        Assert.Equal("9.4", msg.Subject["length"]);
        Assert.Equal("Ana Pop\nIon Ionescu", msg.Subject["team"]);
        Assert.Equal("2026-02-14", msg.Subject["date"]);
        Assert.Contains(msg.Subject.Arguments, a => a is { Name: "length", Kind: MessageArgumentKind.Metres });
        Assert.Empty(msg.Body);
    }

    [Fact]
    public void Renders_in_english_and_romanian()
    {
        var msg = SurveyCommitMessage.Build(Diff(Project(), WithSidePassage(2)))!;

        Assert.Equal("Add survey Lower passage (2 shots, 9.4 m), team Ana Pop, Ion Ionescu, 2026-02-14",
            CommitMessageRenderer.Render(msg, null, En));
        Assert.Equal("Adaugă topografia Lower passage (2 vize, 9,4 m), echipa Ana Pop, Ion Ionescu, 2026-02-14",
            CommitMessageRenderer.Render(msg, null, Ro));
    }

    [Theory]
    [InlineData(1, "1 shot", "1 viză")]
    [InlineData(19, "19 shots", "19 vize")]
    [InlineData(20, "20 shots", "20 de vize")]
    public void Plural_forms_follow_the_language(int shots, string en, string ro)
    {
        var msg = SurveyCommitMessage.Build(Diff(Project(), WithSidePassage(shots)))!;

        Assert.Contains(en, CommitMessageRenderer.Render(msg, null, En));
        Assert.Contains(ro, CommitMessageRenderer.Render(msg, null, Ro));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(19, 1)]
    [InlineData(20, 2)]
    [InlineData(100, 2)]
    [InlineData(101, 1)]
    [InlineData(120, 2)]
    public void Three_forms_are_romanian_style(int n, int form)
    {
        var forms = new[] { "one", "few", "other" };
        Assert.Equal(forms[form], CommitMessageRenderer.Plural(new MessageArgument("n", MessageArgumentKind.Count, n.ToString(CultureInfo.InvariantCulture)), forms));
    }

    [Fact]
    public void Missing_team_and_date_leave_their_parts_out()
    {
        var p = WithSidePassage(1);
        p["side.th"] = p["side.th"].Replace("    date 2026.02.14\n", "").Replace("    team \"Ana Pop\"\n    team \"Ion Ionescu\"\n", "");

        var msg = SurveyCommitMessage.Build(Diff(Project(), p))!;

        Assert.Null(msg.Subject["team"]);
        Assert.Equal("Add survey Lower passage (1 shot, 4.7 m)", CommitMessageRenderer.Render(msg, null, En));
    }

    [Fact]
    public void Extending_a_survey_and_correcting_another_lists_both()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "flags duplicate", "    2 4 6.0 20 5");
        after["entrance.th"] = Entrance.Replace("2 3 5.00 180 -10", "2 3 5.20 180 -10");

        var msg = SurveyCommitMessage.Build(Diff(Project(), after, new SurveyDiffOptions(ComputeMovedStations: false)))!;

        Assert.Equal(CommitMessageKeys.UpdateSurveys, msg.Subject.Key);
        Assert.Equal(["2", "1", "6.0"], new[] { msg.Subject["count"], msg.Subject["shots"], msg.Subject["length"] });
        Assert.Equal(
            "Update 2 surveys (+1 shot, +6.0 m)\n\n- lower: +1 shot, +6.0 m, team Dan Vasile, 2026-02-15\n- entrance: 1 shot corrected",
            CommitMessageRenderer.Render(msg, null, En));
    }

    [Fact]
    public void Only_a_correction_is_an_edit()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("2 3 5.00 180 -10", "2 3 5.20 180 -10");

        var msg = SurveyCommitMessage.Build(Diff(Project(), after, new SurveyDiffOptions(ComputeMovedStations: false)))!;

        Assert.Equal("Edit survey entrance\n\n- entrance: 1 shot corrected", CommitMessageRenderer.Render(msg, null, En));
        Assert.Equal("Modifică topografia entrance\n\n- entrance: 1 viză corectată", CommitMessageRenderer.Render(msg, null, Ro));
    }

    [Fact]
    public void Fixed_points_alone_have_their_own_subject()
    {
        var after = Project();
        after["entrance.th"] = Entrance.Replace("cs UTM34N", "cs UTM35N");

        var msg = SurveyCommitMessage.Build(Diff(Project(), after))!;

        Assert.Equal("Update 1 fixed point\n\n- Fixed point 1@entrance.cave changed (UTM35N)", CommitMessageRenderer.Render(msg, null, En));
    }

    [Fact]
    public void Nothing_in_the_survey_data_gives_no_message()
    {
        var after = Project();
        after["plan.th2"] = "encoding utf-8\n";

        Assert.Null(SurveyCommitMessage.Build(Diff(Project(), after)));
    }

    [Fact]
    public void A_long_body_ends_with_and_more()
    {
        var after = Project();
        var many = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"  survey s{i}\n    centreline\n      data normal from to length compass clino\n      0 1 1 0 0\n    endcentreline\n  endsurvey"));
        after["cave.th"] = Insert(Cave, "equate", many);

        var msg = SurveyCommitMessage.Build(Diff(Project(), after))!;

        Assert.Equal(SurveyCommitMessage.MaxBodyLines, msg.Body.Length);
        Assert.Equal(CommitMessageKeys.LineMore, msg.Body[^1].Key);
        Assert.Equal("9", msg.Body[^1]["count"]);
        Assert.Equal("20", msg.Subject["count"]);
    }

    [Fact]
    public void The_app_can_override_a_template()
    {
        var msg = SurveyCommitMessage.Build(Diff(Project(), WithSidePassage(2)))!;

        var text = CommitMessageRenderer.Render(msg, key => key == CommitMessageKeys.AddSurvey ? "New: {survey}" : null, En);

        Assert.Equal("New: Lower passage", text);
    }

    [Fact]
    public void Every_key_has_valid_english_and_romanian_templates()
    {
        foreach (var key in CommitMessageKeys.Arguments.Keys)
        {
            Assert.True(CommitMessageTemplates.English.ContainsKey(key), key);
            Assert.True(CommitMessageTemplates.Romanian.ContainsKey(key), key);
            Assert.Empty(CommitMessageTemplates.Validate(key, CommitMessageTemplates.English[key]));
            Assert.Empty(CommitMessageTemplates.Validate(key, CommitMessageTemplates.Romanian[key]));
            // English plurals have two forms, Romanian three.
            Assert.DoesNotContain(Placeholders(CommitMessageTemplates.English[key]), p => p.Count(c => c == '|') == 3);
            Assert.DoesNotContain(Placeholders(CommitMessageTemplates.Romanian[key]), p => p.Count(c => c == '|') == 2);
        }
        Assert.Equal(CommitMessageKeys.Arguments.Count, CommitMessageTemplates.English.Count);
        Assert.Equal(CommitMessageKeys.Arguments.Count, CommitMessageTemplates.Romanian.Count);
    }

    private static IEnumerable<string> Placeholders(string template) =>
        template.Split('{').Skip(1).Select(p => p.Split('}')[0]);

    [Theory]
    [InlineData("Add {nope}", "unknown argument 'nope'")]
    [InlineData("Add {survey|a|b|c|d|e}", "two or three forms")]
    [InlineData("Add [{survey}", "'[' without ']'")]
    [InlineData("Add {survey", "'{' without '}'")]
    public void Validate_finds_broken_templates(string template, string problem) =>
        Assert.Contains(CommitMessageTemplates.Validate(CommitMessageKeys.AddSurvey, template), p => p.Contains(problem));

    [Theory]
    [InlineData(new[] { "2026.02.14" }, "2026-02-14")]
    [InlineData(new[] { "2026.2.4@10:30" }, "2026-02-04")]
    [InlineData(new[] { "2026.02.14 - 2026.02.16" }, "2026-02-14/2026-02-16")]
    [InlineData(new[] { "2026.03", "2026.01.20" }, "2026-01-20/2026-03")]
    [InlineData(new[] { "-" }, null)]
    public void Therion_dates_become_iso(string[] dates, string? iso) => Assert.Equal(iso, IsoDates.Range(dates));
}
