// "What changed" over a commit range (or since the last sync): length and shots per survey and per team
// member (the team written in the centreline headers of the added shots), stations added and moved,
// files touched, and optionally one row per commit. Built from the change set of the whole range, so
// the totals are net (a shot added and removed again inside the range is not counted); the per-commit
// rows come from each commit's own change set. Serializable as JSON for the app to render.

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Therion.Workspace.History;

/// <summary>A commit as the report lists it; the caller reads it from git.</summary>
public sealed record ReportCommit(string Id, string Author, DateTimeOffset? Date, string Subject);

public sealed record SurveyReportRow(
    string Survey,
    string? Title,
    ChangeKind Kind,
    int ShotsAdded,
    int ShotsRemoved,
    int ShotsChanged,
    double LengthAdded,
    double LengthRemoved,
    double LengthChange,
    int SplaysAdded,
    int StationsAdded,
    int StationsMoved,
    ImmutableArray<string> Team,
    ImmutableArray<string> Dates);

/// <summary>A team member's share of the added survey: shots and length, and the surveys they are in.</summary>
public sealed record TeamReportRow(string Name, int ShotsAdded, double LengthAdded, ImmutableArray<string> Surveys);

public sealed record CommitReportRow(ReportCommit Commit, int ShotsAdded, double LengthAdded, double LengthChange, int SurveysTouched, int FilesChanged);

/// <param name="From">The older end of the range (a commit id or name), as the caller gives it.</param>
/// <param name="To">The newer end; null for the working tree.</param>
public sealed record ChangeReport(
    string? From,
    string? To,
    ChangeTotals Totals,
    ImmutableArray<SurveyReportRow> Surveys,
    ImmutableArray<TeamReportRow> Team,
    ImmutableArray<CommitReportRow> Commits,
    ImmutableArray<FileChange> Files,
    ImmutableArray<FixChange> Fixes,
    ImmutableArray<ChangeProblem> Problems)
{
    /// <summary>The legs the range added and removed, to highlight in a 3D model or a plan.</summary>
    public ImmutableArray<HighlightLeg> Legs { get; init; } = [];
}

public static class ChangeReportBuilder
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// The report for <paramref name="range"/> (the change set between <paramref name="from"/> and
    /// <paramref name="to"/>), with a row per commit when <paramref name="commits"/> gives each commit's
    /// own change set (oldest first).
    /// </summary>
    public static ChangeReport Build(SurveyChangeSet range, string? from, string? to,
        IReadOnlyList<(ReportCommit Commit, SurveyChangeSet Changes)>? commits = null)
    {
        ArgumentNullException.ThrowIfNull(range);
        var surveys = range.Surveys
            .Select(s => new SurveyReportRow(s.Survey, s.Title, s.Kind, s.ShotsAdded, s.ShotsRemoved, s.ShotsChanged,
                s.LengthAdded, s.LengthRemoved, s.LengthChange, s.SplaysAdded, s.StationsAdded.Length, s.StationsMoved.Length,
                s.Team, s.Dates))
            .OrderByDescending(r => r.LengthAdded).ThenBy(r => r.Survey, StringComparer.Ordinal)
            .ToImmutableArray();

        var team = range.Surveys
            .SelectMany(s => s.AddedBy.Select(t => (Share: t, s.Survey)))
            .GroupBy(x => x.Share.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TeamReportRow(
                g.First().Share.Name,
                g.Sum(x => x.Share.Shots),
                g.Sum(x => x.Share.Length),
                [.. g.Select(x => x.Survey).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal)]))
            .OrderByDescending(r => r.LengthAdded).ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToImmutableArray();

        var rows = (commits ?? [])
            .Select(c => new CommitReportRow(c.Commit, c.Changes.Totals.ShotsAdded, c.Changes.Totals.LengthAdded,
                c.Changes.Totals.LengthChange, c.Changes.Surveys.Length, c.Changes.Files.Length))
            .ToImmutableArray();

        return new ChangeReport(from, to, range.Totals, surveys, team, rows, range.Files, range.Fixes, range.Problems)
        {
            Legs = PassageHighlight.FromChanges(range),
        };
    }

    public static string ToJson(ChangeReport report) => JsonSerializer.Serialize(report, Json);

    public static ChangeReport? FromJson(string json) => JsonSerializer.Deserialize<ChangeReport>(json, Json);
}
