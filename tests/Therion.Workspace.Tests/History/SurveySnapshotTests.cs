using System.Text;
using Therion.Semantics;
using Therion.Workspace.History;
using static Therion.Workspace.Tests.History.HistoryFixtures;

namespace Therion.Workspace.Tests.History;

public sealed class SurveySnapshotTests
{
    [Fact]
    public void Names_follow_input_and_equates_resolve_across_files()
    {
        var s = Read(Project());

        Assert.Equal(["thconfig", "cave.th", "entrance.th", "lower.th"], s.Files);
        Assert.Contains(s.Surveys, v => v.Name == "cave" && v.Title == "Test Cave");
        Assert.Contains(s.Surveys, v => v.Name == "entrance.cave");
        Assert.Contains(s.Surveys, v => v.Name == "lower.cave");
        Assert.Contains(s.Shots, x => x.From == "1@entrance.cave" && x.To == "2@entrance.cave" && x.Survey == "entrance.cave");
        var eq = Assert.Single(s.Equates);
        Assert.Equal(["3@entrance.cave", "0@lower.cave"], eq.Stations);
        Assert.Empty(s.Problems);
    }

    [Fact]
    public void Shots_carry_flags_splays_and_lengths()
    {
        var s = Read(Project());

        Assert.Equal(2, s.Shots.Count(x => x.Survey == "entrance.cave" && x.IsSplay));
        var dup = Assert.Single(s.Shots, x => (x.Flags & ShotFlags.Duplicate) != 0);
        Assert.False(dup.CountsForLength);
        Assert.Equal(10.0 + 5.0, s.Shots.Where(x => x.Survey == "entrance.cave" && x.CountsForLength).Sum(x => x.Length), 6);
        Assert.Equal(4.0 + 3.0, s.Shots.Where(x => x.Survey == "lower.cave" && x.CountsForLength).Sum(x => x.Length), 6);
    }

    [Fact]
    public void Headers_fixes_entrances_and_inputs_are_read()
    {
        var s = Read(Project());

        var c = Assert.Single(s.Centrelines, x => x.Survey == "entrance.cave");
        Assert.Equal(["2026.02.14"], c.Dates);
        Assert.Equal(["Ana Pop", "Ion Ionescu"], c.Team);
        var fix = Assert.Single(s.Fixes);
        Assert.Equal("1@entrance.cave", fix.Station);
        Assert.Equal("UTM34N", fix.Cs);
        Assert.Equal(["500000", "5000000", "1200"], fix.Values);
        var entrance = Assert.Single(s.Entrances);
        Assert.Equal(("1@entrance.cave", EntranceSource.StationFlag), (entrance.Station, entrance.Source));
        Assert.Contains(new SnapshotInclude("thconfig", "cave.th"), s.Includes);
        Assert.Contains(new SnapshotInclude("cave.th", "lower.th"), s.Includes);
    }

    [Theory]
    [InlineData("\"Ana Pop\" instruments", "Ana Pop")]
    [InlineData("Ana/Pop", "Ana Pop")]
    [InlineData("\"  Ana   Pop \"", "Ana Pop")]
    public void A_team_line_gives_the_person_without_roles(string line, string person) =>
        Assert.Equal(person, SurveySnapshotReader.Person(line));

    [Fact]
    public void A_latin1_file_is_read_in_the_encoding_it_declares()
    {
        var latin1 = Encoding.Latin1;
        var files = Project().ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value));
        files["lower.th"] = latin1.GetBytes("encoding iso8859-1\n" + Lower.Replace("survey lower", "survey lower -title \"Galerie d'Été\"")
            .Replace("Dan Vasile", "Hélène Dupré"));

        var s = SurveySnapshotReader.Read(Bytes(files), "thconfig");

        Assert.Contains(s.Surveys, v => v.Name == "lower.cave" && v.Title == "Galerie d'Été");
        Assert.Contains("Hélène Dupré", Assert.Single(s.Centrelines, c => c.Survey == "lower.cave").Team);
        Assert.Empty(s.Problems);
    }

    [Fact]
    public void A_cp1250_file_keeps_its_romanian_letters()
    {
        var files = Project().ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value));
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        files["lower.th"] = Encoding.GetEncoding(1250).GetBytes("encoding cp1250\n" + Lower.Replace("survey lower", "survey lower -title \"Peştera Mică\""));

        var s = SurveySnapshotReader.Read(Bytes(files), "thconfig");

        Assert.Contains(s.Surveys, v => v.Title == "Peştera Mică");
    }

    [Fact]
    public void Bytes_that_do_not_decode_are_reported_not_thrown()
    {
        var files = Project().ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value));
        files["lower.th"] = [.. Encoding.ASCII.GetBytes("# caf"), 0xE9, (byte)'\n', .. Encoding.UTF8.GetBytes(Lower)];

        var s = SurveySnapshotReader.Read(Bytes(files), "thconfig");

        Assert.Contains(s.Problems, p => p.Kind == SnapshotProblemKind.NotDecodable && p.File == "lower.th");
        Assert.Contains(s.Shots, x => x.Survey == "lower.cave");
    }

    [Fact]
    public void A_file_with_syntax_errors_is_reported_and_the_rest_still_read()
    {
        var p = Project();
        p["lower.th"] = Lower.Replace("  endcentreline\n", "");   // 'endsurvey' where 'endcentreline' belongs

        var s = Read(p);

        var problem = Assert.Single(s.Problems, x => x.Kind == SnapshotProblemKind.ParseError);
        Assert.Equal("lower.th", problem.File);
        Assert.True(problem.Count >= 1);
        Assert.Contains(s.Shots, x => x.Survey == "entrance.cave");
    }

    [Fact]
    public void Garbage_bytes_do_not_throw()
    {
        var rnd = new Random(7);
        var junk = new byte[4096];
        rnd.NextBytes(junk);
        var files = Project().ToDictionary(kv => kv.Key, kv => Encoding.UTF8.GetBytes(kv.Value));
        files["lower.th"] = junk;
        files["thconfig"] = [.. Encoding.UTF8.GetBytes("source cave.th\n"), .. junk];

        var s = SurveySnapshotReader.Read(Bytes(files), "thconfig");

        Assert.Contains(s.Shots, x => x.Survey == "entrance.cave");
    }

    [Fact]
    public void An_input_of_a_missing_file_is_reported()
    {
        var p = Project();
        p.Remove("lower.th");

        var s = Read(p);

        var missing = Assert.Single(s.Problems);
        Assert.Equal((SnapshotProblemKind.MissingFile, "lower.th", "cave.th"), (missing.Kind, missing.File, missing.Message));
    }

    [Fact]
    public void A_file_nothing_inputs_is_read_as_a_detached_survey()
    {
        var p = Project();
        p["side.th"] = "survey side\n  centreline\n    data normal from to length compass clino\n    a b 2 0 0\n  endcentreline\nendsurvey\n";

        var s = Read(p);

        Assert.Contains(s.Surveys, v => v.Name == "side" && v.Detached);
        Assert.Contains(s.Shots, x => x.From == "a@side");
        Assert.DoesNotContain(s.Surveys, v => v.Name == "lower" );   // reached files are not read again
    }

    [Fact]
    public void Detached_files_that_input_each_other_are_still_read()
    {
        var p = Project();
        p["a.th"] = "survey a\n  input b.th\n  centreline\n    data normal from to length compass clino\n    0 1 2 0 0\n  endcentreline\nendsurvey\n";
        p["b.th"] = "input a.th\nsurvey b\n  centreline\n    data normal from to length compass clino\n    0 1 3 0 0\n  endcentreline\nendsurvey\n";

        var s = Read(p);

        Assert.Single(s.Shots, x => x.From == "0@a");
        Assert.Single(s.Shots, x => x.Survey.StartsWith("b", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_an_entry_every_top_file_is_read()
    {
        var s = Read(Project(), entry: null);

        // cave.th inputs the other two, so only it is a top file; names are as the project gives them.
        Assert.Contains(s.Shots, x => x.Survey == "lower.cave");
        Assert.DoesNotContain(s.Surveys, v => v.Detached);
        Assert.Equal(1, s.Equates.Length);
    }

    [Fact]
    public void An_empty_version_reads_as_nothing()
    {
        var s = SurveySnapshotReader.Read(ProjectFiles.Empty(Root), "thconfig");

        Assert.Empty(s.Shots);
        Assert.Empty(s.Surveys);
        Assert.Empty(s.Problems);
    }

    [Fact]
    public void Files_on_disk_are_read_like_files_in_memory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "thide-history-disk-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var (name, text) in Project())
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, name), text);
            }
            Directory.CreateDirectory(Path.Combine(dir, ".git"));
            File.WriteAllText(Path.Combine(dir, ".git", "ignored.th"), "survey hidden\nendsurvey\n");
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a survey file");

            var disk = ProjectFiles.FromDisk(dir);
            var s = SurveySnapshotReader.Read(disk, "thconfig");

            Assert.Equal(["cave.th", "entrance.th", "lower.th", "thconfig"], disk.Paths);
            Assert.Equal(Read(Project()).Shots.Length, s.Shots.Length);
        }
        finally { try { Directory.Delete(dir, true); } catch { /* temp */ } }
    }
}
