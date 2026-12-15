// Invented survey projects for the history tests: a two-survey cave held in memory, edited per test.

using System.Text;
using Therion.Workspace.History;

namespace Therion.Workspace.Tests.History;

internal static class HistoryFixtures
{
    /// <summary>A root that need not exist: the files are in memory.</summary>
    public static string Root { get; } = Path.Combine(Path.GetTempPath(), "thide-history-fixture");

    public const string Config = "source cave.th\n";

    public static readonly string Cave = Lf("""
        survey cave -title "Test Cave"
          input entrance.th
          input lower.th
          equate 3@entrance 0@lower
        endsurvey
        """);

    public static readonly string Entrance = Lf("""
        survey entrance
          centreline
            date 2026.02.14
            team "Ana Pop" instruments
            team "Ion Ionescu"
            cs UTM34N
            fix 1 500000 5000000 1200
            station 1 "Entrance" entrance
            data normal from to length compass clino
            1 2 10.00 90 0
            2 3 5.00 180 -10
            2 - 1.5 0 0
            2 - 1.2 90 0
          endcentreline
        endsurvey
        """);

    public static readonly string Lower = Lf("""
        survey lower
          centreline
            date 2026.02.15
            team "Dan Vasile"
            data normal from to length compass clino
            0 1 4.0 0 -45
            1 2 3.0 10 0
            flags duplicate
            1 2 3.0 10 0
            flags not duplicate
          endcentreline
        endsurvey
        """);

    /// <summary>The text with LF line ends: a checkout may give this file CRLF, and the tests edit the texts by line.</summary>
    public static string Lf(string text) => text.Replace("\r\n", "\n");

    public static Dictionary<string, string> Project() => new()
    {
        ["thconfig"] = Config,
        ["cave.th"] = Cave,
        ["entrance.th"] = Entrance,
        ["lower.th"] = Lower,
    };

    public static ProjectFiles Files(Dictionary<string, string> texts) =>
        ProjectFiles.FromMemory(Root, texts.ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value.Replace("\r\n", "\n"))));

    public static ProjectFiles Bytes(Dictionary<string, byte[]> files) => ProjectFiles.FromMemory(Root, files);

    public static SurveySnapshot Read(Dictionary<string, string> texts, string? entry = "thconfig") =>
        SurveySnapshotReader.Read(Files(texts), entry);

    public static SurveyChangeSet Diff(Dictionary<string, string> before, Dictionary<string, string> after, SurveyDiffOptions? options = null) =>
        SurveyDiff.Compare(Files(before), Files(after), "thconfig", options);

    /// <summary>The text with <paramref name="line"/> added before the line that starts (after indentation) with <paramref name="before"/>.</summary>
    public static string Insert(string text, string before, string line)
    {
        var lines = text.Split('\n').ToList();
        int i = lines.FindIndex(l => l.TrimStart().StartsWith(before, StringComparison.Ordinal));
        Assert.True(i >= 0, $"no line starting with '{before}'");
        lines.Insert(i, line);
        return string.Join('\n', lines);
    }
}
