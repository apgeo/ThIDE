// The push guard's split of a scan (what it names, what goes to the details), the report's Markdown
// and CSV, and the project's git rule in project.json. Invented fixtures only.

using System.Globalization;
using System.Text;
using Therion.Workspace.History;
using Therion.Workspace.Incoming;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class PushGuardSplitTests
{
    [Fact]
    public void The_guard_names_the_fix_and_the_entrance_it_locates()
    {
        var scan = SensitiveDataScan.Scan(Read(Project()));

        Assert.True(scan.RevealsLocation);
        Assert.Equal([SensitiveKind.FixedPoint, SensitiveKind.Entrance], scan.Located.Select(i => i.Kind));
        Assert.Empty(scan.Unlocated);
    }

    [Fact]
    public void An_entrance_without_coordinates_only_goes_to_the_details()
    {
        var p = Project();
        p["entrance.th"] = Entrance.Replace("cs UTM34N\n", "cs local\n");

        var scan = SensitiveDataScan.Scan(Read(p));

        Assert.False(scan.RevealsLocation);
        Assert.Empty(scan.Located);
        Assert.Equal("1@entrance.cave", Assert.Single(scan.Unlocated).Station);
    }

    [Fact]
    public void What_the_remote_already_has_is_not_named_again()
    {
        var before = Read(Project());
        var p = Project();
        p["lower.th"] = Lower.Replace("survey lower", "survey lower -entrance 2");

        var scan = SensitiveDataScan.ScanNew(before, Read(p));

        var item = Assert.Single(scan.Located);
        Assert.Equal(("2@lower.cave", SensitiveKind.Entrance), (item.Station, item.Kind));
    }
}

public sealed class ChangeReportExportTests
{
    private static ChangeReport Report()
    {
        var after = Project();
        after["lower.th"] = Insert(Lower, "endcentreline", "    2 3 2.5 20 -5");
        after["side.th"] = Lf("""
            survey side -title "Side, wet | passage"
              centreline
                date 2026.03.01
                team "Ana Pop"
                data normal from to length compass clino
                0 1 7.25 0 0
              endcentreline
            endsurvey
            """);
        var range = Diff(Project(), after);
        var commit = new ReportCommit("0123456789abcdef0123456789abcdef01234567", "Ana Pop", new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero), "Add side, extend lower");
        return ChangeReportBuilder.Build(range, "1111111111111111111111111111111111111111", "0123456789abcdef0123456789abcdef01234567", [(commit, range)]);
    }

    [Fact]
    public void Markdown_has_the_totals_and_a_table_per_part_in_the_words_given()
    {
        var words = new Dictionary<string, string> { ["Title"] = "Ce s-a schimbat", ["Surveys"] = "Topografii" };

        var md = ChangeReportExport.ToMarkdown(Report(), words.GetValueOrDefault, CultureInfo.GetCultureInfo("ro"));

        Assert.StartsWith("# Ce s-a schimbat\n", md);
        Assert.Contains("`1111111111` → `0123456789`", md);
        Assert.Contains("## Topografii", md);
        Assert.Contains("## Team", md);   // no word given: English
        Assert.Contains("| Ana Pop |", md);
        Assert.Contains("Side, wet \\| passage", md);   // a pipe in a cell is escaped
        Assert.Contains("| 9,8 |", md);   // 7.25 + 2.5 m, Romanian decimals
    }

    [Fact]
    public void Csv_is_invariant_and_quotes_what_needs_it()
    {
        var csv = ChangeReportExport.ToCsv(Report(), null);
        var lines = csv.Split("\r\n");

        Assert.Equal("Surveys", lines[0]);
        Assert.StartsWith("Survey,Title,Change,Shots added", lines[1]);
        var side = Assert.Single(lines, l => l.StartsWith("side,", StringComparison.Ordinal));
        Assert.Contains("\"Side, wet | passage\"", side);
        Assert.Contains(",7.25,", side);
        Assert.Contains(lines, l => l == "Team");
        Assert.Contains(lines, l => l.StartsWith("0123456,Ana Pop,2026-03-02,", StringComparison.Ordinal));
    }

    [Fact]
    public void Every_label_has_an_english_text()
    {
        Assert.All(ChangeReportExport.Labels, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value)));
    }
}

public sealed class ProjectSettingsJsonTests
{
    private static string Set(string? existing, bool on) =>
        Encoding.UTF8.GetString(ProjectSettingsJson.SetBool(existing is null ? null : Encoding.UTF8.GetBytes(existing), "git", "neverPushCoordinatesPublicly", on));

    [Fact]
    public void A_new_file_gets_the_rule_and_reads_back()
    {
        var text = Set(null, true);

        var read = System.Text.Json.JsonSerializer.Deserialize<ProjectSettingsFile>(text, ProjectLocalConfig.JsonOptions)!;
        Assert.True(read.Git.NeverPushCoordinatesPublicly);
        Assert.False(read.Incoming.Enabled);
    }

    [Fact]
    public void An_existing_value_is_swapped_in_place_keeping_comments()
    {
        const string text = "{\n  // shared with the club\n  \"incoming\": { \"enabled\": true },\n  \"Git\": { \"NeverPushCoordinatesPublicly\": false }\n}\n";

        Assert.Equal(text.Replace("false", "true"), Set(text, true));
    }

    [Fact]
    public void A_file_without_the_section_keeps_its_other_settings()
    {
        var text = Set("{ \"version\": 1, \"incoming\": { \"folder\": \"in\", \"enabled\": true } }", true);

        var read = System.Text.Json.JsonSerializer.Deserialize<ProjectSettingsFile>(text, ProjectLocalConfig.JsonOptions)!;
        Assert.True(read.Git.NeverPushCoordinatesPublicly);
        Assert.Equal(("in", true), (read.Incoming.Folder, read.Incoming.Enabled));
    }

    [Fact]
    public void Not_an_object_is_refused()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => Set("[1, 2]", true));
    }
}
