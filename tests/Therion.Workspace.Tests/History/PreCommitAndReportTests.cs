using Therion.Core;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class PreCommitCheckTests
{
    private static string Full(string rel) => Path.Combine(Root, rel);

    private static WorkspaceSemanticModel Model(Dictionary<string, string> texts)
    {
        var parsed = texts.ToDictionary(kv => Full(kv.Key), kv => TherionWorkspace.ParseText(Full(kv.Key), kv.Value));
        return WorkspaceSemanticModel.Build(parsed, Array.Empty<XviFile>(), _ => false, Therion.Workspace.Editing.FilePaths.Comparer);
    }

    [Fact]
    public void Only_findings_in_the_committed_files_are_listed()
    {
        var p = Project();
        p["lower.th"] = Lower.Replace("  endcentreline\n", "");        // 'endsurvey' closes an open centreline: an error
        p["entrance.th"] = Entrance.Replace("  endcentreline\n", "");  // and one in entrance.th

        var r = PreCommitCheck.Run(Model(p), [Full("lower.th")], fileExists: _ => true);

        Assert.True(r.HasErrors);
        Assert.All(r.Errors, d => Assert.Equal(Full("lower.th"), d.Span.FilePath));
        Assert.True(r.ErrorsElsewhere >= 1);
        Assert.False(r.AnalysisFailed);
    }

    [Fact]
    public void A_clean_project_is_clean()
    {
        var r = PreCommitCheck.Run(Model(Project()), [Full("lower.th"), Full("entrance.th")], fileExists: _ => true);

        Assert.False(r.HasErrors);
    }

    [Fact]
    public void Filter_sorts_dedupes_and_counts()
    {
        Diagnostic D(string file, int line, DiagnosticSeverity sev, string code = "X1") =>
            Diagnostic.Create(code, sev, "m", new SourceSpan(file, new SourceLocation(line, 1), new SourceLocation(line, 2), 0, 1));
        var a = Full("a.th");
        var diags = new[]
        {
            D(a, 9, DiagnosticSeverity.Error), D(a, 2, DiagnosticSeverity.Error), D(a, 2, DiagnosticSeverity.Error),
            D(a, 3, DiagnosticSeverity.Warning), D(a, 4, DiagnosticSeverity.Info),
            D(Full("b.th"), 1, DiagnosticSeverity.Error), D(Full("b.th"), 1, DiagnosticSeverity.Warning),
            Diagnostic.Create("P1", DiagnosticSeverity.Warning, "project", SourceSpan.None),
        };

        var r = PreCommitCheck.Filter(diags, [a]);

        Assert.Equal([2, 9], r.Errors.Select(d => d.Span.Start.Line));
        Assert.Single(r.Warnings);
        Assert.Equal((1, 2), (r.ErrorsElsewhere, r.WarningsElsewhere));
    }
}

public sealed class ChangeReportTests
{
    [Fact]
    public void A_range_aggregates_per_survey_and_team_and_round_trips_as_json()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "flags duplicate", "    2 4 6.0 20 5");
        after["entrance.th"] = Insert(Entrance, "endcentreline", "    3 5 2.0 0 0");
        var range = Diff(Project(), after);
        var commit = new ReportCommit("abc123", "Test", new DateTimeOffset(2026, 2, 16, 10, 0, 0, TimeSpan.Zero), "Extend surveys");

        var report = ChangeReportBuilder.Build(range, "abc000", "abc123", [(commit, range)]);

        Assert.Equal(["lower.cave", "entrance.cave"], report.Surveys.Select(s => s.Survey));
        Assert.Equal(8.0, report.Totals.LengthAdded, 6);
        Assert.Equal(["Dan Vasile", "Ana Pop", "Ion Ionescu"], report.Team.Select(t => t.Name));
        Assert.Equal(6.0, report.Team[0].LengthAdded, 6);
        Assert.Equal(["entrance.cave"], report.Team[1].Surveys);
        var row = Assert.Single(report.Commits);
        Assert.Equal((2, 8.0), (row.ShotsAdded, row.LengthAdded));

        var json = ChangeReportBuilder.ToJson(report);
        Assert.Contains("\"kind\": \"Changed\"", json);
        var back = ChangeReportBuilder.FromJson(json)!;
        Assert.Equal(report.Totals, back.Totals);
        Assert.Equal(report.Team.Select(t => (t.Name, t.ShotsAdded, t.LengthAdded)), back.Team.Select(t => (t.Name, t.ShotsAdded, t.LengthAdded)));
        Assert.Equal(report.Surveys[0].Team, back.Surveys[0].Team);
        Assert.Equal(commit, back.Commits[0].Commit);
    }

    [Fact]
    public void An_empty_range_is_an_empty_report()
    {
        var report = ChangeReportBuilder.Build(Diff(Project(), Project()), "a", null);

        Assert.Empty(report.Surveys);
        Assert.Empty(report.Team);
        Assert.Empty(report.Commits);
        Assert.Equal(0, report.Totals.ShotsAdded);
    }
}
