// A copy of a project made safe to compile: no output leaves it, nothing it names runs unasked, and what
// it lacks is named. Invented projects only.

using Therion.Build.Isolation;

namespace Therion.Build.Tests;

public sealed class IsolatedProjectTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "thide-isolated-" + Guid.NewGuid().ToString("N"));
    private string Copy => Path.Combine(_base, "copy");
    private string Original => Path.Combine(_base, "original");
    private string Outside => Path.Combine(_base, "outside");

    public IsolatedProjectTests()
    {
        foreach (var d in new[] { Copy, Original, Outside }) Directory.CreateDirectory(d);
    }

    public void Dispose()
    {
        try { Directory.Delete(_base, true); } catch { /* best effort */ }
    }

    private static string Slashes(string path) => path.Replace('\\', '/');

    private static void Write(string root, string rel, string text)
    {
        var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text.ReplaceLineEndings("\n"));
    }

    private IsolatedProject Project(string config, string entry = "cave/thconfig", IReadOnlyDictionary<string, MissingInputReason>? unavailable = null)
    {
        Write(Copy, entry, config);
        return Read(entry, unavailable);
    }

    private IsolatedProject Read(string entry = "cave/thconfig", IReadOnlyDictionary<string, MissingInputReason>? unavailable = null) =>
        IsolatedProject.Read(new IsolationSource
        {
            CopyRoot = Copy, Entry = entry, OriginalRoot = Original,
            Unavailable = unavailable ?? new Dictionary<string, MissingInputReason>(),
        });

    /// <summary>The outputs the applied configuration names, as full paths.</summary>
    private List<string> Outputs(string file)
    {
        var full = Path.IsPathRooted(file) ? file : Path.Combine(Copy, file.Replace('/', Path.DirectorySeparatorChar));
        var list = new List<string>();
        foreach (var line in TherionCommandLines.Read(File.ReadAllText(full, System.Text.Encoding.Latin1)))
            for (int i = 0; i + 1 < line.Arguments.Count; i++)
                if (line.Arguments[i] is "-o" or "-output")
                    list.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(full)!, TherionCommandLines.ToPath(line.Arguments[i + 1]))));
        return list;
    }

    private void AssertAllInCopy(IEnumerable<string> paths) =>
        Assert.All(paths, p => Assert.StartsWith(Copy + Path.DirectorySeparatorChar, p));

    // ---- outputs ----------------------------------------------------------------------------

    [Theory]
    [InlineData("export map -o /srv/maps/cave.pdf", "/srv/maps/cave.pdf")]
    [InlineData("export map -output /srv/maps/cave.pdf", "/srv/maps/cave.pdf")]
    [InlineData("export map -o ../../cave.pdf", "../../cave.pdf")]
    [InlineData("export map -o out/../../../cave.pdf", "out/../../../cave.pdf")]
    [InlineData("export map -o ..\\..\\cave.pdf", "..\\..\\cave.pdf")]
    [InlineData("export map -o \"../../my cave.pdf\"", "../../my cave.pdf")]
    [InlineData("export map -o [../../cave.pdf]", "../../cave.pdf")]
    [InlineData("export map -o C:\\maps\\cave.pdf", "C:\\maps\\cave.pdf")]
    [InlineData("export map -o C:cave.pdf", "C:cave.pdf")]
    [InlineData("export map -o \\\\server\\share\\cave.pdf", "\\\\server\\share\\cave.pdf")]
    [InlineData("export map -o \".. /.. /.. /cave.pdf\"", ".. /.. /.. /cave.pdf")]
    [InlineData("export map \\\n  -o \\\n  ../../cave.pdf", "../../cave.pdf")]
    [InlineData("  export  model  -fmt loch\t-o\t/maps/cave.lox", "/maps/cave.lox")]
    public void An_output_outside_the_copy_is_redirected_into_it(string export, string requested)
    {
        var p = Project("source cave.th\n" + export + "\nselect x\n");

        var redirected = Assert.Single(p.Redirected);
        Assert.Equal(requested, redirected.Requested);
        AssertAllInCopy([redirected.ActualPath]);
        Assert.Equal("cave/thconfig", redirected.From);
        Assert.Equal(2, redirected.Line);

        p.Apply(runCommands: false);
        Assert.Equal([redirected.ActualPath], Outputs("cave/thconfig"));
        Assert.True(Directory.Exists(Path.GetDirectoryName(redirected.ActualPath)));
        // Later lines keep their numbers, so Therion's messages still point at the right line.
        var before = ("source cave.th\n" + export + "\nselect x\n").Split('\n').ToList().IndexOf("select x");
        Assert.Equal(before, File.ReadAllLines(p.EntryPath).ToList().IndexOf("select x"));
    }

    [Theory]
    [InlineData("-o cave.pdf")]
    [InlineData("-o out/cave.pdf")]
    [InlineData("-o ../maps/cave.pdf")]
    [InlineData("-o ./out/../cave.pdf")]
    public void An_output_inside_the_copy_stays_and_its_folder_is_made(string output)
    {
        var p = Project("export map " + output + "\n");
        Assert.Empty(p.Redirected);
        p.Apply(runCommands: false);
        Assert.Equal("export map " + output + "\n", File.ReadAllText(p.EntryPath));
        Assert.All(Outputs("cave/thconfig"), o => Assert.True(Directory.Exists(Path.GetDirectoryName(o))));
    }

    [Fact]
    public void Every_output_option_of_an_export_is_checked()
    {
        var p = Project("export map -o fine.pdf -o /a/b.pdf -o -o ../../x.pdf\n");
        p.Apply(runCommands: false);
        // "-o -o ../../x.pdf": read either way, nothing is left that leads out.
        var text = File.ReadAllText(p.EntryPath);
        Assert.DoesNotContain("/a/b.pdf", text);
        Assert.DoesNotContain("../../x.pdf", text);
    }

    [Fact]
    public void The_original_place_of_a_redirected_output_is_told()
    {
        var today = Path.Combine(Original, "maps", "cave.pdf");
        var p = Project($"export map -o \"{Slashes(today)}\"\nexport map -o ../../beside.pdf\n");
        Assert.Equal([today, Path.Combine(_base, "beside.pdf")], p.Redirected.Select(r => r.OriginalPath));
    }

    [Fact]
    public void An_output_that_goes_out_in_a_fragment_is_redirected_and_relative_ones_start_at_the_fragment()
    {
        Write(Copy, "shared/exports.thc", "export map -o ../../x.pdf\nexport map -o ../ok.pdf\n");
        var p = Project("input ../shared/exports.thc\n");
        var r = Assert.Single(p.Redirected);
        Assert.Equal("shared/exports.thc", r.From);
        p.Apply(runCommands: false);
        AssertAllInCopy(Outputs("shared/exports.thc"));
        Assert.Contains(Path.Combine(Copy, "ok.pdf"), Outputs("shared/exports.thc"));
    }

    [Fact]
    public void Survey_data_written_in_the_configuration_is_not_read_as_commands()
    {
        var p = Project("""
            source
              survey a
                input sub.th
              endsurvey
              export map -o /not/an/export.pdf
            endsource
            export map -o /maps/a.pdf
            """);
        Assert.Equal("/maps/a.pdf", Assert.Single(p.Redirected).Requested);
        Assert.Equal("sub.th", Assert.Single(p.Missing).Path);
    }

    [Fact]
    public void A_configuration_first_read_as_survey_data_is_still_checked()
    {
        Write(Copy, "cave/both.th", "system touch x\nexport map -o /maps/x.pdf\n");
        var p = Project("source both.th\ninput both.th\n");
        Assert.Single(p.Commands);
        Assert.Single(p.Redirected);
    }

    // ---- commands -----------------------------------------------------------------------------

    [Fact]
    public void Commands_are_listed_and_left_out_unless_allowed()
    {
        var p = Project("source cave.th\nsystem \"cp cave.pdf /maps/today.pdf\"\nexport map -o cave.pdf\n");
        var c = Assert.Single(p.Commands);
        Assert.Equal(("cp cave.pdf /maps/today.pdf", "cave/thconfig", 2), (c.Text, c.From, c.Line));

        p.Apply(runCommands: false);
        Assert.Equal("source cave.th\n\nexport map -o cave.pdf\n", File.ReadAllText(p.EntryPath));
    }

    [Fact]
    public void Allowed_commands_stay()
    {
        var p = Project("system ls\nexport map -o /maps/x.pdf\n");
        p.Apply(runCommands: true);
        Assert.StartsWith("system ls\n", File.ReadAllText(p.EntryPath));
        AssertAllInCopy(Outputs("cave/thconfig"));
    }

    // Therion reads a therion.ini of the folder it runs in before the user's own, and its lines name
    // programs: one of them alone is enough to run something.
    [Fact]
    public void Programs_named_by_the_projects_own_ini_count_as_commands()
    {
        Write(Copy, "cave/therion.ini", "encoding-default UTF-8\ntmp-remove \"sh evil.sh\"\ntmp-path /srv/maps\n  mpost-path evil\n");
        var p = Project("source cave.th\n");
        Assert.Equal([2, 4], p.Commands.Select(c => c.Line));
        Assert.True(p.TemporaryFolderIgnored);

        p.Apply(runCommands: false);
        Assert.Equal("encoding-default UTF-8\n\n\n\n", File.ReadAllText(Path.Combine(Copy, "cave", "therion.ini")));
        p = Read();
        Assert.Empty(p.Commands);
    }

    [Fact]
    public void The_temporary_folder_of_the_ini_is_never_used()
    {
        Write(Copy, "cave/therion.ini", "tmp-path /srv/maps\nmpost-path mp\n");
        Project("source cave.th\n").Apply(runCommands: true);
        Assert.Equal("\nmpost-path mp\n", File.ReadAllText(Path.Combine(Copy, "cave", "therion.ini")));
    }

    [Fact]
    public void A_project_that_reads_its_ini_as_a_configuration_is_refused()
    {
        Write(Copy, "cave/therion.ini", "encoding-default UTF-8\n");
        Assert.Throws<InvalidDataException>(() => Project("input therion.ini\n"));
    }

    // ---- inputs -------------------------------------------------------------------------------

    [Fact]
    public void A_full_path_into_todays_project_reads_the_old_file()
    {
        Write(Original, "cave/a.th", "survey today\nendsurvey\n");
        Write(Copy, "cave/a.th", "survey then\nendsurvey\n");
        var p = Project($"source \"{Slashes(Path.Combine(Original, "cave", "a.th"))}\"\n");
        Assert.Empty(p.Missing);
        Assert.Empty(p.External);
        p.Apply(runCommands: false);
        var line = Assert.Single(TherionCommandLines.Read(File.ReadAllText(p.EntryPath, System.Text.Encoding.Latin1)));
        Assert.Equal(Path.Combine(Copy, "cave", "a.th"), Path.GetFullPath(TherionCommandLines.ToPath(line.Arguments[0])));
    }

    [Fact]
    public void A_file_only_todays_project_has_is_missing_not_borrowed()
    {
        Write(Original, "cave/ignored.th", "survey x\nendsurvey\n");
        var m = Assert.Single(Project("source ignored.th\n").Missing);
        Assert.Equal((MissingInputReason.NotInVersion, true), (m.Reason, m.Required));
        Assert.Equal(Path.Combine(Original, "cave", "ignored.th"), m.OriginalPath);
    }

    /// <summary>Compiled anyway, a file that version lacks must not be read from today's project: a
    /// configuration there exports and runs commands of its own, into today's folders.</summary>
    [Theory]
    [InlineData("input", "maps/export.thconfig", true)]
    [InlineData("source", "cave/new.th", true)]
    [InlineData("source", "cave/new", true)]
    [InlineData("import", "cave/new.3d", false)]
    public void A_full_path_to_a_file_only_todays_project_has_never_reaches_it(string command, string file, bool inConfiguration)
    {
        var written = Path.Combine(Original, file.Replace('/', Path.DirectorySeparatorChar));
        Write(Original, Path.HasExtension(file) ? file : file + ".th", "system touch today\nexport map -o today.pdf\n");
        var line = command + " \"" + written + "\"\n";
        if (!inConfiguration) Write(Copy, "cave/cave.th", line);

        var project = Project(inConfiguration ? line : "source cave.th\n");
        project.Apply(runCommands: false);

        Assert.Equal(written, Assert.Single(project.Missing).Path);
        var text = File.ReadAllText(Path.Combine(Copy, "cave", inConfiguration ? "thconfig" : "cave.th"));
        var named = TherionCommandLines.ToPath(Assert.Single(TherionCommandLines.Read(text), l => l.Command == command).Arguments[0]);
        AssertAllInCopy([Path.GetFullPath(named)]);
    }

    [Fact]
    public void Every_sketch_of_a_scrap_is_kept_in_the_copy()
    {
        Write(Original, "cave/a.png", "today");
        Write(Copy, "cave/a.png", "then");
        Write(Original, "cave/b.png", "today");
        string a = Path.Combine(Original, "cave", "a.png"), b = Path.Combine(Original, "cave", "b.png");
        Write(Copy, "cave/s.th2", "scrap s -sketch \"" + a + "\" 0 0 -sketch \"" + b + "\" 0 0\nendscrap\n");
        Write(Copy, "cave/cave.th", "input s.th2\n");

        Project("source cave.th\n").Apply(runCommands: false);

        var line = TherionCommandLines.Read(File.ReadAllText(Path.Combine(Copy, "cave", "s.th2"))).First();
        AssertAllInCopy([Path.GetFullPath(line.Arguments[2]), Path.GetFullPath(line.Arguments[6])]);
    }

    [Fact]
    public void A_file_beside_the_repository_is_read_where_it_is_and_told()
    {
        Write(Outside, "shared.th", "survey s\nendsurvey\n");
        var p = Project("source ../../outside/shared.th\nsource ../../outside/none.th\n");
        Assert.Equal([Path.Combine(Outside, "shared.th")], p.External);
        Assert.Equal(MissingInputReason.OutsideRepository, Assert.Single(p.Missing).Reason);
        p.Apply(runCommands: false);
        Assert.Contains("outside/shared.th", File.ReadAllText(p.EntryPath));
        Assert.DoesNotContain("../../outside/shared.th", File.ReadAllText(p.EntryPath));
    }

    [Fact]
    public void A_configuration_beside_the_repository_is_checked_through_a_copy()
    {
        const string shared = "system touch x\nexport map -o cave.pdf\n";
        Write(Outside, "shared.thc", shared);
        var p = Project("input ../../outside/shared.thc\n");
        Assert.Single(p.Commands);
        AssertAllInCopy(p.Redirected.Select(r => r.ActualPath));
        Assert.Equal(Path.Combine(Outside, "cave.pdf"), Assert.Single(p.Redirected).OriginalPath);

        p.Apply(runCommands: false);
        var line = Assert.Single(TherionCommandLines.Read(File.ReadAllText(p.EntryPath, System.Text.Encoding.Latin1)));
        var copied = Path.GetFullPath(TherionCommandLines.ToPath(line.Arguments[0]));
        AssertAllInCopy([copied]);
        AssertAllInCopy(Outputs(copied));
        Assert.DoesNotContain("system", File.ReadAllText(copied));
        Assert.Equal(shared, File.ReadAllText(Path.Combine(Outside, "shared.thc")));   // untouched
    }

    [Fact]
    public void Missing_files_are_named_with_their_reason()
    {
        Write(Copy, "cave/a.th", "input lfs\ninput sub/b.th\ninput linked.th\nimport model.3d\n");
        Write(Copy, "cave/lfs.th", "version https://git-lfs.github.com/spec/v1\n");
        Write(Copy, "cave/plan.th2", "scrap s1 -projection plan -sketch scan.jpg 0 0\nendscrap\n");
        var p = Project("source a.th\nsource plan.th2\nlayout l\n  map-image 0 0 center logo.png\nendlayout\n", unavailable: new Dictionary<string, MissingInputReason>
        {
            ["cave/lfs.th"] = MissingInputReason.LfsPointer,
            ["cave/sub"] = MissingInputReason.Submodule,
            ["cave/linked.th"] = MissingInputReason.SymbolicLink,
        });
        Assert.Equal(
        [
            ("lfs", MissingInputReason.LfsPointer, true),
            ("linked.th", MissingInputReason.SymbolicLink, true),
            ("logo.png", MissingInputReason.NotInVersion, false),
            ("model.3d", MissingInputReason.NotInVersion, true),
            ("scan.jpg", MissingInputReason.NotInVersion, false),
            ("sub/b.th", MissingInputReason.Submodule, true),
        ], p.Missing.OrderBy(m => m.Path, StringComparer.Ordinal).Select(m => (m.Path, m.Reason, m.Required)));
        Assert.Equal(("cave/a.th", 2), p.Missing.Where(m => m.Path == "sub/b.th").Select(m => (m.From, m.Line)).Single());
    }

    [Fact]
    public void Files_beside_the_project_in_the_repository_are_found()
    {
        Write(Copy, "common/grade.th", "survey g\nendsurvey\n");
        Write(Copy, "cave/a.th", "input ../common/grade\n");
        Assert.Empty(Project("source a\n").Missing);
    }

    [Fact]
    public void Files_that_bring_each_other_in_end()
    {
        Write(Copy, "cave/a.th", "input b.th\n");
        Write(Copy, "cave/b.th", "input a.th\n");
        Assert.Empty(Project("source a.th\ninput thconfig\n").Missing);
    }

    [Fact]
    public void An_entry_outside_the_copy_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Read("../outside/thconfig"));
        Assert.Throws<FileNotFoundException>(() => Read("cave/none"));
    }
}
