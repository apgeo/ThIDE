// A "what changed" report as Markdown (to paste into a club's notes or a forum post) or CSV (for a
// spreadsheet). The words come from the caller, by label name (see ChangeReportExport.Labels), so the
// app writes them in its language; numbers are written for the culture given to Markdown and
// invariant (dot decimals) in CSV, which spreadsheets read the same everywhere.

using System.Globalization;
using System.Text;

namespace Therion.Workspace.History;

public static class ChangeReportExport
{
    /// <summary>The label names the caller is asked for, with their English text (the fallback).</summary>
    public static IReadOnlyDictionary<string, string> Labels { get; } = new Dictionary<string, string>
    {
        ["Title"] = "What changed",
        ["Range"] = "Range",
        ["WorkingTree"] = "working files",
        ["Totals"] = "Totals",
        ["Surveys"] = "Surveys",
        ["Team"] = "Team",
        ["Commits"] = "Commits",
        ["Files"] = "Files",
        ["FixedPoints"] = "Fixed points",
        ["Survey"] = "Survey",
        ["SurveyTitle"] = "Title",
        ["Change"] = "Change",
        ["ShotsAdded"] = "Shots added",
        ["ShotsRemoved"] = "Shots removed",
        ["ShotsChanged"] = "Shots corrected",
        ["LengthAdded"] = "Length added (m)",
        ["LengthRemoved"] = "Length removed (m)",
        ["LengthChange"] = "Net length (m)",
        ["Splays"] = "Splays added",
        ["StationsAdded"] = "Stations added",
        ["StationsMoved"] = "Stations moved",
        ["Dates"] = "Dates",
        ["Name"] = "Name",
        ["Commit"] = "Commit",
        ["Author"] = "Author",
        ["Date"] = "Date",
        ["Subject"] = "Message",
        ["SurveysTouched"] = "Surveys",
        ["FilesChanged"] = "Files",
        ["Path"] = "Path",
        ["OldPath"] = "Was",
        ["Station"] = "Station",
        ["Cs"] = "Coordinate system",
        ["Added"] = "added",
        ["Removed"] = "removed",
        ["Changed"] = "changed",
        ["Modified"] = "modified",
        ["Renamed"] = "renamed",
        ["SurveysAdded"] = "Surveys added",
        ["SurveysChanged"] = "Surveys changed",
        ["SurveysRemoved"] = "Surveys removed",
    };

    /// <summary>The report as Markdown: a title, the totals, then a table per part that has rows.</summary>
    /// <param name="label">The text for a label name; null or missing falls back to English.</param>
    public static string ToMarkdown(ChangeReport report, Func<string, string?>? label, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(report);
        string L(string name) => Label(label, name);
        string M(double metres) => metres.ToString("0.0", culture);
        string N(int n) => n.ToString(culture);
        var md = new StringBuilder();
        md.Append("# ").Append(L("Title")).Append("\n\n");
        md.Append(L("Range")).Append(": `").Append(Short(report.From) ?? "—").Append("` → `")
          .Append(Short(report.To) ?? L("WorkingTree")).Append("`\n\n");

        var t = report.Totals;
        md.Append("## ").Append(L("Totals")).Append("\n\n");
        Table(md, [L("Change"), ""],
        [
            [L("SurveysAdded"), N(t.SurveysAdded)],
            [L("SurveysChanged"), N(t.SurveysChanged)],
            [L("SurveysRemoved"), N(t.SurveysRemoved)],
            [L("ShotsAdded"), N(t.ShotsAdded)],
            [L("ShotsRemoved"), N(t.ShotsRemoved)],
            [L("ShotsChanged"), N(t.ShotsChanged)],
            [L("LengthAdded"), M(t.LengthAdded)],
            [L("LengthRemoved"), M(t.LengthRemoved)],
            [L("LengthChange"), M(t.LengthChange)],
            [L("StationsAdded"), N(t.StationsAdded)],
            [L("StationsMoved"), N(t.StationsMoved)],
            [L("FixedPoints"), N(t.FixesChanged)],
            [L("Files"), N(t.FilesChanged)],
        ]);

        if (report.Surveys.Length > 0)
        {
            md.Append("## ").Append(L("Surveys")).Append("\n\n");
            Table(md, SurveyHeader(L), report.Surveys.Select(s => SurveyRow(s, L, M, N)));
        }
        if (report.Team.Length > 0)
        {
            md.Append("## ").Append(L("Team")).Append("\n\n");
            Table(md, [L("Name"), L("ShotsAdded"), L("LengthAdded"), L("Surveys")],
                report.Team.Select(r => new[] { r.Name, N(r.ShotsAdded), M(r.LengthAdded), string.Join(", ", r.Surveys) }));
        }
        if (report.Commits.Length > 0)
        {
            md.Append("## ").Append(L("Commits")).Append("\n\n");
            Table(md, CommitHeader(L), report.Commits.Select(c => CommitRow(c, M, N, culture)));
        }
        if (report.Fixes.Length > 0)
        {
            md.Append("## ").Append(L("FixedPoints")).Append("\n\n");
            Table(md, [L("Station"), L("Change"), L("Cs")],
                report.Fixes.Select(f => new[] { f.Station, L(f.Kind.ToString()), f.Cs ?? "" }));
        }
        if (report.Files.Length > 0)
        {
            md.Append("## ").Append(L("Files")).Append("\n\n");
            Table(md, [L("Path"), L("Change"), L("OldPath")],
                report.Files.Select(f => new[] { f.Path, L(f.Kind.ToString()), f.OldPath ?? "" }));
        }
        return md.ToString();
    }

    /// <summary>
    /// The report as CSV: the surveys table, then the team and the commits, each part under a line with
    /// its name and separated by an empty line. Numbers invariant; fields quoted when they need it.
    /// </summary>
    public static string ToCsv(ChangeReport report, Func<string, string?>? label)
    {
        ArgumentNullException.ThrowIfNull(report);
        var inv = CultureInfo.InvariantCulture;
        string L(string name) => Label(label, name);
        string M(double metres) => metres.ToString("0.0##", inv);
        string N(int n) => n.ToString(inv);
        var csv = new StringBuilder();
        void Line(IEnumerable<string> fields) => csv.Append(string.Join(",", fields.Select(Csv))).Append("\r\n");

        Line([L("Surveys")]);
        Line(SurveyHeader(L));
        foreach (var s in report.Surveys) Line(SurveyRow(s, L, M, N));
        csv.Append("\r\n");
        Line([L("Team")]);
        Line([L("Name"), L("ShotsAdded"), L("LengthAdded"), L("Surveys")]);
        foreach (var r in report.Team) Line([r.Name, N(r.ShotsAdded), M(r.LengthAdded), string.Join("; ", r.Surveys)]);
        if (report.Commits.Length > 0)
        {
            csv.Append("\r\n");
            Line([L("Commits")]);
            Line(CommitHeader(L));
            foreach (var c in report.Commits) Line(CommitRow(c, M, N, inv));
        }
        return csv.ToString();
    }

    private static string Label(Func<string, string?>? label, string name) =>
        label?.Invoke(name) is { Length: > 0 } text ? text : Labels.GetValueOrDefault(name, name);

    private static string? Short(string? rev) => rev is { Length: 40 } ? rev[..10] : rev;

    private static string[] SurveyHeader(Func<string, string> L) =>
    [
        L("Survey"), L("SurveyTitle"), L("Change"), L("ShotsAdded"), L("ShotsRemoved"), L("ShotsChanged"),
        L("LengthAdded"), L("LengthRemoved"), L("LengthChange"), L("Splays"), L("StationsAdded"), L("StationsMoved"),
        L("Team"), L("Dates"),
    ];

    private static string[] SurveyRow(SurveyReportRow s, Func<string, string> L, Func<double, string> M, Func<int, string> N) =>
    [
        s.Survey, s.Title ?? "", L(s.Kind.ToString()), N(s.ShotsAdded), N(s.ShotsRemoved), N(s.ShotsChanged),
        M(s.LengthAdded), M(s.LengthRemoved), M(s.LengthChange), N(s.SplaysAdded), N(s.StationsAdded), N(s.StationsMoved),
        string.Join(", ", s.Team), IsoDates.Range(s.Dates) ?? "",
    ];

    private static string[] CommitHeader(Func<string, string> L) =>
        [L("Commit"), L("Author"), L("Date"), L("Subject"), L("ShotsAdded"), L("LengthAdded"), L("LengthChange"), L("SurveysTouched"), L("FilesChanged")];

    private static string[] CommitRow(CommitReportRow c, Func<double, string> M, Func<int, string> N, CultureInfo culture) =>
    [
        c.Commit.Id.Length > 7 ? c.Commit.Id[..7] : c.Commit.Id, c.Commit.Author,
        c.Commit.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", c.Commit.Subject,
        N(c.ShotsAdded), M(c.LengthAdded), M(c.LengthChange), N(c.SurveysTouched), N(c.FilesChanged),
    ];

    private static void Table(StringBuilder md, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        md.Append("| ").Append(string.Join(" | ", header.Select(Cell))).Append(" |\n");
        md.Append('|').Append(string.Concat(header.Select(_ => "---|"))).Append('\n');
        foreach (var row in rows) md.Append("| ").Append(string.Join(" | ", row.Select(Cell))).Append(" |\n");
        md.Append('\n');
    }

    private static string Cell(string text) => text.Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r", "").Replace("\n", " ");

    private static string Csv(string field) =>
        field.IndexOfAny([',', '"', '\n', '\r']) >= 0 || field.StartsWith(' ') || field.EndsWith(' ')
            ? "\"" + field.Replace("\"", "\"\"") + "\""
            : field;
}
